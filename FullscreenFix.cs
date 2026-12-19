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
    private static int _nativeW, _nativeH;

    public static void Tick()
    {
        if (!Enabled) return;
        try
        {
            var mode = Screen.fullScreenMode;
            if (!_init)
            {
                _init = true;
                _last = mode;
                if (mode == FullScreenMode.Windowed) CaptureMonitorSize();
                return;
            }

            if (mode != _last)
            {
                if (_last == FullScreenMode.Windowed && mode != FullScreenMode.Windowed)
                {
                    CaptureMonitorSize();
                    _enforceUntil = Time.unscaledTime + 3f;       // the game may re-apply its own size right after
                    _nextTry = 0;
                }
                else if (mode == FullScreenMode.Windowed && _last != FullScreenMode.Windowed)
                {
                    _enforceUntil = 0;
                    _restoreAt = Time.frameCount + 10;
                    _restoreAgainAt = Time.frameCount + 60;
                }
                Plugin.L.LogInfo($"Fullscreen: {_last} -> {mode} at {Screen.width}x{Screen.height} (monitor {_nativeW}x{_nativeH})");
                _last = mode;
            }

            if (mode != FullScreenMode.Windowed && Time.unscaledTime < _enforceUntil && Time.frameCount >= _nextTry)
            {
                if (_nativeW <= 0 || _nativeH <= 0) CaptureMonitorSize();
                if (_nativeW > 0 && _nativeH > 0 && (Screen.width != _nativeW || Screen.height != _nativeH))
                {
                    Plugin.L.LogInfo($"Fullscreen: {Screen.width}x{Screen.height} -> native {_nativeW}x{_nativeH} ({mode})");
                    Screen.SetResolution(_nativeW, _nativeH, mode);
                }
                _nextTry = Time.frameCount + 15;
            }

            if (Time.frameCount == _restoreAt || Time.frameCount == _restoreAgainAt)
            {
                Win.RestoreSaved();
                Win.EnsureResizable();
            }
        }
        catch (Exception e) { Plugin.L.LogWarning($"Fullscreen: {e.Message}"); }
    }

    private static void CaptureMonitorSize()
    {
        var (w, h) = Win.GetMonitorNativeSize();
        if (w <= 0 || h <= 0)
        {
            var d = Display.main;
            if (d != null && d.systemWidth > 0 && d.systemHeight > 0) { w = d.systemWidth; h = d.systemHeight; }
        }
        if (w > 0 && h > 0) { _nativeW = w; _nativeH = h; }
    }
}