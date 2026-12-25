# Prepares a new Gizmo version.  Usage:  .\release.ps1 -Version 1.2.0 -Notes "What is new"
#   dist\Gizmo-Setup.exe   goes to a new release on GitHub with the tag v1.2.0
#   dist\updates           goes to the "updates" branch, where installed Gizmos look for it
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Notes, [string]$InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Write the version like 1.2.0' }
$props = "$root\Directory.Build.props"
[IO.File]::WriteAllText($props, ([IO.File]::ReadAllText($props) -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"))
if (Test-Path "$root\dist") { Remove-Item "$root\dist" -Recurse -Force }
& "$root\build.ps1" -InnoSetup $InnoSetup
$work = Join-Path $env:TEMP 'gizmo-build'
[IO.File]::WriteAllText("$work\notes.txt", $Notes)
python "$root\tools\make_update.py" "$work\app" $Version "$work\notes.txt" "$root\dist\updates"
if ($LASTEXITCODE) { throw 'Preparing the update failed' }
