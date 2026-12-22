// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfProc - everything the renderer draws that does not come from a package, built in code once:
 * the sky dome with its stars, the screen quads, the torch in the hand, the werewolf's claws, the
 * vignette, and three small textures (marker pin, glow dot, a plain crewmate for the moments before
 * a player's own picture exists). No game texture is used for any of them.
 */

using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static class NfProc
{
    private static Mesh quad, fullscreen, billboard, torch, lens, claws, vignette;
    /// One dome per kind: the beast's view swaps the map's sky for "night" and back.
    private static readonly Dictionary<string, Mesh> skies = new();
    private static Texture2D marker, glow, crew;

    /// Clip-space quad covering the screen (drawn with identity matrices).
    public static Mesh Fullscreen()
    {
        if (fullscreen.Alive()) return fullscreen;
        fullscreen = NfLight.Rebuild(null, "nf_full",
            new List<Vector3> { new(-1, -1, 0.5f), new(1, -1, 0.5f), new(1, 1, 0.5f), new(-1, 1, 0.5f) },
            new List<Color> { Color.white, Color.white, Color.white, Color.white },
            new List<int> { 0, 2, 1, 0, 3, 2 },
            new List<Vector2> { new(0, 0), new(1, 0), new(1, 1), new(0, 1) });
        return fullscreen;
    }

    /// Unit quad, foot point at the bottom centre, for figures.
    public static Mesh Billboard()
    {
        if (billboard.Alive()) return billboard;
        billboard = NfLight.Rebuild(null, "nf_bb",
            new List<Vector3> { new(-0.5f, 0, 0), new(0.5f, 0, 0), new(0.5f, 1, 0), new(-0.5f, 1, 0) },
            new List<Color> { Color.white, Color.white, Color.white, Color.white },
            new List<int> { 0, 2, 1, 0, 3, 2 },
            new List<Vector2> { new(0, 0), new(1, 0), new(1, 1), new(0, 1) });
        billboard.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
        return billboard;
    }

    /// Display quad for the main camera (local units, scaled to the camera every frame).
    public static Mesh Quad()
    {
        if (quad.Alive()) return quad;
        quad = NfLight.Rebuild(null, "nf_quad",
            new List<Vector3> { new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0.5f, 0.5f, 0), new(-0.5f, 0.5f, 0) },
            new List<Color> { Color.white, Color.white, Color.white, Color.white },
            new List<int> { 0, 2, 1, 0, 3, 2 },
            new List<Vector2> { new(0, 0), new(1, 0), new(1, 1), new(0, 1) });
        return quad;
    }

    // ------------------------------------------------------------------ sky
    /// Sky dome around the eye: a colour gradient and, for space and night, stars. Kinds: "space",
    /// "night", "dusk", "overcast"; anything else draws no sky.
    public static Mesh Sky(string kind)
    {
        if (skies.TryGetValue(kind, out var sky) && sky.Alive()) return sky;
        Color zen, hor;
        int stars;
        switch (kind)
        {
            case "space": zen = new Color(0.005f, 0.006f, 0.02f); hor = new Color(0.03f, 0.03f, 0.08f); stars = 2400; break;
            case "night": zen = new Color(0.01f, 0.015f, 0.05f); hor = new Color(0.07f, 0.09f, 0.16f); stars = 1300; break;
            case "dusk": zen = new Color(0.05f, 0.05f, 0.14f); hor = new Color(0.45f, 0.22f, 0.18f); stars = 300; break;
            case "overcast": zen = new Color(0.10f, 0.11f, 0.13f); hor = new Color(0.16f, 0.17f, 0.19f); stars = 0; break;
            default: return null;
        }
        var pos = new List<Vector3>(); var col = new List<Color>(); var idx = new List<int>();
        const float R = 300f;
        const int seg = 48, rings = 24;
        for (int i = 0; i <= rings; i++)
        {
            float th = Mathf.PI * i / rings;              // 0 = zenith
            float h = Mathf.Cos(th);
            var c = Color.Lerp(hor, zen, Mathf.Pow(Mathf.Clamp01(h), 0.6f));
            if (h < 0f) c = Color.Lerp(hor, hor * 0.35f, Mathf.Clamp01(-h * 3f));
            for (int j = 0; j <= seg; j++)
            {
                float ph = Mathf.PI * 2f * j / seg;
                pos.Add(new Vector3(Mathf.Sin(th) * Mathf.Cos(ph) * R, h * R, Mathf.Sin(th) * Mathf.Sin(ph) * R));
                col.Add(c);
            }
        }
        for (int i = 0; i < rings; i++)
            for (int j = 0; j < seg; j++)
            {
                int a0 = i * (seg + 1) + j, a1 = a0 + seg + 1;
                idx.Add(a0); idx.Add(a1); idx.Add(a1 + 1);
                idx.Add(a0); idx.Add(a1 + 1); idx.Add(a0 + 1);
            }
        var rnd = new System.Random(1207);
        for (int s = 0; s < stars; s++)
        {
            // uniform on the upper hemisphere, a little below the horizon too
            float y = (float)rnd.NextDouble() * 1.05f - 0.05f;
            float ph = (float)rnd.NextDouble() * Mathf.PI * 2f;
            float rr = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
            var dir = new Vector3(rr * Mathf.Cos(ph), y, rr * Mathf.Sin(ph));
            float big = (float)rnd.NextDouble();
            float size = (big > 0.985f ? 1.5f : big > 0.9f ? 0.9f : 0.5f) * R / 300f;
            float b = 0.35f + 0.65f * (float)rnd.NextDouble();
            var tint = (float)rnd.NextDouble() < 0.2f ? new Color(1f, 0.85f, 0.7f) : (float)rnd.NextDouble() < 0.3f ? new Color(0.75f, 0.85f, 1f) : Color.white;
            var c = tint * b * Mathf.Clamp01(y * 6f + 0.6f);
            var p = dir * (R * 0.98f);
            var t1 = Vector3.Cross(dir, Vector3.up).normalized;
            if (t1.sqrMagnitude < 0.01f) t1 = Vector3.right;
            var t2 = Vector3.Cross(dir, t1);
            int b0 = pos.Count;
            pos.Add(p + t1 * size); pos.Add(p + t2 * size); pos.Add(p - t1 * size); pos.Add(p - t2 * size);
            for (int k = 0; k < 4; k++) col.Add(c);
            idx.Add(b0); idx.Add(b0 + 1); idx.Add(b0 + 2);
            idx.Add(b0); idx.Add(b0 + 2); idx.Add(b0 + 3);
        }
        if (kind == "space" || kind == "night")
        {
            // a soft band of haze through the sky (the galaxy), as faint vertex colour quads
            for (int s = 0; s < 220; s++)
            {
                float ph = s / 220f * Mathf.PI * 2f;
                var dir = new Vector3(Mathf.Cos(ph), 0.35f + 0.25f * Mathf.Sin(ph * 2f), Mathf.Sin(ph)).normalized;
                var p = dir * (R * 0.99f);
                var t1 = Vector3.Cross(dir, Vector3.up).normalized * 6f;
                var t2 = Vector3.Cross(dir, t1).normalized * (10f + 6f * Mathf.Sin(ph * 5f));
                int b0 = pos.Count;
                var c = new Color(0.05f, 0.05f, 0.09f) * (kind == "space" ? 1f : 0.6f);
                pos.Add(p + t1 + t2); pos.Add(p - t1 + t2); pos.Add(p - t1 - t2); pos.Add(p + t1 - t2);
                col.Add(c * 0.2f); col.Add(c * 0.2f); col.Add(c); col.Add(c);
                idx.Add(b0); idx.Add(b0 + 1); idx.Add(b0 + 2);
                idx.Add(b0); idx.Add(b0 + 2); idx.Add(b0 + 3);
            }
        }
        return skies[kind] = NfLight.Rebuild(sky, "nf_sky", pos, col, idx);
    }

    // ------------------------------------------------------------------ hand: torch
    /// The torch in view space (+Z forward, +Y up, +X right; metres). Body and head in one mesh.
    public static Mesh Torch()
    {
        if (torch.Alive()) return torch;
        var pos = new List<Vector3>(); var col = new List<Color>(); var idx = new List<int>();
        var body = new Color(0.16f, 0.17f, 0.2f);
        var rim = new Color(0.55f, 0.56f, 0.6f);
        var grip = new Color(0.09f, 0.09f, 0.1f);
        // barrel along +Z: radius profile (z, r, colour)
        var prof = new (float z, float r, Color c)[]
        {
            (-0.32f, 0.026f, grip), (-0.26f, 0.029f, grip), (-0.2f, 0.029f, grip), (-0.12f, 0.029f, body),
            (-0.03f, 0.031f, body), (0.0f, 0.04f, rim), (0.05f, 0.046f, body), (0.085f, 0.047f, rim), (0.09f, 0.043f, rim),
        };
        Lathe(pos, col, idx, prof, 20);
        torch = NfLight.Rebuild(torch, "nf_torchhand", pos, col, idx);
        return torch;
    }

    /// The torch's glass: drawn self-lit on top of the body.
    public static Mesh Lens()
    {
        if (lens.Alive()) return lens;
        var pos = new List<Vector3> { new(0, 0, 0.088f) };
        var col = new List<Color> { new(1f, 0.97f, 0.85f) };
        var idx = new List<int>();
        for (int i = 0; i <= 20; i++)
        {
            float a = i * Mathf.PI * 2f / 20;
            pos.Add(new Vector3(Mathf.Cos(a) * 0.04f, Mathf.Sin(a) * 0.04f, 0.088f));
            col.Add(new Color(1f, 0.85f, 0.55f));
        }
        for (int i = 1; i <= 20; i++) { idx.Add(0); idx.Add(i); idx.Add(i + 1); }
        lens = NfLight.Rebuild(lens, "nf_lens", pos, col, idx);
        return lens;
    }

    private static void Lathe(List<Vector3> pos, List<Color> col, List<int> idx, (float z, float r, Color c)[] prof, int seg)
    {
        var light = new Vector3(0.4f, 0.8f, -0.3f).normalized;
        int b = pos.Count;
        for (int i = 0; i < prof.Length; i++)
            for (int j = 0; j <= seg; j++)
            {
                float a = j * Mathf.PI * 2f / seg;
                var n = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                pos.Add(new Vector3(n.x * prof[i].r, n.y * prof[i].r, prof[i].z));
                float l = 0.35f + 0.65f * Mathf.Max(0f, Vector3.Dot(n, light)) + 0.25f * Mathf.Pow(Mathf.Max(0f, Vector3.Dot(n, light)), 12f);
                col.Add(prof[i].c * l + new Color(0.03f, 0.03f, 0.04f));
            }
        for (int i = 0; i + 1 < prof.Length; i++)
            for (int j = 0; j < seg; j++)
            {
                int a0 = b + i * (seg + 1) + j, a1 = a0 + seg + 1;
                idx.Add(a0); idx.Add(a1); idx.Add(a1 + 1);
                idx.Add(a0); idx.Add(a1 + 1); idx.Add(a0 + 1);
            }
    }

    // ------------------------------------------------------------------ hand: claws
    /// Two clawed paws at the bottom corners, in view space.
    public static Mesh Claws()
    {
        if (claws.Alive()) return claws;
        var pos = new List<Vector3>(); var col = new List<Color>(); var idx = new List<int>();
        var fur = new Color(0.13f, 0.08f, 0.06f);
        var furHi = new Color(0.30f, 0.18f, 0.12f);
        var nail = new Color(0.75f, 0.70f, 0.62f);
        var nailDark = new Color(0.25f, 0.2f, 0.18f);
        foreach (float side in new[] { -1f, 1f })
        {
            // the paw: a fan of fur triangles
            var c0 = new Vector3(0.36f * side, -0.34f, 0.62f);
            int b = pos.Count;
            pos.Add(c0); col.Add(furHi);
            for (int i = 0; i <= 12; i++)
            {
                float a = Mathf.Lerp(0.2f, 2.9f, i / 12f);
                float rr = 0.17f + 0.03f * Mathf.Sin(i * 2.1f);
                pos.Add(c0 + new Vector3(Mathf.Cos(a) * rr * side, Mathf.Sin(a) * rr * 0.75f - 0.05f, 0f));
                col.Add(fur);
            }
            for (int i = 1; i <= 12; i++) { idx.Add(b); idx.Add(b + i); idx.Add(b + i + 1); }
            // four claws curving up and inwards
            for (int k = 0; k < 4; k++)
            {
                float a = Mathf.Lerp(0.55f, 2.45f, k / 3f);
                var root = c0 + new Vector3(Mathf.Cos(a) * 0.15f * side, Mathf.Sin(a) * 0.11f, -0.01f);
                var dir = new Vector3(Mathf.Cos(a) * side * 0.6f - side * 0.25f, 1f, 0f).normalized;
                var perp = new Vector3(dir.y, -dir.x, 0f);
                int cb = pos.Count;
                const int n = 6;
                for (int s = 0; s <= n; s++)
                {
                    float t = s / (float)n;
                    var p = root + dir * (t * 0.13f) + new Vector3(-side * t * t * 0.05f, 0f, -0.005f);
                    float w = 0.018f * (1f - t);
                    pos.Add(p + perp * w); col.Add(Color.Lerp(nailDark, nail, t));
                    pos.Add(p - perp * w); col.Add(Color.Lerp(nailDark, nail * 0.8f, t));
                }
                for (int s = 0; s < n; s++)
                {
                    int q = cb + s * 2;
                    idx.Add(q); idx.Add(q + 2); idx.Add(q + 1);
                    idx.Add(q + 1); idx.Add(q + 2); idx.Add(q + 3);
                }
            }
        }
        claws = NfLight.Rebuild(claws, "nf_claws", pos, col, idx);
        return claws;
    }

    // ------------------------------------------------------------------ vignette
    /// Clip-space ring: transparent in the middle, its colour (alpha) at the corners.
    public static Mesh Vignette()
    {
        if (vignette.Alive()) return vignette;
        var pos = new List<Vector3>(); var col = new List<Color>(); var idx = new List<int>();
        const int n = 24;
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float x = i / (float)n * 2f - 1f, y = j / (float)n * 2f - 1f;
                float d = Mathf.Sqrt(x * x * 0.8f + y * y);
                pos.Add(new Vector3(x, y, 0.5f));
                col.Add(new Color(1f, 1f, 1f, NfMath.Smooth(0.55f, 1.45f, d)));
            }
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i;
                idx.Add(a); idx.Add(a + n + 2); idx.Add(a + 1);
                idx.Add(a); idx.Add(a + n + 1); idx.Add(a + n + 2);
            }
        vignette = NfLight.Rebuild(vignette, "nf_vignette", pos, col, idx);
        return vignette;
    }

    // ------------------------------------------------------------------ small textures
    private static Texture2D MakeTex(int w, int h, System.Func<float, float, Color> f)
    {
        var t = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = f((x + 0.5f) / w, (y + 0.5f) / h);
        t.SetPixels32(px);
        t.Apply(true, true);
        t.hideFlags = HideFlags.HideAndDontSave;
        Object.DontDestroyOnLoad(t);
        return t;
    }

    /// A glowing pin: a diamond over a soft glow, white (tinted per marker).
    public static Texture2D Marker() => marker.Alive() ? marker : marker = MakeTex(64, 128, (u, v) =>
    {
        float dx = Mathf.Abs(u - 0.5f) * 2f, dy = Mathf.Abs(v - 0.62f) / 0.36f;
        float diamond = 1f - NfMath.Smooth(0.85f, 1f, dx + dy);
        float stem = (1f - NfMath.Smooth(0.06f, 0.1f, Mathf.Abs(u - 0.5f))) * (1f - NfMath.Smooth(0.2f, 0.26f, v)) * NfMath.Smooth(0.0f, 0.04f, v);
        float halo = Mathf.Pow(Mathf.Max(0f, 1f - Mathf.Sqrt((u - 0.5f) * (u - 0.5f) * 4f + (v - 0.62f) * (v - 0.62f) * 4f)), 2f) * 0.6f;
        float core = 1f - NfMath.Smooth(0.25f, 0.5f, dx + dy);
        float a = Mathf.Clamp01(Mathf.Max(Mathf.Max(diamond, stem), halo));
        float b = 0.75f + 0.25f * core;
        return new Color(b, b, b, a);
    });

    /// A soft round glow (eyes, small lights).
    public static Texture2D Glow() => glow.Alive() ? glow : glow = MakeTex(64, 64, (u, v) =>
    {
        float d = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - 0.5f) * (v - 0.5f)) * 2f;
        float a = Mathf.Pow(Mathf.Max(0f, 1f - d), 1.6f);
        float core = 1f - NfMath.Smooth(0.15f, 0.35f, d);
        return new Color(1f, 1f - 0.2f * (1f - core), 1f - 0.4f * (1f - core), a);
    });

    /// A plain crewmate (white, tinted with the player's colour) for the frames before the real
    /// picture of a player exists.
    public static Texture2D Crew() => crew.Alive() ? crew : crew = MakeTex(64, 96, (u, v) =>
    {
        float x = (u - 0.5f) * 2f, y = v;
        bool body = (x * x / 0.72f + Mathf.Pow(Mathf.Max(0f, y - 0.55f) / 0.42f, 2f) <= 1f && y > 0.18f && Mathf.Abs(x) < 0.85f);
        bool legs = y <= 0.2f && Mathf.Abs(x) < 0.82f && Mathf.Abs(x) > 0.08f;
        bool pack = x < -0.78f && x > -1f && y > 0.3f && y < 0.7f;
        bool visor = (Mathf.Pow((x - 0.25f) / 0.5f, 2f) + Mathf.Pow((y - 0.66f) / 0.12f, 2f)) <= 1f;
        if (visor) return new Color(0.6f, 0.85f, 0.95f, 1f);
        if (body || legs || pack) { float s = 0.75f + 0.25f * Mathf.Clamp01(1f - Mathf.Abs(x + 0.3f)); return new Color(s, s, s, 1f); }
        return new Color(0f, 0f, 0f, 0f);
    });

    /// The face of a stand-in door blade (NfWorld.FallbackDoors): a steel bulkhead with a framed panel, a
    /// recessed middle seam and a yellow and black warning band near the floor. u runs across the door,
    /// v up from the floor.
    public static Texture2D DoorPanel() => doorPanel.Alive() ? doorPanel : doorPanel = MakeTex(128, 256, (u, v) =>
    {
        var steel = new Color(0.50f, 0.55f, 0.60f, 1f);
        float edge = Mathf.Min(Mathf.Min(u, 1f - u) * 2.2f, Mathf.Min(v, 1f - v) * 4.4f);
        // outer frame, darker, with a soft bevel
        if (edge < 0.06f) return Dim(steel, 0.55f + 2.5f * edge);
        // the warning band
        if (v > 0.07f && v < 0.15f)
        {
            bool yellow = Mathf.Repeat((u * 2.2f + v * 4.4f) * 2.5f, 1f) < 0.5f;
            return yellow ? new Color(0.92f, 0.74f, 0.16f, 1f) : new Color(0.12f, 0.12f, 0.13f, 1f);
        }
        // middle seam where the leaves meet
        float seam = Mathf.Abs(u - 0.5f);
        if (seam < 0.012f) return Dim(steel, 0.45f);
        // two inset panels per leaf
        float pu = Mathf.Repeat(u * 2f, 1f), pv = v < 0.55f ? (v - 0.19f) / 0.33f : (v - 0.58f) / 0.36f;
        bool inPanel = pu > 0.12f && pu < 0.88f && pv > 0f && pv < 1f;
        if (inPanel)
        {
            float rim = Mathf.Min(Mathf.Min(pu - 0.12f, 0.88f - pu) * 3f, Mathf.Min(pv, 1f - pv));
            float k = rim < 0.03f ? 0.78f : 1.08f - 0.06f * v;
            return new Color(steel.r * k, steel.g * k, steel.b * k * 1.02f, 1f);
        }
        float n = 0.96f + 0.04f * Mathf.PerlinNoise(u * 9f, v * 17f);
        return new Color(steel.r * n, steel.g * n, steel.b * n, 1f);
    });
    private static Texture2D doorPanel;
    private static Color Dim(Color c, float k) => new(c.r * k, c.g * k, c.b * k, 1f);
}
