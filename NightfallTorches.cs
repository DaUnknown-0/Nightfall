// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NightfallTorches: the other players carry their torches visibly.
 *
 * Until now only the own torch lit the world; everybody else walked through the dark as if nobody had
 * a lamp. With the host option "Nightfall: Visible Torches" (1702, Off / On, default Off) every other
 * living player's torch puts two pools of light where it points (near and far, stopped by the first
 * wall), and a small bright point at the hand shows while the torch faces this way. A beam sweeping
 * across a corridor wall, a glow coming round a corner: the crew can find each other in the night,
 * and the one who stands still in the dark with his back turned is still hard to see.
 *
 * Where a torch points is the direction the player last walked (NightfallView's facing, the same
 * number on every client because it is integrated from the synced positions). No extra network
 * traffic. The transformed wolf carries no torch; players in a vent or hidden by an ability show none.
 *
 * Picture only: these pools do not enter the visibility rule (NightfallView.LightAt), so who can be
 * seen stays decided by the own torch, the map's lamps and the game's sight radius.
 *
 * The pools are light volumes in the light buffer, and the renderer thins the fog with the same
 * volumes (NfRenderer.DrawTorchFogCut): on a dark night everything beyond a couple of units is in the
 * fog, and a pool lit there used to be fogged straight back to black.
 *
 * Second host option "Nightfall: Torch Glow Beyond Sight" (1703, Off / On, default Off): Off shows only
 * what the beam lights on walls and floor within the view distance, and the point at the hand only on
 * a player who can be seen anyway. On adds the point at the hand of a player out in the dark and soft
 * pools past the fog, so a torch gives its bearer away from afar.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static class NightfallTorches
{
    public static readonly NfExtraOption Option = new(1702, "Nightfall: Visible Torches", new[] { "Off", "On" });
    public static readonly NfExtraOption BeyondSight = new(1703, "Nightfall: Torch Glow Beyond Sight", new[] { "Off", "On" });

    /// This frame's light volumes with their strength, read by NfRenderer.DrawTorches.
    public static readonly List<(NfLamp lamp, float strength)> Lamps = new();
    public static int LastDrawn, LastTorches, LastHandPoints, LastFarPools;
    /// How much of the fog a pool takes away where it lights a surface (times its strength): 3.5 x 3.5
    /// takes about three quarters of the fog off the centre of a near pool.
    public const float FogCut = 3.5f;
    private static readonly Dictionary<byte, (NfLamp near, NfLamp far)> perPlayer = new();

    // Strengths are multiples of a lamp volume's own profile (NfLight.LampPeak = 0.32 light at the centre,
    // falling off as (1 - r)^2): 0.62 / 0.48, the first values, gave a pool of 0.05 to 0.2 on the surfaces,
    // a tenth of what the own torch puts there, and it disappeared in any picture. 3.5 / 2.6 put about
    // 1.1 / 0.8 at the centre and half of that on a wall or floor inside the sphere.
    private const float NearAt = 1.5f, NearR = 1.55f, NearS = 3.5f;
    private const float FarAt = 3.3f, FarR = 2.1f, FarS = 2.6f;

    public static bool On => Option.Selection == 1;

    public static void Clear()
    {
        Lamps.Clear();
        perPlayer.Clear();
        LastDrawn = LastTorches = LastHandPoints = LastFarPools = 0;
    }

    /// Sprites/Default blends "one, one minus source alpha"; the tint (k * c, a / 32) turns that into an
    /// added glow within 3 per cent (as NfRenderer.AdditiveViaSprite). A plain tint mixed the pool towards
    /// grey: on a floor already lit it vanished, on a dark one it was a dull smudge.
    private static Color Additive(Color c, float k) => new(32f * k * c.r, 32f * k * c.g, 32f * k * c.b, 1f / 32f);

    private static bool ShownAsFigure(List<Billboard> figures, Vector2 pos)
    {
        foreach (var b in figures) if (b.IsPerson && (b.Position - pos).sqrMagnitude < 0.0001f) return true;
        return false;
    }

    public static void Collect(List<Billboard> figures, in NfRenderer.Frame f)
    {
        Lamps.Clear();
        LastTorches = LastHandPoints = LastFarPools = 0;
        if (!On) { LastDrawn = 0; return; }
        bool beyond = BeyondSight.Selection == 1;
        var me = PlayerControl.LocalPlayer;
        if (me == null) return;
        var v = f.View;
        var wolf = NightfallState.WolfFormActive() ? NightfallState.TheWerewolf() : null;
        var glow = NfProc.Glow();
        float reach = f.FogEnd + 3f;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            try
            {
                if (p == null || p.Data == null || p.PlayerId == me.PlayerId) continue;
                if (p.Data.IsDead || p.Data.Disconnected || p.inVent) continue;
                if (wolf != null && p.PlayerId == wolf.PlayerId) continue;
                if (!NightfallView.IsVisible(p)) continue;
                var pos = p.GetTruePosition();
                if (Vector2.Distance(pos, v.Position) > reach) continue;
                float facing = NightfallView.FacingOf(p.PlayerId);
                if (float.IsNaN(facing)) continue;
                var dir = new Vector2(Mathf.Cos(facing), Mathf.Sin(facing));
                float free = FarAt + FarR * 0.5f;
                try
                {
                    var hit = Physics2D.Raycast(pos, dir, free, NfLight.WallMask);
                    if (hit.collider != null) free = hit.distance;
                }
                catch { }
                if (!perPlayer.TryGetValue(p.PlayerId, out var pair))
                    perPlayer[p.PlayerId] = pair = (new NfLamp { Radius = NearR }, new NfLamp { Radius = FarR });
                float g = NightfallView.GroundForFigure(pos);
                // the pools stop short of the first wall; a beam into a wall at arm's length is one pool on it
                float dn = Mathf.Min(NearAt, Mathf.Max(0.35f, free - 0.25f));
                var c1 = pos + dir * dn;
                pair.near.Pos = new Vector3(c1.x, g + 0.3f, c1.y);
                Lamps.Add((pair.near, NearS));
                if (free > NearAt + 0.6f)
                {
                    float df = Mathf.Min(FarAt, free - 0.3f);
                    var c2 = pos + dir * df;
                    pair.far.Pos = new Vector3(c2.x, g + 0.4f, c2.y);
                    Lamps.Add((pair.far, FarS * Mathf.Clamp01((df - NearAt) / (FarAt - NearAt) + 0.3f)));
                }
                LastTorches++;

                // Beyond Sight: what shows of the beam past the view distance, soft pools drawn after the
                // fog (inside the view distance the light volumes above do it on the real surfaces)
                float pd = Vector2.Distance(c1, v.Position);
                if (beyond && pd > f.FogEnd - 1f && pd < f.FogEnd + 5f && !NfLight.Blocked(v.Position, c1))
                {
                    float pk = NfMath.Smooth(f.FogEnd - 1f, f.FogEnd, pd) * (1f - 0.7f * NfMath.Smooth(f.FogEnd, f.FogEnd + 5f, pd));
                    figures.Add(new Billboard
                    {
                        Position = c1, Base = g, Height = 2.2f, Width = 2.2f, Texture = glow, Glow = 1f, Flat = true,
                        Tint = Additive(new Color(1f, 0.93f, 0.78f), 0.45f * pk),
                    });
                    LastFarPools++;
                }

                // the bright point at the hand, while the torch faces this way
                var toViewer = v.Position - pos;
                float dist = toViewer.magnitude;
                if (dist < 0.3f) continue;
                float face = Vector2.Dot(dir, toViewer / dist);
                if (face < 0.15f) continue;
                if (NfLight.Blocked(v.Position, pos)) continue;
                if (dist > f.FogEnd + 5f) continue;
                // Off: the point shows only on a player who is seen anyway; the torch is no beacon
                if (!beyond && !ShownAsFigure(figures, pos)) continue;
                float fogK = 1f - 0.75f * NfMath.Smooth(f.FogEnd, f.FogEnd + 5f, dist);
                var side = new Vector2(dir.y, -dir.x);
                var hand = pos + dir * 0.22f + side * 0.16f + toViewer / dist * 0.08f;
                float k = Mathf.Clamp01((face - 0.15f) / 0.6f) * fogK;
                figures.Add(new Billboard
                {
                    Position = hand, Base = g + 0.2f, Height = 0.55f, Width = 0.55f, Texture = glow, Glow = 1f,
                    Tint = Additive(new Color(1f, 0.9f, 0.7f), 0.55f * k),
                });
                figures.Add(new Billboard
                {
                    Position = hand, Base = g + 0.42f, Height = 0.12f, Width = 0.12f, Texture = glow, Glow = 1f,
                    Tint = Additive(new Color(1f, 0.97f, 0.9f), k),
                });
                LastHandPoints++;
            }
            catch { }
        }
    }
}
