// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * SpriteSnapshot - draws a handful of the game's own SpriteRenderers (a player with hat, skin and
 * visor, a pet, a trap of some role) into a small RenderTexture, which the renderer then stands up
 * in the world as a figure. The picture stays on the graphics card: no read-back, no CPU copy, so a
 * figure can be refreshed several times a second and walks with its real animation.
 *
 * Isolation is by layer: the renderers are moved to layer 30 (named by nobody in the game) for one
 * manual camera render and put back in a finally. Sprite masking is suspended for the same moment,
 * because the body, skin and visor only show inside the player's sight mask, and the isolation
 * camera sees no mask at all.
 */

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nightfall;

internal sealed class Snapshot
{
    public RenderTexture Rt;
    public float W, H;           // world size of the picture
    public float Bottom;         // world y of the picture's bottom edge (top-down space)
    public float CenterX;
    public bool FacesLeft;       // the captured pose looks to the left
    public float At = -99f, FailedAt = -99f;
    public bool Valid => Rt != null && Rt.IsCreated() && W > 0f;

    public void Release()
    {
        try { if (Rt != null) { Rt.Release(); UnityEngine.Object.Destroy(Rt); } } catch { }
        Rt = null;
        W = 0f;
    }
}

internal static class SpriteSnapshot
{
    public const int IsolationLayer = 30;
    private static GameObject camGo;
    private static Camera cam;
    private static readonly List<(GameObject go, int layer)> moved = new(16);
    private static readonly List<(SpriteRenderer r, SpriteMaskInteraction m)> masked = new(16);

    private static Camera Cam()
    {
        if (cam != null) return cam;
        camGo = new GameObject("NightfallSnapshotCam");
        UnityEngine.Object.DontDestroyOnLoad(camGo);
        cam = camGo.AddComponent<Camera>();
        cam.orthographic = true;
        cam.cullingMask = 1 << IsolationLayer;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        cam.nearClipPlane = -100f;
        cam.farClipPlane = 100f;
        cam.allowMSAA = false;
        cam.allowHDR = false;
        cam.enabled = false;
        return cam;
    }

    /// Renders `rs` into `s`. pxPerUnit decides the sharpness, maxPx caps the texture edge.
    private static int logged;

    public static bool Capture(List<SpriteRenderer> rs, Snapshot s, float pxPerUnit, int maxPx, bool facesLeft)
    {
        if (rs.Count == 0) return false;
        moved.Clear();
        masked.Clear();
        try
        {
            var b = rs[0].bounds;
            for (int i = 1; i < rs.Count; i++) b.Encapsulate(rs[i].bounds);
            float fh = Mathf.Clamp(b.size.y * 1.04f, 0.1f, 8f);
            float fw = Mathf.Clamp(b.size.x * 1.04f, 0.1f, 8f);
            int ph = Mathf.Clamp(Mathf.RoundToInt(fh * pxPerUnit), 16, maxPx);
            int pw = Mathf.Clamp(Mathf.RoundToInt(fw * pxPerUnit), 16, maxPx);
            ph = (ph + 15) / 16 * 16;
            pw = (pw + 15) / 16 * 16;
            fw = fh * pw / ph;
            if (s.Rt == null || s.Rt.width != pw || s.Rt.height != ph)
            {
                s.Release();
                s.Rt = new RenderTexture(pw, ph, 16, RenderTextureFormat.ARGB32)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                };
                s.Rt.hideFlags = HideFlags.HideAndDontSave;
                s.Rt.Create();
            }
            foreach (var r in rs)
            {
                moved.Add((r.gameObject, r.gameObject.layer));
                r.gameObject.layer = IsolationLayer;
                masked.Add((r, r.maskInteraction));
                r.maskInteraction = SpriteMaskInteraction.None;
            }
            var c = Cam();
            c.orthographicSize = fh * 0.5f;
            c.aspect = fw / fh;
            c.transform.position = new Vector3(b.center.x, b.center.y, -50f);
            c.targetTexture = s.Rt;
            c.Render();
            c.targetTexture = null;
            s.W = fw;
            s.H = fh;
            s.Bottom = b.center.y - fh * 0.5f;
            s.CenterX = b.center.x;
            s.FacesLeft = facesLeft;
            s.At = Time.time;
            if (NightfallDiag.Active && logged < 6)
            {
                logged++;
                var sb = new System.Text.StringBuilder();
                foreach (var r in rs) sb.Append(r.name).Append(' ').Append(r.bounds.size.x.ToString("F2")).Append('x').Append(r.bounds.size.y.ToString("F2")).Append("; ");
                NightfallPlugin.Logger?.LogInfo($"[Nightfall/Diag] snapshot {pw}x{ph} px for {fw:F2}x{fh:F2} units, ortho {c.orthographic}: {sb}");
            }
            return true;
        }
        catch (Exception e)
        {
            s.FailedAt = Time.time;
            NightfallPlugin.Logger?.LogWarning($"[Nightfall] snapshot failed: {e.Message}");
            return false;
        }
        finally
        {
            foreach (var (go, layer) in moved) { try { if (go != null) go.layer = layer; } catch { } }
            foreach (var (r, m) in masked) { try { if (r != null) r.maskInteraction = m; } catch { } }
            moved.Clear();
            masked.Clear();
        }
    }

    public static void Dispose()
    {
        try { if (camGo != null) UnityEngine.Object.Destroy(camGo); } catch { }
        camGo = null;
        cam = null;
    }
}
