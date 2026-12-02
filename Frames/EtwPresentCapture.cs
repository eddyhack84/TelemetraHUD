using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Telemetra.Core;

namespace Telemetra.Frames;

/// <summary>
/// Cattura FPS/frametime di QUALSIASI processo senza iniezione di DLL né hook grafici:
/// apre una sessione ETW real-time sugli stessi provider usati da Intel PresentMon e
/// registra il timestamp (QPC) di ogni chiamata Present per processo.
///
/// Provider abilitati (con filtro per Event ID applicato dal kernel → overhead minimo):
///  - Microsoft-Windows-DXGI    : Present_Start (42), PresentMultiplaneOverlay_Start (55)
///                                → D3D10/11/12 e Vulkan/OpenGL che presentano via swapchain DXGI
///                                  (default dei driver NVIDIA/AMD/Intel recenti su Windows 10/11).
///  - Microsoft-Windows-D3D9    : Present_Start (1) → giochi D3D9.
///  - Microsoft-Windows-DxgKrnl : Present_Info (184), PresentHistory[Detailed]_Start (171/215)
///                                → fallback per Vulkan/OpenGL che presentano direttamente al kernel.
///
/// Per ogni processo si usa UNA sola sorgente (la più alta in priorità attiva), così uno stesso
/// frame non viene contato due volte. L'FPS misurato è il present rate dell'applicazione
/// (equivalente a "MsBetweenPresents" di PresentMon), che è ciò che mostrano anche RTSS/CapFrameX.
///
/// Richiede privilegi di amministratore (o appartenenza al gruppo "Performance Log Users").
/// </summary>
public sealed class EtwPresentCapture : IDisposable
{
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    private const int DxgiPresentStart = 42;
    private const int DxgiPresentMpoStart = 55;
    private const int D3D9PresentStart = 1;
    private const int KrnlPresentInfo = 184;
    private const int KrnlPresentHistoryStart = 171;
    private const int KrnlPresentHistoryDetailedStart = 215;

    private const string SessionName = "TelemetraHUD-PresentTrace";

    private readonly ConcurrentDictionary<int, ProcessPresentTracker> _processes = new();
    private readonly int _selfPid = Environment.ProcessId;
    private TraceEventSession? _session;
    private Thread? _thread;
    private int _targetPid;
    private long _lastPurge;

    /// <summary>Messaggio di errore da mostrare nell'overlay (null = cattura attiva).</summary>
    public string? Status { get; private set; }

    public void Start()
    {
        try
        {
            if (TraceEventSession.IsElevated() != true)
            {
                Status = "FPS: avvia come amministratore";
                return;
            }

            StopStaleSession();

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = 16,
            };
            _session.Source.AllEvents += OnEvent;

            Enable(DxgiProvider, DxgiPresentStart, DxgiPresentMpoStart);
            Enable(D3D9Provider, D3D9PresentStart);
            Enable(DxgKrnlProvider, KrnlPresentInfo, KrnlPresentHistoryStart, KrnlPresentHistoryDetailedStart);

            _thread = new Thread(() =>
            {
                try { _session.Source.Process(); } // bloccante fino a Dispose()
                catch (Exception ex)
                {
                    Status = "FPS: sessione ETW interrotta";
                    AppLog.Error("ETW Process()", ex);
                }
            })
            {
                IsBackground = true,
                Name = "Telemetra.ETW",
            };
            _thread.Start();
            AppLog.Info("Sessione ETW present avviata.");
        }
        catch (Exception ex)
        {
            Status = "FPS: ETW non disponibile";
            AppLog.Error("Avvio ETW", ex);
        }
    }

    private void Enable(Guid provider, params int[] eventIds)
    {
        var options = new TraceEventProviderOptions { EventIDsToEnable = eventIds.ToList() };
        _session!.EnableProvider(provider, TraceEventLevel.Verbose, ulong.MaxValue, options);
    }

    /// <summary>Se l'app è stata chiusa in modo anomalo la sessione kernel resta viva: la fermiamo.</summary>
    private static void StopStaleSession()
    {
        try
        {
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName))
            {
                using var stale = new TraceEventSession(SessionName, TraceEventSessionOptions.Attach);
                stale.Stop(noThrow: true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Stop sessione ETW precedente", ex);
        }
    }

    /// <summary>Callback ETW (thread dedicato). Legge solo l'header dell'evento: nessun parsing del payload.</summary>
    private void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        Guid provider = e.ProviderGuid;
        PresentSource source;

        if (provider == DxgiProvider)
        {
            if (id != DxgiPresentStart && id != DxgiPresentMpoStart) return;
            source = PresentSource.Dxgi;
        }
        else if (provider == D3D9Provider)
        {
            if (id != D3D9PresentStart) return;
            source = PresentSource.D3D9;
        }
        else if (provider == DxgKrnlProvider)
        {
            source = id switch
            {
                KrnlPresentInfo => PresentSource.KernelPresent,
                KrnlPresentHistoryDetailedStart => PresentSource.KernelHistoryDetailed,
                KrnlPresentHistoryStart => PresentSource.KernelHistory,
                _ => (PresentSource)(-1),
            };
            if ((int)source < 0) return;
        }
        else
        {
            return;
        }

        int pid = e.ProcessID;
        if (pid <= 4 || pid == _selfPid) return; // System/Idle e il nostro overlay WPF (D3D9Ex)

        var tracker = _processes.GetOrAdd(pid, static p => new ProcessPresentTracker(p));
        tracker.Add(source, e.TimeStampRelativeMSec, Environment.TickCount64);
    }

    /// <summary>
    /// Statistiche per il processo in primo piano. Se il foreground non presenta frame
    /// (desktop, impostazioni...) si continua a mostrare l'ultimo gioco attivo.
    /// </summary>
    public FrameMetrics? GetMetrics(int foregroundPid, int windowSeconds, int graphSamples)
    {
        long now = Environment.TickCount64;
        PurgeIdle(now);

        if (foregroundPid > 4 && foregroundPid != _selfPid &&
            _processes.TryGetValue(foregroundPid, out var fg) && fg.IsActive(now))
        {
            _targetPid = foregroundPid;
        }

        if (_targetPid == 0 || !_processes.TryGetValue(_targetPid, out var target) || !target.IsActive(now))
            return null;

        var metrics = target.Compute(windowSeconds * 1000.0, graphSamples, now);
        if (metrics == null) return null;

        target.Name ??= ResolveProcessName(target.Pid);
        metrics.Pid = target.Pid;
        metrics.ProcessName = target.Name;
        return metrics;
    }

    /// <summary>Azzera le statistiche (inizio di un benchmark).</summary>
    public void Reset()
    {
        foreach (var t in _processes.Values) t.Clear();
    }

    private void PurgeIdle(long now)
    {
        if (now - _lastPurge < 5000) return;
        _lastPurge = now;
        foreach (var (pid, t) in _processes)
        {
            if (pid != _targetPid && !t.IsActive(now, 30_000)) _processes.TryRemove(pid, out _);
        }
    }

    private static string ResolveProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName + ".exe";
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    public void Dispose()
    {
        try { _session?.Dispose(); } catch (Exception ex) { AppLog.Error("Chiusura ETW", ex); }
        _thread?.Join(2000);
    }
}

