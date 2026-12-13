// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfEyeField - how far the eye is from the nearest surface of the package, at eye height, everywhere.
 *
 * Built once per package on the loading thread, from the package itself: every solid triangle (not
 * add_, not glass, not a door blade or a moving part) is cut to the slab 0.50 to 1.00 above the floor at
 * its place, seen from above and written into a raster of 0.05 (a cell counts as taken when its centre
 * lies within half a cell of the cut piece), small enclosed free areas filled. From that raster comes a signed distance: positive in free
 * cells (distance to the nearest taken cell), negative in taken ones (distance to the nearest free
 * cell), exact Euclidean (Felzenszwalb and Huttenlocher). NfEyeGuard walks the eye up this field.
 *
 * Why the package and not the game's colliders: the walls of a package stand in front of the collider
 * line, and fittings, screens and furniture reach further, some without any collider. Only the model
 * knows where the eye would cut into it.
 */

using System;
using UnityEngine;

namespace Nightfall;

internal sealed class NfEyeField
{
    public const float CellSize = 0.05f, BandLo = 0.50f, BandHi = 1.00f;

    public float X0, Y0;
    public int W, H;
    /// Signed distance in millimetres, row by row (y), W per row.
    public short[] Mm;
    public int Taken;
    public double BuildMs;

    /// Signed distance at (x, y) in game units, bilinear; 9 outside the raster.
    public float Sample(float x, float y)
    {
        float fx = (x - X0) / CellSize, fy = (y - Y0) / CellSize;
        int i = (int)MathF.Floor(fx), j = (int)MathF.Floor(fy);
        if (i < 0 || j < 0 || i + 1 >= W || j + 1 >= H) return 9f;
        float tx = fx - i, ty = fy - j;
        int o = j * W + i;
        float a = Mm[o] * (1f - tx) + Mm[o + 1] * tx;
        float b = Mm[o + W] * (1f - tx) + Mm[o + W + 1] * tx;
        return (a * (1f - ty) + b * ty) * 0.001f;
    }

