using System.Diagnostics;
using System.Windows.Threading;
using Telemetra.Core;

namespace Telemetra.Sensors;

/// <summary>
/// Applica, mantiene e ripristina le curve personalizzate delle ventole (thread UI).
/// Regole di sicurezza:
///  - non scrive nulla se le curve personalizzate non sono abilitate dall'utente;
///  - ogni curva viene resa valida (valori non decrescenti) e, con il limite di sicurezza attivo,
///    non scende mai sotto la curva "Silenziosa" di fabbrica ASUS;
///  - alla chiusura (se richiesto) reimposta la modalità termica, che riporta le curve di fabbrica.
/// </summary>
public sealed class FanCurveManager : IDisposable
{
    private readonly Lazy<AsusFanControl> _ctl = new(() => new AsusFanControl());
    private readonly Dictionary<(AsusFan, AsusThermalMode), FanCurve> _factory = new();
    private readonly DispatcherTimer _keep;
    private FanCurveSettings _cfg = new();
    private bool _applied;

    public FanCurveManager()
    {
        _keep = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _keep.Tick += (_, _) => { if (_applied) Apply(_cfg, quiet: true); };
    }

    public bool IsAvailable => _ctl.Value.IsAvailable;
    public IReadOnlyList<AsusFan> Fans => _ctl.Value.Fans;
    /// <summary>True se le curve personalizzate sono attualmente scritte nel firmware.</summary>
    public bool IsApplied => _applied;
    public string? LastStatus { get; private set; }

    /// <summary>Armoury Crate attivo: può sovrascrivere le curve quando cambia modalità.</summary>
    public static bool ArmouryCrateRunning()
    {
        try { return Process.GetProcessesByName("ArmouryCrate.Service").Length > 0 || Process.GetProcessesByName("ArmouryCrate").Length > 0; }
        catch { return false; }
    }

    public FanCurve Factory(AsusFan fan, AsusThermalMode mode)
    {
        if (!_factory.TryGetValue((fan, mode), out var c))
            _factory[(fan, mode)] = c = _ctl.Value.ReadFactoryCurve(fan, mode);
        return c.Clone();
    }

    /// <summary>Curva salvata dall'utente, oppure quella "Bilanciata" di fabbrica.</summary>
    public FanCurve CurveFor(FanCurveSettings s, AsusFan fan) =>
        s.Curves.TryGetValue(fan.ToString(), out var d) && d.Temps.Length == FanCurve.Points && d.Percents.Length == FanCurve.Points
            ? new FanCurve { Temps = (int[])d.Temps.Clone(), Percents = (int[])d.Percents.Clone() }
            : Factory(fan, AsusThermalMode.Balanced);

    /// <summary>Curva effettivamente scritta: validata e, se richiesto, sopra la "Silenziosa" di fabbrica.</summary>
    public FanCurve Effective(FanCurveSettings s, AsusFan fan) =>
        CurveFor(s, fan).Sanitized(s.SafetyFloor ? Factory(fan, AsusThermalMode.Silent) : null);

    public int ReadRpm(AsusFan fan) => IsAvailable ? _ctl.Value.ReadRpm(fan) : 0;

    /// <summary>Nuova config: applica all'avvio se richiesto e gestisce il mantenimento periodico.</summary>
    public void Configure(FanCurveSettings s, bool startup)
    {
        _cfg = s;
        if (!IsAvailable) return;
        if (!s.Enabled)
        {
            _keep.Stop();
            if (_applied) Restore(s);
            return;
        }
        if (startup ? s.ApplyOnStartup : _applied) Apply(s);
        if (s.KeepApplied && _applied) _keep.Start(); else _keep.Stop();
    }

    public string Apply(FanCurveSettings s, bool quiet = false)
    {
        _cfg = s;
        if (!IsAvailable) return LastStatus = "Controllo ventole non disponibile su questo PC.";
        var failed = new List<string>();
        foreach (var fan in Fans)
        {
            try
            {
                if (!_ctl.Value.WriteCurve(fan, Effective(s, fan))) failed.Add(fan.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error($"Scrittura curva {fan}", ex);
                failed.Add(fan.ToString());
            }
        }
        _applied = failed.Count < Fans.Count;
        if (s.KeepApplied && _applied) _keep.Start();
        LastStatus = failed.Count == 0
            ? $"Curve applicate alle {Fans.Count} ventole ({DateTime.Now:HH:mm:ss})."
            : $"Il firmware ha rifiutato: {string.Join(", ", failed)}.";
        if (!quiet) AppLog.Info(LastStatus);
        return LastStatus;
    }

    /// <summary>Torna alle curve di fabbrica reimpostando la modalità termica scelta.</summary>
    public string Restore(FanCurveSettings s)
    {
        _keep.Stop();
        if (!IsAvailable) return LastStatus = "Controllo ventole non disponibile su questo PC.";
        var mode = (AsusThermalMode)s.RestoreMode;
        bool ok;
        try { ok = _ctl.Value.SetThermalMode(mode); }
        catch (Exception ex) { AppLog.Error("Ripristino modalità termica", ex); ok = false; }
        _applied = !ok && _applied;
        return LastStatus = ok
            ? $"Curve di fabbrica ripristinate (modalità {ModeName(mode)})."
            : "Ripristino non riuscito: cambia modalità con Fn+F5 o da Armoury Crate.";
    }

    public static string ModeName(AsusThermalMode m) => m switch
    {
        AsusThermalMode.Turbo => "Turbo",
        AsusThermalMode.Silent => "Silenziosa",
        _ => "Bilanciata",
    };

    public void Dispose()
    {
        _keep.Stop();
        if (_applied && _cfg.RestoreOnExit) Restore(_cfg);
        if (_ctl.IsValueCreated) _ctl.Value.Dispose();
    }
}
