// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * A small PNG decoder that runs on a worker thread. Unity's own ImageConversion.LoadImage only runs
 * on the main thread, and a few 2048 textures decoded there freeze the game for most of a second.
 * Decoding here keeps the main thread to one LoadRawTextureData per texture. Supports 8-bit grey,
 * grey+alpha, RGB, RGBA and palette images, non-interlaced (what every exporter writes by default).
 * Anything else returns null and the loader falls back to Unity's decoder on the main thread.
 */

using System;
using System.IO;
using System.IO.Compression;

namespace Nightfall;

internal static class PngDecoder
{
    /// RGBA32, rows top first (as stored in the file). Null if the file is not supported.
    public static byte[] Decode(byte[] data, out int width, out int height)
    {
        width = height = 0;
        try
        {
            if (data.Length < 33 || data[0] != 0x89 || data[1] != 0x50) return null;
            int pos = 8;
            int bitDepth = 0, colorType = 0, interlace = 0;
            byte[] palette = null, trns = null;
            using var idat = new MemoryStream();
            while (pos + 8 <= data.Length)
            {
                int len = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
                string type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
                int body = pos + 8;
                if (type == "IHDR")
                {
                    width = (data[body] << 24) | (data[body + 1] << 16) | (data[body + 2] << 8) | data[body + 3];
                    height = (data[body + 4] << 24) | (data[body + 5] << 16) | (data[body + 6] << 8) | data[body + 7];
                    bitDepth = data[body + 8];
                    colorType = data[body + 9];
                    interlace = data[body + 12];
                }
                else if (type == "PLTE") { palette = new byte[len]; Array.Copy(data, body, palette, 0, len); }
                else if (type == "tRNS") { trns = new byte[len]; Array.Copy(data, body, trns, 0, len); }
                else if (type == "IDAT") idat.Write(data, body, len);
                else if (type == "IEND") break;
                pos = body + len + 4;
            }
            if (bitDepth != 8 || interlace != 0 || width <= 0 || height <= 0) return null;
            int ch = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
            if (ch == 0) return null;
            int stride = width * ch;
            var raw = new byte[(stride + 1) * height];
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < raw.Length)
                {
                    int n = z.Read(raw, read, raw.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < raw.Length) return null;
            }
            var cur = new byte[stride];
            var prev = new byte[stride];
            var outp = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                int f = raw[y * (stride + 1)];
                Array.Copy(raw, y * (stride + 1) + 1, cur, 0, stride);
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= ch ? cur[i - ch] : 0;
                    int b = prev[i];
                    int c = i >= ch ? prev[i - ch] : 0;
                    int x = cur[i];
                    switch (f)
                    {
                        case 1: x += a; break;
                        case 2: x += b; break;
                        case 3: x += (a + b) >> 1; break;
                        case 4:
                            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                            x += pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                            break;
                    }
                    cur[i] = (byte)x;
                }
                int o = y * width * 4;
                for (int px = 0; px < width; px++, o += 4)
                {
                    switch (colorType)
                    {
                        case 0: outp[o] = outp[o + 1] = outp[o + 2] = cur[px]; outp[o + 3] = 255; break;
                        case 4: outp[o] = outp[o + 1] = outp[o + 2] = cur[px * 2]; outp[o + 3] = cur[px * 2 + 1]; break;
                        case 2: outp[o] = cur[px * 3]; outp[o + 1] = cur[px * 3 + 1]; outp[o + 2] = cur[px * 3 + 2]; outp[o + 3] = 255; break;
                        case 6: Buffer.BlockCopy(cur, px * 4, outp, o, 4); break;
                        case 3:
                            int idx = cur[px];
                            if (palette == null || idx * 3 + 2 >= palette.Length) return null;
                            outp[o] = palette[idx * 3]; outp[o + 1] = palette[idx * 3 + 1]; outp[o + 2] = palette[idx * 3 + 2];
                            outp[o + 3] = trns != null && idx < trns.Length ? trns[idx] : (byte)255;
                            break;
                    }
                }
                (prev, cur) = (cur, prev);
            }
            return outp;
        }
        catch { return null; }
    }

    /// Flips rows (PNG is top first, Unity textures start at the bottom) and builds the full mip
    /// chain with a 2x2 box filter. Returns the concatenated mip levels and the level count.
    public static bool Opaque(byte[] rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] != 255) return false;
        return true;
    }

    public static byte[] ToRgb24(byte[] rgba)
    {
        var o = new byte[rgba.Length / 4 * 3];
        for (int i = 0, j = 0; i < rgba.Length; i += 4, j += 3) { o[j] = rgba[i]; o[j + 1] = rgba[i + 1]; o[j + 2] = rgba[i + 2]; }
        return o;
    }

    public static byte[] FlipAndMip(byte[] rgba, int w, int h, out int levels)
    {
        levels = 1;
        int tw = w, th = h;
        long total = (long)w * h * 4;
        while (tw > 1 || th > 1) { tw = Math.Max(1, tw / 2); th = Math.Max(1, th / 2); total += (long)tw * th * 4; levels++; }
        var outp = new byte[total];
        int row = w * 4;
        for (int y = 0; y < h; y++) Buffer.BlockCopy(rgba, (h - 1 - y) * row, outp, y * row, row);
        int srcOff = 0, sw = w, sh = h, dstOff = w * h * 4;
        for (int l = 1; l < levels; l++)
        {
            int dw = Math.Max(1, sw / 2), dh = Math.Max(1, sh / 2);
            for (int y = 0; y < dh; y++)
            {
                int y0 = Math.Min(sh - 1, y * 2), y1 = Math.Min(sh - 1, y * 2 + 1);
                for (int x = 0; x < dw; x++)
                {
                    int x0 = Math.Min(sw - 1, x * 2), x1 = Math.Min(sw - 1, x * 2 + 1);
                    int a = srcOff + (y0 * sw + x0) * 4, b = srcOff + (y0 * sw + x1) * 4;
                    int c = srcOff + (y1 * sw + x0) * 4, d = srcOff + (y1 * sw + x1) * 4;
                    int o = dstOff + (y * dw + x) * 4;
                    // Alpha-weighted colour so cut-out edges do not bleed dark fringes into the mips.
                    int wa = outp[a + 3], wb = outp[b + 3], wc = outp[c + 3], wd = outp[d + 3];
                    int ws = wa + wb + wc + wd;
                    for (int k = 0; k < 3; k++)
                        outp[o + k] = ws > 0
                            ? (byte)((outp[a + k] * wa + outp[b + k] * wb + outp[c + k] * wc + outp[d + k] * wd + ws / 2) / ws)
                            : (byte)((outp[a + k] + outp[b + k] + outp[c + k] + outp[d + k] + 2) >> 2);
                    outp[o + 3] = (byte)((ws + 2) >> 2);
                }
            }
            srcOff = dstOff;
            dstOff += dw * dh * 4;
            sw = dw; sh = dh;
        }
        return outp;
    }
}
