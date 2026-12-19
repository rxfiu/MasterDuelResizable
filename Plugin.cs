using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace MasterDuelResizable;

/// <summary>
/// Makes Yu-Gi-Oh! Master Duel's window freely resizable, without touching game files.
///  1. Kills SettingsUtil.AdjustResolution -- the coroutine that snaps the window back
///     to the configured size ~2s after any change -- by making its MoveNext return false.
///  2. Adds WS_THICKFRAME | WS_MAXIMIZEBOX to the game window (resizable border).
/// </summary>
[BepInPlugin(Guid, Name, Version)]
public class Plugin : BasePlugin
{
    public const string Guid    = "rxfiu.masterduelresizable";
    public const string Name    = "Master Duel Resizable Window";
    public const string Version = "1.0.0";

    internal static ManualLogSource L;

    private ConfigEntry<bool> _resizable;
    private ConfigEntry<bool> _killWatchdog;
    private Harmony _harmony;
    private Timer _timer;

    public override void Load()
    {
        L = Log;

        _killWatchdog = Config.Bind("Window", "DisableResolutionWatchdog", true,
            "Stop the game from snapping the window back to its configured size.");
        _resizable = Config.Bind("Window", "Resizable", true,
            "Give the game window a draggable, maximizable border.");

        _harmony = new Harmony(Guid);

        if (_killWatchdog.Value) PatchWatchdog();

        _keepSize = Config.Bind("Window", "KeepWindowSize", true,
            "Ignore the game's own resolution resets (e.g. on the title screen) while windowed, so your window keeps its size.");
        if (_keepSize.Value) PatchKeepSize();

        _remember = Config.Bind("Window", "RememberWindow", true,
            "Save the window's position and size when you move/resize it, and restore them at startup.");
        _lastRect = Config.Bind("Window", "LastWindowRect", "",
            "x,y,width,height of the window last time (written automatically).");
        Win.GetSaved = () => _lastRect.Value;
        Win.Save     = v  => { _lastRect.Value = v; L.LogDebug($"RememberWindow: saved {v}"); };
        if (_remember.Value)
        {
            try
            {
                UnityEngine.Application.add_quitting(
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(Win.OnQuit)));
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch (Exception e) { L.LogWarning($"RememberWindow: quit hook failed: {e.Message}"); }
        }
        if (_resizable.Value)    _timer = new Timer(ResizeTick, null, 1000, 1000);
        FullscreenFix.Enabled = Config.Bind("Window", "FullscreenNative", true,
            "Alt+Enter / fullscreen uses the monitor's native resolution instead of the window's size, and going back " +
            "to windowed restores your last window size and position.").Value;


        _cfg       = Config;
        _fovFix    = Config.Bind("Camera", "FovFix", true,
            "Widen 3D camera FOV when the window is narrower than ReferenceAspect, so the whole field stays visible. (F10 toggles in-game)");
        _refAspect = Config.Bind("Camera", "ReferenceAspect", 16f / 9f,
            "Aspect ratio (width/height) the game was designed for. Narrower windows get widened to match its horizontal view.");
        _maxFov    = Config.Bind("Camera", "MaxFov", 100f,
            "Upper limit for the vertical FOV, so extreme window shapes don't turn into a fisheye.");
        _cams      = Config.Bind("Camera", "Cameras", "Camera3D,EffectCamera3D",
            "Comma-separated camera names to widen. UIOverlayCamera / UIContentCamera draw UI and OverUICamera3D draws the hand; " +
            "leave those out. Empty = every 3D camera (not recommended).");

#if DEBUG
        _traceStw = Config.Bind("Debug", "TraceScreenToWorld", false,
            "Log each distinct caller of Camera.ScreenToWorldPoint once (diagnostics).");
        _screenStock = Config.Bind("Camera", "ScreenPlacementStockFov", false,
            "Also give Camera.ScreenToWorldPoint the stock FOV (places the card chosen to summon inside the 16:9 area). " +
            "Turn off if dragged cards stop following the mouse. Restart required.");
#endif
        _handStock = Config.Bind("Camera", "HandUsesStockFov", true,
            "Lay out both hands with the game's normal FOV, so they don't spread across the widened view.");

        _uiArea = Config.Bind("UI", "UiInGameArea", true,
            "In windows taller than ReferenceAspect, keep the card info panel and card selection list inside the " +
            "centred 16:9 area (info panel stops above the extra deck, selection list sits near the hand). F9 applies.");
        _infoBottom = Config.Bind("UI", "DeckTop", 0.79f,
            "Top edge of the Extra Deck / Main Deck as a fraction of the centred 16:9 area (0 = its top, 1 = its bottom). " +
            "The card info panel stops here when it is above a deck. Lower = shorter panel. F9 applies.");
        _infoExtend = Config.Bind("UI", "InfoPanelExtend", true,
            "Always use the tall card info panel and grow it downward as far as possible without covering the decks, " +
            "LP plates or HUD buttons (in ultrawide windows it can reach near the bottom). False = stock tall height. F9 applies.");

        ApplyCameraConfig();
        if (_handStock.Value) PatchHandLayout();
        PatchStandOperation();
        AddComponent<FovDriver>();   // always present, so F9/F10 work even if FovFix starts off
        try
        {
            _harmony.Patch(AccessTools.PropertySetter(typeof(UnityEngine.Camera), "fieldOfView"),
                prefix: new HarmonyMethod(typeof(FovDriver), nameof(FovDriver.SetFovPrefix)));
            L.LogDebug("FOV: hooked Camera.set_fieldOfView");
        }
        catch (Exception e) { L.LogError($"FOV: setter hook failed: {e}"); }

        L.LogInfo($"{Name} {Version} loaded (watchdog off: {_killWatchdog.Value}, resizable: {_resizable.Value}, fov fix: {_fovFix.Value}) -- F9 reload config, F10 toggle FOV fix");
    }

