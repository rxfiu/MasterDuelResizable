# Master Duel Resizable Window

Unofficial BepInEx plugin for *Yu-Gi-Oh! Master Duel* (Steam, Windows) that makes the
game window freely resizable and keeps it that way.

![Master Duel Resizable Window — Tall, Ultrawide, and 4:3 showcase](docs/images/cover.jpg)

> **WARNING — ban risk.** This is an unofficial mod for an online game. Modding Master
> Duel can violate Konami's terms and **can get your account banned**, even though this
> plugin only changes window behaviour. Use it at your own risk, on an account you are
> willing to lose. Not affiliated with Konami. Do not use it if you are not comfortable
> with that risk.

## Features

- **Freely resizable window** — adds a draggable border and maximize box to the game window.
- **Resolution watchdog disabled** — the game no longer snaps the window back to its
  configured size a couple of seconds after a change (or at the title screen).
- **Remembers your window** — position and size are saved (config entry + the game's own
  Unity window values under `HKCU\Software\Konami Digital Entertainment Co., Ltd.\masterduel`)
  and restored on the next launch. This registry write is only window geometry; the game
  rewrites the same values on exit anyway.
- **Native fullscreen** — Alt+Enter/fullscreen switches to your monitor's native resolution
  instead of the window size, and returning to windowed restores your last window rect.
- **Hor+ FOV fix (narrow windows)** — when the window is narrower than 16:9, the vertical
  FOV of the 3D cameras is widened so the horizontal view (whole duel field, both decks)
  stays the same as at 16:9. Hand layout keeps the stock FOV so cards do not spread out.
- **UI kept in the 16:9 band (tall windows)** — card info panel and card selection list
  are kept inside the centred 16:9 area instead of being pushed off-screen; the card
  chosen for a special summon rests inside the band too.
- Configurable via BepInEx config, live-reloadable with **F9**; **F10** toggles the FOV
  fix for the current session (A/B comparison).

No game files are modified by this plugin: it patches game methods in memory at runtime
through Harmony (BepInEx IL2CPP), exactly like any other BepInEx plugin. Uninstalling it
leaves the game untouched.

## Screenshots

| Tall window (0.85:1) | Classic 4:3 |
| :---: | :---: |
| ![Tall window 0.85:1](docs/images/tall.jpg) | ![Classic 4:3 window](docs/images/4x3.jpg) |

**Ultrawide (21:9+):**

![Ultrawide 21:9+ window](docs/images/ultrawide.jpg)

## Requirements

- Windows 10/11 64-bit, Master Duel from Steam.
- **BepInEx 6 (IL2CPP) already installed in the game folder**, with interop assemblies
  generated (doorstop `winhttp.dll`, `BepInEx\core`, `BepInEx\interop`). This zip does
  **not** include BepInEx and does **not** include any Konami game files — install
  BepInEx first, following its own instructions for IL2CPP Unity games, then add this plugin.

Tested with:

| Component | Version |
| --- | --- |
| Steam build | `26285703` (updated 2026-10-30) |
| Unity (game) | 6000.3.18f1 |
| BepInEx | 6.0.0-be.788 (Doorstop 4.5.0, .NET 6.0.7) |
| Plugin | 1.0.0 |

## Install

1. Close Master Duel.
2. Open the game folder, e.g.
   `C:\Program Files (x86)\Steam\steamapps\common\Yu-Gi-Oh!  Master Duel\`
3. Copy the `BepInEx` folder from this zip **over** the game folder (merge).
   Alternatively copy only `BepInEx\plugins\MasterDuelResizable.dll` into the game's
   `BepInEx\plugins\` folder.
4. Start the game through Steam as usual. On first launch the plugin creates
   `BepInEx\config\rxfiu.masterduelresizable.cfg`.
5. Drag the window border or maximize it. Check `BepInEx\LogOutput.log` for
   `Master Duel Resizable Window 1.0.0 loaded` and `Resolution watchdog disabled` if in doubt.

## Uninstall

1. Close Master Duel.
2. Delete `BepInEx\plugins\MasterDuelResizable.dll`.
3. Optional: delete `BepInEx\config\rxfiu.masterduelresizable.cfg` to reset settings.
   (Forgetting this is harmless; a leftover config does nothing without the DLL.)

Or run the included script (game must be closed; it only deletes the plugin DLL, and
the config only with `-RemoveConfig`):

```powershell
powershell -ExecutionPolicy Bypass -File .\Uninstall-MasterDuelResizable.ps1
# different install location:
powershell -ExecutionPolicy Bypass -File .\Uninstall-MasterDuelResizable.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Yu-Gi-Oh!  Master Duel"
```

Uninstalling this plugin does **not** remove BepInEx itself (`winhttp.dll`, `BepInEx\core`, …).
Remove that separately only if you no longer use any BepInEx mods.

## Configuration

`BepInEx\config\rxfiu.masterduelresizable.cfg`, sections:

- `[Window]` `DisableResolutionWatchdog`, `Resizable`, `KeepWindowSize`,
  `RememberWindow` (+ automatic `LastWindowRect`), `FullscreenNative`
- `[Camera]` `FovFix`, `ReferenceAspect` (default 16:9), `MaxFov` (default 100),
  `Cameras` (`Camera3D,EffectCamera3D`), `HandUsesStockFov`
- `[UI]` `UiInGameArea`, `DeckTop`, `InfoPanelExtend`

Press **F9** in-game to reload the config from disk without restarting.

## Known issues

- **Very narrow windows crop the field again.** With the default `MaxFov = 100`, the
  horizontal view is fully preserved down to about **0.86:1** aspect (the main duel
  camera runs a base 60° vertical FOV). At 4:3 and 1:1 the decks still fit; below
  ~0.86:1 (e.g. 3:4) the cap is hit, horizontal coverage shrinks progressively, and
  the Main Deck / Extra Deck can be pushed partially or fully off-screen. Raising
  `MaxFov` in the config extends the range at the cost of strong fisheye distortion.
- **Portrait 9:16 is not supported in this release** (planned separately). Expect the
  decks/field edges to be cropped there.
- **Game updates can break the mod.** The plugin hooks game methods by name
  (e.g. `SettingsUtil.AdjustResolution`). After a game update, check
  `BepInEx\LogOutput.log` for `not found` / `failed to patch` errors; if present,
  the mod needs an update for the new game build.
- Other BepInEx mods that hook `Camera.fieldOfView` or `Screen.SetResolution` may
  conflict; results with them installed are untested.
- Tested on the Steam/Windows build only; other launchers/regions are untested.

## Building from source

Requires the .NET 6 targeting pack and a local Master Duel + BepInEx IL2CPP install
(the build references `BepInEx\core` and `BepInEx\interop` from the game folder):

```powershell
dotnet build -c Release
# or point at a non-default game location:
dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Yu-Gi-Oh!  Master Duel"
# (the MD_GAME_DIR environment variable works too)
```

The Release build produces a single `MasterDuelResizable.dll` (no PDB), ready to copy to
`BepInEx\plugins\`.

## License

MIT — see [LICENSE](LICENSE).
