<#
.SYNOPSIS
    Dumps the UI Automation tree under the app's main window.
#>
[CmdletBinding()]
param(
    [string] $Exe = 'E:\interview_gpt\artifacts\publish\win-x64\InterviewGptBridge.exe',
    [int] $SettleSeconds = 20,
    [int] $MaxNodes = 70
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$proc = Start-Process -FilePath $Exe -PassThru
Write-Host "launched pid=$($proc.Id); waiting ${SettleSeconds}s"
Start-Sleep -Seconds $SettleSeconds

try {
    $main = $null
    $candidates = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)))
    foreach ($candidate in $candidates) {
        if ($candidate.Current.BoundingRectangle.Width -gt 900) { $main = $candidate }
    }
    if (-not $main) { throw 'main window not found' }

    Write-Host ("MAIN '{0}' {1}" -f $main.Current.Name, $main.Current.BoundingRectangle)

    $all = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    Write-Host ("descendant count: {0}" -f $all.Count)

    $shown = 0
    foreach ($element in $all) {
        if ($shown -ge $MaxNodes) { break }
        $info = $element.Current
        Write-Host ("  type={0,-12} name='{1}' id='{2}'" -f `
            $info.ControlType.ProgrammaticName.Replace('ControlType.', ''),
            $info.Name,
            $info.AutomationId)
        $shown++
    }
}
finally {
    $proc | Stop-Process -Force -ErrorAction SilentlyContinue
}
