// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * WorldRelay - brings into the first-person world everything the roles of The Other Roles, Unknown's
 * Collection and Forgotten Fixes place into the map: traps, relics, portals, bombs, footprints,
 * clones, sparks. The camera mask that hides the vanilla map hides those too.
 *
 * The relay does not know what a trap is. Four times a second it walks the root objects of the
 * scene, skips what Nightfall draws itself (ship, players, pets, bodies), the HUD and the cameras,
 * and stands everything else up as a figure. A new role shows up in first person on the day it
 * shows up in the game. It reads the live renderers, so it shows only what the game shows this
 * player: a trap only its owner may see is inactive for everyone else.
 *
 * The sorting depth of these objects doubles as their height: anything the mod sorts above
 * everything (z below -0.5: auras, halos, sparks round the chest) floats at chest height, the rest
 * stands on the ground.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

public static class WorldRelay
{
    private const float ScanInterval = 0.5f, RefreshSeconds = 0.2f;
    private const float MaxWorldSize = 8f;
    private const int MaxRelayed = 64, MaxCapturesPerFrame = 2;

    private sealed class Entry
    {
        public GameObject Root;
        public readonly Snapshot Shot = new();
        public readonly List<SpriteRenderer> Renderers = new();
    }

    private static readonly Dictionary<int, Entry> entries = new();
    private static readonly List<Entry> live = new(MaxRelayed);
    private static readonly List<SpriteRenderer> scratch = new(16);
    private static readonly List<GameObject> rootScratch = new(64);
    private static readonly HashSet<int> seen = new(), rootSeen = new();
    private static float lastScan = -99f;
    private static GameObject shipRoot, hudRoot;

    public static void Clear()
    {
        foreach (var e in entries.Values) e.Shot.Release();
        entries.Clear();
        live.Clear();
        // every wrapper kept here holds its object's whole Il2Cpp graph of the old map
        scratch.Clear();
        rootScratch.Clear();
        collect.Clear();
        rendererRoot.Clear();
        rootKind.Clear();
        shipRoot = hudRoot = null;
        lastScan = -99f;
    }

