<#
.SYNOPSIS
    Checks that the embedded ChatGPT page still receives mouse clicks and keystrokes.

.DESCRIPTION
    Diagnostic helper for "the buttons do nothing and I cannot type in the prompt box".
    WebView2 routes the page's input through a Chrome_RenderWidgetHostHWND child window, so
    the question is whether a click on the page area reaches that window and leaves keyboard
    focus there. The script refuses to click unless the target pixel really belongs to the
    browser, so it can never click into another application. Nothing is submitted: it never
    sends Enter.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $SettleSeconds = 20,
    [string] $Marker = 'probe typing check',
    [string] $OutFile = 'E:\interview_gpt\artifacts\input-probe.png'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

if (-not ('InputProbe' -as [type])) {
    Add-Type @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

public static class InputProbe
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetFocus();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attachTo, uint attachFrom, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    public const uint GA_ROOT = 2;

    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_SHOWWINDOW = 0x0040;

    public static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(150);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    /// <summary>Reads the keyboard focus inside the target window's own thread.</summary>
    public static string FocusedClassIn(IntPtr hwnd)
    {
        uint ownerProcessId;
        uint targetThread = GetWindowThreadProcessId(hwnd, out ownerProcessId);
        uint thisThread = GetCurrentThreadId();
        if (!AttachThreadInput(thisThread, targetThread, true)) { return "<could not attach>"; }
        try
        {
            IntPtr focused = GetFocus();
            return focused == IntPtr.Zero ? "<none>" : ClassOf(focused);
        }
        finally
        {
            AttachThreadInput(thisThread, targetThread, false);
        }
    }
}
'@ -ReferencedAssemblies System.Drawing
}

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s for the page to load"
Start-Sleep -Seconds $SettleSeconds

try {
    $script:main = [IntPtr]::Zero
    $callback = [InputProbe+EnumWindowsProc] {
        param([IntPtr] $hwnd, [IntPtr] $lParam)
        [uint32] $owner = 0
        [void][InputProbe]::GetWindowThreadProcessId($hwnd, [ref] $owner)
        if ($owner -eq $proc.Id -and [InputProbe]::IsWindowVisible($hwnd)) {
            $r = New-Object InputProbe+RECT
            [void][InputProbe]::GetWindowRect($hwnd, [ref] $r)
            if (($r.Right - $r.Left) -gt 900) { $script:main = $hwnd }
        }
        return $true
    }
    [void][InputProbe]::EnumWindows($callback, [IntPtr]::Zero)
    if ($script:main -eq [IntPtr]::Zero) { throw 'main window not found' }
    $hwnd = $script:main

    # Topmost so the probe cannot click through into another application.
    [void][InputProbe]::SetWindowPos($hwnd, [InputProbe]::HWND_TOPMOST, 40, 30, 0, 0,
        ([InputProbe]::SWP_NOSIZE -bor [InputProbe]::SWP_SHOWWINDOW))
    [void][InputProbe]::SetForegroundWindow($hwnd)
    Start-Sleep -Seconds 2

    $rect = New-Object InputProbe+RECT
    [void][InputProbe]::GetWindowRect($hwnd, [ref] $rect)

    # Aim at the page area: below the browser chrome, above the app's footer strip.
    $x = $rect.Left + [int](($rect.Right - $rect.Left) * 0.55)
    $y = $rect.Bottom - 150

    $target = [InputProbe]::WindowFromPoint((New-Object System.Drawing.Point($x, $y)))
    $targetClass = [InputProbe]::ClassOf($target)

    # WebView2 renders in msedgewebview2.exe, so the render widget has a different process id
    # while still being parented into our window. Ancestry is what proves the pixel is ours.
    $targetRoot = [InputProbe]::GetAncestor($target, [InputProbe]::GA_ROOT)
    Write-Host ("target pixel {0},{1} -> hwnd {2} class={3} root={4}" -f $x, $y, $target, $targetClass, $targetRoot)

    if ($targetRoot -ne $hwnd) {
        throw "the target pixel belongs to another window (root $targetRoot, expected $hwnd); refusing to click"
    }

    Write-Host ("focus before click: {0}" -f [InputProbe]::FocusedClassIn($hwnd))

    [InputProbe]::Click($x, $y)

    # Sample over time: focus may land on the browser and then be stolen back.
    $focusAfter = '<unsampled>'
    foreach ($tick in 1..20) {
        Start-Sleep -Milliseconds 100
        $focusAfter = [InputProbe]::FocusedClassIn($hwnd)
        $foreground = [InputProbe]::ClassOf([InputProbe]::GetForegroundWindow())
        $isMainForeground = ([InputProbe]::GetForegroundWindow() -eq $hwnd)
        Write-Host ("  +{0,4}ms focus={1,-45} foregroundIsMain={2}" -f ($tick * 100), $focusAfter, $isMainForeground)
    }

    [System.Windows.Forms.SendKeys]::SendWait($Marker)
    Start-Sleep -Milliseconds 1200

    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($width, $height)))
    $graphics.Dispose()
    $bitmap.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Host "saved $OutFile"

    if ($focusAfter -like 'Chrome_*') {
        Write-Host 'RESULT: PASS - the click reached the browser and keyboard focus is on the page'
    }
    else {
        Write-Host "RESULT: FAIL - after clicking the page, keyboard focus is '$focusAfter'"
    }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
