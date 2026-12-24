// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfHand - the gloved hand with the torch, built in code once: a torch with a ribbed head, a button and
 * a coloured band, and a glove (three fingers, thumb, cuff, sleeve) that is drawn in the player's colour.
 *
 * Both meshes carry their light in the vertex colours (three soft steps, like the drawn figures) and
 * their own ink line: every part is there a second time, a little fatter, dark and wound the other way
 * round. Drawn with CullMode.Back only the far side of that shell remains, which is the line around
 * the part, also between two fingers. So the hand needs two draws, one per colour, and no shader.
 *
 * Space: the torch's own, metres, +Z along the beam, +Y up, +X right. Front faces are clockwise.
 */

using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static class NfHand
{
    private static Mesh torch, glove;

    private const float Line = 0.0026f;                     // width of the ink line
    private static readonly Color Ink = new(0.055f, 0.045f, 0.075f);
    /// Where the light on the hand comes from, seen from the player: over the left shoulder.
    private static readonly Vector3 Light = new Vector3(-0.40f, 0.70f, -0.62f).normalized;

    /// Pose of torch and hand in view space.
    public static readonly Vector3 Rest = new(0.215f, -0.178f, 0.475f);

    private sealed class Shape
    {
        public readonly List<Vector3> Pos = new();
        public readonly List<Color> Col = new();
        public readonly List<int> Idx = new();
        public Mesh Build(Mesh old, string name) => NfLight.Rebuild(old, name, Pos, Col, Idx);
    }

    // ------------------------------------------------------------------ the two meshes
    public static Mesh Torch()
    {
        if (torch.Alive()) return torch;
        var s = new Shape();
        var grip = new Color(0.20f, 0.21f, 0.27f);
        var steel = new Color(0.47f, 0.51f, 0.61f);
        var bright = new Color(0.80f, 0.84f, 0.92f);
        var band = new Color(0.98f, 0.66f, 0.16f);
        const float e = 0.0012f;
        // the grip behind and between the fingers
        Lathe(s, 28, true, (-0.30f, 0.0f, grip), (-0.30f, 0.026f, grip), (-0.285f, 0.030f, grip), (-0.012f, 0.030f, grip));
        // neck, coloured band, ribbed head, bezel
        Lathe(s, 28, true,
            (-0.014f, 0.030f, steel), (0.000f, 0.036f, steel), (0.006f, 0.0365f, steel), (0.006f + e, 0.0405f, band), (0.019f, 0.0405f, band),
            (0.019f + e, 0.040f, steel), (0.030f, 0.0465f, steel), (0.036f, 0.0475f, steel), (0.036f + e, 0.0440f, grip), (0.042f, 0.0445f, grip),
            (0.042f + e, 0.0495f, steel), (0.049f, 0.0505f, steel), (0.049f + e, 0.0470f, grip), (0.055f, 0.0475f, grip),
            (0.055f + e, 0.0530f, steel), (0.066f, 0.0550f, steel), (0.066f + e, 0.0585f, bright), (0.086f, 0.0600f, bright), (0.090f, 0.0560f, bright), (0.0885f, 0.0480f, grip));
        // the button under the thumb
        Tube(s, new Color(0.93f, 0.24f, 0.20f), 12, 6, 1f, Vector3.up, (new Vector3(0f, 0.030f, -0.012f), 0.0085f), (new Vector3(0f, 0.0345f, -0.004f), 0.0085f));
        return torch = s.Build(torch, "nf_torchhand");
    }

    /// White; the caller's colour is the player's.
    public static Mesh Glove()
    {
        if (glove.Alive()) return glove;
        var s = new Shape();
        var cloth = new Color(1f, 1f, 1f);
        // three fingers from the palm (right) under the grip and up on the left side
        for (int i = 0; i < 3; i++)
        {
            float z = -0.034f - i * 0.0355f, r = i == 2 ? 0.0172f : 0.0190f, tip = i == 0 ? 146f : i == 1 ? 140f : 148f;
            var path = new (Vector3, float)[8];
            for (int k = 0; k < 8; k++)
            {
                float t = k / 7f;
                float a = Mathf.Lerp(380f, tip, t) * Mathf.Deg2Rad;      // clockwise seen from behind
                float rr = 0.030f + r * Mathf.Lerp(1.05f, 0.80f, t);
                path[k] = (new Vector3(Mathf.Cos(a) * rr, Mathf.Sin(a) * rr, z + 0.006f * Mathf.Sin(t * Mathf.PI)), r * Mathf.Lerp(1.06f, 0.96f, t));
            }
            Tube(s, cloth, 16, 24, 1f, Vector3.forward, path);
        }
        // palm and back of the hand
        Tube(s, cloth, 22, 14, 0.80f, new Vector3(0.9f, 0.3f, 0f),
            (new Vector3(0.040f, 0.012f, -0.020f), 0.024f), (new Vector3(0.047f, 0.012f, -0.055f), 0.041f),
            (new Vector3(0.050f, 0.008f, -0.095f), 0.043f), (new Vector3(0.056f, -0.004f, -0.135f), 0.039f), (new Vector3(0.066f, -0.022f, -0.178f), 0.036f));
        // thumb: over the grip, forward to the button
        Tube(s, cloth, 16, 16, 1f, Vector3.up,
            (new Vector3(0.050f, 0.026f, -0.106f), 0.0215f), (new Vector3(0.034f, 0.046f, -0.084f), 0.0215f),
            (new Vector3(0.014f, 0.056f, -0.060f), 0.0200f), (new Vector3(0.000f, 0.049f, -0.034f), 0.0205f));
        // sleeve, then the cuff over it
        Tube(s, new Color(0.86f, 0.86f, 0.90f), 26, 14, 1f, Vector3.up,
            (new Vector3(0.060f, -0.012f, -0.150f), 0.043f), (new Vector3(0.080f, -0.045f, -0.215f), 0.052f), (new Vector3(0.112f, -0.100f, -0.320f), 0.062f));
        Ring(s, cloth, new Vector3(0.0585f, -0.009f, -0.143f), new Vector3(-0.27f, 0.42f, 0.87f), 0.041f, 0.0145f);
        return glove = s.Build(glove, "nf_glove");
    }

    /// The colour the glove is drawn with: the player's, never so dark that the hand is gone.
    public static Color GloveTint(Color player, float lit)
    {
        const float floor = 0.10f;
        return new Color((floor + (1f - floor) * player.r) * lit, (floor + (1f - floor) * player.g) * lit, (floor + (1f - floor) * player.b) * lit, 1f);
    }

    // ------------------------------------------------------------------ shapes
    /// A body of revolution around +Z; an edge where two neighbouring points nearly share a z.
    private static void Lathe(Shape s, int seg, bool line, params (float z, float r, Color c)[] prof)
    {
        for (int pass = line ? 0 : 1; pass < 2; pass++)
        {
            bool ink = pass == 0;
            for (int i = 0; i + 1 < prof.Length; i++)
            {
                var (z0, r0, c0) = prof[i];
                var (z1, r1, c1) = prof[i + 1];
                float dz = z1 - z0, dr = r1 - r0, len = Mathf.Sqrt(dz * dz + dr * dr);
                if (len < 1e-6f) continue;
                float nz = -dr / len, nr = dz / len;
                int b = s.Pos.Count;
                for (int j = 0; j <= seg; j++)
                {
                    float a = j * Mathf.PI * 2f / seg, x = Mathf.Cos(a), y = Mathf.Sin(a);
                    if (ink)
                    {
                        s.Pos.Add(new Vector3(x * (r0 + Line), y * (r0 + Line), z0 + (i == 0 ? -Line : 0f)));
                        s.Pos.Add(new Vector3(x * (r1 + Line), y * (r1 + Line), z1 + (i == prof.Length - 2 ? Line : 0f)));
                        s.Col.Add(Ink); s.Col.Add(Ink);
                    }
                    else
                    {
                        s.Pos.Add(new Vector3(x * r0, y * r0, z0)); s.Pos.Add(new Vector3(x * r1, y * r1, z1));
                        float l = Shade(new Vector3(x * nr, y * nr, nz));
                        s.Col.Add(Tone(c1, l)); s.Col.Add(Tone(c1, l));
                    }
                }
                for (int j = 0; j < seg; j++) Quad(s, b + j * 2, b + j * 2 + 2, b + j * 2 + 3, b + j * 2 + 1, ink);
            }
        }
    }

    /// A tube with round ends along a smooth curve through the points; flat squeezes it along "axis".
    private static void Tube(Shape s, Color c, int seg, int steps, float flat, Vector3 axis, params (Vector3 p, float r)[] pts)
    {
        const int cap = 6;
        var ctr = new List<Vector3>(); var rad = new List<float>(); var dir = new List<Vector3>();
        int n = pts.Length;
        for (int i = 0; i <= steps; i++)
        {
            float u = i / (float)steps * (n - 1);
            int k = Mathf.Min((int)u, n - 2);
            float t = u - k;
            var a = pts[Mathf.Max(0, k - 1)]; var b = pts[k]; var d = pts[k + 1]; var e = pts[Mathf.Min(n - 1, k + 2)];
            ctr.Add(Spline(a.p, b.p, d.p, e.p, t));
            rad.Add(Mathf.Lerp(b.r, d.r, t * t * (3f - 2f * t)));
        }
        for (int i = 0; i <= steps; i++) dir.Add((ctr[Mathf.Min(steps, i + 1)] - ctr[Mathf.Max(0, i - 1)]).normalized);
        // rings: round start, curve, round end
        var rings = new List<(Vector3 c, Vector3 d, float r, float slope)>();
        for (int k = 0; k < cap; k++)
        {
            float a = k / (float)cap * Mathf.PI * 0.5f;
            rings.Add((ctr[0] - dir[0] * (rad[0] * Mathf.Cos(a)), dir[0], rad[0] * Mathf.Sin(a), -Mathf.Cos(a)));
        }
        for (int i = 0; i <= steps; i++) rings.Add((ctr[i], dir[i], rad[i], 0f));
        for (int k = cap - 1; k >= 0; k--)
        {
            float a = k / (float)cap * Mathf.PI * 0.5f;
            rings.Add((ctr[steps] + dir[steps] * (rad[steps] * Mathf.Cos(a)), dir[steps], rad[steps] * Mathf.Sin(a), Mathf.Cos(a)));
        }
        for (int pass = 0; pass < 2; pass++)
        {
            bool ink = pass == 0;
            int b0 = s.Pos.Count;
            Vector3 side = Vector3.zero;
            for (int i = 0; i < rings.Count; i++)
            {
                var (cc, d, r, slope) = rings[i];
                // the frame is carried along the curve, so the tube never twists
                var up = i == 0 ? axis : side;
                up = (up - d * Vector3.Dot(up, d)).normalized;
                side = up;
                var right = Vector3.Cross(up, d);
                float cs = Mathf.Sqrt(Mathf.Max(0f, 1f - slope * slope));
                for (int j = 0; j <= seg; j++)
                {
                    float a = j * Mathf.PI * 2f / seg;
                    var rn = right * Mathf.Cos(a) + up * (Mathf.Sin(a) * flat);
                    var nn = (right * Mathf.Cos(a) + up * (Mathf.Sin(a) / flat)).normalized * cs + d * slope;
                    var p = cc + rn * r;
                    s.Pos.Add(ink ? p + nn * Line : p);
                    s.Col.Add(ink ? Ink : Tone(c, Shade(nn)));
                }
            }
            for (int i = 0; i + 1 < rings.Count; i++)
                for (int j = 0; j < seg; j++)
                {
                    int q = b0 + i * (seg + 1) + j;
                    Quad(s, q, q + 1, q + seg + 2, q + seg + 1, ink);
                }
        }
    }

    /// A thick ring (the cuff).
    private static void Ring(Shape s, Color c, Vector3 at, Vector3 axis, float big, float small)
    {
        const int seg = 30, sub = 14;
        axis = axis.normalized;
        var u = Vector3.Cross(Vector3.up, axis).normalized; var v = Vector3.Cross(axis, u);
        for (int pass = 0; pass < 2; pass++)
        {
            bool ink = pass == 0;
            int b0 = s.Pos.Count;
            for (int i = 0; i <= seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                var o = u * Mathf.Cos(a) + v * Mathf.Sin(a);
                for (int j = 0; j <= sub; j++)
                {
                    float b = j * Mathf.PI * 2f / sub;
                    var nn = o * Mathf.Cos(b) + axis * Mathf.Sin(b);
                    s.Pos.Add(at + o * big + nn * (small + (ink ? Line : 0f)));
                    s.Col.Add(ink ? Ink : Tone(c, Shade(nn)));
                }
            }
            for (int i = 0; i < seg; i++)
                for (int j = 0; j < sub; j++)
                {
                    int q = b0 + i * (sub + 1) + j;
                    Quad(s, q, q + sub + 1, q + sub + 2, q + 1, ink);
                }
        }
    }

    /// Four corners clockwise from outside, which is Unity's front; the ink shell is wound the other way.
    private static void Quad(Shape s, int a, int b, int c, int d, bool ink)
    {
        if (!ink) { s.Idx.Add(a); s.Idx.Add(b); s.Idx.Add(c); s.Idx.Add(a); s.Idx.Add(c); s.Idx.Add(d); }
        else { s.Idx.Add(a); s.Idx.Add(c); s.Idx.Add(b); s.Idx.Add(a); s.Idx.Add(d); s.Idx.Add(c); }
    }

    private static Vector3 Spline(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t) =>
        (b * 2f + (c - a) * t + (a * 2f - b * 5f + c * 4f - d) * (t * t) + (b * 3f - a - c * 3f + d) * (t * t * t)) * 0.5f;

    // ------------------------------------------------------------------ light
    private static float Shade(Vector3 n) => Vector3.Dot(n.normalized, Light);

    /// Shadow, body tone and a small light patch, with soft edges; the shadow leans to blue.
    private static Color Tone(Color c, float l)
    {
        float body = Step(-0.05f, 0.24f, l), hi = Step(0.86f, 0.96f, l);
        float r = Mathf.Lerp(0.50f, 0.96f, body), g = Mathf.Lerp(0.48f, 0.95f, body), b = Mathf.Lerp(0.62f, 0.95f, body);
        float k = 1f + 0.10f * hi;
        return new Color(c.r * r * k + 0.09f * hi, c.g * g * k + 0.09f * hi, c.b * b * k + 0.09f * hi, 1f);
    }

    private static float Step(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }
}
