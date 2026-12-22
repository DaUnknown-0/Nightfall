// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * Nf2Package - finds, checks and reads a map package (format .nf2, see VORGABE.md in the rework
 * folder). Everything in here runs on a worker thread and touches no Unity object: the ZIP is
 * opened, meta.json and height.bin are read, scene.glb is parsed into plain arrays already in Unity
 * space, and the textures are decoded (PNG on this thread, DDS passed through as compressed blocks).
 * The main thread then only creates meshes and textures from finished arrays (NfWorld).
 *
 * WHERE PACKAGES COME FROM
 *   NIGHTFALL_MODELS_DIR if set (tests), otherwise BepInEx/nightfall-models, where Nf2Fetch puts the
 *   published packages. A package that is listed in the catalogue must match its size and SHA-256 or
 *   it is refused; a test folder is taken as it is. Either way the handshake carries the first
 *   characters of the SHA-256, so the view only comes up when everyone has the same package
 *   (NightfallHandshake.EveryoneHasWorld).
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using UnityEngine;

namespace Nightfall;

internal enum MatKind { Lit, Self, Add }
internal enum MatMode { Opaque, Mask, Blend }

internal sealed class MatData
{
    public string Name = "";
    public MatKind Kind;
    public MatMode Mode;
    public float Cutoff = 0.5f;
    public Color Factor = Color.white;
    public int Image = -1;
    public int Emissive = -1;                    // lit_ only: baked glow of the self-lit parts (VORGABE.md)
    public Color EmissiveFactor = Color.white;
}

internal sealed class PrimData
{
    public string Node = "", Room = "", Group;   // Group: door_/spin_/bob_/ride_ node name, or null
    public Vector3[] Pos;
    public Vector2[] Uv;
    public Color[] Col;                          // vertex colour times material factor, or null
    public int[] Idx;
    public int Mat;
    public Vector3 Min, Max;
    public Vector3 Pivot;                        // world origin of the group node
    public bool Tinted;                          // Col differs from white somewhere
}

internal sealed class ImgData
{
    public int W, H, Levels;
    public byte[] Data;          // mip chain, Unity row order (RGBA32) or DDS block order
    public TextureFormat Format;
    public bool TopFirst;        // DDS: rows are stored top first, so UVs are NOT flipped for it
    public byte[] Encoded;       // fallback: JPG or unusual PNG, decoded on the main thread
}

internal sealed class MetaLight
{
    public Vector3 Pos;          // Unity space
    public Color Color;
    public float Radius, Flicker;
}

internal sealed class MetaDoor
{
    public string Node = "";
    public Vector2 Game;
    public Vector3 Slide;        // Unity space
}

internal sealed class MetaAnim
{
    public string Node = "", Kind = "spin";
    public Vector3 Axis = Vector3.up;   // Unity space
    public float Speed = 90f, Amp = 0.1f;
    public Vector3? Pivot;
}

internal sealed class MetaRoom
{
    public string Name = "";
    public bool Indoor = true;
    public float Ceiling = float.NaN;            // rooms[].ceiling (MapForge), NaN if not given
    public Vector2[] Poly = Array.Empty<Vector2>();
}

internal sealed class PackData
{
    public string Key = "", Path = "", Sha = "";
    public long Size;
    public float Eye = 0.72f;
    public Color AmbientDark = new(0.05f, 0.06f, 0.09f), AmbientLit = new(0.85f, 0.85f, 0.85f);
    public Color FogColor = new(0.02f, 0.03f, 0.05f);
    public float FogStart = 6f, FogEnd = 22f;
    public string Sky = "none";
    public float[] Height;
    public int HW, HH;
    public float HX0, HY0, HCell = 0.1f;
    public readonly List<MetaRoom> Rooms = new();
    public readonly List<MetaLight> Lights = new();
    public readonly List<MetaDoor> Doors = new();
    public readonly List<MetaAnim> Anims = new();
    public readonly List<MatData> Mats = new();
    public readonly List<PrimData> Prims = new();
    public readonly List<ImgData> Images = new();
    public int Triangles;
    public double LoadMs;
    /// Distance to the model at eye height, for keeping the camera out of walls (NfEyeGuard).
    public NfEyeField EyeField;
}

