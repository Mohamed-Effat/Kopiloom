<#
.SYNOPSIS
    Publishes kopi.exe and Kopiloom.Agent.exe (NativeAOT) and the app, Kopiloom.exe, into one folder
    (dist\ by default), where each finds the others next to itself.
#>
param([string]$Output = (Join-Path $PSScriptRoot '..\..\dist'))

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
# The NativeAOT linker step runs vswhere.exe, which the Visual Studio installer does not put on PATH.
$env:Path = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:Path"
foreach ($project in 'Kopiloom.Cli', 'Kopiloom.Agent', 'Kopiloom.App') {
    dotnet publish (Join-Path $root "src\$project") -c Release -o $Output -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}
Get-ChildItem $Output -Filter *.exe | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }
