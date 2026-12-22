// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NightfallFlares: a flare to throw into the dark.
 *
 * While the first-person view is up, the middle mouse button (config Flares/Key) throws a flare a
 * few steps ahead, stopped by the first wall. It burns for 30 seconds, sputters at the end and lights
 * the floor and walls around it for EVERYONE: the position travels over the mod's own channel
 * (CallId 231, marked by a leading 0xFE so it can never be read as a handshake), every client adds
 * the same light at the same spot.
 *
 * Fairness: the flare's light is part of NightfallView.LightAt, the rule that decides who can be seen.
 * A player standing next to a burning flare is visible to everybody who has a free line to him and is
 * within the game's own sight radius, exactly as next to a lamp of the map. The beast's predator
 * vision ignores light anyway, so flares help the crew find each other and the wolf, not the wolf.
 *
 * How many flares a player gets per round is a host option (1701, Off / 1 / 2 / 3, default Off).
 * The transformed wolf cannot throw.
 */

using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Hazel;
using TMPro;
using UnityEngine;

namespace Nightfall;

internal static class NightfallFlares
{
    public static readonly NfExtraOption Option = new(1701, "Nightfall: Flares Per Player", new[] { "Off", "1", "2", "3" });
    public static ConfigEntry<KeyCode> Key { get; private set; }

    public const byte Marker = 0xFE;       // first payload byte on channel 231: not a player id
    private const byte SubThrow = 1;
    public const float BurnSeconds = 30f, Radius = 4.2f, Strength = 1.35f;
    private const float ThrowReach = 2.6f;
    private static readonly Color FlareColor = new(1f, 0.42f, 0.28f);

    internal sealed class Flare
    {
        public Vector2 Pos;
        public float Lit;          // Time.time when it landed on this client
        public byte Owner;
        public NfLamp Lamp;        // the light volume in the picture
        public float Seed;
    }

    public static readonly List<Flare> Active = new();
    private static int used;
    private static TextMeshPro hud;

    public static void Bind(ConfigFile cfg)
    {
        Key = cfg.Bind("Flares", "Key", KeyCode.Mouse2,
            "Key that throws a flare in the first-person view (when the host allows flares).");
    }

    public static int PerRound => Option.Selection;           // index == count (Off = 0)
    public static int Left => Mathf.Max(0, PerRound - used);

    public static void Reset()
    {
        Active.Clear();
        used = 0;
        HideHud();
    }

    // ------------------------------------------------------------------ per frame
    public static void Tick()
    {
        try
        {
            Option.TryRegister();
            float now = Time.time;
            for (int i = Active.Count - 1; i >= 0; i--)
                if (now - Active[i].Lit > BurnSeconds) Active.RemoveAt(i);
            if (!ShipStatus.Instance.Alive()) { Reset(); return; }

            bool show = NightfallView.IsActive && PerRound > 0 && !NightfallView.View.PredatorVision;
            UpdateHud(show);
            // the key first: everything after it is only asked in the frame it goes down
            if (!show || Key == null || !Input.GetKeyDown(Key.Value) || Left <= 0) return;
            var me = PlayerControl.LocalPlayer;
            var info = me.Alive() ? me.Info() : null;
            if (info.Alive() && !info.IsDead && !NightfallControls.InputSuspended) Throw();
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] flares: {e.Message}"); }
    }