    // ---------------------------------------------------------------- watchdog

    private void PatchWatchdog()
    {
        try
        {
            Assembly asm = AppDomain.CurrentDomain.GetAssemblies()
                               .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp")
                           ?? Assembly.Load("Assembly-CSharp");

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

            // Compiler-generated iterator for SettingsUtil.AdjustResolution().
            // Original name: SettingsUtil.<AdjustResolution>d__165 (interop renames the <>).
            Type sm = types.FirstOrDefault(t =>
                t.DeclaringType != null &&
                t.DeclaringType.Name == "SettingsUtil" &&
                t.Name.Contains("AdjustResolution"));

            if (sm == null) { L.LogError("AdjustResolution state machine not found -- game may have changed."); return; }

            MethodInfo moveNext = AccessTools.Method(sm, "MoveNext");
            if (moveNext == null) { L.LogError($"MoveNext not found on {sm.FullName}"); return; }

            _harmony.Patch(moveNext, prefix: new HarmonyMethod(typeof(Plugin), nameof(SkipMoveNext)));
            L.LogInfo($"Resolution watchdog disabled ({sm.FullName}.MoveNext)");
        }
        catch (Exception e)
        {
            L.LogError($"Failed to patch watchdog: {e}");
        }
    }

    private static void OnProcessExit(object sender, EventArgs e) => Win.OnQuit();

    private static void ResizeTick(object state)
    {
        Win.EnsureResizable();
        if (_remember != null && _remember.Value) Win.RememberTick();
    }

    private static ConfigEntry<bool>   _remember;
    private static ConfigEntry<string> _lastRect;

    // ---------------------------------------------------------------- camera config

    private static ConfigFile         _cfg;
    private static ConfigEntry<bool>   _fovFix;
    private static ConfigEntry<float>  _refAspect;
    private static ConfigEntry<float>  _maxFov;
    private static ConfigEntry<string> _cams;
    private static ConfigEntry<bool>   _handStock;
#if DEBUG
    private static ConfigEntry<bool>   _screenStock;
    private static ConfigEntry<bool>   _traceStw;
#endif
    private static ConfigEntry<bool>   _keepSize;
    private static int _skipLogs = 5;

