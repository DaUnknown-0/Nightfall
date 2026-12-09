// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NightfallDiag: autotest of the first-person view, ONLY with the environment variable NIGHTFALL_DIAG
 * (never on by default; diagnostics must not leak into real games). Values:
 *
 *   gpu       stands the player in up to ten rooms, looks two ways in each, measures every frame (mean
 *             and 95th percentile) and saves a screenshot per view. Then the same views once more with
 *             single parts of the frame switched off (torch shells, fog shells, spill, multisampling,
 *             half float), so the cost of each part can be read off.
 *   features  builds in freeplay what a round would bring: a door closing and opening, a vent, a figure
 *             with hat, skin, visor and pet, an object of another mod, the lights sabotage, the locks for
 *             ghost and meeting, and the view switching off. One screenshot and one check line per case.
 *   bilder    a fixed set of views for before/after pictures: dark, lit, predator, a figure with its pet,
 *             lamps in the dark (no timing); then a tour of up to twelve rooms of the package, dark, and
 *             four of them lit (any map, outdoor rooms first).
 *   all       all of the above.
 *   idle      never switches the view on, only logs the memory over the time a "gpu" run takes.
 *
 * Every mode except idle ends with the unload test: the view is switched off and the package dropped
 * (as when leaving the map), and the memory is logged before and after.
 *
 * Screenshots and frames.csv go to BepInEx/nightfall-diag. Ends with "[Nightfall/Diag] gpu done".
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Nightfall;

internal static class NightfallDiag
{
    private static readonly string Mode = (Environment.GetEnvironmentVariable("NIGHTFALL_DIAG") ?? "").Trim().ToLowerInvariant();
    private static readonly bool On = Mode == "gpu" || Mode == "features" || Mode == "all" || Mode == "bilder" || Mode == "idle";
    private static bool WantGpu => Mode == "gpu" || Mode == "all";
    private static bool WantFeatures => Mode == "features" || Mode == "all";
    private static bool WantPictures => Mode == "bilder" || Mode == "all";
    /// "idle": the view is never switched on; the run only waits as long as a "gpu" run takes and logs the
    /// memory, so the game without the view can be compared with the same timeline.
    private static bool Idle => Mode == "idle";
    private const float IdleSeconds = 200f;

    /// True only inside the autotest (environment variable set).
    public static bool Active => On;
    /// >= 0: forces the map's light level (the night shots use 0); -1 leaves the game's own level.
    public static float LightOverride { get; private set; } = 0f;
    public static bool PredatorOverride { get; private set; }

    private enum Step { Wait, Activate, Shots, Unload, Done }

    private sealed class Scene
    {
        public string Name;
        public Vector2? Pos;
        public float Heading;
        public float Light;              // -1: the game's own level
        public bool Predator;
        public float Settle = 1.0f;      // seconds before the measuring window
        public float Window = 1.0f;      // measuring window, the screenshot follows
        public Action Enter, Leave;
        public Func<string> Check;
    }

    private static Step step = Step.Wait;
    private static float t0 = -1f, stepAt;
    private static readonly List<Scene> scenes = new();
    private static int index = -1;
    private static readonly List<float> samples = new();
    private static readonly StringBuilder csv = new("view,mean_ms,p95_ms,frames,check\n");
    private static bool shot, closedOnce;
    private static int originalMask = int.MinValue;
    private static float lastMemLog = -99f;
    private static int unloadStep;
    private static float unloadAt;

    private static string Folder => Path.Combine(BepInEx.Paths.BepInExRootPath, "nightfall-diag");

