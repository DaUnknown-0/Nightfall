// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfWorld - the map package of the current map on the graphics card.
 *
 * Prepare() is called from the per-frame driver. It works out which package the current map wants,
 * reads it on a worker thread (Nf2Package), and when the worker is done creates the meshes and
 * textures on the main thread in one go. After that the world is static except for doors (coupled
 * to the game's own doors by distance) and the spin/bob animations, which only change the matrix a
 * primitive is drawn with.
 *
 * The floor raster (height.bin) answers GroundAt for the eye, the figures and the rides.
 */

using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Nightfall;

internal sealed class GpuPrim
{
    public PrimData Data;
    public Mesh Mesh;
    public MatData Mat;
    public Texture Tex;
    public Texture EmTex;       // baked glow of the self-lit parts, or null
    public int Door = -1;       // index into NfWorld.Doors
    public int Anim = -1;       // index into Pack.Anims
    public bool Ride;           // ride_ node: follows the game's moving platform
    public Bounds Bounds;       // Unity space, widened by the door/anim travel
}

/// A light that brightens its surroundings on screen: a lamp of meta.json or a glowing part of the
/// model (self_ and add_ materials). Picture only; who can be seen is decided by NfLight.LampsAt.
internal sealed class NfLamp
{
    public Vector3 Pos;          // Unity space
    public float Radius, Strength, Flicker;
    public bool FromMeta;
    public bool Seen;            // line of sight from the eye, cached
    public float SeenAt = -99f;
    public Vector2 SeenFrom;
}

internal sealed class GpuDoor
{
    public MetaDoor Meta;
    public OpenableDoor Game;
    public float Open = 1f;
}

internal static class NfWorld
{
    public static PackData Pack { get; private set; }
    public static readonly List<GpuPrim> Prims = new();
    public static readonly List<GpuDoor> Doors = new();
    public static readonly List<NfLamp> Lamps = new();
    /// The package brings baked glow (emissiveTexture): the glowing parts' light is in it, with shadows,
    /// so no lamps are derived from them.
    public static bool HasEmission { get; private set; }
    private const int MaxDerivedLamps = 96;
    private static readonly List<Texture2D> textures = new();

    private static string wantKey, loadingKey;
    private static Thread worker;
    private static volatile PackData loaded;
    private static volatile string loadError;
    private static float nextRetry;

    /// The model is on the graphics card and can be drawn.
    public static bool Ready { get; private set; }
    /// Set by the view each frame it actually drew the world.
    public static bool Visible { get; set; }
    public static string LoadedKey => Ready ? Pack?.Key : null;
    public static string LoadedSha => Ready ? Pack?.Sha : null;

    // ------------------------------------------------------------------ which package
    private static Type atlasMaps;
    private static System.Reflection.PropertyInfo atlasActive;
    private static bool atlasProbed;

    /// Key of the Unknown's Atlas map being played, or null.
    public static string AtlasActiveKey()
    {
        try
        {
            if (!atlasProbed)
            {
                atlasProbed = true;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "UnknownsAtlas") continue;
                    atlasMaps = asm.GetType("UnknownsAtlas.AtlasMaps");
                    atlasActive = atlasMaps?.GetProperty("ActiveKey", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    break;
                }
            }
            return atlasActive?.GetValue(null) as string;
        }
        catch { return null; }
    }

    /// Package key for the map being played: one of the eleven map keys, or null.
    public static string PackKeyForCurrentMap()
    {
        var ship = ShipStatus.Instance;
        if (ship == null) return null;
        string atlas = AtlasActiveKey();
        if (!string.IsNullOrEmpty(atlas)) return atlas.ToLowerInvariant();
        string n = ship.name.ToLowerInvariant();
        if (n.Contains("dleks")) return null;       // the mirrored Skeld has no package of its own
        if (n.Contains("skeld")) return "skeld";
        if (n.Contains("mira")) return "mira";
        if (n.Contains("polus")) return "polus";
        if (n.Contains("airship")) return "airship";
        if (n.Contains("fungle")) return "fungle";
        return null;
    }

    /// Key and the start of the SHA-256 of the package this player would use, for the handshake.
    /// Empty if there is none. Hashing happens once per file and is cached.
    public static string PackIdentity()
    {
        string key = PackKeyForCurrentMap();
        if (key == null) return "";
        if (Ready && Pack.Key == key) return key + ":" + Pack.Sha.Substring(0, 12);
        string path = Nf2Package.PathFor(key);
        if (path == null) return "";
        try
        {
            var fi = new System.IO.FileInfo(path);
            string stamp = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            if (stamp != idStamp)
            {
                idStamp = stamp;
                idValue = key + ":" + Nf2Package.Sha256(path).Substring(0, 12);
            }
            return idValue;
        }
        catch { return ""; }
    }
    private static string idStamp, idValue = "";

    // ------------------------------------------------------------------ loading
    public static void Prepare()
    {
        string key = PackKeyForCurrentMap();
        if (key != wantKey)
        {
            wantKey = key;
            if (Pack != null && Pack.Key != key) Reset();
        }
        // a package read for a map that was left in the meantime is not kept
        if (loaded != null && loaded.Key != key) loaded = null;
        if (key == null || Ready) return;

        if (loaded != null && loaded.Key == key)
        {
            var p = loaded;
            loaded = null;
            Build(p);
            return;
        }
        if (loadError != null)
        {
            NightfallPlugin.Logger?.LogWarning($"[Nightfall] package '{loadingKey}' not usable: {loadError}");
            loadError = null;
            loadingKey = null;
            nextRetry = Time.time + 30f;
            return;
        }
        if (worker != null || Time.time < nextRetry) return;
        string path = Nf2Package.PathFor(key);
        if (path == null)
        {
            nextRetry = Time.time + 5f;
            return;
        }
        loadingKey = key;
        var t = new Thread(() =>
        {
            try { IL2CPP.il2cpp_thread_attach(IL2CPP.il2cpp_domain_get()); } catch { }
            try { loaded = Nf2Package.Load(key, path); }
            catch (Exception e) { loadError = e.Message; }
            finally { worker = null; }
        }) { IsBackground = true, Name = "Nightfall package" };
        worker = t;
        t.Start();
    }

    private static void Build(PackData p)
    {
        var t0 = DateTime.UtcNow;
        try
        {
            NfShaders.Probe();
            CompressedTextures = UncompressedTextures = 0;
            TextureBytes = 0;
            foreach (var img in p.Images)
            {
                textures.Add(MakeTexture(img));
                img.Data = null; img.Encoded = null;     // one picture's memory at a time
            }
            for (int i = 0; i < p.Doors.Count; i++) Doors.Add(new GpuDoor { Meta = p.Doors[i] });
            BuildLamps(p);
            CoupleDoors();
            foreach (var d in p.Prims)
            {
                var mesh = new Mesh { name = "nf_" + d.Node };
                if (d.Pos.Length > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.vertices = d.Pos;
                mesh.normals = d.Nrm;
                mesh.uv = d.Uv;
                if (d.Col != null) mesh.colors = d.Col;
                mesh.triangles = d.Idx;
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                var mat = p.Mats[d.Mat];
                var gp = new GpuPrim
                {
                    Data = d, Mesh = mesh, Mat = mat,
                    Tex = mat.Image >= 0 && mat.Image < textures.Count ? textures[mat.Image] : null,
                    EmTex = mat.Emissive >= 0 && mat.Emissive < textures.Count ? textures[mat.Emissive] : null,
                    Bounds = new Bounds((d.Min + d.Max) * 0.5f, d.Max - d.Min),
                };
                if (d.Group != null)
                {
                    gp.Door = Doors.FindIndex(x => x.Meta.Node == d.Group);
                    gp.Anim = p.Anims.FindIndex(x => x.Node == d.Group);
                    gp.Ride = d.Group.StartsWith("ride_");
                    if (gp.Ride) gp.Bounds.Expand(new Vector3(30f, 2f, 30f));
                    if (gp.Door >= 0)
                    {
                        var s = Doors[gp.Door].Meta.Slide;
                        gp.Bounds.Encapsulate(new Bounds(gp.Bounds.center + s, gp.Bounds.size));
                    }
                    if (gp.Anim >= 0)
                    {
                        float r = Mathf.Max(gp.Bounds.extents.magnitude, 0.1f);
                        var a = p.Anims[gp.Anim];
                        var c = a.Pivot ?? d.Pivot;
                        gp.Bounds.Encapsulate(new Bounds(c, Vector3.one * (r * 2f + Vector3.Distance(c, gp.Bounds.center) * 2f + a.Amp * 2f)));
                    }
                }
                // free the managed copies, the GPU has them now
                d.Pos = null; d.Nrm = null; d.Uv = null; d.Col = null; d.Idx = null;
                Prims.Add(gp);
            }
            foreach (var img in p.Images) { img.Data = null; img.Encoded = null; }
            Pack = p;
            Ready = true;
            // The decoded pictures and vertex arrays were large managed arrays; in a 32-bit game the
            // heap they leave behind is address space other mods need. Give it back once, now (the
            // package is built while nobody is moving: intro or prebuild).
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
            }
            catch { }
            NightfallPlugin.Logger?.LogInfo(
                $"[Nightfall] package '{p.Key}' ready: {p.Triangles} triangles, {Prims.Count} primitives, {textures.Count} textures "
                + $"({CompressedTextures} compressed, {UncompressedTextures} not, {TextureBytes / 1048576} MB on the card), "
                + $"{p.Lights.Count} lights, {Doors.Count} doors; read {p.LoadMs:0} ms, built {(DateTime.UtcNow - t0).TotalMilliseconds:0} ms; "
                + $"managed heap {GC.GetTotalMemory(false) / 1048576} MB.");
        }
        catch (Exception e)
        {
            NightfallPlugin.Logger?.LogError($"[Nightfall] package '{p.Key}' could not be built: {e}");
            Reset();
            nextRetry = Time.time + 60f;
        }
    }

    /// The lamps of meta.json, plus one derived lamp per cluster of glowing surface (screens, lamps,
    /// lava, light bands) in cells of 1.2 x 1.2 x 1.5 units. Static parts only (doors and animations
    /// move). Runs before the vertex arrays are freed.
    private static void BuildLamps(PackData p)
    {
        Lamps.Clear();
        HasEmission = false;
        foreach (var m in p.Mats) if (m.Emissive >= 0) HasEmission = true;
        foreach (var l in p.Lights)
        {
            float lum = Mathf.Clamp(NfLight.Lum(l.Color), 0.5f, 1.2f);
            Lamps.Add(new NfLamp { Pos = l.Pos, Radius = Mathf.Clamp(l.Radius * 0.75f, 1f, 6f), Strength = lum, Flicker = l.Flicker, FromMeta = true });
        }
        var cells = new Dictionary<(int, int, int), (Vector3 sum, float area)>();
        foreach (var d in p.Prims)
        {
            var mat = p.Mats[d.Mat];
            if (mat.Kind == MatKind.Lit || d.Group != null || d.Pos == null || d.Idx == null) continue;
            var pos = d.Pos; var idx = d.Idx;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                var a = pos[idx[t]]; var b = pos[idx[t + 1]]; var c = pos[idx[t + 2]];
                float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                if (area <= 0f) continue;
                // a dark vertex colour is not a light (a black frame of a screen)
                if (d.Col != null)
                {
                    var k = d.Col[idx[t]];
                    float lum = NfLight.Lum(k);
                    if (lum < 0.15f) continue;
                    area *= Mathf.Clamp01(lum);
                }
                var m = (a + b + c) / 3f;
                var key = (Mathf.FloorToInt(m.x / 1.2f), Mathf.FloorToInt(m.z / 1.2f), Mathf.FloorToInt(m.y / 1.5f));
                cells.TryGetValue(key, out var cur);
                cells[key] = (cur.sum + m * area, cur.area + area);
            }
        }
        var derived = new List<NfLamp>();
        if (HasEmission) cells.Clear();
        foreach (var kv in cells)
        {
            float area = kv.Value.area;
            if (area < 0.012f) continue;
            var c = kv.Value.sum / area;
            bool nearMeta = false;
            foreach (var l in p.Lights) if ((l.Pos - c).sqrMagnitude < 0.8f * 0.8f) { nearMeta = true; break; }
            if (nearMeta) continue;
            float s = Mathf.Sqrt(area);
            derived.Add(new NfLamp
            {
                Pos = c,
                Radius = Mathf.Clamp(1.1f + 2.4f * s, 1.2f, 3.2f),
                Strength = Mathf.Clamp(0.3f + 1.0f * s, 0.3f, 0.7f),
            });
        }
        derived.Sort((x, y) => y.Strength.CompareTo(x.Strength));
        for (int i = 0; i < derived.Count && i < MaxDerivedLamps; i++) Lamps.Add(derived[i]);
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] lamps on screen: {p.Lights.Count} from meta.json, {Mathf.Min(derived.Count, MaxDerivedLamps)} from glowing parts ({derived.Count} found){(HasEmission ? "; baked glow in the package, none derived" : "")}.");
    }

    private static bool compressFailed;
    internal static int CompressedTextures, UncompressedTextures;
    internal static long TextureBytes;

    /// One texture of the package on the graphics card. Pre-compressed DDS blocks go up as they are.
    /// Everything else (PNG decoded on the worker, JPG and large PNG decoded here by Unity) is
    /// compressed to DXT1 (no alpha) or DXT5 here, before it is uploaded: a quarter to an eighth of the
    /// memory, the same picture for the stylised textures of the packages. Afterwards the texture is
    /// made non-readable, so no copy stays in the process; only the graphics card holds it.
    private static Texture2D MakeTexture(ImgData img)
    {
        Texture2D t;
        bool readyBlocks = img.Data != null && IsCompressed(img.Format);
        if (img.Data != null)
        {
            t = new Texture2D(img.W, img.H, img.Format, img.Levels > 1);
            unsafe
            {
                fixed (byte* b = img.Data) t.LoadRawTextureData((IntPtr)b, img.Data.Length);
            }
        }
        else
        {
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            ImageConversion.LoadImage(t, img.Encoded, false);
        }
        if (!readyBlocks && !compressFailed && t.width % 4 == 0 && t.height % 4 == 0)
        {
            try { t.Compress(false); }
            catch (Exception e)
            {
                compressFailed = true;
                NightfallPlugin.Logger?.LogWarning($"[Nightfall] texture compression not available, textures stay uncompressed: {e.Message}");
            }
        }
        t.Apply(false, true);
        if (IsCompressed(t.format)) CompressedTextures++; else UncompressedTextures++;
        TextureBytes += GpuBytes(t);
        t.wrapMode = TextureWrapMode.Repeat;
        t.filterMode = FilterMode.Trilinear;
        t.anisoLevel = 4;
        t.hideFlags = HideFlags.HideAndDontSave;
        UnityEngine.Object.DontDestroyOnLoad(t);
        return t;
    }

    private static bool IsCompressed(TextureFormat f) =>
        f == TextureFormat.DXT1 || f == TextureFormat.DXT5 || f == TextureFormat.BC7 || f == TextureFormat.BC4 || f == TextureFormat.BC5;

    private static long GpuBytes(Texture2D t)
    {
        int bpp = t.format switch
        {
            TextureFormat.DXT1 or TextureFormat.BC4 => 4,
            TextureFormat.DXT5 or TextureFormat.BC7 or TextureFormat.BC5 => 8,
            TextureFormat.RGB24 => 32,       // uploaded as 32 bit
            _ => 32,
        };
        long px = (long)t.width * t.height;
        return px * bpp / 8 * (t.mipmapCount > 1 ? 4 : 3) / 3;
    }

    /// Ties each door of the package to the nearest door of the game (within two units).
    private static void CoupleDoors()
    {
        try
        {
            var all = ShipStatus.Instance != null ? ShipStatus.Instance.AllDoors : null;
            if (all == null) return;
            foreach (var d in Doors)
            {
                float best = 2f;
                foreach (var g in all)
                {
                    if (g == null) continue;
                    var gp = g.transform.position;
                    float dist = Vector2.Distance(new Vector2(gp.x, gp.y), d.Meta.Game);
                    if (dist < best) { best = dist; d.Game = g; }
                }
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] door coupling failed: {e.Message}"); }
    }

    public static void Tick(float dt)
    {
        if (!Ready) return;
        foreach (var d in Doors)
        {
            float want = 1f;
            try { if (d.Game != null) want = d.Game.IsOpen ? 1f : 0f; } catch { d.Game = null; }
            d.Open = Mathf.MoveTowards(d.Open, want, dt * 2.6f);
        }
    }

    /// Model matrix of a primitive this frame (identity for static ones).
    public static Matrix4x4 MatrixOf(GpuPrim p, float time)
    {
        var m = Matrix4x4.identity;
        if (p.Ride) m = Matrix4x4.Translate(NightfallRides.PlatformOffset());
        if (p.Door >= 0)
        {
            var d = Doors[p.Door];
            float t = d.Open * d.Open * (3f - 2f * d.Open);
            m = Matrix4x4.Translate(d.Meta.Slide * t);
        }
        if (p.Anim >= 0)
        {
            var a = Pack.Anims[p.Anim];
            if (a.Kind == "bob")
                m = Matrix4x4.Translate(a.Axis * (a.Amp * Mathf.Sin(time * a.Speed * Mathf.Deg2Rad))) * m;
            else
            {
                var c = a.Pivot ?? p.Data.Pivot;
                m = Matrix4x4.Translate(c) * Matrix4x4.Rotate(Quaternion.AngleAxis(time * a.Speed % 360f, a.Axis))
                    * Matrix4x4.Translate(-c) * m;
            }
        }
        return m;
    }

    public static float? GroundAt(float x, float y) => Ready ? Nf2Package.HeightAt(Pack, x, y) : null;

    /// Is (x, y) inside a room the package marks as outdoor (sky instead of ceiling)?
    public static bool Outdoor(float x, float y)
    {
        if (!Ready) return false;
        foreach (var r in Pack.Rooms)
            if (!r.Indoor && Inside(r.Poly, x, y)) return true;
        return false;
    }

    private static bool Inside(Vector2[] poly, float x, float y)
    {
        bool c = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].y > y) != (poly[j].y > y)
                && x < (poly[j].x - poly[i].x) * (y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                c = !c;
        return c;
    }

    public static void Hide() => Visible = false;

    public static void Reset()
    {
        Ready = false;
        Visible = false;
        foreach (var p in Prims) { try { if (p.Mesh != null) UnityEngine.Object.Destroy(p.Mesh); } catch { } }
        Prims.Clear();
        foreach (var t in textures) { try { if (t != null) UnityEngine.Object.Destroy(t); } catch { } }
        textures.Clear();
        Doors.Clear();
        Lamps.Clear();
        NfShaders.ReleaseTextureMaterials();
        Pack = null;
        loaded = null;
        wantKey = null;
        nextRetry = 0f;
    }
}
