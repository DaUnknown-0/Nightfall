// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * Nf2Fetch - brings the published map packages (Nf2Catalog) into BepInEx/nightfall-models.
 *
 * Once per session, from NightfallUpdater.Start: every catalogue package is checked against its size
 * and SHA-256, and what is missing or different is downloaded from the release of the public
 * Nightfall-Models repository that carries the catalogue's tag, one file after the other in the
 * background. A download is streamed into <key>.nf2.part, checked, and only then moved into place,
 * so a half-written file is never opened and the 32-bit game process never holds a package in memory
 * for the download.
 *
 * The work runs on thread-pool tasks without any Unity object; the coroutine only waits for them
 * and writes the log lines on the main thread.
 *
 * With NIGHTFALL_MODELS_DIR set (tests) nothing is checked or downloaded: that folder is used as it is.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Unity.IL2CPP.Utils;
using UnityEngine;

namespace Nightfall;

internal static class Nf2Fetch
{
    private const string Owner = "DaUnknown-0", Repo = "Nightfall-Models";

    // packages of the format before .nf2 that this mod downloaded itself; they are of no use any more
    private static readonly string[] Outdated = { "museum.nfm", "wald.nfm", "park.nfm" };

    private static bool started;
    private static HttpClient http;

    /// Short state for the report window: what is being fetched, or empty.
    public static volatile string Status = "";

    /// False while a test points the mod at its own package folder.
    public static bool Active =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NIGHTFALL_MODELS_DIR"));

    public static void Begin(MonoBehaviour host)
    {
        if (started || host == null) return;
        started = true;
        if (!Active || Nf2Catalog.Files.Length == 0) return;
        host.StartCoroutine(Run());
    }

    private static IEnumerator Run()
    {
        string folder = Nf2Package.Folder;
        var check = Task.Run(() => Missing(folder));
        while (!check.IsCompleted) yield return null;
        if (check.IsFaulted)
        {
            NightfallPlugin.Logger?.LogWarning($"[Nightfall] map packages could not be checked: {check.Exception?.GetBaseException().Message}");
            yield break;
        }
        var need = check.Result;
        if (need.Count == 0) yield break;

        long total = 0;
        foreach (var e in need) total += e.size;
        NightfallPlugin.Logger?.LogInfo($"[Nightfall] fetching {need.Count} map package(s), {total / 1048576f:0} MB, into {folder}.");

        int done = 0;
        foreach (var (key, size, sha) in need)
        {
            string name = key + ".nf2";
            string url = ReleaseFeed.DownloadUrl(Owner, Repo, Nf2Catalog.Tag, name);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                Status = $"fetching {name} ({done + 1}/{need.Count})";
                var job = Task.Run(() => Download(url, Path.Combine(folder, name), size, sha));
                while (!job.IsCompleted) yield return null;
                string error = job.IsFaulted ? job.Exception?.GetBaseException().Message : job.Result;
                if (error == null)
                {
                    NightfallPlugin.Logger?.LogInfo($"[Nightfall] map package {name} downloaded ({size / 1048576f:0.0} MB).");
                    break;
                }
                NightfallPlugin.Logger?.LogWarning($"[Nightfall] map package {name}: {error} (try {attempt}/3)");
                if (attempt == 3) break;
                float until = Time.realtimeSinceStartup + 10f * attempt;
                while (Time.realtimeSinceStartup < until) yield return null;
            }
            done++;
        }
        Status = "";
    }

    /// Catalogue entries whose file is missing, has another size or another SHA-256. Also clears
    /// what earlier sessions left behind.
    private static List<(string key, long size, string sha)> Missing(string folder)
    {
        var need = new List<(string, long, string)>();
        Directory.CreateDirectory(folder);
        foreach (var part in Directory.GetFiles(folder, "*.nf2.part"))
        {
            try { File.Delete(part); } catch { }
        }
        foreach (var old in Outdated)
        {
            try { File.Delete(Path.Combine(folder, old)); } catch { }
        }
        foreach (var e in Nf2Catalog.Files)
        {
            try
            {
                string p = Path.Combine(folder, e.key + ".nf2");
                var fi = new FileInfo(p);
                if (!fi.Exists || fi.Length != e.size || !string.Equals(Nf2Package.Sha256(p), e.sha, StringComparison.OrdinalIgnoreCase))
                    need.Add(e);
            }
            catch { need.Add(e); }
        }
        return need;
    }

    /// Streams one package to disk and puts it in place if it is the catalogued file. Returns null
    /// on success, otherwise what went wrong.
    private static string Download(string url, string path, long size, string sha)
    {
        string tmp = path + ".part";
        try
        {
            http ??= NewClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using (var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
            {
                if (!resp.IsSuccessStatusCode) return $"HTTP {(int)resp.StatusCode}";
                using var src = resp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult();
                using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                var buf = new byte[1 << 16];
                long got = 0;
                int n;
                while ((n = src.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult()) > 0)
                {
                    got += n;
                    if (got > size) return $"more than the expected {size} bytes";
                    dst.Write(buf, 0, n);
                }
            }
            long len = new FileInfo(tmp).Length;
            if (len != size) return $"size {len} instead of {size}";
            if (!string.Equals(Nf2Package.Sha256(tmp), sha, StringComparison.OrdinalIgnoreCase)) return "checksum does not match";
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return null;
        }
        catch (OperationCanceledException) { return "timed out"; }
        catch (Exception e) { return e.GetBaseException().Message; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static HttpClient NewClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"Nightfall/{NightfallPlugin.PluginVersion}");
        return c;
    }
}