    private void PatchKeepSize()
    {
        try
        {
            var su = GameTypes().FirstOrDefault(t => t.Name == "SettingsUtil" && t.Namespace == "YgomGame.Settings");
            var m  = su?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                        .FirstOrDefault(x => x.Name == "SetResolution" && x.GetParameters().Length == 2);
            if (m == null) { L.LogWarning("KeepWindowSize: SettingsUtil.SetResolution not found"); return; }
            _harmony.Patch(m, prefix: new HarmonyMethod(typeof(Plugin), nameof(SkipWindowedSetResolution)));
            L.LogDebug("KeepWindowSize: hooked SettingsUtil.SetResolution");

            // The game also calls Unity's Screen.SetResolution directly at startup (it resized the window
            // to the full desktop size). Block windowed->windowed resizes there too; fullscreen switches pass.
            foreach (var sm in typeof(UnityEngine.Screen).GetMethods(BindingFlags.Static | BindingFlags.Public)
                                                          .Where(x => x.Name == "SetResolution"))
            {
                var ps = sm.GetParameters();
                string pre = ps.Length >= 3 && ps[2].ParameterType == typeof(UnityEngine.FullScreenMode)
                           ? nameof(SkipScreenSetResMode)
                           : ps.Length >= 3 && ps[2].ParameterType == typeof(bool) ? nameof(SkipScreenSetResBool) : null;
                if (pre == null) continue;
                try { _harmony.Patch(sm, prefix: new HarmonyMethod(typeof(Plugin), pre)); L.LogDebug($"KeepWindowSize: hooked Screen.SetResolution({ps.Length} args)"); }
                catch (Exception e) { L.LogWarning($"KeepWindowSize: Screen.SetResolution failed: {e.Message}"); }
            }
        }
        catch (Exception e) { L.LogError($"KeepWindowSize: {e.Message}"); }
    }

    private static bool WindowedToWindowed(bool toWindowed, int w, int h)
    {
        if (!toWindowed) return false;                                   // going fullscreen: allow
        if (UnityEngine.Screen.fullScreenMode != UnityEngine.FullScreenMode.Windowed) return false; // leaving fullscreen: allow
        if (_skipLogs > 0) { _skipLogs--; L.LogDebug($"KeepWindowSize: ignored Screen.SetResolution {w}x{h} (windowed)"); }
        return true;
    }

    private static bool SkipScreenSetResMode(int width, int height, UnityEngine.FullScreenMode fullscreenMode)
        => !WindowedToWindowed(fullscreenMode == UnityEngine.FullScreenMode.Windowed, width, height);

    private static bool SkipScreenSetResBool(int width, int height, bool fullscreen)
        => !WindowedToWindowed(!fullscreen, width, height);

    // Returning false skips the game's resize. Only while windowed; fullscreen changes go through.
    private static bool SkipWindowedSetResolution(int width, int height)
    {
        if (UnityEngine.Screen.fullScreen) return true;
        if (_skipLogs > 0) { _skipLogs--; L.LogDebug($"KeepWindowSize: ignored game resize to {width}x{height}"); }
        return false;
    }

#if DEBUG
    private static readonly System.Collections.Generic.HashSet<string> _stwSeen = new();
    private static int _stwLeft = 40;

    private static void TraceStw()
    {
        if (_stwLeft <= 0) return;
        try
        {
            string st = UnityEngine.StackTraceUtility.ExtractStackTrace();
            if (string.IsNullOrWhiteSpace(st)) st = Environment.StackTrace;
            if (_stwSeen.Add(st))
            {
                _stwLeft--;
                L.LogInfo("ScreenToWorldPoint caller:\n" + st);
            }
        }
        catch (Exception e) { _stwLeft = 0; L.LogWarning($"TraceStw: {e.Message}"); }
    }
#endif
    private static ConfigEntry<bool>   _uiArea;
    private static ConfigEntry<float>  _infoBottom;
    private static ConfigEntry<bool>   _infoExtend;

