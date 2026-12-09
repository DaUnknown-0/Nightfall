// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * AvatarCapture - the real look of every player, pet and body as a small picture on the graphics
 * card (SpriteSnapshot), so the first-person view shows the character with hat, skin and visor
 * instead of a drawing of one.
 *
 * The pictures are refreshed often (players close by about twelve times a second), so walking is
 * animated; a frame budget keeps the cost bounded with fifteen players in view. TOR's Morphling and
 * Camouflager change the look through Helpers.setLook, which a postfix (patched by name, Nightfall
 * does not reference TOR) turns into an immediate refresh.
 *
 * Only SpriteRenderers are photographed: the name plate and the colour-blind text are TextMeshPro,
 * so they stay out by construction. The pet is a separate object that trails its owner and gets its
 * own picture and its own figure.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

public static class AvatarCapture
{
    private const float NearRefresh = 0.08f, FarRefresh = 0.3f;
    private const int PerFrameBudget = 4;
    private const float PxPerUnit = 220f;

    private static readonly Dictionary<byte, Snapshot> players = new(), pets = new(), bodies = new();
    private static readonly HashSet<byte> lookChanged = new();
    private static readonly List<SpriteRenderer> scratch = new(16), petScratch = new(8);
    private static int budget, diagLogged;

    public static void TryPatchSetLook(HarmonyLib.Harmony harmony)
    {
        try
        {
            var helpers = HarmonyLib.AccessTools.TypeByName("TheOtherRoles.Helpers");
            var m = helpers != null ? HarmonyLib.AccessTools.Method(helpers, "setLook") : null;
            if (m == null) return;
            harmony.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(AvatarCapture), nameof(SetLookPostfix)));
        }
        catch (Exception ex) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] setLook hook not installed: {ex.Message}"); }
    }

    public static void SetLookPostfix(PlayerControl target)
    {
        try { if (target != null) lookChanged.Add(target.PlayerId); } catch { }
    }

    internal static void BeginFrame() => budget = PerFrameBudget;

    private static bool Due(Snapshot s, float dist, bool forced)
    {
        if (budget <= 0 && s.Valid) return false;
        if (Time.time - s.FailedAt < 1f) return false;
        float every = dist < 6f ? NearRefresh : FarRefresh;
        return forced || !s.Valid || Time.time - s.At >= every;
    }

    private static Snapshot Get(Dictionary<byte, Snapshot> d, byte id)
    {
        if (!d.TryGetValue(id, out var s)) { s = new Snapshot(); d[id] = s; }
        return s;
    }

    internal static Snapshot For(PlayerControl p, float dist)
    {
        if (p == null || p.Data == null) return null;
        var s = Get(players, p.PlayerId);
        bool forced = lookChanged.Contains(p.PlayerId);
        if (Due(s, dist, forced))
        {
            budget--;
            scratch.Clear();
            try
            {
                // The body lives beside the cosmetics layer (BodyForms), hats and visor inside it: take the whole player.
                var root = p.gameObject;
                var pet = p.cosmetics != null ? p.cosmetics.currentPet : null;
                Transform petT = pet != null ? pet.transform : null;
                var all = root.GetComponentsInChildren<SpriteRenderer>(true);
                foreach (var r in all)
                {
                    if (r == null || !r.enabled || r.sprite == null || !r.gameObject.activeInHierarchy) continue;
                    if (petT != null && r.transform.IsChildOf(petT)) continue;
                    string n = r.name;
                    if (n.Contains("Shadow") || n.Contains("Glow") || n.Contains("Light")) continue;
                    scratch.Add(r);
                }
                if (NightfallDiag.Active && diagLogged < 4)
                {
                    diagLogged++;
                    var sb = new System.Text.StringBuilder();
                    foreach (var r in all)
                        if (r != null) sb.Append(r.name).Append(r.enabled ? "" : "(off)").Append(r.sprite == null ? "(nosprite)" : "")
                            .Append(r.gameObject.activeInHierarchy ? "" : "(inactive)").Append("; ");
                    NightfallPlugin.Logger?.LogInfo($"[Nightfall/Diag] figure {p.PlayerId} root '{root.name}': {all.Length} renderers, {scratch.Count} usable: {sb}");
                }
                bool left = false;
                try { left = p.cosmetics.currentBodySprite.BodySprite.flipX; } catch { }
                if (SpriteSnapshot.Capture(scratch, s, PxPerUnit, 384, left)) lookChanged.Remove(p.PlayerId);
            }
            catch (Exception e) { s.FailedAt = Time.time; NightfallPlugin.Logger?.LogWarning($"[Nightfall] Avatar capture failed: {e.Message}"); }
        }
        return s.Valid ? s : null;
    }

    internal static Snapshot ForPet(PlayerControl p, out Vector2 position, float dist)
    {
        position = default;
        try
        {
            var pet = p?.cosmetics != null ? p.cosmetics.currentPet : null;
            if (pet == null || !pet.gameObject.activeInHierarchy) return null;
            // The pet's own transform sits on its owner; the animal is drawn by its child renderers,
            // which walk beside. Its foot point is the bottom middle of what is drawn.
            position = pet.transform.position;
            petScratch.Clear();
            foreach (var r in pet.GetComponentsInChildren<SpriteRenderer>(false))
                if (r != null && r.enabled && r.sprite != null && r.gameObject.activeInHierarchy) petScratch.Add(r);
            if (petScratch.Count > 0)
            {
                var pb = petScratch[0].bounds;
                for (int i = 1; i < petScratch.Count; i++) pb.Encapsulate(petScratch[i].bounds);
                position = new Vector2(pb.center.x, pb.min.y + 0.06f);
            }
            var s = Get(pets, p.PlayerId);
            if (Due(s, dist, false))
            {
                budget--;
                scratch.Clear();
                scratch.AddRange(petScratch);
                bool left = scratch.Count > 0 && scratch[0].flipX;
                SpriteSnapshot.Capture(scratch, s, PxPerUnit, 256, left);
            }
            return s.Valid ? s : null;
        }
        catch { return null; }
    }

    internal static Snapshot ForBody(DeadBody body, float dist)
    {
        try
        {
            var s = Get(bodies, body.ParentId);
            // a body does not move: one picture, refreshed rarely (its colour can change by camouflage)
            if (!s.Valid || (Time.time - s.At > 2f && budget > 0))
            {
                budget--;
                scratch.Clear();
                foreach (var r in body.GetComponentsInChildren<SpriteRenderer>(false))
                    if (r != null && r.enabled && r.sprite != null && r.gameObject.activeInHierarchy) scratch.Add(r);
                SpriteSnapshot.Capture(scratch, s, PxPerUnit, 256, false);
            }
            return s.Valid ? s : null;
        }
        catch { return null; }
    }

    public static void Clear()
    {
        foreach (var d in new[] { players, pets, bodies })
        {
            foreach (var s in d.Values) s.Release();
            d.Clear();
        }
        lookChanged.Clear();
        SpriteSnapshot.Dispose();
    }
}