    public static void Tick()
    {
        if (!On || step == Step.Done) return;
        try
        {
            var me = PlayerControl.LocalPlayer;
            if (me == null || ShipStatus.Instance == null) return;
            float now = Time.realtimeSinceStartup;
            if (t0 < 0f)
            {
                t0 = now;
                Log($"ship found, waiting (mode {Mode})");
                NfShaders.Probe();
            }

            switch (step)
            {
                case Step.Wait:
                    if (Idle)
                    {
                        if (now - lastMemLog >= 10f) { lastMemLog = now; Log("mem idle " + MemText()); }
                        if (now - t0 < IdleSeconds) return;
                        Finish();
                        return;
                    }
                    if (now - t0 < 6f) return;
                    try { if (Camera.main != null) originalMask = Camera.main.cullingMask; } catch { }
                    NightfallState.ManualOverride = true;
                    step = Step.Activate;
                    stepAt = now;
                    Log($"view requested; package '{NfWorld.PackKeyForCurrentMap()}' at {Nf2Package.PathFor(NfWorld.PackKeyForCurrentMap() ?? "") ?? "(none)"}");
                    return;

                case Step.Activate:
                    if (NightfallView.IsActive && NfWorld.Visible)
                    {
                        BuildScenes(me);
                        Directory.CreateDirectory(Folder);
                        step = Step.Shots;
                        stepAt = now;
                        Log($"GPU view up after {now - t0:F1} s; {scenes.Count} views; {NfWorld.Prims.Count} parts, {Screen.width}x{Screen.height}");
                        return;
                    }
                    if (now - stepAt > 45f)
                    {
                        Log($"GPU view did not come up (view active {NightfallView.IsActive}, world ready {NfWorld.Ready})");
                        Finish();
                    }
                    return;

                case Step.Shots:
                    RunScenes(me, now);
                    return;

                case Step.Unload:
                    RunUnload(now);
                    return;
            }
        }
        catch (Exception e)
        {
            Log("failed: " + e);
            Finish();
        }
    }

    // ------------------------------------------------------------------ the list of scenes
    private static void BuildScenes(PlayerControl me)
    {
        scenes.Clear();
        var rooms = new List<(Vector2 c, string name)>();
        var seen = new HashSet<string>();
        try
        {
            foreach (var room in ShipStatus.Instance.AllRooms)
            {
                if (room == null || room.roomArea == null) continue;
                var raw = (Vector2)room.roomArea.bounds.center;
                string name = room.RoomId.ToString();
                if (!seen.Add(name)) continue;
                var c = FreeSpot(raw);
                if (NfWorld.GroundAt(c.x, c.y) == null) continue;
                if ((c - raw).sqrMagnitude > 1e-4f)
                    Log($"standort {name}: room centre ({raw.x:F2}, {raw.y:F2}) lies in a collider ({Occupant(raw)}), moved to ({c.x:F2}, {c.y:F2})");
                rooms.Add((c, name));
                roomCentres[name] = raw;
                if (rooms.Count >= 10) break;
            }
        }
        catch { }
        if (rooms.Count == 0) rooms.Add((me.GetTruePosition(), "spawn"));

        if (WantGpu)
        {
            foreach (var (c, name) in rooms)
            {
                scenes.Add(new Scene { Name = name + "_N", Pos = c, Heading = MathF.PI * 0.5f });
                scenes.Add(new Scene { Name = name + "_S", Pos = c, Heading = -MathF.PI * 0.5f });
            }
            var f = rooms[0];
            scenes.Add(new Scene { Name = f.name + "_N_lit", Pos = f.c, Heading = MathF.PI * 0.5f, Light = 1f });
            scenes.Add(new Scene { Name = f.name + "_N_predator", Pos = f.c, Heading = MathF.PI * 0.5f, Predator = true });

            // The cost of the parts: the same views with one part off at a time.
            var parts = new (string tag, Action on)[]
            {
                ("full", () => { }),
                ("notorch", () => NfRenderer.DiagNoTorch = true),
                ("nofog", () => NfRenderer.DiagNoFog = true),
                ("nospill", () => NfRenderer.DiagNoSpill = true),
                ("msaa1", () => NfRenderer.DiagAa = 1),
                ("ldr", () => NfRenderer.DiagLdr = true),
                ("bare", () => { NfRenderer.DiagNoTorch = NfRenderer.DiagNoFog = NfRenderer.DiagNoSpill = true; NfRenderer.DiagAa = 1; }),
            };
            int n = Math.Min(rooms.Count, 5);
            foreach (var (tag, on) in parts)
                for (int i = 0; i < n; i++)
                {
                    var r = rooms[i];
                    scenes.Add(new Scene
                    {
                        Name = $"{r.name}_N~{tag}", Pos = r.c, Heading = MathF.PI * 0.5f,
                        Enter = on, Leave = NfRenderer.DiagReset,
                    });
                }
        }

        if (WantFeatures) AddFeatureScenes(me, rooms);
        if (WantPictures) { AddPictureScenes(me, rooms); AddTourScenes(); }
    }

