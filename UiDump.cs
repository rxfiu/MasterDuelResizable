#if DEBUG
using System;
using System.IO;
using System.Text;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace MasterDuelResizable;

/// F11: write every visible UI element (RectTransform tree) to BepInEx\ui_dump.txt,
/// so specific panels can be located by name and re-anchored.
internal static class UiDump
{
    public static void Run()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"UI dump  screen {Screen.width}x{Screen.height}  {DateTime.Now:HH:mm:ss}");
            sb.AppendLine("format: path | anchorMin anchorMax pivot | anchoredPos sizeDelta | rect | components");
            sb.AppendLine();

            var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
            int roots = 0, nodes = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var rt = all[i].TryCast<RectTransform>();
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                var parent = rt.parent;
                if (parent != null && parent.TryCast<RectTransform>() != null) continue;   // not a UI root
                roots++;
                Walk(rt, rt.name, 0, sb, ref nodes);
            }

            DumpCards(sb);

            string path = Path.Combine(BepInEx.Paths.BepInExRootPath, "ui_dump.txt");
            File.WriteAllText(path, sb.ToString());
            Plugin.L.LogInfo($"UI dump: {roots} roots, {nodes} visible elements -> {path}");
        }
        catch (Exception e)
        {
            Plugin.L.LogError($"UI dump failed: {e}");
        }
    }

    private static void Walk(RectTransform rt, string path, int depth, StringBuilder sb, ref int nodes)
    {
        if (depth > 25) return;
        nodes++;

        var r = rt.rect;
        sb.Append(new string(' ', depth * 2))
          .Append(path)
          .Append(" | ").Append(V(rt.anchorMin)).Append(' ').Append(V(rt.anchorMax)).Append(' ').Append(V(rt.pivot))
          .Append(" | ").Append(V(rt.anchoredPosition)).Append(' ').Append(V(rt.sizeDelta))
          .Append(" | ").Append($"{r.width:F0}x{r.height:F0}")
          .Append(" | ").Append(Components(rt.gameObject))
          .AppendLine();

        for (int i = 0; i < rt.childCount; i++)
        {
            var child = rt.GetChild(i)?.TryCast<RectTransform>();
            if (child == null || !child.gameObject.activeInHierarchy) continue;
            Walk(child, path + "/" + child.name, depth + 1, sb, ref nodes);
        }
    }

    private static string V(Vector2 v) => $"({v.x:0.##},{v.y:0.##})";

    /// Every active CardRoot (3D card): hierarchy path, world pos, screen pos on Camera3D, parent components.
    private static void DumpCards(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine("=== 3D cards (CardRoot) : path | world | screen(Camera3D, y from bottom) | components up the chain ===");
        try
        {
            Type cr = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "Assembly-CSharp") { cr = a.GetType("YgomGame.Duel.CardRoot"); break; }
            if (cr == null) { sb.AppendLine("CardRoot type not found"); return; }

            Camera cam = null;
            var cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++) if (cams[i] != null && cams[i].name == "Camera3D") { cam = cams[i]; break; }

            var objs = Resources.FindObjectsOfTypeAll(Il2CppType.From(cr));
            for (int i = 0; i < objs.Length; i++)
            {
                var comp = objs[i]?.TryCast<Component>();
                if (comp == null || !comp.gameObject.activeInHierarchy) continue;
                var t = comp.transform;
                string p = t.name;
                string chain = "";
                for (var q = t.parent; q != null; q = q.parent)
                {
                    p = q.name + "/" + p;
                    string cs = Components(q.gameObject);
                    if (cs.Length > 0 && chain.Length < 300) chain += $" <{q.name}:{cs}>";
                }
                var w = t.position;
                string scr = cam != null ? V2(cam.WorldToScreenPoint(w)) : "?";
                sb.AppendLine($"{p} | ({w.x:0.#},{w.y:0.#},{w.z:0.#}) | {scr} |{chain}");
            }
        }
        catch (Exception e) { sb.AppendLine("card dump failed: " + e.Message); }
    }

    private static string V2(Vector3 v) => $"({v.x:0},{v.y:0})";

    private static string Components(GameObject go)
    {
        try
        {
            var comps = go.GetComponents(Il2CppType.Of<Component>());
            var sb = new StringBuilder();
            for (int i = 0; i < comps.Length; i++)
            {
                var c = comps[i];
                if (c == null) continue;
                string n = c.GetIl2CppType().Name;
                if (n == "RectTransform" || n == "CanvasRenderer") continue;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(n);
            }
            return sb.ToString();
        }
        catch { return "?"; }
    }
}
#endif