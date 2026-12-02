<#
.SYNOPSIS
  Verifica dall'esterno che le ventole disegnate nella Dashboard girino alla velocità corretta.

.DESCRIPTION
  Misura la rotazione SUI PIXEL DELLO SCHERMO, senza fidarsi dell'app:
    1. legge da telemetra.log posizione a schermo e scala (1:N) di ogni ventola
       (righe "Autoverifica ventola", scritte dall'app ogni 30 s con la Dashboard visibile);
    2. cattura in sequenza la zona della ventola, con l'orario preciso di ogni cattura;
    3. per ogni coppia di immagini cerca l'angolo che sovrappone meglio le pale (passo 0,25°);
    4. velocità misurata = angolo totale / tempo totale;
    5. la confronta con la velocità attesa = RPM reali × 6 / N, con gli RPM letti direttamente
       dal firmware ASUS (WMI) durante la misura, quindi in modo indipendente dall'app.

  -Reference collauda il metodo su una ventola di prova che gira a 300°/s noti.

.EXAMPLE
  .\tools\verify-fans.ps1
  .\tools\verify-fans.ps1 -Reference
#>
param(
    [switch]$Reference,
    [int]$Frames = 80,
    # Cartella dove salvare alcuni fotogrammi catturati (diagnostica).
    [string]$DebugDir = ''
)

$ErrorActionPreference = 'Stop'

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

public static class FanMeter
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);

    public static int[] ClientRectOnScreen(IntPtr h)
    {
        RECT r; GetClientRect(h, out r);
        POINT p = new POINT(); ClientToScreen(h, ref p);
        return new int[] { p.X, p.Y, r.R - r.L, r.B - r.T };
    }

    /// Cattura n immagini in scala di grigi della zona quadrata (x, y, size) con timestamp in secondi.
    public static byte[][] Capture(int x, int y, int size, int n, out double[] times)
    {
        var imgs = new byte[n][];
        times = new double[n];
        var sw = Stopwatch.StartNew();
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp))
        {
            for (int i = 0; i < n; i++)
            {
                g.CopyFromScreen(x, y, 0, 0, new Size(size, size));
                times[i] = sw.Elapsed.TotalSeconds;
                imgs[i] = Gray(bmp);
                System.Threading.Thread.Sleep(15);
            }
        }
        return imgs;
    }

    public static void SavePng(byte[] g, int size, string path)
    {
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) { int v = g[y * size + x]; bmp.SetPixel(x, y, Color.FromArgb(255, v, v, v)); }
            bmp.Save(path, ImageFormat.Png);
        }
    }

    static byte[] Gray(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var raw = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, raw, 0, raw.Length);
        bmp.UnlockBits(data);
        var g = new byte[w * h];
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
            {
                int o = yy * data.Stride + xx * 4;
                g[yy * w + xx] = (byte)((raw[o] * 29 + raw[o + 1] * 150 + raw[o + 2] * 77) >> 8);
            }
        return g;
    }

    /// Angolo (gradi, senso orario a schermo) che porta a su b, cercato in [0, maxDeg).
    /// Confronta solo la corona delle pale (esclude mozzo e telaio fissi).
    public static double BestAngle(byte[] a, byte[] b, int size, double maxDeg, double step)
    {
        double c = (size - 1) / 2.0, R = size / 2.0;
        double r0 = R * 0.33, r1 = R * 0.80;
        double best = 0, bestErr = double.MaxValue;
        int count = (int)(maxDeg / step);
        var errs = new double[count];
        for (int k = 0; k < count; k++)
        {
            double ang = -k * step * Math.PI / 180; // campiona a ruotato all'indietro
            double cs = Math.Cos(ang), sn = Math.Sin(ang), err = 0;
            for (int y = 0; y < size; y += 1)
                for (int x = 0; x < size; x += 1)
                {
                    double dx = x - c, dy = y - c, d2 = dx * dx + dy * dy;
                    if (d2 < r0 * r0 || d2 > r1 * r1) continue;
                    int sx = (int)Math.Round(c + dx * cs - dy * sn), sy = (int)Math.Round(c + dx * sn + dy * cs);
                    if (sx < 0 || sy < 0 || sx >= size || sy >= size) continue;
                    double diff = a[sy * size + sx] - b[y * size + x];
                    err += diff * diff;
                }
            errs[k] = err;
            if (err < bestErr) { bestErr = err; best = k; }
        }
        // Raffinamento sub-passo con una parabola sui tre punti attorno al minimo.
        int i0 = (int)best;
        if (i0 > 0 && i0 < count - 1)
        {
            double e0 = errs[i0 - 1], e1 = errs[i0], e2 = errs[i0 + 1], den = e0 - 2 * e1 + e2;
            if (den > 0) best = i0 + 0.5 * (e0 - e2) / den;
        }
        return best * step;
    }

    /// Velocità media in gradi/s su tutta la sequenza (somma delle rotazioni tra catture consecutive).
    public static double Speed(byte[][] imgs, double[] t, int size, out string detail)
    {
        double total = 0;
        var sb = new StringBuilder();
        for (int i = 1; i < imgs.Length; i++)
        {
            double d = BestAngle(imgs[i - 1], imgs[i], size, 45, 0.25);
            total += d;
            if (i <= 6) sb.AppendFormat("{0:0.0}° in {1:0}ms; ", d, (t[i] - t[i - 1]) * 1000);
        }
        detail = sb.ToString();
        return total / (t[t.Length - 1] - t[0]);
    }
}
'@

