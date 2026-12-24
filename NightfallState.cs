// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NightfallState - when the world flips, and who it flips for.
 *
 * READING UNKNOWN'S COLLECTION WITHOUT DEPENDING ON IT
 * ----------------------------------------------------
 * The trigger is the Werewolf's transformation, which lives in another mod. Nightfall reads it by
 * REFLECTION rather than by an assembly reference, for three reasons: the mod still loads and does
 * nothing sensible (instead of crashing) if Unknown's Collection is absent or older, it survives UC
 * being rebuilt without Nightfall being rebuilt, and it keeps the dependency one-directional - UC
 * knows nothing about Nightfall and never has to.
 *
 * The state is POLLED once per frame rather than hooked. `Werewolf.wolfForm` is a public static
 * that UC sets identically on every client, but it falls back to false through four separate paths
 * (voluntary revert, meeting or death, silver wound, round reset), and the method that does it is
 * private. One bool compare per frame catches all four; a hook would have to catch each one.
 *
 * WHO GETS IT
 * -----------
 * Every living player, the werewolf included - it gets the beast's own view instead of a torch.
 * Ghosts keep the top-down overview, because a ghost's whole remaining game is finishing tasks and
 * watching, and neither survives being put inside a corridor.
 *
 * FAIRNESS
 * --------
 * The effect is client-side and cannot be forced on anyone: a player without the mod simply keeps
 * the normal view, and with it a real advantage. So the feature gates on a handshake - every client
 * announces itself, and the view only arms when the whole lobby has answered - with a host switch
 * to turn the requirement off for testing. The host is told in chat (once per round, only when the
 * view would be wanted: "Always", or a Werewolf in the round) who is missing, and once per map when
 * the map has no described world (2026-10-04; it used to be a log line only).
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Hazel;
using UnityEngine;

namespace Nightfall;

public static class NightfallState
{
    // ================================================================================
    // Reflected access to Unknown's Collection
    // ================================================================================
    private static bool ucProbed;
    private static AccessTools.FieldRef<bool> active, wolfForm, howlNight;
    private static AccessTools.FieldRef<PlayerControl> werewolf;
    private static Type ucWerewolf;

    public static bool UcPresent => ucWerewolf != null;

