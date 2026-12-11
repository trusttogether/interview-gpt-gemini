<#
.SYNOPSIS
    Reports whether the app's windows can be activated, and what holds the foreground.

.DESCRIPTION
    Diagnostic helper for "clicking the page does nothing". A window that is disabled
    (WS_DISABLED, which is what a modal dialog does to its owner) silently ignores every
    click and cannot be activated, while its contents keep rendering normally.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $SettleSeconds = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not ('ActProbe' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class ActProbe
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int WS_DISABLED = 0x08000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const uint GW_OWNER = 4;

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

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s"
Start-Sleep -Seconds $SettleSeconds

try {
    $script:windows = @()
    $callback = [ActProbe+EnumWindowsProc] {
        param([IntPtr] $hwnd, [IntPtr] $lParam)
        [uint32] $owner = 0
        [void][ActProbe]::GetWindowThreadProcessId($hwnd, [ref] $owner)
        if ($owner -eq $proc.Id) { $script:windows += $hwnd }
        return $true
    }
    [void][ActProbe]::EnumWindows($callback, [IntPtr]::Zero)

    Write-Host ''
    Write-Host 'Top-level windows owned by the app:'
    foreach ($hwnd in $script:windows) {
        $style = [ActProbe]::GetWindowLong($hwnd, [ActProbe]::GWL_STYLE)
        $exStyle = [ActProbe]::GetWindowLong($hwnd, [ActProbe]::GWL_EXSTYLE)
        $rect = New-Object ActProbe+RECT
        [void][ActProbe]::GetWindowRect($hwnd, [ref] $rect)

        $notes = @()
        if ($style -band [ActProbe]::WS_DISABLED) { $notes += 'DISABLED' }
        if (-not [ActProbe]::IsWindowEnabled($hwnd)) { $notes += 'notEnabled' }
        if (-not [ActProbe]::IsWindowVisible($hwnd)) { $notes += 'hidden' }
        if ($exStyle -band [ActProbe]::WS_EX_NOACTIVATE) { $notes += 'NOACTIVATE' }
        if ($exStyle -band [ActProbe]::WS_EX_TOPMOST) { $notes += 'TOPMOST' }
        $ownerWindow = [ActProbe]::GetWindow($hwnd, [ActProbe]::GW_OWNER)
        if ($ownerWindow -ne [IntPtr]::Zero) { $notes += "ownedBy=$ownerWindow" }
        if ($notes.Count -eq 0) { $notes += 'ok' }

        Write-Host ("  {0,-10} {1,4}x{2,-4} class={3,-45} title='{4}'  {5}" -f `
            $hwnd, ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top),
            [ActProbe]::ClassOf($hwnd), [ActProbe]::TitleOf($hwnd), ($notes -join ','))
    }

    $foreground = [ActProbe]::GetForegroundWindow()
    [uint32] $foregroundPid = 0
    [void][ActProbe]::GetWindowThreadProcessId($foreground, [ref] $foregroundPid)
    Write-Host ''
    Write-Host ("foreground window: {0} class={1} title='{2}' pid={3} (app pid={4})" -f `
        $foreground, [ActProbe]::ClassOf($foreground), [ActProbe]::TitleOf($foreground),
        $foregroundPid, $proc.Id)
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
