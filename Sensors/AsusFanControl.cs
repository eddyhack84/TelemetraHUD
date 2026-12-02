using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Telemetra.Core;

namespace Telemetra.Sensors;

/// <summary>Ventole con curva programmabile sui notebook ASUS.</summary>
public enum AsusFan { Cpu = 0, Gpu = 1, Mid = 2 }

/// <summary>
/// Modalità termiche ASUS (valori del firmware per il dispositivo 0x00120075).
/// Impostare la modalità riporta anche le curve delle ventole a quelle di fabbrica.
/// </summary>
public enum AsusThermalMode { Balanced = 0, Turbo = 1, Silent = 2 }

/// <summary>
/// Accesso al firmware dei notebook ASUS ROG/TUF tramite il driver ACPI "ATKACPI" (lo stesso usato da
/// Armoury Crate e G-Helper): lettura delle curve ventole di fabbrica, scrittura di curve
/// personalizzate e ripristino della modalità termica.
///
/// Formato curva (16 byte): 8 temperature in °C, poi 8 velocità in % (0-100), un punto per indice.
/// Metodi ACPI: DSTS (lettura) e DEVS (scrittura), passati con IOCTL 0x0022240C.
/// </summary>
public sealed class AsusFanControl : IDisposable
{
    private const uint IoctlAtk = 0x0022240C;
    private const uint Dsts = 0x53545344; // "DSTS"
    private const uint Devs = 0x53564544; // "DEVS"
    private const uint ThermalModeDevice = 0x00120075;
    private static readonly uint[] CurveDevices = { 0x00110024, 0x00110025, 0x00110032 };
    private static readonly uint[] FanDevices = { 0x00110013, 0x00110014, 0x00110031 };

    private SafeFileHandle? _handle;
    private readonly object _lock = new();

    public bool IsAvailable { get; }
    /// <summary>Ventole che hanno una curva programmabile su questo modello.</summary>
    public IReadOnlyList<AsusFan> Fans { get; } = Array.Empty<AsusFan>();

    public AsusFanControl()
    {
        try
        {
            _handle = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (_handle.IsInvalid) { _handle = null; return; }

            var fans = new List<AsusFan>();
            foreach (AsusFan f in Enum.GetValues<AsusFan>())
            {
                bool fanPresent = (Call(Dsts, FanDevices[(int)f], 0) & 0x10000) != 0;
                if (fanPresent && FanCurve.IsPlausible(ReadRaw(f, AsusThermalMode.Balanced))) fans.Add(f);
            }
            Fans = fans;
            IsAvailable = fans.Count > 0;
            AppLog.Info($"Controllo ventole ASUS: {(IsAvailable ? string.Join(", ", fans) : "non disponibile")}");
        }
        catch (Exception ex)
        {
            AppLog.Error("Apertura ATKACPI", ex);
            _handle = null;
        }
    }

    /// <summary>Curva di fabbrica del firmware per la modalità indicata.</summary>
    public FanCurve ReadFactoryCurve(AsusFan fan, AsusThermalMode mode) => FanCurve.FromBytes(ReadRaw(fan, mode));

    private byte[] ReadRaw(AsusFan fan, AsusThermalMode mode)
    {
        // Il firmware numera le modalità in modo diverso qui: 0 bilanciata, 1 silenziosa, 2 turbo.
        uint arg = mode switch { AsusThermalMode.Turbo => 2u, AsusThermalMode.Silent => 1u, _ => 0u };
        var args = new byte[8];
        BitConverter.GetBytes(CurveDevices[(int)fan]).CopyTo(args, 0);
        BitConverter.GetBytes(arg).CopyTo(args, 4);
        var output = CallMethod(Dsts, args);
        return output.AsSpan(0, 16).ToArray();
    }

    /// <summary>Scrive una curva personalizzata. Restituisce true se il firmware la accetta.</summary>
    public bool WriteCurve(AsusFan fan, FanCurve curve)
    {
        var bytes = curve.ToBytes();
        if (bytes.All(b => b == 0)) return false;
        var args = new byte[4 + bytes.Length];
        BitConverter.GetBytes(CurveDevices[(int)fan]).CopyTo(args, 0);
        bytes.CopyTo(args, 4);
        int result = BitConverter.ToInt32(CallMethod(Devs, args), 0);
        AppLog.Info($"Curva ventola {fan} scritta: {curve} → esito {result}");
        return result == 1;
    }

    /// <summary>Imposta la modalità termica: il firmware ripristina anche le curve di fabbrica.</summary>
    public bool SetThermalMode(AsusThermalMode mode)
    {
        int result = (int)Call(Devs, ThermalModeDevice, (uint)mode);
        AppLog.Info($"Modalità termica ASUS impostata a {mode} (curve di fabbrica) → esito {result}");
        return result == 1;
    }