/// <summary>Sorgenti in ordine di priorità (valore più basso = preferita).</summary>
internal enum PresentSource
{
    Dxgi = 0,
    D3D9 = 1,
    KernelPresent = 2,
    KernelHistoryDetailed = 3,
    KernelHistory = 4,
}

/// <summary>Timestamp di present di un processo, separati per sorgente ETW.</summary>
internal sealed class ProcessPresentTracker
{
    private const int ActiveTimeoutMs = 3000; // ETW real-time consegna con ~1 s di ritardo max
    private readonly PresentRing?[] _rings = new PresentRing?[5];
    private readonly object _gate = new();
    private long _lastArrival;

    public ProcessPresentTracker(int pid) => Pid = pid;

    public int Pid { get; }
    public string? Name { get; set; }

    public void Add(PresentSource source, double timestampMs, long now)
    {
        lock (_gate)
        {
            (_rings[(int)source] ??= new PresentRing()).Add(timestampMs, now);
        }
        Volatile.Write(ref _lastArrival, now);
    }

    public bool IsActive(long now, int timeoutMs = ActiveTimeoutMs) =>
        now - Volatile.Read(ref _lastArrival) < timeoutMs;

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var r in _rings) r?.Clear();
        }
    }

    public FrameMetrics? Compute(double windowMs, int graphSamples, long now)
    {
        lock (_gate)
        {
            for (int i = 0; i < _rings.Length; i++)
            {
                var ring = _rings[i];
                if (ring == null || ring.Count < 3 || now - ring.LastArrival > ActiveTimeoutMs) continue;

                double[] buffer = ArrayPool<double>.Shared.Rent(ring.Count);
                try
                {
                    int n = ring.CopyTo(buffer);
                    var m = FrameMath.Compute(buffer, n, windowMs, graphSamples);
                    if (m == null) continue;
                    m.Source = (PresentSource)i switch
                    {
                        PresentSource.Dxgi => "DXGI",
                        PresentSource.D3D9 => "D3D9",
                        PresentSource.KernelPresent => "DxgKrnl",
                        _ => "DxgKrnl/PH",
                    };
                    return m;
                }
                finally
                {
                    ArrayPool<double>.Shared.Return(buffer);
                }
            }
        }
        return null;
    }
}

/// <summary>Ring buffer di timestamp (16384 frame ≈ 68 s a 240 FPS), allocato solo se la sorgente è attiva.</summary>
internal sealed class PresentRing
{
    private const int Capacity = 16384; // potenza di 2 → wrap con maschera
    private const int Mask = Capacity - 1;
    private readonly double[] _ts = new double[Capacity];
    private int _head;

    public int Count { get; private set; }
    public long LastArrival { get; private set; }

    public void Add(double timestampMs, long now)
    {
        _ts[_head] = timestampMs;
        _head = (_head + 1) & Mask;
        if (Count < Capacity) Count++;
        LastArrival = now;
    }

    public void Clear()
    {
        _head = 0;
        Count = 0;
    }

    /// <summary>Copia dal più vecchio al più recente (ordine di arrivo).</summary>
    public int CopyTo(double[] destination)
    {
        int start = (_head - Count + Capacity) & Mask;
        for (int i = 0; i < Count; i++) destination[i] = _ts[(start + i) & Mask];
        return Count;
    }
}
