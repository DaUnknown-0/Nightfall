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
    /// Materials of NfShaders for this part, looked up at its first draw. The world and the materials of its
    /// textures go together (NfWorld.Reset).
    public Material SurfaceMat, SpriteMat, EmMat;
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
    /// The game's door this blade follows: a door of ShipStatus.AllDoors (OpenableDoor, sabotage doors)
    /// or a door the game moves itself (ManualDoor: the decontamination doors), or null.
    public SomeKindaDoor Game;
    public OpenableDoor Openable;   // Game as OpenableDoor (has IsOpen), or null
    public Collider2D Solid;        // the blocking collider of a ManualDoor: enabled = closed
    public bool Fallback;           // a stand-in blade made by the renderer, not part of the package
    public bool Listed;             // Game is in ShipStatus.AllDoors (the only doors the old version followed)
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

    /*
     * MAP VARIANTS. Some Atlas maps are built in more than one shape under the same Atlas key, and each
     * shape gets a package of its own:
     *   villa_large   the villa map in its large size (the house with its grounds around it),
     *   amberhive_2f  the hive map built with its second floor. The game lays both floors out side by
     *                 side on one plane and the stairs move the player from one to the other, so a single
     *                 package holds both floors at their game positions: nothing changes on the stairs,
     *                 no reload, and every player announces the same package whatever floor they are on.
     * Maps that other plugins register with Atlas arrive under their own Atlas key (for example
     * wintermanor, glacier, krampusmarket, polarwinter) and need no rule here.
     * The shape is read from the definition Atlas built the round with, so it is what everyone plays.
     * While a variant's own package is missing, the key the map had before is used, as before.
     */
    private static System.Reflection.FieldInfo atlasDefField;
    private static bool atlasDefProbed;
    private static object variantDef;
    private static string variantKey;

    /// The definition (AtlasMapDef) of the Atlas map being built or played, or null.
    private static object AtlasDef()
    {
        try
        {
            if (!atlasDefProbed)
            {
                atlasDefProbed = true;
                var builder = atlasMaps?.Assembly.GetType("UnknownsAtlas.AtlasMuseumBuilder");
                atlasDefField = builder?.GetField("D", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            }
            return atlasDefField?.GetValue(null);
        }
        catch { return null; }
    }

    private static T DefField<T>(object def, string name)
    {
        try
        {
            var f = def?.GetType().GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            return f != null && f.GetValue(def) is T v ? v : default;
        }
        catch { return default; }
    }

    /// The variant key of an Atlas map, or the Atlas key itself when the map has no variants.
    private static string VariantKey(string atlas)
    {
        if (atlas != "villa" && atlas != "amberhive") return atlas;
        var def = AtlasDef();
        if (def == null) return atlas;
        if (ReferenceEquals(def, variantDef) && variantKey != null) return variantKey;
        string key = atlas;
        if (DefField<string>(def, "Key")?.ToLowerInvariant() == atlas)
        {
            if (atlas == "villa")
            {
                // the house alone is 34 units wide, with its grounds the map is 50 wide
                float w = DefField<float>(def, "MaxX") - DefField<float>(def, "MinX");
                if (w > 40f) key = "villa_large";
            }
            else if (DefField<Array>(def, "Stairs")?.Length > 0)
            {
                // only the version with the second floor has stairs
                key = "amberhive_2f";
            }
        }
        variantDef = def;
        variantKey = key;
        loggedKeys = null;          // a new build of the map: say again which package it uses
        return key;
    }

    private static readonly Dictionary<string, (bool there, float at)> packThere = new();

    /// A package file for this key is in the package folder (checked again every few seconds).
    private static bool PackageThere(string key)
    {
        float now = Time.realtimeSinceStartup;
        if (packThere.TryGetValue(key, out var e) && now - e.at < 5f) return e.there;
        bool there = Nf2Package.PathFor(key) != null;
        packThere[key] = (there, now);
        return there;
    }

    private static string loggedKeys;

    private static IntPtr keyShip;
    private static string keyValue;
    private static long keyAt = long.MinValue;
    private const int KeyMs = 250;

    /// Package key for the map being played: a vanilla or Atlas map key, a variant key, or null. Asked several
    /// times a frame; worked out again four times a second and at once on a new map.
    public static string PackKeyForCurrentMap()
    {
        var ship = ShipStatus.Instance;
        if (!ship.Alive()) { keyShip = IntPtr.Zero; return null; }
        long now = Environment.TickCount64;
        if (ship.Pointer == keyShip && now - keyAt < KeyMs) return keyValue;
        keyValue = FindPackKey(ship);
        keyShip = ship.Pointer;
        keyAt = now;
        return keyValue;
    }

    private static string FindPackKey(ShipStatus ship)
    {
        string atlas = AtlasActiveKey();
        if (!string.IsNullOrEmpty(atlas))
        {
            atlas = atlas.ToLowerInvariant();
            string key = VariantKey(atlas);
            string used = key != atlas && !PackageThere(key) ? atlas : key;
            string log = key + "|" + used;
            if (log != loggedKeys)
            {
                loggedKeys = log;
                NightfallPlugin.Logger?.LogInfo(used == key
                    ? $"[Nightfall] package key for this map: '{key}'."
                    : $"[Nightfall] package key for this map: '{key}', its package is missing, '{used}' is used as before.");
            }
            return used;
        }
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
        if (Ready && Pack.Key == key)
        {
            if (!ReferenceEquals(Pack, idPack)) { idPack = Pack; idReady = key + ":" + Pack.Sha.Substring(0, 12); }
            return idReady;
        }
        // no package loaded: the file is looked at again twice a second, not every frame
        long now = Environment.TickCount64;
        if (key == idKey && now - idAt < 500) return idFile;
        idFile = FileIdentity(key);
        idKey = key;
        idAt = now;
        return idFile;
    }
    private static PackData idPack;
    private static string idReady, idKey, idFile;
    private static long idAt;

    private static string FileIdentity(string key)
    {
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
            var gameDoors = GameDoors();
            CoupleDoors(gameDoors);
            foreach (var d in p.Prims)
            {
                var mesh = new Mesh { name = "nf_" + d.Node };
                if (d.Pos.Length > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                // no normals: none of the shaders used here (NfShaders) reads them
                mesh.vertices = d.Pos.ToIl2Cpp();
                mesh.uv = d.Uv.ToIl2Cpp();
                if (d.Col != null) mesh.colors = d.Col.ToIl2Cpp();
                mesh.triangles = d.Idx.ToIl2Cpp();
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
                    if (gp.Ride) gp.Bounds.extents += new Vector3(15f, 1f, 15f);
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
                d.Pos = null; d.Uv = null; d.Col = null; d.Idx = null;
                Prims.Add(gp);
            }
            FallbackDoors(p, gameDoors);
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
                + $"managed heap {GC.GetTotalMemory(false) / 1048576} MB; "
                + (p.EyeField != null ? $"eye field {p.EyeField.W}x{p.EyeField.H}, {p.EyeField.Taken} cells taken, {p.EyeField.BuildMs:0} ms." : "no eye field."));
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
        // baked glow in the package: its light is in there already, nothing is derived
        if (!HasEmission) foreach (var d in p.Prims)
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

    /// Every door of the game on this map: the doors of ShipStatus.AllDoors (sabotage doors) and the doors
    /// the game moves itself, which are not in that list (ManualDoor: the decontamination doors of the
    /// mira and polus maps). Missing those left the decontamination blades of the packages uncoupled, and an
    /// uncoupled blade stands open, i.e. it was never seen.
    private static List<SomeKindaDoor> GameDoors()
    {
        var list = new List<SomeKindaDoor>();
        var seen = new HashSet<IntPtr>();
        listed.Clear();
        void Add(SomeKindaDoor d)
        {
            if (d.Alive() && seen.Add(d.Pointer)) list.Add(d);
        }
        var ship = ShipStatus.Instance;
        if (!ship.Alive()) return list;
        try { foreach (var g in ship.AllDoors) { Add(g); if (g.Alive()) listed.Add(g.Pointer); } }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] door list failed: {e.Message}"); }
        try
        {
            foreach (var kv in ship.Systems)
            {
                DeconSystem ds = null;
                try { ds = kv.Value?.TryCast<DeconSystem>(); } catch { }
                if (!ds.Alive()) continue;
                Add(ds.UpperDoor);
                Add(ds.LowerDoor);
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] decontamination doors not found: {e.Message}"); }
        try { foreach (var d in ship.GetComponentsInChildren<SomeKindaDoor>(true)) Add(d); }
        catch { }
        return list;
    }

    private static readonly HashSet<IntPtr> listed = new();

    /// Ties each door of the package to the nearest door of the game (within two units).
    private static void CoupleDoors(List<SomeKindaDoor> all)
    {
        try
        {
            foreach (var d in Doors)
            {
                float best = 2f;
                foreach (var g in all)
                {
                    if (!g.Alive()) continue;
                    Vector3 gp = g.Pos();
                    float dist = Vector2.Distance(new Vector2(gp.x, gp.y), d.Meta.Game);
                    if (dist < best) { best = dist; Attach(d, g); }
                }
            }
            WarnIfStale(all);
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] door coupling failed: {e.Message}"); }
    }

    /// A package built from an older floor plan shows walls where the map has none. The doors tell: when
    /// most doors of the game have no door of the package within a unit, the log says so.
    private static void WarnIfStale(List<SomeKindaDoor> all)
    {
        if (Doors.Count < 4) return;
        int seen = 0, lost = 0;
        foreach (var g in all)
        {
            if (!g.Alive()) continue;
            Vector3 gp = g.Pos();
            seen++;
            bool hit = false;
            foreach (var d in Doors)
                if (Vector2.Distance(new Vector2(gp.x, gp.y), d.Meta.Game) < 1f) { hit = true; break; }
            if (!hit) lost++;
        }
        if (seen >= 4 && lost * 2 > seen)
            NightfallPlugin.Logger?.LogWarning($"[Nightfall] the 3D package does not match this map: {lost} of {seen} doors have no counterpart, the package is probably older than the map");
    }

    private static void Attach(GpuDoor d, SomeKindaDoor g)
    {
        d.Game = g;
        d.Listed = listed.Contains(g.Pointer);
        d.Openable = null;
        d.Solid = null;
        try { d.Openable = g.TryCast<OpenableDoor>(); } catch { }
        if (!d.Openable.Alive()) d.Solid = SolidOf(g);
    }

    /// The collider that blocks the way while the door is shut.
    private static Collider2D SolidOf(SomeKindaDoor g)
    {
        try
        {
            var m = g.TryCast<ManualDoor>();
            if (m.Alive() && m.myCollider.Alive()) return m.myCollider;
        }
        catch { }
        try
        {
            foreach (var c in g.GetComponentsInChildren<BoxCollider2D>(true))
                if (c.Alive() && !c.isTrigger) return c;
        }
        catch { }
        return null;
    }

    /// Is the game's door open right now? Doors without a known state count as open (the old behaviour).
    public static bool DoorOpen(GpuDoor d)
    {
        if (!d.Game.Alive()) return true;
        if (DiagOldDoors && !d.Listed) return true;
        if (d.Openable.Alive()) return d.Openable.IsOpen;
        if (d.Solid.Alive()) return !d.Solid.IsEnabled();
        return true;
    }

    /// Autotest only: behave as before the fix (only doors of AllDoors follow the game, all others and the
    /// stand-in blades stay open), for pictures of the old state.
    internal static bool DiagOldDoors;

    /// A game door that no blade of the package follows (the mira package has none at its
    /// decontamination) gets a plain stand-in blade: the size of the door's blocking collider, from the
    /// floor to the ceiling of its room, sinking into the floor when the door opens. Picture only.
    private static void FallbackDoors(PackData p, List<SomeKindaDoor> all)
    {
        int made = 0;
        try
        {
            foreach (var g in all)
            {
                if (!g.Alive()) continue;
                bool taken = false;
                var gp = (Vector2)g.Pos();
                foreach (var d in Doors)
                    if ((d.Game.Alive() && d.Game.Pointer == g.Pointer) || Vector2.Distance(d.Meta.Game, gp) < 2.5f) { taken = true; break; }
                if (taken) continue;
                var col = SolidOf(g);
                if (!col.Alive()) continue;
                Bounds b = col.bounds;
                var c = (Vector2)b.center;
                float sx = b.size.x, sy = b.size.y;
                if (sx < 0.05f || sy < 0.05f || Mathf.Max(sx, sy) > 4f) continue;
                bool alongX = sx >= sy;
                float len = alongX ? sx : sy;
                float thick = Mathf.Clamp(Mathf.Min(sx, sy) * 0.35f, 0.08f, 0.2f);
                float floor = GroundAtPack(p, c.x, c.y) ?? 0f;
                float top = CeilingAt(p, c, alongX);
                var gd = new GpuDoor
                {
                    Meta = new MetaDoor { Node = "door_fallback_" + made, Game = gp, Slide = new Vector3(0f, -(top + 0.05f), 0f) },
                    Fallback = true,
                };
                Attach(gd, g);
                Doors.Add(gd);
                var mesh = DoorMesh(c, alongX, len, thick, floor, floor + top);
                var mat = new MatData { Name = "lit_door_fallback", Kind = MatKind.Lit, Mode = MatMode.Opaque };
                Vector3 min = ((Bounds)mesh.bounds).min; Vector3 max = ((Bounds)mesh.bounds).max;
                var data = new PrimData { Node = gd.Meta.Node, Group = gd.Meta.Node, Min = min, Max = max, Pivot = ((Bounds)mesh.bounds).center };
                var prim = new GpuPrim { Data = data, Mesh = mesh, Mat = mat, Tex = NfProc.DoorPanel(), Door = Doors.Count - 1, Bounds = mesh.bounds };
                prim.Bounds.Encapsulate(new Bounds(prim.Bounds.center + gd.Meta.Slide, prim.Bounds.size));
                Prims.Add(prim);
                made++;
                NightfallPlugin.Logger?.LogInfo($"[Nightfall] stand-in blade for game door '{g.name}' at ({c.x:F2}, {c.y:F2}), {len:F2} wide, {top:F2} high.");
            }
        }
        catch (Exception e) { NightfallPlugin.Logger?.LogWarning($"[Nightfall] stand-in doors failed: {e.Message}"); }
        int coupled = 0, outside = 0;
        foreach (var d in Doors)
        {
            if (d.Game.Alive() && !d.Fallback) coupled++;
            if (d.Game.Alive() && !d.Listed) outside++;
        }
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] doors: {all.Count} in the game ({listed.Count} in AllDoors), {coupled} of {p.Doors.Count} package blades coupled, "
            + $"{made} stand-in blades, {outside} blades follow a door outside AllDoors.");
    }

    private static float? GroundAtPack(PackData p, float x, float y) => Nf2Package.HeightAt(p, x, y);

    /// Ceiling height of the room the door stands in (or beside), 2.4 if the package does not say.
    private static float CeilingAt(PackData p, Vector2 c, bool alongX)
    {
        var across = alongX ? new Vector2(0f, 1f) : new Vector2(1f, 0f);
        float best = float.NaN;
        foreach (var at in new[] { c, c + across * 0.6f, c - across * 0.6f })
            foreach (var r in p.Rooms)
                if (r.Indoor && !float.IsNaN(r.Ceiling) && Inside(r.Poly, at.x, at.y))
                    best = float.IsNaN(best) ? r.Ceiling : Mathf.Max(best, r.Ceiling);
        return Mathf.Clamp(float.IsNaN(best) ? 2.4f : best + 0.02f, 1.6f, 3.6f);
    }

    /// A box for a stand-in blade, in the package's space (X = x, Y = height, Z = y, as the camera and the figures). The texture runs across the
    /// door on both faces (u) and up from the floor (v).
    private static Mesh DoorMesh(Vector2 c, bool alongX, float len, float thick, float y0, float y1)
    {
        var ax = alongX ? new Vector3(1f, 0f, 0f) : new Vector3(0f, 0f, 1f);    // along the blade
        var nx = alongX ? new Vector3(0f, 0f, 1f) : new Vector3(1f, 0f, 0f);    // across it
        var o = new Vector3(c.x, 0f, c.y);
        float hl = len * 0.5f, ht = thick * 0.5f;
        var pos = new List<Vector3>(24); var uv = new List<Vector2>(24); var idx = new List<int>(36);
        void Face(Vector3 a, Vector3 b, Vector3 cc, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
        {
            int i = pos.Count;
            pos.Add(a); pos.Add(b); pos.Add(cc); pos.Add(d);
            uv.Add(ua); uv.Add(ub); uv.Add(uc); uv.Add(ud);
            // both windings: the blade is seen from either side and from inside the light buffer's prepass
            idx.Add(i); idx.Add(i + 1); idx.Add(i + 2); idx.Add(i); idx.Add(i + 2); idx.Add(i + 3);
            idx.Add(i); idx.Add(i + 2); idx.Add(i + 1); idx.Add(i); idx.Add(i + 3); idx.Add(i + 2);
        }
        Vector3 P(float a, float n, float h) => o + ax * a + nx * n + new Vector3(0f, h, 0f);
        // the two faces
        Face(P(-hl, ht, y0), P(hl, ht, y0), P(hl, ht, y1), P(-hl, ht, y1), new(0, 0), new(1, 0), new(1, 1), new(0, 1));
        Face(P(hl, -ht, y0), P(-hl, -ht, y0), P(-hl, -ht, y1), P(hl, -ht, y1), new(0, 0), new(1, 0), new(1, 1), new(0, 1));
        // the two edges and the top, from the frame of the texture
        Face(P(-hl, -ht, y0), P(-hl, ht, y0), P(-hl, ht, y1), P(-hl, -ht, y1), new(0.005f, 0), new(0.02f, 0), new(0.02f, 1), new(0.005f, 1));
        Face(P(hl, ht, y0), P(hl, -ht, y0), P(hl, -ht, y1), P(hl, ht, y1), new(0.005f, 0), new(0.02f, 0), new(0.02f, 1), new(0.005f, 1));
        Face(P(-hl, ht, y1), P(hl, ht, y1), P(hl, -ht, y1), P(-hl, -ht, y1), new(0, 0.99f), new(1, 0.99f), new(1, 1), new(0, 1));
        var mesh = new Mesh { name = "nf_door_fallback" };
        mesh.vertices = pos.ToArray().ToIl2Cpp();
        mesh.uv = uv.ToArray().ToIl2Cpp();
        mesh.triangles = idx.ToArray().ToIl2Cpp();
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    public static void Tick(float dt)
    {
        if (!Ready) return;
        foreach (var d in Doors)
        {
            float want = 1f;
            try { want = DoorOpen(d) ? 1f : 0f; } catch { d.Game = null; d.Openable = null; d.Solid = null; }
            d.Open = Mathf.MoveTowards(d.Open, want, dt * 2.6f);
        }
    }

    /// Model matrix of a primitive this frame (identity for static ones).
    public static Matrix4x4 MatrixOf(GpuPrim p, float time)
    {
        var m = Matrix4x4.identity;
        if (!p.Ride && p.Door < 0 && p.Anim < 0) return m;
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

    /// Does the package have any outdoor room (then the sky can be seen from indoors too)?
    public static bool HasOutdoor
    {
        get
        {
            if (!Ready) return false;
            foreach (var r in Pack.Rooms)
                if (!r.Indoor) return true;
            return false;
        }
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
        foreach (var p in Prims) { try { if (p.Mesh.Alive()) UnityEngine.Object.Destroy(p.Mesh); } catch { } }
        Prims.Clear();
        foreach (var t in textures) { try { if (t.Alive()) UnityEngine.Object.Destroy(t); } catch { } }
        textures.Clear();
        Doors.Clear();
        Lamps.Clear();
        NfShaders.ReleaseTextureMaterials();
        Pack = null;
        idPack = null;
        loaded = null;
        wantKey = null;
        nextRetry = 0f;
    }
}
