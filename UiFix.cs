using System;
using System.Collections.Generic;
using UnityEngine;

namespace MasterDuelResizable;

/// Duel UI tweaks, re-applied every frame:
///   - Card info panel (CardInfo/Root/Window): always the tall layout, extended downward as far as it can go
///     without covering the Extra Deck / Main Deck (3D, estimated inside the centred 16:9 band), the LP plates
///     or the HUD buttons. In ultrawide windows the decks move away from the panel, so it grows further.
///   - Card selection list (CardSelectionList/ListWindow): in tall windows, raised to the bottom of the band.
///   - RemapNeutral: rest position of the card being special summoned, moved into the band (tall windows).
internal static class UiFix
{
    public static bool  Enabled     = true;
    public static float InfoBottom  = 0.79f;   // top edge of the decks, as a fraction of the 16:9 band
    public static bool  InfoExtend  = true;    // grow the panel where nothing is below it

    private const string DuelClient = "ContentCanvas/ContentManager/DuelClient";
    private const float  Margin     = 16f;     // canvas units kept free around obstacles
    private const float  MinHeight  = 300f;

    // 3D obstacles as x-ranges in band fractions (top edge = InfoBottom): Extra Deck left, Main Deck right.
    private static readonly (float x0, float x1)[] Decks = { (0.14f, 0.28f), (0.72f, 0.86f) };

    private static readonly List<RectTransform> InfoWindows = new();
    private static readonly List<RectTransform> Obstacles   = new();
    private static RectTransform _list;
    private static int _nextFind;

    private struct Track { public float Base, Written; }
    private static readonly Dictionary<int, Track> PosY = new();
    private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3> Corners = new(4);

    public static void Tick()
    {
        if (!Enabled) return;
        try
        {
            if (Time.frameCount >= _nextFind) { Find(); _nextFind = Time.frameCount + 30; }

            for (int i = 0; i < InfoWindows.Count; i++)
            {
                var rt = InfoWindows[i];
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                FitInfo(rt);
            }

            if (_list != null && _list.gameObject.activeInHierarchy)
            {
                float extra = Extra(_list);
                float b = Base(PosY, _list.GetInstanceID(), _list.anchoredPosition.y);
                float want = extra > 0.5f ? b + extra * 0.5f : b;   // bottom-anchored: up to band bottom
                var ap = _list.anchoredPosition;
                if (Math.Abs(ap.y - want) > 0.5f) _list.anchoredPosition = new Vector2(ap.x, want);
                Written(PosY, _list.GetInstanceID(), want);
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"UiFix: {e.Message}");
        }
    }

    /// Info panel: stretched vertically (anchors y 0..1, pivot top) so height = parentH + sizeDelta.y.
    /// Everything below is in the parent's local units, measured from its top edge.
    private static void FitInfo(RectTransform rt)
    {
        var parent = rt.parent?.TryCast<RectTransform>();
        if (parent == null) return;
        Rect pr = parent.rect;
        float W = pr.width, H = pr.height;
        float top = -rt.anchoredPosition.y;

        // panel x-range
        rt.GetWorldCorners(Corners);
        float px0 = float.MaxValue, px1 = float.MinValue;
        for (int k = 0; k < 4; k++)
        {
            float x = parent.InverseTransformPoint(Corners[k]).x;
            px0 = Math.Min(px0, x); px1 = Math.Max(px1, x);
        }

        // lowest allowed bottom edge: the window bottom, or the stock tall layout (bottom 220 above the edge)
        float limit = InfoExtend ? H - Margin : H - 220f;

        // 3D decks, estimated inside the centred 16:9 band
        float bandH = Math.Min(H, W / FovDriver.RefAspect), bandW = bandH * FovDriver.RefAspect;
        float bandL = pr.xMin + (W - bandW) * 0.5f, bandT = (H - bandH) * 0.5f;
        foreach (var (a, b) in Decks)
        {
            float x0 = bandL + a * bandW, x1 = bandL + b * bandW;
            if (x0 < px1 + Margin && x1 > px0 - Margin)
                limit = Math.Min(limit, bandT + InfoBottom * bandH);
        }

        // UI obstacles (LP plates, HUD buttons) below the panel's top
        for (int i = 0; i < Obstacles.Count; i++)
        {
            var o = Obstacles[i];
            if (o == null || !o.gameObject.activeInHierarchy) continue;
            o.GetWorldCorners(Corners);
            float ox0 = float.MaxValue, ox1 = float.MinValue, oy1 = float.MinValue;
            for (int k = 0; k < 4; k++)
            {
                var p = parent.InverseTransformPoint(Corners[k]);
                ox0 = Math.Min(ox0, p.x); ox1 = Math.Max(ox1, p.x); oy1 = Math.Max(oy1, p.y);
            }
            float oTop = pr.yMax - oy1;                 // obstacle's top edge, from the parent's top
            if (oTop <= top + 1f) continue;            // above/level with the panel's top: ignore
            if (ox0 < px1 + Margin && ox1 > px0 - Margin)
                limit = Math.Min(limit, oTop - Margin);
        }

        float want = Math.Max(limit - top, MinHeight) - H;
        var sd = rt.sizeDelta;
        if (Math.Abs(sd.y - want) > 0.5f) rt.sizeDelta = new Vector2(sd.x, want);
    }

