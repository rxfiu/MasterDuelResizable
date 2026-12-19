# Uninstall MD Window Fix (plugin only).
# Deletes BepInEx\plugins\MDWindowFix.dll from the game folder.
# With -RemoveConfig it also deletes BepInEx\config\rxfiu.mdwindowfix.cfg.
# It does NOT remove BepInEx itself or any game file.
param(
    [string]$GameDir = $env:MD_GAME_DIR,
    [switch]$RemoveConfig
)

if (-not $GameDir) {
    $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Yu-Gi-Oh!  Master Duel'
}

if (Get-Process masterduel -ErrorAction SilentlyContinue) {
    Write-Error 'Master Duel is running. Close the game first, then re-run this script.'
    exit 1
}

$dll = Join-Path $GameDir 'BepInEx\plugins\MDWindowFix.dll'
if (Test-Path $dll) {
    Remove-Item $dll -Force
    Write-Host "Removed $dll"
} else {
    Write-Host "Not found (already uninstalled?): $dll"
}

if ($RemoveConfig) {
    $cfg = Join-Path $GameDir 'BepInEx\config\rxfiu.mdwindowfix.cfg'
    if (Test-Path $cfg) {
        Remove-Item $cfg -Force
        Write-Host "Removed $cfg"
    }
}

Write-Host 'MD Window Fix uninstalled. Restart the game normally.'
