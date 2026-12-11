<#
.SYNOPSIS
    Dumps the native window tree under the InterviewGptBridge main window.

.DESCRIPTION
    Diagnostic helper for input problems in the embedded ChatGPT browser. Prints each
    descendant HWND with the extended styles that affect hit-testing and composition,
    so it is obvious whether WS_EX_LAYERED or WS_EX_TRANSPARENT has leaked onto the
    WebView2 (Chromium) child windows.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path $env:TEMP 'igb-probe\InterviewGptBridge.exe'),
    [int] $SettleSeconds = 12
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not ('ProbeNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class ProbeNative
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    public static string RectOf(IntPtr hwnd)
    {
        RECT rect;
        if (!GetWindowRect(hwnd, out rect)) { return "?"; }
        return string.Format("{0},{1} {2}x{3}", rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static string TitleOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }
}
'@
}

$GWL_EXSTYLE = -20
$WS_EX_LAYERED = 0x00080000
$WS_EX_TRANSPARENT = 0x00000020
$WS_EX_NOACTIVATE = 0x08000000

function Get-StyleFlags([IntPtr] $Hwnd) {
    $style = [ProbeNative]::GetWindowLong($Hwnd, $GWL_EXSTYLE)
    $flags = @()
    if ($style -band $WS_EX_LAYERED) { $flags += 'LAYERED' }
    if ($style -band $WS_EX_TRANSPARENT) { $flags += 'TRANSPARENT' }
    if ($style -band $WS_EX_NOACTIVATE) { $flags += 'NOACTIVATE' }
    if ($flags.Count -eq 0) { $flags += '-' }
    return ($flags -join '+')
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s for WebView2 to load"
Start-Sleep -Seconds $SettleSeconds

$topLevel = @()
$callback = [ProbeNative+EnumWindowsProc] {
    param([IntPtr] $hwnd, [IntPtr] $lParam)
    [uint32] $ownerProcessId = 0
    [void][ProbeNative]::GetWindowThreadProcessId($hwnd, [ref] $ownerProcessId)
    if ($ownerProcessId -eq $proc.Id -and [ProbeNative]::IsWindowVisible($hwnd)) {
        $script:topLevel += $hwnd
    }
    return $true
}
[void][ProbeNative]::EnumWindows($callback, [IntPtr]::Zero)

foreach ($hwnd in $topLevel) {
    Write-Host ''
    Write-Host ("TOP  {0}  class={1}  title='{2}'  rect={3}  ex={4}" -f `
        $hwnd, [ProbeNative]::ClassOf($hwnd), [ProbeNative]::TitleOf($hwnd), `
        [ProbeNative]::RectOf($hwnd), (Get-StyleFlags $hwnd))

    $children = @()
    $childCallback = [ProbeNative+EnumWindowsProc] {
        param([IntPtr] $child, [IntPtr] $lParam)
        $script:children += $child
        return $true
    }
    [void][ProbeNative]::EnumChildWindows($hwnd, $childCallback, [IntPtr]::Zero)

    foreach ($child in $children) {
        Write-Host ("  +- {0}  class={1}  ex={2}" -f `
            $child, [ProbeNative]::ClassOf($child), (Get-StyleFlags $child))
    }
}

$proc | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host ''
Write-Host 'done'
