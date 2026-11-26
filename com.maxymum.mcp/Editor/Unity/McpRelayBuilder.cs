// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Relay;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Holds how an MCP client starts the relay.</summary>
    internal sealed class RelayLaunch
    {
        public string Command;   // mono(.exe) inside the editor
        public string RelayExe;  // the built relay under Library/MaxymumMcp/relay/<hash>/
        public string MonoPath; // MONO_PATH, a full class library profile of that same Mono

        public string[] Args(string projectRoot) => new[] { RelayExe, "--project", projectRoot };
    }

    /// <summary>
    /// Builds the relay from the sources under <c>Editor/Relay/</c> into a program an MCP client can start, using
    /// only Unity's own Mono and the C# compiler beside it.
    /// </summary>
    /// <remarks>
    /// Mono started on its own loads the <c>4.5</c> class library, whose <c>System.dll</c> does not match its
    /// <c>mscorlib</c>, so the launch sets <c>MONO_PATH</c> to a full profile. The output path carries a hash of
    /// the sources, because a running relay holds its exe open and a client keeps using the copy it started.
    /// </remarks>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class McpRelayBuilder
    {
        internal const string ExeName = "maxymum-mcp-relay.exe";
        private const int BuildTimeoutMs = 120 * 1000;

        private static RelayLaunch s_launch;
        private static bool s_building;

        /// <summary>The launch line of the relay built for this editor. Null until it is built, or when it cannot be.</summary>
        internal static RelayLaunch Launch => s_launch;

        /// <summary>Raised on the main thread when a build finishes, so the client configs can switch to the relay.</summary>
        internal static event Action Built;

        static McpRelayBuilder()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            // Only what needs no build, which is a relay already built for these sources.
            try
            {
                var plan = Plan(EditorApplication.applicationContentsPath, RelaySourceFolder(), McpPaths.Persistent("relay"));
                if (plan.Error == null && File.Exists(plan.Launch.RelayExe)) s_launch = plan.Launch;
            }
            catch { /* EnsureBuilt plans again and reports the failure. */ }
        }

        /// <summary>Start a build when the relay is missing for these sources. Does nothing when it is already there.</summary>
        internal static void EnsureBuilt()
        {
            if (s_launch != null || s_building) return;
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;

            BuildPlan plan;
            try { plan = Plan(EditorApplication.applicationContentsPath, RelaySourceFolder(), McpPaths.Persistent("relay")); }
            catch (Exception ex) { WarnNoRelay(ex.Message); return; }
            if (plan.Error != null) { WarnNoRelay(plan.Error); return; }
            if (File.Exists(plan.Launch.RelayExe)) { s_launch = plan.Launch; return; }

            s_building = true;
            Task.Run(() => Compile(plan)).ContinueWith(t =>
            {
                var error = t.IsCompletedSuccessfully
                    ? t.Result
                    : t.Exception?.GetBaseException().Message ?? "The build was cancelled.";
                // EditorApplication.update and not delayCall, which does not fire while the editor is unfocused.
                void Finish()
                {
                    EditorApplication.update -= Finish;
                    s_building = false;
                    if (error == null)
                    {
                        s_launch = plan.Launch;
                        McpLogger.Log("[Maxymum MCP] Built the client relay: " + plan.Launch.RelayExe);
                        DeleteOtherBuilds(plan.OutputDir);
                    }
                    else
                    {
                        WarnNoRelay(error);
                    }
                    try { Built?.Invoke(); } catch (Exception ex) { McpLogger.Warn("[Maxymum MCP] " + ex.Message); }
                }
                EditorApplication.update += Finish;
            });
        }

        // Logged once per domain, because EnsureBuilt runs on every server start.
        private static bool s_warned;

        private static void WarnNoRelay(string error)
        {
            if (s_warned) return;
            s_warned = true;
            UnityEngine.Debug.LogWarning("[Maxymum MCP] Could not build the client relay, so MCP clients connect to " +
                                         "the editor directly and lose the connection on long reloads. " + error);
        }

        internal sealed class BuildPlan
        {
            public string Error;
            public RelayLaunch Launch;
            public string Compiler;
            public string[] Sources;
            public string OutputDir;
        }

        /// <summary>
        /// Work out where the Mono, its compiler and the relay sources are, and where the built relay goes. It only
        /// reads files. <paramref name="contentsPath"/> is <c>EditorApplication.applicationContentsPath</c>.
        /// </summary>
        internal static BuildPlan Plan(string contentsPath, string sourceFolder, string relayRoot)
        {
            // A full path, because applicationContentsPath uses forward slashes on Windows and mixed separators in
            // .mcp.json are hard to read.
            var monoRoot = Path.GetFullPath(Path.Combine(contentsPath, "MonoBleedingEdge"));
            var windows = Path.DirectorySeparatorChar == '\\';
            var mono = Path.Combine(monoRoot, "bin", windows ? "mono.exe" : "mono");
            if (!File.Exists(mono))
                return new BuildPlan { Error = "This editor has no Mono at " + mono + "." };

            var os = windows ? "win32" : (Directory.Exists("/System/Library") ? "macos" : "linux");
            var lib = Path.Combine(monoRoot, "lib", "mono");
            var profile = new[] { "net_4_x-" + os, "unityjit-" + os }
                .Select(p => Path.Combine(lib, p))
                .FirstOrDefault(p => File.Exists(Path.Combine(p, "mscorlib.dll")) && File.Exists(Path.Combine(p, "System.dll")));
            if (profile == null)
                return new BuildPlan { Error = "This editor's Mono has no full class library under " + lib + "." };

            var compiler = new[] { "csc.exe", "mcs.exe" }
                .Select(c => Path.Combine(lib, "4.5", c))
                .FirstOrDefault(File.Exists);
            if (compiler == null)
                return new BuildPlan { Error = "This editor's Mono has no C# compiler under " + Path.Combine(lib, "4.5") + "." };

            if (sourceFolder == null || !Directory.Exists(sourceFolder))
                return new BuildPlan { Error = "The relay sources were not found (" + (sourceFolder ?? "no package folder") + ")." };
            var sources = Directory.GetFiles(sourceFolder, "*.cs").OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToArray();
            if (sources.Length == 0)
                return new BuildPlan { Error = "The relay source folder is empty: " + sourceFolder };

            var hash = Hash(sources, compiler);
            var outDir = Path.Combine(relayRoot, hash);
            return new BuildPlan
            {
                Compiler = compiler,
                Sources = sources,
                OutputDir = outDir,
                Launch = new RelayLaunch
                {
                    Command = mono,
                    MonoPath = profile,
                    RelayExe = Path.Combine(outDir, ExeName),
                },
            };
        }

        private static string Hash(IEnumerable<string> sources, string compiler)
        {
            using (var sha = SHA1.Create())
            {
                var sb = new StringBuilder(compiler).Append('\n');
                foreach (var s in sources)
                    sb.Append(Path.GetFileName(s)).Append('\n').Append(File.ReadAllText(s)).Append('\n');
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return string.Concat(bytes.Take(6).Select(b => b.ToString("x2")));
            }
        }

        /// <summary>Compile on a pool thread. Returns null on success and the error text otherwise.</summary>
        private static string Compile(BuildPlan plan)
        {
            Directory.CreateDirectory(plan.OutputDir);
            // Built under another name and moved into place, so a client never starts a partly written exe.
            var temp = Path.Combine(plan.OutputDir, "build-" + Guid.NewGuid().ToString("N") + ".exe");
            var args = new StringBuilder();
            args.Append(Quote(plan.Compiler)).Append(" -nologo -langversion:9 -optimize+ -target:exe");
            args.Append(" -r:System.dll -r:System.Core.dll");
            args.Append(" -out:").Append(Quote(temp));
            foreach (var s in plan.Sources) args.Append(' ').Append(Quote(s));

            var psi = new ProcessStartInfo(plan.Launch.Command, args.ToString())
            {
                WorkingDirectory = plan.OutputDir,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["MONO_PATH"] = plan.Launch.MonoPath;

            var result = ChildProcess.Run(psi, BuildTimeoutMs, "relay build");
            try
            {
                if (result.ExitCode != 0 || !File.Exists(temp))
                {
                    var output = (result.StdOut + "\n" + result.StdErr).Trim();
                    return "The compiler exited with " + result.ExitCode + ": " +
                           (output.Length > 2000 ? output.Substring(0, 2000) + "…" : output);
                }
                var startError = CheckStarts(plan, temp);
                if (startError != null) return startError;
                if (File.Exists(plan.Launch.RelayExe)) File.Delete(temp);
                else File.Move(temp, plan.Launch.RelayExe);
                return null;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        /// <summary>Run the built relay once and check it answers with its version. Returns null when it does.</summary>
        private static string CheckStarts(BuildPlan plan, string exe)
        {
            var psi = new ProcessStartInfo(plan.Launch.Command, Quote(exe) + " --version")
            {
                WorkingDirectory = plan.OutputDir,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["MONO_PATH"] = plan.Launch.MonoPath;
            var result = ChildProcess.Run(psi, 30 * 1000, "relay start check");
            if (result.ExitCode == 0 && (result.StdOut ?? "").Contains(RelayProgram.VersionLine)) return null;
            var output = ((result.StdOut ?? "") + "\n" + (result.StdErr ?? "")).Trim();
            return "The built relay did not start on this editor's Mono (exit " + result.ExitCode + "): " +
                   (output.Length > 2000 ? output.Substring(0, 2000) : output);
        }

        private static string Quote(string s) => "\"" + s + "\"";

        /// <summary>Remove builds for older sources. A relay still running from one keeps it locked, which is fine.</summary>
        private static void DeleteOtherBuilds(string keep)
        {
            try
            {
                var root = Path.GetDirectoryName(keep);
                foreach (var dir in Directory.GetDirectories(root))
                {
                    if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
            catch { }
        }

        /// <summary>Find the package's <c>Editor/Relay</c> folder, wherever the package is installed.</summary>
        internal static string RelaySourceFolder()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(McpRelay).Assembly);
            if (pkg == null || string.IsNullOrEmpty(pkg.resolvedPath)) return null;
            return Path.Combine(pkg.resolvedPath, "Editor", "Relay");
        }

        internal static void SetLaunchForTests(RelayLaunch launch) => s_launch = launch;
    }
}
