// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfExtrasDiag: self-test of the flare and of the visible flashlights, ONLY with the environment variable
 * NF_EXTRAS_DIAG (never set in a normal game). In freeplay it switches the view on, runs the steps
 * (NfExtrasDiagFlare.cs, NfExtrasDiagTorches.cs), saves a picture per step to BepInEx/nf-extras and logs
 * "diag: OK ..." / "diag: FAIL ...", then
 * "diag: all done".
 */

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Nightfall;

internal static partial class NfExtrasDiag
{
    private static readonly string Mode = (Environment.GetEnvironmentVariable("NF_EXTRAS_DIAG") ?? "").Trim().ToLowerInvariant();
    public static bool Active => Mode.Length > 0;
    /// >= 0 forces the light level of the map (0 = night).
    public static float LightOverride = -1f;
    /// > 0 forces the game's sight radius (a werewolf night shrinks it hard; freeplay keeps it full).
    public static float RadiusOverride = -1f;

    internal sealed class Step
    {
        public string Name;
        public float Wait = 1.5f;
        public bool Shot = true;
        public Action Enter;
        public Func<string> Check;      // null or text; text starting with "FAIL" fails the step
    }

    private static readonly List<Step> steps = new();
    private static int phase, index = -1;
    private static float t0 = -1f, at;
    private static bool shotTaken;
    private static int fails;

    private static string Folder => Path.Combine(BepInEx.Paths.BepInExRootPath, "nf-extras");

    /// NF_EXTRAS_DIAG=flare runs the flare steps, anything else the steps of the visible flashlights.
    private static void Build(List<Step> list, PlayerControl me)
    {
        if (Mode.Contains("flare") || Mode.Contains("fackel")) BuildFlare(list, me);
        else BuildTorches(list, me);
    }
    static partial void WalkTickHook();

    public static void Tick()
    {
        if (!Active || phase >= 3) return;
        try
        {
            var me = PlayerControl.LocalPlayer;
            if (me == null || ShipStatus.Instance == null) return;
            float now = Time.realtimeSinceStartup;
            if (t0 < 0f) { t0 = now; Log($"ship found, mode {Mode}"); }
            if (phase == 0)
            {
                if (now - t0 < 6f) return;
                NightfallState.ManualOverride = true;
                phase = 1; at = now;
                return;
            }
            if (phase == 1)
            {
                if (NightfallView.IsActive && NfWorld.Visible)
                {
                    Directory.CreateDirectory(Folder);
                    Build(steps, me);
                    Log($"view up after {now - t0:F1} s, map {NfWorld.Pack?.Key}, {steps.Count} steps");
                    phase = 2; at = now; index = -1;
                    return;
                }
                if (now - at > 60f) { Log("FAIL view did not come up"); fails++; Finish(); }
                return;
            }
            // phase 2: the steps
            if (index < 0 || (shotTaken && now - at > 0.7f))
            {
                if (index >= 0) Report(steps[index]);
                index++;
                if (index >= steps.Count) { Finish(); return; }
                try { steps[index].Enter?.Invoke(); } catch (Exception e) { Log($"FAIL {steps[index].Name}: enter threw {e.Message}"); fails++; }
                try { var mg = Minigame.Instance; if (mg != null) mg.Close(); } catch { }
                at = now; shotTaken = false;
                return;
            }
            WalkTickHook();
            var s = steps[index];
            if (!shotTaken && now - at >= s.Wait)
            {
                if (s.Shot) ScreenCapture.CaptureScreenshot(Path.Combine(Folder, $"{index:00}_{s.Name}.png"));
                shotTaken = true;
                at = now;
            }
        }
        catch (Exception e) { Log("FAIL diag threw " + e); fails++; Finish(); }
    }

    private static void Report(Step s)
    {
        string c;
        try { c = s.Check?.Invoke() ?? "-"; } catch (Exception e) { c = "FAIL check threw " + e.Message; }
        if (c.StartsWith("FAIL")) { fails++; Log($"FAIL {s.Name} | {c}"); }
        else Log($"OK {s.Name} | {c}");
    }

    private static void Finish()
    {
        phase = 3;
        NightfallState.ManualOverride = false;
        LightOverride = -1f;
        RadiusOverride = -1f;
        Log($"summary: {fails} failures");
        Log("all done");
    }

    internal static void Log(string s) => NightfallPlugin.Logger?.LogInfo("diag: " + s);

    // ------------------------------------------------------------------ helpers for the steps
    /// Puts a player's TRUE position (the feet, GetTruePosition) at the point. The transform sits about
    /// 0.36 above the feet; setting the transform to the point left every dummy that far off.
    internal static void Stand(PlayerControl p, Vector2 at)
    {
        var off = Vector2.zero;
        try { off = p.GetTruePosition() - (Vector2)p.transform.position; } catch { }
        var t = at - off;
        try { p.NetTransform.SnapTo(t); } catch { }
        try { p.transform.position = new Vector3(t.x, t.y, p.transform.position.z); } catch { }
    }

    internal static PlayerControl Dummy(PlayerControl me, int nth = 0)
    {
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p != null && p.PlayerId != me.PlayerId && p.Data != null && !p.Data.IsDead && nth-- == 0) return p;
        return null;
    }

    /// The direction with the longest free line from a point (walls of the game).
    internal static float LongestLook(Vector2 from, out float len)
    {
        float best = -1f, heading = MathF.PI * 0.5f;
        for (int k = 0; k < 16; k++)
        {
            float a = k * MathF.PI / 8f;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            float l = 12f;
            try { foreach (var hit in Physics2D.RaycastAll(from, dir, 12f, NfLight.WallMask | (1 << 12))) if (hit.collider != null && !hit.collider.isTrigger) l = Mathf.Min(l, hit.distance); } catch { }
            if (l > best + 0.01f) { best = l; heading = a; }
        }
        len = best;
        return heading;
    }

    /// A free spot near a point with the longest clear look (walls, tables and consoles count), so the
    /// pictures are not taken over the edge of a table.
    internal static Vector2 OpenSpot(Vector2 c, out float heading)
    {
        Vector2 best = c; float bestLen = -1f; heading = 0f;
        for (float dx = -3f; dx <= 3.01f; dx += 0.5f)
            for (float dy = -3f; dy <= 3.01f; dy += 0.5f)
            {
                var p = c + new Vector2(dx, dy);
                try
                {
                    if (NfWorld.GroundAt(p.x, p.y) == null) continue;
                    bool blocked = false;
                    foreach (var col in Physics2D.OverlapCircleAll(p, 0.5f, NfLight.WallMask | (1 << 12)))
                        if (col != null && !col.isTrigger) { blocked = true; break; }
                    if (blocked) continue;
                }
                catch { continue; }
                float h = LongestLook(p, out float len);
                len = Mathf.Min(len, 8f) - 0.05f * (p - c).magnitude;
                if (len > bestLen) { bestLen = len; best = p; heading = h; }
            }
        return best;
    }

    internal static bool FigureNear(Vector2 p, float r = 0.15f)
    {
        foreach (var b in NightfallView.Figures) if (b.IsPerson && (b.Position - p).sqrMagnitude < r * r) return true;
        return false;
    }
}
