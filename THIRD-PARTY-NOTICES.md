# Componenti di terze parti

Telemetra HUD include i seguenti componenti open source, distribuiti con le rispettive licenze.

| Componente | Versione | Licenza | Progetto |
|---|---|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | dipendenza di LibreHardwareMonitorLib |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | dipendenza di LibreHardwareMonitorLib |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | dipendenza di LibreHardwareMonitorLib |
| HidSharp | 2.6.4 | Apache-2.0 | http://www.zer7.com/software/hidsharp |
| Mono.Posix.NETStandard | 1.0.0 | MIT | https://github.com/mono/mono |
| Microsoft.Diagnostics.Tracing.TraceEvent | 3.1.30 | MIT | https://github.com/microsoft/perfview |
| .NET Runtime / Windows Desktop | 8.0 | MIT | https://github.com/dotnet |

Le DLL native non open source incluse nel pacchetto TraceEvent (`msdia140.dll`, `KernelTraceControl.dll`)
**non** vengono distribuite: Telemetra non le utilizza.

Il driver **PawnIO** (lettura di temperature CPU e Super I/O) non è incluso: va installato a parte
dall'utente (`winget install namazso.PawnIO`).

I sorgenti dei componenti MPL-2.0 sono disponibili ai link indicati, come richiesto dalla licenza.
