// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

// The steps of the flare self-test (NfExtrasDiag, NF_EXTRAS_DIAG=fackel).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal static partial class NfExtrasDiag
{
    private static void BuildFlare(List<Step> list, PlayerControl me)
    {
        var p0 = OpenSpot(me.GetTruePosition(), out float h);
        LongestLook(p0, out float free);
        RadiusOverride = 1.8f;      // the sight radius of a werewolf night
        var dir = new Vector2(Mathf.Cos(h), Mathf.Sin(h));
        var side = new Vector2(-dir.y, dir.x);
        var du = Dummy(me);
        Vector2 duAt = p0 + dir * 3.4f + side * 0.9f;
        Log($"start ({p0.x:F2}, {p0.y:F2}), heading {h * Mathf.Rad2Deg:F0} deg, free {free:F1}, dummy {(du != null ? du.PlayerId.ToString() : "none")}");
        NightfallFlares.Option.DiagSelection = 2;
        float lumBefore = 0f;

        list.Add(new Step
        {
            Name = "dark_before", Wait = 2.5f,
            Enter = () =>
            {
                LightOverride = 0f;
                Stand(me, p0);
                NightfallControls.DiagLook(h);
                if (du != null) Stand(du, duAt);
            },
            Check = () =>
            {
                lumBefore = NfLight.Lum(NightfallView.LightAt(NightfallView.LastFrame, new Vector3(duAt.x, 0.45f, duAt.y)));
                return NightfallFlares.Left == 2 ? $"2 flares in hand, light at dummy {lumBefore:F2}, dummy shown {FigureNear(duAt)}" : $"FAIL left {NightfallFlares.Left}";
            },
        });
        list.Add(new Step
        {
            Name = "flare_thrown", Wait = 2.5f,
            Enter = () => NightfallFlares.Throw(),
            Check = () =>
            {
                if (NightfallFlares.Active.Count != 1) return $"FAIL {NightfallFlares.Active.Count} flares burning";
                var fl = NightfallFlares.Active[0];
                float lum = NfLight.Lum(NightfallView.LightAt(NightfallView.LastFrame, new Vector3(duAt.x, 0.45f, duAt.y)));
                string t = $"flare at ({fl.Pos.x:F2}, {fl.Pos.y:F2}), {Vector2.Distance(fl.Pos, p0):F2} ahead, left {NightfallFlares.Left}; light at dummy {lumBefore:F2} -> {lum:F2}; dummy shown {FigureNear(duAt)}";
                return lum > lumBefore + 0.05f && NightfallFlares.Left == 1 ? t : "FAIL " + t;
            },
        });
        list.Add(new Step
        {
            Name = "flare_turned", Wait = 1.5f,
            Enter = () => NightfallControls.DiagLook(h + 0.55f),
            Check = () => "view turned 30 deg left",
        });
        var back = p0 - dir * 1.6f;
        list.Add(new Step
        {
            Name = "flare_from_back", Wait = 1.5f,
            Enter = () => { Stand(me, back); NightfallControls.DiagLook(h); },
            Check = () => $"standing {Vector2.Distance(back, NightfallFlares.Active.Count > 0 ? NightfallFlares.Active[0].Pos : back):F2} from the flare",
        });
        list.Add(new Step
        {
            Name = "lights_on", Wait = 1.5f,
            Enter = () => { LightOverride = 1f; Stand(me, p0); NightfallControls.DiagLook(h); },
            Check = () => "room lights on, flare still burning",
        });
        // the second flare against the nearest wall: the throw must stop short of it
        float hw = h, wl = 99f;
        for (int k = 0; k < 16; k++)
        {
            float a = k * MathF.PI / 8f;
            try
            {
                var hit = Physics2D.Raycast(p0, new Vector2(Mathf.Cos(a), Mathf.Sin(a)), 12f, NfLight.WallMask);
                if (hit.collider != null && hit.distance > 0.8f && hit.distance < wl) { wl = hit.distance; hw = a; }
            }
            catch { }
        }
        list.Add(new Step
        {
            Name = "second_flare_wall", Wait = 2.5f,
            Enter = () => { LightOverride = 0f; Stand(me, p0); NightfallControls.DiagLook(hw); NightfallFlares.Throw(); },
            Check = () =>
            {
                if (NightfallFlares.Active.Count != 2) return $"FAIL {NightfallFlares.Active.Count} flares burning";
                var fl = NightfallFlares.Active[1];
                float d = Vector2.Distance(fl.Pos, p0);
                bool clear = !NfLight.Blocked(p0, fl.Pos);
                string t = $"wall {wl:F2} away, flare landed {d:F2} away, free line {clear}, left {NightfallFlares.Left}";
                return clear && (wl > 2.9f || d < wl) && NightfallFlares.Left == 0 ? t : "FAIL " + t;
            },
        });
        list.Add(new Step
        {
            Name = "none_left", Wait = 1.0f,
            Enter = () => { NightfallControls.DiagLook(h); },
            Check = () => !NightfallFlares.Throw() && NightfallFlares.Active.Count == 2 ? "third throw refused" : "FAIL third throw went through",
        });
        list.Add(new Step
        {
            Name = "burnt_out", Wait = 29f,
            Check = () => NightfallFlares.Active.Count == 0 ? "both flares burnt out after 30 s" : $"FAIL {NightfallFlares.Active.Count} still burning",
        });
        list.Add(new Step
        {
            Name = "option_off", Wait = 1.0f,
            Enter = () => NightfallFlares.Option.DiagSelection = 0,
            Check = () => NightfallFlares.PerRound == 0 && !NightfallFlares.Throw() ? "option Off: no flares, counter hidden" : "FAIL option Off still throws",
        });
    }
}