    // ------------------------------------------------------------------ the tour (any map)
    /// Up to 12 rooms of the package, dark, and four of them lit (outdoor rooms first, for the sky). The
    /// stand point is the free spot nearest to the middle of the room's outline; the view looks along the
    /// longest free line, so a picture shows the room and not the nearest wall.
    private static void AddTourScenes()
    {
        var pack = NfWorld.Pack;
        if (pack == null) return;
        var picked = new List<(string name, Vector2 at, float heading, bool outdoor)>();
        var names = new HashSet<string>();
        // named rooms first, hallways after, outdoor rooms always
        var order = new List<MetaRoom>();
        foreach (var r in pack.Rooms) if (!r.Indoor) order.Add(r);
        foreach (var r in pack.Rooms) if (r.Indoor && !r.Name.Contains("Hallway")) order.Add(r);
        foreach (var r in pack.Rooms) if (r.Indoor && r.Name.Contains("Hallway")) order.Add(r);
        foreach (var r in order)
        {
            if (picked.Count >= 12) break;
            string key = r.Name.Replace(" ", "");
            if (!names.Add(key)) continue;
            var at = StandIn(r.Poly);
            if (at == null) { Log($"tour {key}: no free spot inside the outline ({standInside} grid points inside, {standGround} on the floor, last hit {standHit})"); continue; }
            picked.Add((key, at.Value, LongestLook(at.Value), !r.Indoor));
        }
        foreach (var p in picked)
            scenes.Add(new Scene { Name = $"tour_{p.name}_dark", Pos = p.at, Heading = p.heading, Light = 0f, Settle = 1.2f, Window = 0.3f });
        int lit = 0;
        foreach (var p in picked)
        {
            if (lit >= 4) break;
            lit++;
            scenes.Add(new Scene { Name = $"tour_{p.name}_lit", Pos = p.at, Heading = p.heading, Light = 1f, Settle = 1.2f, Window = 0.3f });
        }
        Log($"tour: {picked.Count} rooms dark, {lit} lit");
    }

    private static int standInside, standGround;
    private static string standHit = "-";

