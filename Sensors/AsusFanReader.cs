using System.Management;
using Telemetra.Core;

namespace Telemetra.Sensors;

/// <summary>
/// Ventole dei notebook ASUS (ROG / TUF / Zephyrus / Strix) lette dal firmware tramite l'interfaccia
/// ACPI "ATK" esposta in WMI (root\wmi : AsusAtkWmi_WMNB, metodo DSTS). È la stessa sorgente usata da
/// Armoury Crate e G-Helper: sola lettura, nessun driver aggiuntivo.
///
/// DSTS restituisce 0x0001xxxx se il dispositivo esiste; i 16 bit bassi sono gli RPM / 100.
/// Su PC non ASUS la classe WMI non esiste e il lettore si disattiva al primo tentativo.
/// Va usato da un solo thread (il thread di polling dei sensori).
/// </summary>
internal sealed class AsusFanReader : IDisposable
{
    private static readonly (uint Id, string Label)[] Devices =
    {
        (0x00110013, "CPU Fan"),
        (0x00110014, "GPU Fan"),
        (0x00110031, "Mid Fan"),
    };

    private ManagementObject? _atk;
    private bool _unavailable;
    private (uint Id, string Label)[] _present = Array.Empty<(uint, string)>();

    public bool IsAvailable => !_unavailable && _atk != null;

    /// <summary>Legge le ventole presenti. Restituisce una lista vuota se l'interfaccia ATK non c'è.</summary>
    public IReadOnlyList<(string Label, float Rpm)> Read()
    {
        if (_unavailable) return Array.Empty<(string, float)>();
        try
        {
            if (_atk == null && !Open()) return Array.Empty<(string, float)>();

            var list = new List<(string, float)>(_present.Length);
            foreach (var (id, label) in _present)
            {
                if (TryDsts(id, out uint status) && (status & 0x10000) != 0)
                    list.Add((label, (status & 0xFFFF) * 100f));
            }
            return list;
        }
        catch (Exception ex)
        {
            AppLog.Error("Lettura ventole ASUS", ex);
            _unavailable = true;
            Dispose();
            return Array.Empty<(string, float)>();
        }
    }

    private bool Open()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AsusAtkWmi_WMNB");
            _atk = searcher.Get().OfType<ManagementObject>().FirstOrDefault();
        }
        catch (ManagementException)
        {
            _atk = null; // classe inesistente: non è un notebook ASUS
        }

        if (_atk == null)
        {
            _unavailable = true;
            return false;
        }

        _present = Devices.Where(d => TryDsts(d.Id, out uint s) && (s & 0x10000) != 0).ToArray();
        AppLog.Info($"Ventole ASUS ATK: {(_present.Length == 0 ? "nessuna" : string.Join(", ", _present.Select(p => p.Label)))}");
        if (_present.Length == 0)
        {
            _unavailable = true;
            Dispose();
            return false;
        }
        return true;
    }

    private bool TryDsts(uint deviceId, out uint status)
    {
        status = 0;
        using var inParams = _atk!.GetMethodParameters("DSTS");
        inParams["Device_ID"] = deviceId;
        using var outParams = _atk.InvokeMethod("DSTS", inParams, null);
        if (outParams?["device_status"] is not uint s) return false;
        status = s;
        return true;
    }

    public void Dispose()
    {
        _atk?.Dispose();
        _atk = null;
    }
}
