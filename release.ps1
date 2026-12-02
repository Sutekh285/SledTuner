# Builds Release and packs the player zip: ..\Builds\SledTuner-<version>.zip with SledTuner.dll, README.md, LICENSE.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File release.ps1
# Extra build arguments are passed on, e.g.  -p:GamePath="E:\SteamLibrary\steamapps\common\Sledders"
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot

$m = Select-String -Path (Join-Path $repo 'src\SledTunerMod.cs') -Pattern 'const string Version = "([^"]+)"'
if (-not $m) { throw 'Version not found in src\SledTunerMod.cs' }
$version = $m.Matches[0].Groups[1].Value

dotnet build (Join-Path $repo 'SledTuner.csproj') -c Release @args
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

$dll = Get-ChildItem (Join-Path $repo 'bin\Release') -Recurse -Filter SledTuner.dll | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $dll) { throw 'SledTuner.dll not found under bin\Release' }

$out = Join-Path (Split-Path $repo -Parent) 'Builds'
New-Item -ItemType Directory -Force $out | Out-Null
$stage = Join-Path $env:TEMP "SledTuner-$version"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $stage | Out-Null
Copy-Item $dll.FullName, (Join-Path $repo 'README.md'), (Join-Path $repo 'LICENSE') $stage

$zip = Join-Path $out "SledTuner-$version.zip"
Remove-Item $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Copy-Item $dll.FullName (Join-Path $out "SledTuner-$version.dll") -Force
Remove-Item $stage -Recurse -Force
Write-Host "Made $zip"
