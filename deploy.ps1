# Deploy MasterDuelResizable.dll into the game.
#   game closed  -> install now
#   game running -> start ONE hidden watcher that installs the latest build as soon as the game exits
# Log: deploy.log next to this script.
param([switch]$Watch, [string]$GameDir = $env:MD_GAME_DIR)

if (-not $GameDir) { $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Yu-Gi-Oh!  Master Duel' }

$src = Join-Path $PSScriptRoot 'bin\Release\net6.0\MasterDuelResizable.dll'
$dst = Join-Path $GameDir 'BepInEx\plugins\MasterDuelResizable.dll'
$log = Join-Path $PSScriptRoot 'deploy.log'

function Log($m) { ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $m) | Out-File $log -Append -Encoding utf8 }

function Deploy {
    if ((Test-Path $dst) -and ((Get-FileHash $src).Hash -eq (Get-FileHash $dst).Hash)) { Log 'already up to date'; return }
    for ($i = 0; $i -lt 10; $i++) {
        try { Copy-Item $src $dst -Force -ErrorAction Stop; Log ('installed ({0:N1} KB, built {1:HH:mm:ss})' -f ((Get-Item $dst).Length/1KB), (Get-Item $src).LastWriteTime); return }
        catch { Start-Sleep -Seconds 1 }
    }
    Log 'FAILED to copy (file still locked?)'
}

if ($Watch) {
    Log 'watcher: waiting for the game to close'
    while (Get-Process masterduel -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 2 }
    Start-Sleep -Seconds 2
    Deploy
    return
}

if (-not (Get-Process masterduel -ErrorAction SilentlyContinue)) { Deploy; 'installed now (game was closed)'; return }

$already = Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" |
           Where-Object { $_.CommandLine -match 'deploy\.ps1.*-Watch' }
if ($already) { 'watcher already queued - it will install the latest build when the game closes'; return }

Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',"`"$PSCommandPath`"",'-Watch'
Log 'game running - watcher queued'
'queued: will install automatically when the game closes'