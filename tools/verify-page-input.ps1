<#
.SYNOPSIS
    Clicks the ChatGPT composer and types into it, then captures the result.

.DESCRIPTION
    Verifies the embedded page accepts mouse and keyboard input. Requires Sensitive Window
    Protection to be OFF so the capture shows the real window. The saved image is the evidence:
    the typed text must be visible in the composer.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'e:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [string] $OutFile = 'e:\interview_gpt\artifacts\input-verify.png',
    [string] $TextToType = 'typing works',
    [double] $ClickRelX = 0.53,
    [double] $ClickRelY = 0.475,
    [switch] $SkipTyping,
    [int] $PostClickSeconds = 4,
    [int] $WarmupSeconds = 28
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

if (-not ('InputVerify' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class InputVerify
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
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    public static string WindowAt(int x, int y)
    {
        POINT point; point.X = x; point.Y = y;
        IntPtr hit = WindowFromPoint(point);
        IntPtr root = GetAncestor(hit, 2);
        var hitClass = new System.Text.StringBuilder(256);
        GetClassName(hit, hitClass, hitClass.Capacity);
        var rootClass = new System.Text.StringBuilder(256);
        GetClassName(root, rootClass, rootClass.Capacity);
        return "hit=" + hit + " (" + hitClass + ")  root=" + root + " (" + rootClass + ")";
    }
    [DllImport("user32.dll")] public static extern IntPtr GetFocus();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool state);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int maxCount);

    public static string FocusReport()
    {
        IntPtr foreground = GetForegroundWindow();
        uint owner = 0;
        uint foregroundThread = GetWindowThreadProcessId(foreground, out owner);
        uint thisThread = GetCurrentThreadId();

        string focusClass = "unavailable";
        if (AttachThreadInput(thisThread, foregroundThread, true))
        {
            IntPtr focused = GetFocus();
            var buffer = new System.Text.StringBuilder(256);
            GetClassName(focused, buffer, buffer.Capacity);
            focusClass = focused + " " + buffer;
            AttachThreadInput(thisThread, foregroundThread, false);
        }

        var foregroundName = new System.Text.StringBuilder(256);
        GetClassName(foreground, foregroundName, foregroundName.Capacity);
        return "foreground=" + foreground + " (" + foregroundName + ", pid " + owner + ")  focus=" + focusClass;
    }

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(250);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }
}
'@
}

[void][InputVerify]::SetProcessDPIAware()

Get-Process InterviewGptBridge -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 3

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); warming up for $WarmupSeconds seconds"
Start-Sleep -Seconds $WarmupSeconds

try {
    $script:hwnd = [IntPtr]::Zero
    $callback = [InputVerify+EnumWindowsProc] {
        param([IntPtr] $h, [IntPtr] $l)
        [uint32] $owner = 0
        [void][InputVerify]::GetWindowThreadProcessId($h, [ref] $owner)
        if ($owner -eq $proc.Id -and [InputVerify]::IsWindowVisible($h)) {
            $r = New-Object InputVerify+RECT
            [void][InputVerify]::GetWindowRect($h, [ref] $r)
            if (($r.Right - $r.Left) -gt 900) { $script:hwnd = $h }
        }
        return $true
    }
    [void][InputVerify]::EnumWindows($callback, [IntPtr]::Zero)
    if ($script:hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }

    [void][InputVerify]::SetWindowPos($script:hwnd, [InputVerify]::HWND_TOP, 40, 30, 0, 0, (0x0001 -bor 0x0004))
    [void][InputVerify]::SetForegroundWindow($script:hwnd)
    Start-Sleep -Seconds 2

    $rect = New-Object InputVerify+RECT
    [void][InputVerify]::GetWindowRect($script:hwnd, [ref] $rect)
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top

    # A real user clicks into the window before using it. Activate through the title bar first,
    # so the page click is not spent on activation.
    $activateX = $rect.Left + 300
    $activateY = $rect.Top + 12
    Write-Host ("activation target: " + [InputVerify]::WindowAt($activateX, $activateY))
    [InputVerify]::Click($activateX, $activateY)
    Start-Sleep -Seconds 1
    Write-Host ("before click: " + [InputVerify]::FocusReport())

    $clickX = $rect.Left + [int]($width * $ClickRelX)
    $clickY = $rect.Top + [int]($height * $ClickRelY)
    Write-Host "app pid=$($proc.Id) main hwnd=$($script:hwnd); clicking at $clickX,$clickY"
    Write-Host ("target window: " + [InputVerify]::WindowAt($clickX, $clickY))
    [InputVerify]::Click($clickX, $clickY)
    Start-Sleep -Milliseconds 1200

    Write-Host ("after click:  " + [InputVerify]::FocusReport())

    if (-not $SkipTyping) {
        [System.Windows.Forms.SendKeys]::SendWait($TextToType)
        Start-Sleep -Seconds 2
        Write-Host ("after typing: " + [InputVerify]::FocusReport())
    }
    else {
        Start-Sleep -Seconds $PostClickSeconds
    }

    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($width, $height)))
    $graphics.Dispose()
    $bitmap.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Host "saved $OutFile"
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
