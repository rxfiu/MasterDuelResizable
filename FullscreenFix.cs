using System;
using UnityEngine;

namespace MasterDuelResizable;

/// Alt+Enter: Unity goes fullscreen at the window's current resolution (letterboxed / stretched).
/// When the game enters fullscreen, switch it to the monitor's native resolution; when it comes back
/// to windowed, put the window back where it was.
internal static class FullscreenFix
{
    public static bool Enabled = true;

    private static bool _init;
    private static FullScreenMode _last;
    private static float _enforceUntil;
    private static int _nextTry;
    private static int _restoreAt = -1, _restoreAgainAt = -1;

    public static void Tick()
    {
        if (!Enabled) return;
        try
        {
            var mode = Screen.fullScreenMode;
            if (!_init) { _init = true; _last = mode; return; }

            if (mode != _last)
            {
                if (_last == FullScreenMode.Windowed && mode != FullScreenMode.Windowed)
                {
                    _enforceUntil = Time.unscaledTime + 3f;       // the game may re-apply its own size right after
                    _nextTry = 0;
                }
                else if (mode == FullScreenMode.Windowed && _last != FullScreenMode.Windowed)
                {
                    _enforceUntil = 0;
                    _restoreAt = Time.frameCount + 10;
                    _restoreAgainAt = Time.frameCount + 60;
                }
                Plugin.L.LogDebug($"Fullscreen: {_last} -> {mode} at {Screen.width}x{Screen.height}");
                _last = mode;
            }

            if (mode != FullScreenMode.Windowed && Time.unscaledTime < _enforceUntil && Time.frameCount >= _nextTry)
            {
                var n = Screen.currentResolution;                // desktop resolution of the monitor
                if (n.width > 0 && (Screen.width != n.width || Screen.height != n.height))
                {
                    Plugin.L.LogDebug($"Fullscreen: {Screen.width}x{Screen.height} -> native {n.width}x{n.height}");
                    Screen.SetResolution(n.width, n.height, mode);
                }
                _nextTry = Time.frameCount + 15;
            }

            if (Time.frameCount == _restoreAt || Time.frameCount == _restoreAgainAt) Win.RestoreSaved();
        }
        catch (Exception e) { Plugin.L.LogWarning($"Fullscreen: {e.Message}"); }
    }
}