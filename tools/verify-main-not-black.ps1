<#
.SYNOPSIS
    Launches the app without a proxy and checks that Chromium compositor styles survive the opacity timer.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $SettleSeconds = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not ('BlackProbeNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class BlackProbeNative
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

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

function Get-StyleFlags([IntPtr] $Hwnd) {
    $style = [BlackProbeNative]::GetWindowLong($Hwnd, $GWL_EXSTYLE)
    $flags = @()
    if ($style -band $WS_EX_LAYERED) { $flags += 'LAYERED' }
    if ($style -band $WS_EX_TRANSPARENT) { $flags += 'TRANSPARENT' }
    if ($flags.Count -eq 0) { $flags += '-' }
    return ($flags -join '+')
}

$auto = [System.Windows.Automation.AutomationElement]
$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id)"

try {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    $dialog = $null
    while ([DateTime]::UtcNow -lt $deadline -and -not $dialog) {
        $condition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $proc.Id)),
            (New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, 'Network Connection')))
        $dialog = $auto::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if (-not $dialog) { Start-Sleep -Milliseconds 400 }
    }

    if ($dialog) {
        $buttonCondition = New-Object System.Windows.Automation.PropertyCondition($auto::AutomationIdProperty, 'ContinueWithoutButton')
        $button = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
        if ($button) {
            $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Write-Host 'dismissed proxy prompt with Continue without'
        }
    }
    else {
        Write-Host 'no proxy prompt (saved choice)'
    }

    Write-Host "waiting ${SettleSeconds}s for ChatGPT to paint and for the opacity timer to fire"
    Start-Sleep -Seconds $SettleSeconds

    $compositor = @()
    $topCallback = [BlackProbeNative+EnumWindowsProc] {
        param([IntPtr] $hwnd, [IntPtr] $lParam)
        [uint32] $owner = 0
        [void][BlackProbeNative]::GetWindowThreadProcessId($hwnd, [ref] $owner)
        if ($owner -ne $proc.Id) { return $true }

        $childCallback = [BlackProbeNative+EnumWindowsProc] {
            param([IntPtr] $child, [IntPtr] $unused)
            $className = [BlackProbeNative]::ClassOf($child)
            if ($className.StartsWith('Chrome_') -or $className -eq 'Intermediate D3D Window') {
                $script:compositor += [pscustomobject]@{
                    Class = $className
                    Flags = (Get-StyleFlags $child)
                    Layered = ([bool](([BlackProbeNative]::GetWindowLong($child, $GWL_EXSTYLE) -band $WS_EX_LAYERED)))
                    ParentTitle = [BlackProbeNative]::TitleOf($hwnd)
                }
            }
            return $true
        }
        [void][BlackProbeNative]::EnumChildWindows($hwnd, $childCallback, [IntPtr]::Zero)
        return $true
    }
    [void][BlackProbeNative]::EnumWindows($topCallback, [IntPtr]::Zero)

    if ($compositor.Count -eq 0) {
        throw 'no Chromium compositor windows found; the page may not have loaded'
    }

    $compositor | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

    $d3d = @($compositor | Where-Object { $_.Class -eq 'Intermediate D3D Window' })
    if ($d3d.Count -eq 0) {
        throw 'Intermediate D3D Window was not found'
    }

    if (-not ($d3d | Where-Object Layered)) {
        throw 'Intermediate D3D Window lost WS_EX_LAYERED; this is the black-screen regression'
    }

    Write-Host 'PASS: Chromium compositor styles are intact after the opacity timer'
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