[FanMeter]::SetProcessDPIAware() | Out-Null
$inv = [Globalization.CultureInfo]::InvariantCulture

function Measure-Fan([string]$name, [int]$x, [int]$y, [int]$size, [double]$expected) {
    $times = $null
    $imgs = [FanMeter]::Capture($x, $y, $size, $Frames, [ref]$times)
    if ($DebugDir) {
        New-Item -ItemType Directory -Force $DebugDir | Out-Null
        foreach ($i in 0, 1, 2) { [FanMeter]::SavePng($imgs[$i], $size, (Join-Path $DebugDir ("{0}_{1}.png" -f ($name -replace '[^\w]', '_'), $i))) }
    }
    $detail = $null
    $speed = [FanMeter]::Speed($imgs, $times, $size, [ref]$detail)
    $err = if ($expected -gt 0) { ($speed - $expected) / $expected * 100 } else { 0 }
    $ok = [Math]::Abs($err) -le 8
    [pscustomobject]@{
        Ventola        = $name
        'Attesi °/s'   = [Math]::Round($expected, 1)
        'Misurati °/s' = [Math]::Round($speed, 1)
        'Errore %'     = [Math]::Round($err, 1)
        Esito          = if ($ok) { 'OK' } else { 'DIFFERENTE' }
        Campioni       = $detail
    }
}

