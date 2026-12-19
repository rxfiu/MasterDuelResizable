# Build Release and package release\MasterDuelResizable-<version>.zip
param([string]$GameDir = $env:MD_GAME_DIR, [switch]$NoRestore)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$pluginCs = Get-Content (Join-Path $root 'Plugin.cs') -Raw
if ($pluginCs -notmatch 'public const string Version\s*=\s*"([^"]+)"') {
    throw 'Could not read Version from Plugin.cs'
}
$ver = $Matches[1]

$buildArgs = @('build', (Join-Path $root 'MasterDuelResizable.csproj'), '-c', 'Release', '-nologo', '-v', 'q')
if ($NoRestore) { $buildArgs += '--no-restore' }
if ($GameDir) { $buildArgs += "-p:GameDir=$GameDir" }
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$dll = Join-Path $root 'bin\Release\net6.0\MasterDuelResizable.dll'
$stage = Join-Path $root "release\MasterDuelResizable-$ver"
$zip = Join-Path $root "release\MasterDuelResizable-$ver.zip"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

$pluginsDir = Join-Path $stage 'BepInEx\plugins'
New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null

Copy-Item $dll $pluginsDir -Force
Copy-Item (Join-Path $root 'README.md') $stage -Force
Copy-Item (Join-Path $root 'Uninstall-MasterDuelResizable.ps1') $stage -Force

$license = Join-Path $root 'LICENSE'
if (Test-Path $license) { Copy-Item $license $stage -Force }

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal

$info = Get-Item $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host "Packaged: $zip ($($info.Length) bytes)"
Write-Host "SHA-256 : $hash"
