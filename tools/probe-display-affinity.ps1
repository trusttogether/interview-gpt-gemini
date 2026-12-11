<#
.SYNOPSIS
    Reports the display affinity of the app's windows.

.DESCRIPTION
    A window with WDA_EXCLUDEFROMCAPTURE (0x11) is invisible to screenshots, so any pixel
    based diagnosis of such a window is measuring whatever sits behind it. This tells us
    whether screen captures of the main window can be trusted at all.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path $env:TEMP 'igb-bisect\InterviewGptBridge.exe'),
    [int] $SettleSeconds = 16
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not ('AffinityProbe' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class AffinityProbe
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    public static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static string Describe(IntPtr hwnd)
    {
        uint affinity;
        string affinityText = GetWindowDisplayAffinity(hwnd, out affinity)
            ? string.Format("0x{0:X2}", affinity)
            : "query failed";
        RECT rect;
        GetWindowRect(hwnd, out rect);
        return string.Format("{0,-10} affinity={1,-12} visible={2,-5} {3,5}x{4,-5} class={5}",
            hwnd, affinityText, IsWindowVisible(hwnd),
            rect.Right - rect.Left, rect.Bottom - rect.Top, ClassOf(hwnd));
    }
}
'@
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s"
Start-Sleep -Seconds $SettleSeconds

try {
    $script:tops = @()
    $callback = [AffinityProbe+EnumWindowsProc] {
        param([IntPtr] $hwnd, [IntPtr] $lParam)
        [uint32] $owner = 0
        [void][AffinityProbe]::GetWindowThreadProcessId($hwnd, [ref] $owner)
        if ($owner -eq $proc.Id -and [AffinityProbe]::IsWindowVisible($hwnd)) { $script:tops += $hwnd }
        return $true
    }
    [void][AffinityProbe]::EnumWindows($callback, [IntPtr]::Zero)

    foreach ($hwnd in $script:tops) {
        Write-Host ''
        Write-Host ("TOP " + [AffinityProbe]::Describe($hwnd))

        $script:kids = @()
        $childCallback = [AffinityProbe+EnumWindowsProc] {
            param([IntPtr] $child, [IntPtr] $lParam)
            $script:kids += $child
            return $true
        }
        [void][AffinityProbe]::EnumChildWindows($hwnd, $childCallback, [IntPtr]::Zero)
        foreach ($kid in $script:kids) {
            Write-Host ("  +- " + [AffinityProbe]::Describe($kid))
        }
    }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
