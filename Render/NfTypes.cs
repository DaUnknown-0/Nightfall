// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * Small shared types of the renderer: the per-frame view, the things drawn as upright figures, and
 * a few math helpers. Game coordinates throughout: (x, y) on the map plane, height h above the main
 * floor. In Unity space the renderer uses (x, h, y), which is the package's glTF space with Z
 * negated (see VORGABE.md, "Koordinaten").
 */

using System;
using UnityEngine;

namespace Nightfall;

public static class NfMath
{
    public const float Pi = MathF.PI;

    public static float WrapAngle(float a)
    {
        while (a > Pi) a -= 2f * Pi;
        while (a < -Pi) a += 2f * Pi;
        return a;
    }

    public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

    public static float Smooth(float e0, float e1, float x)
    {
        float t = Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    public static Vector3 World(float x, float y, float h) => new(x, h, y);
}

/// Everything one frame of the picture depends on. Assembled from scratch every frame by
/// NightfallState.BuildView; nothing in here survives into the next frame.
public struct ViewParams
{
    public Vector2 Position;        // game position of the player (rules: distance, line of sight)
    public Vector2 EyePosition;     // where the camera stands: Position kept clear of walls (NfEyeGuard)
    public float EyeHeight;         // absolute height of the eye
    public float Heading;           // radians, counter-clockwise from +x
    public float Pitch;             // radians, positive up
    public float FlashlightDir;     // heading of the torch (trails the head)
    public float Fov;               // vertical field of view, radians
    public float Time;
    public bool PredatorVision;     // the transformed werewolf's own view
    public float FlashlightRange;   // world units
    public float FlashlightPower;   // 1 = normal torch
    public float ViewDistance;      // fog is total beyond this
    public float PersonRange;       // people further than this are never shown
    public float LightLevel;        // 0 = night (ambient "dark"), 1 = lights on (ambient "lit")
    public float Fade;              // 0..1, the fade-in after the view comes up
    public Color HandColor;         // colour of the local player's suit, for the glove in the picture

    public static ViewParams Default => new()
    {
        EyeHeight = 0.72f,
        Fov = 1.2f,
        FlashlightRange = 8f,
        FlashlightPower = 1f,
        ViewDistance = 13f,
        PersonRange = 5.5f,
        LightLevel = 0f,
        Fade = 1f,
        HandColor = new Color(0.7f, 0.7f, 0.7f, 1f),
    };
}

/// One upright thing in the world: a player, a pet, a body, a relayed effect, a marker.
public struct Billboard
{
    public Vector2 Position;        // game position of the foot point
    public float Base;              // height of the foot point
    public float Height;            // world height of the picture
    public float Width;             // world width of the picture (0 = from the texture aspect)
    public Texture Texture;         // picture (RenderTexture snapshot or a built-in texture)
    public bool FlipX;
    public Color Tint;              // multiplied with the picture (light and fog are applied on top)
    public float Glow;              // 0 = lit by the scene, 1 = self-lit (eyes, markers)
    public bool Flat;               // lies on the floor instead of standing
    public bool AlwaysOnTop;        // markers: not hidden by walls
    public bool IsPerson;           // decides the person-visibility rule
    public bool Thermal;            // the werewolf's prey vision: drawn as a heat silhouette
}
