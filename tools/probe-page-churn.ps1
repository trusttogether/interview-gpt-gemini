<#
.SYNOPSIS
    Watches the embedded ChatGPT page for repeated reloads or re-rendering.

.DESCRIPTION
    Diagnostic helper for "the page keeps refreshing by itself". Samples the page's
    automation tree twice a second and prints a line whenever its shape changes, so a
    reload loop shows up as the element counts collapsing to zero and climbing back.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path $env:TEMP 'igb-probe\InterviewGptBridge.exe'),
    [int] $WatchSeconds = 45
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); watching for ${WatchSeconds}s"
Start-Sleep -Seconds 12

try {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
    $windows = $AE::RootElement.FindAll($TS::Children, $condition)
    $main = $null
    foreach ($window in $windows) {
        if ($window.Current.BoundingRectangle.Width -gt 900) { $main = $window }
    }
    if ($null -eq $main) { throw 'main window not found' }

    $last = ''
    $changes = 0
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $WatchSeconds) {
        $counts = @()
        foreach ($type in @($CT::Button, $CT::Hyperlink, $CT::Edit, $CT::Text)) {
            $found = $main.FindAll($TS::Subtree,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type)))
            $counts += $found.Count
        }

        $firstButton = ''
        $buttons = $main.FindAll($TS::Subtree,
            (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)))
        if ($buttons.Count -gt 0) { $firstButton = $buttons[0].Current.Name }

        $sample = ("buttons={0} links={1} edits={2} texts={3} first='{4}'" -f `
            $counts[0], $counts[1], $counts[2], $counts[3], $firstButton)

        if ($sample -ne $last) {
            $changes++
            Write-Host ("{0,6:0.0}s  {1}" -f $clock.Elapsed.TotalSeconds, $sample)
            $last = $sample
        }

        Start-Sleep -Milliseconds 500
    }

    Write-Host ''
    Write-Host ("page shape changed {0} times in {1}s" -f $changes, $WatchSeconds)
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}

Write-Host 'done'