    /// <summary>RPM attuali (0 se la ventola è ferma o non presente).</summary>
    public int ReadRpm(AsusFan fan)
    {
        uint s = Call(Dsts, FanDevices[(int)fan], 0);
        return (s & 0x10000) != 0 ? (int)(s & 0xFFFF) * 100 : 0;
    }

    private uint Call(uint method, uint device, uint value)
    {
        var args = new byte[8];
        BitConverter.GetBytes(device).CopyTo(args, 0);
        BitConverter.GetBytes(value).CopyTo(args, 4);
        return BitConverter.ToUInt32(CallMethod(method, args), 0);
    }

    private byte[] CallMethod(uint method, byte[] args)
    {
        lock (_lock)
        {
            if (_handle == null) throw new InvalidOperationException("ATKACPI non disponibile");
            var input = new byte[8 + args.Length];
            BitConverter.GetBytes(method).CopyTo(input, 0);
            BitConverter.GetBytes((uint)args.Length).CopyTo(input, 4);
            args.CopyTo(input, 8);
            var output = new byte[20];
            uint returned = 0;
            if (!DeviceIoControl(_handle, IoctlAtk, input, (uint)input.Length, output, (uint)output.Length, ref returned, IntPtr.Zero))
                throw new IOException($"IOCTL ATKACPI fallita (errore {Marshal.GetLastWin32Error()})");
            return output;
        }
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
                                                    uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, uint inSize,
                                               byte[] outBuffer, uint outSize, ref uint returned, IntPtr overlapped);
}

/// <summary>Curva ventola a 8 punti (temperatura °C → velocità %).</summary>
public sealed class FanCurve
{
    public const int Points = 8;
    public const int MinTemp = 20, MaxTemp = 110;

    public int[] Temps { get; set; } = new int[Points];
    public int[] Percents { get; set; } = new int[Points];

    public FanCurve Clone() => new() { Temps = (int[])Temps.Clone(), Percents = (int[])Percents.Clone() };

    public static FanCurve FromBytes(byte[] b) => new()
    {
        Temps = b.Take(Points).Select(x => (int)x).ToArray(),
        Percents = b.Skip(Points).Take(Points).Select(x => (int)x).ToArray(),
    };

    public byte[] ToBytes() =>
        Temps.Select(t => (byte)Math.Clamp(t, 0, 255)).Concat(Percents.Select(p => (byte)Math.Clamp(p, 0, 100))).ToArray();

    /// <summary>Dati sensati da firmware: temperature e percentuali non decrescenti, nei limiti.</summary>
    public static bool IsPlausible(byte[] b)
    {
        if (b.Length < 16 || b.All(x => x == 0)) return false;
        for (int i = 0; i < Points; i++)
        {
            if (b[i] < 10 || b[i] > 120 || b[Points + i] > 100) return false;
            if (i > 0 && (b[i] < b[i - 1] || b[Points + i] < b[Points + i - 1])) return false;
        }
        return true;
    }

    /// <summary>Velocità % alla temperatura data, interpolata linearmente (piatta fuori dagli estremi).</summary>
    public double PercentAt(double temp)
    {
        if (temp <= Temps[0]) return Percents[0];
        for (int i = 1; i < Points; i++)
        {
            if (temp <= Temps[i])
            {
                double span = Temps[i] - Temps[i - 1];
                return span <= 0 ? Percents[i] : Percents[i - 1] + (Percents[i] - Percents[i - 1]) * (temp - Temps[i - 1]) / span;
            }
        }
        return Percents[Points - 1];
    }

    /// <summary>
    /// Rende la curva valida per il firmware: temperature e velocità non decrescenti, nei limiti.
    /// Con <paramref name="floor"/> nessun punto scende sotto quella curva (limite di sicurezza).
    /// </summary>
    public FanCurve Sanitized(FanCurve? floor)
    {
        var c = Clone();
        for (int i = 0; i < Points; i++)
        {
            c.Temps[i] = Math.Clamp(c.Temps[i], MinTemp, MaxTemp);
            if (i > 0 && c.Temps[i] < c.Temps[i - 1]) c.Temps[i] = c.Temps[i - 1];
            c.Percents[i] = Math.Clamp(c.Percents[i], 0, 100);
            if (floor != null) c.Percents[i] = Math.Max(c.Percents[i], (int)Math.Ceiling(floor.PercentAt(c.Temps[i])));
            if (i > 0 && c.Percents[i] < c.Percents[i - 1]) c.Percents[i] = c.Percents[i - 1];
        }
        return c;
    }

    public override string ToString() =>
        string.Join(" ", Enumerable.Range(0, Points).Select(i => $"{Temps[i]}°{Percents[i]}%"));
}
