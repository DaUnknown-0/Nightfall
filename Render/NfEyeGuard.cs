// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfEyeGuard - keeps the camera out of the walls.
 *
 * The eye sits on the player's position. The game lets that position come within the player's own
 * collider radius (about 0.22) of a wall collider, and the walls of a package stand in front of the
 * collider line (the packages close small gaps, wall profiles and fittings add depth, some screens and
 * furniture have no collider at all). Pressed against a wall or passing a corner, the near plane of the
 * camera cut into the model and the room behind showed through.
 *
 * So the eye (picture only) climbs the package's distance field (NfEyeField) until it keeps Clearance
 * to every surface at eye height: up to four steps along the field's slope, never further than MaxPush
 * from the player. In a passage narrower than twice the clearance it settles in the middle. The result
 * depends only on the position, so the picture does not jitter. Who can be seen is still decided from
 * the player's true position.
 */

using System;
using UnityEngine;

namespace Nightfall;

internal static class NfEyeGuard
{
    /// Distance the eye keeps from the model at eye height. The corners of the near plane (0.03) reach
    /// about 0.054 from the eye; the rest is room for the raster (0.05) and for steps in the floor.
    public const float Clearance = 0.22f;
    public const float MaxPush = 0.45f;
    private const int Steps = 4;
    private static readonly float[] Probes = { NfEyeField.CellSize, 3f * NfEyeField.CellSize, 6f * NfEyeField.CellSize };

    private static Vector2 lastIn = new(float.NaN, float.NaN), lastOut;
    private static NfEyeField lastField;

    /// Autotest only: the guard off, for before/after pictures.
    internal static bool DiagOff;
    /// How far the eye was moved in the last frame (autotest log).
    public static float LastPush { get; private set; }

    public static void Reset()
    {
        lastIn = new Vector2(float.NaN, float.NaN);
        lastField = null;
    }

    /// The eye position for the picture, given the player's true position.
    public static Vector2 Resolve(Vector2 p)
    {
        var field = NfWorld.Ready ? NfWorld.Pack?.EyeField : null;
        if (DiagOff || field == null) { LastPush = 0f; return p; }
        if (p == lastIn && field == lastField) return lastOut;
        var e = p;
        for (int s = 0; s < Steps; s++)
        {
            float d = field.Sample(e.x, e.y);
            if (d >= Clearance - 0.002f) break;
            // the slope; an eye exactly in the middle of a thin taken strip finds it further out
            var g = Vector2.zero;
            foreach (float st in Probes)
            {
                g = new Vector2(field.Sample(e.x + st, e.y) - field.Sample(e.x - st, e.y),
                                field.Sample(e.x, e.y + st) - field.Sample(e.x, e.y - st));
                if (g.sqrMagnitude > 1e-8f) break;
            }
            if (g.sqrMagnitude <= 1e-8f) break;
            e += g.normalized * (Clearance - d);
        }
        var dv = e - p;
        float m = dv.magnitude;
        if (m > MaxPush) e = p + dv * (MaxPush / m);
        LastPush = Mathf.Min(m, MaxPush);
        lastIn = p;
        lastOut = e;
        lastField = field;
        return e;
    }
}