    private static bool InPoly(Vector2[] poly, Vector2 p)
    {
        bool c = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].y > p.y) != (poly[j].y > p.y)
                && p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                c = !c;
        return c;
    }

    private static Vector2? StandIn(Vector2[] poly)
    {
        standInside = standGround = 0; standHit = "-";
        if (poly == null || poly.Length < 3) return null;
        Vector2 lo = poly[0], hi = poly[0], mid = Vector2.zero;
        foreach (var v in poly) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); mid += v; }
        mid /= poly.Length;
        Vector2? best = null;
        float bestD = float.MaxValue;
        for (float x = lo.x + 0.25f; x < hi.x; x += 0.5f)
            for (float y = lo.y + 0.25f; y < hi.y; y += 0.5f)
            {
                var p = new Vector2(x, y);
                float d = (p - mid).sqrMagnitude;
                if (!InPoly(poly, p)) continue;
                standInside++;
                if (NfWorld.GroundAt(p.x, p.y) == null) continue;
                standGround++;
                if (!Free(p)) { standHit = Occupant(p); continue; }
                if (d >= bestD) continue;
                // keep a little room around the eye: a spot hard against a wall shows only the wall
                if (Solid(p, 0.6f) != null) d += 25f;
                if (d < bestD) { bestD = d; best = p; }
            }
        return best;
    }

    private static float LongestLook(Vector2 at)
    {
        float best = -1f, heading = MathF.PI * 0.5f;
        const int Mask = (1 << 9) | (1 << 10) | (1 << 11);
        for (int k = 0; k < 16; k++)
        {
            float a = k * MathF.PI / 8f;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            float len = 12f;
            try
            {
                foreach (var hit in Physics2D.RaycastAll(at, dir, 12f, Mask))
                    if (hit.collider != null && !hit.collider.isTrigger) { len = Mathf.Min(len, hit.distance); }
            }
            catch { }
            if (len > best + 0.01f) { best = len; heading = a; }
        }
        return heading;
    }

    private static readonly Dictionary<string, Vector2> roomCentres = new();

    // Physics layers of the game: Ship, Shadow, Objects, ShortObjects (VORGABE.md).
    private const int StandMask = (1 << 9) | (1 << 10) | (1 << 11) | (1 << 12);

    private static string Occupant(Vector2 p)
    {
        try
        {
            var hit = Solid(p, 0.28f);
            return hit == null ? "none" : $"{hit.name} layer {hit.gameObject.layer}";
        }
        catch { return "?"; }
    }

    /// The first solid collider within r of p. Triggers do not count: on some maps the room areas lie on
    /// the wall layer and cover the whole room.
    private static Collider2D Solid(Vector2 p, float r)
    {
        var all = Physics2D.OverlapCircleAll(p, r, StandMask);
        if (all == null) return null;
        foreach (var c in all) if (c != null && !c.isTrigger) return c;
        return null;
    }

    private static bool Free(Vector2 p)
    {
        try { return Solid(p, 0.28f) == null && NfWorld.GroundAt(p.x, p.y) != null; }
        catch { return true; }
    }

    /// A room's centre can lie inside furniture (the admin table): a player can never stand there, the
    /// camera would sit inside the model. Look for the nearest free spot instead, south first (the
    /// first view of a room looks north).
    private static Vector2 FreeSpot(Vector2 c)
    {
        if (Free(c)) return c;
        for (float r = 0.4f; r <= 3.2f; r += 0.2f)
            for (int k = 0; k < 24; k++)
            {
                float a = -MathF.PI * 0.5f + (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * (MathF.PI * 2f / 24f);
                var p = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
                if (Free(p)) return p;
            }
        return c;
    }

    // ------------------------------------------------------------------ the picture set (before/after)
    private static void AddPictureScenes(PlayerControl me, List<(Vector2 c, string name)> rooms)
    {
        (Vector2 c, string name)? Find(string key)
        {
            foreach (var r in rooms) if (r.name.Contains(key)) return r;
            return null;
        }
        void View(string tag, (Vector2 c, string name)? r, float heading, float light, bool predator = false)
        {
            if (r == null) return;
            scenes.Add(new Scene
            {
                Name = $"pic_{r.Value.name}_{tag}", Pos = r.Value.c, Heading = heading, Light = light, Predator = predator,
                Settle = 1.2f, Window = 0.3f,
            });
        }
        const float N = MathF.PI * 0.5f, S = -MathF.PI * 0.5f;
        var caf = Find("Cafeteria"); var adm = Find("Admin"); var rea = Find("Reactor");
        var ele = Find("Electrical"); var sto = Find("Storage"); var nav = Find("Nav");
        View("S_dark", caf, S, 0f);
        View("N_dark", caf, N, 0f);
        View("N_dark", rea, N, 0f);
        View("N_dark", adm, N, 0f);
        View("N_lit", adm, N, 1f);
        View("N_predator", adm, N, 0f, true);
        View("N_dark", ele, N, 0f);
        View("S_dark", sto, S, 0f);
        View("N_dark", nav, N, 0f);
        View("S_lit", caf, S, 1f);
        // the old stand point of the admin views, in the middle of the table: shows why its lower half
        // was black
        if (adm != null && roomCentres.TryGetValue(adm.Value.name, out var raw))
            scenes.Add(new Scene { Name = "pic_Admin_N_lit_tablecentre", Pos = raw, Heading = N, Light = 1f, Settle = 1.2f, Window = 0.3f });
        // the old stand point in the reactor, inside the start console
        if (rea != null && roomCentres.TryGetValue(rea.Value.name, out var rraw))
            scenes.Add(new Scene { Name = "pic_Reactor_N_dark_consolecentre", Pos = rraw, Heading = N, Light = 0f, Settle = 1.2f, Window = 0.3f });

        // a figure with hat, skin, visor and pet, in the torch (dark) and with the lights on
        PlayerControl dummy = null;
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p != null && p.PlayerId != me.PlayerId && p.Data != null && !p.Data.IsDead) { dummy = p; break; }
        if (dummy != null && caf != null)
        {
            var home = caf.Value.c;
            var at = home + new Vector2(0f, 1.9f);
            var du = dummy;
            string picked = "";
            Func<string> check = () =>
            {
                var pet = AvatarCapture.ForPet(du, out var pp, 1.9f);
                var fp = du.GetTruePosition();
                return $"{picked}; figure at ({fp.x:F2}, {fp.y:F2}), pet at ({pp.x:F2}, {pp.y:F2}), apart {Vector2.Distance(fp, pp):F2}; "
                    + $"snapshot {DescribeShot(AvatarCapture.For(du, 1.9f))}, pet {DescribeShot(pet)}; {FigureText()}";
            };
            scenes.Add(new Scene
            {
                Name = "pic_figure_pet_dark", Pos = home, Heading = N, Light = 0f, Settle = 3.5f, Window = 0.3f,
                Enter = () =>
                {
                    picked = DressUp(du);
                    try { du.NetTransform.SnapTo(at); } catch { du.transform.position = new Vector3(at.x, at.y, du.transform.position.z); }
                },
                Check = check,
            });
            scenes.Add(new Scene { Name = "pic_figure_pet_lit", Pos = home, Heading = N, Light = 1f, Settle = 1.0f, Window = 0.3f, Check = check });
            scenes.Add(new Scene
            {
                Name = "pic_figure_pet_side", Pos = at + new Vector2(-2.0f, 0f), Heading = 0f, Light = 1f, Settle = 1.0f, Window = 0.3f, Check = check,
            });
        }
    }

    private static string FigureText()
    {
        var sb = new StringBuilder();
        var me = PlayerControl.LocalPlayer;
        var my = me != null ? me.GetTruePosition() : Vector2.zero;
        int n = 0;
        foreach (var f in NightfallView.Figures)
        {
            if (n++ >= 8) { sb.Append("..."); break; }
            sb.Append($"[{(f.IsPerson ? "person" : f.AlwaysOnTop ? "marker" : "item")} d={Vector2.Distance(f.Position, my):F2} "
                + $"{f.Width:F2}x{f.Height:F2} base {f.Base:F2} tex {(f.Texture != null ? f.Texture.name : "-")}] ");
        }
        return $"{NightfallView.Figures.Count} figures {sb}";
    }

    public static string MemText()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            return $"private {p.PrivateMemorySize64 / 1048576} MB, working set {p.WorkingSet64 / 1048576} MB, "
                + $"virtual {p.VirtualMemorySize64 / 1048576} MB, managed {GC.GetTotalMemory(false) / 1048576} MB";
        }
        catch (Exception e) { return "mem failed: " + e.Message; }
    }

    /// The unload test: the view off and the package dropped, as when the map is left.
    private static void RunUnload(float now)
    {
        if (unloadStep == 0)
        {
            Log("mem before unload " + MemText());
            // what of it is alive: one full, compacting collection with the view still on
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            }
            catch { }
            Log("mem live with the view on (after a full GC) " + MemText());
            NightfallState.ManualOverride = false;
            LightOverride = -1f;
            PredatorOverride = false;
            NightfallView.Reset();
            unloadStep = 1;
            unloadAt = now;
            return;
        }
        if (unloadStep == 1 && now - unloadAt > 2f)
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                Resources.UnloadUnusedAssets();
            }
            catch { }
            unloadStep = 2;
            unloadAt = now;
            return;
        }
        if (unloadStep == 2 && now - unloadAt > 4f)
        {
            Log($"mem after unload (world ready {NfWorld.Ready}) " + MemText());
            Finish();
        }
    }

    private static void AddFeatureScenes(PlayerControl me, List<(Vector2 c, string name)> rooms)
    {
        var home = rooms[0];
        foreach (var r in rooms) if (r.name.Contains("Cafeteria")) { home = r; break; }

        // ---- a door of the game, closed and open
        GpuDoor door = null;
        foreach (var d in NfWorld.Doors) if (d.Game != null) { door = d; break; }
        if (door != null)
        {
            var g = (Vector2)door.Game.transform.position;
            Vector2 size = Vector2.one;
            try { var col = door.Game.GetComponentInChildren<Collider2D>(); if (col != null) size = col.bounds.size; } catch { }
            var across = size.x > size.y ? new Vector2(0f, 1f) : new Vector2(1f, 0f);
            Vector2 stand = g + across * 1.8f;
            if (NfWorld.GroundAt(stand.x, stand.y) == null) stand = g - across * 1.8f;
            float heading = MathF.Atan2(g.y - stand.y, g.x - stand.x);
            var dd = door;
            scenes.Add(new Scene
            {
                Name = "feat_door_closed", Pos = stand, Heading = heading, Light = 1f, Settle = 1.5f,
                Enter = () => dd.Game.SetDoorway(false),
                Check = () => $"game door open={dd.Game.IsOpen}, model open={dd.Open:F2} (want 0), door {dd.Meta.Node}",
            });
            scenes.Add(new Scene
            {
                Name = "feat_door_open", Pos = stand, Heading = heading, Light = 1f, Settle = 1.5f,
                Enter = () => dd.Game.SetDoorway(true),
                Check = () => $"game door open={dd.Game.IsOpen}, model open={dd.Open:F2} (want 1)",
            });
        }
        else scenes.Add(new Scene { Name = "feat_door_none", Pos = home.c, Check = () => $"no package door coupled to a game door ({NfWorld.Doors.Count} in package)" });

        // ---- a figure with hat, skin, visor and pet
        PlayerControl dummy = null;
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p != null && p.PlayerId != me.PlayerId && p.Data != null && !p.Data.IsDead) { dummy = p; break; }
        if (dummy != null)
        {
            var at = home.c + new Vector2(0f, 1.7f);
            var du = dummy;
            string picked = "";
            scenes.Add(new Scene
            {
                Name = "feat_figure_cosmetics", Pos = home.c, Heading = MathF.PI * 0.5f, Light = 0.7f, Settle = 3.5f,
                Enter = () =>
                {
                    picked = DressUp(du);
                    try { du.NetTransform.SnapTo(at); } catch { du.transform.position = new Vector3(at.x, at.y, du.transform.position.z); }
                },
                Check = () => $"{picked}; snapshot {DescribeShot(AvatarCapture.For(du, 1.7f))}, pet {DescribeShot(AvatarCapture.ForPet(du, out _, 1.7f))}",
            });
        }
        else scenes.Add(new Scene { Name = "feat_figure_none", Pos = home.c, Check = () => "no dummy in this freeplay" });

        // ---- an object another mod puts into the world
        GameObject relay = null;
        scenes.Add(new Scene
        {
            Name = "feat_relay_item", Pos = home.c, Heading = -MathF.PI * 0.5f, Light = 0.7f, Settle = 1.5f,
            Enter = () => relay = MakeRelayItem(home.c + new Vector2(0f, -1.8f)),
            Leave = () => { if (relay != null) UnityEngine.Object.Destroy(relay); },
            Check = () => $"relay picked up: {WorldRelay.DiagState(relay)}",
        });

        // ---- the lights sabotage (the game's own light level, not the override)
        scenes.Add(new Scene
        {
            Name = "feat_lights_on", Pos = home.c, Heading = MathF.PI * 0.5f, Light = -1f, Settle = 1.0f,
            Check = () => $"light level {NightfallView.View.LightLevel:F2}, torch range {NightfallView.View.FlashlightRange:F1}",
        });
        scenes.Add(new Scene
        {
            Name = "feat_lights_sabotaged", Pos = home.c, Heading = MathF.PI * 0.5f, Light = -1f, Settle = 4.0f,
            Enter = () => Switches(false),
            Check = () => $"light level {NightfallView.View.LightLevel:F2} (want ~0), torch range {NightfallView.View.FlashlightRange:F1}",
            Leave = () => Switches(true),
        });

        // ---- a vent: the game's own picture comes back inside, the view returns outside
        Vent vent = null;
        try
        {
            float best = float.MaxValue;
            foreach (var v in ShipStatus.Instance.AllVents)
            {
                if (v == null) continue;
                float d = Vector2.Distance(v.transform.position, home.c);
                if (d < best) { best = d; vent = v; }
            }
        }
        catch { }
        if (vent != null)
        {
            var vp = (Vector2)vent.transform.position;
            var vv = vent;
            scenes.Add(new Scene
            {
                Name = "feat_vent_in", Pos = vp, Heading = 0f, Light = 1f, Settle = 2.0f,
                Enter = () => { try { me.MyPhysics.RpcEnterVent(vv.Id); } catch (Exception e) { Log("enter vent failed: " + e.Message); } },
                Check = () => $"inVent={me.inVent}, view drawn={NfWorld.Visible}, screen on={ScreenOn()}, mask={MaskText()}",
            });
            scenes.Add(new Scene
            {
                Name = "feat_vent_out", Light = 1f, Settle = 2.0f, Heading = 0f,
                Enter = () => { try { me.MyPhysics.RpcExitVent(vv.Id); } catch (Exception e) { Log("exit vent failed: " + e.Message); } },
                Check = () => $"inVent={me.inVent}, view drawn={NfWorld.Visible}, screen on={ScreenOn()}, mask={MaskText()}",
            });
        }

        // ---- the ghost lock
        scenes.Add(new Scene
        {
            Name = "feat_ghost", Pos = home.c, Heading = MathF.PI * 0.5f, Light = 1f, Settle = 1.5f,
            Enter = () => me.Data.IsDead = true,
            Check = () => $"dead={me.Data.IsDead}, view active={NightfallView.IsActive} (want False), mask={MaskText()}",
            Leave = () => me.Data.IsDead = false,
        });
        scenes.Add(new Scene
        {
            Name = "feat_ghost_back", Pos = home.c, Heading = MathF.PI * 0.5f, Light = 1f, Settle = 2.0f,
            Check = () => $"view active={NightfallView.IsActive} (want True), drawn={NfWorld.Visible}",
        });

        // ---- the meeting lock
        scenes.Add(new Scene
        {
            Name = "feat_meeting", Pos = home.c, Heading = MathF.PI * 0.5f, Light = 1f, Settle = 4.0f,
            Enter = () => { try { me.CmdReportDeadBody(null); } catch (Exception e) { Log("meeting failed: " + e.Message); } },
            Check = () => $"meeting={MeetingHud.Instance != null}, view active={NightfallView.IsActive} (want False), mask={MaskText()}",
            Leave = () => { try { if (MeetingHud.Instance != null) MeetingHud.Instance.RpcClose(); } catch (Exception e) { Log("closing meeting failed: " + e.Message); } },
        });
        scenes.Add(new Scene
        {
            Name = "feat_after_meeting", Light = 1f, Settle = 14.0f, Heading = MathF.PI * 0.5f,
            Check = () => $"meeting={MeetingHud.Instance != null}, exile={ExileController.Instance != null}, view active={NightfallView.IsActive} (want True)",
        });

        // ---- switching off gives the game back
        scenes.Add(new Scene
        {
            Name = "feat_off", Pos = home.c, Heading = MathF.PI * 0.5f, Light = 1f, Settle = 1.5f,
            Enter = () => NightfallState.ManualOverride = false,
            Check = () => $"view active={NightfallView.IsActive} (want False), screen on={ScreenOn()}, mask={MaskText()}",
        });
    }

    private static string DressUp(PlayerControl p)
    {
        var sb = new StringBuilder();
        try
        {
            var hm = HatManager.Instance;
            string hat = Pick(hm.allHats, h => h.ProdId, "hat_NoHat", 7);
            string skin = Pick(hm.allSkins, s => s.ProdId, "skin_None", 5);
            string visor = Pick(hm.allVisors, v => v.ProdId, "visor_EmptyVisor", 4);
            string pet = Pick(hm.allPets, v => v.ProdId, "pet_EmptyPet", 3);
            if (hat != null) p.RpcSetHat(hat);
            if (skin != null) p.RpcSetSkin(skin);
            if (visor != null) p.RpcSetVisor(visor);
            if (pet != null) p.RpcSetPet(pet);
            sb.Append($"dummy {p.PlayerId}: hat {hat}, skin {skin}, visor {visor}, pet {pet}");
        }
        catch (Exception e) { sb.Append("dressing failed: " + e.Message); }
        return sb.ToString();
    }

    private static string Pick<T>(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<T> all, Func<T, string> id, string empty, int nth)
        where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
    {
        if (all == null) return null;
        string first = null;
        int seen = 0;
        foreach (var x in all)
        {
            if (x == null) continue;
            string s = id(x);
            if (string.IsNullOrEmpty(s) || s == empty) continue;
            first ??= s;
            if (++seen >= nth) return s;
        }
        return first;
    }

    private static string DescribeShot(Snapshot s) => s == null ? "none" : $"{s.W:F2}x{s.H:F2} rt={(s.Rt != null ? s.Rt.width + "x" + s.Rt.height : "-")}";

    private static GameObject MakeRelayItem(Vector2 at)
    {
        var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
        var px = new Color32[64 * 64];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                float dx = (x - 31.5f) / 31.5f, dy = (y - 31.5f) / 31.5f, r = Mathf.Sqrt(dx * dx + dy * dy);
                byte a = (byte)(r < 1f ? 255 : 0);
                bool ring = r > 0.65f;
                px[y * 64 + x] = ring ? new Color32(255, 140, 20, a) : new Color32(40, 200, 255, a);
            }
        tex.SetPixels32(px);
        tex.Apply();
        var go = new GameObject("NfDiagRelayItem");
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Sprite.Create(tex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0f), 100f);
        go.transform.position = new Vector3(at.x, at.y, at.y / 1000f);
        go.transform.localScale = Vector3.one * 0.9f;
        return go;
    }

    private static void Switches(bool fixedState)
    {
        try
        {
            var sw = ShipStatus.Instance.Systems[SystemTypes.Electrical].TryCast<SwitchSystem>();
            if (sw == null) { Log("no switch system"); return; }
            sw.ActualSwitches = fixedState ? sw.ExpectedSwitches : (byte)(sw.ExpectedSwitches ^ 0x1F);
            if (fixedState) sw.Value = 255;
            sw.IsDirty = true;
        }
        catch (Exception e) { Log("switches failed: " + e.Message); }
    }

    private static bool ScreenOn()
    {
        try { return NfRenderer.Screen != null && NfRenderer.Screen.activeSelf; } catch { return false; }
    }

    private static string MaskText()
    {
        try
        {
            int m = Camera.main != null ? Camera.main.cullingMask : -1;
            return m == originalMask ? $"{m} (game's own)" : $"{m} (game's own {originalMask})";
        }
        catch { return "?"; }
    }

    // ------------------------------------------------------------------ running them
    private static void RunScenes(PlayerControl me, float now)
    {
        if (index < 0 || (shot && now - stepAt > 0.6f))
        {
            if (index >= 0)
            {
                var prev = scenes[index];
                string check = null;
                try { check = prev.Check?.Invoke(); } catch (Exception e) { check = "check failed: " + e.Message; }
                Report(prev.Name, check);
                try { prev.Leave?.Invoke(); } catch (Exception e) { Log($"{prev.Name} leave failed: {e.Message}"); }
            }
            index++;
            if (index >= scenes.Count) { step = Step.Unload; unloadStep = 0; return; }
            var s = scenes[index];
            if (s.Pos.HasValue)
            {
                var p = s.Pos.Value;
                try { me.NetTransform.SnapTo(p); } catch { me.transform.position = new Vector3(p.x, p.y, me.transform.position.z); }
            }
            NightfallControls.DiagLook(s.Heading);
            LightOverride = s.Light;
            PredatorOverride = s.Predator;
            try { s.Enter?.Invoke(); } catch (Exception e) { Log($"{s.Name} enter failed: {e.Message}"); }
            // a stray click or key on the game window can open a console the test stands next to
            // (seen once: the emergency button covered four pictures); close it before the picture
            try
            {
                var mg = Minigame.Instance;
                if (mg != null) { Log($"{s.Name}: closing an open minigame ({mg.name})"); mg.Close(); }
            }
            catch (Exception e) { Log($"{s.Name}: minigame close failed: {e.Message}"); }
            stepAt = now;
            samples.Clear();
            shot = false;
            return;
        }
        var sc = scenes[index];
        float age = now - stepAt;
        if (age > sc.Settle && age < sc.Settle + sc.Window) samples.Add(Time.unscaledDeltaTime * 1000f);
        if (!shot && age >= sc.Settle + sc.Window)
        {
            // a console window that opened while settling covers the picture: close it and wait again
            try
            {
                var mg = Minigame.Instance;
                if (mg != null && !closedOnce)
                {
                    Log($"{sc.Name}: minigame open before the picture ({mg.name}), closed, waiting again");
                    mg.Close();
                    closedOnce = true;
                    stepAt = now - sc.Settle + 0.5f;
                    samples.Clear();
                    return;
                }
            }
            catch (Exception e) { Log($"{sc.Name}: minigame check failed: {e.Message}"); }
            closedOnce = false;
            string f = Path.Combine(Folder, $"{NfWorld.Pack?.Key ?? "nomap"}_{index:00}_{sc.Name.Replace('~', '-')}.png");
            ScreenCapture.CaptureScreenshot(f);
            shot = true;
            stepAt = now;            // the 0.6 s after the shot let the file be written
        }
    }

    private static void Report(string name, string check)
    {
        string tail = (check != null ? " | " + check : "") + " | " + MemText() + (Mode == "bilder" ? " | " + FigureText() : "");
        if (samples.Count == 0)
        {
            Log($"view {name}: no frame inside the measuring window (one frame longer than 1 s){tail}");
            csv.Append(name).Append(",,,0,").Append(Csv(check)).Append('\n');
            return;
        }
        float sum = 0f;
        foreach (var s in samples) sum += s;
        samples.Sort();
        float p95 = samples[Math.Min(samples.Count - 1, (int)MathF.Ceiling(samples.Count * 0.95f) - 1)];
        float mean = sum / samples.Count;
        Log($"view {name}: {mean:F1} ms per frame over {samples.Count} frames, p95 {p95:F1} ms, {NfRenderer.LastDraws} draws{tail}");
        csv.Append(name).Append(',').Append(mean.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
           .Append(p95.ToString("F2", CultureInfo.InvariantCulture)).Append(',').Append(samples.Count).Append(',')
           .Append(Csv(check)).Append('\n');
    }

    private static string Csv(string s) => s == null ? "" : "\"" + s.Replace("\"", "'") + "\"";

    private static void Finish()
    {
        step = Step.Done;
        NightfallState.ManualOverride = false;
        LightOverride = -1f;
        PredatorOverride = false;
        NfRenderer.DiagReset();
        Log(WorldRelay.DiagScanStats());
        try { Directory.CreateDirectory(Folder); File.WriteAllText(Path.Combine(Folder, "frames.csv"), csv.ToString()); } catch { }
        Log("gpu done");
    }

    private static void Log(string s) => NightfallPlugin.Logger?.LogInfo("[Nightfall/Diag] " + s);
}