    /// Throws one flare ahead of the local player. Also used by the autotest.
    public static bool Throw()
    {
        var me = PlayerControl.LocalPlayer;
        if (!me.Alive() || Left <= 0) return false;
        Vector2 from = me.TruePos();
        float h = NightfallControls.Heading;
        var dir = new Vector2(Mathf.Cos(h), Mathf.Sin(h));
        float reach = ThrowReach;
        try
        {
            // tables and consoles (ShortObjects, layer 12) stop it too, or it lands hidden behind them
            foreach (var hit in Physics2D.RaycastAll(from, dir, ThrowReach, NfLight.WallMask | (1 << 12)))
            {
                if (!hit.collider.Alive() || hit.collider.isTrigger) continue;
                // a bench or console right at the feet is thrown over
                if (hit.collider.gameObject.layer == 12 && hit.distance < 0.8f) continue;
                reach = Mathf.Min(reach, Mathf.Max(0f, hit.distance - 0.3f));
            }
        }
        catch { }
        var at = from + dir * reach;
        used++;
        Land(at, me.PlayerId);
        try
        {
            var w = AmongUsClient.Instance.StartRpcImmediately(me.NetId, NightfallHandshake.CallId, SendOption.Reliable, -1);
            w.Write(Marker);
            // Builds without flares read this channel as a handshake (one byte, then the package
            // identity): they get the sender's real identity and ignore the rest.
            w.Write(NightfallHandshake.MyWorld());
            w.Write(SubThrow);
            w.Write(at.x);
            w.Write(at.y);
            AmongUsClient.Instance.FinishRpcImmediately(w);
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] flare send failed: {e.Message}"); }
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] flare thrown at ({at.x:F2}, {at.y:F2}), {Left} left.");
        return true;
    }

    /// Payload after the marker byte. The sender is the object the RPC arrived on, never a payload field.
    public static void Receive(PlayerControl sender, MessageReader r)
    {
        r.ReadString();          // package identity, for builds without flares (see Throw)
        byte sub = r.ReadByte();
        if (sub != SubThrow) return;
        var at = new Vector2(r.ReadSingle(), r.ReadSingle());
        if (!UnknownsNet.SenderNear(sender, at, ThrowReach)) return;
        if (PerRound <= 0) return;
        int mine = 0;
        foreach (var f in Active) if (f.Owner == sender.PlayerId) mine++;
        if (mine >= PerRound) return;          // more burning at once than one round allows
        Land(at, sender.PlayerId);
    }

    private static void Land(Vector2 at, byte owner)
    {
        float g = NightfallView.GroundForFigure(at);
        Active.Add(new Flare
        {
            Pos = at, Lit = Time.time, Owner = owner, Seed = UnityEngine.Random.value * 100f,
            Lamp = new NfLamp { Pos = new Vector3(at.x, g + 0.35f, at.y), Radius = Radius, Strength = Strength },
        });
    }

    /// 0..1: full for most of the burn, sputtering over the last four seconds.
    public static float Burn(Flare f, float now)
    {
        float age = now - f.Lit;
        if (age < 0f || age > BurnSeconds) return 0f;
        float k = Mathf.Clamp01(age / 0.4f);                    // ignites
        float flick = 0.88f + 0.12f * Mathf.PerlinNoise(now * 9f, f.Seed);
        float rest = BurnSeconds - age;
        if (rest < 4f)
        {
            float n = Mathf.PerlinNoise(now * 14f, f.Seed + 7f);
            flick *= Mathf.Clamp01(rest / 4f) * (n < 0.4f ? 0.35f : 1f);
        }
        return k * flick;
    }

    /// The light the flares put on a point (fairness rule, same on every client).
    public static Color LightAt(Vector3 p, float now)
    {
        var sum = new Color(0f, 0f, 0f, 0f);
        foreach (var f in Active)
        {
            float b = Burn(f, now);
            if (b < 0.02f) continue;
            float d = Vector3.Distance(p, f.Lamp.Pos);
            if (d >= Radius) continue;
            float k = 1f - d / Radius;
            k *= k;
            if (NfLight.Blocked(new Vector2(p.x, p.z), f.Pos)) continue;
            sum += FlareColor * (k * b * 1.6f);
        }
        return sum;
    }

    /// The burning flares as upright glows: a hot core and a wide red halo.
    public static void Collect(List<Billboard> figures, in NfRenderer.Frame f)
    {
        if (Active.Count == 0) return;
        var v = f.View;
        float now = Time.time;
        var glow = NfProc.Glow();
        foreach (var fl in Active)
        {
            float b = Burn(fl, now);
            if (b < 0.02f) continue;
            float dist = Vector2.Distance(fl.Pos, v.Position);
            // a flare is a light: it shows through the night fog further than anything it lights
            if (dist > f.FogEnd + 7f) continue;
            if (NfLight.Blocked(v.Position, fl.Pos)) continue;
            float fogK = 1f - 0.75f * NfMath.Smooth(f.FogEnd, f.FogEnd + 7f, dist);
            float g = fl.Lamp.Pos.y - 0.35f;
            float halo = v.PredatorVision ? 0.3f : 1f;
            // the pool of red light on the floor, drawn after the fog so it reads from afar
            figures.Add(new Billboard
            {
                Position = fl.Pos, Base = g, Height = Radius * 1.5f, Width = Radius * 1.5f, Texture = glow, Glow = 1f, Flat = true,
                Tint = new Color(FlareColor.r, FlareColor.g * 0.8f, FlareColor.b * 0.7f, 1f) * (0.42f * b * fogK * halo),
            });
            figures.Add(new Billboard
            {
                Position = fl.Pos, Base = g - 0.25f, Height = 1.1f, Width = 1.1f, Texture = glow, Glow = 1f,
                Tint = new Color(FlareColor.r, FlareColor.g, FlareColor.b, 1f) * (0.75f * b * fogK * halo),
            });
            figures.Add(new Billboard
            {
                Position = fl.Pos, Base = g + 0.02f, Height = 0.22f, Width = 0.22f, Texture = glow, Glow = 1f,
                Tint = new Color(1f, 0.92f, 0.75f, 1f) * (b * fogK),
            });
        }
    }

    // ------------------------------------------------------------------ the count on screen
    private static void UpdateHud(bool show)
    {
        try
        {
            if (!show) { HideHud(); return; }
            int left = Left, w = Screen.width, h = Screen.height;
            if (hudShown && hud.Alive() && left == hudLeft && w == hudW && h == hudH && Key?.Value == hudKey) return;
            var hm = HudManager.Instance;
            if (!hm.Alive() || !hm.KillButton.Alive() || !hm.KillButton.cooldownTimerText.Alive()) return;
            if (!hud.Alive())
            {
                hud = UnityEngine.Object.Instantiate(hm.KillButton.cooldownTimerText, hm.transform);
                hud.name = "NightfallFlareCount";
                hud.enableWordWrapping = false;
                hud.alignment = TextAlignmentOptions.Left;
                hud.transform.SetScale(Vector3.one * 0.42f);
            }
            float aspect = h > 0 ? w / (float)h : 16f / 9f;
            hud.transform.SetLocalPos(new Vector3(-3f * aspect + 0.35f, -0.6f, -60f));
            string key = Key?.Value == KeyCode.Mouse2 ? "Middle Mouse" : Key?.Value.ToString();
            hud.text = left > 0 ? $"Flares: {left}  [{key}]" : "Flares: none left";
            hud.color = left > 0 ? new Color(1f, 0.62f, 0.45f, 1f) : new Color(0.7f, 0.7f, 0.7f, 0.8f);
            hud.SetOn(true);
            hudLeft = left; hudW = w; hudH = h; hudKey = Key?.Value;
            hudShown = true;
        }
        catch { }
    }

    // What the label shows right now: TextMeshPro rebuilds its mesh on every write.
    private static bool hudShown;
    private static int hudLeft, hudW, hudH;
    private static KeyCode? hudKey;

    private static void HideHud()
    {
        if (!hudShown) return;
        hudShown = false;
        try { if (hud.Alive()) hud.SetOn(false); } catch { hud = null; }
    }
}