    public static NfEyeField Build(PackData p)
    {
        if (p.Height == null || p.HW <= 0 || p.HH <= 0) return null;
        var t0 = DateTime.UtcNow;
        var f = new NfEyeField
        {
            X0 = p.HX0, Y0 = p.HY0,
            W = (int)MathF.Ceiling(p.HW * p.HCell / CellSize) + 1,
            H = (int)MathF.Ceiling(p.HH * p.HCell / CellSize) + 1,
        };
        int W = f.W, H = f.H;
        var occ = new bool[W * H];
        var poly = new Vector3[8];
        var tmp = new Vector3[8];
        const float half = CellSize * 0.5f;
        foreach (var d in p.Prims)
        {
            if (d.Pos == null || d.Idx == null || d.Group != null) continue;
            var mat = p.Mats[d.Mat];
            if (mat.Kind == MatKind.Add || mat.Mode == MatMode.Blend) continue;
            var pos = d.Pos;
            var idx = d.Idx;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                // game order (x, y, h)
                var a = G(pos[idx[t]]); var b = G(pos[idx[t + 1]]); var c = G(pos[idx[t + 2]]);
                GroundNear(p, (a.x + b.x + c.x) / 3f, (a.y + b.y + c.y) / 3f, out float glo, out float ghi);
                float lo = glo + BandLo, hi = ghi + BandHi;
                if (Mathf.Max(a.z, Mathf.Max(b.z, c.z)) < lo || Mathf.Min(a.z, Mathf.Min(b.z, c.z)) > hi) continue;
                poly[0] = a; poly[1] = b; poly[2] = c;
                int n = Clip(poly, 3, tmp, lo, true);
                if (n < 2) continue;
                n = Clip(tmp, n, poly, hi, false);
                if (n < 1) continue;
                Raster(f, occ, poly, n, half);
            }
        }
        FillPockets(occ, W, H);
        int taken = 0;
        foreach (var o in occ) if (o) taken++;
        f.Taken = taken;
        var outside = Edt(occ, W, H, true);     // free cells: squared distance to the nearest taken cell
        var inside = Edt(occ, W, H, false);     // taken cells: squared distance to the nearest free cell
        f.Mm = new short[W * H];
        for (int k = 0; k < occ.Length; k++)
        {
            float mm = occ[k] ? -MathF.Sqrt(inside[k]) * CellSize * 1000f : MathF.Sqrt(outside[k]) * CellSize * 1000f;
            f.Mm[k] = (short)Mathf.Clamp(Mathf.Round(mm), -32000f, 32000f);
        }
        f.BuildMs = (DateTime.UtcNow - t0).TotalMilliseconds;
        return f;
    }

    // package vertices are in Unity space as the glTF reader leaves them: (x, height, y)
    private static Vector3 G(Vector3 u) => new(u.x, u.z, u.y);

    /// Floor heights near (x, y): lowest and highest value of the nearest ring of the height raster that has
    /// any (a wall between two levels counts for both).
    private static void GroundNear(PackData p, float x, float y, out float lo, out float hi)
    {
        int i = (int)MathF.Round((x - p.HX0) / p.HCell), j = (int)MathF.Round((y - p.HY0) / p.HCell);
        for (int r = 0; r <= 3; r++)
        {
            lo = float.NaN; hi = float.NaN;
            for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                {
                    if (Math.Max(Math.Abs(di), Math.Abs(dj)) != r) continue;
                    int ii = i + di, jj = j + dj;
                    if (ii < 0 || jj < 0 || ii >= p.HW || jj >= p.HH) continue;
                    float v = p.Height[jj * p.HW + ii];
                    if (float.IsNaN(v)) continue;
                    if (float.IsNaN(lo) || v < lo) lo = v;
                    if (float.IsNaN(hi) || v > hi) hi = v;
                }
            if (!float.IsNaN(lo)) return;
        }
        lo = hi = 0f;
    }

    /// Small enclosed free areas (the inside of a hollow cabinet, a gap within a wall) count as taken: the
    /// slope of the field would otherwise lead the eye into them. 4-neighbour regions below PocketCells.
    private const int PocketCells = 800;     // 2 square units

    private static void FillPockets(bool[] occ, int W, int H)
    {
        var seen = new bool[W * H];
        var queue = new int[W * H];
        var members = new System.Collections.Generic.List<int>();
        for (int start = 0; start < occ.Length; start++)
        {
            if (occ[start] || seen[start]) continue;
            int head = 0, tail = 0;
            queue[tail++] = start;
            seen[start] = true;
            members.Clear();
            while (head < tail)
            {
                int k = queue[head++];
                if (members.Count <= PocketCells) members.Add(k);
                int x = k % W, y = k / W;
                if (x > 0) Visit(k - 1);
                if (x + 1 < W) Visit(k + 1);
                if (y > 0) Visit(k - W);
                if (y + 1 < H) Visit(k + W);
            }
            if (tail < PocketCells) foreach (var k in members) occ[k] = true;

            void Visit(int n)
            {
                if (occ[n] || seen[n]) return;
                seen[n] = true;
                queue[tail++] = n;
            }
        }
    }

    /// Sutherland-Hodgman against the plane h = level, keeping the part above (or below).
    private static int Clip(Vector3[] src, int n, Vector3[] dst, float level, bool keepAbove)
    {
        int m = 0;
        for (int k = 0; k < n; k++)
        {
            var a = src[k];
            var b = src[(k + 1) % n];
            bool ina = keepAbove ? a.z >= level : a.z <= level;
            bool inb = keepAbove ? b.z >= level : b.z <= level;
            if (ina && m < dst.Length) dst[m++] = a;
            if (ina != inb && m < dst.Length)
            {
                float t = (level - a.z) / (b.z - a.z);
                dst[m++] = a + (b - a) * t;
            }
        }
        return m;
    }

    private static void Raster(NfEyeField f, bool[] occ, Vector3[] poly, int n, float half)
    {
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        for (int k = 0; k < n; k++)
        {
            bx0 = Mathf.Min(bx0, poly[k].x); bx1 = Mathf.Max(bx1, poly[k].x);
            by0 = Mathf.Min(by0, poly[k].y); by1 = Mathf.Max(by1, poly[k].y);
        }
        int i0 = Math.Max(0, (int)MathF.Floor((bx0 - half - f.X0) / CellSize));
        int i1 = Math.Min(f.W - 1, (int)MathF.Ceiling((bx1 + half - f.X0) / CellSize));
        int j0 = Math.Max(0, (int)MathF.Floor((by0 - half - f.Y0) / CellSize));
        int j1 = Math.Min(f.H - 1, (int)MathF.Ceiling((by1 + half - f.Y0) / CellSize));
        for (int j = j0; j <= j1; j++)
        {
            float py = f.Y0 + j * CellSize;
            for (int i = i0; i <= i1; i++)
            {
                int o = j * f.W + i;
                if (occ[o]) continue;
                float px = f.X0 + i * CellSize;
                bool pos = true, neg = true;
                float best = float.MaxValue;
                for (int k = 0; k < n; k++)
                {
                    var a = poly[k];
                    var b = poly[(k + 1) % n];
                    float dx = b.x - a.x, dy = b.y - a.y;
                    float L = dx * dx + dy * dy;
                    float t = L > 1e-12f ? Mathf.Clamp01(((px - a.x) * dx + (py - a.y) * dy) / L) : 0f;
                    float ex = px - a.x - dx * t, ey = py - a.y - dy * t;
                    best = Mathf.Min(best, ex * ex + ey * ey);
                    float cr = dx * (py - a.y) - dy * (px - a.x);
                    pos &= cr >= 0f;
                    neg &= cr <= 0f;
                }
                if (best <= half * half || (n >= 3 && (pos || neg))) occ[o] = true;
            }
        }
    }

    /// Squared Euclidean distance (in cells) of every cell to the nearest cell whose occ equals
    /// `toTaken`; cells that already are such cells get 0. Felzenszwalb and Huttenlocher, rows then columns.
    private static float[] Edt(bool[] occ, int W, int H, bool toTaken)
    {
        const float Far = 1e10f;
        var g = new float[W * H];
        for (int k = 0; k < g.Length; k++) g[k] = occ[k] == toTaken ? 0f : Far;
        int n = Math.Max(W, H);
        var fbuf = new float[n];
        var dbuf = new float[n];
        var v = new int[n];
        var z = new float[n + 1];
        for (int j = 0; j < H; j++)
        {
            for (int i = 0; i < W; i++) fbuf[i] = g[j * W + i];
            Dt1(fbuf, W, dbuf, v, z);
            for (int i = 0; i < W; i++) g[j * W + i] = dbuf[i];
        }
        for (int i = 0; i < W; i++)
        {
            for (int j = 0; j < H; j++) fbuf[j] = g[j * W + i];
            Dt1(fbuf, H, dbuf, v, z);
            for (int j = 0; j < H; j++) g[j * W + i] = dbuf[j];
        }
        return g;
    }

    /// Where the parabolas of q and r meet.
    private static float Meet(float[] f, int q, int r) => ((f[q] + (float)q * q) - (f[r] + (float)r * r)) / (2f * q - 2f * r);

    private static void Dt1(float[] f, int n, float[] d, int[] v, float[] z)
    {
        int k = 0;
        v[0] = 0;
        z[0] = float.MinValue;
        z[1] = float.MaxValue;
        for (int q = 1; q < n; q++)
        {
            float s = Meet(f, q, v[k]);
            // z[0] is the lowest float, s never falls below it: k stays >= 0
            while (s <= z[k]) { k--; s = Meet(f, q, v[k]); }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = float.MaxValue;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            float dq = q - v[k];
            d[q] = dq * dq + f[v[k]];
        }
    }
}
