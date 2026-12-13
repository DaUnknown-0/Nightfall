// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

// The steps of the torch self-test (NfExtrasDiag, NF_EXTRAS_DIAG=lampen).
//
// The scene is chosen so the proof is in the picture: the viewer looks at a wall 2.6 to 4 units away
// with no table in between, a dummy stands one unit to the side (out of the picture) and walks towards
// that wall, so its beam lands on the wall in the middle of the view. The own torch is switched off for
// the first pictures, so only the dummy's light can brighten anything.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static partial class NfExtrasDiag
{
    private static Vector2 walkFrom, walkTo;
    private static PlayerControl walker;
    private static int walkFrames;

    /// Moves a dummy in small steps so its facing follows (the facing is integrated from movement).
    private static void Walk(PlayerControl p, Vector2 from, Vector2 to)
    {
        walker = p; walkFrom = from; walkTo = to; walkFrames = 0;
        Stand(p, from);
    }

    static partial void WalkTickHook()
    {
        if (walker == null) return;
        walkFrames++;
        float t = Mathf.Clamp01(walkFrames / 20f);
        Stand(walker, Vector2.Lerp(walkFrom, walkTo, t));
        if (t >= 1f) walker = null;
    }

    private const int TableMask = 1 << 12;

    private static float Ray(Vector2 from, Vector2 dir, float max, int mask)
    {
        float l = max;
        try { foreach (var hit in Physics2D.RaycastAll(from, dir, max, mask)) if (hit.collider != null && !hit.collider.isTrigger) l = Mathf.Min(l, hit.distance); } catch { }
        return l;
    }

    private static bool Free(Vector2 p, float r)
    {
        try
        {
            if (NfWorld.GroundAt(p.x, p.y) == null) return false;
            foreach (var col in Physics2D.OverlapCircleAll(p, r, NfLight.WallMask | TableMask))
                if (col != null && !col.isTrigger) return false;
            return true;
        }
        catch { return false; }
    }

    /// Eye spot c looking along heading h at a wall (distance w, nothing in between), dummy spot q one
    /// unit to the side whose walk along h ends with its beam on that wall (wall distance wq).
    private static bool WallScene(Vector2 around, out Vector2 c, out float h, out Vector2 q, out float w, out float wq)
    {
        c = q = around; h = w = wq = 0f;
        float best = float.MaxValue;
        for (float dx = -6f; dx <= 6.01f; dx += 0.5f)
            for (float dy = -6f; dy <= 6.01f; dy += 0.5f)
            {
                var p = around + new Vector2(dx, dy);
                if (!Free(p, 0.45f)) continue;
                for (int k = 0; k < 16; k++)
                {
                    float a = k * MathF.PI / 8f;
                    var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    float wall = Ray(p, dir, 6f, NfLight.WallMask);
                    if (wall < 2.6f || wall > 4.0f) continue;
                    if (Ray(p, dir, wall, NfLight.WallMask | TableMask) < wall - 0.05f) continue;    // a table in front
                    for (int sgn = -1; sgn <= 1; sgn += 2)
                    {
                        var side = new Vector2(-dir.y, dir.x) * sgn;
                        var qq = p + side * 1.0f;
                        if (!Free(qq, 0.4f) || !Free(qq - dir * 0.6f, 0.35f)) continue;
                        float wq2 = Ray(qq, dir, 6f, NfLight.WallMask);
                        if (wq2 < 2.0f || wq2 > 4.0f) continue;
                        if (Ray(qq, dir, wq2, NfLight.WallMask | TableMask) < wq2 - 0.05f) continue;
                        var spot = qq + dir * (wq2 - 0.25f);
                        if (NfLight.Blocked(p, spot)) continue;
                        float score = Mathf.Abs(wall - 3.3f) + Mathf.Abs(wq2 - 3.0f) + 0.05f * (p - around).magnitude;
                        if (score < best) { best = score; c = p; h = a; q = qq; w = wall; wq = wq2; }
                    }
                }
            }
        return best < float.MaxValue;
    }

    private static void BuildTorches(List<Step> list, PlayerControl me)
    {
        RadiusOverride = 1.8f;      // the sight radius of a werewolf night
        var du = Dummy(me);
        var du2 = Dummy(me, 1);
        if (du == null) { list.Add(new Step { Name = "no_dummy", Check = () => "FAIL no dummy in freeplay" }); return; }
        if (!WallScene(me.GetTruePosition(), out var c, out float h, out var q, out float w, out float wq))
        {
            list.Add(new Step { Name = "no_scene", Check = () => "FAIL no wall scene found" });
            return;
        }
        var dir = new Vector2(Mathf.Cos(h), Mathf.Sin(h));
        Log($"scene: eye ({c.x:F2}, {c.y:F2}) heading {h * Mathf.Rad2Deg:F0} deg, wall {w:F2}; dummy at ({q.x:F2}, {q.y:F2}), its wall {wq:F2}; dummies {du.PlayerId}/{(du2 != null ? du2.PlayerId.ToString() : "none")}");

        string Info()
        {
            string pools = "";
            foreach (var (l, s) in NightfallTorches.Lamps) pools += $" ({l.Pos.x:F2}, {l.Pos.z:F2}) s {s:F2};";
            var dp = du.GetTruePosition();
            float fc = NightfallView.FacingOf(du.PlayerId);
            return $"dummy at ({dp.x:F2}, {dp.y:F2}) off by {Vector2.Distance(dp, walkTo):F2}, facing {fc * Mathf.Rad2Deg:F0} deg, " +
                   $"torches {NightfallTorches.LastTorches}, volumes {NightfallTorches.Lamps.Count}, drawn {NightfallTorches.LastDrawn}, " +
                   $"hand points {NightfallTorches.LastHandPoints}, far pools {NightfallTorches.LastFarPools}, pools:{pools}";
        }
        void Scene(bool ownTorch, int option)
        {
            NightfallTorches.Option.DiagSelection = option;
            NightfallTorches.BeyondSight.DiagSelection = 0;
            NfRenderer.DiagNoTorch = NfRenderer.DiagNoSpill = !ownTorch;
            LightOverride = 0f;
            Stand(me, c); NightfallControls.DiagLook(h);
            if (du2 != null) Stand(du2, c - dir * 2.5f);
            Walk(du, q - dir * 0.6f, q);
        }

        // 1. own torch off: without the option nothing is lit, with it the dummy's pool is on the wall
        list.Add(new Step
        {
            Name = "dark_off", Wait = 2.0f,
            Enter = () => Scene(false, 0),
            Check = () => NightfallTorches.Lamps.Count == 0 ? "option Off, own torch off: " + Info() : "FAIL light with option Off: " + Info(),
        });
        list.Add(new Step
        {
            Name = "dark_on", Wait = 2.0f,
            Enter = () => Scene(false, 1),
            Check = () =>
            {
                float fc = NightfallView.FacingOf(du.PlayerId);
                bool faces = Vector2.Dot(new Vector2(Mathf.Cos(fc), Mathf.Sin(fc)), dir) > 0.9f;
                bool placed = Vector2.Distance(du.GetTruePosition(), q) < 0.15f;
                if (!placed) return "FAIL dummy not where it was put: " + Info();
                if (!faces) return "FAIL dummy does not face the wall: " + Info();
                return NightfallTorches.LastDrawn >= 1 ? "option On, own torch off: " + Info() : "FAIL no pool drawn: " + Info();
            },
        });
        // 2. the same with the own torch on (how it looks in a game)
        list.Add(new Step
        {
            Name = "torch_on", Wait = 2.0f,
            Enter = () => Scene(true, 1),
            Check = () => NightfallTorches.LastDrawn >= 1 ? "option On, own torch on: " + Info() : "FAIL no pool drawn: " + Info(),
        });
        list.Add(new Step
        {
            Name = "torch_off_option", Wait = 2.0f,
            Enter = () => Scene(true, 0),
            Check = () => NightfallTorches.Lamps.Count == 0 ? "option Off, own torch on: " + Info() : "FAIL " + Info(),
        });

        // 3. the point at the hand of a player out in the dark: only with "Beyond Sight"
        var p0 = OpenSpot(me.GetTruePosition(), out float hl);
        LongestLook(p0, out float free);
        var ld = new Vector2(Mathf.Cos(hl), Mathf.Sin(hl));
        var far = p0 + ld * Mathf.Min(free - 1.2f, 6.5f);
        Log($"hand scene: eye ({p0.x:F2}, {p0.y:F2}) heading {hl * Mathf.Rad2Deg:F0} deg, free {free:F1}, dummy {Vector2.Distance(far, p0):F1} away");
        void Far(int beyond)
        {
            NightfallTorches.Option.DiagSelection = 1;
            NightfallTorches.BeyondSight.DiagSelection = beyond;
            NfRenderer.DiagNoTorch = NfRenderer.DiagNoSpill = false;
            LightOverride = 0f;
            Stand(me, p0); NightfallControls.DiagLook(hl);
            if (du2 != null) Stand(du2, p0 - ld * 2.5f);
            Walk(du, far + ld * 0.6f, far);
        }
        list.Add(new Step
        {
            Name = "hand_beyond_off", Wait = 2.0f,
            Enter = () => Far(0),
            Check = () =>
            {
                bool fig = FigureNear(du.GetTruePosition());
                if (!fig && NightfallTorches.LastHandPoints > 0) return "FAIL hand point on a player out of sight: " + Info();
                return $"Beyond Sight Off, shown as figure {fig}: " + Info();
            },
        });
        list.Add(new Step
        {
            Name = "hand_beyond_on", Wait = 2.0f,
            Enter = () => Far(1),
            Check = () =>
            {
                bool fig = FigureNear(du.GetTruePosition());
                return NightfallTorches.LastHandPoints >= 1 ? $"Beyond Sight On, shown as figure {fig}: " + Info() : "FAIL no hand point: " + Info();
            },
        });
        // 4. lights on: the pool must not look odd in a lit room
        list.Add(new Step
        {
            Name = "lights_on", Wait = 1.5f,
            Enter = () => { Scene(true, 1); LightOverride = 1f; },
            Check = () => "lights on: " + Info(),
        });
        list.Add(new Step
        {
            Name = "end", Wait = 0.5f, Shot = false,
            Enter = () => { NfRenderer.DiagNoTorch = NfRenderer.DiagNoSpill = false; NightfallTorches.BeyondSight.DiagSelection = -1; },
            Check = () => "-",
        });
    }
}