    private static void ProbeUc()
    {
        if (ucProbed) return;
        ucProbed = true;
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!asm.GetName().Name.Equals("UnknownsCollection", StringComparison.OrdinalIgnoreCase))
                    continue;
                ucWerewolf = asm.GetType("UnknownsCollection.Werewolf");
                break;
            }
            if (ucWerewolf == null)
            {
                NightfallPlugin.Logger?.LogWarning(
                    "[Nightfall] Unknown's Collection not found - the werewolf trigger is inert. "
                    + "The manual key still works.");
                return;
            }
            const BindingFlags f = BindingFlags.Public | BindingFlags.Static;
            active = Peek.Static<bool>(ucWerewolf.GetField("active", f));
            wolfForm = Peek.Static<bool>(ucWerewolf.GetField("wolfForm", f));
            werewolf = Peek.Static<PlayerControl>(ucWerewolf.GetField("werewolf", f));
            howlNight = Peek.Static<bool>(ucWerewolf.GetField("howlNight", f));

            NightfallPlugin.Logger?.LogInfo(
                $"[Nightfall] Unknown's Collection found. Werewolf hooks: "
                + $"active={active != null}, wolfForm={wolfForm != null}, werewolf={werewolf != null}");
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] UC probe failed: {e}");
        }
    }

    /// True during UC's NIGHT: the transformed wolf, or the howl night in which he stays human but
    /// the crew is on torches all the same (User 2026-10-04: the howl night did not start the view).
    /// The trigger asks this; the beast's own picture (claws, predator vision, the wolf billboard)
    /// keeps asking WolfFormActive, because in the howl night there is no beast to show.
    public static bool NightActive()
    {
        if (WolfFormActive()) return true;
        try { return active != null && howlNight != null && active() && howlNight(); }
        catch { return false; }
    }

    /// True while UC's werewolf is transformed.
    public static bool WolfFormActive()
    {
        ProbeUc();
        try
        {
            return active != null && wolfForm != null && active() && wolfForm();
        }
        catch { return false; }
    }

    /// Would the first-person view be used this round at all? "Always", or a Werewolf in play.
    internal static bool ViewWantedThisRound()
    {
        try { return NightfallOptions.Current == NightfallOptions.Mode.Always || WerewolfInRound(); }
        catch { return false; }
    }

    /// One line in the HOST's own chat (nobody else sees it).
    internal static void HostChat(string text)
    {
        try
        {
            if (!AmongUsClient.Instance.Alive() || !AmongUsClient.Instance.AmHost) return;
            var hud = HudManager.Instance;
            if (!hud.Alive() || !hud.Chat.Alive() || !PlayerControl.LocalPlayer.Alive()) return;
            hud.Chat.AddChat(PlayerControl.LocalPlayer, text);
        }
        catch { }
    }

    /// True while UC has a werewolf in this round (transformed or not).
    public static bool WerewolfInRound()
    {
        ProbeUc();
        try { return active != null && active(); }
        catch { return false; }
    }

    public static PlayerControl TheWerewolf()
    {
        ProbeUc();
        try { return werewolf != null ? werewolf() : null; }
        catch { return null; }
    }

    public static bool LocalIsWerewolf()
    {
        var w = TheWerewolf();
        var me = PlayerControl.LocalPlayer;
        return w.Alive() && me.Alive() && w.PlayerId == me.PlayerId;
    }

    // ================================================================================
    // Arming
    // ================================================================================
    /// Manual override, toggled with the debug key. Lets the view be looked at without staging a
    /// whole werewolf endgame, which is the difference between testing this feature ten times an
    /// hour and twice a night.
    public static bool ManualOverride;

    private static bool wasOn;
    private static float transitionStart = -1f;

    /// How long the world takes to tip over. The view fades in from black rather than cutting, so
    /// the change reads as something happening to the player rather than a rendering glitch.
    private const float TransitionSeconds = 0.9f;

    /// Set the moment the round is decided and cleared when a new map is built. See the note in
    /// ShouldBeOn.
    private static bool roundOver;

    /*
     * WHICH MAPS THIS FEATURE EXISTS ON: the ones with a map package (.nf2) that every player has,
     * the same file for everyone (the handshake carries the start of its SHA-256). Without a package
     * the view stays off; there is no second, worse way of drawing a map.
     */
    private static string lastLoggedMap = "";

    /// The answers behind ShouldBeOn that walk the lobby (does everyone have the mod and this map's
    /// package): they change when a handshake arrives or a player leaves, so four times a second is as
    /// good as every frame. Recheck() asks again at once.
    private const float LobbyCheckSeconds = 0.25f;
    private static float nextMapCheck, nextModCheck;
    private static bool mapOk, modOk;
    internal static void Recheck() => nextMapCheck = nextModCheck = 0f;

    private static bool MapOk()
    {
        float now = Time.unscaledTime;
        if (now >= nextMapCheck) { nextMapCheck = now + LobbyCheckSeconds; mapOk = MapIsDescribed(); }
        return mapOk;
    }

    private static bool ModOk()
    {
        float now = Time.unscaledTime;
        if (now >= nextModCheck) { nextModCheck = now + LobbyCheckSeconds; modOk = NightfallHandshake.EveryoneHasMod(); }
        return modOk;
    }

    public static bool MapIsDescribed()
    {
        try
        {
            string key = NfWorld.PackKeyForCurrentMap();
            bool ok = key != null && NightfallHandshake.EveryoneHasWorld(NfWorld.PackIdentity());
            string shown = key ?? (ShipStatus.Instance.Alive() ? ShipStatus.Instance.name : "?");
            if (!ok && lastLoggedMap != shown && NightfallHandshake.Settled)
            {
                lastLoggedMap = shown;
                NightfallPlugin.Logger?.LogInfo(
                    $"[Nightfall] '{shown}' has no map package that everyone shares - the first-person view stays off on this map "
                    + $"(packages are read from {Nf2Package.Folder}).");
                if (ViewWantedThisRound())
                    HostChat("Nightfall: this map has no first-person world for everyone - the view stays off here.");
            }
            return ok;
        }
        catch { return false; }
    }

    public static bool ShouldBeOn()
    {
        var me = PlayerControl.LocalPlayer;
        var info = me.Alive() ? me.Info() : null;
        if (!info.Alive() || info.Disconnected) return false;
        if (info.IsDead) return false;                       // ghosts keep the overview
        if (!ShipStatus.Instance.Alive()) return false;

        // Meetings, the vote and the exile screen. The head must not follow a cursor that is
        // voting, and the discussion is not a place anybody needs a corridor.
        if (MeetingHud.Instance.Alive() || ExileController.Instance.Alive()) return false;

        /*
         * THE ROUND IS OVER. Between the winning condition firing and the scene actually changing
         * there is a window of a second or two in which ShipStatus still exists, nobody is dead
         * yet as far as PlayerControl is concerned, and the game is drawing its end screen - so
         * every guard above still says yes and the first-person view would keep rendering
         * underneath the results. Two independent signals, because they arrive at different
         * moments: the flag from the OnGameEnd patch, and the client's own game state, which
         * leaves `Started` the instant the round is decided.
         */
        if (roundOver) return false;
        try
        {
            var client = AmongUsClient.Instance;
            if (client.Alive() && client.GameState != InnerNet.InnerNetClient.GameStates.Started
                && !((NightfallDiag.Active || NfExtrasDiag.Active) && client.GameState == InnerNet.InnerNetClient.GameStates.Joined))
                return false;   // the autotest runs in freeplay, which stays "Joined"
        }
        catch { }

        // Before the manual override on purpose: on a map with no described world there is nothing
        // worth forcing on, not even for a test.
        if (!MapOk()) return false;

        if (ManualOverride) return true;
        if (NightfallPlugin.Enabled != null && !NightfallPlugin.Enabled.Value) return false;

        var mode = NightfallOptions.Current;
        if (mode == NightfallOptions.Mode.Never) return false;
        if (!ModOk()) return false;

        /*
         * WHERE "ALWAYS" STARTS, and why it is not "at round start".
         *
         * The world model is built in PollMapChange the moment ShipStatus.Instance appears, which is
         * the map loading - well before roles are dealt - so the geometry is never the limit. The
         * limits are the two moments in which the player is not playing:
         *
         *   THE LOBBY has no ShipStatus at all (it has LobbyBehaviour), so the guard above already
         *   keeps the view off there. That is right: the lobby is a room with no collision geometry
         *   and no map, and a first-person view of it would be a first-person view of nothing.
         *
         *   THE INTRO CUTSCENE is a full-screen HUD overlay, so it would draw over the picture and
         *   the picture would be paid for anyway. It also runs while the player cannot move, which
         *   is the worst possible first impression of a view whose whole point is walking. So the
         *   view waits for it.
         *
         * Meetings and exiles are handled above, unchanged, and for the same reason as before: the
         * head must not follow a cursor that is voting.
         */
        if (mode == NightfallOptions.Mode.Always)
        {
            try { if (IntroCutscene.Instance.Alive()) return false; } catch { }
            return true;
        }

        return NightActive();
    }

    // Activate() can fail quietly (no geometry yet, a missing camera). wasOn used to latch true
    // anyway, so the view never came up for the rest of the round (audit 2026-10-04): now it only
    // latches on success, and a failure is retried with a backoff.
    private static float nextActivateTry;
    private static int activateFailures;
    private const int MaxActivateTries = 5;

    /*
     * PREBUILD. The 3D world takes 0.4 to 2 s to build on the main thread. Built lazily it froze the
     * game exactly at the transformation (WerewolfOnly) or the first frame after the intro (Always).
     * Built here instead, at a moment nobody is moving: during the intro cutscene in "Always", and in
     * "Werewolf Only" as soon as UC reports a werewolf in this round (that is set when the intro
     * ends; the wolf needs a charged blackout before he can turn, so there is time). Rounds without
     * a werewolf never pay for the world, which matters on a 32-bit process.
     */
    private static float nextPrebuildCheck;
    private static void PrebuildTick()
    {
        if (Time.time < nextPrebuildCheck) return;
        nextPrebuildCheck = Time.time + 0.5f;
        if (NightfallView.HasScene) return;
        try
        {
            if (!ShipStatus.Instance.Alive() || !MapIsDescribed()) return;
            if (NightfallPlugin.Enabled != null && !NightfallPlugin.Enabled.Value) return;
            var mode = NightfallOptions.Current;
            if (ManualOverride) { NightfallView.Prebuild(); return; }
            if (mode == NightfallOptions.Mode.Never || !NightfallHandshake.EveryoneHasMod()) return;
            bool need = mode == NightfallOptions.Mode.Always
                ? IntroCutscene.Instance.Alive() || !AmongUsClient.Instance.Alive()
                  || AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started
                : WerewolfInRound();
            if (need) NightfallView.Prebuild();
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] prebuild check failed: {e.Message}"); }
    }

    public static void Tick()
    {
        PrebuildTick();
        bool want = ShouldBeOn();

        if (want && !wasOn && !NightfallView.HasScene)
        {
            // the package is still being read: not a failure, just not yet
            NightfallView.Prebuild();
        }
        else if (want && !wasOn)
        {
            if (activateFailures < MaxActivateTries && Time.time >= nextActivateTry)
            {
                transitionStart = Time.time;
                NightfallControls.Reset();
                NightfallView.Activate();
                if (NightfallView.IsActive) { wasOn = true; activateFailures = 0; }
                else
                {
                    activateFailures++;
                    nextActivateTry = Time.time + 2f;
                    NightfallPlugin.Logger?.LogWarning(activateFailures < MaxActivateTries
                        ? $"[Nightfall] view did not come up (try {activateFailures}), retrying in 2 s."
                        : "[Nightfall] view did not come up after 5 tries - staying in the top-down view this round.");
                }
            }
        }
        else if (!want && wasOn)
        {
            NightfallView.Deactivate();
            transitionStart = -1f;
            wasOn = false;
        }
        if (!want) { activateFailures = 0; nextActivateTry = 0f; }

        if (!NightfallView.IsActive) { NfRenderer.IdleTick(); return; }

        NightfallControls.Tick();
        BuildView();
        NightfallView.Tick();
    }

    /// Assembles the parameters for this frame's picture.
    private static void BuildView()
    {
        var me = PlayerControl.LocalPlayer;
        if (!me.Alive()) return;

        var v = ViewParams.Default;
        v.Position = me.TruePos();
        v.Heading = NightfallControls.Heading;
        v.Pitch = NightfallControls.Pitch;
        v.FlashlightDir = NightfallControls.TorchDir;
        v.Time = Time.time;

        // The setting is horizontal; the projection wants the vertical angle.
        {
            float hFov = Mathf.Clamp(NightfallPlugin.FieldOfView?.Value ?? 105f, 60f, 110f) * Mathf.Deg2Rad;
            int height = Screen.height;
            float aspect = height > 0 ? Screen.width / (float)height : 16f / 9f;
            if (aspect < 1f) aspect = 1f;
            v.Fov = 2f * MathF.Atan(MathF.Tan(hFov * 0.5f) / aspect);
        }
        // The screen matches the FORM, not the role: an untransformed werewolf in "Always" carries a
        // torch like everybody else.
        v.PredatorVision = LocalIsWerewolf() && WolfFormActive();
        v.HandColor = NightfallView.ColorOf(me);

        // HOW FAR YOU CAN SEE IS THE GAME'S DECISION. Among Us computes a light radius per player each
        // frame (Unknown's Collection shrinks it hard in the wolf's night, a lights sabotage shrinks
        // it too); torch, fog and people are derived from it, the config only scales the torch.
        float radius = 5f, maxRadius = 5f;
        try
        {
            var ship = ShipStatus.Instance;
            if (ship.Alive() && me.Info().Alive())
            {
                radius = ship.CalculateLightRadius(me.Info());
                maxRadius = ship.MaxLightRadius;
            }
        }
        catch { }
        radius = Mathf.Clamp(radius, 0.6f, 12f);
        if (NfExtrasDiag.Active && NfExtrasDiag.RadiusOverride > 0f) radius = NfExtrasDiag.RadiusOverride;
        float scale = Mathf.Clamp(NightfallPlugin.TorchRange?.Value ?? 13f, 4f, 30f) / 13f;
        v.FlashlightRange = Mathf.Max(2f, radius * 1.55f * scale);
        v.ViewDistance = Mathf.Clamp(radius * 2.6f * scale, 4f, 40f);
        // People: no further than the top-down view would show them, whatever TorchRange says.
        v.PersonRange = radius * 1.1f;
        // Boosted vision (impostor, vision options, a Lighter mid-ability) is a stronger lamp, not only
        // a longer one; floored at 1 and capped so it never becomes a floodlight.
        float visionBoost = maxRadius > 0.01f ? radius / maxRadius : 1f;
        v.FlashlightPower = Mathf.Clamp(visionBoost, 1f, 2.2f);

        // Are the lights of the map on? The electrical system's level, and night in the wolf's hunt.
        v.LightLevel = LightLevel();
        if (NightfallDiag.Active && NightfallDiag.LightOverride >= 0f) v.LightLevel = NightfallDiag.LightOverride;
        if (NightfallDiag.Active && NightfallDiag.PredatorOverride) v.PredatorVision = true;
        if (NfExtrasDiag.Active && NfExtrasDiag.LightOverride >= 0f) v.LightLevel = NfExtrasDiag.LightOverride;

        // The torch is fumbled on over the first moment, then settles.
        if (transitionStart > 0f)
        {
            float t = NfMath.Clamp01((Time.time - transitionStart) / TransitionSeconds);
            v.Fade = t * t;
        }

        NightfallView.View = v;
    }

    /// 1 with the map's lights on, 0 at night (the wolf's hunt, the howl night) or with the lights
    /// sabotaged to nothing.
    private static SwitchSystem lights;
    private static IntPtr lightsOf;

    private static float LightLevel()
    {
        if (NightActive()) return 0f;
        try
        {
            var ship = ShipStatus.Instance;
            if (ship.Alive())
            {
                if (ship.Pointer != lightsOf)
                {
                    lights = ship.Systems != null && ship.Systems.ContainsKey(SystemTypes.Electrical)
                        ? ship.Systems[SystemTypes.Electrical].TryCast<SwitchSystem>() : null;
                    // not there yet: ask again next frame
                    if (lights != null) lightsOf = ship.Pointer;
                }
                if (lights != null) return NfMath.Clamp01(lights.Level);
            }
        }
        catch { }
        return 1f;
    }

    // ================================================================================
    // Round lifecycle
    // ================================================================================
    /// Rebuilds the world when a new map appears.
    ///
    /// NOT a Harmony patch on ShipStatus.Begin any more. That is a small Il2Cpp method, and this
    /// project has already lost a day to the fact that the Il2Cpp linker deduplicates identical
    /// method bodies: a detour on a tiny method silently patches every other method with the same
    /// machine code, and the recorded case took out the whole process's HTTP stack. The rule from
    /// that incident is to poll state instead of detouring, which is exactly what this does, from
    /// the per-frame driver the mod already owns.
    private static int lastShipId;
    private static IntPtr lastShipPtr;
    private static float nextShipIdCheck;

    public static void PollMapChange()
    {
        try
        {
            var ship = ShipStatus.Instance;
            // The instance id (a boxed call) settles it; the pointer only saves asking every frame.
            IntPtr ptr = Native.Ptr(ship);
            if (ptr == lastShipPtr && Time.unscaledTime < nextShipIdCheck) return;
            lastShipPtr = ptr;
            nextShipIdCheck = Time.unscaledTime + 0.25f;
            int id = ptr != IntPtr.Zero ? ship.GetInstanceID() : 0;
            if (id == lastShipId) return;
            lastShipId = id;
            lights = null;
            lightsOf = IntPtr.Zero;
            Recheck();

            NightfallView.Reset();
            ManualOverride = false;
            wasOn = false;
            activateFailures = 0;
            nextActivateTry = 0f;
            roundOver = false;          // a new map is a new round
            if (!ship.Alive()) return;
            string key = NfWorld.PackKeyForCurrentMap();
            NightfallPlugin.Logger?.LogInfo(key != null && Nf2Package.PathFor(key) != null
                ? $"[Nightfall] map '{ship.name}' uses package '{key}'."
                : $"[Nightfall] map '{ship.name}' has no package{(key != null ? $" ('{key}.nf2' not in {Nf2Package.Folder})" : "")}.");
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] Map change handling failed: {e}");
        }
    }

    /// The same belt-and-braces rule the rest of this mod family adopted after state leaked between
    /// lobbies: clear on join, not only on round end.
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    internal static class JoinPatch
    {
        public static void Postfix()
        {
            NightfallView.Reset();
            NightfallControls.Reset();
            ManualOverride = false;
            wasOn = false;
            roundOver = false;
            lights = null;
            lightsOf = IntPtr.Zero;
            NightfallHandshake.Reset();
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
    internal static class PlayerLeftPatch
    {
        public static void Postfix([HarmonyArgument(0)] InnerNet.ClientData data)
        {
            try
            {
                var pc = data?.Character;
                if (pc.Alive()) NightfallHandshake.Forget(pc.PlayerId);
            }
            catch { }
        }
    }

    /// The round is decided. Reset is not enough on its own: the driver keeps running while the end
    /// screen is up, so the view has to be told to stay down as well - hence the flag, which lives
    /// until the next map is built.
    ///
    /// A PREFIX, AND FIRST, BECAUSE OF WHO ELSE IS ON THIS METHOD.
    ///
    /// This was a postfix until 2026-08-30, and on that day the client died at a round end: an
    /// access violation inside the .NET runtime with System.Text.Json and the JIT on the stack,
    /// at 971 MB private in a 32-bit process. The serialiser was the Tracker Export plugin's own
    /// OnGameEnd POSTFIX, writing the round out - and two postfixes from two mods have no defined
    /// order between them, so it ran with this world still in memory: 40 996 triangles, 39 MB of
    /// meshes and 65 MB of textures that nobody needs once the round is over. The last round end
    /// that exported successfully sat at 895 MB with a world a third that size.
    ///
    /// A prefix runs before the original method and therefore before every postfix, whoever wrote
    /// it. So the world is gone by the time anyone serialises anything. It returns void on
    /// purpose: HarmonyX runs all prefixes anyway, and this one must never skip OnGameEnd itself.
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
    internal static class GameEndPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix()
        {
            roundOver = true;
            NightfallView.Reset();
            ManualOverride = false;
            wasOn = false;
        }
    }
}