internal static class Nf2Package
{
    /// Published packages: key, size in bytes, SHA-256 (hex), see Nf2Catalog and Nf2Fetch. A file
    /// listed here must match exactly or it is not used. A test folder (NIGHTFALL_MODELS_DIR) is
    /// taken as it is.
    private static (string key, long size, string sha)[] Catalog =>
        Nf2Fetch.Active ? Nf2Catalog.Files : Array.Empty<(string, long, string)>();

    // Limits of the format (VORGABE.md, "Grenzen je Karte"). Beyond them a package is refused rather
    // than allowed to take the frame rate down for everyone in the lobby.
    public const int MaxTriangles = 350_000, MaxPrimitives = 120, MaxTextures = 6, MaxTextureEdge = 4096;
    public const int MaxEmissive = 4, MaxEmissiveEdge = 2048;
    public const long MaxBytes = 40L * 1024 * 1024;

    public static string Folder
    {
        get
        {
            string env = Environment.GetEnvironmentVariable("NIGHTFALL_MODELS_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            return System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "nightfall-models");
        }
    }

    public static string PathFor(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        try
        {
            string p = System.IO.Path.Combine(Folder, key + ".nf2");
            var fi = new FileInfo(p);
            if (!fi.Exists) return null;
            // a catalogued package of another size is an older release that is being replaced
            foreach (var c in Catalog)
                if (c.key == key && c.size != fi.Length) return null;
            return p;
        }
        catch { return null; }
    }

    public static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        using var h = SHA256.Create();
        return Convert.ToHexString(h.ComputeHash(s)).ToLowerInvariant();
    }

