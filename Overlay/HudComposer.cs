using Telemetra.Core;
using Telemetra.Frames;
using Telemetra.Sensors;

namespace Telemetra.Overlay;

/// <summary>
/// Trasforma snapshot sensori + statistiche frame nelle righe dell'HUD secondo layout e metriche attive.
/// Tutti i numeri hanno larghezza fissa (padding) così, con font monospazio, l'overlay non "balla".
/// Gira sul thread UI con cultura invariante (punto decimale).
/// </summary>
public static class HudComposer
{
    public static List<HudRow> Compose(HudSettings cfg, SensorSnapshot? hw, FrameMetrics? fm,
                                       string? sensorStatus, string? fpsStatus)
    {
        var m = cfg.Metrics;
        var th = cfg.Thresholds;
        bool detailed = cfg.Layout == HudLayout.Detailed;
        bool horizontal = cfg.Layout == HudLayout.Horizontal;
        var rows = new List<HudRow>(20);

        // ---------------------------------------------------------------- FPS
        if (m.Fps || m.FpsLows || m.Frametime)
        {
            var r = new HudRow("FPS");
            if (fm != null)
            {
                if (m.Fps) r.Add($"{fm.Fps,4:0}", HudTone.Accent);
                if (m.Fps && detailed) r.Add($"avg{fm.AvgFps,4:0}");
                if (m.FpsLows)
                {
                    r.Add($"1%{fm.Low1,4:0}", LowTone(fm.Low1, fm.AvgFps));
                    r.Add($".1%{fm.Low01,4:0}", LowTone(fm.Low01, fm.AvgFps));
                }
                if (m.Frametime) r.Add($"{fm.FrametimeMs,5:0.0}ms");
            }
            else
            {
                r.Add(fpsStatus ?? "in attesa di frame…", fpsStatus != null ? HudTone.Warn : HudTone.Dim);
            }
            rows.Add(r);
        }

        if (detailed && m.FrametimeGraph && fm != null)
        {
            var g = new HudRow("FT", HudRowKind.Graph) { Series = fm.Graph };
            g.Add($"max{fm.FrametimeMaxMs,6:0.0}ms", HudTone.Dim);
            rows.Add(g);
        }

        // ---------------------------------------------------------------- GPU
        if (hw?.Gpu is { } gpu)
        {
            if (detailed) rows.Add(Header(gpu.Name));

            var r = new HudRow("GPU");
            if (m.GpuLoad) r.Add(Pct(gpu.Load));
            if (m.GpuTemp) r.Add(Temp(gpu.CoreTemp), TempTone(gpu.CoreTemp, th.GpuTempWarn, th.GpuTempCrit));
            if (m.GpuHotspot && gpu.HotspotTemp.HasValue)
                r.Add("HS" + Temp(gpu.HotspotTemp), TempTone(gpu.HotspotTemp, th.HotspotWarn, th.HotspotCrit));
            if (m.GpuMemTemp && gpu.MemTemp.HasValue)
                r.Add("MJ" + Temp(gpu.MemTemp), TempTone(gpu.MemTemp, th.MemTempWarn, th.MemTempCrit));
            if (!detailed && m.GpuClocks) r.Add(Mhz(gpu.CoreClock));
            if (!detailed && m.GpuPower) r.Add(Watt(gpu.Power));
            if (m.GpuLoad && !horizontal) { r.Bar = (gpu.Load ?? 0) / 100.0; r.BarTone = HudTone.Accent; }
            if (r.Cells.Count > 0) rows.Add(r);

            if (detailed && (m.GpuClocks || m.GpuPower))
            {
                var c = new HudRow("CLK");
                if (m.GpuClocks)
                {
                    c.Add(Mhz(gpu.CoreClock));
                    c.Add("MEM" + Mhz(gpu.MemClock), HudTone.Dim);
                }
                if (m.GpuPower) c.Add(Watt(gpu.Power));
                rows.Add(c);
            }

            if (m.GpuVram && gpu.VramUsedMb.HasValue)
            {
                var v = new HudRow("VRAM");
                double used = gpu.VramUsedMb.Value / 1024.0;
                if (gpu.VramTotalMb is float totalMb && totalMb > 0)
                {
                    double total = totalMb / 1024.0;
                    double pct = used / total * 100.0;
                    v.Add(Gb(used, total));
                    v.Add($"{pct,3:0}%", HudTone.Dim);
                    if (!horizontal) { v.Bar = pct / 100.0; v.BarTone = pct >= 95 ? HudTone.Crit : pct >= 85 ? HudTone.Warn : HudTone.Accent; }
                }
                else
                {
                    v.Add($"{used,4:0.0}GB");
                }
                rows.Add(v);
            }

            if (m.GpuFan && (gpu.FanRpm.HasValue || gpu.FanPercent.HasValue))
            {
                var f = new HudRow("GFAN");
                f.Add(gpu.FanRpm.HasValue ? Rpm(gpu.FanRpm.Value) : "   --rpm");
                if (gpu.FanPercent.HasValue) f.Add(Pct(gpu.FanPercent), HudTone.Dim);
                rows.Add(f);
            }
        }

        // ---------------------------------------------------------------- CPU
        if (hw?.Cpu is { } cpu)
        {
            if (detailed) rows.Add(Header(cpu.Name));

            var r = new HudRow("CPU");
            if (m.CpuLoad) r.Add(Pct(cpu.Load));
            if (m.CpuTemp) r.Add(Temp(cpu.Temp), TempTone(cpu.Temp, th.CpuTempWarn, th.CpuTempCrit));
            if (!detailed && m.CpuClock) r.Add(Mhz(cpu.ClockAvg));
            if (m.CpuPower) r.Add(Watt(cpu.Power));
            if (!detailed && m.CpuVcore && cpu.Vcore.HasValue) r.Add($"{cpu.Vcore.Value:0.000}V", HudTone.Dim);
            if (m.CpuLoad && !horizontal)
            {
                double load = cpu.Load ?? 0;
                r.Bar = load / 100.0;
                r.BarTone = load >= th.CpuLoadCrit ? HudTone.Crit : load >= th.CpuLoadWarn ? HudTone.Warn : HudTone.Accent;
            }
            if (r.Cells.Count > 0) rows.Add(r);

            if (detailed && (m.CpuClock || m.CpuVcore))
            {
                var c = new HudRow("CLK");
                if (m.CpuClock)
                {
                    c.Add(Mhz(cpu.ClockAvg));
                    c.Add("max" + Mhz(cpu.ClockMax), HudTone.Dim);
                }
                if (m.CpuVcore && cpu.Vcore.HasValue) c.Add($"{cpu.Vcore.Value:0.000}V", HudTone.Dim);
                if (c.Cells.Count > 0) rows.Add(c);
            }

            if (detailed && m.CpuPerCore && cpu.CoreLoads.Length > 0)
            {
                var series = new double[cpu.CoreLoads.Length];
                float max = 0;
                for (int i = 0; i < series.Length; i++)
                {
                    series[i] = cpu.CoreLoads[i];
                    if (cpu.CoreLoads[i] > max) max = cpu.CoreLoads[i];
                }
                var cb = new HudRow("CORE", HudRowKind.CoreBars) { Series = series };
                cb.Add($"{series.Length,2}c  max{max,4:0}%", HudTone.Dim);
                rows.Add(cb);
            }
        }

        // ---------------------------------------------------------------- RAM
        if (m.Ram && hw != null && hw.Ram.TotalGb > 0)
        {
            var ram = hw.Ram;
            var r = new HudRow("RAM");
            r.Add(Gb(ram.UsedGb, ram.TotalGb));
            r.Add($"{ram.Percent,3:0}%", HudTone.Dim);
            if (!horizontal)
            {
                r.Bar = ram.Percent / 100.0;
                r.BarTone = ram.Percent >= 90 ? HudTone.Crit : ram.Percent >= 80 ? HudTone.Warn : HudTone.Accent;
            }
            rows.Add(r);
        }

        // ---------------------------------------------------------------- Ventole case/AIO
        if (m.SystemFans && hw != null && hw.Fans.Count > 0)
        {
            if (detailed)
            {
                foreach (var f in hw.Fans)
                {
                    var r = new HudRow(Short(f.Name, 6)) { LabelTone = HudTone.Dim };
                    r.Add(Rpm(f.Rpm));
                    if (f.Percent.HasValue)
                    {
                        r.Add(Pct(f.Percent), HudTone.Dim);
                        r.Bar = f.Percent.Value / 100.0;
                        r.BarTone = HudTone.Good;
                    }
                    rows.Add(r);
                }
            }
            else
            {
                var r = new HudRow("FANS");
                foreach (var f in hw.Fans) r.Add($"{Short(f.Name, 7)}{f.Rpm,5:0}");
                rows.Add(r);
            }
        }

        // ---------------------------------------------------------------- sensori personalizzati
        if (hw != null && hw.Custom.Count > 0)
        {
            if (horizontal)
            {
                var r = new HudRow("SENS");
                foreach (var c in hw.Custom) r.Add($"{Short(c.Label, 10)} {SensorUnits.Format(c.Value, c.Unit)}");
                rows.Add(r);
            }
            else
            {
                foreach (var c in hw.Custom)
                {
                    var r = new HudRow(Short(c.Label, 6)) { LabelTone = HudTone.Dim };
                    r.Add(SensorUnits.Format(c.Value, c.Unit), c.Value.HasValue ? HudTone.Normal : HudTone.Dim);
                    if (c.Label.Length > 6) r.Add(Short(c.Label, 18), HudTone.Dim);
                    rows.Add(r);
                }
            }
        }

        // ---------------------------------------------------------------- stato / footer
        if (hw == null)
            rows.Add(new HudRow("HW").Add(sensorStatus ?? "avvio sensori…", HudTone.Dim));
        else if (sensorStatus != null)
            rows.Add(new HudRow("HW").Add(sensorStatus, HudTone.Warn));

        if (detailed && m.ProcessInfo && fm != null)
        {
            rows.Add(new HudRow("")
                .Add(Short(fm.ProcessName, 22), HudTone.Dim)
                .Add(fm.Source, HudTone.Dim)
                .Add($"{fm.Frames}fr/{fm.WindowSeconds:0}s", HudTone.Dim));
        }

        return rows;
    }