    // ---------------------------------------------------------------- special-summon card rest position

    private static MethodInfo _neutralGetter;
    private static int _neutralLogs = 3;

    /// SelectStandOperation.UpdateCardPosition(screenPoint, height, immediate) places the card chosen to
    /// special summon. When it is not being dragged, screenPoint is the operation's neutral position near
    /// the window bottom; remap that one into the 16:9 band. (Own code address, checked in dump.cs;
    /// get_neutralScreenPosition itself is IL2CPP-folded with CommandOperation's, so it is not hooked.)
    private void PatchStandOperation()
    {
        try
        {
            var t = GameTypes().FirstOrDefault(x => x.Name == "SelectStandOperation" && x.Namespace == "YgomGame.Duel")
                 ?? GameTypes().FirstOrDefault(x => x.Name == "SelectStandOperation");
            var m = t == null ? null : AccessTools.Method(t, "UpdateCardPosition");
            _neutralGetter = t == null ? null : AccessTools.PropertyGetter(t, "neutralScreenPosition");
            if (m == null || _neutralGetter == null) { L.LogWarning($"SummonCard: SelectStandOperation members not found ({t?.FullName})"); return; }
            _harmony.Patch(m, prefix: new HarmonyMethod(typeof(Plugin), nameof(StandCardPosPrefix)));
            L.LogDebug($"SummonCard: hooked {t.FullName}.UpdateCardPosition");
#if DEBUG
            var begin = AccessTools.Method(t, "BeginSpSummon");   // own code address (dump.cs)
            if (begin != null && _traceStw.Value)
            {
                _harmony.Patch(begin, prefix: new HarmonyMethod(typeof(Plugin), nameof(BeginSpSummonTrace)));
                L.LogInfo("SummonCard: tracing BeginSpSummon");
            }
#endif
        }
        catch (Exception e) { L.LogError($"SummonCard: {e.Message}"); }
    }

#if DEBUG
    private static int _traceLeft;

    // Diagnostic: where the card is first placed vs. where it rests.
    private static void BeginSpSummonTrace(UnityEngine.Vector2 screenPoint)
    {
        _traceLeft = 8;
        L.LogInfo($"SummonCard: BeginSpSummon screenPoint={screenPoint} screen={UnityEngine.Screen.width}x{UnityEngine.Screen.height}");
    }
#endif

    private static void StandCardPosPrefix(object __instance, ref UnityEngine.Vector2 screenPoint, float height, bool immediate)
    {
        try
        {
            var n = (UnityEngine.Vector2)_neutralGetter.Invoke(__instance, null);
#if DEBUG
            if (_traceLeft > 0) { _traceLeft--; L.LogInfo($"SummonCard: UpdateCardPosition {screenPoint} h={height:F2} imm={immediate} neutral={n}"); }
#endif
            if (Math.Abs(n.x - screenPoint.x) > 1f || Math.Abs(n.y - screenPoint.y) > 1f) return;   // dragging
            var r = UiFix.RemapNeutral(screenPoint);
            if (_neutralLogs > 0 && r != screenPoint) { _neutralLogs--; L.LogDebug($"SummonCard: rest position {screenPoint} -> {r}"); }
            screenPoint = r;
        }
        catch (Exception e) { if (_neutralLogs > 0) { _neutralLogs = 0; L.LogWarning($"SummonCard: {e.Message}"); } }
    }

    // ---------------------------------------------------------------- hand layout