    /// Reads the whole package. Throws with a readable message on anything wrong.
    public static PackData Load(string key, string path)
    {
        var t0 = DateTime.UtcNow;
        var fi = new FileInfo(path);
        if (fi.Length > MaxBytes) throw new InvalidDataException($"package is {fi.Length / 1048576} MB, the limit is 40 MB");
        var pack = new PackData { Key = key, Path = path, Size = fi.Length, Sha = Sha256(path) };
        foreach (var c in Catalog)
        {
            if (c.key != key) continue;
            if (c.size != pack.Size || !string.Equals(c.sha, pack.Sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("package does not match the catalogue (size or SHA-256)");
        }

        using var zip = ZipFile.OpenRead(path);
        byte[] Read(string name)
        {
            var e = zip.GetEntry(name) ?? zip.GetEntry(name.Replace('\\', '/')) ?? zip.GetEntry(name.Replace('/', '\\'));
            if (e == null) return null;
            using var s = e.Open();
            // straight into an array of the right size: a stream in between held the 40 MB twice
            var data = new byte[e.Length];
            for (int at = 0; at < data.Length;)
            {
                int n = s.Read(data, at, data.Length - at);
                if (n <= 0) throw new InvalidDataException(name + " is cut short");
                at += n;
            }
            return data;
        }

        var metaBytes = Read("meta.json") ?? throw new InvalidDataException("meta.json missing");
        ReadMeta(pack, metaBytes);
        if (pack.Height == null)
        {
            var hb = Read("height.bin");
            if (hb != null) ReadHeight(pack, hb);
        }
        var glbBytes = Read("scene.glb") ?? throw new InvalidDataException("scene.glb missing");
        Gltf.Parse(pack, glbBytes, i => Read($"tex/{i}.dds"));
        pack.EyeField = NfEyeField.Build(pack);
        pack.LoadMs = (DateTime.UtcNow - t0).TotalMilliseconds;
        return pack;
    }

    // ------------------------------------------------------------------ meta.json
    private static Color Col(JsonElement e, Color fallback)
    {
        try
        {
            if (e.ValueKind != JsonValueKind.Array) return fallback;
            float r = e[0].GetSingle(), g = e[1].GetSingle(), b = e[2].GetSingle();
            float a = e.GetArrayLength() > 3 ? e[3].GetSingle() : 1f;
            return new Color(r, g, b, a);
        }
        catch { return fallback; }
    }

    private static float F(JsonElement o, string name, float fallback)
    {
        try { return o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback; }
        catch { return fallback; }
    }

    private static Vector3 GameToUnity(JsonElement a) =>
        new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());   // (x, h, y) is already Unity order

    private static void ReadMeta(PackData pack, byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var r = doc.RootElement;
        if (r.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Number && fmt.GetInt32() != 2)
            throw new InvalidDataException($"meta.json format {fmt.GetInt32()}, this Nightfall reads format 2");
        pack.Eye = F(r, "eye", 0.72f);
        if (r.TryGetProperty("ambient", out var amb))
        {
            if (amb.TryGetProperty("dark", out var d)) pack.AmbientDark = Col(d, pack.AmbientDark);
            if (amb.TryGetProperty("lit", out var l)) pack.AmbientLit = Col(l, pack.AmbientLit);
        }
        if (r.TryGetProperty("fog", out var fog))
        {
            if (fog.TryGetProperty("color", out var fc)) pack.FogColor = Col(fc, pack.FogColor);
            pack.FogStart = F(fog, "start", pack.FogStart);
            pack.FogEnd = Math.Max(pack.FogStart + 0.5f, F(fog, "end", pack.FogEnd));
        }
        if (r.TryGetProperty("sky", out var sky) && sky.TryGetProperty("kind", out var sk) && sk.ValueKind == JsonValueKind.String)
            pack.Sky = sk.GetString() ?? "none";
        if (r.TryGetProperty("height", out var h))
        {
            pack.HX0 = F(h, "x0", 0f);
            pack.HY0 = F(h, "y0", 0f);
            pack.HCell = Math.Max(0.01f, F(h, "cell", 0.1f));
            pack.HW = (int)F(h, "w", 0f);
            pack.HH = (int)F(h, "h", 0f);
        }
        if (r.TryGetProperty("rooms", out var rooms) && rooms.ValueKind == JsonValueKind.Array)
            foreach (var e in rooms.EnumerateArray())
            {
                var mr = new MetaRoom();
                if (e.TryGetProperty("name", out var n)) mr.Name = n.GetString() ?? "";
                if (e.TryGetProperty("indoor", out var ind) && (ind.ValueKind == JsonValueKind.False)) mr.Indoor = false;
                if (e.TryGetProperty("ceiling", out var ce) && ce.ValueKind == JsonValueKind.Number) mr.Ceiling = ce.GetSingle();
                if (e.TryGetProperty("poly", out var poly) && poly.ValueKind == JsonValueKind.Array)
                {
                    var pts = new List<Vector2>();
                    foreach (var p in poly.EnumerateArray()) pts.Add(new Vector2(p[0].GetSingle(), p[1].GetSingle()));
                    mr.Poly = pts.ToArray();
                }
                pack.Rooms.Add(mr);
            }
        if (r.TryGetProperty("lights", out var lights) && lights.ValueKind == JsonValueKind.Array)
            foreach (var e in lights.EnumerateArray())
            {
                try
                {
                    pack.Lights.Add(new MetaLight
                    {
                        Pos = GameToUnity(e.GetProperty("pos")),
                        Color = e.TryGetProperty("color", out var c) ? Col(c, Color.white) : Color.white,
                        Radius = Math.Max(0.2f, F(e, "radius", 4f)),
                        Flicker = NfMath.Clamp01(F(e, "flicker", 0f)),
                    });
                }
                catch { }
            }
        if (r.TryGetProperty("doors", out var doors) && doors.ValueKind == JsonValueKind.Array)
            foreach (var e in doors.EnumerateArray())
            {
                try
                {
                    var g = e.GetProperty("game");
                    var s = e.GetProperty("slide");
                    pack.Doors.Add(new MetaDoor
                    {
                        Node = e.GetProperty("node").GetString() ?? "",
                        Game = new Vector2(g[0].GetSingle(), g[1].GetSingle()),
                        // slide is (dx, dh, dy) in game terms, i.e. Unity order already
                        Slide = new Vector3(s[0].GetSingle(), s[1].GetSingle(), s[2].GetSingle()),
                    });
                }
                catch { }
            }
        if (r.TryGetProperty("anims", out var anims) && anims.ValueKind == JsonValueKind.Array)
            foreach (var e in anims.EnumerateArray())
            {
                try
                {
                    var a = new MetaAnim
                    {
                        Node = e.GetProperty("node").GetString() ?? "",
                        Kind = e.TryGetProperty("kind", out var k) ? k.GetString() ?? "spin" : "spin",
                        Speed = F(e, "speed", 90f),
                        Amp = F(e, "amp", 0.1f),
                    };
                    // axis is (x, h, y) in game order like every other vector in meta.json = Unity order
                    if (e.TryGetProperty("axis", out var ax))
                        a.Axis = new Vector3(ax[0].GetSingle(), ax[1].GetSingle(), ax[2].GetSingle()).normalized;
                    if (e.TryGetProperty("pivot", out var pv)) a.Pivot = GameToUnity(pv);
                    pack.Anims.Add(a);
                }
                catch { }
            }
    }

    private static void ReadHeight(PackData pack, byte[] hb)
    {
        int n = hb.Length / 4;
        if (pack.HW <= 0 || pack.HH <= 0 || (long)pack.HW * pack.HH > n) return;
        var f = new float[pack.HW * pack.HH];
        Buffer.BlockCopy(hb, 0, f, 0, f.Length * 4);
        pack.Height = f;
    }

    /// Height of the floor at a game position, bilinear over the known cells; null where no cell
    /// around the point knows a floor.
    public static float? HeightAt(PackData p, float x, float y)
    {
        if (p?.Height == null) return null;
        float fx = (x - p.HX0) / p.HCell, fy = (y - p.HY0) / p.HCell;
        int i = (int)MathF.Floor(fx), j = (int)MathF.Floor(fy);
        float tx = fx - i, ty = fy - j;
        float sum = 0f, wsum = 0f;
        for (int dj = 0; dj <= 1; dj++)
            for (int di = 0; di <= 1; di++)
            {
                int ii = i + di, jj = j + dj;
                if (ii < 0 || jj < 0 || ii >= p.HW || jj >= p.HH) continue;
                float v = p.Height[jj * p.HW + ii];
                if (float.IsNaN(v)) continue;
                float w = (di == 0 ? 1f - tx : tx) * (dj == 0 ? 1f - ty : ty) + 1e-4f;
                sum += v * w;
                wsum += w;
            }
        return wsum > 0f ? sum / wsum : null;
    }
}

/// Minimal glTF 2.0 binary reader: triangles, POSITION, TEXCOORD_0, COLOR_0, the base colour
/// texture and factor, alpha mode, node hierarchy with TRS or matrix. Positions are baked into world
/// space and converted to Unity space (x, h, y) with the winding reversed (the axis flip mirrors).
internal static class Gltf
{
    private const int LargeEdge = 2048;
    private static int BigEndian(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

    public static void Parse(PackData pack, byte[] glb, Func<int, byte[]> dds)
    {
        if (glb.Length < 20 || BitConverter.ToUInt32(glb, 0) != 0x46546C67) throw new InvalidDataException("scene.glb is not a GLB file");
        int jsonLen = BitConverter.ToInt32(glb, 12);
        using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(glb, 20, jsonLen));
        int binOff = 20 + jsonLen + 8;
        int binLen = binOff - 8 < glb.Length ? BitConverter.ToInt32(glb, 20 + jsonLen) : 0;
        var root = doc.RootElement;

        JsonElement Arr(string n) => root.TryGetProperty(n, out var a) ? a : default;
        var views = Arr("bufferViews");
        var accs = Arr("accessors");

        // ---- images
        var images = Arr("images");
        int imgCount = images.ValueKind == JsonValueKind.Array ? images.GetArrayLength() : 0;
        if (imgCount > Nf2Package.MaxTextures + Nf2Package.MaxEmissive)
            throw new InvalidDataException($"{imgCount} textures, the limit is {Nf2Package.MaxTextures} colour + {Nf2Package.MaxEmissive} glow");
        for (int i = 0; i < imgCount; i++)
        {
            var img = new ImgData();
            var dd = dds(i);
            if (dd != null && Dds.TryRead(dd, img)) { pack.Images.Add(img); continue; }
            var im = images[i];
            byte[] bytes = null;
            if (im.TryGetProperty("bufferView", out var bv))
            {
                var v = views[bv.GetInt32()];
                int off = binOff + (v.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0);
                int len = v.GetProperty("byteLength").GetInt32();
                bytes = new byte[len];
                Buffer.BlockCopy(glb, off, bytes, 0, len);
            }
            if (bytes == null) throw new InvalidDataException("only embedded images are supported");
            // Above 2048 the managed decoder is not used: 4096 x 4096 RGBA with mips is 85 MB of managed
            // memory per picture, and six of them killed the 32-bit game in the load test. Unity's own
            // decoder (MakeTexture) does it natively, one picture at a time.
            bool large = bytes.Length > 24 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G'
                && (BigEndian(bytes, 16) > LargeEdge || BigEndian(bytes, 20) > LargeEdge);
            if (large)
            {
                int lw = BigEndian(bytes, 16), lh = BigEndian(bytes, 20);
                if (lw > Nf2Package.MaxTextureEdge || lh > Nf2Package.MaxTextureEdge) throw new InvalidDataException($"texture {i} is {lw}x{lh}, the limit is 4096");
                img.Encoded = bytes;
                pack.Images.Add(img);
                continue;
            }
            var rgba = PngDecoder.Decode(bytes, out int w, out int h);
            if (rgba != null)
            {
                if (w > Nf2Package.MaxTextureEdge || h > Nf2Package.MaxTextureEdge) throw new InvalidDataException($"texture {i} is {w}x{h}, the limit is 4096");
                img.W = w; img.H = h; img.Format = TextureFormat.RGBA32;
                img.Data = PngDecoder.FlipAndMip(rgba, w, h, out img.Levels);
                rgba = null;
                // fully opaque: three bytes per pixel, which the main thread then compresses to DXT1
                if (PngDecoder.Opaque(img.Data)) { img.Data = PngDecoder.ToRgb24(img.Data); img.Format = TextureFormat.RGB24; }
            }
            else img.Encoded = bytes;
            pack.Images.Add(img);
        }

        // ---- materials
        var mats = Arr("materials");
        var textures = Arr("textures");
        if (mats.ValueKind == JsonValueKind.Array)
            foreach (var m in mats.EnumerateArray())
            {
                var md = new MatData { Name = m.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "" };
                string ln = md.Name.ToLowerInvariant();
                md.Kind = ln.StartsWith("self_") ? MatKind.Self : ln.StartsWith("add_") ? MatKind.Add : MatKind.Lit;
                string mode = m.TryGetProperty("alphaMode", out var am) ? am.GetString() ?? "OPAQUE" : "OPAQUE";
                md.Mode = mode == "MASK" ? MatMode.Mask : mode == "BLEND" ? MatMode.Blend : MatMode.Opaque;
                if (m.TryGetProperty("alphaCutoff", out var ac)) md.Cutoff = ac.GetSingle();
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out var bf))
                        md.Factor = new Color(bf[0].GetSingle(), bf[1].GetSingle(), bf[2].GetSingle(), bf[3].GetSingle());
                    if (pbr.TryGetProperty("baseColorTexture", out var bt) && textures.ValueKind == JsonValueKind.Array)
                    {
                        var t = textures[bt.GetProperty("index").GetInt32()];
                        if (t.TryGetProperty("source", out var src)) md.Image = src.GetInt32();
                    }
                }
                if (md.Kind == MatKind.Lit && m.TryGetProperty("emissiveTexture", out var et) && textures.ValueKind == JsonValueKind.Array)
                {
                    var t = textures[et.GetProperty("index").GetInt32()];
                    if (t.TryGetProperty("source", out var src)) md.Emissive = src.GetInt32();
                    // glTF's default factor is 0; a package that ships the texture means it, so a missing
                    // factor counts as 1
                    if (m.TryGetProperty("emissiveFactor", out var ef))
                        md.EmissiveFactor = new Color(ef[0].GetSingle(), ef[1].GetSingle(), ef[2].GetSingle(), 1f);
                }
                pack.Mats.Add(md);
            }
        if (pack.Mats.Count == 0) pack.Mats.Add(new MatData { Name = "lit_default" });
        {
            var baseImgs = new HashSet<int>(); var emImgs = new HashSet<int>();
            foreach (var md in pack.Mats) { if (md.Image >= 0) baseImgs.Add(md.Image); if (md.Emissive >= 0) emImgs.Add(md.Emissive); }
            if (baseImgs.Count > Nf2Package.MaxTextures) throw new InvalidDataException($"{baseImgs.Count} colour textures, the limit is {Nf2Package.MaxTextures}");
            if (emImgs.Count > Nf2Package.MaxEmissive) throw new InvalidDataException($"{emImgs.Count} glow textures, the limit is {Nf2Package.MaxEmissive}");
            foreach (int e in emImgs)
                if (e < pack.Images.Count && Math.Max(pack.Images[e].W, pack.Images[e].H) > Nf2Package.MaxEmissiveEdge)
                    throw new InvalidDataException($"glow texture {e} is larger than {Nf2Package.MaxEmissiveEdge}");
        }

        // ---- nodes
        var nodes = Arr("nodes");
        var meshes = Arr("meshes");
        int nodeCount = nodes.ValueKind == JsonValueKind.Array ? nodes.GetArrayLength() : 0;
        var parent = new int[nodeCount];
        for (int i = 0; i < nodeCount; i++) parent[i] = -1;
        for (int i = 0; i < nodeCount; i++)
            if (nodes[i].TryGetProperty("children", out var ch))
                foreach (var c in ch.EnumerateArray()) parent[c.GetInt32()] = i;
        var world = new Matrix4x4[nodeCount];
        var done = new bool[nodeCount];
        Matrix4x4 WorldOf(int i)
        {
            if (done[i]) return world[i];
            var local = LocalMatrix(nodes[i]);
            world[i] = parent[i] >= 0 ? WorldOf(parent[i]) * local : local;
            done[i] = true;
            return world[i];
        }
        string Name(int i) => nodes[i].TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        string Ancestor(int i, Func<string, bool> pred)
        {
            for (int k = i; k >= 0; k = parent[k]) { string n = Name(k); if (pred(n)) return n; }
            return null;
        }
        int AncestorIndex(int i, Func<string, bool> pred)
        {
            for (int k = i; k >= 0; k = parent[k]) if (pred(Name(k))) return k;
            return -1;
        }
        static bool IsGroup(string n) => n.StartsWith("door_") || n.StartsWith("spin_") || n.StartsWith("bob_") || n.StartsWith("ride_");

        int tris = 0;
        // one buffer each for the whole package: it grows to the largest part instead of a new array per part
        float[] posBuf = null, uvBuf = null, colBuf = null;
        for (int i = 0; i < nodeCount; i++)
        {
            var nd = nodes[i];
            if (!nd.TryGetProperty("mesh", out var mi)) continue;
            var mesh = meshes[mi.GetInt32()];
            var M = WorldOf(i);
            int gi = AncestorIndex(i, IsGroup);
            string group = gi >= 0 ? Name(gi) : null;
            Vector3 pivot = Vector3.zero;
            if (gi >= 0) { var gp = WorldOf(gi); pivot = new Vector3(gp.m03, gp.m13, -gp.m23); }
            string room = Ancestor(i, n => n.StartsWith("room_")) ?? "";
            foreach (var pr in mesh.GetProperty("primitives").EnumerateArray())
            {
                if (pr.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue;   // triangles only
                var at = pr.GetProperty("attributes");
                int n = ReadVec(glb, binOff, views, accs, at.GetProperty("POSITION").GetInt32(), 3, ref posBuf);
                var pos = posBuf;
                float[] uv = null;
                if (at.TryGetProperty("TEXCOORD_0", out var ta)) { ReadVec(glb, binOff, views, accs, ta.GetInt32(), 2, ref uvBuf); uv = uvBuf; }
                float[] col = null; int colN = 4;
                if (at.TryGetProperty("COLOR_0", out var ca))
                {
                    colN = accs[ca.GetInt32()].GetProperty("type").GetString() == "VEC3" ? 3 : 4;
                    ReadVec(glb, binOff, views, accs, ca.GetInt32(), colN, ref colBuf);
                    col = colBuf;
                }
                int[] idx;
                if (pr.TryGetProperty("indices", out var ia)) idx = ReadIndices(glb, binOff, views, accs, ia.GetInt32());
                else { idx = new int[n]; for (int k = 0; k < n; k++) idx[k] = k; }
                int matIdx = pr.TryGetProperty("material", out var mt) ? mt.GetInt32() : 0;
                if (matIdx < 0 || matIdx >= pack.Mats.Count) matIdx = 0;
                var md = pack.Mats[matIdx];
                bool flipV = md.Image < 0 || md.Image >= pack.Images.Count || !pack.Images[md.Image].TopFirst;

                var p = new PrimData
                {
                    Node = Name(i), Room = room, Group = group, Mat = matIdx, Pivot = pivot,
                    Pos = new Vector3[n], Uv = new Vector2[n],
                };
                var mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                var mx = -mn;
                for (int k = 0; k < n; k++)
                {
                    var w = M.MultiplyPoint3x4(new Vector3(pos[k * 3], pos[k * 3 + 1], pos[k * 3 + 2]));
                    var u = new Vector3(w.x, w.y, -w.z);
                    p.Pos[k] = u;
                    mn = Vector3.Min(mn, u); mx = Vector3.Max(mx, u);
                    if (uv != null) p.Uv[k] = new Vector2(uv[k * 2], flipV ? 1f - uv[k * 2 + 1] : uv[k * 2 + 1]);
                }
                p.Min = mn; p.Max = mx;
                var f = md.Factor;
                bool tinted = f.r < 0.999f || f.g < 0.999f || f.b < 0.999f || f.a < 0.999f;
                if (col != null || tinted)
                {
                    p.Col = new Color[n];
                    for (int k = 0; k < n; k++)
                    {
                        var c = col == null ? Color.white
                            : new Color(col[k * colN], col[k * colN + 1], col[k * colN + 2], colN == 4 ? col[k * colN + 3] : 1f);
                        c = new Color(c.r * f.r, c.g * f.g, c.b * f.b, c.a * f.a);
                        p.Col[k] = c;
                        if (c.r < 0.995f || c.g < 0.995f || c.b < 0.995f) tinted = true;
                    }
                }
                p.Tinted = tinted;
                // mirrored axis: reverse every triangle
                for (int k = 0; k + 2 < idx.Length; k += 3) (idx[k + 1], idx[k + 2]) = (idx[k + 2], idx[k + 1]);
                p.Idx = idx;
                tris += idx.Length / 3;
                pack.Prims.Add(p);
            }
        }
        pack.Triangles = tris;
        if (tris > Nf2Package.MaxTriangles) throw new InvalidDataException($"{tris} triangles, the limit is {Nf2Package.MaxTriangles}");
        if (pack.Prims.Count > Nf2Package.MaxPrimitives) throw new InvalidDataException($"{pack.Prims.Count} primitives, the limit is {Nf2Package.MaxPrimitives}");
    }

    private static Matrix4x4 LocalMatrix(JsonElement n)
    {
        if (n.TryGetProperty("matrix", out var m))
        {
            // sixteen numbers, column by column
            float N(int i) => m[i].GetSingle();
            return new Matrix4x4
            {
                m00 = N(0), m10 = N(1), m20 = N(2), m30 = N(3), m01 = N(4), m11 = N(5), m21 = N(6), m31 = N(7),
                m02 = N(8), m12 = N(9), m22 = N(10), m32 = N(11), m03 = N(12), m13 = N(13), m23 = N(14), m33 = N(15)
            };
        }
        var t = Vector3.zero; var q = Quaternion.identity; var s = Vector3.one;
        if (n.TryGetProperty("translation", out var tt)) t = new Vector3(tt[0].GetSingle(), tt[1].GetSingle(), tt[2].GetSingle());
        if (n.TryGetProperty("rotation", out var rr)) q = new Quaternion(rr[0].GetSingle(), rr[1].GetSingle(), rr[2].GetSingle(), rr[3].GetSingle());
        if (n.TryGetProperty("scale", out var ss)) s = new Vector3(ss[0].GetSingle(), ss[1].GetSingle(), ss[2].GetSingle());
        return Matrix4x4.TRS(t, q, s);
    }

    /// Reads an accessor as floats into `r` (made larger when needed) and returns the number of elements.
    private static int ReadVec(byte[] glb, int binOff, JsonElement views, JsonElement accs, int ai, int comps, ref float[] r)
    {
        var a = accs[ai];
        int count = a.GetProperty("count").GetInt32();
        int ctype = a.GetProperty("componentType").GetInt32();
        var v = views[a.GetProperty("bufferView").GetInt32()];
        int off = binOff + (v.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int csize = ctype switch { 5126 => 4, 5123 => 2, 5122 => 2, 5121 => 1, 5120 => 1, _ => 4 };
        int stride = v.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : csize * comps;
        if (r == null || r.Length < count * comps) r = new float[count * comps];
        if (ctype == 5126 && stride == 4 * comps) { Buffer.BlockCopy(glb, off, r, 0, count * comps * 4); return count; }
        for (int i = 0; i < count; i++)
        {
            int p = off + i * stride;
            for (int c = 0; c < comps; c++)
            {
                int q = p + c * csize;
                r[i * comps + c] = ctype switch
                {
                    5126 => BitConverter.ToSingle(glb, q),
                    5123 => BitConverter.ToUInt16(glb, q) / 65535f,
                    5121 => glb[q] / 255f,
                    5122 => Math.Max(-1f, BitConverter.ToInt16(glb, q) / 32767f),
                    5120 => Math.Max(-1f, (sbyte)glb[q] / 127f),
                    _ => 0f,
                };
            }
        }
        return count;
    }

    private static int[] ReadIndices(byte[] glb, int binOff, JsonElement views, JsonElement accs, int ai)
    {
        var a = accs[ai];
        int count = a.GetProperty("count").GetInt32();
        int ctype = a.GetProperty("componentType").GetInt32();
        var v = views[a.GetProperty("bufferView").GetInt32()];
        int off = binOff + (v.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        var r = new int[count];
        for (int i = 0; i < count; i++)
            r[i] = ctype switch
            {
                5125 => (int)BitConverter.ToUInt32(glb, off + i * 4),
                5123 => BitConverter.ToUInt16(glb, off + i * 2),
                _ => glb[off + i],
            };
        return r;
    }
}

/// DDS header reader for the optional pre-compressed textures (tex/n.dds): BC1, BC3, BC7, with mips.
internal static class Dds
{
    public static bool TryRead(byte[] d, ImgData img)
    {
        try
        {
            if (d.Length < 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S') return false;
            int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16);
            int mips = Math.Max(1, BitConverter.ToInt32(d, 28));
            string four = System.Text.Encoding.ASCII.GetString(d, 84, 4);
            int off = 128;
            TextureFormat fmt;
            int blockBytes;
            if (four == "DXT1") { fmt = TextureFormat.DXT1; blockBytes = 8; }
            else if (four == "DXT5") { fmt = TextureFormat.DXT5; blockBytes = 16; }
            else if (four == "DX10")
            {
                int dxgi = BitConverter.ToInt32(d, 128);
                off += 20;
                if (dxgi == 98 || dxgi == 99) { fmt = TextureFormat.BC7; blockBytes = 16; }
                else if (dxgi == 71 || dxgi == 72) { fmt = TextureFormat.DXT1; blockBytes = 8; }
                else if (dxgi == 77 || dxgi == 78) { fmt = TextureFormat.DXT5; blockBytes = 16; }
                else return false;
            }
            else return false;
            if (w > Nf2Package.MaxTextureEdge || h > Nf2Package.MaxTextureEdge || w <= 0 || h <= 0) return false;
            long size = 0;
            int tw = w, th = h;
            for (int l = 0; l < mips; l++)
            {
                size += (long)Math.Max(1, (tw + 3) / 4) * Math.Max(1, (th + 3) / 4) * blockBytes;
                tw = Math.Max(1, tw / 2); th = Math.Max(1, th / 2);
            }
            if (off + size > d.Length) return false;
            img.W = w; img.H = h; img.Levels = mips; img.Format = fmt; img.TopFirst = true;
            img.Data = new byte[size];
            Buffer.BlockCopy(d, off, img.Data, 0, (int)size);
            return true;
        }
        catch { return false; }
    }
}
