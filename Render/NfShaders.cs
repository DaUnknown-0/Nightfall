// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfShaders - the shaders the renderer borrows from the game, and the materials built from them.
 *
 * There is no Unity editor behind this mod, so it cannot ship shaders of its own. What Among Us
 * carries in its build is fixed; the renderer is assembled from that:
 *
 *   Hidden/Internal-Colored   vertex colour times _Color, with blend factors, depth write, depth
 *                             test and culling all exposed as properties. Nearly everything that is
 *                             not a texture runs on it: the depth pre-pass, the light passes, fog,
 *                             sky, the hand.
 *   Unlit/Texture             texture only, writes depth, no blending. The opaque world.
 *   Sprites/Default           texture times vertex colour, alpha blended, no depth write. Figures,
 *                             glass, and the fallback for everything textured.
 *   additive / cut-out        optional (Legacy particle additive, Unlit/Transparent Cutout). When the
 *                             build lacks them the renderer falls back to Sprites/Default.
 *
 * Which of these exist is logged once per session, so a future Among Us build that strips one shows
 * up in the log instead of as a black screen.
 */

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nightfall;

internal static class NfShaders
{
    public static Shader Colored, Sprite, Opaque, Cutout, Additive;
    private static bool probed;
    private static readonly Dictionary<long, Material> colored = new();
    private static readonly Dictionary<int, Material> opaque = new(), sprite = new(), cutout = new(), additive = new();

    public static bool Ready => Colored != null && Sprite != null;

    private static readonly string[] Survey =
    {
        "Hidden/Internal-Colored", "Sprites/Default", "Unlit/Texture", "Unlit/Transparent", "Unlit/Transparent Cutout",
        "Unlit/Color", "Legacy Shaders/Particles/Additive", "Mobile/Particles/Additive", "Legacy Shaders/Particles/Alpha Blended",
        "Particles/Standard Unlit", "Legacy Shaders/VertexLit", "Legacy Shaders/Diffuse", "Standard", "Skybox/Procedural",
        "Legacy Shaders/Transparent/Cutout/VertexLit", "UI/Default", "Hidden/BlitCopy",
    };

    public static void Probe()
    {
        if (probed) { Revive(); return; }
        probed = true;
        var found = new List<string>();
        foreach (var n in Survey)
        {
            Shader s = null;
            try { s = Shader.Find(n); } catch { }
            bool ok = s != null && s.isSupported;
            found.Add($"{n}={(s == null ? "missing" : ok ? "ok" : "unsupported")}");
        }
        NightfallPlugin.Logger?.LogInfo("[Nightfall] shaders: " + string.Join(", ", found));
        Resolve();
        if (NightfallDiag.Active)
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Shader>());
                var names = new List<string>();
                foreach (var o in all) if (o != null) names.Add(o.name);
                names.Sort();
                NightfallPlugin.Logger?.LogInfo($"[Nightfall/Diag] {names.Count} shaders loaded: " + string.Join(" | ", names));
            }
            catch (System.Exception e) { NightfallPlugin.Logger?.LogInfo("[Nightfall/Diag] shader list failed: " + e.Message); }
        }
    }

    private static bool hadOpaque, hadCutout, hadAdditive;

    private static void Resolve()
    {
        Colored = Find("Hidden/Internal-Colored");
        Sprite = Find("Sprites/Default");
        Opaque = Find("Unlit/Texture");
        Cutout = Find("Unlit/Transparent Cutout");
        Additive = Find("Legacy Shaders/Particles/Additive") ?? Find("Mobile/Particles/Additive");
        hadOpaque |= Opaque != null; hadCutout |= Cutout != null; hadAdditive |= Additive != null;
    }

    /// The game throws unused assets away between rounds. A shader without a living material went with them, and the
    /// next round failed on "new Material(null)". They are held now (Find), and looked up again should one be gone.
    public static void Revive()
    {
        if (!probed || (Ready && (Opaque != null || !hadOpaque) && (Cutout != null || !hadCutout) && (Additive != null || !hadAdditive))) return;
        Resolve();
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] shaders looked up again: colored {Colored != null}, sprite {Sprite != null}, opaque {Opaque != null}.");
    }

    private static Shader Find(string n)
    {
        try
        {
            var s = Shader.Find(n);
            if (s == null || !s.isSupported) return null;
            s.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            return s;
        }
        catch { return null; }
    }

    private static Material Keep(Material m)
    {
        m.hideFlags = HideFlags.HideAndDontSave;
        Object.DontDestroyOnLoad(m);
        return m;
    }

    /// Internal-Colored with the given state. Cached per state.
    public static Material ColoredMat(BlendMode src, BlendMode dst, bool zwrite, CompareFunction ztest, CullMode cull)
    {
        long key = (long)src | ((long)dst << 8) | ((zwrite ? 1L : 0L) << 16) | ((long)ztest << 20) | ((long)cull << 28);
        if (colored.TryGetValue(key, out var m) && m != null) return m;
        m = Keep(new Material(Colored));
        m.SetInt("_SrcBlend", (int)src);
        m.SetInt("_DstBlend", (int)dst);
        m.SetInt("_ZWrite", zwrite ? 1 : 0);
        m.SetInt("_ZTest", (int)ztest);
        m.SetInt("_Cull", (int)cull);
        m.SetColor("_Color", Color.white);
        colored[key] = m;
        return m;
    }

    public static Material OpaqueMat(Texture t)
    {
        if (Opaque == null) return null;
        int id = t != null ? t.GetInstanceID() : 0;
        if (opaque.TryGetValue(id, out var m) && m != null) return m;
        m = Keep(new Material(Opaque));
        m.mainTexture = t != null ? t : Texture2D.whiteTexture;
        opaque[id] = m;
        return m;
    }

    public static Material SpriteMat(Texture t)
    {
        int id = t != null ? t.GetInstanceID() : 0;
        if (sprite.TryGetValue(id, out var m) && m != null) return m;
        m = Keep(new Material(Sprite));
        m.mainTexture = t != null ? t : Texture2D.whiteTexture;
        m.SetColor("_Color", Color.white);
        m.SetColor("_RendererColor", Color.white);
        sprite[id] = m;
        return m;
    }

    public static Material CutoutMat(Texture t, float cutoff)
    {
        if (Cutout == null) return null;
        int id = t != null ? t.GetInstanceID() : 0;
        if (cutout.TryGetValue(id, out var m) && m != null) return m;
        m = Keep(new Material(Cutout));
        m.mainTexture = t != null ? t : Texture2D.whiteTexture;
        m.SetFloat("_Cutoff", cutoff);
        cutout[id] = m;
        return m;
    }

    public static Material AdditiveMat(Texture t)
    {
        if (Additive == null) return null;
        int id = t != null ? t.GetInstanceID() : 0;
        if (additive.TryGetValue(id, out var m) && m != null) return m;
        m = Keep(new Material(Additive));
        m.mainTexture = t != null ? t : Texture2D.whiteTexture;
        m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        additive[id] = m;
        return m;
    }

    /// Drops the per-texture materials (the textures belong to one map). The state materials stay.
    public static void ReleaseTextureMaterials()
    {
        foreach (var d in new[] { opaque, sprite, cutout, additive })
        {
            foreach (var m in d.Values) { try { if (m != null) Object.Destroy(m); } catch { } }
            d.Clear();
        }
    }
}
