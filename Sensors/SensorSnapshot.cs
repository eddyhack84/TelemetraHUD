namespace Telemetra.Sensors;

/// <summary>Fotografia immutabile dei sensori: scritta dal thread di polling, letta dalla UI.</summary>
public sealed class SensorSnapshot
{
    public GpuReading? Gpu { get; init; }
    public CpuReading? Cpu { get; init; }
    public RamReading Ram { get; init; }
    public IReadOnlyList<FanReading> Fans { get; init; } = Array.Empty<FanReading>();
    /// <summary>Sensori scelti dall'utente, nello stesso ordine della config.</summary>
    public IReadOnlyList<CustomReading> Custom { get; init; } = Array.Empty<CustomReading>();
}

/// <summary>Valore di un sensore personalizzato. Value null = sensore non trovato o senza lettura.</summary>
public readonly record struct CustomReading(string Id, string Label, float? Value, string Unit, string Kind);

/// <summary>Ventola controllabile via software (sensore "Control" di LHM con IControl).</summary>
public sealed record ControlInfo(string Id, string Name, string Hardware, float? Percent, float Min, float Max);

/// <summary>Voce del catalogo di tutti i sensori (per il selettore nelle impostazioni).</summary>
public sealed record SensorInfo(string Id, string Hardware, string Kind, string Name, string Unit, float? Value);

/// <summary>Unità di misura e formattazione per tipo di sensore LHM.</summary>
public static class SensorUnits
{
    public static string For(string kind) => kind switch
    {
        "Temperature" => "°C",
        "Load" or "Control" or "Level" or "Humidity" => "%",
        "Clock" => "MHz",
        "Power" => "W",
        "Voltage" => "V",
        "Current" => "A",
        "Fan" => "rpm",
        "Flow" => "L/h",
        "Data" => "GB",
        "SmallData" => "MB",
        "Throughput" => "B/s",
        "Frequency" => "Hz",
        "Energy" => "mWh",
        "Noise" => "dBA",
        "TimeSpan" => "s",
        _ => "",
    };

    /// <summary>Valore formattato a larghezza contenuta, con unità leggibile (B/s → KB/s, MB/s...).</summary>
    public static string Format(float? value, string unit)
    {
        if (value is not float v || !float.IsFinite(v)) return "--" + (unit.Length > 0 ? unit : "");
        if (unit == "B/s")
        {
            double b = v;
            string[] u = { "B/s", "KB/s", "MB/s", "GB/s" };
            int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return $"{b:0.0}{u[i]}";
        }
        string num = unit switch
        {
            "V" => v.ToString("0.000"),
            "A" or "GB" => v.ToString("0.0"),
            _ => Math.Abs(v) >= 100 ? v.ToString("0") : v.ToString("0.#"),
        };
        return num + unit;
    }
}

public sealed class GpuReading
{
    public string Name { get; init; } = "";
    public float? CoreTemp { get; init; }
    public float? HotspotTemp { get; init; }
    public float? MemTemp { get; init; }
    public float? Load { get; init; }
    public float? CoreClock { get; init; }
    public float? MemClock { get; init; }
    public float? Power { get; init; }
    public float? VramUsedMb { get; init; }
    public float? VramTotalMb { get; init; }
    public float? FanRpm { get; init; }
    public float? FanPercent { get; init; }
}

public sealed class CpuReading
{
    public string Name { get; init; } = "";
    public float? Temp { get; init; }
    public float? Load { get; init; }
    public float? Power { get; init; }
    public float? ClockAvg { get; init; }
    public float? ClockMax { get; init; }
    public float? Vcore { get; init; }
    /// <summary>Carico per core fisico (media dei thread SMT dello stesso core), 0-100.</summary>
    public float[] CoreLoads { get; init; } = Array.Empty<float>();
}

public readonly record struct RamReading(double UsedGb, double TotalGb, double Percent);

public readonly record struct FanReading(string Name, float Rpm, float? Percent);
