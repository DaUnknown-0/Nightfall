// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfLight - the light model, once for the screen and once for the rules.
 *
 * THE SCREEN. The game's shaders know no lights, so the light is drawn as geometry, into a buffer of
 * half the screen's size without multisampling (cheap: a quarter of the pixels, a quarter of the
 * samples), which is then laid over the full picture with a bilinear filter. The buffer holds the
 * darkness D = product of (1 - a) over every light layer; the picture is multiplied by K * (1 - D),
 * which is K * (1 - exp(-light / K)): linear in the dark, softly saturating in a bright hot spot.
 * The layers are depth-tested shells: a sphere of radius r around the torch, drawn with the depth
 * test "greater or equal", touches exactly the pixels whose surface lies closer than r. More than a
 * hundred such shells, spaced so that each one changes the light by the same small fraction, add up
 * to the falloff at every pixel with no per-pixel shader at all; the bilinear upscale softens what is
 * left of each step. The shells are spherical caps around the torch axis whose vertex alpha carries
 * the soft cone. The fog works the same way with the depth test the other way round, into the same
 * buffer once the light is laid over the picture: every sphere in front of a surface moves it a
 * little towards the fog colour.
 *
 * Three sources light the picture besides the ambient: the torch (a wide, soft beam, ScreenCone),
 * scattered light round the player (ScreenSpill) and the lamps of the map with its glowing parts
 * (LampMesh, NfWorld.Lamps). A lamp sits in the middle of the view, not round the eye, so its shells
 * are drawn twice: the far halves light everything in front of them, the near halves take that back
 * for everything in front of the lamp, which leaves the surfaces inside its sphere.
 *
 * THE RULES. Who is visible is decided on the CPU from its own functions (TorchAt, LampsAt), from
 * the game's own light radius and from a line test against the game's own colliders. Every machine
 * computes the same answer, whatever its resolution or graphics card: a better machine sees the
 * picture sharper, never further or brighter. The picture's softer beam, spill and lamp light are
 * deliberately not part of the rules, so they make nobody visible earlier than the rules allow.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static class NfLight
{
    // ---- the torch: THE RULES ---------------------------------------------------------------
    // Cone, TorchAtten, Spill and TorchAt decide who can be seen (NightfallView.PersonVisible). They are
    // frozen: the picture may be softer and wider than this (see "the picture" below), the rules may not,
    // so the new scattered light makes nobody visible earlier than before.
    public const float ConeInner = 0.21f;    // rad, full beam
    public const float ConeOuter = 0.72f;    // rad, where the beam's soft edge has run out

    /// Falloff of the torch with distance, 1 at the hand, 0 at the range.
    public static float TorchAtten(float d, float range)
    {
        float k = d / Mathf.Max(0.5f, 0.38f * range);
        return 1f / (1f + k * k) * (1f - NfMath.Smooth(0.68f * range, range, d));
    }

    /// Angular profile of the beam: a soft edge and a brighter hot spot. The edge falls off squared, so
    /// its last few per cent run out over a wide angle instead of ending in a visible rim (the display's
    /// gamma lifts exactly those dim values).
    public static float Cone(float theta)
    {
        float e = 1f - NfMath.Smooth(ConeInner, ConeOuter, theta);
        return e * e + 0.35f * (1f - NfMath.Smooth(0f, ConeInner, theta));
    }

    /// The close-range spill all round the player, so that a wall right beside you is not black.
    public static float Spill(float d) => 0.10f * (1f - NfMath.Smooth(0.4f, 2.4f, d));

    /// Torch light (scalar) at a world point, the same value the shells draw there.
    public static float TorchAt(Vector3 point, Vector3 origin, Vector3 dir, Vector3 eye, float range, float power)
    {
        var v = point - origin;
        float d = v.magnitude;
        float theta = d > 1e-3f ? Mathf.Acos(Mathf.Clamp(Vector3.Dot(v / d, dir), -1f, 1f)) : 0f;
        float t = d < range ? TorchAtten(d, range) * Cone(theta) * power * 1.15f : 0f;
        return t + Spill(Vector3.Distance(point, eye)) * power;
    }

    // ---- the torch: THE PICTURE ---------------------------------------------------------------
    // A real torch: a bright core, a wide soft half-shadow that runs out without an edge, and a faint
    // wide spill. Three bell curves instead of one disc with a rim; the last one reaches the edge of
    // the screen, so no circle can be read anywhere. Distance falloff as in TorchAtten.
    public const float ScreenConeMax = 1.45f;   // rad, where the widest lobe has run out

    public static float ScreenCone(float theta)
    {
        float a = theta / 0.15f, b = theta / 0.36f;
        float w = 1f - NfMath.Smooth(0f, ScreenConeMax, theta);
        return 0.45f * Mathf.Exp(-a * a) + 0.72f * Mathf.Exp(-b * b) + 0.16f * w * w;
    }

    /// Scattered light round the player on screen: the near floor, the own feet, a wall beside you.
    public static float ScreenSpill(float d) => 0.17f * (1f - NfMath.Smooth(0.3f, 3.4f, d));

    // ---- lamps of the map on screen ---------------------------------------------------------
    /// Peak light a lamp adds next to itself (strength 1). Falls off as (1 - d / r) squared.
    public const float LampPeak = 0.32f;
    private const int LampShells = 10;
    private static Mesh lampBack, lampFront;

    /// Unit-radius light shells for one lamp. Drawn twice with the depth test "greater or equal":
    /// the far halves (vertex alpha a) darken-multiply everything in front of them by (1 - a), the
    /// near halves undo that for everything in front of the lamp (alpha a / (1 - a), drawn with a
    /// negative colour alpha, so the factor becomes 1 + a / (1 - a) = 1 / (1 - a)). What is left is
    /// exactly the surfaces inside the sphere. Needs a float light buffer (no clamping of the factor).
    public static Mesh LampMesh(bool front)
    {
        if (lampBack.Alive() && lampFront.Alive()) return front ? lampFront : lampBack;
        var pb = new List<Vector3>(); var cb = new List<Color>(); var ib = new List<int>();
        var pf = new List<Vector3>(); var cf = new List<Color>(); var iF = new List<int>();
        float step = LampPeak / LampShells;
        for (int k = 0; k < LampShells; k++)
        {
            // radius where (1 - x)^2 has fallen to k / LampShells of the peak
            float x = 1f - Mathf.Sqrt(k / (float)LampShells);
            float a = LayerAlpha(step);
            Sphere(pb, cb, ib, x, new Color(0f, 0f, 0f, a), 20, 10);
            Sphere(pf, cf, iF, x, new Color(0f, 0f, 0f, a / (1f - a)), 20, 10);
        }
        lampBack = Rebuild(lampBack, "nf_lamp_back", pb, cb, ib);
        lampFront = Rebuild(lampFront, "nf_lamp_front", pf, cf, iF);
        return front ? lampFront : lampBack;
    }

    // ---- ambient ------------------------------------------------------------------------------
    public static Color Ambient(PackData p, float level)
    {
        var a = Color.Lerp(p.AmbientDark, p.AmbientLit, NfMath.Clamp01(level));
        a.a = 1f;
        return a;
    }

    public static float Lum(Color c) => 0.3f * c.r + 0.55f * c.g + 0.15f * c.b;

    /// Light of the map's lamps at a point, for figures and moving things. The game's colliders
    /// decide whether a lamp reaches it (no light through walls).
    public static Color LampsAt(PackData p, Vector3 point, float time, float level)
    {
        var sum = new Color(0f, 0f, 0f, 0f);
        if (p == null) return sum;
        // At night the lamps of the map are off as far as figures are concerned, except what the
        // package declares as flicker (emergency lights) which keeps a share.
        float onShare = Mathf.Lerp(0.18f, 1f, NfMath.Clamp01(level));
        int used = 0;
        foreach (var l in p.Lights)
        {
            float d = Vector3.Distance(point, l.Pos);
            if (d >= l.Radius) continue;
            float f = 1f - d / l.Radius;
            f *= f;
            if (l.Flicker > 0f)
            {
                float n = Mathf.PerlinNoise(time * 7f, l.Pos.x * 3.1f + l.Pos.z);
                f *= 1f - l.Flicker * (n < 0.35f ? 0.9f : 0.15f * n);
            }
            if (f < 0.02f) continue;
            if (Blocked(new Vector2(point.x, point.z), new Vector2(l.Pos.x, l.Pos.z))) continue;
            sum += l.Color * (f * onShare);
            if (++used >= 6) break;
        }
        return sum;
    }

    // Walls of the game: Ship (9), Shadow (10), Objects (11) - the same colliders that cast the
    // shadows of the top-down view.
    public const int WallMask = (1 << 9) | (1 << 10) | (1 << 11);

    /// Is the line from a to b cut by a wall of the game? Triggers never count: on several maps the
    /// room areas, footstep zones and ambience zones are trigger colliders on the wall layer (9) and
    /// cover whole rooms, so a line test that hit them found a "wall" between any two people and
    /// nobody was ever shown.
    /// Autotest only: let the line test hit triggers again (the old behaviour), for before/after checks.
    internal static bool DiagHitTriggers;

    private static bool inFrame, frameHitTriggers;

    /// The view asks for dozens of lines per frame: it switches the triggers off once before and restores the
    /// game's setting once after, instead of round every single line.
    public static void BeginFrame()
    {
        frameHitTriggers = Physics2D.queriesHitTriggers;
        if (frameHitTriggers && !DiagHitTriggers) Physics2D.queriesHitTriggers = false;
        inFrame = true;
    }

    public static void EndFrame()
    {
        if (!inFrame) return;
        inFrame = false;
        if (frameHitTriggers && !DiagHitTriggers) Physics2D.queriesHitTriggers = true;
    }

    public static bool Blocked(Vector2 a, Vector2 b)
    {
        try
        {
            if ((a - b).sqrMagnitude < 0.0004f) return false;
            if (inFrame) return Physics2D.Linecast(a, b, WallMask).m_Collider != 0;
            bool hitTriggers = Physics2D.queriesHitTriggers;
            if (!DiagHitTriggers) Physics2D.queriesHitTriggers = false;
            try { return Physics2D.Linecast(a, b, WallMask).m_Collider != 0; }
            finally { Physics2D.queriesHitTriggers = hitTriggers; }
        }
        catch { return false; }
    }

    // ---- shell meshes -------------------------------------------------------------------------
    /// The light on screen saturates softly: K * (1 - exp(-light / K)). K is 3 on the rules side and on
    /// half-float pictures; an 8-bit picture uses 2 (the picture only, never the rules).
    public const float ScreenK = 3f;
    public static float Saturate(float light, float k = ScreenK) => k * (1f - Mathf.Exp(-Mathf.Max(0f, light) / k));

    /// Layer alpha for a light step x: one layer of the darkness product, 1 - exp(-x / K).
    private static float LayerAlpha(float x) => 1f - Mathf.Exp(-Mathf.Max(0f, x) / ScreenK);

    private const int TorchShells = 160, CapRings = 24, CapSegments = 40;
    private const int SpillShells = 20, FogShells = 64;
    /// The torch's brightness on screen at the axis relative to ScreenCone (about the old centre value).
    private const float ScreenTorchGain = 1.3f;

    private static Mesh torchMesh, spillMesh, fogMesh;
    private static float fogStart = -1f, fogEnd = -1f;

    /// TorchAtten for a range of 1. For every range the game gives (at least 2) the falloff depends on
    /// d / range only, so one mesh built for range 1 serves every range, scaled (no rebuild while the
    /// light radius changes, as it does through a whole lights sabotage).
    private static float UnitAtten(float x)
    {
        float k = x / 0.38f;
        return 1f / (1f + k * k) * (1f - NfMath.Smooth(0.68f, 1f, x));
    }

    /// Radius (range 1) at which the falloff reaches `level` (bisection; it falls monotonically).
    private static float RadiusFor(float level)
    {
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 40; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (UnitAtten(mid) > level) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// The torch shells in the torch's own space (+Z is the beam axis) for range 1; draw them scaled by
    /// the range. The radii
    /// are placed so that the falloff drops by the same ratio from one shell to the next (plus a small
    /// floor, so the dim tail is covered too): every step is a few per cent of the light around it.
    public static Mesh TorchMesh()
    {
        if (torchMesh.Alive()) return torchMesh;
        var pos = new List<Vector3>();
        var col = new List<Color>();
        var idx = new List<int>();
        const float eps = 0.012f;
        float gTop = Mathf.Log(1f + eps), gBottom = Mathf.Log(eps);
        float prevAtten = 1f;
        float thetaMax = ScreenConeMax;
        for (int s = 1; s <= TorchShells; s++)
        {
            float level = Mathf.Exp(gTop + (gBottom - gTop) * s / TorchShells) - eps;
            float r = s == TorchShells ? 1f : Mathf.Max(0.03f, RadiusFor(level));
            float at = s == TorchShells ? 0f : UnitAtten(r);
            float step = Mathf.Max(0f, prevAtten - at);
            prevAtten = at;
            if (step <= 1e-5f) continue;
            int b = pos.Count;
            pos.Add(new Vector3(0f, 0f, r));
            col.Add(new Color(0f, 0f, 0f, LayerAlpha(step * ScreenCone(0f) * ScreenTorchGain)));
            for (int ring = 1; ring <= CapRings; ring++)
            {
                // rings closer together near the axis, where the profile bends most
                float th = thetaMax * Mathf.Pow(ring / (float)CapRings, 1.35f);
                float a = LayerAlpha(step * ScreenCone(th) * ScreenTorchGain);
                for (int seg = 0; seg < CapSegments; seg++)
                {
                    float ph = seg * Mathf.PI * 2f / CapSegments;
                    pos.Add(new Vector3(Mathf.Sin(th) * Mathf.Cos(ph) * r, Mathf.Sin(th) * Mathf.Sin(ph) * r, Mathf.Cos(th) * r));
                    col.Add(new Color(0f, 0f, 0f, a));
                }
            }
            for (int seg = 0; seg < CapSegments; seg++)
            {
                int n = (seg + 1) % CapSegments;
                idx.Add(b); idx.Add(b + 1 + seg); idx.Add(b + 1 + n);
            }
            for (int ring = 1; ring < CapRings; ring++)
            {
                int r0 = b + 1 + (ring - 1) * CapSegments, r1 = b + 1 + ring * CapSegments;
                for (int seg = 0; seg < CapSegments; seg++)
                {
                    int n = (seg + 1) % CapSegments;
                    idx.Add(r0 + seg); idx.Add(r1 + seg); idx.Add(r1 + n);
                    idx.Add(r0 + seg); idx.Add(r1 + n); idx.Add(r0 + n);
                }
            }
        }
        torchMesh = Rebuild(torchMesh, "nf_torch", pos, col, idx);
        return torchMesh;
    }

    /// Spill spheres around the eye (unit: world units, not scaled).
    public static Mesh SpillMesh()
    {
        if (spillMesh.Alive()) return spillMesh;
        var pos = new List<Vector3>(); var col = new List<Color>(); var idx = new List<int>();
        float prev = ScreenSpill(0f);
        for (int s = 1; s <= SpillShells; s++)
        {
            float r = 0.2f + s * (3.2f / SpillShells);
            float v = ScreenSpill(r);
            float step = Mathf.Max(0f, prev - v);
            prev = v;
            if (s == SpillShells) step += v;
            Sphere(pos, col, idx, r, new Color(0f, 0f, 0f, LayerAlpha(step)), 24, 12);
        }
        spillMesh = Rebuild(spillMesh, "nf_spill", pos, col, idx);
        return spillMesh;
    }

    /// Remaining visibility after fog shell k of FogShells: eases in, ends at zero.
    private static float FogRemain(int k) => k >= FogShells ? 0f : 1f - NfMath.Smooth(0f, 1f, k / (float)FogShells) * 0.97f;

    /// Fog spheres around the eye: each one moves what lies beyond it a step towards the fog colour;
    /// the last one (at `end`) is opaque, so nothing past the view distance can be read. Vertex
    /// colour (a, a, a, a) for the blend "one, one minus source alpha" into a buffer cleared to
    /// (1, 1, 1, 0): the colour stays 1, the alpha becomes the fog share.
    /// `scale`: draw the mesh scaled by it. While only the view distance changes (start and end in the
    /// same ratio, as during a lights sabotage) the mesh is scaled instead of rebuilt.
    public static Mesh FogMesh(float start, float end, out float scale)
    {
        scale = 1f;
        if (fogMesh.Alive() && fogEnd > 0f && Mathf.Abs(start / end - fogStart / fogEnd) < 0.02f)
        {
            scale = end / fogEnd;
            return fogMesh;
        }
        fogStart = start; fogEnd = end;
        if (fogMesh.Alive() && fogPos != null)
        {
            // only the radii differ: move the points, keep colours and triangles
            unsafe
            {
                var p = (UnityEngine.Vector3*)IntPtr.Add(fogPos.Pointer, 4 * IntPtr.Size);
                int per = fogUnit.Length;
                for (int k = 1; k <= FogShells; k++)
                {
                    float r = start + (end - start) * k / FogShells;
                    for (int i = 0; i < per; i++, p++) { p->x = fogUnit[i].x * r; p->y = fogUnit[i].y * r; p->z = fogUnit[i].z * r; }
                }
            }
            fogMesh.vertices = fogPos;
            return fogMesh;
        }
        const int seg = 36, rings = 18, points = (seg + 1) * (rings + 1);
        var pos = new List<Vector3>(points * FogShells); var col = new List<Color>(points * FogShells); var idx = new List<int>(seg * rings * 6 * FogShells);
        float prevRemain = 1f;
        for (int k = 1; k <= FogShells; k++)
        {
            float remain = FogRemain(k);
            float a = Mathf.Clamp01(prevRemain > 1e-4f ? 1f - remain / prevRemain : 1f);
            prevRemain = remain;
            Sphere(pos, col, idx, start + (end - start) * k / FogShells, new Color(a, a, a, a), seg, rings);
        }
        fogMesh = Rebuild(fogMesh, "nf_fog", pos, col, idx, keep: true);
        var unit = new List<Vector3>(points);
        Sphere(unit, new List<Color>(points), new List<int>(), 1f, default, seg, rings);
        fogUnit = unit.ToArray();
        fogPos = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector3>(points * FogShells);
        return fogMesh;
    }

    private static Vector3[] fogUnit;       // one shell of radius 1
    private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector3> fogPos;

    /// The light geometry is about 10 MB: given back after the round, built again at the next activation.
    public static void Release()
    {
        foreach (var m in new[] { torchMesh, spillMesh, fogMesh, lampBack, lampFront })
            try { if (m.Alive()) UnityEngine.Object.Destroy(m); } catch { }
        torchMesh = spillMesh = fogMesh = lampBack = lampFront = null;
        fogUnit = null;
        fogPos = null;
        fogStart = fogEnd = -1f;
    }

    /// Fraction of fog at distance d, matching FogMesh.
    public static float FogAt(float d, float start, float end)
    {
        if (d <= start) return 0f;
        if (d >= end) return 1f;
        int k = Mathf.FloorToInt((d - start) / (end - start) * FogShells);
        return 1f - FogRemain(k);
    }

    public static void Sphere(List<Vector3> pos, List<Color> col, List<int> idx, float r, Color c, int seg, int rings)
    {
        int b = pos.Count;
        for (int i = 0; i <= rings; i++)
        {
            float th = Mathf.PI * i / rings;
            for (int j = 0; j <= seg; j++)
            {
                float ph = Mathf.PI * 2f * j / seg;
                pos.Add(new Vector3(Mathf.Sin(th) * Mathf.Cos(ph) * r, Mathf.Cos(th) * r, Mathf.Sin(th) * Mathf.Sin(ph) * r));
                col.Add(c);
            }
        }
        for (int i = 0; i < rings; i++)
            for (int j = 0; j < seg; j++)
            {
                int a0 = b + i * (seg + 1) + j, a1 = a0 + seg + 1;
                idx.Add(a0); idx.Add(a1); idx.Add(a1 + 1);
                idx.Add(a0); idx.Add(a1 + 1); idx.Add(a0 + 1);
            }
    }

    /// A new mesh in place of `m`. It goes to the graphics card without a copy in the process, unless `keep` is
    /// set (its points are changed later).
    public static Mesh Rebuild(Mesh m, string name, List<Vector3> pos, List<Color> col, List<int> idx, List<Vector2> uv = null, bool keep = false)
    {
        if (m.Alive()) UnityEngine.Object.Destroy(m);
        m = new Mesh { name = name };
        m.hideFlags = HideFlags.HideAndDontSave;
        UnityEngine.Object.DontDestroyOnLoad(m);
        if (pos.Count > 65535) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.vertices = pos.ToArray().ToIl2Cpp();
        m.colors = col.ToArray().ToIl2Cpp();
        if (uv != null) m.uv = uv.ToArray().ToIl2Cpp();
        m.triangles = idx.ToArray().ToIl2Cpp();
        m.bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);   // never culled by Unity
        if (!keep) m.UploadMeshData(true);
        return m;
    }
}
