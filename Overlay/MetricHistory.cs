namespace Telemetra.Overlay;

/// <summary>
/// Storico a finestra mobile delle metriche mostrate nei grafici della dashboard.
/// Un ring buffer per chiave; i campioni mancanti (sensore assente) sono NaN e
/// interrompono la linea invece di disegnare uno zero finto. Solo thread UI.
/// </summary>
public sealed class MetricHistory
{
    private readonly Dictionary<string, Ring> _series = new();
    private int _capacity = 120;

    public void SetCapacity(int samples)
    {
        samples = Math.Clamp(samples, 10, 4000);
        if (samples == _capacity) return;
        _capacity = samples;
        foreach (var r in _series.Values) r.Resize(samples);
    }

    public void Push(string key, double? value)
    {
        if (!_series.TryGetValue(key, out var ring)) _series[key] = ring = new Ring(_capacity);
        ring.Push(value ?? double.NaN);
    }

    /// <summary>Copia ordinata dal più vecchio al più recente (null se la chiave non esiste).</summary>
    public double[]? Get(string key) => _series.TryGetValue(key, out var r) ? r.ToArray() : null;

    /// <summary>Elimina le serie non più alimentate (es. sensori personalizzati rimossi).</summary>
    public void Retain(IEnumerable<string> keys)
    {
        var keep = new HashSet<string>(keys);
        foreach (var k in _series.Keys.Where(k => !keep.Contains(k)).ToList()) _series.Remove(k);
    }

    private sealed class Ring
    {
        private double[] _buf;
        private int _head, _count;

        public Ring(int capacity) => _buf = new double[capacity];

        public void Push(double v)
        {
            _buf[_head] = v;
            _head = (_head + 1) % _buf.Length;
            if (_count < _buf.Length) _count++;
        }

        public double[] ToArray()
        {
            var a = new double[_count];
            int start = (_head - _count + _buf.Length) % _buf.Length;
            for (int i = 0; i < _count; i++) a[i] = _buf[(start + i) % _buf.Length];
            return a;
        }

        public void Resize(int capacity)
        {
            var data = ToArray();
            _buf = new double[capacity];
            _head = _count = 0;
            foreach (var v in data.Skip(Math.Max(0, data.Length - capacity))) Push(v);
        }
    }
}