    private static Type[] GameTypes()
    {
        Assembly asm = AppDomain.CurrentDomain.GetAssemblies()
                           .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp")
                       ?? Assembly.Load("Assembly-CSharp");
        try { return asm.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
    }

    /// Wrap every method of the hand-placement classes so they compute with the stock FOV.
    /// NearHandCardPlace / FarHandCardPlace lay cards out in viewport space at a fixed camera
    /// distance; with a widened camera they would spread the hand across the whole view.
    private void PatchHandLayout()
    {
        try
        {
            // Only the parameterless layout entry points. Broad patching (field accessors, methods with
            // out/struct params like GetPosture) hard-crashed the game at startup.
            // Every entry was checked against dump.cs to have its OWN code address (not IL2CPP-folded).
            // RefreshCardLocatorsImpl is deliberately absent: its body is shared with ~10 methods incl.
            // an OnDisable, and hooking it crashed the game at startup.
            var plan = new System.Collections.Generic.Dictionary<string, string[]>
            {
                ["NearHandCardPlace"] = new[] { "OnUpdate", "UpdateCenter", "UpdateCenterPosition", "UpdateAllCardPosition", "GetPosture" },
                ["FarHandCardPlace"]  = new[] { "UpdateCenterPosition", "UpdateAllCardPosition", "GetPosture" },
                // base class: per-card locators, the "deciding" offset for the card chosen to summon, etc.
                ["HandCardPlace"]     = new[] { "OnUpdate", "IdleStep", "UpdateLocators", "UpdateLocator",
                                                "UpdateLocatorOffset", "UpdateLocatorOffsetAll",
                                                "ArrangementLocators", "ReqDecideEffectImpl" },
                // special-summon position choice (card brought to the front, e.g. from the Extra Deck)
                ["RunEffectWorker"]   = new[] { "BattlePositionSelectStart", "FocusCard", "UnfocusCard" },
                ["DuelFieldBase"]     = new[] { "GetPosture" },
            };
            var classes = plan.Keys.ToArray();
            var pre   = new HarmonyMethod(typeof(FovDriver), nameof(FovDriver.NarrowBegin));
            var post  = new HarmonyMethod(typeof(FovDriver), nameof(FovDriver.NarrowEnd));
            int ok = 0, fail = 0;

            foreach (var t in GameTypes().Where(t => t.Namespace == "YgomGame.Duel" && classes.Contains(t.Name)))
            {
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public |
                                               BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!plan[t.Name].Contains(m.Name) || m.IsAbstract) continue;
                    try { _harmony.Patch(m, prefix: pre, postfix: post); ok++; L.LogDebug($"Hand layout: hooked {t.Name}.{m.Name}"); }
                    catch (Exception e) { fail++; L.LogWarning($"Hand layout: {t.Name}.{m.Name} failed: {e.Message}"); }
                }
            }
            L.LogDebug($"Hand layout: {ok} methods run with stock FOV ({fail} could not be patched)");

            // Anything placed "at a viewport position" (e.g. the card chosen to summon, which is
            // animated later by a coroutine outside the hooks above) gets the stock 16:9 frame too.
            // World->screen projections and mouse rays stay widened, so buttons and clicks still match.
            foreach (var m in typeof(UnityEngine.Camera).GetMethods(BindingFlags.Instance | BindingFlags.Public |
                                                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                                         .Where(m => m.Name == "ViewportToWorldPoint"
#if DEBUG
                                                                     || (_screenStock.Value && m.Name == "ScreenToWorldPoint")
#endif
                                                               ))
            {
                try { _harmony.Patch(m, prefix: pre, postfix: post); L.LogDebug($"Viewport: hooked Camera.{m.Name}({m.GetParameters().Length} args)"); }
                catch (Exception e) { L.LogWarning($"Viewport: {m.Name} failed: {e.Message}"); }
            }

#if DEBUG
            // Diagnostic: log each distinct caller of ScreenToWorldPoint once (call chain), so the code
            // that places the card chosen to summon can be hooked on its own instead of globally.
            if (_traceStw.Value)
            {
                var tp = new HarmonyMethod(typeof(Plugin), nameof(TraceStw));
                foreach (var m in typeof(UnityEngine.Camera).GetMethods(BindingFlags.Instance | BindingFlags.Public |
                                                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                                             .Where(m => m.Name == "ScreenToWorldPoint"))
                {
                    try { _harmony.Patch(m, prefix: tp); L.LogInfo($"Trace: watching Camera.ScreenToWorldPoint({m.GetParameters().Length} args)"); }
                    catch (Exception e) { L.LogWarning($"Trace: failed: {e.Message}"); }
                }
            }
#endif
        }
        catch (Exception e) { L.LogError($"Hand layout patch failed: {e.Message}"); }
    }

    internal static void ApplyCameraConfig()
    {
        FovDriver.Enabled   = _fovFix.Value;
        UiFix.Enabled       = _uiArea.Value;
        UiFix.InfoBottom    = _infoBottom.Value;
        UiFix.InfoExtend    = _infoExtend.Value;
        FovDriver.RefAspect = _refAspect.Value;
        FovDriver.MaxFov    = _maxFov.Value;
        FovDriver.Only.Clear();
        foreach (var n in _cams.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            FovDriver.Only.Add(n);
    }

    /// F9: re-read the .cfg from disk and apply it live.
    internal static void ReloadConfig()
    {
        try
        {
            _cfg.Reload();
            FovDriver.RestoreAll();      // undo widening on cameras that may have left the list
            ApplyCameraConfig();
            L.LogInfo($"Config reloaded: FovFix={_fovFix.Value} ReferenceAspect={_refAspect.Value:F4} MaxFov={_maxFov.Value} Cameras=[{_cams.Value}]");
        }
        catch (Exception e) { L.LogError($"Config reload failed: {e.Message}"); }
    }

    // Returning false from the prefix skips the original; __result=false tells Unity
    // the coroutine is finished, so it is never pumped again.
    private static bool SkipMoveNext(ref bool __result)
    {
        __result = false;
        return false;
    }
}

// -------------------------------------------------------------------- Win32

internal static class Win
{
    private const int  GWL_STYLE        = -16;
    private const long WS_MAXIMIZEBOX   = 0x00010000;
    private const long WS_THICKFRAME    = 0x00040000;
    private const long WS_CAPTION       = 0x00C00000;
    private const uint SWP_NOSIZE       = 0x0001;
    private const uint SWP_NOMOVE       = 0x0002;
    private const uint SWP_NOZORDER     = 0x0004;
    private const uint SWP_NOACTIVATE   = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_ASYNC        = 0x4000;

    private delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int  ENUM_CURRENT_SETTINGS    = -1;
    private const int  ENUM_REGISTRY_SETTINGS   = -2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    /// True native desktop resolution (physical pixels) of the monitor the game window is on.
    /// Uses ENUM_REGISTRY_SETTINGS so it still returns the monitor's desktop size even after
    /// Unity switches into ExclusiveFullScreen at a smaller/non-native resolution.
    public static (int w, int h) GetMonitorNativeSize()
    {
        try
        {
            if (_hwnd == IntPtr.Zero) _hwnd = FindGameWindow();
            if (_hwnd == IntPtr.Zero) return (0, 0);

            IntPtr hmon = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            if (hmon == IntPtr.Zero) return (0, 0);

            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hmon, ref mi)) return (0, 0);

            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(mi.szDevice, ENUM_REGISTRY_SETTINGS, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                return (dm.dmPelsWidth, dm.dmPelsHeight);

            if (EnumDisplaySettings(mi.szDevice, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                return (dm.dmPelsWidth, dm.dmPelsHeight);

            return (mi.rcMonitor.R - mi.rcMonitor.L, mi.rcMonitor.B - mi.rcMonitor.T);
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"GetMonitorNativeSize: {e.Message}");
            return (0, 0);
        }
    }

    private static readonly uint Pid = (uint)Environment.ProcessId;
    private static IntPtr _hwnd;
    private static EnumProc _cb; // keep delegate alive for the P/Invoke

    private static IntPtr FindGameWindow()
    {
        IntPtr found = IntPtr.Zero;
        _cb = (h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid != Pid || !IsWindowVisible(h)) return true;
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() == "UnityWndClass") { found = h; return false; }
            return true;
        };
        EnumWindows(_cb, IntPtr.Zero);
        return found;
    }

