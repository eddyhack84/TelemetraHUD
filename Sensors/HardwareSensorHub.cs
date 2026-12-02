using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using Telemetra.Core;

namespace Telemetra.Sensors;

/// <summary>
/// Acquisizione sensori multi-vendor tramite LibreHardwareMonitorLib, nello stesso processo.
///
///  - GPU NVIDIA: NVAPI (temp core, hotspot, memory junction su GDDR6X, clock, power, VRAM, ventole).
///  - GPU AMD:    ADL (temp edge/hotspot/memory, PPT, clock, ventole).
///  - GPU Intel Arc: IGCL + contatori D3D (copertura dipende dalla versione di LHM).
///  - CPU Intel/AMD: MSR / SMN (Tctl/Tdie, package power via RAPL, clock effettivi).
///  - Scheda madre: chip Super I/O (Nuvoton, ITE, Fintek...) ed Embedded Controller ASUS/Gigabyte.
///  - Controller USB: NZXT Kraken/Grid, Corsair Commander, Aquacomputer... (IsControllerEnabled).
///
/// Il driver kernel (PawnIO nelle versioni recenti di LHM, WinRing0 in quelle vecchie) serve
/// SOLO per MSR/SMN/SuperIO e richiede privilegi di amministratore. Le GPU usano le API
/// dei driver grafici e funzionano anche senza.
///
/// Tutto l'accesso a LHM avviene su un unico thread in background (LHM non è thread-safe);
/// la UI legge solo l'ultimo <see cref="SensorSnapshot"/> pubblicato.
/// </summary>
public sealed class HardwareSensorHub : IDisposable
{
    private Computer? _computer;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _resolveRequested = true;
    private readonly AutoResetEvent _wake = new(false);
    private volatile SensorSnapshot? _latest;
    private volatile string? _status;

    // Copia dei parametri di config usati dal thread di polling (scritti dalla UI).
    private volatile int _intervalMs = 500;
    private volatile string _preferredGpu = "";
    private volatile bool _hideZeroFans = true;
    private volatile IReadOnlyDictionary<string, string> _fanLabels = new Dictionary<string, string>();
    private volatile bool _asusFans = true;
    private volatile bool _wantStorage, _wantNetwork, _wantMemory;
    private volatile IReadOnlyList<CustomSensorConfig> _customCfg = Array.Empty<CustomSensorConfig>();
    private volatile bool _catalogRequested;
    private volatile IReadOnlyList<SensorInfo> _catalog = Array.Empty<SensorInfo>();

    private readonly AsusFanReader _asus = new();

    // Controllo software delle ventole (LHM IControl): solo thread di polling.
    private volatile IReadOnlyList<SoftwareFanCurve> _softCfg = Array.Empty<SoftwareFanCurve>();
    private volatile bool _softSafety = true;
    private volatile IReadOnlyList<ControlInfo> _controlInfos = Array.Empty<ControlInfo>();
    private readonly Dictionary<string, ISensor> _controlSensors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISensor> _tempSensors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ControlState> _controlState = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IHardware> _controlHosts = new();
    private long _lastControlTick;

    private sealed class ControlState
    {
        public bool Active;          // Telemetra sta pilotando questo controllo
        public double LastPercent;   // ultimo valore impostato
        public bool WarnedNoTemp;
    }
    private readonly List<(ISensor? Sensor, string Id, string Label, string Unit, string Kind)> _custom = new();
    private readonly List<IHardware> _customHosts = new();

    // Sensori risolti: toccati solo dal thread di polling.
    private IHardware? _cpu, _gpu;
    private readonly List<IHardware> _fanHosts = new();
    private ISensor? _cpuTemp, _cpuLoad, _cpuPower, _cpuVcore;
    private ISensor[] _cpuClocks = Array.Empty<ISensor>();
    private ISensor[][] _coreLoads = Array.Empty<ISensor[]>();
    private ISensor? _gTemp, _gHot, _gMemTemp, _gLoad, _gClk, _gMemClk, _gPower;
    private ISensor? _gVramUsed, _gVramTotal, _gVramFree, _gFanRpm, _gFanPct;
    private readonly List<(ISensor Fan, ISensor? Control, string Label)> _fans = new();

