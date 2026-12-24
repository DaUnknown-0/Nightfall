// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfRenderer - one frame of the first-person picture.
 *
 * The frame is recorded into a CommandBuffer and executed into an off-screen target (multisampled,
 * half-float when the card has it). The main camera then shows that target on one quad, under the
 * HUD cameras. Order of the passes (the reason for each is in NfLight and NfShaders):
 *
 *   1  light buffer (half size, no MSAA): depth of the opaque world, then the darkness layers
 *      (ambient, torch shells, spill shells), see NfLight
 *   2  world, opaque and cut-out: albedo into colour, depth            (front to back)
 *   3  composite: colour times the light from the buffer, times the frame's colour grade
 *   4  self-lit parts drawn again over it, full bright
 *   5  additive glows and glass                                       (back to front)
 *   6  fog shells into the light buffer (its depth kept), laid over the picture
 *   7  sky, only where nothing was drawn
 *   8  figures (light and fog computed on the CPU, see NightfallView)  (back to front)
 *   9  markers on top, then the hand (torch or claws), then the vignette
 */

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nightfall;

internal static class NfRenderer
{
    private static CommandBuffer cb;
    private static RenderTexture rt, lowRt;
    private static bool half;
    private static GameObject screenGo;
    private static MeshRenderer screenRenderer;
    private static Material screenMat;
    private static readonly List<BlockSlot> blocks = new();
    private static int blockUsed;
    private static readonly List<(GpuPrim p, float d)> sortScratch = new(128), late = new(64);
    private static readonly List<(GpuPrim p, Matrix4x4 m)> solid = new(128);
    // the six planes of the view, as plain numbers: inside is x * n.x + y * n.y + z * n.z + d >= 0
    private static readonly (float x, float y, float z, float d)[] frustum = new (float, float, float, float)[6];
    private static readonly Comparison<(GpuPrim p, float d)> NearFirst = (a, b) => a.d.CompareTo(b.d), FarFirst = (a, b) => b.d.CompareTo(a.d);

    public static int LastDraws { get; private set; }

    // Autotest only (NightfallDiag): switch single parts off to measure what they cost.
    internal static bool DiagNoTorch, DiagNoFog, DiagNoSpill, DiagLdr, DiagNoLamps, DiagNoGlow;
    // additive through Sprites/Default for the glow pass (see AdditiveViaSprite): 64 keeps the opaque
    // texture's alpha from darkening what lies under it by more than 1.6 per cent
    private const float GlowK = 64f;
    internal static int DiagAa = -1;
    internal static void DiagReset() { DiagNoTorch = DiagNoFog = DiagNoSpill = DiagLdr = DiagNoLamps = DiagNoGlow = false; DiagAa = -1; }
    public static int LastLamps { get; private set; }
    public static GameObject Screen => screenGo;

    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    private static readonly int RendererColorId = Shader.PropertyToID("_RendererColor");
    private static readonly int TintColorId = Shader.PropertyToID("_TintColor");

    /// One property block with what it holds. The draws of a frame come in the same order as in the frame
    /// before and mostly with the same values, so a slot is only written where something changed.
    private sealed class BlockSlot
    {
        public readonly MaterialPropertyBlock B = new();
        public int Kind;            // 0 empty, 1 _Color, 2 _Color and _RendererColor, 3 the same with a texture
        public Color C;
    }

    private static MaterialPropertyBlock Block(int kind, Color c, Texture tex = null)
    {
        if (blockUsed >= blocks.Count) blocks.Add(new BlockSlot());
        var s = blocks[blockUsed++];
        bool fresh = s.Kind != kind;
        if (fresh)
        {
            if (s.Kind != 0) s.B.Clear();
            s.Kind = kind;
            if (kind >= 2) s.B.SetColor(RendererColorId, Color.white);
        }
        if (fresh || !s.C.Equals(c)) { s.C = c; s.B.SetColor(ColorId, c); }
        if (kind == 3) s.B.SetTexture(MainTexId, tex);
        return s.B;
    }

    private static MaterialPropertyBlock ColorBlock(Color c) => Block(1, c);

    // ------------------------------------------------------------------ the target and the screen
    private static int screenW, screenH, rtW, rtH, rtAa;
    private static bool? halfSupported;

    private static float Aspect => screenH > 0 ? screenW / (float)screenH : 16f / 9f;

    /// Once a frame (Show): the target in the size of the game's picture.
    private static void EnsureTarget()
    {
        screenW = UnityEngine.Screen.width; screenH = UnityEngine.Screen.height;
        int w = Mathf.Max(64, screenW), h = Mathf.Max(64, screenH);
        int aa = NightfallPlugin.Antialiasing?.Value ?? 4;
        if (DiagAa > 0) aa = DiagAa;
        aa = aa >= 8 ? 8 : aa >= 4 ? 4 : aa >= 2 ? 2 : 1;
        halfSupported ??= SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf);
        bool wantHalf = !DiagLdr && halfSupported.Value;
        if (rt.Alive() && rtW == w && rtH == h && rtAa == aa && half == wantHalf && rt.IsCreated()) return;
        if (rt.Alive()) { try { rt.Release(); UnityEngine.Object.Destroy(rt); } catch { } }
        half = wantHalf;
        rtW = w; rtH = h; rtAa = aa;
        rt = new RenderTexture(w, h, 24, half ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32)
        {
            antiAliasing = aa,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            useMipMap = false,
            name = "NightfallFrame",
        };
        rt.hideFlags = HideFlags.HideAndDontSave;
        rt.Create();
        if (screenMat.Alive()) screenMat.mainTexture = rt;

