<#
.SYNOPSIS
    Logs every focus and foreground change while the app runs, to find what steals focus.

.DESCRIPTION
    Diagnostic helper for "the ChatGPT input field loses focus on its own". Installs a
    system-wide WinEvent hook and records each EVENT_OBJECT_FOCUS and EVENT_SYSTEM_FOREGROUND
    with a timestamp, the window class and the owning process. The interval between repeated
    steals identifies which timer in the app is responsible.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $SettleSeconds = 18,
    [int] $WatchSeconds = 25,
    [switch] $ClickComposer
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Windows.Forms

if (-not ('FocusHook' -as [type])) {
    Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class FocusHook
{
    public delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd,
        int objectId, int childId, uint threadId, uint timestamp);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module,
        WinEventProc callback, uint processId, uint threadId, uint flags);

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(200);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    public static void Note(string message)
    {
        double ms = (DateTime.UtcNow - Start).TotalMilliseconds;
        Log.Add(string.Format("{0,8:0} ms  >>> {1}", ms, message));
    }
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_FOCUS = 0x8005;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    public static readonly List<string> Log = new List<string>();
    public static readonly DateTime Start = DateTime.UtcNow;

    public static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static void Record(uint eventType, IntPtr hwnd)
    {
        uint processId;
        GetWindowThreadProcessId(hwnd, out processId);
        IntPtr root = GetAncestor(hwnd, 2);
        string kind = eventType == EVENT_SYSTEM_FOREGROUND ? "FOREGROUND" : "FOCUS     ";
        double ms = (DateTime.UtcNow - Start).TotalMilliseconds;
        Log.Add(string.Format("{0,8:0} ms  {1}  hwnd={2,-10} root={3,-10} pid={4,-6} class={5}",
            ms, kind, hwnd, root, processId, ClassOf(hwnd)));
    }
}
'@
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s for the page to load"
Start-Sleep -Seconds $SettleSeconds

try {
    # Keep the delegate rooted, or the GC collects it and the hook crashes the pump.
    $script:callback = [FocusHook+WinEventProc] {
        param([IntPtr] $hook, [uint32] $eventType, [IntPtr] $hwnd,
              [int] $objectId, [int] $childId, [uint32] $threadId, [uint32] $timestamp)
        if ($hwnd -ne [IntPtr]::Zero) { [FocusHook]::Record($eventType, $hwnd) }
    }

    $hook = [FocusHook]::SetWinEventHook(
        [FocusHook]::EVENT_SYSTEM_FOREGROUND, [FocusHook]::EVENT_OBJECT_FOCUS,
        [IntPtr]::Zero, $script:callback, 0, 0, [FocusHook]::WINEVENT_OUTOFCONTEXT)

    if ($hook -eq [IntPtr]::Zero) { throw 'failed to install the WinEvent hook' }
    Write-Host "hook installed; watching for ${WatchSeconds}s (app pid=$($proc.Id))"

    if ($ClickComposer) {
        [void][FocusHook]::SetProcessDPIAware()

        $script:mainHwnd = [IntPtr]::Zero
        $finder = [FocusHook+EnumWindowsProc] {
            param([IntPtr] $h, [IntPtr] $l)
            [uint32] $owner = 0
            [void][FocusHook]::GetWindowThreadProcessId($h, [ref] $owner)
            if ($owner -eq $proc.Id -and [FocusHook]::IsWindowVisible($h)) {
                $r = New-Object FocusHook+RECT
                [void][FocusHook]::GetWindowRect($h, [ref] $r)
                if (($r.Right - $r.Left) -gt 900) { $script:mainHwnd = $h }
            }
            return $true
        }
        [void][FocusHook]::EnumWindows($finder, [IntPtr]::Zero)

        if ($script:mainHwnd -ne [IntPtr]::Zero) {
            # SWP_NOSIZE | SWP_NOZORDER, so the click lands somewhere predictable on screen.
            [void][FocusHook]::SetWindowPos($script:mainHwnd, [IntPtr]::Zero, 40, 30, 0, 0, (0x0001 -bor 0x0004))
            Start-Sleep -Milliseconds 1200

            $r = New-Object FocusHook+RECT
            [void][FocusHook]::GetWindowRect($script:mainHwnd, [ref] $r)
            $cx = $r.Left + [int](($r.Right - $r.Left) * 0.53)
            $cy = $r.Top + [int](($r.Bottom - $r.Top) * 0.475)

            [FocusHook]::Note("clicking composer at $cx,$cy (main hwnd=$($script:mainHwnd))")
            Write-Host "clicking composer at $cx,$cy"
            [FocusHook]::Click($cx, $cy)
            [FocusHook]::Note('click delivered; watching for focus loss')
        }
        else {
            Write-Host 'main window not found; watching without clicking'
        }
    }

    $deadline = (Get-Date).AddSeconds($WatchSeconds)
    while ((Get-Date) -lt $deadline) {
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 20
    }

    [void][FocusHook]::UnhookWinEvent($hook)

    Write-Host ''
    Write-Host ("captured {0} focus/foreground events:" -f [FocusHook]::Log.Count)
    foreach ($line in [FocusHook]::Log) { Write-Host "  $line" }

    Write-Host ''
    Write-Host 'processes involved:'
    Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | ForEach-Object { "  app        pid=$($_.Id) $($_.ProcessName)" }
    Get-CimInstance Win32_Process -Filter "ParentProcessId = $($proc.Id)" -ErrorAction SilentlyContinue |
        ForEach-Object { "  child      pid=$($_.ProcessId) $($_.Name)" }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