    internal static void Collect(List<Billboard> into, in NfRenderer.Frame f)
    {
        try
        {
            if (Time.time - lastScan >= ScanInterval) Scan();
            int captures = MaxCapturesPerFrame;
            var v = f.View;
            foreach (var e in live)
            {
                if (!e.Root.Alive() || !e.Root.IsInScene()) continue;
                if (!Measure(e.Renderers, out var centre, out float sizeY, out float depth, out float alpha)) continue;
                if (alpha <= 0.06f) continue;
                float dist = Vector2.Distance(centre, v.Position);
                if (dist > f.FogEnd) continue;
                if (captures > 0 && (!e.Shot.Valid || Time.time - e.Shot.At > RefreshSeconds) && Time.time - e.Shot.FailedAt > 1f)
                {
                    captures--;
                    scratch.Clear();
                    foreach (var r in e.Renderers)
                        if (r.Alive() && r.IsEnabled() && r.HasSprite() && r.Tint().a >= 0.06f) scratch.Add(r);
                    SpriteSnapshot.Capture(scratch, e.Shot, 128f, 192, false);
                }
                if (!e.Shot.Valid) continue;
                if (NfLight.Blocked(v.Position, centre)) continue;
                float lift = depth < -0.5f ? 0.45f : 0f;
                float ground = NightfallView.GroundForFigure(centre);
                // Effects carry their own light: lit by the scene, but never darker than a glow.
                var light = NightfallView.LightAt(f, new Vector3(centre.x, ground + 0.4f, centre.y));
                light = new Color(Mathf.Max(light.r, 0.55f), Mathf.Max(light.g, 0.55f), Mathf.Max(light.b, 0.55f), 1f);
                var tint = NightfallView.Shade(Color.white, f, light, NfLight.FogAt(dist, f.FogStart, f.FogEnd), false);
                tint.a = Mathf.Clamp01(alpha);
                into.Add(new Billboard
                {
                    Position = centre,
                    Base = ground + lift,
                    Height = e.Shot.H,
                    Width = e.Shot.W,
                    Texture = e.Shot.Rt,
                    Tint = tint,
                    Glow = 0.45f,
                });
                if (into.Count > 220) break;
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] World relay failed: {e.Message}"); }
    }

    // Autotest only: what a scan costs.
    private static double diagScanMs, diagScanMax, diagFindMs;
    private static int diagScans, diagScanObjects;

    internal static string DiagScanStats() =>
        diagScans == 0 ? "relay scan: none" :
        $"relay scan: {diagScans} scans, mean {diagScanMs / diagScans:F3} ms (of that FindObjectsOfType {diagFindMs / diagScans:F3} ms), "
        + $"max {diagScanMax:F3} ms, {diagScanObjects / diagScans} renderers per scan";

    internal static string DiagState(GameObject go)
    {
        if (!go.Alive()) return "no object";
        foreach (var e in live)
            if (e.Root == go) return $"yes, snapshot {(e.Shot.Valid ? $"{e.Shot.W:F2}x{e.Shot.H:F2}" : "not taken")}";
        return $"no ({live.Count} live entries)";
    }

    private static void Scan()
    {
        var sw = NightfallDiag.Active ? System.Diagnostics.Stopwatch.StartNew() : null;
        ScanInner(sw);
        if (sw != null)
        {
            double ms = sw.Elapsed.TotalMilliseconds;
            diagScanMs += ms; diagScans++;
            if (ms > diagScanMax) diagScanMax = ms;
        }
    }

    /*
     * COST. Finding the sprite renderers is one call; what used to cost was asking each of them, four
     * times a second, for its layer and its root (two to three crossings into Il2Cpp per renderer, about
     * 1.2 ms per scan on the Skeld, spikes above 30 ms). The answer barely changes, so it is kept per
     * renderer for a few seconds, and the checks per root (camera, player, body, pet) likewise. The
     * scene's root objects cannot be listed directly: Scene.GetRootGameObjects is stripped from the
     * game's build.
     */
    private const float RendererCacheSeconds = 4f, RootCacheSeconds = 2f;
    private static readonly Dictionary<IntPtr, (GameObject root, int rootId, bool skip, float at)> rendererRoot = new();
    private static readonly Dictionary<int, (bool skip, float at)> rootKind = new();
    private static readonly List<SpriteRenderer> collect = new(32);

    private static void ScanInner(System.Diagnostics.Stopwatch sw)
    {
        lastScan = Time.time;
        live.Clear();
        try
        {
            float now = Time.time;
            shipRoot = ShipStatus.Instance.Alive() ? ShipStatus.Instance.gameObject : null;
            hudRoot = HudManager.Instance.Alive() ? HudManager.Instance.transform.root.gameObject : null;
            int shipId = shipRoot.Alive() ? shipRoot.GetInstanceID() : 0, hudId = hudRoot.Alive() ? hudRoot.GetInstanceID() : 0;
            rootScratch.Clear();
            rootSeen.Clear();
            var all = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
            if (sw != null) { diagFindMs += sw.Elapsed.TotalMilliseconds; diagScanObjects += all.Length; }
            if (rendererRoot.Count > all.Length * 4 + 256) rendererRoot.Clear();
            foreach (var sr in all)
            {
                if (!sr.Alive()) continue;
                var ptr = sr.Pointer;
                if (!rendererRoot.TryGetValue(ptr, out var rr) || now - rr.at > RendererCacheSeconds)
                {
                    int l = sr.gameObject.layer;
                    if (l == 5 || l == 15 || l == SpriteSnapshot.IsolationLayer) rr = (null, 0, true, now);
                    else
                    {
                        var root = sr.transform.root.gameObject;
                        int id = root.GetInstanceID();
                        rr = (root, id, id == shipId || id == hudId, now);
                    }
                    rendererRoot[ptr] = rr;
                }
                if (rr.skip || !rr.root.Alive() || rr.rootId == shipId || rr.rootId == hudId) continue;
                if (!rootSeen.Add(rr.rootId)) continue;
                rootScratch.Add(rr.root);
            }
            seen.Clear();
            foreach (var go in rootScratch)
            {
                if (!go.Alive() || !go.IsInScene()) continue;
                int id = go.GetInstanceID();
                if (!rootKind.TryGetValue(id, out var rk) || now - rk.at > RootCacheSeconds)
                {
                    rk = (!IsRelayableKind(go), now);
                    rootKind[id] = rk;
                }
                if (rk.skip) continue;
                if (!CollectRenderers(go)) continue;
                seen.Add(id);
                if (!entries.TryGetValue(id, out var e)) { e = new Entry { Root = go }; entries[id] = e; }
                e.Root = go;
                e.Renderers.Clear();
                e.Renderers.AddRange(collect);
                live.Add(e);
                if (live.Count >= MaxRelayed) break;
            }
            if (rootKind.Count > 512) rootKind.Clear();
            if (entries.Count > MaxRelayed * 3)
            {
                var dead = new List<int>();
                foreach (var kv in entries) if (!seen.Contains(kv.Key) || !kv.Value.Root.Alive()) dead.Add(kv.Key);
                foreach (var k in dead) { entries[k].Shot.Release(); entries.Remove(k); }
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] World relay scan failed: {e.Message}"); }
    }

    /// Roots Nightfall draws itself (players, bodies, pets), cameras and its own objects are not relayed.
    private static bool IsRelayableKind(GameObject go)
    {
        if (go.GetComponent<Camera>().Alive()) return false;
        if (go.GetComponent<PlayerControl>().Alive()) return false;
        if (go.GetComponent<DeadBody>().Alive()) return false;
        if (go.GetComponent<PetBehaviour>().Alive()) return false;
        string n = go.name;
        return !(n == "NightfallScreen" || n == "NightfallSnapshotCam" || n == "Arrow");
    }

    /// The root's sprite renderers outside the HUD layers into `collect`; true if one of them shows.
    private static bool CollectRenderers(GameObject go)
    {
        collect.Clear();
        bool shows = false;
        try
        {
            foreach (var r in go.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!r.Alive()) continue;
                int l = r.gameObject.layer;
                if (l == 5 || l == 15 || l == SpriteSnapshot.IsolationLayer) continue;
                collect.Add(r);
                if (!shows && r.IsEnabled() && r.HasSprite() && r.Tint().a >= 0.06f) shows = true;
            }
        }
        catch { }
        return shows;
    }

    private static bool Measure(List<SpriteRenderer> renderers, out Vector2 centre, out float sizeY, out float depth, out float alpha)
    {
        centre = default; sizeY = 0f; depth = 0f; alpha = 0f;
        try
        {
            Bounds b = default;
            bool any = false;
            float maxA = 0f, sumZ = 0f;
            int n = 0;
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (!r.Alive() || !r.IsEnabled() || !r.HasSprite()) continue;
                float a = r.Tint().a;
                if (a < 0.06f) continue;
                if (!any) { b = r.Box(); any = true; } else b.Encapsulate(r.Box());
                if (a > maxA) maxA = a;
                sumZ += r.Pos().z;
                n++;
            }
            if (!any || n == 0) return false;
            var s = b.size;
            if (s.y > MaxWorldSize || s.x > MaxWorldSize) return false;   // a backdrop, not an effect
            centre = new Vector2(b.center.x, b.min.y);
            sizeY = Mathf.Max(s.y, s.x * 0.35f);
            depth = sumZ / n;
            alpha = maxA;
            return true;
        }
        catch { return false; }
    }
}