/// <summary>
/// Who in this lobby can actually see the first-person view.
///
/// Modelled on Unknown's Collection's own version handshake: every client announces itself once
/// per round, the host counts the answers, and the feature only arms when nobody is missing. The
/// difference from a cosmetic mod is that here it is a fairness question - a player without the
/// mod keeps the top-down overview during the hunt, which is a real advantage.
/// </summary>
public static class NightfallHandshake
{
    /// Own channel (callId). TOR stays below 200, Unknown's Collection owns 230, Useful TOR Stuff
    /// 240, Unknown's Atlas 236/237; ID-Registry.md is the authority for what else is taken.
    public const byte CallId = 231;

    private static readonly HashSet<byte> respondents = new();
    private static float lastAnnounce;
    private static float firstAnnounce = -1f;
    private static bool warned;

    /// True once every client had a full announce cycle this round (first announce plus one more).
    public static bool Settled => firstAnnounce >= 0f && Time.time - firstAnnounce >= 6f;

    public static void Reset()
    {
        respondents.Clear();
        worlds.Clear();
        lastAnnounce = 0f;
        firstAnnounce = -1f;
        warned = false;
        NightfallState.Recheck();
    }

    public static void Announce()
    {
        try
        {
            var me = PlayerControl.LocalPlayer;
            if (!me.Alive() || !AmongUsClient.Instance.Alive()) return;
            // A player who switched the view off keeps the top-down overview: he counts as one
            // without the mod, and the view stays off for everyone (audit 2026-10-04).
            if (NightfallPlugin.Enabled != null && !NightfallPlugin.Enabled.Value) return;
            var w = AmongUsClient.Instance.StartRpcImmediately(
                me.NetId, CallId, SendOption.Reliable, -1);
            w.Write(me.PlayerId);
            // Which model package this player has ready for the map being played (empty = none).
            // Older builds stop reading after the id, so the extra string costs them nothing.
            string ready = MyWorld();
            w.Write(ready);
            AmongUsClient.Instance.FinishRpcImmediately(w);
            respondents.Add(me.PlayerId);
            worlds[me.PlayerId] = ready;
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] Announce failed: {e}");
        }
    }

    public static void Receive(byte playerId, string world)
    {
        respondents.Add(playerId);
        worlds[playerId] = world ?? "";
        NightfallState.Recheck();
    }

    /// A player who leaves takes his entry with him: PlayerIds are reused in a lobby, and a newcomer
    /// without the mod who inherited the id counted as having it (reviews 2026-10-02).
    public static void Forget(byte playerId)
    {
        respondents.Remove(playerId);
        worlds.Remove(playerId);
        NightfallState.Recheck();
    }

    /// Package identity per player for the current map. The view only comes up when EVERYONE has
    /// the same package: whoever lacked it would keep the top-down overview.
    private static readonly Dictionary<byte, string> worlds = new();

    /// "key:sha" of the package this player has for the current map, or empty.
    internal static string MyWorld()
    {
        try { return NightfallPlugin.Enabled?.Value == false ? "" : NfWorld.PackIdentity(); }
        catch { return ""; }
    }

    public static bool EveryoneHasWorld(string key)
    {
        if (string.IsNullOrEmpty(key) || MyWorld() != key) return false;
        if (NightfallPlugin.RequireEveryone != null && !NightfallPlugin.RequireEveryone.Value) return true;
        try
        {
            int alive = 0;
            foreach (var p in Engine.Everyone)
            {
                if (!p.Alive() || !p.Info().Alive() || p.Info().Disconnected) continue;
                alive++;
                if (!worlds.TryGetValue(p.PlayerId, out var w) || w != key) return false;
            }
            return alive > 0;
        }
        catch { return false; }
    }

    public static bool EveryoneHasMod()
    {
        if (NightfallPlugin.RequireEveryone != null && !NightfallPlugin.RequireEveryone.Value) return true;
        try
        {
            int alive = 0;
            foreach (var p in Engine.Everyone)
            {
                if (!p.Alive() || !p.Info().Alive() || p.Info().Disconnected) continue;
                alive++;
                if (!respondents.Contains(p.PlayerId)) return false;
            }
            return alive > 0;
        }
        catch { return false; }
    }

    /// Re-announces periodically (cheap, idempotent) so a late joiner is picked up, and tells the
    /// host once who is missing.
    public static void Tick()
    {
        try
        {
            if (!PlayerControl.LocalPlayer.Alive() || !ShipStatus.Instance.Alive()) return;
            if (Time.time - lastAnnounce > 5f)
            {
                lastAnnounce = Time.time;
                if (firstAnnounce < 0f) firstAnnounce = Time.time;
                Announce();
            }

            if (warned || Time.time - lastAnnounce > 1f) return;      // only just after an announce round
            if (!AmongUsClient.Instance.Alive() || !AmongUsClient.Instance.AmHost) return;
            if (NightfallPlugin.RequireEveryone == null || !NightfallPlugin.RequireEveryone.Value) return;
            // Not in the round's first announce round: the clients' own announces are still on the way then,
            // and the host warned about everyone although the view came on for all of them seconds later
            // (multi-client test 2026-11-12). From the second round on every client had a full cycle to answer.
            if (firstAnnounce < 0f || Time.time - firstAnnounce < 4f) return;

            var missing = new List<string>();
            foreach (var p in Engine.Everyone)
            {
                if (!p.Alive() || !p.Info().Alive() || p.Info().Disconnected) continue;
                if (!respondents.Contains(p.PlayerId)) missing.Add(p.Info().PlayerName);
            }
            if (missing.Count == 0) return;
            if (!NightfallState.ViewWantedThisRound()) return;

            warned = true;
            NightfallPlugin.Logger?.LogWarning(
                $"[Nightfall] Not everyone has the mod - first person stays off. Missing: "
                + string.Join(", ", missing));
            NightfallState.HostChat($"Nightfall: the first-person view stays off this round - not active for {string.Join(", ", missing)}.");
        }
        catch { }
    }
}

