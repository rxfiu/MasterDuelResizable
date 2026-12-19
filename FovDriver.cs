using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MasterDuelResizable;

/// <summary>
/// Hor+ FOV correction for Master Duel.
///
/// The game re-sets the camera FOV itself and positions screen-space UI from the camera in the
/// same frame, so the widening happens at the source: a Harmony prefix on Camera.set_fieldOfView
/// adjusts the value the moment the game writes it. LateUpdate handles window resizes between
/// game writes, plus hotkeys:
///   F9  reload the config file and apply it live
///   F10 toggle the FOV fix on/off for this session (A/B comparison)
///   F11 (Debug builds only) dump the UI tree and active cards to BepInEx\ui_dump.txt
/// </summary>
public class FovDriver : MonoBehaviour
{
    public FovDriver(IntPtr ptr) : base(ptr) { }

    public static bool  Enabled   = true;
    public static float RefAspect = 16f / 9f;
    public static float MaxFov    = 100f;
    public static readonly HashSet<string> Only = new();

    private static readonly Dictionary<int, float> BaseFov = new();
    private static readonly HashSet<int> Logged = new();

    [ThreadStatic] private static bool _writing;

    // While > 0, the game is running hand-layout code: tracked cameras show their stock FOV.
    public static int NarrowDepth;
#if DEBUG
    public static int HookCalls;
    private static int _frames;
#endif
    private static readonly List<Camera> Tracked = new();

    public static void NarrowBegin()
    {
#if DEBUG
        HookCalls++;
#endif
        if (NarrowDepth++ == 0 && Enabled) ApplyTracked(widened: false);
    }

    public static void NarrowEnd()
    {
        if (NarrowDepth > 0 && --NarrowDepth == 0 && Enabled) ApplyTracked(widened: true);
    }

    private static void ApplyTracked(bool widened)
    {
        try
        {
            for (int i = 0; i < Tracked.Count; i++)
            {
                Camera cam = Tracked[i];
                if (cam == null) continue;
                if (!BaseFov.TryGetValue(cam.GetInstanceID(), out float b)) continue;
                Write(cam, widened ? Adjust(b, cam.aspect) : b);
            }
        }
        catch { }
    }

    private static bool Wanted(Camera cam) =>
        cam != null && !cam.orthographic && (Only.Count == 0 || Only.Contains(cam.name));

    // Harmony prefix on UnityEngine.Camera.set_fieldOfView(float value)
    public static void SetFovPrefix(Camera __instance, ref float value)
    {
        if (_writing) return;
        try
        {
            if (!Wanted(__instance)) return;
            BaseFov[__instance.GetInstanceID()] = value;
            if (Enabled && NarrowDepth == 0) value = Adjust(value, __instance.aspect);
        }
        catch { /* never break the game's own FOV writes */ }
    }

    private void LateUpdate()
    {
        Hotkeys();
        NarrowDepth = 0;          // safety: never stay stuck in stock-FOV mode across frames
#if DEBUG
        if (++_frames % 600 == 0 && HookCalls > 0)
        {
            Plugin.L.LogInfo($"Hand layout hooks fired {HookCalls}x in the last ~600 frames (tracked cams: {Tracked.Count})");
            HookCalls = 0;
        }
#endif
        Tracked.Clear();
        try
        {
            var cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++)
            {
                Camera cam = cams[i];
                if (!Wanted(cam)) continue;
                Tracked.Add(cam);          // hand-layout hooks restore stock FOV on these

                int id = cam.GetInstanceID();
                if (!BaseFov.TryGetValue(id, out float baseFov))
                {
                    baseFov = cam.fieldOfView;   // came from the scene, not a setter call
                    BaseFov[id] = baseFov;
                }
                if (Logged.Add(id))
                    Plugin.L.LogDebug($"FOV: tracking camera '{cam.name}' (base fov {baseFov:F1}, aspect {cam.aspect:F3})");

                float want = Enabled ? Adjust(baseFov, cam.aspect) : baseFov;
                Write(cam, want);
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"FovDriver: {e.Message}");
        }
        FullscreenFix.Tick();
        UiFix.Tick();
    }

    /// Put every camera we have ever touched back to the FOV the game asked for.
    public static void RestoreAll()
    {
        try
        {
            var cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++)
            {
                Camera cam = cams[i];
                if (cam == null) continue;
                if (BaseFov.TryGetValue(cam.GetInstanceID(), out float b)) Write(cam, b);
            }
        }
        catch (Exception e) { Plugin.L.LogWarning($"RestoreAll: {e.Message}"); }
    }

    private static void Write(Camera cam, float fov)
    {
        if (Math.Abs(fov - cam.fieldOfView) <= 0.01f) return;
        _writing = true;
        try { cam.fieldOfView = fov; }
        finally { _writing = false; }
    }

    /// Keep the horizontal FOV that vfov would have at RefAspect.
    public static float Adjust(float vfov, float aspect)
    {
        if (aspect <= 0f || aspect >= RefAspect) return vfov;
        double half = vfov * 0.5 * Math.PI / 180.0;
        double v    = 2.0 * Math.Atan(Math.Tan(half) * RefAspect / aspect) * 180.0 / Math.PI;
        return (float)Math.Min(v, MaxFov);
    }

    // ---------------------------------------------------------------- hotkeys (Win32, no Unity input)

    private const int VK_F9 = 0x78, VK_F10 = 0x79;
#if DEBUG
    private const int VK_F11 = 0x7A;
#endif
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    private static readonly uint Pid = (uint)Environment.ProcessId;
    private static bool _f9Down, _f10Down;
#if DEBUG
    private static bool _f11Down;
#endif

    private static bool Pressed(int vk, ref bool wasDown)
    {
        bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
        bool edge = down && !wasDown;
        wasDown = down;
        return edge;
    }

    private static void Hotkeys()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            bool focused = pid == Pid;

            bool f9  = Pressed(VK_F9,  ref _f9Down);
            bool f10 = Pressed(VK_F10, ref _f10Down);
            if (!focused) return;

            if (f9) Plugin.ReloadConfig();
#if DEBUG
            if (Pressed(VK_F11, ref _f11Down)) UiDump.Run();
#endif
            if (f10)
            {
                Enabled = !Enabled;
                if (!Enabled) RestoreAll();
                Plugin.L.LogInfo($"FOV fix {(Enabled ? "ON" : "OFF")} (F10, this session only)");
            }
        }
        catch { }
    }
}