    /// Rest ("neutral") screen position of the card chosen to special summon: the game puts it near the
    /// bottom of the window. In tall windows, move it to the same place inside the centred 16:9 band.
    public static Vector2 RemapNeutral(Vector2 p)
    {
        float w = Screen.width, h = Screen.height;
        if (!Enabled || w <= 0 || h <= 0) return p;
        float band = Math.Min(h, w / FovDriver.RefAspect);
        float extra = h - band;
        if (extra < 0.5f) return p;
        return new Vector2(p.x, extra * 0.5f + p.y / h * band);
    }

    /// Height of the parent beyond the 16:9 band (0 when the window is 16:9 or wider).
    private static float Extra(RectTransform rt)
    {
        var parent = rt.parent?.TryCast<RectTransform>();
        if (parent == null) return 0f;
        var r = parent.rect;
        float band = Math.Min(r.height, r.width / FovDriver.RefAspect);
        return Math.Max(0f, r.height - band);
    }

    private static float Base(Dictionary<int, Track> d, int id, float cur)
    {
        if (!d.TryGetValue(id, out var t) || Math.Abs(cur - t.Written) > 0.5f)
        {
            t.Base = cur;              // first sight, or the game changed it
            d[id] = t;
        }
        return t.Base;
    }

    private static void Written(Dictionary<int, Track> d, int id, float v)
    {
        var t = d[id];
        t.Written = v;
        d[id] = t;
    }

    private static void Find()
    {
        InfoWindows.Clear();
        Obstacles.Clear();
        _list = null;

        var info = GameObject.Find(DuelClient + "/CardInfo");
        if (info != null)
        {
            var tr = info.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                var w = tr.GetChild(i)?.Find("Root/Window")?.TryCast<RectTransform>();
                if (w != null) InfoWindows.Add(w);
            }
        }

        var hud = GameObject.Find(DuelClient + "/MiddlePriority/DuelHUD(Clone)/DuelHUD(Clone)/Root");
        if (hud != null)
        {
            var tr = hud.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                var c = tr.GetChild(i);
                if (c == null) continue;
                string n = c.name;
                if (n.StartsWith("DuelLPRoot"))
                {
                    for (int j = 0; j < c.childCount; j++)
                    {
                        var content = c.GetChild(j)?.Find("Content")?.TryCast<RectTransform>();
                        if (content != null) Obstacles.Add(content);
                    }
                }
                else if (n.EndsWith("Button") || n.EndsWith("Buton") || n.EndsWith("Toggle"))
                {
                    var r = c.TryCast<RectTransform>();
                    if (r != null) Obstacles.Add(r);
                }
            }
        }

        var list = GameObject.Find(DuelClient + "/HighPriority/CardSelectionList(Clone)/ListWindow");
        if (list != null) _list = list.transform.TryCast<RectTransform>();
    }
}