using System.Buffers;

namespace Telemetra.Frames;

/// <summary>Statistiche frame per il processo target (in primo piano).</summary>
public sealed class FrameMetrics
{
    public int Pid { get; set; }
    public string ProcessName { get; set; } = "";
    /// <summary>Provider ETW da cui provengono i present (DXGI, D3D9, DxgKrnl...).</summary>
    public string Source { get; set; } = "";

    /// <summary>FPS sull'ultimo secondo.</summary>
    public double Fps { get; set; }
    /// <summary>FPS medi sulla finestra statistica.</summary>
    public double AvgFps { get; set; }
    /// <summary>1% low: media del 1% dei frame più lenti, espressa in FPS.</summary>
    public double Low1 { get; set; }
    /// <summary>0.1% low: media dello 0.1% dei frame più lenti, espressa in FPS.</summary>
    public double Low01 { get; set; }
    /// <summary>Frametime medio dell'ultimo secondo (ms).</summary>
    public double FrametimeMs { get; set; }
    /// <summary>Frametime peggiore dell'ultimo secondo (ms).</summary>
    public double FrametimeMaxMs { get; set; }

    public int Frames { get; set; }
    public double WindowSeconds { get; set; }
    /// <summary>Ultimi N frametime in ordine cronologico (per il grafico).</summary>
    public double[] Graph { get; set; } = Array.Empty<double>();
}

/// <summary>Calcolo delle statistiche a partire dai timestamp di present (ms, QPC).</summary>
internal static class FrameMath
{
    /// <summary>
    /// <paramref name="ts"/> contiene n timestamp NON necessariamente ordinati: con ETW real-time
    /// i buffer per-CPU possono consegnare eventi fuori ordine, quindi si ordina sempre prima.
    /// Il buffer viene modificato (ordinato) in place.
    /// </summary>
    public static FrameMetrics? Compute(double[] ts, int n, double windowMs, int graphSamples)
    {
        if (n < 3) return null;
        Array.Sort(ts, 0, n);

        double latest = ts[n - 1];
        double windowStart = latest - windowMs;
        double secondStart = latest - 1000.0;
        int i0 = LowerBound(ts, n, windowStart);

        double[] ft = ArrayPool<double>.Shared.Rent(n);
        try
        {
            int k = 0, n1 = 0;
            double sum = 0, sum1 = 0, max1 = 0;
            for (int i = Math.Max(i0, 1); i < n; i++)
            {
                double d = ts[i] - ts[i - 1];
                if (d <= 0.01) continue; // duplicati / stesso present segnalato due volte
                ft[k++] = d;
                sum += d;
                if (ts[i] >= secondStart)
                {
                    sum1 += d;
                    n1++;
                    if (d > max1) max1 = d;
                }
            }
            if (k < 2 || sum <= 0) return null;

            int g = Math.Min(graphSamples, k);
            var graph = new double[g];
            Array.Copy(ft, k - g, graph, 0, g);

            var m = new FrameMetrics
            {
                Frames = k,
                WindowSeconds = sum / 1000.0,
                AvgFps = 1000.0 * k / sum,
                Fps = n1 > 0 ? 1000.0 * n1 / sum1 : 1000.0 * k / sum,
                FrametimeMs = n1 > 0 ? sum1 / n1 : sum / k,
                FrametimeMaxMs = n1 > 0 ? max1 : graph.Max(),
                Graph = graph,
            };

            // Ordine crescente: i frame più lenti sono in coda.
            Array.Sort(ft, 0, k);
            m.Low1 = 1000.0 / MeanOfSlowest(ft, k, Math.Max(1, k / 100));
            m.Low01 = 1000.0 / MeanOfSlowest(ft, k, Math.Max(1, k / 1000));
            return m;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(ft);
        }
    }

    private static double MeanOfSlowest(double[] sorted, int k, int count)
    {
        double s = 0;
        for (int i = k - count; i < k; i++) s += sorted[i];
        return s / count;
    }

    private static int LowerBound(double[] a, int n, double v)
    {
        int lo = 0, hi = n;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