if ($Reference) {
    # Ventola di prova: 7 pale, 300°/s esatti calcolati dall'orologio (non dai frame).
    $ref = @'
Add-Type -AssemblyName PresentationFramework
$w = New-Object Windows.Window
$w.Title = 'FanRef'; $w.Width = 220; $w.Height = 240; $w.Left = 300; $w.Top = 200; $w.Background = 'Black'; $w.Topmost = $true
$c = New-Object Windows.Controls.Canvas
$geo = New-Object Windows.Media.StreamGeometry
$ctx = $geo.Open()
for ($i = 0; $i -lt 7; $i++) {
  $a = $i * 2 * [Math]::PI / 7
  $ctx.BeginFigure((New-Object Windows.Point (20*[Math]::Cos($a-0.25)), (20*[Math]::Sin($a-0.25))), $true, $true)
  $ctx.LineTo((New-Object Windows.Point (85*[Math]::Cos($a)), (85*[Math]::Sin($a))), $true, $false)
  $ctx.LineTo((New-Object Windows.Point (85*[Math]::Cos($a+0.35)), (85*[Math]::Sin($a+0.35))), $true, $false)
  $ctx.LineTo((New-Object Windows.Point (20*[Math]::Cos($a+0.2)), (20*[Math]::Sin($a+0.2))), $true, $false)
}
$ctx.Close()
$p = New-Object Windows.Shapes.Path
$p.Data = $geo; $p.Fill = 'DeepSkyBlue'
$rot = New-Object Windows.Media.RotateTransform
$tg = New-Object Windows.Media.TransformGroup
$tg.Children.Add($rot); $tg.Children.Add((New-Object Windows.Media.TranslateTransform 102, 100))
$p.RenderTransform = $tg
[void]$c.Children.Add($p)
$w.Content = $c
$sw = [Diagnostics.Stopwatch]::StartNew()
[Windows.Media.CompositionTarget]::add_Rendering({ $rot.Angle = (300 * $sw.Elapsed.TotalSeconds) % 360 })
$t = New-Object Windows.Threading.DispatcherTimer
$t.Interval = [TimeSpan]::FromSeconds(15); $t.Add_Tick({ $w.Close() }); $t.Start()
[void]$w.ShowDialog()
'@
    $tmp = Join-Path $env:TEMP 'telemetra-fanref.ps1'
    Set-Content $tmp $ref -Encoding utf8
    $proc = Start-Process powershell -ArgumentList "-STA -NoProfile -ExecutionPolicy Bypass -File `"$tmp`"" -PassThru
    $h = [IntPtr]::Zero
    for ($i = 0; $i -lt 40 -and $h -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 500
        $h = [FanMeter]::FindWindow([NullString]::Value, 'FanRef')
    }
    Start-Sleep 1 # primo rendering
    if ($h -eq [IntPtr]::Zero) { throw 'Finestra di riferimento non trovata.' }
    $r = [FanMeter]::ClientRectOnScreen($h)
    # Il centro della ventola è a (102,100) DIP nel client: lo convertiamo con la scala reale del client.
    $scale = $r[2] / 204.0
    $size = [int](180 * $scale)
    $cx = $r[0] + [int](102 * $scale); $cy = $r[1] + [int](100 * $scale)
    Measure-Fan 'Riferimento (300°/s)' ($cx - [int]($size / 2)) ($cy - [int]($size / 2)) $size 300 | Format-List
    Stop-Process -Id $proc.Id -ErrorAction SilentlyContinue
    return
}

# ---------------------------------------------------------------- ventole della Dashboard
$log = Join-Path $env:LOCALAPPDATA 'TelemetraHUD\telemetra.log'
$rx = 'Autoverifica ventola "(?<label>[^"]+)": (?<rpm>\d+) rpm medi, attesi (?<exp>[\d.]+).*scala 1:(?<ratio>\d+) \| schermo (?<x>-?\d+),(?<y>-?\d+) (?<w>\d+)x(?<h>\d+)'
$lines = Get-Content $log -Tail 400 | Where-Object { $_ -match $rx }
if (-not $lines) { throw 'Nessuna riga "Autoverifica ventola" nel log: avvia la Dashboard e aspetta 30 secondi.' }

$fans = @{}
foreach ($l in $lines) { if ($l -match $rx) { $fans[$Matches.label] = $Matches.Clone() } }

# RPM indipendenti dal firmware ASUS (stessa sorgente dell'app, ma letti da questo script).
$asusIds = @{ 'CPU Fan' = 0x00110013; 'GPU Fan' = 0x00110014; 'Mid Fan' = 0x00110031 }
$atk = $null
try { $atk = Get-CimInstance -Namespace root\wmi -ClassName AsusAtkWmi_WMNB | Select-Object -First 1 } catch { }
function Read-AsusRpm([string]$label) {
    $key = $asusIds.Keys | Where-Object { $label -like "$_*" } | Select-Object -First 1
    if (-not $atk -or -not $key) { return $null }
    $s = (Invoke-CimMethod -InputObject $atk -MethodName DSTS -Arguments @{ Device_ID = [uint32]$asusIds[$key] }).device_status
    if (($s -band 0x10000) -eq 0) { return $null }
    return ($s -band 0xFFFF) * 100
}

$results = foreach ($f in $fans.Values) {
    $x = [int]$f.x; $y = [int]$f.y; $w = [int]$f.w; $h = [int]$f.h
    $size = [Math]::Min($w, $h)
    $ratio = [double]::Parse($f.ratio, $inv)
    $before = Read-AsusRpm $f.label
    $r = Measure-Fan $f.label ($x + [int](($w - $size) / 2)) ($y + [int](($h - $size) / 2)) $size 0
    $after = Read-AsusRpm $f.label
    $rpm = if ($null -ne $before -and $null -ne $after) { ($before + $after) / 2.0 } else { [double]$f.rpm }
    $expected = $rpm * 6 / $ratio
    $err = if ($expected -gt 0) { ($r.'Misurati °/s' - $expected) / $expected * 100 } else { 0 }
    $r.'Attesi °/s' = [Math]::Round($expected, 1)
    $r.'Errore %' = [Math]::Round($err, 1)
    $r.Esito = if ([Math]::Abs($err) -le 8) { 'OK' } else { 'DIFFERENTE' }
    $r | Add-Member -NotePropertyName RPM -NotePropertyValue ("{0:0} ({1})" -f $rpm, $(if ($null -ne $before) { 'firmware' } else { 'log' }))
    $r | Add-Member -NotePropertyName Scala -NotePropertyValue "1:$($f.ratio)"
    $r
}
$results | Format-Table Ventola, RPM, Scala, 'Attesi °/s', 'Misurati °/s', 'Errore %', Esito -AutoSize