        // The light and fog buffer: half the size, no multisampling, its own depth.
        if (lowRt.Alive()) { try { lowRt.Release(); UnityEngine.Object.Destroy(lowRt); } catch { } }
        int lw = Mathf.Max(32, (w + 1) / 2), lh = Mathf.Max(32, (h + 1) / 2);
        lowRt = new RenderTexture(lw, lh, 24, half ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32)
        {
            antiAliasing = 1,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            useMipMap = false,
            name = "NightfallLight",
        };
        lowRt.hideFlags = HideFlags.HideAndDontSave;
        lowRt.Create();
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] frame target {w}x{h}, {(half ? "half float" : "8 bit")}, {aa}x MSAA; light buffer {lw}x{lh}.");
    }

    /// Puts the frame on screen: a quad on layer 1 one unit in front of the main camera.
    public static void Show(Camera cam)
    {
        EnsureTarget();
        if (!screenGo.Alive())
        {
            screenOn = false;
            screenGo = new GameObject("NightfallScreen") { layer = 1 };
            UnityEngine.Object.DontDestroyOnLoad(screenGo);
            screenGo.AddComponent<MeshFilter>().sharedMesh = NfProc.Quad();
            screenRenderer = screenGo.AddComponent<MeshRenderer>();
            NfShaders.Revive();
            var sh = NfShaders.Opaque != null ? NfShaders.Opaque : NfShaders.Sprite;   // not "??": a destroyed shader is no C# null
            screenMat = new Material(sh) { name = "NightfallScreen" };
            screenMat.hideFlags = HideFlags.HideAndDontSave;
            screenMat.mainTexture = rt;
            screenRenderer.sharedMaterial = screenMat;
            screenRenderer.sortingOrder = 30000;
            screenRenderer.shadowCastingMode = ShadowCastingMode.Off;
            screenRenderer.receiveShadows = false;
        }
        lastShown = Environment.TickCount64;
        // the quad hangs on the camera: written when the camera, its size or the picture's shape changed
        float hgt = cam.orthographicSize * 2f, wid = hgt * cam.aspect;
        if (screenOn && shownCam == cam.Pointer && shownW == wid && shownH == hgt) return;
        var tr = screenGo.transform;
        if (tr.parent != cam.transform) tr.SetParent(cam.transform, false);
        tr.SetLocalPos(new Vector3(0f, 0f, 1f));
        tr.SetLocalRot(Quaternion.identity);
        tr.SetScale(new Vector3(wid * 1.01f, hgt * 1.01f, 1f));
        if (!screenGo.IsOn()) screenGo.SetOn(true);
        screenOn = true; shownCam = cam.Pointer; shownW = wid; shownH = hgt;
    }

    private static bool screenOn;
    private static IntPtr shownCam;
    private static float shownW, shownH;
    private static long lastShown;
    private const long TargetIdleMs = 20000;

    public static void HideScreen()
    {
        screenOn = false;
        try { if (screenGo.Alive() && screenGo.IsOn()) screenGo.SetOn(false); } catch { }
    }

    /// The frame and light targets are the largest thing this mod holds (about 100 MB on the graphics card
    /// at 1080p with 4x MSAA). With the view off for a while (a wolf's night is over, a long meeting) they are given
    /// back; the next Show makes them again.
    public static void IdleTick()
    {
        if (screenOn || rt is null || Environment.TickCount64 - lastShown < TargetIdleMs) return;
        ReleaseTargets();
    }

    private static void ReleaseTargets()
    {
        try { if (rt.Alive()) { rt.Release(); UnityEngine.Object.Destroy(rt); } } catch { }
        rt = null;
        try { if (lowRt.Alive()) { lowRt.Release(); UnityEngine.Object.Destroy(lowRt); } } catch { }
        lowRt = null;
    }

    public static void Dispose()
    {
        HideScreen();
        try { if (screenGo.Alive()) UnityEngine.Object.Destroy(screenGo); } catch { }
        screenGo = null;
        try { if (screenMat.Alive()) UnityEngine.Object.Destroy(screenMat); } catch { }
        screenMat = null;
        ReleaseTargets();
    }

    // ------------------------------------------------------------------ materials
    private static Material Col(BlendMode s, BlendMode d, bool zw, CompareFunction zt, CullMode cull = CullMode.Off) =>
        NfShaders.ColoredMat(s, d, zw, zt, cull);

    // ------------------------------------------------------------------ frame
    public struct Frame
    {
        public ViewParams View;
        public Vector3 Eye, Forward;
        public Vector3 TorchOrigin, TorchDir;
        public bool Torch;
        public Color Ambient, Grade, Fog;
        public float FogStart, FogEnd;
        public Matrix4x4 ViewM, Proj;
        public bool Outdoor;
        public bool Moving;
    }

    internal const float NearPlane = 0.03f;

    public static Frame Setup(ViewParams v, PackData pack, bool moving)
    {
        var f = new Frame { View = v, Moving = moving };
        f.Eye = new Vector3(v.EyePosition.x, v.EyeHeight, v.EyePosition.y);
        float cp = Mathf.Cos(v.Pitch);
        f.Forward = new Vector3(Mathf.Cos(v.Heading) * cp, Mathf.Sin(v.Pitch), Mathf.Sin(v.Heading) * cp);
        var rot = Quaternion.LookRotation(f.Forward, Vector3.up);
        f.ViewM = Matrix4x4.TRS(f.Eye, rot, new Vector3(1f, 1f, -1f)).inverse;
        float aspect = Aspect;
        // near plane 0.03: its corners reach about 0.06 from the eye, well inside the clearance NfEyeGuard keeps
        f.Proj = Matrix4x4.Perspective(v.Fov * Mathf.Rad2Deg, aspect, NearPlane, 500f);
        // The torch is held low and to the right, and points where the torch heading and the head's
        // pitch say.
        var right = new Vector3(Mathf.Sin(v.Heading), 0f, -Mathf.Cos(v.Heading));
        f.TorchOrigin = f.Eye + right * 0.17f - Vector3.up * 0.2f + new Vector3(Mathf.Cos(v.Heading), 0f, Mathf.Sin(v.Heading)) * 0.12f;
        f.TorchDir = new Vector3(Mathf.Cos(v.FlashlightDir) * cp, Mathf.Sin(v.Pitch) - 0.05f, Mathf.Sin(v.FlashlightDir) * cp).normalized;
        f.Torch = !v.PredatorVision;
        var amb = NfLight.Ambient(pack, v.LightLevel);
        if (v.PredatorVision)
        {
            // The beast sees in the dark, in red.
            f.Ambient = new Color(0.62f, 0.62f, 0.62f);
            f.Grade = new Color(1.0f, 0.42f, 0.38f);
            f.Fog = new Color(0.10f, 0.03f, 0.035f);
        }
        else
        {
            f.Ambient = amb * v.Fade;
            f.Grade = Color.Lerp(new Color(1f, 0.93f, 0.84f), Color.white, NfMath.Clamp01(v.LightLevel));
            f.Fog = pack.FogColor;
        }
        f.FogEnd = Mathf.Min(pack.FogEnd, v.ViewDistance);
        f.FogStart = Mathf.Min(pack.FogStart, f.FogEnd * 0.55f);
        f.Outdoor = NfWorld.Outdoor(v.Position.x, v.Position.y);
        return f;
    }

    public static void Render(in Frame f, List<Billboard> figures)
    {
        if (!NfShaders.Ready || !NfWorld.Ready) return;
        if (!rt.Alive()) EnsureTarget();
        cb ??= new CommandBuffer { name = "Nightfall" };
        cb.Clear();
        blockUsed = 0;
        int draws = 0;
        var pack = NfWorld.Pack;
        var v = f.View;
        float time = v.Time;

        // ---- culling: frustum and fog distance, front to back
        ExtractFrustum(f.Proj * f.ViewM);
        sortScratch.Clear();
        float maxDist = f.FogEnd + 2f;
        foreach (var p in NfWorld.Prims)
        {
            float d = p.Bounds.SqrDistance(f.Eye);
            if (d > maxDist * maxDist || !InFrustum(p.Bounds)) continue;
            sortScratch.Add((p, Mathf.Sqrt(d)));
        }
        sortScratch.Sort(NearFirst);
        late.Clear();
        solid.Clear();
        bool hasCutout = NfShaders.Cutout.Alive(), opaquePath = NfShaders.Opaque.Alive();
        foreach (var (p, d) in sortScratch)
        {
            if (p.Mat.Kind == MatKind.Add || p.Mat.Mode == MatMode.Blend) { late.Add((p, d)); continue; }
            if (p.Mat.Mode == MatMode.Mask && !hasCutout) { late.Add((p, d)); continue; }
            solid.Add((p, NfWorld.MatrixOf(p, time)));
        }

        var prepass = Col(BlendMode.Zero, BlendMode.One, true, CompareFunction.LessEqual, CullMode.Back);
        var full = NfProc.Fullscreen();
        var nearQuad = NearQuadMatrix(f);

        // ---- 1. the light buffer: darkness D = product of (1 - a); cleared to 1 (no light)
        cb.SetRenderTarget(new RenderTargetIdentifier(lowRt));
        cb.ClearRenderTarget(true, true, new Color(1f, 1f, 1f, 1f));
        cb.SetViewProjectionMatrices(f.ViewM, f.Proj);
        foreach (var (p, m) in solid) { cb.DrawMesh(p.Mesh, m, prepass, 0, 0); draws++; }
        float ambLum = NfLight.Lum(f.Ambient);
        var darkAll = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.Always);
        cb.DrawMesh(full, nearQuad, darkAll, 0, 0, ColorBlock(new Color(0f, 0f, 0f, 1f - Mathf.Exp(-ambLum / NfLight.ScreenK))));
        draws++;
        var shell = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual);
        if (f.Torch && v.FlashlightPower > 0.001f)
        {
            float power = v.FlashlightPower * v.Fade;
            var tm = Matrix4x4.TRS(f.TorchOrigin, Quaternion.LookRotation(f.TorchDir, Vector3.up), Vector3.one * v.FlashlightRange);
            if (!DiagNoTorch) { cb.DrawMesh(NfLight.TorchMesh(), tm, shell, 0, 0, ColorBlock(new Color(1f, 1f, 1f, power))); draws++; }
            if (!DiagNoSpill) { cb.DrawMesh(NfLight.SpillMesh(), Matrix4x4.Translate(f.Eye), shell, 0, 0, ColorBlock(new Color(1f, 1f, 1f, power))); draws++; }
        }
        // the lamps of the map and its glowing parts light their surroundings (picture only)
        LastLamps = 0;
        if (half && !DiagNoLamps && !v.PredatorVision) draws += DrawLamps(f);
        if (half && !v.PredatorVision) draws += DrawFlares(f);
        if (half && !v.PredatorVision) draws += DrawTorches(f);

        // ---- 2. opaque world, front to back
        cb.SetRenderTarget(new RenderTargetIdentifier(rt));
        cb.ClearRenderTarget(true, true, new Color(f.Fog.r, f.Fog.g, f.Fog.b, 0f));
        var mulEq = Col(BlendMode.DstColor, BlendMode.Zero, false, CompareFunction.Equal);
        foreach (var (p, m) in solid) draws += DrawSurface(p, m, prepass, mulEq, opaquePath);

        // ---- 3. composite: picture times K * (1 - D), times the grade
        cb.DrawMesh(full, nearQuad, NfShaders.SpriteMat(null), 0, 0, TexBlock(lowRt, new Color(0f, 0f, 0f, 1f)));
        cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
        var mulAlways = Col(BlendMode.DstColor, BlendMode.Zero, false, CompareFunction.Always);
        var mulAdd = Col(BlendMode.DstColor, BlendMode.One, false, CompareFunction.Always);
        cb.DrawMesh(full, Matrix4x4.identity, mulAdd, 0, 0, ColorBlock(Color.white));                 // x2
        if (half)
            cb.DrawMesh(full, Matrix4x4.identity, mulAlways, 0, 0, ColorBlock(new Color(1.5f * f.Grade.r, 1.5f * f.Grade.g, 1.5f * f.Grade.b, 1f)));
        else
        {
            // an 8-bit target clamps a factor above 1: x1.5 as "dst * 0.5 + dst", then the grade
            cb.DrawMesh(full, Matrix4x4.identity, mulAdd, 0, 0, ColorBlock(new Color(0.5f, 0.5f, 0.5f, 1f)));
            cb.DrawMesh(full, Matrix4x4.identity, mulAlways, 0, 0, ColorBlock(new Color(f.Grade.r, f.Grade.g, f.Grade.b, 1f)));
            draws++;
        }
        draws += 3;
        cb.SetViewProjectionMatrices(f.ViewM, f.Proj);

        // ---- 3b. baked glow of the self-lit parts (emissiveTexture), added on top of the lit picture.
        // Independent of the run-time light; faded out with the room lights on, where the colour texture
        // already carries it.
        if (NfWorld.HasEmission && !DiagNoGlow)
        {
            float k = v.PredatorVision ? 0f : Mathf.Lerp(1f, 0.15f, NfMath.Clamp01(v.LightLevel)) * v.Fade;
            if (k > 0.01f)
                foreach (var (p, m) in solid)
                {
                    if (p.EmTex is null) continue;
                    var ef = p.Mat.EmissiveFactor;
                    cb.DrawMesh(p.Mesh, m, p.EmMat ??= NfShaders.SpriteMat(p.EmTex), 0, 0,
                        SpriteBlock(new Color(GlowK * k * ef.r, GlowK * k * ef.g, GlowK * k * ef.b, 1f / GlowK)));
                    draws++;
                }
        }

        // ---- 4. self-lit parts again, full bright
        foreach (var (p, m) in solid)
        {
            if (p.Mat.Kind != MatKind.Self) continue;
            draws += DrawSurface(p, m, prepass, mulEq, opaquePath, redraw: true);
        }

        // ---- 5. glows and glass, back to front
        late.Sort(FarFirst);
        bool hasAdditive = NfShaders.Additive.Alive();
        float glassLight = Mathf.Clamp01(ambLum + 0.35f);
        foreach (var (p, d) in late)
        {
            var m = NfWorld.MatrixOf(p, time);
            if (p.Mat.Kind == MatKind.Add)
            {
                if (hasAdditive) cb.DrawMesh(p.Mesh, m, p.SurfaceMat ??= NfShaders.AdditiveMat(p.Tex), 0, 0);
                else cb.DrawMesh(p.Mesh, m, p.SpriteMat ??= NfShaders.SpriteMat(p.Tex), 0, 0, SpriteBlock(AdditiveViaSprite));
            }
            else
            {
                float k = p.Mat.Kind == MatKind.Self ? 1f : glassLight;
                cb.DrawMesh(p.Mesh, m, p.SpriteMat ??= NfShaders.SpriteMat(p.Tex), 0, 0, SpriteBlock(new Color(k * f.Grade.r, k * f.Grade.g, k * f.Grade.b, 1f)));
            }
            draws++;
        }

        // ---- 6. fog: shells into the light buffer (colour cleared to (1, 1, 1, 0), depth kept), then
        // laid over the picture: dst * (1 - fog) + fog colour * fog.
        if (!DiagNoFog)
        {
            cb.SetRenderTarget(new RenderTargetIdentifier(lowRt));
            cb.ClearRenderTarget(false, true, new Color(1f, 1f, 1f, 0f));
            var fogMat = Col(BlendMode.One, BlendMode.OneMinusSrcAlpha, false, CompareFunction.LessEqual);
            var fogMesh = NfLight.FogMesh(f.FogStart, f.FogEnd, out float fogScale);
            cb.DrawMesh(fogMesh, Matrix4x4.Shell(f.Eye, fogScale), fogMat, 0, 0, ColorBlock(Color.white));
            // the other players' torches cut through the dark: where their pools land the fog thins,
            // so a lit wall in sight stays a lit wall (the same volumes as in the light buffer)
            if (half && !v.PredatorVision) draws += DrawTorchFogCut();
            cb.SetRenderTarget(new RenderTargetIdentifier(rt));
            cb.DrawMesh(full, nearQuad, NfShaders.SpriteMat(null), 0, 0, TexBlock(lowRt, new Color(f.Fog.r, f.Fog.g, f.Fog.b, 1f)));
            draws += 2;
        }

        // ---- 7. sky where nothing was drawn. Also from indoors when the map has open air at all: through
        // an open passage or a window the eye reaches past the ground, and the fog colour stood there.
        var sky = NfProc.Sky(v.PredatorVision ? "night" : pack.Sky);
        if (sky.Alive() && (f.Outdoor || NfWorld.HasOutdoor))
        {
            var skyMat = Col(BlendMode.One, BlendMode.Zero, false, CompareFunction.LessEqual);
            var sc = v.PredatorVision ? new Color(1f, 0.4f, 0.35f, 1f) : Color.white;
            cb.DrawMesh(sky, Matrix4x4.Translate(f.Eye), skyMat, 0, 0, ColorBlock(sc));
            draws++;
        }

        // ---- 8. figures, back to front (their light and fog come from NightfallView)
        var bb = NfProc.Billboard();
        var spriteMat = NfShaders.SpriteMat(null);
        var camYaw = new Vector3(f.Eye.x, 0f, f.Eye.z);
        int onTop = 0;
        foreach (var fig in figures)
        {
            if (fig.AlwaysOnTop) { onTop++; continue; }
            cb.DrawMesh(bb, FigureMatrix(fig, camYaw), spriteMat, 0, 0, FigureBlock(fig));
            draws++;
        }

        // ---- 9. markers on top, hand, vignette
        cb.ClearRenderTarget(true, false, Color.clear);
        if (onTop > 0)
            foreach (var fig in figures)
            {
                if (!fig.AlwaysOnTop) continue;
                cb.DrawMesh(bb, FigureMatrix(fig, camYaw), spriteMat, 0, 0, FigureBlock(fig));
                draws++;
            }
        draws += DrawHand(f);
        cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
        var vig = v.PredatorVision ? new Color(0.35f, 0f, 0.02f, 0.85f) : new Color(0f, 0f, 0f, 0.55f);
        cb.DrawMesh(NfProc.Vignette(), Matrix4x4.identity, Col(BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, false, CompareFunction.Always), 0, 0, ColorBlock(vig));
        draws++;
        if (!opaquePath)
        {
            // the screen quad blends with alpha: make it 1
            cb.DrawMesh(full, Matrix4x4.identity, mulAlways, 0, 0, ColorBlock(new Color(1f, 1f, 1f, 0f)));
            cb.DrawMesh(full, Matrix4x4.identity, Col(BlendMode.One, BlendMode.One, false, CompareFunction.Always), 0, 0, ColorBlock(new Color(0f, 0f, 0f, 1f)));
            draws += 2;
        }

        Graphics.ExecuteCommandBuffer(cb);
        LastDraws = draws;
    }

    // Which hemisphere of NfLight.Sphere Unity treats as front-facing under this view: the outer faces
    // are wound counter-clockwise seen from outside, so from the eye the far half is the "front".
    private const CullMode CullNearHalf = CullMode.Back, CullFarHalf = CullMode.Front;

    private static int DrawLamps(in Frame f)
    {
        var lamps = NfWorld.Lamps;
        if (lamps.Count == 0) return 0;
        var v = f.View;
        float level = NfMath.Clamp01(v.LightLevel);
        // with the room lights on the baked textures already carry the lamps' pools
        float scale = Mathf.Lerp(1f, 0.2f, level) * v.Fade;
        if (scale <= 0.01f) return 0;
        var eye2 = new Vector2(f.Eye.x, f.Eye.z);
        float reach = f.FogEnd;
        var far = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullNearHalf);
        var near = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullFarHalf);
        var back = NfLight.LampMesh(false);
        var front = NfLight.LampMesh(true);
        int n = 0;
        float now = v.Time;
        foreach (var l in lamps)
        {
            float d = Vector3.Distance(l.Pos, f.Eye);
            if (d - l.Radius > reach) continue;
            if (!SphereInFrustum(l.Pos, l.Radius)) continue;
            if (!LampSeen(l, eye2, now)) continue;
            float s = l.Strength * scale;
            if (l.Flicker > 0f)
            {
                float nz = Mathf.PerlinNoise(now * 7f, l.Pos.x * 3.1f + l.Pos.z);
                s *= 1f - l.Flicker * (nz < 0.35f ? 0.9f : 0.15f * nz);
            }
            // a lamp fades out towards the fog, so it never pops at the view distance
            s *= 1f - NfMath.Smooth(reach * 0.7f, reach, d - l.Radius * 0.5f);
            if (s < 0.02f) continue;
            var m = Matrix4x4.Shell(l.Pos, l.Radius);
            cb.DrawMesh(back, m, far, 0, 0, ColorBlock(new Color(1f, 1f, 1f, s)));
            cb.DrawMesh(front, m, near, 0, 0, ColorBlock(new Color(1f, 1f, 1f, -s)));
            n += 2;
            LastLamps++;
        }
        return n;
    }

    /// The burning flares (NightfallFlares): lamp volumes at full strength whatever the room lights do.
    private static int DrawFlares(in Frame f)
    {
        if (NightfallFlares.Active.Count == 0) return 0;
        var eye2 = new Vector2(f.Eye.x, f.Eye.z);
        var far = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullNearHalf);
        var near = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullFarHalf);
        var back = NfLight.LampMesh(false);
        var front = NfLight.LampMesh(true);
        float now = Time.time;
        int n = 0;
        foreach (var fl in NightfallFlares.Active)
        {
            var l = fl.Lamp;
            float s = l.Strength * NightfallFlares.Burn(fl, now) * f.View.Fade;
            if (s < 0.02f) continue;
            if (Vector3.Distance(l.Pos, f.Eye) - l.Radius > f.FogEnd) continue;
            if (!SphereInFrustum(l.Pos, l.Radius)) continue;
            if (!LampSeen(l, eye2, f.View.Time)) continue;
            var m = Matrix4x4.Shell(l.Pos, l.Radius);
            cb.DrawMesh(back, m, far, 0, 0, ColorBlock(new Color(1f, 1f, 1f, s)));
            cb.DrawMesh(front, m, near, 0, 0, ColorBlock(new Color(1f, 1f, 1f, -s)));
            n += 2;
        }
        return n;
    }

    /// The torches of the other players (NightfallTorches): lamp volumes where their beams land.
    private static int DrawTorches(in Frame f)
    {
        torchDrawn.Clear();
        var list = NightfallTorches.Lamps;
        if (list.Count == 0) return 0;
        var eye2 = new Vector2(f.Eye.x, f.Eye.z);
        var far = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullNearHalf);
        var near = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullFarHalf);
        var back = NfLight.LampMesh(false);
        var front = NfLight.LampMesh(true);
        int n = 0;
        foreach (var (l, s0) in list)
        {
            float s = s0 * f.View.Fade;
            if (s < 0.02f) continue;
            if (Vector3.Distance(l.Pos, f.Eye) - l.Radius > f.FogEnd) continue;
            if (!SphereInFrustum(l.Pos, l.Radius)) continue;
            if (!LampSeen(l, eye2, f.View.Time)) continue;
            // A torch pool is several times as strong as a lamp of the map, and the ten shells of the lamp
            // volume showed as rings on the wall: two copies with the shells half a step apart, half each.
            for (int c = 0; c < 2; c++)
            {
                var m = Matrix4x4.Shell(l.Pos, l.Radius * (c == 0 ? 1f : 0.93f));
                cb.DrawMesh(back, m, far, 0, 0, ColorBlock(new Color(1f, 1f, 1f, s * 0.5f)));
                cb.DrawMesh(front, m, near, 0, 0, ColorBlock(new Color(1f, 1f, 1f, -s * 0.5f)));
                torchDrawn.Add((m, s * 0.5f));
            }
            n += 4;
        }
        NightfallTorches.LastDrawn = n / 4;
        return n;
    }

    private static readonly List<(Matrix4x4 m, float s)> torchDrawn = new();

    /// Fog pass: the torch volumes drawn in the light buffer scale the fog down where they light a
    /// surface (alpha times 1 - s, the same depth trick as the light). Without this a pool two or three
    /// units away, already inside the fog of a dark night, was lit and then fogged back to black.
    private static int DrawTorchFogCut()
    {
        if (torchDrawn.Count == 0) return 0;
        var far = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullNearHalf);
        var near = Col(BlendMode.Zero, BlendMode.OneMinusSrcAlpha, false, CompareFunction.GreaterEqual, CullFarHalf);
        var back = NfLight.LampMesh(false);
        var front = NfLight.LampMesh(true);
        foreach (var (m, s0) in torchDrawn)
        {
            float s = Mathf.Min(40f, s0 * NightfallTorches.FogCut);     // times a shell's alpha of about 0.01
            cb.DrawMesh(back, m, far, 0, 0, ColorBlock(new Color(1f, 1f, 1f, s)));
            cb.DrawMesh(front, m, near, 0, 0, ColorBlock(new Color(1f, 1f, 1f, -s)));
        }
        return torchDrawn.Count * 2;
    }

    /// Line of sight from the eye to the lamp over the game's walls, cached for a fifth of a second.
    /// A lamp in the next room must not light this side of the wall between.
    private static bool LampSeen(NfLamp l, Vector2 eye2, float now)
    {
        if (now - l.SeenAt < 0.2f && (l.SeenFrom - eye2).sqrMagnitude < 0.09f) return l.Seen;
        var lp = new Vector2(l.Pos.x, l.Pos.z);
        bool seen = !NfLight.Blocked(eye2, lp);
        if (!seen)
        {
            // lamps hang at walls: try a point a little into the room as well
            var to = eye2 - lp;
            float len = to.magnitude;
            if (len > 0.5f) seen = !NfLight.Blocked(eye2, lp + to / len * 0.4f);
        }
        l.Seen = seen;
        l.SeenAt = now;
        l.SeenFrom = eye2;
        return seen;
    }

    private static bool SphereInFrustum(Vector3 c, float r)
    {
        for (int i = 0; i < 6; i++)
        {
            ref var n = ref frustum[i];
            if (n.x * c.x + n.y * c.y + n.z * c.z + n.d < -r) return false;
        }
        return true;
    }

    private static MaterialPropertyBlock TexBlock(Texture t, Color c) => Block(3, c, t);

    /// Model matrix that puts the full-screen mesh (corners at +-1, z 0.5) on the near plane of this
    /// frame's camera, so a shader with a fixed depth test (Sprites/Default tests "less or equal")
    /// covers every pixel. The product view * projection * this is the near-plane quad in clip space.
    private static Matrix4x4 NearQuadMatrix(in Frame f) =>
        (f.Proj * f.ViewM).inverse * Matrix4x4.Translate(new Vector3(0f, 0f, -1.499f));

    /// The game ships no additive shader. Sprites/Default blends "one, one minus source alpha" after
    /// multiplying its colour by its alpha; with the tint (k, k, k, 1/k) that becomes
    /// dst * (1 - a / k) + rgb * a: for k = 32 an additive glow within 3 per cent. (Drawn with the plain
    /// tint instead, a glow was an opaque dark sheet: a glow plane under the eye blacked out half the
    /// picture, a red one sat on the view as a patch.)
    private static readonly Color AdditiveViaSprite = new(32f, 32f, 32f, 1f / 32f);

    private static MaterialPropertyBlock SpriteBlock(Color c) => Block(2, c);

    private static MaterialPropertyBlock FigureBlock(in Billboard fig) =>
        Block(3, fig.Tint, fig.Texture.Alive() ? fig.Texture : Texture2D.whiteTexture);

    private static Matrix4x4 FigureMatrix(in Billboard fig, Vector3 camYaw)
    {
        var p = new Vector3(fig.Position.x, fig.Base, fig.Position.y);
        if (fig.Flat)
        {
            // lying on the floor, centred on the position: the quad's height runs along the map's y
            float fw = fig.Width > 0f ? fig.Width : fig.Height;
            return Matrix4x4.TRS(new Vector3(p.x, p.y + 0.03f, p.z - fig.Height * 0.5f), Quaternion.Euler(90f, 0f, 0f), new Vector3(fw, fig.Height, 1f));
        }
        var to = new Vector3(p.x, 0f, p.z) - camYaw;
        if (to.sqrMagnitude < 1e-6f) to = Vector3.forward;
        // turned about the vertical only, so that +Z of the picture looks away from the eye
        to = to.normalized;
        float w = fig.Width > 0f ? fig.Width : fig.Height;
        if (fig.FlipX) w = -w;
        return new Matrix4x4
        {
            m00 = to.z * w, m20 = -to.x * w, m11 = fig.Height, m02 = to.x, m22 = to.z,
            m03 = p.x, m13 = p.y, m23 = p.z, m33 = 1f
        };
    }

    private static int DrawSurface(GpuPrim p, in Matrix4x4 m, Material prepass, Material mulEq, bool opaquePath, bool redraw = false)
    {
        int n = 0;
        if (p.Mat.Mode == MatMode.Mask)
        {
            cb.DrawMesh(p.Mesh, m, p.SurfaceMat ??= NfShaders.CutoutMat(p.Tex, p.Mat.Cutoff), 0, 0);
            n++;
            if (p.Data.Tinted) { cb.DrawMesh(p.Mesh, m, mulEq, 0, 0); n++; }
            return n;
        }
        if (opaquePath)
        {
            cb.DrawMesh(p.Mesh, m, p.SurfaceMat ??= NfShaders.OpaqueMat(p.Tex), 0, 0);
            n++;
            if (p.Data.Tinted) { cb.DrawMesh(p.Mesh, m, mulEq, 0, 0); n++; }
        }
        else
        {
            if (!redraw) { cb.DrawMesh(p.Mesh, m, prepass, 0, 0); n++; }
            cb.DrawMesh(p.Mesh, m, p.SpriteMat ??= NfShaders.SpriteMat(p.Tex), 0, 0, SpriteBlock(Color.white));
            n++;
        }
        return n;
    }

    // ------------------------------------------------------------------ the hand
    private static float walkPhase;

    private static int DrawHand(in Frame f)
    {
        var v = f.View;
        // hand space: +Z forward; Unity view space looks down -Z
        var handView = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
        cb.SetViewProjectionMatrices(handView, Matrix4x4.Perspective(58f, Aspect, 0.02f, 5f));
        if (f.Moving) walkPhase += Time.deltaTime * 9f;
        float bobY = Mathf.Sin(walkPhase) * 0.012f, bobX = Mathf.Cos(walkPhase * 0.5f) * 0.01f;
        float lit = Mathf.Clamp01(NfLight.Lum(f.Ambient) + 0.3f);
        var solid = Col(BlendMode.One, BlendMode.Zero, true, CompareFunction.LessEqual);
        if (v.PredatorVision)
        {
            var m = Matrix4x4.Translate(new Vector3(bobX, bobY - 0.02f, 0f));
            cb.DrawMesh(NfProc.Claws(), m, solid, 0, 0, ColorBlock(new Color(1f * f.Grade.r + 0.3f, 0.7f, 0.7f, 1f)));
            return 1;
        }
        // The torch leans with the difference between head and torch heading (it trails the turn).
        float lag = NfMath.WrapAngle(v.FlashlightDir - v.Heading);
        var pos = NfHand.Rest + new Vector3(bobX, bobY, 0f);
        var rot = Quaternion.Euler(-4f, -6f - lag * Mathf.Rad2Deg * 0.8f, 0f);
        var tm = Matrix4x4.TRS(pos, rot, Vector3.one);
        // Hand and torch stand in the torch's own stray light: never as dark as the room around them.
        // Culled, because each mesh carries its ink line as a second, inverted shell (see NfHand).
        lit = Mathf.Clamp01(NfLight.Lum(f.Ambient) * 0.5f + 0.56f);
        var shape = Col(BlendMode.One, BlendMode.Zero, true, CompareFunction.LessEqual, CullMode.Back);
        cb.DrawMesh(NfHand.Torch(), tm, shape, 0, 0, ColorBlock(new Color(lit, lit, lit, 1f)));
        cb.DrawMesh(NfHand.Glove(), tm, shape, 0, 0, ColorBlock(NfHand.GloveTint(v.HandColor, lit)));
        cb.DrawMesh(NfProc.Lens(), tm, solid, 0, 0, ColorBlock(new Color(1f, 1f, 1f, 1f) * Mathf.Clamp01(v.FlashlightPower)));
        // the lens glow
        var glow = NfShaders.AdditiveMat(NfProc.Glow());
        var gm = tm * Matrix4x4.TRS(new Vector3(0f, -0.13f, 0.095f), Quaternion.identity, new Vector3(0.26f, 0.26f, 1f));
        if (glow.Alive()) cb.DrawMesh(NfProc.Billboard(), gm, glow, 0, 0);
        return 4;
    }

    // ------------------------------------------------------------------ culling
    private static void ExtractFrustum(in Matrix4x4 m)
    {
        SetPlane(0, m.m30 + m.m00, m.m31 + m.m01, m.m32 + m.m02, m.m33 + m.m03);
        SetPlane(1, m.m30 - m.m00, m.m31 - m.m01, m.m32 - m.m02, m.m33 - m.m03);
        SetPlane(2, m.m30 + m.m10, m.m31 + m.m11, m.m32 + m.m12, m.m33 + m.m13);
        SetPlane(3, m.m30 - m.m10, m.m31 - m.m11, m.m32 - m.m12, m.m33 - m.m13);
        SetPlane(4, m.m30 + m.m20, m.m31 + m.m21, m.m32 + m.m22, m.m33 + m.m23);
        SetPlane(5, m.m30 - m.m20, m.m31 - m.m21, m.m32 - m.m22, m.m33 - m.m23);
    }

    private static void SetPlane(int i, float x, float y, float z, float d)
    {
        float l = Mathf.Sqrt(x * x + y * y + z * z);
        frustum[i] = (x / l, y / l, z / l, d / l);
    }

    private static bool InFrustum(in Bounds b)
    {
        Vector3 c = b.center, e = b.extents;
        for (int i = 0; i < 6; i++)
        {
            ref var n = ref frustum[i];
            float r = e.x * Mathf.Abs(n.x) + e.y * Mathf.Abs(n.y) + e.z * Mathf.Abs(n.z);
            if (n.x * c.x + n.y * c.y + n.z * c.z + n.d < -r) return false;
        }
        return true;
    }
}
