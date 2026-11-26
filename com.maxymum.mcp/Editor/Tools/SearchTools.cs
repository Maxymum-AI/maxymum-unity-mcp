// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Search the free asset sources configured in McpServerSettings and download or import the results.</summary>
    [McpToolGroup("Search")]
    internal static class SearchTools
    {
        private static string UserAgent => McpServerBootstrap.UserAgent;

        // The GitHub repos API base is fixed and not user configurable.
        private const string GitHubReposApiBase = "https://api.github.com/repos/";

        // Library subfolder for downloaded packages. Library/ is gitignored by default in Unity
        // projects, and persisting downloads there lets the user re-import without re-downloading.
        private const string DownloadCacheSubdir = "AssetStoreFreeCache";

        // Search

        [McpTool("Search assets across all configured sources — GitHub, Sketchfab, Kenney, OpenGameArt, itch.io, Unity Asset Store, + custom. For Asset-Store-only use assetstore_search. API sources return parsed results inline; browser-only return a search URL.")]
        public static async Task<object> Search(
            [McpDescription("Query, e.g. 'low poly tree', 'noise shader'")] string query,
            [McpDescription("Max results per source (1-30)")] int maxResultsPerSource = 5)
        {
            if (string.IsNullOrWhiteSpace(query))
                return ToolError.InvalidArgument("query is required.");
            if (maxResultsPerSource < 1) maxResultsPerSource = 1;
            if (maxResultsPerSource > 30) maxResultsPerSource = 30;

            var sources = McpServerSettings.instance.FreeAssetSources;
            var enabled = sources.Where(s => s != null && s.enabled && !string.IsNullOrWhiteSpace(s.searchUrl)).ToList();

            var sourceResults = new System.Collections.Generic.List<object>();
            int totalResults = 0;

            foreach (var src in enabled)
            {
                var url = src.searchUrl.Replace("{query}", UnityWebRequest.EscapeURL(query));

                if (src.kind == FreeAssetSourceKind.Browser)
                {
                    sourceResults.Add(new
                    {
                        name = src.name,
                        kind = src.kind.ToString(),
                        status = "browser",
                        browserUrl = url,
                    });
                    continue;
                }

                object[] parsed;
                string error;
                try
                {
                    parsed = await FetchAndParse(src, url, maxResultsPerSource);
                    error = null;
                }
                catch (Exception ex)
                {
                    parsed = null;
                    error = ex.Message;
                }

                if (error != null)
                {
                    sourceResults.Add(new
                    {
                        name = src.name,
                        kind = src.kind.ToString(),
                        status = "error",
                        error,
                    });
                }
                else
                {
                    var resultArr = parsed ?? new object[0];
                    totalResults += resultArr.Length;
                    sourceResults.Add(new
                    {
                        name = src.name,
                        kind = src.kind.ToString(),
                        status = "ok",
                        results = resultArr,
                    });
                }
            }

            return new
            {
                query,
                totalResults,
                sources = sourceResults,
                note = enabled.Count == 0
                    ? "No sources enabled. Enable one in _freeAssetSources in ProjectSettings/McpServerSettings.asset, then reload the editor."
                    : null,
            };
        }

        private static async Task<object[]> FetchAndParse(FreeAssetSource src, string url, int max)
        {
            using (var req = MakeRequest(src, url))
            {
                await UnityPackageImporter.SendAsync(req);

                if (req.result != UnityWebRequest.Result.Success)
                {
                    var hint = req.responseCode == 403 && src.kind == FreeAssetSourceKind.GitHub
                        ? " (rate limited; add a GitHub token in settings)"
                        : "";
                    throw new Exception($"HTTP {req.responseCode}: {req.error}{hint}");
                }

                var text = req.downloadHandler.text;
                switch (src.kind)
                {
                    case FreeAssetSourceKind.GitHub: return ParseGitHub(text, max);
                    case FreeAssetSourceKind.Sketchfab: return ParseSketchfab(text, max);
                    default: return new object[0];
                }
            }
        }

        private static object[] ParseGitHub(string body, int max)
        {
            var root = JObject.Parse(body);
            var items = root["items"] as JArray ?? new JArray();
            return items.OfType<JObject>().Take(max).Select(obj => (object)new
            {
                repo = SafeString(obj, "full_name"),
                url = SafeString(obj, "html_url"),
                description = SafeString(obj, "description"),
                stars = SafeInt(obj, "stargazers_count"),
                language = SafeString(obj, "language"),
                license = SafeString(obj["license"] as JObject, "spdx_id"),
                topics = (obj["topics"] as JArray)?.Select(t => t.ToString()).ToArray() ?? new string[0],
                updatedAt = SafeString(obj, "updated_at"),
            }).ToArray();
        }

        private static object[] ParseSketchfab(string body, int max)
        {
            var root = JObject.Parse(body);
            var items = root["results"] as JArray ?? new JArray();
            return items.OfType<JObject>().Take(max).Select(obj =>
            {
                var thumbs = obj["thumbnails"]?["images"] as JArray;
                return (object)new
                {
                    uid = SafeString(obj, "uid"),
                    name = SafeString(obj, "name"),
                    description = SafeString(obj, "description"),
                    url = SafeString(obj, "viewerUrl"),
                    license = SafeString(obj["license"] as JObject, "label") ?? SafeString(obj["license"] as JObject, "slug"),
                    viewCount = SafeInt(obj, "viewCount"),
                    thumbnail = SafeString(thumbs?.FirstOrDefault() as JObject, "url"),
                    // Sketchfab downloads need OAuth, so no downloadUrl is returned.
                    canDownloadDirectly = false,
                    downloadNote = "Sketchfab models cannot be downloaded by tools — OAuth-gated. Do NOT pass this URL (or any media.sketchfab.com URL) to web_download or search_install; both will return HTTP 403. Tell the user to open the URL in a browser to save the model manually.",
                };
            }).ToArray();
        }

        private static string SafeString(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            return token.ToString();
        }

        private static int? SafeInt(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            if (token == null || token.Type != JTokenType.Integer) return null;
            return token.Value<int>();
        }

        // Releases

        [McpTool("List downloadable .unitypackage + .zip files attached to releases of a GitHub repo. ONLY pass 'repo' verbatim from a search_search GitHub result — do NOT guess from publisher names (Quaternius/Kenney/Mixamo mostly don't publish on GitHub). If search returned no GitHub results, tell the user instead of guessing.")]
        public static async Task<object> ListReleases(
            [McpDescription("'owner/name'")] string repo,
            [McpDescription("Releases to scan, most recent first (1-20)")] int maxReleases = 5)
        {
            if (string.IsNullOrWhiteSpace(repo) || !repo.Contains("/"))
                return ToolError.InvalidArgument("repo must be in 'owner/name' form.");
            if (maxReleases < 1) maxReleases = 1;
            if (maxReleases > 20) maxReleases = 20;

            var url = $"{GitHubReposApiBase}{repo}/releases?per_page={maxReleases}";

            using (var req = MakeGitHubReleasesRequest(url))
            {
                await UnityPackageImporter.SendAsync(req);

                if (req.responseCode == 404)
                    return ToolError.NotFound("GitHub repo or releases", repo);
                if (req.result != UnityWebRequest.Result.Success)
                    return ToolError.Conflict($"GitHub releases lookup failed: {req.error} (HTTP {req.responseCode})");

                JArray releases;
                try { releases = JArray.Parse(req.downloadHandler.text); }
                catch (Exception ex)
                {
                    return ToolError.Conflict($"GitHub returned non-JSON response: {ex.Message}");
                }

                var assets = new System.Collections.Generic.List<object>();
                foreach (var rel in releases)
                {
                    var tag = rel["tag_name"]?.ToString();
                    var releaseAssets = rel["assets"] as JArray;
                    if (releaseAssets == null) continue;
                    foreach (var a in releaseAssets)
                    {
                        var name = a["name"]?.ToString() ?? "";
                        if (!name.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase) &&
                            !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            continue;
                        assets.Add(new
                        {
                            name,
                            downloadUrl = a["browser_download_url"]?.ToString(),
                            sizeBytes = a["size"]?.Value<long?>(),
                            downloadCount = a["download_count"]?.Value<int?>(),
                            tag,
                            uploadedAt = a["updated_at"]?.ToString(),
                        });
                    }
                }

                return new
                {
                    repo,
                    count = assets.Count,
                    assets,
                    note = assets.Count == 0
                        ? "Repo has no .unitypackage/.zip release assets. The project may distribute via source clone instead — check the repo URL."
                        : null,
                };
            }
        }

        // Install

        [McpTool("Download into Temp/MaxymumMcp/AssetStoreFreeCache and, if .unitypackage, START importing it: the result carries an importId and the call does not wait for the import — poll assetstore_import_status for the outcome. ONLY pass URLs verbatim from a tool result (e.g. search_list_releases downloadUrl); do not guess CDN URLs. Sketchfab/Asset Store/most browser-source results have no directly-downloadable URL. For .zip use search_install_zip.",
                 RequiresApproval = true)]
        public static async Task<object> Install(
            [McpDescription("Direct download URL, e.g. a GitHub release browser_download_url")] string url,
            [McpDescription("File name. Default: URL filename.")] string fileName = null,
            [McpDescription("False skips Unity's import-items dialog. NOT a silent import on Unity 6.7+: an unsigned package still raises a confirmation that blocks the editor. Ignored for non-.unitypackage.")] bool interactive = true)
        {
            if (string.IsNullOrWhiteSpace(url))
                return ToolError.InvalidArgument("url is required.");

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = SafeFileName(url);
            if (string.IsNullOrWhiteSpace(fileName))
                return ToolError.InvalidArgument("Could not derive a file name from the URL; pass fileName explicitly.");

            var cacheDir = McpPaths.Temp(DownloadCacheSubdir);
            Directory.CreateDirectory(cacheDir);
            var destPath = Path.Combine(cacheDir, fileName);

            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("User-Agent", UserAgent);
                req.downloadHandler = new DownloadHandlerFile(destPath) { removeFileOnAbort = true };
                await UnityPackageImporter.SendAsync(req);

                if (req.result != UnityWebRequest.Result.Success)
                    return ToolError.Conflict($"Download failed: {req.error} (HTTP {req.responseCode})");
            }

            var sizeBytes = new FileInfo(destPath).Length;
            if (!fileName.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
            {
                return new
                {
                    status = "downloaded",
                    path = destPath,
                    sizeBytes,
                    note = "Not a .unitypackage — import not attempted. Extract or move into Assets/ manually.",
                };
            }

            var refused = PackageImportJobs.TryStart(destPath, interactive, out var started);
            if (refused != null) return refused;
            started["downloadedFrom"] = url;
            started["sizeBytes"] = sizeBytes;
            return started;
        }

        // Install from zip

        [McpTool("Download a .zip and extract into Assets/<assetsSubfolder>/. For free assets as .zip (Kenney, OpenGameArt, GitHub release zips). ONLY pass URLs from a tool result; don't guess CDN URLs.",
                 RequiresApproval = true)]
        public static async Task<object> InstallZip(
            [McpDescription("Direct .zip URL")] string url,
            [McpDescription("Subfolder under Assets/. Created if missing. Example: 'KenneyTopDownPirates'.")] string assetsSubfolder)
        {
            if (string.IsNullOrWhiteSpace(url))
                return ToolError.InvalidArgument("url is required.");
            if (string.IsNullOrWhiteSpace(assetsSubfolder))
                return ToolError.InvalidArgument("assetsSubfolder is required.");

            // Reject anything that would escape the Assets/ root.
            var safeSub = assetsSubfolder.Replace('\\', '/').Trim('/');
            if (safeSub.Contains("..") || Path.IsPathRooted(safeSub))
                return ToolError.InvalidArgument("assetsSubfolder must be a relative path under Assets/, no '..' allowed.");

            var cacheDir = McpPaths.Temp(DownloadCacheSubdir);
            Directory.CreateDirectory(cacheDir);
            var tempZip = Path.Combine(cacheDir, SafeFileName(url));

            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("User-Agent", UserAgent);
                req.downloadHandler = new DownloadHandlerFile(tempZip) { removeFileOnAbort = true };
                await UnityPackageImporter.SendAsync(req);

                if (req.result != UnityWebRequest.Result.Success)
                {
                    var hint = req.responseCode == 0
                        ? "SSL/connection error. The site's certificate may not be trusted by Unity, or the URL is wrong."
                        : null;
                    return ToolError.Conflict($"Download failed: {req.error} (HTTP {req.responseCode})", hint: hint);
                }
            }

            var assetsTarget = Path.Combine(Application.dataPath, safeSub);
            ZipExtraction extraction;
            try
            {
                Directory.CreateDirectory(assetsTarget);
                extraction = ExtractZipTo(tempZip, assetsTarget);
            }
            catch (System.IO.InvalidDataException ex)
            {
                return ToolError.Conflict($"Downloaded file is not a valid zip: {ex.Message}",
                    hint: "The URL likely returned an HTML page (login required, or wrong URL). Open the URL in a browser to verify.");
            }
            catch (Exception ex)
            {
                return ToolError.Conflict($"Extraction failed: {ex.Message}");
            }

            AssetDatabase.Refresh();

            return new
            {
                status = "extracted",
                assetsSubfolder = safeSub,
                assetsPath = "Assets/" + safeSub,
                fileCount = extraction.fileCount,
                // Overwritten files and entries skipped for reaching outside the folder.
                replaced = extraction.replaced,
                skipped = extraction.skipped,
                downloadedFrom = url,
            };
        }

        internal sealed class ZipExtraction
        {
            public int fileCount;
            public List<string> replaced = new List<string>();
            public List<string> skipped = new List<string>();
        }

        private static ZipExtraction ExtractZipTo(string zipPath, string destDir)
        {
            var report = new ZipExtraction();
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // directory entries
                    var destPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
                    // Zip slip guard. A bare prefix test would let ".../out" accept ".../outside/evil.dll".
                    if (!Maxymum.Mcp.Editor.Unity.McpPaths.IsUnder(destPath, destDir))
                    {
                        report.skipped.Add(entry.FullName);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath));
                    if (File.Exists(destPath)) report.replaced.Add(entry.FullName);
                    entry.ExtractToFile(destPath, overwrite: true);
                    report.fileCount++;
                }
            }
            return report;
        }

        // Helpers

        private static UnityWebRequest MakeRequest(FreeAssetSource src, string url)
        {
            var req = UnityWebRequest.Get(url);
            req.SetRequestHeader("User-Agent", UserAgent);

            switch (src.kind)
            {
                case FreeAssetSourceKind.GitHub:
                    req.SetRequestHeader("Accept", "application/vnd.github+json");
                    var ghToken = !string.IsNullOrEmpty(src.apiKey)
                        ? src.apiKey
                        : McpServerSettings.instance.GitHubAccessToken;
                    if (!string.IsNullOrEmpty(ghToken))
                        req.SetRequestHeader("Authorization", "Bearer " + ghToken);
                    break;
                case FreeAssetSourceKind.Sketchfab:
                    req.SetRequestHeader("Accept", "application/json");
                    if (!string.IsNullOrEmpty(src.apiKey))
                        req.SetRequestHeader("Authorization", "Token " + src.apiKey);
                    break;
            }
            return req;
        }

        private static UnityWebRequest MakeGitHubReleasesRequest(string url)
        {
            var req = UnityWebRequest.Get(url);
            req.SetRequestHeader("Accept", "application/vnd.github+json");
            req.SetRequestHeader("User-Agent", UserAgent);
            var token = McpServerSettings.instance.GitHubAccessToken;
            if (!string.IsNullOrEmpty(token))
                req.SetRequestHeader("Authorization", "Bearer " + token);
            return req;
        }

        private static string SafeFileName(string url)
        {
            try
            {
                var uri = new Uri(url);
                var name = Path.GetFileName(uri.LocalPath);
                var q = name.IndexOf('?');
                if (q >= 0) name = name.Substring(0, q);
                return string.IsNullOrEmpty(name) ? "download.bin" : name;
            }
            catch
            {
                return "download.bin";
            }
        }
    }
}