    // ---------------------------------------------------------------- remember window

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    private const double SaveAfterSeconds = 5;
    private static bool _startupDone;

    public static Func<string> GetSaved;
    public static Action<string> Save;
    private static readonly DateTime Started = DateTime.Now;
    private static string _lastSeen;
    private static int _stable;

    public static void RememberTick()
    {
        try
        {
            if (Quitting || _hwnd == IntPtr.Zero || IsIconic(_hwnd) || IsZoomed(_hwnd)) return;
            long style = GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64();
            if ((style & WS_CAPTION) != WS_CAPTION) return;              // fullscreen/borderless: leave alone

            GetWindowRect(_hwnd, out RECT r);
            string cur = $"{r.L},{r.T},{r.R - r.L},{r.B - r.T}";
            string saved = GetSaved?.Invoke() ?? "";

            if (!_startupDone)
            {
                // One-shot, and only if Unity is visibly off (>12 px): Unity normally opens at the saved
                // size already because the registry values are rewritten after every exit.
                _startupDone = true;
                var p = saved.Split(',');
                if (p.Length == 4 && int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y) &&
                    int.TryParse(p[2], out int w) && int.TryParse(p[3], out int h) && w > 200 && h > 200)
                {
                    bool off = Math.Abs(r.L - x) > 12 || Math.Abs(r.T - y) > 12 ||
                               Math.Abs((r.R - r.L) - w) > 12 || Math.Abs((r.B - r.T) - h) > 12;
                    if (off)
                    {
                        SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNC);
                        Plugin.L.LogDebug($"RememberWindow: Unity opened at {cur}, corrected once to {saved}");
                    }
                    else Plugin.L.LogDebug($"RememberWindow: opened at {cur} (saved {saved}) - no correction needed");
                }
                return;
            }
            if ((DateTime.Now - Started).TotalSeconds < SaveAfterSeconds) return;

