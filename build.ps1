# Builds "dist\Gizmo-Setup.exe".  Usage:  .\build.ps1 -InnoSetup <folder with ISCC.exe>
param([string]$InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
# Windows cannot load some files from very long folders, so the build happens in a short one.
$work = Join-Path $env:TEMP 'gizmo-build'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory "$work\art" | Out-Null
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version

dotnet test "$root\tests\Gizmo.Tests" --nologo
if ($LASTEXITCODE) { throw 'Tests failed' }
dotnet publish "$root\src\Gizmo" -c Release -o "$work\app" -p:DebugType=none --nologo
if ($LASTEXITCODE) { throw 'Build failed' }
python "$root\tools\make_setup_art.py" "$root\src\Gizmo\Assets\gizmo.png" "$work\art"
if ($LASTEXITCODE) { throw 'Pictures failed' }
& "$InnoSetup\ISCC.exe" /Qp "/DAppVersion=$version" "/DAppDir=$work\app" "/DArt=$work\art" "/DOutDir=$root\dist" "$root\installer\Gizmo.iss"
if ($LASTEXITCODE) { throw 'Setup failed' }
Get-Item "$root\dist\Gizmo-Setup.exe" | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