/// Receives the handshake. A separate patch class because it hooks the game's RPC funnel rather
/// than anything of ours.
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
internal static class NightfallRpcPatch
{
    // The announcing player is taken from __instance (the PlayerControl the RPC was routed to),
    // NOT from the payload byte: a client that writes someone else's id into the payload would
    // otherwise register that player as "has the mod" and open the fairness gate for a lobby that
    // does not actually have it. The payload byte is still written by Announce() for wire
    // compatibility with older builds; it is consumed but never trusted here.
    public static void Prefix(PlayerControl __instance, [HarmonyArgument(0)] byte callId,
                               [HarmonyArgument(1)] MessageReader reader)
    {
        try
        {
            if (callId != NightfallHandshake.CallId || !__instance.Alive()) return;
            string world = "";
            int position = reader.Position;
            // A flare (NightfallFlares): marked by a first byte that is never a player id.
            if (reader.BytesRemaining > 0 && reader.ReadByte() == NightfallFlares.Marker)
            {
                try { NightfallFlares.Receive(__instance, reader); }
                catch { }
                finally { reader.Position = position; }
                return;
            }
            reader.Position = position;
            try
            {
                // The game has already consumed NetId and CallId. Read from the current payload
                // position before other handlers run, and leave their reader unchanged.
                reader.ReadByte();
                if (reader.BytesRemaining > 0) world = reader.ReadString();
            }
            catch { world = ""; }
            finally { reader.Position = position; }
            NightfallHandshake.Receive(__instance.PlayerId, world);
        }
        catch { }
    }
}
