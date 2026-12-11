<#
.SYNOPSIS
    Reports whether the main window is actually drawing the ChatGPT page or just black.

.DESCRIPTION
    Diagnostic helper for "the page appears for a moment and then the window goes black".
    Parks the window on screen, then samples the browser area from the desktop once a second
    and prints the mean brightness and how many distinct colours are present. A window that
    has gone black collapses to near-zero brightness and a handful of colours.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path $env:TEMP 'igb-probe\InterviewGptBridge.exe'),
    [int] $Samples = 12
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

if (-not ('PixelNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class PixelNative
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
}
'@
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id)"
Start-Sleep -Seconds 10

function Get-MainWindow([int] $ProcessId) {
    $script:foundHwnd = [IntPtr]::Zero
    $callback = [PixelNative+EnumWindowsProc] {
        param([IntPtr] $hwnd, [IntPtr] $lParam)
        [uint32] $owner = 0
        [void][PixelNative]::GetWindowThreadProcessId($hwnd, [ref] $owner)
        if ($owner -eq $ProcessId -and [PixelNative]::IsWindowVisible($hwnd)) {
            $rect = New-Object PixelNative+RECT
            [void][PixelNative]::GetWindowRect($hwnd, [ref] $rect)
            if (($rect.Right - $rect.Left) -gt 900) { $script:foundHwnd = $hwnd }
        }
        return $true
    }
    [void][PixelNative]::EnumWindows($callback, [IntPtr]::Zero)
    return $script:foundHwnd
}

try {
    $hwnd = Get-MainWindow $proc.Id
    if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }

    [void][PixelNative]::SetWindowPos($hwnd, [PixelNative]::HWND_TOP, 40, 30, 0, 0,
        ([PixelNative]::SWP_NOSIZE -bor [PixelNative]::SWP_SHOWWINDOW))
    Start-Sleep -Milliseconds 800

    $layeredFlag = 0x00080000
    for ($i = 0; $i -lt $Samples; $i++) {
        $rect = New-Object PixelNative+RECT
        [void][PixelNative]::GetWindowRect($hwnd, [ref] $rect)

        # Sample well inside the window so the frame and title bar are excluded.
        $x = $rect.Left + 40
        $y = $rect.Top + 120
        $w = [Math]::Min(600, $rect.Right - $x - 40)
        $h = [Math]::Min(400, $rect.Bottom - $y - 40)
        if ($w -le 0 -or $h -le 0) { Write-Host 'window is off screen'; break }

        $bitmap = New-Object System.Drawing.Bitmap($w, $h)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($w, $h)))
        $graphics.Dispose()

        $total = 0.0
        $colors = New-Object 'System.Collections.Generic.HashSet[int]'
        for ($py = 0; $py -lt $h; $py += 8) {
            for ($px = 0; $px -lt $w; $px += 8) {
                $pixel = $bitmap.GetPixel($px, $py)
                $total += ($pixel.R + $pixel.G + $pixel.B) / 3.0
                [void]$colors.Add($pixel.ToArgb())
            }
        }

        $count = [Math]::Ceiling($h / 8) * [Math]::Ceiling($w / 8)
        $bitmap.Dispose()

        $style = [PixelNative]::GetWindowLong($hwnd, -20)
        $layered = if ($style -band $layeredFlag) { 'LAYERED' } else { '-' }

        Write-Host ("{0,2}s  meanBrightness={1,6:0.0}  distinctColours={2,5}  style={3}" -f `
            (10 + $i), ($total / $count), $colors.Count, $layered)

        Start-Sleep -Seconds 1
    }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}

Write-Host 'done'
