// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Maxymum.Mcp.Tools
{
    /// <summary>HTTP download and zip extraction tools.</summary>
    [McpToolGroup("Web")]
    internal static class WebTools
    {
        private static string UserAgent => Maxymum.Mcp.Editor.Unity.McpServerBootstrap.UserAgent;

        [McpTool("Download a file from URL to disk. Use for any HTTP fetch — do NOT use script_evaluate with HttpClient/WebRequest. Sketchfab (media.sketchfab.com) and Unity Asset Store require OAuth and return 403; tell user to download in browser.",
                 RequiresApproval = true)]
        public static async Task<object> Download(
            [McpDescription("Download URL")] string url,
            [McpDescription("Absolute or project-root-relative path. Parent dir auto-created.")] string destPath,
            [McpDescription("Overwrite existing file. False = error if exists.")] bool overwrite = false)
        {
            if (string.IsNullOrWhiteSpace(url))
                return ToolError.InvalidArgument("url is required.");
            if (string.IsNullOrWhiteSpace(destPath))
                return ToolError.InvalidArgument("destPath is required.");
            if (!Path.IsPathRooted(destPath))
            {
                var projectRoot = Path.GetDirectoryName(Application.dataPath);
                destPath = Path.GetFullPath(Path.Combine(projectRoot, destPath));
            }
            if (File.Exists(destPath) && !overwrite)
                return ToolError.Conflict($"File already exists: '{destPath}'", hint: "Pass overwrite: true to replace it.");

            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using (var req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("User-Agent", UserAgent);
                req.downloadHandler = new DownloadHandlerFile(destPath) { removeFileOnAbort = true };

                if (!McpProgress.IsEnabled)
                {
                    await UnityPackageImporter.SendAsync(req);
                }
                else
                {
                    // Report at most twice a second. Task.Delay resumes on the main thread.
                    var op = req.SendWebRequest();
                    double lastReport = 0;
                    while (!op.isDone)
                    {
                        await Task.Delay(200);
                        var now = EditorApplication.timeSinceStartup;
                        if (now - lastReport < 0.5) continue;
                        lastReport = now;
                        long.TryParse(req.GetResponseHeader("Content-Length"), out var contentLength);
                        await McpProgress.TryReportAsync(req.downloadedBytes,
                            contentLength > 0 ? contentLength : (double?)null,
                            $"Downloaded {req.downloadedBytes / 1024} KB");
                    }
                    await McpProgress.TryReportAsync(req.downloadedBytes, req.downloadedBytes, "Download complete");
                }

                if (req.result != UnityWebRequest.Result.Success)
                {
                    var hint = req.responseCode == 0
                        ? "Connection or TLS error. Unity may not trust the site's certificate, or the URL is wrong."
                        : null;
                    return new
                    {
                        status = "failed",
                        url,
                        error = $"{req.error} (HTTP {req.responseCode})",
                        hint,
                    };
                }
            }

            var info = new FileInfo(destPath);
            return new
            {
                status = "ok",
                url,
                path = destPath,
                sizeBytes = info.Length,
            };
        }

        [McpTool("Open an http(s) URL in the user's default browser. Prefer giving the URL in your answer for the user to click; only call this when the user explicitly asks to open the link.",
                 RequiresApproval = true)]
        public static object OpenUrl(
            [McpDescription("URL. Must start with http:// or https://.")] string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return ToolError.InvalidArgument("url is required.");
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("url must start with http:// or https://.");

            Application.OpenURL(url);
            return new
            {
                status = "opened",
                url,
            };
        }

        [McpTool("Extract a local .zip to a directory. Paths absolute or project-root-relative. Use instead of script_evaluate for unzipping.",
                 RequiresApproval = true)]
        public static object Unzip(
            [McpDescription(".zip path (absolute or project-root-relative)")] string zipPath,
            [McpDescription("Destination dir (absolute or project-root-relative). Created if missing. Overwrites existing files.")] string destDir)
        {
            if (string.IsNullOrWhiteSpace(zipPath))
                return ToolError.InvalidArgument("zipPath is required.");
            if (string.IsNullOrWhiteSpace(destDir))
                return ToolError.InvalidArgument("destDir is required.");
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (!Path.IsPathRooted(zipPath))
                zipPath = Path.GetFullPath(Path.Combine(projectRoot, zipPath));
            if (!Path.IsPathRooted(destDir))
                destDir = Path.GetFullPath(Path.Combine(projectRoot, destDir));
            if (!File.Exists(zipPath))
                return ToolError.FileNotFound(zipPath);

            int fileCount;
            var blocked = new List<string>();
            try
            {
                Directory.CreateDirectory(destDir);
                fileCount = ExtractZipTo(zipPath, destDir, blocked);
            }
            catch (InvalidDataException ex)
            {
                return new
                {
                    status = "failed",
                    zipPath,
                    error = $"Not a valid zip file: {ex.Message}",
                    hint = "The file may be HTML (e.g. a login page returned instead of the archive). Open the source URL in a browser to check.",
                };
            }
            catch (Exception ex)
            {
                return ToolError.Conflict($"Extraction failed: {ex.Message}");
            }

            // Refresh only under Assets, because a needless Refresh can start a domain reload that kills this call.
            if (Maxymum.Mcp.Editor.Unity.McpPaths.IsUnder(destDir, Application.dataPath))
                AssetDatabase.Refresh();

            // Report blocked entries, since a file count alone hides a partial extraction.
            if (blocked.Count > 0)
                return new
                {
                    status = "ok",
                    zipPath,
                    destDir,
                    fileCount,
                    blockedCount = blocked.Count,
                    blocked = blocked.Take(20).ToArray(),
                    note = "Entries whose path resolved OUTSIDE the destination directory were not "
                         + "extracted. An archive containing those is either malformed or hostile.",
                };

            return new
            {
                status = "ok",
                zipPath,
                destDir,
                fileCount,
            };
        }

        /// <summary>Extract every entry that stays inside <paramref name="destDir"/> and add the rest to <paramref name="blocked"/>.</summary>
        /// <remarks><c>McpPaths.IsUnder</c> stops the zip slip bypass where <c>C:\out</c> also matches <c>C:\outside</c>.</remarks>
        private static int ExtractZipTo(string zipPath, string destDir, List<string> blocked)
        {
            int count = 0;
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // directory entries
                    var destPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
                    if (!Maxymum.Mcp.Editor.Unity.McpPaths.IsUnder(destPath, destDir))
                    {
                        blocked.Add(entry.FullName);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath));
                    entry.ExtractToFile(destPath, overwrite: true);
                    count++;
                }
            }
            return count;
        }

    }
}