            // save once the window has been still for ~2 s
            if (cur == _lastSeen)
            {
                if (++_stable == 2 && cur != saved)
                {
                    Save?.Invoke(cur);
                    GetClientRect(_hwnd, out RECT c);
                    var o = new POINT(); ClientToScreen(_hwnd, ref o);
                    _client = (o.X, o.Y, c.R - c.L, c.B - c.T);
                    WriteUnityPrefs(_client.x, _client.y, _client.w, _client.h);
                }
            }
            else { _lastSeen = cur; _stable = 0; }
        }
        catch (Exception e) { Plugin.L.LogWarning($"RememberTick: {e.Message}"); }
    }

    /// Back from fullscreen: move/size the window to the last saved windowed rect.
    public static void RestoreSaved()
    {
        try
        {
            if (_hwnd == IntPtr.Zero) _hwnd = FindGameWindow();
            if (_hwnd == IntPtr.Zero || IsIconic(_hwnd) || IsZoomed(_hwnd)) return;
            var p = (GetSaved?.Invoke() ?? "").Split(',');
            if (p.Length != 4 || !int.TryParse(p[0], out int x) || !int.TryParse(p[1], out int y) ||
                !int.TryParse(p[2], out int w) || !int.TryParse(p[3], out int h) || w < 200 || h < 200) return;
            GetWindowRect(_hwnd, out RECT r);
            if (Math.Abs(r.L - x) <= 4 && Math.Abs(r.T - y) <= 4 && Math.Abs(r.R - r.L - w) <= 4 && Math.Abs(r.B - r.T - h) <= 4) return;
            SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNC);
            _lastSeen = null;
            _stable = 0;
            Plugin.L.LogDebug($"Fullscreen: window restored to {x},{y},{w},{h}");
        }
        catch (Exception e) { Plugin.L.LogWarning($"RestoreSaved: {e.Message}"); }
    }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    private struct POINT { public int X, Y; }

    public static volatile bool Quitting;
    private static (int x, int y, int w, int h) _client;

    private static readonly string[] PrefNames =
    {
        "Screenmanager Resolution Window Width_", "Screenmanager Resolution Window Height_",
        "Screenmanager Resolution Width_", "Screenmanager Resolution Height_",
        "Screenmanager Window Position X_", "Screenmanager Window Position Y_",
    };

    private static int? PrefValue(string name, int x, int y, int w, int h)
    {
        if (name.StartsWith(PrefNames[0]) || name.StartsWith(PrefNames[2])) return w;
        if (name.StartsWith(PrefNames[1]) || name.StartsWith(PrefNames[3])) return h;
        if (name.StartsWith(PrefNames[4])) return x;
        if (name.StartsWith(PrefNames[5])) return y;
        return null;
    }

    private const string PrefKey = @"Software\Konami Digital Entertainment Co., Ltd.\masterduel";

    /// Unity creates the window from these PlayerPrefs at startup.
    private static void WriteUnityPrefs(int x, int y, int w, int h)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PrefKey, writable: true);
            if (k == null) return;
            int n = 0;
            foreach (var name in k.GetValueNames())
            {
                var v = PrefValue(name, x, y, w, h);
                if (v.HasValue) { k.SetValue(name, v.Value, Microsoft.Win32.RegistryValueKind.DWord); n++; }
            }
            Plugin.L.LogDebug($"RememberWindow: wrote {n} Unity startup values (client {w}x{h} at {x},{y})");
        }
        catch (Exception e) { Plugin.L.LogWarning($"WriteUnityPrefs: {e.Message}"); }
    }

    /// Unity rewrites its own (stale) values while shutting down. A tiny hidden helper waits for this
    /// process to exit and then writes ours back, so they are what the next launch reads.
    public static void OnQuit()
    {
        if (Quitting) return;
        Quitting = true;
        try
        {
            if (_client.w <= 0)
            {
                if (_hwnd == IntPtr.Zero || IsIconic(_hwnd) || IsZoomed(_hwnd)) return;
                GetClientRect(_hwnd, out RECT c);
                var o = new POINT(); ClientToScreen(_hwnd, ref o);
                _client = (o.X, o.Y, c.R - c.L, c.B - c.T);
            }
            var (x, y, w, h) = _client;
            if (w < 200 || h < 200) return;

            var sb = new StringBuilder();
            sb.Append($"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 500; ");
            sb.Append($"$k='HKCU:\\{PrefKey}'; $p=Get-ItemProperty $k; ");
            sb.Append("foreach($n in $p.PSObject.Properties.Name){ ");
            sb.Append($"if($n -like '{PrefNames[0]}*' -or $n -like '{PrefNames[2]}*'){{Set-ItemProperty $k $n {w} -Type DWord}} ");
            sb.Append($"elseif($n -like '{PrefNames[1]}*' -or $n -like '{PrefNames[3]}*'){{Set-ItemProperty $k $n {h} -Type DWord}} ");
            sb.Append($"elseif($n -like '{PrefNames[4]}*'){{Set-ItemProperty $k $n {x} -Type DWord}} ");
            sb.Append($"elseif($n -like '{PrefNames[5]}*'){{Set-ItemProperty $k $n {y} -Type DWord}} }}");

            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString()));
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {enc}")
            { CreateNoWindow = true, UseShellExecute = false };
            System.Diagnostics.Process.Start(psi);
            Plugin.L.LogDebug($"RememberWindow: on exit will restore Unity values to client {w}x{h} at {x},{y}");
        }
        catch (Exception e) { Plugin.L.LogWarning($"OnQuit: {e.Message}"); }
    }


    public static void EnsureResizable()
    {
        try
        {
            if (_hwnd == IntPtr.Zero || GetWindowLongPtr(_hwnd, GWL_STYLE) == IntPtr.Zero)
                _hwnd = FindGameWindow();
            if (_hwnd == IntPtr.Zero) return;

            long style = GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64();

            // Only touch real windowed mode; borderless fullscreen has no caption.
            if ((style & WS_CAPTION) != WS_CAPTION) return;

            long want = style | WS_THICKFRAME | WS_MAXIMIZEBOX;
            if (want == style) return;

            SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(want));
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_ASYNC);
            Plugin.L.LogDebug($"Window made resizable (style 0x{style:X} -> 0x{want:X})");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"EnsureResizable: {e.Message}");
        }
    }
}