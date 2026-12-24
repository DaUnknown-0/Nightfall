// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NightfallView - turns the game into one frame of the first-person picture.
 *
 * It owns the state the game does not have: a facing for every player (Among Us only knows "flipped
 * left or right"), the smoothed eye height, the flat arrows that are taken off the lens and put into
 * the world as pins, and the list of figures for this frame.
 *
 * WHO CAN BE SEEN is decided here, on the CPU, from numbers every client computes the same way:
 * the game's own light radius, the light at the figure (ambient, torch, lamps; NfLight) and a line
 * test against the game's wall colliders. The graphics card only draws what this list allows. So a
 * machine with a better card or a bigger screen sees the same people, only sharper.
 *
 * The game's own world is hidden through the main camera's culling mask and given back in full when
 * the view ends (RestoreWorld); the frame itself is drawn by NfRenderer.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

public static class NightfallView
{
    private static readonly List<Billboard> figures = new(48);
    internal static IReadOnlyList<Billboard> Figures => figures;
    private static readonly List<(Vector2 target, Color color)> arrowMarkers = new();
    private static readonly Dictionary<int, (GameObject go, int layer)> hiddenArrows = new();
    private const int HiddenArrowLayer = 2;

    private const float ArrowScanInterval = 0.25f, BodyScanInterval = 0.25f;
    private static readonly List<ArrowBehaviour> cachedArrows = new(16);
    private static readonly List<DeadBody> cachedBodies = new(8);
    private static float lastArrowScan = -99f, lastBodyScan = -99f;

    private static int savedCullingMask = int.MinValue;
    private static readonly Dictionary<byte, float> facings = new();
    private static readonly Dictionary<byte, Vector2> lastPos = new();
    private static readonly Dictionary<byte, float> turnTo = new();
    private static readonly Dictionary<byte, bool> lastScreenLeft = new();

    public static bool IsActive { get; private set; }

    /// This frame's view. Assembled by NightfallState.BuildView, completed here (eye height).
    public static ViewParams View = ViewParams.Default;

    /// Frame time of the last drawn frame, for the report and the autotest.
    internal static NfRenderer.Frame LastFrame;

    private static float eyeSmooth = float.NaN;
    private static float lastGround = float.NaN;
    private static Vector2 lastEyePos;

    // ================================================================================
    // Lifecycle
    // ================================================================================
    /// True once the package of the current map is on the graphics card.
    public static bool HasScene => NfWorld.Ready;

    /// Starts reading the package early, so the view does not wait for it when it is wanted.
    public static bool Prebuild()
    {
        try
        {
            NfWorld.Prepare();
            if (!NfWorld.Ready) return false;
            // the light geometry too, or the first frame of the view builds it
            NfLight.TorchMesh();
            NfLight.SpillMesh();
            return true;
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogError($"[Nightfall] Prebuild failed: {e}"); return false; }
    }

    public static void Activate()
    {
        if (IsActive) return;
        try
        {
            NfShaders.Probe();
            if (!NfShaders.Ready)
            {
                NightfallPlugin.Logger?.LogWarning("[Nightfall] the shaders the view needs are missing - view not activated.");
                return;
            }
            NfWorld.Prepare();
            if (!NfWorld.Ready) return;
            if (!Camera.main.Alive()) return;
            NightfallRides.Discover();
            // the light geometry once now, not in the first frame of the view
            NfLight.TorchMesh();
            NfLight.SpillMesh();
            eyeSmooth = float.NaN;
            lastGround = float.NaN;
            IsActive = true;
            NightfallPlugin.Logger?.LogInfo("[Nightfall] First-person view ON.");
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] Activate failed: {e}");
            Deactivate();
        }
    }

    public static void Deactivate()
    {
        IsActive = false;
        NfRenderer.HideScreen();
        NfWorld.Hide();
        RestoreWorld();
        RestoreArrows();
        NightfallControls.ReleaseCursor();
    }

    /// Full teardown for round end / lobby change.
    public static void Reset()
    {
        Deactivate();
        facings.Clear();
        lastPos.Clear();
        turnTo.Clear();
        lastScreenLeft.Clear();
        figures.Clear();
        cachedArrows.Clear();
        cachedBodies.Clear();
        lastArrowScan = -99f;
        lastBodyScan = -99f;
        AvatarCapture.Clear();
        WorldRelay.Clear();
        NfEyeGuard.Reset();
        bool had = NfWorld.Ready;
        NfWorld.Reset();
        // the frame and light targets are screen-sized: given back with the map, made again on demand
        NfRenderer.Dispose();
        NfLight.Release();
        NightfallRides.Clear();
        NightfallFlares.Reset();
        NightfallTorches.Clear();
        lastGround = float.NaN;
        if (had)
        {
            // the package's managed leftovers (vertex arrays, decoded pictures) are garbage now; in a
            // 32-bit game their address space is wanted back at once, not at the next collection
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
            }
            catch { }
        }
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] World released; {PrivateMb():0} MB private now.");
    }

    private static float PrivateMb()
    {
        try { using var p = System.Diagnostics.Process.GetCurrentProcess(); return p.PrivateMemorySize64 / 1048576f; }
        catch { return 0f; }
    }

    // ================================================================================
    // The flat screen arrows become pins in the world
    // ================================================================================
    private static void SuppressArrows()
    {
        arrowMarkers.Clear();
        try
        {
            if (Time.time - lastArrowScan >= ArrowScanInterval)
            {
                lastArrowScan = Time.time;
                cachedArrows.Clear();
                foreach (var ab in UnityEngine.Object.FindObjectsOfType<ArrowBehaviour>()) cachedArrows.Add(ab);
            }
            for (int i = 0; i < cachedArrows.Count; i++)
            {
                var ab = cachedArrows[i];
                if (!ab.Alive()) continue;
                var go = ab.gameObject;
                if (go.layer != HiddenArrowLayer)
                {
                    hiddenArrows[go.GetInstanceID()] = (go, go.layer);
                    go.layer = HiddenArrowLayer;
                }
                var img = ab.image;
                if (!img.Alive() || !img.IsEnabled() || !go.IsInScene()) continue;
                Color c = img.Tint();
                if (c.a < 0.1f) continue;
                Vector3 t = ab.target;
                arrowMarkers.Add((new Vector2(t.x, t.y), new Color(c.r, c.g, c.b, 1f)));
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] Arrow suppression failed: {e.Message}"); }
    }

    private static void RestoreArrows()
    {
        foreach (var kv in hiddenArrows.Values) { try { if (kv.go.Alive()) kv.go.layer = kv.layer; } catch { } }
        hiddenArrows.Clear();
        arrowMarkers.Clear();
    }

    // ================================================================================
    // Hiding the game's own world: the world camera sees only layer 1, where the screen quad is.
    // The HUD cameras are untouched, so tasks, chat, meetings and buttons stay on top.
    // ================================================================================
    private static void HideWorld(Camera cam)
    {
        if (!cam.Alive()) return;
        const int want = 1 << 1;
        int have = cam.cullingMask;
        if (have == want) return;
        if (savedCullingMask == int.MinValue)
        {
            savedCullingMask = have;
            NightfallPlugin.Logger?.LogInfo($"[Nightfall] World camera mask {have} -> {want} (vanilla world hidden).");
        }
        cam.cullingMask = want;
    }

    private static void RestoreWorld()
    {
        if (savedCullingMask == int.MinValue) return;
        try { var cam = Camera.main; if (cam.Alive()) cam.cullingMask = savedCullingMask; } catch { }
        savedCullingMask = int.MinValue;
    }

    // ================================================================================
    // Per frame
    // ================================================================================
    public static void Tick()
    {
        if (!IsActive) return;
        try
        {
            NfLight.BeginFrame();
            var cam = Camera.main;
            if (!cam.Alive()) return;

            // Inside a vent the game's own picture comes back: the vent-to-vent buttons are world
            // colliders placed for the top-down camera, and nobody can see or reach a player in a vent.
            var me = PlayerControl.LocalPlayer;
            if (me.Alive() && me.inVent)
            {
                RestoreWorld();
                RestoreArrows();
                NfRenderer.HideScreen();
                NfWorld.Hide();
                return;
            }
            NfWorld.Prepare();
            if (!NfWorld.Ready) { NfRenderer.HideScreen(); return; }

            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.1f);
            NfWorld.Tick(dt);
            NfRenderer.Show(cam);
            HideWorld(cam);
            SuppressArrows();

            float want = NfWorld.Pack.Eye + GroundUnderPlayer();
            eyeSmooth = float.IsNaN(eyeSmooth) || Mathf.Abs(want - eyeSmooth) > 0.9f
                ? want
                : Mathf.Lerp(eyeSmooth, want, 1f - Mathf.Exp(-12f * dt));
            View.EyeHeight = eyeSmooth;
            View.EyePosition = NfEyeGuard.Resolve(View.Position);
            bool moving = (View.Position - lastEyePos).sqrMagnitude > 1e-6f;
            lastEyePos = View.Position;

            var frame = NfRenderer.Setup(View, NfWorld.Pack, moving);
            CollectFigures(frame);
            NfRenderer.Render(frame, figures);
            LastFrame = frame;
            NfWorld.Visible = true;
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] Tick failed: {e}");
            Deactivate();
        }
        finally { NfLight.EndFrame(); }
    }

    // ================================================================================
    // Ground
    // ================================================================================
    internal static float GroundForFigure(Vector2 p) =>
        NightfallRides.GroundOverride(p) ?? NfWorld.GroundAt(p.x, p.y) ?? (float.IsNaN(lastGround) ? 0f : lastGround);

    private static float GroundUnderPlayer()
    {
        var pos = View.Position;
        float? ride = NightfallRides.GroundOverride(pos);
        if (ride.HasValue) { lastGround = ride.Value; return ride.Value; }
        // no floor known under this point: a gap in the raster, not a drop
        float? m = NfWorld.GroundAt(pos.x, pos.y);
        if (m == null) return float.IsNaN(lastGround) ? 0f : lastGround;
        lastGround = m.Value;
        return m.Value;
    }

    // ================================================================================
    // Figures
    // ================================================================================
    private static void CollectFigures(in NfRenderer.Frame f)
    {
        figures.Clear();
        var me = PlayerControl.LocalPlayer;
        if (!me.Alive()) return;
        var v = f.View;
        var wolf = NightfallState.WolfFormActive() ? NightfallState.TheWerewolf() : null;
        byte? wolfId = wolf.Alive() ? wolf.PlayerId : (byte?)null;
        AvatarCapture.BeginFrame();

        foreach (var p in Engine.Everyone)
        {
            if (!p.Alive() || p.PlayerId == me.PlayerId) continue;
            var info = p.Info();
            if (!info.Alive() || info.Disconnected || info.IsDead) continue;
            // Hidden by an ability (Shade, Scout, Illusionist): hidden here too, or this is a wallhack.
            if (!IsVisible(p)) continue;
            Vector2 pos = p.TruePos();
            bool isWolf = wolfId.HasValue && p.PlayerId == wolfId.Value;
            float facing = TrackFacing(p, pos);
            float ground = GroundForFigure(pos);
            if (!PersonVisible(f, pos, ground, out var light, out float fogF)) continue;

            var shot = AvatarCapture.For(p, Vector2.Distance(pos, v.Position));
            bool left = ScreenLeft(p.PlayerId, facing, v.Heading);
            var bbd = new Billboard
            {
                Position = pos,
                Base = ground,
                IsPerson = true,
                Thermal = v.PredatorVision,
            };
            if (shot != null)
            {
                bbd.Texture = shot.Rt;
                bbd.Height = shot.H;
                bbd.Width = shot.W;
                bbd.FlipX = left != shot.FacesLeft;
                bbd.Tint = Color.white;
            }
            else
            {
                bbd.Texture = NfProc.Crew();
                bbd.Height = isWolf ? 1.15f : 0.78f;
                bbd.Width = bbd.Height * 0.66f;
                bbd.FlipX = left;
                bbd.Tint = isWolf ? new Color(0.35f, 0.25f, 0.2f) : ColorOf(p);
            }
            bbd.Tint = Shade(bbd.Tint, f, light, fogF, v.PredatorVision);
            figures.Add(bbd);

            // The beast's eyes, self-lit, only while it faces the viewer.
            if (isWolf && !v.PredatorVision)
            {
                var toViewer = v.Position - pos;
                var dir = new Vector2(Mathf.Cos(facing), Mathf.Sin(facing));
                if (Vector2.Dot(dir, toViewer.normalized) > 0.2f)
                {
                    float h = bbd.Height;
                    var ep = pos + toViewer.normalized * 0.05f;
                    figures.Add(new Billboard
                    {
                        Position = ep, Base = ground + h * 0.66f, Height = h * 0.12f, Width = h * 0.3f,
                        Texture = NfProc.Glow(), Tint = new Color(1f, 0.55f, 0.15f, 1f) * (1f - fogF * 0.6f), Glow = 1f,
                    });
                }
            }

            var petShot = AvatarCapture.ForPet(p, out var petPos, Vector2.Distance(pos, v.Position));
            if (petShot != null)
            {
                float pg = GroundForFigure(petPos);
                if (PersonVisible(f, petPos, pg, out var plight, out float pfog))
                    figures.Add(new Billboard
                    {
                        Position = PetBeside(pos, petPos, bbd.Width, petShot.W, left, v.Position), Base = pg, Height = petShot.H, Width = petShot.W,
                        Texture = petShot.Rt, FlipX = left != petShot.FacesLeft, IsPerson = true,
                        Thermal = v.PredatorVision,
                        Tint = Shade(Color.white, f, plight, pfog, v.PredatorVision),
                    });
            }
        }

        // Bodies: found in the dark by torch, like everybody else.
        try
        {
            if (Time.time - lastBodyScan >= BodyScanInterval)
            {
                lastBodyScan = Time.time;
                cachedBodies.Clear();
                foreach (var body in UnityEngine.Object.FindObjectsOfType<DeadBody>()) cachedBodies.Add(body);
            }
            foreach (var body in cachedBodies)
            {
                if (!body.Alive()) continue;
                Vector2 bp = body.TruePosition;
                float g = GroundForFigure(bp);
                if (!PersonVisible(f, bp, g, out var light, out float fogF)) continue;
                var shot = AvatarCapture.ForBody(body, Vector2.Distance(bp, v.Position));
                figures.Add(new Billboard
                {
                    Position = bp, Base = g,
                    Texture = shot != null ? shot.Rt : NfProc.Crew(),
                    Height = shot != null ? shot.H : 0.4f,
                    Width = shot != null ? shot.W : 0.7f,
                    IsPerson = true,
                    Tint = Shade(shot != null ? Color.white : new Color(0.6f, 0.2f, 0.2f), f, light, fogF, false),
                });
            }
        }
        catch { }

        CollectMarkers(me, f);
        WorldRelay.Collect(figures, f);
        NightfallFlares.Collect(figures, f);
        NightfallTorches.Collect(figures, f);

        // back to front
        var eye = new Vector2(f.Eye.x, f.Eye.z);
        figures.Sort((a, b) => (b.Position - eye).sqrMagnitude.CompareTo((a.Position - eye).sqrMagnitude));
    }

    /// Where the pet is drawn. The game keeps a pet about half a unit beside its owner, which from the
    /// top is plainly a second thing; as two upright pictures seen from the front the pet would sit
    /// inside its owner's picture. So it is moved sideways (across the line of sight) until the two
    /// pictures no longer overlap, to the side it is on, or behind the owner's facing when it is
    /// straight in line. Visibility was already decided at its true position.
    internal static Vector2 PetBeside(Vector2 owner, Vector2 pet, float ownerW, float petW, bool ownerFacesLeft, Vector2 eye)
    {
        var look = owner - eye;
        if (look.sqrMagnitude < 1e-6f) return pet;
        look.Normalize();
        var side = new Vector2(look.y, -look.x);            // screen right
        float lat = Vector2.Dot(pet - owner, side);
        float need = (ownerW + petW) * 0.5f * 0.92f;
        if (Mathf.Abs(lat) >= need) return pet;
        float sign = Mathf.Abs(lat) > 0.05f ? Mathf.Sign(lat) : (ownerFacesLeft ? 1f : -1f);
        return pet + side * (sign * need - lat);
    }

    /// The fairness rule. A person is shown when it is within the game's own sight radius, not behind
    /// a wall of the game, and lit enough (ambient, torch or lamp) to be seen. The werewolf's prey
    /// vision needs no light. Every input is deterministic, so every machine decides the same.
    internal static bool PersonVisible(in NfRenderer.Frame f, Vector2 pos, float ground, out Color light, out float fogF)
    {
        var v = f.View;
        light = Color.black;
        fogF = 1f;
        float dist = Vector2.Distance(pos, v.Position);
        if (dist > v.PersonRange) return false;
        if (NfLight.Blocked(v.Position, pos)) return false;
        fogF = NfLight.FogAt(dist, f.FogStart, f.FogEnd);
        if (v.PredatorVision) { light = Color.white; return true; }
        light = LightAt(f, new Vector3(pos.x, ground + 0.45f, pos.y));
        return NfLight.Lum(light) >= 0.10f || dist < 0.9f;
    }

    internal static Color LightAt(in NfRenderer.Frame f, Vector3 p)
    {
        var v = f.View;
        var c = f.Ambient;
        if (f.Torch)
        {
            float t = NfLight.TorchAt(p, f.TorchOrigin, f.TorchDir, f.Eye, v.FlashlightRange, v.FlashlightPower * v.Fade);
            c += new Color(1f, 0.92f, 0.8f) * t;
        }
        c += NfLight.LampsAt(NfWorld.Pack, p, v.Time, v.LightLevel);
        c += NightfallFlares.LightAt(p, Time.time);
        // the same soft saturation the picture applies (NfLight.Saturate), so a figure is as bright
        // as the wall behind it
        c = new Color(NfLight.Saturate(c.r), NfLight.Saturate(c.g), NfLight.Saturate(c.b), 1f);
        return c;
    }

    /// Light, grade and fog applied to a figure's colour.
    internal static Color Shade(Color baseTint, in NfRenderer.Frame f, Color light, float fogF, bool thermal)
    {
        if (thermal)
        {
            // heat: bright, warm, a little dimmer with distance
            var h = new Color(1.5f, 0.85f, 0.35f) * (1f - 0.5f * fogF);
            h.a = 1f;
            return h;
        }
        var c = new Color(baseTint.r * Mathf.Min(light.r, 1.6f) * f.Grade.r, baseTint.g * Mathf.Min(light.g, 1.6f) * f.Grade.g,
                          baseTint.b * Mathf.Min(light.b, 1.6f) * f.Grade.b, 1f);
        // the fog colour is dark at night, so fading the figure towards black is close to fogging it
        c = Color.Lerp(c, f.Fog, fogF);
        c.a = baseTint.a > 0f ? baseTint.a : 1f;
        return c;
    }

    /// The world-anchored replacements for the flat screen arrows, plus pins on the neighbour vents
    /// while in a vent, plus a ring over what the use button would use right now.
    private static void CollectMarkers(PlayerControl me, in NfRenderer.Frame f)
    {
        Vector2 myPos = me.TruePos();
        var tex = NfProc.Marker();
        foreach (var (target, color) in arrowMarkers)
        {
            var d = target - myPos;
            float dist = d.magnitude;
            if (dist < 0.7f) continue;
            float md = Mathf.Min(dist, 2.4f);
            var pos = myPos + d * (md / dist);
            figures.Add(new Billboard
            {
                Position = pos, Base = GroundForFigure(pos) + 0.9f, Height = 0.36f, Width = 0.18f,
                Texture = tex, Tint = color, Glow = 1f, AlwaysOnTop = true,
            });
        }
        try
        {
            var u = me.closest;
            if (u != null)
            {
                var mb = u.TryCast<MonoBehaviour>();
                if (mb.Alive())
                {
                    var up = (Vector2)mb.Pos();
                    if (Vector2.Distance(up, myPos) < 3f && !NfLight.Blocked(myPos, up))
                        figures.Add(new Billboard
                        {
                            Position = up, Base = GroundForFigure(up) + 1.15f, Height = 0.22f, Width = 0.11f,
                            Texture = tex, Tint = new Color(1f, 0.9f, 0.35f, 0.9f), Glow = 1f,
                        });
                }
            }
        }
        catch { }
        try
        {
            if (me.inVent && Vent.currentVent.Alive())
            {
                var cur = Vent.currentVent;
                foreach (var nb in new[] { cur.Left, cur.Right, cur.Center })
                {
                    if (!nb.Alive()) continue;
                    var vp = (Vector2)nb.Pos();
                    figures.Add(new Billboard
                    {
                        Position = vp, Base = GroundForFigure(vp) + 0.25f, Height = 0.3f, Width = 0.15f,
                        Texture = tex, Tint = new Color(0.45f, 0.9f, 1f, 1f), Glow = 1f, AlwaysOnTop = true,
                    });
                }
            }
        }
        catch { }
    }

    internal static bool IsVisible(PlayerControl p)
    {
        try
        {
            var body = p.cosmetics?.currentBodySprite?.BodySprite;
            if (!body.Alive()) return true;
            if (!body.IsEnabled()) return false;
            return body.Tint().a > 0.15f;
        }
        catch { return true; }
    }

    /// The facing tracked for a player (radians), NaN when none yet.
    internal static float FacingOf(byte id) => facings.TryGetValue(id, out float fc) ? fc : float.NaN;

    /// How far a player has to get from the last point before the heading changes. A remote player who
    /// stops is pulled back a few centimetres by the network correction; read frame by frame that is a
    /// walk in the opposite direction and turns the figure (and its torch) round.
    private const float TurnStep = 0.12f;

    /// Among Us stores no heading, only a flip: the direction is integrated from movement and held
    /// when a player stops.
    private static float TrackFacing(PlayerControl p, Vector2 pos)
    {
        byte id = p.PlayerId;
        float facing = facings.TryGetValue(id, out float fc) ? fc : 0f;
        if (lastPos.TryGetValue(id, out var from))
        {
            var delta = pos - from;
            if (delta.sqrMagnitude > TurnStep * TurnStep)
            {
                turnTo[id] = Mathf.Atan2(delta.y, delta.x);
                lastPos[id] = pos;
            }
            if (turnTo.TryGetValue(id, out float target))
            {
                float diff = NfMath.WrapAngle(target - facing);
                facing = NfMath.WrapAngle(facing + diff * Mathf.Clamp01(Time.deltaTime * 14f));
                facings[id] = facing;
            }
        }
        else
        {
            try { facing = p.cosmetics.currentBodySprite.BodySprite.FlipX() ? NfMath.Pi : 0f; } catch { }
            facings[id] = facing;
            lastPos[id] = pos;
        }
        return facing;
    }

    /// Does the figure look to the left on screen? Side-on pictures are all the game has; a figure
    /// walking straight towards or away keeps the side it showed last.
    private static bool ScreenLeft(byte id, float facing, float heading)
    {
        var right = new Vector2(Mathf.Sin(heading), -Mathf.Cos(heading));
        float d = Vector2.Dot(new Vector2(Mathf.Cos(facing), Mathf.Sin(facing)), right);
        bool prev = lastScreenLeft.TryGetValue(id, out var l) && l;
        bool now = Mathf.Abs(d) < 0.2f ? prev : d < 0f;
        lastScreenLeft[id] = now;
        return now;
    }

    private static readonly int BodyColorId = Shader.PropertyToID("_BodyColor");

    internal static Color ColorOf(PlayerControl p)
    {
        try
        {
            var mat = p.cosmetics?.currentBodySprite?.BodySprite?.material;
            if (mat.Alive() && mat.HasProperty(BodyColorId))
            {
                Color mc = mat.GetColor(BodyColorId);
                if (mc.a > 0.01f) return new Color(mc.r, mc.g, mc.b, 1f);
            }
        }
        catch { }
        try
        {
            int id = (p.CurrentOutfit ?? p.Info().DefaultOutfit).ColorId;
            var arr = Palette.PlayerColors;
            if (id >= 0 && id < arr.Length) { var c = arr[id]; return new Color(c.r, c.g, c.b, 1f); }
        }
        catch { }
        return new Color(0.7f, 0.7f, 0.7f, 1f);
    }
}