    // "CPU Core #3", "CPU Core #3 Thread #2", "P-Core #1", "E-Core #4"...
    private static readonly Regex CoreLoadRx = new(
        @"^(?:CPU\s+)?(?<pfx>[PE]-)?Core\s*#(?<n>\d+)(?:\s+Thread\s*#\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "Core #3", "CPU Core #3", "Core #3 (Effective)"
    private static readonly Regex CoreClockRx = new(
        @"^(?:CPU\s+)?(?<pfx>[PE]-)?Core\s*#(?<n>\d+)(?<eff>\s*\(Effective\))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Ultimo snapshot disponibile (null finché LHM non è inizializzato).</summary>
    public SensorSnapshot? Latest => _latest;

    /// <summary>Messaggio breve di diagnostica da mostrare nell'overlay (null = tutto ok).</summary>
    public string? Status => _status;

    /// <summary>Se true il polling si sospende (overlay nascosto → CPU ~0).</summary>
    public bool Paused { get => _paused; set => _paused = value; }
    private volatile bool _paused;

    /// <summary>Ventole controllabili via software rilevate (scheda madre, GPU, controller USB).</summary>
    public IReadOnlyList<ControlInfo> Controls => _controlInfos;

    /// <summary>
    /// Curve software attive: solo quelle abilitate e con l'interruttore generale acceso.
    /// Le ventole non più in elenco tornano al controllo automatico (BIOS/driver) al prossimo ciclo.
    /// </summary>
    public void SetSoftwareCurves(FanCurveSettings s)
    {
        _softSafety = s.SafetyFloor;
        _softCfg = s.Enabled
            ? s.Software.Where(c => c.Enabled).Select(c => new SoftwareFanCurve
            {
                ControlId = c.ControlId,
                Enabled = true,
                TempSource = c.TempSource,
                Curve = new CurveData { Temps = (int[])c.Curve.Temps.Clone(), Percents = (int[])c.Curve.Percents.Clone() },
            }).ToList()
            : Array.Empty<SoftwareFanCurve>();
        _resolveRequested = true; // aggiorna l'elenco dell'hardware da leggere per le nuove curve
        _wake.Set();
    }

    /// <summary>Tutti i sensori rilevati (aggiornato a ogni risoluzione, ~10 s, o su richiesta).</summary>
    public IReadOnlyList<SensorInfo> Catalog => _catalog;

    /// <summary>Chiede un aggiornamento completo del catalogo (valori freschi di tutto l'hardware).</summary>
    public void RequestCatalogRefresh()
    {
        _catalogRequested = true;
        _wake.Set();
    }

    public void ApplySettings(HudSettings cfg)
    {
        _intervalMs = cfg.UpdateIntervalMs;
        _preferredGpu = cfg.PreferredGpu ?? "";
        _hideZeroFans = cfg.HideZeroRpmFans;
        _fanLabels = new Dictionary<string, string>(cfg.FanLabels, StringComparer.OrdinalIgnoreCase);
        _asusFans = cfg.AsusFans;
        _wantStorage = cfg.EnableStorageSensors;
        _wantNetwork = cfg.EnableNetworkSensors;
        _wantMemory = cfg.EnableMemorySensors;
        _customCfg = cfg.CustomSensors.Select(s => new CustomSensorConfig { Id = s.Id, Label = s.Label }).ToList();
        SetSoftwareCurves(cfg.FanCurves);
        _resolveRequested = true;
        _wake.Set();
    }

    public void Start()
    {
        _running = true;
        _thread = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "Telemetra.Sensors",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    private void PollLoop()
    {
        try
        {
            OpenComputer();
        }
        catch (Exception ex)
        {
            _status = "sensori non disponibili (vedi log)";
            AppLog.Error("Apertura LibreHardwareMonitor", ex);
        }

        long lastResolve = 0;
        var sw = new Stopwatch();
        while (_running)
        {
            sw.Restart();
            try
            {
                if (_computer != null && ApplyHardwareGroups())
                {
                    _resolveRequested = true;
                    _catalogRequested = true;
                }

                if (_catalogRequested && _computer != null)
                {
                    // Anche con overlay nascosto: serve al selettore sensori nelle impostazioni.
                    _catalogRequested = false;
                    foreach (var hw in _computer.Hardware) UpdateRecursive(hw);
                    Resolve();
                    lastResolve = Environment.TickCount64;
                    _resolveRequested = false;
                }

                // Con curve software attive il ciclo continua anche a overlay nascosto: le ventole
                // devono seguire la temperatura sempre, non solo quando l'HUD è visibile.
                bool controlling = _softCfg.Count > 0 || _controlState.Values.Any(s => s.Active);
                if (!Paused || controlling)
                {
                    if (_computer != null)
                    {
                        // Ri-risoluzione periodica: le ventole SuperIO compaiono solo dopo aver letto RPM > 0,
                        // e il cambio di GPU preferita/etichette richiede di ricostruire la mappa.
                        if (_resolveRequested || Environment.TickCount64 - lastResolve > 10_000)
                        {
                            Resolve();
                            lastResolve = Environment.TickCount64;
                            _resolveRequested = false;
                        }
                        UpdateTrackedHardware();
                        RunFanControl();
                    }
                    if (!Paused) _latest = BuildSnapshot();
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Polling sensori", ex);
            }

            int wait = Math.Max(50, _intervalMs - (int)sw.ElapsedMilliseconds);
            _wake.WaitOne(wait);
        }
    }

    private void OpenComputer()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,   // Super I/O + EC (ventole, voltaggi)
            IsControllerEnabled = true,    // AIO / fan hub USB (NZXT, Corsair, Aquacomputer...)
            IsMemoryEnabled = false,       // RAM letta via GlobalMemoryStatusEx (più leggero)
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
        };
        _computer.Open();

        // Primo aggiornamento completo: popola i valori e attiva i sensori "lazy" (es. ventole SuperIO).
        foreach (var hw in _computer.Hardware) UpdateRecursive(hw);
        DumpSensorTree();
    }

    /// <summary>
    /// Attiva/disattiva i gruppi opzionali di LHM (dischi, rete, moduli RAM) secondo la config.
    /// Restituisce true se qualcosa è cambiato.
    /// </summary>
    private bool ApplyHardwareGroups()
    {
        var c = _computer!;
        bool changed = false;
        try
        {
            if (c.IsStorageEnabled != _wantStorage) { c.IsStorageEnabled = _wantStorage; changed = true; }
            if (c.IsNetworkEnabled != _wantNetwork) { c.IsNetworkEnabled = _wantNetwork; changed = true; }
            if (c.IsMemoryEnabled != _wantMemory) { c.IsMemoryEnabled = _wantMemory; changed = true; }
        }
        catch (Exception ex)
        {
            AppLog.Error("Attivazione gruppi sensori", ex);
        }
        return changed;
    }

    /// <summary>Aggiorna solo l'hardware effettivamente mostrato (CPU, GPU scelta, host ventole, sensori custom).</summary>
    private void UpdateTrackedHardware()
    {
        _cpu?.Update();
        _gpu?.Update();
        foreach (var host in _fanHosts) host.Update();
        foreach (var host in _customHosts.Concat(_controlHosts).Distinct())
        {
            if (!ReferenceEquals(host, _cpu) && !ReferenceEquals(host, _gpu) && !_fanHosts.Contains(host))
                host.Update();
        }
    }

    // ------------------------------------------------------------------ controllo ventole software

    /// <summary>Curva minima di sicurezza per le ventole pilotate via software (100% oltre 95 °C).</summary>
    public static readonly FanCurve SoftwareSafetyFloor = new()
    {
        Temps = new[] { 20, 40, 55, 65, 75, 82, 88, 95 },
        Percents = new[] { 0, 0, 0, 15, 30, 50, 75, 100 },
    };

    /// <summary>Curva iniziale proposta per una ventola appena abilitata.</summary>
    public static readonly FanCurve SoftwareDefaultCurve = new()
    {
        Temps = new[] { 30, 40, 50, 60, 70, 80, 88, 95 },
        Percents = new[] { 25, 30, 35, 45, 60, 75, 90, 100 },
    };

    private void ResolveControls(IEnumerable<IHardware> all)
    {
        _controlSensors.Clear();
        _tempSensors.Clear();
        _controlHosts.Clear();
        var infos = new List<ControlInfo>();
        foreach (var h in all)
        {
            foreach (var s in AllSensors(h))
            {
                string id = s.Identifier.ToString();
                if (s.SensorType == SensorType.Temperature) _tempSensors[id] = s;
                if (s.SensorType != SensorType.Control || s.Control == null) continue;
                _controlSensors[id] = s;
                infos.Add(new ControlInfo(id, s.Name, s.Hardware.Name.Trim(), s.Value,
                                          s.Control.MinSoftwareValue, s.Control.MaxSoftwareValue));
            }
        }
        _controlInfos = infos;

        // Hardware da aggiornare per il controllo: quello delle ventole pilotate e delle temperature usate.
        foreach (var c in _softCfg)
        {
            if (_controlSensors.TryGetValue(c.ControlId, out var cs) && !_controlHosts.Contains(cs.Hardware))
                _controlHosts.Add(cs.Hardware);
            if (_tempSensors.TryGetValue(c.TempSource, out var ts) && !_controlHosts.Contains(ts.Hardware))
                _controlHosts.Add(ts.Hardware);
        }
    }

    private float? ControlTemperature(string source)
    {
        float? cpu = _cpuTemp?.Value, gpu = _gTemp?.Value;
        return source switch
        {
            "cpu" => cpu,
            "gpu" => gpu,
            "max" => cpu.HasValue && gpu.HasValue ? Math.Max(cpu.Value, gpu.Value) : cpu ?? gpu,
            _ => _tempSensors.TryGetValue(source, out var s) ? s.Value : null,
        };
    }

    /// <summary>
    /// Un passo di controllo: per ogni curva attiva calcola la velocità dalla temperatura e la imposta.
    /// Sale subito (sicurezza), scende al massimo di 2 %/s (niente ventole che "pompano").
    /// Se la temperatura non è leggibile la ventola torna al controllo automatico.
    /// </summary>
    private void RunFanControl()
    {
        long now = Environment.TickCount64;
        double dt = _lastControlTick == 0 ? 1 : Math.Clamp((now - _lastControlTick) / 1000.0, 0.05, 5);
        _lastControlTick = now;

        var cfg = _softCfg;
        var wanted = new HashSet<string>(cfg.Select(c => c.ControlId), StringComparer.OrdinalIgnoreCase);

        // Ventole non più configurate: restituite al BIOS / driver.
        foreach (var (id, st) in _controlState)
        {
            if (!st.Active || wanted.Contains(id)) continue;
            ReleaseControl(id, st, "curva disattivata");
        }

        bool safety = _softSafety;
        foreach (var c in cfg)
        {
            if (!_controlSensors.TryGetValue(c.ControlId, out var sensor) || sensor.Control == null) continue;
            if (!_controlState.TryGetValue(c.ControlId, out var st)) _controlState[c.ControlId] = st = new ControlState();

            float? temp = ControlTemperature(c.TempSource);
            if (temp is not float t || !float.IsFinite(t) || t <= 0)
            {
                if (st.Active) ReleaseControl(c.ControlId, st, "temperatura non disponibile");
                if (!st.WarnedNoTemp) { AppLog.Info($"Ventola {sensor.Name}: temperatura \"{c.TempSource}\" non disponibile, resta in automatico."); st.WarnedNoTemp = true; }
                continue;
            }
            st.WarnedNoTemp = false;

            var curve = new FanCurve { Temps = c.Curve.Temps, Percents = c.Curve.Percents }.Sanitized(safety ? SoftwareSafetyFloor : null);
            double target = curve.PercentAt(t);
            double next = !st.Active || target >= st.LastPercent ? target : Math.Max(target, st.LastPercent - 2.0 * dt);
            next = Math.Clamp(next, sensor.Control.MinSoftwareValue, sensor.Control.MaxSoftwareValue);

            if (!st.Active || Math.Abs(next - st.LastPercent) >= 0.5)
            {
                try
                {
                    sensor.Control.SetSoftware((float)next);
                    if (!st.Active) AppLog.Info($"Ventola {sensor.Hardware.Name} › {sensor.Name}: controllo software attivo.");
                    st.Active = true;
                    st.LastPercent = next;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Controllo ventola {sensor.Name}", ex);
                    ReleaseControl(c.ControlId, st, "errore");
                }
            }
        }

        // Valori correnti per l'editor delle curve (percentuale effettiva di ogni controllo).
        if (_controlSensors.Count > 0)
            _controlInfos = _controlSensors.Values
                .Select(s => new ControlInfo(s.Identifier.ToString(), s.Name, s.Hardware.Name.Trim(), s.Value,
                                             s.Control!.MinSoftwareValue, s.Control.MaxSoftwareValue))
                .ToList();
    }

    private void ReleaseControl(string id, ControlState st, string reason)
    {
        try
        {
            if (_controlSensors.TryGetValue(id, out var s) && s.Control != null) s.Control.SetDefault();
            AppLog.Info($"Ventola {id}: torna al controllo automatico ({reason}).");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Ripristino ventola {id}", ex);
        }
        st.Active = false;
    }

    /// <summary>Restituisce tutte le ventole pilotate al controllo automatico (chiusura / crash).</summary>
    public void ReleaseAllControls()
    {
        foreach (var (id, st) in _controlState.ToList())
            if (st.Active) ReleaseControl(id, st, "chiusura");
    }

    private static void UpdateRecursive(IHardware hw)
    {
        hw.Update();
        foreach (var sub in hw.SubHardware) UpdateRecursive(sub);
    }

    // ------------------------------------------------------------------ risoluzione sensori

    private void Resolve()
    {
        var all = _computer!.Hardware;
        _cpu = all.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        _gpu = SelectGpu(all);

        _fanHosts.Clear();
        foreach (var h in all)
        {
            if (h.HardwareType == HardwareType.Motherboard)
                _fanHosts.AddRange(h.SubHardware);             // SuperIO / EmbeddedController
            else if (h.HardwareType is HardwareType.Cooler or HardwareType.EmbeddedController)
                _fanHosts.Add(h);
        }

        ResolveCpu();
        ResolveGpu();
        ResolveFans();
        ResolveCustom(all);
        ResolveControls(all);
        BuildCatalog(all);

        // Diagnostica: senza admin + driver PawnIO il sensore di temperatura CPU esiste ma non ha valore.
        // (L'assenza di Super I/O da sola non è un errore: è normale sui notebook.)
        bool noCpuTemp = _cpu != null && _cpuTemp?.Value == null;
        _status = noCpuTemp ? "temp CPU n/d: serve admin + PawnIO" : null;
    }

    private void ResolveCpu()
    {
        _cpuTemp = _cpuLoad = _cpuPower = _cpuVcore = null;
        _cpuClocks = Array.Empty<ISensor>();
        _coreLoads = Array.Empty<ISensor[]>();
        if (_cpu == null) return;

        // AMD: "Core (Tctl/Tdie)"; Intel: "CPU Package". Fallback progressivi per CPU/versioni diverse.
        _cpuTemp = Find(_cpu, SensorType.Temperature,
                       "Core (Tctl/Tdie)", "CPU Package", "Tctl/Tdie", "Core (Tctl)", "Tdie", "Package",
                       "Core Max", "Core Average", "CPU Cores")
                   ?? FindContains(_cpu, SensorType.Temperature, "Tctl")
                   ?? First(_cpu, SensorType.Temperature);

        _cpuLoad = Find(_cpu, SensorType.Load, "CPU Total") ?? FindContains(_cpu, SensorType.Load, "Total");
        _cpuPower = Find(_cpu, SensorType.Power, "Package", "CPU Package")
                    ?? FindContains(_cpu, SensorType.Power, "Package");

        _cpuVcore = Find(_cpu, SensorType.Voltage, "Core (SVI3 TFN)", "Core (SVI2 TFN)", "CPU Core", "Core");
        if (_cpuVcore == null)
        {
            foreach (var host in _fanHosts)
            {
                _cpuVcore = Find(host, SensorType.Voltage, "Vcore", "CPU Core", "CPU VCore");
                if (_cpuVcore != null) break;
            }
        }

        // Clock: preferisce i clock "Effective" (media reale incluso C-state), altrimenti quelli nominali.
        var effective = new List<ISensor>();
        var nominal = new List<ISensor>();
        foreach (var s in AllSensors(_cpu).Where(s => s.SensorType == SensorType.Clock))
        {
            var m = CoreClockRx.Match(s.Name);
            if (!m.Success) continue;
            (m.Groups["eff"].Success ? effective : nominal).Add(s);
        }
        _cpuClocks = (effective.Count > 0 ? effective : nominal).ToArray();

        // Carico per core fisico: i thread SMT dello stesso core vengono mediati.
        var groups = new Dictionary<string, List<ISensor>>();
        foreach (var s in AllSensors(_cpu).Where(s => s.SensorType == SensorType.Load))
        {
            var m = CoreLoadRx.Match(s.Name);
            if (!m.Success) continue;
            string key = m.Groups["pfx"].Value + m.Groups["n"].Value;
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<ISensor>();
            list.Add(s);
        }
        _coreLoads = groups.Values
            .OrderBy(l => l.Min(s => s.Index))
            .Select(l => l.ToArray())
            .ToArray();
    }

    private void ResolveGpu()
    {
        _gTemp = _gHot = _gMemTemp = _gLoad = _gClk = _gMemClk = _gPower = null;
        _gVramUsed = _gVramTotal = _gVramFree = _gFanRpm = _gFanPct = null;
        var g = _gpu;
        if (g == null) return;

        _gTemp = Find(g, SensorType.Temperature, "GPU Core", "GPU Temperature", "GPU Edge", "GPU");
        _gHot = Find(g, SensorType.Temperature, "GPU Hot Spot", "GPU Hotspot", "GPU Junction")
                ?? FindContains(g, SensorType.Temperature, "Hot");
        _gMemTemp = Find(g, SensorType.Temperature, "GPU Memory Junction", "GPU Memory", "GPU VRAM")
                    ?? FindContains(g, SensorType.Temperature, "Memory");
        _gTemp ??= First(g, SensorType.Temperature);

        _gLoad = Find(g, SensorType.Load, "GPU Core", "D3D 3D", "GPU");
        _gClk = Find(g, SensorType.Clock, "GPU Core", "GPU Shader");
        _gMemClk = Find(g, SensorType.Clock, "GPU Memory");
        _gPower = Find(g, SensorType.Power, "GPU Package", "GPU Power", "GPU PPT", "GPU Total", "GPU Core")
                  ?? First(g, SensorType.Power);

        // VRAM: sensori del vendor (NVAPI/ADL) con fallback sui contatori D3D generici (validi anche per Intel Arc).
        _gVramUsed = FindMem(g, "GPU Memory Used", "D3D Dedicated Memory Used");
        _gVramTotal = FindMem(g, "GPU Memory Total", "D3D Dedicated Memory Total");
        _gVramFree = FindMem(g, "GPU Memory Free", "D3D Dedicated Memory Free");

        _gFanRpm = First(g, SensorType.Fan);
        _gFanPct = Find(g, SensorType.Control, "GPU Fan") ?? First(g, SensorType.Control);
    }

    private void ResolveFans()
    {
        _fans.Clear();
        var labels = _fanLabels;
        foreach (var host in _fanHosts)
        {
            foreach (var fan in AllSensors(host).Where(s => s.SensorType == SensorType.Fan))
            {
                // Sui SuperIO il PWM ("Control") ha lo stesso Index della ventola.
                var ctrl = AllSensors(host).FirstOrDefault(s => s.SensorType == SensorType.Control && s.Index == fan.Index);

                string label;
                if (labels.TryGetValue(fan.Identifier.ToString(), out var byId)) label = byId;
                else if (labels.TryGetValue(fan.Name, out var byName)) label = byName;
                else if (host.HardwareType is HardwareType.SuperIO or HardwareType.EmbeddedController) label = fan.Name;
                else label = $"{ShortHostName(host.Name)} {fan.Name}"; // es. "Kraken Pump"

                _fans.Add((fan, ctrl, label));
            }
        }
    }

    private void ResolveCustom(IEnumerable<IHardware> all)
    {
        _custom.Clear();
        _customHosts.Clear();
        var cfg = _customCfg;
        if (cfg.Count == 0) return;

        var byId = new Dictionary<string, ISensor>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in all)
            foreach (var s in AllSensors(h))
                byId.TryAdd(s.Identifier.ToString(), s);

        foreach (var c in cfg)
        {
            byId.TryGetValue(c.Id, out var s);
            string kind = s?.SensorType.ToString() ?? "";
            string label = !string.IsNullOrWhiteSpace(c.Label) ? c.Label : s?.Name ?? c.Id;
            _custom.Add((s, c.Id, label, SensorUnits.For(kind), kind));
            if (s != null && !_customHosts.Contains(s.Hardware)) _customHosts.Add(s.Hardware);
        }
    }

    private void BuildCatalog(IEnumerable<IHardware> all)
    {
        var list = new List<SensorInfo>(256);
        void Walk(IHardware h, string path)
        {
            string name = path.Length == 0 ? h.Name.Trim() : $"{path} › {h.Name.Trim()}";
            foreach (var s in h.Sensors)
            {
                string kind = s.SensorType.ToString();
                list.Add(new SensorInfo(s.Identifier.ToString(), name, kind, s.Name, SensorUnits.For(kind), s.Value));
            }
            foreach (var sub in h.SubHardware) Walk(sub, name);
        }
        foreach (var h in all) Walk(h, "");
        _catalog = list;
    }

    /// <summary>
    /// Sceglie la GPU da monitorare: preferenza utente, altrimenti la dGPU più "importante"
    /// (NVIDIA > AMD RX > Intel Arc discreta > iGPU), a parità la VRAM maggiore.
    /// </summary>
    private IHardware? SelectGpu(IEnumerable<IHardware> all)
    {
        var gpus = all.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                      .ToList();
        if (gpus.Count == 0) return null;

        string pref = _preferredGpu;
        if (!string.IsNullOrWhiteSpace(pref))
        {
            var match = gpus.FirstOrDefault(g => g.Name.Contains(pref, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        return gpus.OrderByDescending(ScoreGpu).First();
    }

    private static double ScoreGpu(IHardware g)
    {
        double score = g.HardwareType switch
        {
            HardwareType.GpuNvidia => 300,
            HardwareType.GpuAmd => 200,
            _ => 100,
        };
        string n = g.Name;
        // Radeon integrate (APU Ryzen: "AMD Radeon(TM) Graphics", "Radeon 780M") → penalità.
        if (g.HardwareType == HardwareType.GpuAmd &&
            !Regex.IsMatch(n, @"\bRX\b|Radeon\s+Pro|Instinct|Radeon\s+VII", RegexOptions.IgnoreCase))
            score -= 150;
        // Intel Arc discrete (A380/A770/B580...) vs "Arc Graphics" integrata nei Core Ultra.
        if (g.HardwareType == HardwareType.GpuIntel && Regex.IsMatch(n, @"Arc.*\b[AB]\d{3}\b", RegexOptions.IgnoreCase))
            score += 250;

        float totalMb = ReadMb(FindMem(g, "GPU Memory Total", "D3D Dedicated Memory Total")) ?? 0;
        score += Math.Min(totalMb / 256.0, 100);
        return score;
    }

    // ------------------------------------------------------------------ snapshot

    private SensorSnapshot BuildSnapshot()
    {
        CpuReading? cpu = null;
        if (_cpu != null)
        {
            float? avg = null, max = null;
            float sum = 0;
            int n = 0;
            float mx = 0;
            foreach (var s in _cpuClocks)
            {
                if (s.Value is float v && v > 0)
                {
                    sum += v;
                    n++;
                    if (v > mx) mx = v;
                }
            }
            if (n > 0) { avg = sum / n; max = mx; }

            var coreLoads = new float[_coreLoads.Length];
            for (int i = 0; i < _coreLoads.Length; i++)
            {
                float acc = 0;
                int c = 0;
                foreach (var s in _coreLoads[i])
                {
                    if (s.Value is float v) { acc += v; c++; }
                }
                coreLoads[i] = c > 0 ? acc / c : 0;
            }

            cpu = new CpuReading
            {
                Name = _cpu.Name.Trim(),
                Temp = _cpuTemp?.Value,
                Load = _cpuLoad?.Value,
                Power = _cpuPower?.Value,
                Vcore = _cpuVcore?.Value,
                ClockAvg = avg,
                ClockMax = max,
                CoreLoads = coreLoads,
            };
        }

        GpuReading? gpu = null;
        if (_gpu != null)
        {
            float? used = ReadMb(_gVramUsed);
            float? total = ReadMb(_gVramTotal);
            float? free = ReadMb(_gVramFree);
            if (total == null && used != null && free != null) total = used + free;

            gpu = new GpuReading
            {
                Name = _gpu.Name.Trim(),
                CoreTemp = _gTemp?.Value,
                HotspotTemp = _gHot?.Value,
                MemTemp = _gMemTemp?.Value,
                Load = _gLoad?.Value,
                CoreClock = _gClk?.Value,
                MemClock = _gMemClk?.Value,
                Power = _gPower?.Value,
                VramUsedMb = used,
                VramTotalMb = total,
                FanRpm = _gFanRpm?.Value,
                FanPercent = _gFanPct?.Value,
            };
        }

        var fans = new List<FanReading>(_fans.Count);
        bool hideZero = _hideZeroFans;
        foreach (var (fan, ctrl, label) in _fans)
        {
            if (fan.Value is not float rpm) continue;
            if (hideZero && rpm < 1) continue;
            fans.Add(new FanReading(label, rpm, ctrl?.Value));
        }

        // Notebook ASUS: le ventole non passano dal Super I/O ma dal firmware (ACPI ATK).
        // Si mostrano anche a 0 rpm: sono ventole reali, ferme perché il PC è freddo.
        if (_asusFans)
        {
            var labels = _fanLabels;
            foreach (var (label, rpm) in _asus.Read())
                fans.Add(new FanReading(labels.TryGetValue(label, out var l) ? l : label, rpm, null));
        }

        var custom = new List<CustomReading>(_custom.Count);
        foreach (var (s, id, label, unit, kind) in _custom)
            custom.Add(new CustomReading(id, label, s?.Value, unit, kind));

        return new SensorSnapshot { Cpu = cpu, Gpu = gpu, Ram = ReadRam(), Fans = fans, Custom = custom };
    }

    private static RamReading ReadRam()
    {
        var ms = new Win32.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.MEMORYSTATUSEX>() };
        if (!Win32.GlobalMemoryStatusEx(ref ms) || ms.ullTotalPhys == 0) return default;
        const double GiB = 1024.0 * 1024 * 1024;
        double total = ms.ullTotalPhys / GiB;
        double used = (ms.ullTotalPhys - ms.ullAvailPhys) / GiB;
        return new RamReading(used, total, used / total * 100.0);
    }

    // ------------------------------------------------------------------ helper ricerca sensori

    private static IEnumerable<ISensor> AllSensors(IHardware h)
    {
        foreach (var s in h.Sensors) yield return s;
        foreach (var sub in h.SubHardware)
            foreach (var s in AllSensors(sub))
                yield return s;
    }

    /// <summary>Primo sensore del tipo dato il cui nome coincide, nell'ordine di priorità dei nomi.</summary>
    private static ISensor? Find(IHardware h, SensorType type, params string[] names)
    {
        foreach (var name in names)
            foreach (var s in AllSensors(h))
                if (s.SensorType == type && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return s;
        return null;
    }

    private static ISensor? FindContains(IHardware h, SensorType type, string part) =>
        AllSensors(h).FirstOrDefault(s => s.SensorType == type && s.Name.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static ISensor? First(IHardware h, SensorType type) =>
        AllSensors(h).FirstOrDefault(s => s.SensorType == type);

    /// <summary>Sensori di memoria: LHM li espone come SmallData (MB) o Data (GB) a seconda del vendor.</summary>
    private static ISensor? FindMem(IHardware h, params string[] names) =>
        Find(h, SensorType.SmallData, names) ?? Find(h, SensorType.Data, names);

    private static float? ReadMb(ISensor? s) =>
        s?.Value is not float v ? null : s.SensorType == SensorType.Data ? v * 1024f : v;

    private static string ShortHostName(string name)
    {
        var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return first.Length > 1 ? first[1] : name; // "NZXT Kraken X63" → "Kraken"
    }

    /// <summary>
    /// Scrive l'albero completo di hardware/sensori in %LOCALAPPDATA%\TelemetraHUD\sensors.txt.
    /// Utile per mappare nomi di sensori su hardware non ancora visto (FanLabels, fallback).
    /// </summary>
    private void DumpSensorTree()
    {
        try
        {
            var sb = new StringBuilder();
            void Walk(IHardware h, int depth)
            {
                sb.Append(' ', depth * 2).Append($"[{h.HardwareType}] {h.Name}  ({h.Identifier})").AppendLine();
                foreach (var s in h.Sensors)
                    sb.Append(' ', depth * 2 + 2)
                      .Append($"{s.SensorType,-12} {s.Name,-32} = {s.Value?.ToString("0.##") ?? "n/d",-10} ({s.Identifier})")
                      .AppendLine();
                foreach (var sub in h.SubHardware) Walk(sub, depth + 1);
            }
            foreach (var h in _computer!.Hardware) Walk(h, 0);
            Directory.CreateDirectory(AppLog.Folder);
            File.WriteAllText(Path.Combine(AppLog.Folder, "sensors.txt"), sb.ToString());
        }
        catch (Exception ex)
        {
            AppLog.Error("Dump sensori", ex);
        }
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        _thread?.Join(3000);
        // Il thread di polling è fermo: si possono toccare i controlli in sicurezza.
        ReleaseAllControls();
        try { _computer?.Close(); } catch (Exception ex) { AppLog.Error("Chiusura LHM", ex); }
        _asus.Dispose();
        _wake.Dispose();
    }
}