    // ---------------------------------------------------------------- formattazione a larghezza fissa

    private static HudRow Header(string name) => new HudRow("").Add(Short(name, 36), HudTone.Dim);

    private static string Pct(float? v) => v.HasValue ? $"{v.Value,3:0}%" : " --%";
    private static string Temp(float? v) => v.HasValue ? $"{v.Value,3:0}°C" : " --°C";
    private static string Mhz(float? v) => v.HasValue ? $"{v.Value,5:0}MHz" : "   --MHz";
    private static string Watt(float? v) => v.HasValue ? $"{v.Value,4:0}W" : "  --W";
    private static string Rpm(float v) => $"{v,5:0}rpm";
    private static string Gb(double used, double total) => $"{used,4:0.0}/{total:0.0}GB";
    private static string Short(string s, int max) => s.Length <= max ? s : s[..max];

    private static HudTone TempTone(float? v, double warn, double crit) =>
        !v.HasValue ? HudTone.Dim : v >= crit ? HudTone.Crit : v >= warn ? HudTone.Warn : HudTone.Normal;

    /// <summary>Low molto distanti dalla media = stuttering.</summary>
    private static HudTone LowTone(double low, double avg)
    {
        if (avg <= 0) return HudTone.Normal;
        double ratio = low / avg;
        return ratio < 0.5 ? HudTone.Crit : ratio < 0.7 ? HudTone.Warn : HudTone.Normal;
    }
}
