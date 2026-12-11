<#
.SYNOPSIS
    Saves a screenshot of the app's main window for visual verification.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path $env:TEMP 'igb-probe\InterviewGptBridge.exe'),
    [string] $OutFile = (Join-Path $PSScriptRoot '..\artifacts\main-window.png'),
    [int] $WarmupSeconds = 22
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

if (-not ('DpiAware' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class DpiAware
{
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    // PowerShell is DPI unaware by default. On a scaled desktop that makes every screen
    // coordinate virtualised, so CopyFromScreen silently captures the wrong region.
    public static void Enable()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(new IntPtr(-4))) { return; }
        }
        catch (EntryPointNotFoundException) { }
        SetProcessDPIAware();
    }
}
'@
}

[DpiAware]::Enable()

if (-not ('CaptureNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class CaptureNative
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
'@
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); warming up for $WarmupSeconds seconds"
Start-Sleep -Seconds $WarmupSeconds

try {
    $script:hwnd = [IntPtr]::Zero
    $callback = [CaptureNative+EnumWindowsProc] {
        param([IntPtr] $h, [IntPtr] $l)
        [uint32] $owner = 0
        [void][CaptureNative]::GetWindowThreadProcessId($h, [ref] $owner)
        if ($owner -eq $proc.Id -and [CaptureNative]::IsWindowVisible($h)) {
            $r = New-Object CaptureNative+RECT
            [void][CaptureNative]::GetWindowRect($h, [ref] $r)
            if (($r.Right - $r.Left) -gt 900) { $script:hwnd = $h }
        }
        return $true
    }
    [void][CaptureNative]::EnumWindows($callback, [IntPtr]::Zero)
    if ($script:hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }

    [void][CaptureNative]::SetWindowPos($script:hwnd, [IntPtr]::Zero, 40, 30, 0, 0, (0x0001 -bor 0x0040))
    Start-Sleep -Milliseconds 1200

    $rect = New-Object CaptureNative+RECT
    [void][CaptureNative]::GetWindowRect($script:hwnd, [ref] $rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top

    $directory = Split-Path -Parent $OutFile
    if (-not (Test-Path $directory)) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }

    $bitmap = New-Object System.Drawing.Bitmap($w, $h)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $graphics.Dispose()
    $bitmap.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()

    Write-Host "saved $OutFile ($w x $h)"
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
