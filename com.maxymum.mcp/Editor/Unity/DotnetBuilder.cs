// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Run the dotnet CLI to check scripts compile without a Unity domain reload.</summary>
    [NoAutoStaticsCleanup]
    internal static partial class DotnetBuilder
    {
        // MSBuild error/warning format: file(line,col): error/warning CODE: message
        private static readonly Regex s_msBuildPattern =
            new Regex(@"^(.+?)\((\d+),(\d+)\):\s*(error|warning)\s+(\w+):\s*(.+)$",
                RegexOptions.Multiline | RegexOptions.Compiled);

        // Cached for the domain, since an SDK install does not change mid session. s_dotnetProbed also caches a miss.
        private static string s_dotnetPath;
        private static bool s_dotnetProbed;

        public sealed class Diagnostic
        {
            public string File;
            public int Line;
            public int Column;
            public string Code;
            public string Message;
            public bool IsError;
        }

        public sealed class BuildResult
        {
            public bool Success;
            public int ExitCode;
            public List<Diagnostic> Errors = new List<Diagnostic>();
            public List<Diagnostic> Warnings = new List<Diagnostic>();
            /// <summary>Diagnostics where the build could not write its output. Kept out of <see cref="Errors"/> because the source compiled.</summary>
            public List<Diagnostic> OutputFileLocks = new List<Diagnostic>();
            public string Output;
            public bool TimedOut;
        }

        /// <summary>Find the dotnet executable. Cached for the domain.</summary>
        public static string FindDotnet()
        {
            if (s_dotnetProbed) return s_dotnetPath;
            s_dotnetProbed = true;

            var candidates = new[]
            {
                "dotnet",
                @"C:\Program Files\dotnet\dotnet.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"),
            };

            foreach (var candidate in candidates)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = candidate,
                        Arguments = "--version",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                    using var p = Process.Start(psi);
                    if (p == null) continue;
                    p.WaitForExit(3000);
                    if (p.ExitCode == 0)
                    {
                        s_dotnetPath = candidate;
                        return candidate;
                    }
                }
                catch { /* candidate unavailable, so try the next */ }
            }

            return null;
        }

        public static bool IsAvailable() => FindDotnet() != null;

        /// <summary>Find the project's .sln or .slnx solution.</summary>
        public static string FindDefaultSolution(string projectRoot)
        {
            if (string.IsNullOrEmpty(projectRoot) || !Directory.Exists(projectRoot)) return null;

            var dirName = Path.GetFileName(projectRoot);
            var productName = PlayerSettings.productName;
            // Prefer .sln, because Unity generates it in full, while a .slnx is often a hand picked subset.
            var candidates = new[]
            {
                Path.Combine(projectRoot, dirName + ".sln"),
                Path.Combine(projectRoot, productName + ".sln"),
                Path.Combine(projectRoot, dirName + ".slnx"),
                Path.Combine(projectRoot, productName + ".slnx"),
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate)) return candidate;
            }

            // Glob fallback, classic format first.
            foreach (var pattern in new[] { "*.sln", "*.slnx" })
            {
                var matches = Directory.GetFiles(projectRoot, pattern);
                if (matches.Length > 0) return matches[0];
            }
            return null;
        }

        /// <summary>Run dotnet build on <paramref name="target"/> and parse its MSBuild diagnostics. Safe on any thread.</summary>
        public static async Task<BuildResult> RunBuildAsync(
            string target,
            string configuration = "Debug",
            int timeoutSeconds = 120,
            CancellationToken cancellationToken = default,
            string extraArgs = null)
        {
            var dotnet = FindDotnet();
            if (dotnet == null)
            {
                return new BuildResult
                {
                    Success = false,
                    ExitCode = -1,
                    Output = "dotnet executable not found on PATH",
                };
            }

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var args = $"build \"{target}\" -c {configuration} --nologo -v quiet";
            if (!string.IsNullOrEmpty(extraArgs)) args += " " + extraArgs;
            var psi = new ProcessStartInfo
            {
                FileName = dotnet,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = projectRoot,
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new BuildResult
                {
                    Success = false,
                    ExitCode = -1,
                    Output = "Failed to start dotnet process",
                };
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            var exited = await Task.Run(() =>
            {
                try { return process.WaitForExit(timeoutSeconds * 1000); }
                catch { return false; }
            }, cancellationToken);

            if (!exited)
            {
                try { process.Kill(); } catch { /* already exited */ }
                return new BuildResult
                {
                    Success = false,
                    ExitCode = -1,
                    TimedOut = true,
                    Output = $"dotnet build timed out after {timeoutSeconds}s",
                };
            }

            var output = await stdoutTask;
            var errors = await stderrTask;
            var fullOutput = output + errors;

            var result = new BuildResult
            {
                ExitCode = process.ExitCode,
                Success = process.ExitCode == 0,
                Output = fullOutput,
            };
            AddDiagnostics(result, fullOutput);
            return result;
        }

        /// <summary>True when a diagnostic means the build could not write its output, not that the code failed.</summary>
        /// <remarks>MSBuild copies output only after a successful compile, and csc emits only without errors, so these always follow a clean compile. A retry clears them.</remarks>
        internal static bool IsOutputFileLock(string code, string message)
        {
            switch (code)
            {
                case "MSB3021":   // Unable to copy file
                case "MSB3026":   // Could not copy, beginning retry
                case "MSB3027":   // Could not copy, exceeded retry count
                case "MSB3061":   // Unable to delete file
                case "CS2012":    // Cannot open 'x' for writing
                case "CS0016":    // Could not write to output file
                    return true;
            }
            return message != null
                && (message.IndexOf("being used by another process", StringComparison.OrdinalIgnoreCase) >= 0
                    || message.IndexOf("The file is locked by", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Parses MSBuild diagnostics out of build output into <paramref name="result"/>.</summary>
        internal static void AddDiagnostics(BuildResult result, string fullOutput)
        {

            // MSBuild prints each diagnostic twice. The key ignores the assembly, so a file in two assemblies counts once.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in s_msBuildPattern.Matches(fullOutput))
            {
                var diag = new Diagnostic
                {
                    File = match.Groups[1].Value.Trim(),
                    Line = int.Parse(match.Groups[2].Value),
                    Column = int.Parse(match.Groups[3].Value),
                    Code = match.Groups[5].Value,
                    Message = match.Groups[6].Value.Trim(),
                    IsError = match.Groups[4].Value == "error",
                };
                if (!seen.Add($"{diag.File}|{diag.Line}|{diag.Column}|{diag.Code}|{diag.Message}"))
                    continue;
                if (IsOutputFileLock(diag.Code, diag.Message)) result.OutputFileLocks.Add(diag);
                else if (diag.IsError) result.Errors.Add(diag);
                else result.Warnings.Add(diag);
            }
        }

        /// <summary>A batch's new scripts that one csproj does not list yet.</summary>
        public sealed class CsprojNewFiles
        {
            /// <summary>The owning assembly name (no .dll/.csproj suffix), e.g. <c>Assembly-CSharp</c>.</summary>
            public string AssemblyName;
            /// <summary>New .cs paths (backslash, project-relative) not yet listed in the csproj.</summary>
            public List<string> NewFiles = new List<string>();
        }

        /// <summary>
        /// Plan for verifying a batch's newly-created scripts, produced by <see cref="ResolveNewFiles"/>.
        /// </summary>
        public sealed class NewFileResolution
        {
            /// <summary>True when a changed script's csproj does not exist because Unity never generated project files.</summary>
            public bool OwningCsprojMissing;
            /// <summary>New files per csproj, keyed by its absolute path.</summary>
            public Dictionary<string, CsprojNewFiles> NewFilesByCsproj =
                new Dictionary<string, CsprojNewFiles>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Find each changed script's csproj and collect the scripts it does not list yet. Main thread only.</summary>
        /// <remarks>Unity sets EnableDefaultItems false, so a normal build skips unlisted files.</remarks>
        public static NewFileResolution ResolveNewFiles(IReadOnlyList<string> changedAbsolutePaths, string projectRoot)
        {
            var result = new NewFileResolution();
            if (changedAbsolutePaths == null || string.IsNullOrEmpty(projectRoot)) return result;

            foreach (var abs in changedAbsolutePaths)
            {
                try
                {
                    if (string.IsNullOrEmpty(abs) || !abs.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(abs)) continue; // deleted or renamed away

                    var relForward = MakeProjectRelative(projectRoot, abs).Replace('\\', '/');
                    var assembly = CompilationPipeline.GetAssemblyNameFromScriptPath(relForward);
                    if (string.IsNullOrEmpty(assembly)) assembly = GuessAssembly(relForward);
                    if (string.IsNullOrEmpty(assembly)) continue;
                    if (assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        assembly = assembly.Substring(0, assembly.Length - 4);

                    var csproj = Path.Combine(projectRoot, assembly + ".csproj");
                    if (!File.Exists(csproj)) { result.OwningCsprojMissing = true; return result; }

                    var relBack = relForward.Replace('/', '\\');
                    if (CsprojListsFile(csproj, relBack)) continue; // a normal build covers a listed file

                    if (!result.NewFilesByCsproj.TryGetValue(csproj, out var entry))
                        result.NewFilesByCsproj[csproj] = entry = new CsprojNewFiles { AssemblyName = assembly };
                    if (!entry.NewFiles.Contains(relBack)) entry.NewFiles.Add(relBack);
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogWarning($"[Maxymum MCP] Could not include '{abs}' in the script check: {ex.Message}");
                }
            }
            return result;
        }

        /// <summary>Build a temporary copy of each csproj that includes scripts Unity has not imported yet, and merge the diagnostics.</summary>
        /// <remarks>Default assemblies glob all of Assets. asmdef assemblies keep their list plus the new files, since the asmdef partition is too complex to derive off the main thread. Each copy builds into its own obj and bin and is then deleted.</remarks>
        public static async Task<BuildResult> RunVerifyBuildAsync(
            Dictionary<string, CsprojNewFiles> newFilesByCsproj,
            string configuration,
            int timeoutSeconds,
            CancellationToken cancellationToken,
            string projectRoot = null)
        {
            var merged = new BuildResult { Success = true, ExitCode = 0 };
            var outputs = new StringBuilder();
            projectRoot ??= Path.GetDirectoryName(Application.dataPath);

            foreach (var kvp in newFilesByCsproj)
            {
                var csproj = kvp.Key;
                var entry = kvp.Value;
                var dir = Path.GetDirectoryName(csproj);
                var baseName = Path.GetFileNameWithoutExtension(csproj);
                // Its own suffix keeps it apart from the .MaxymumGen.csproj that ResolveGlobSolution keeps.
                var genPath = Path.Combine(dir, baseName + VerifyCsprojSuffix);
                try
                {
                    var generated = TryBuildDefaultAssemblyGlob(entry.AssemblyName, projectRoot) is { } g
                        ? ReplaceCompileItemsWithGlob(File.ReadAllText(csproj), g.include, g.exclude)
                        : InjectCompileItems(File.ReadAllText(csproj), entry.NewFiles);

                    File.WriteAllText(genPath, generated);

                    // Own obj and bin keep the real ones intact, and --no-incremental makes warnings show.
                    // Paths are project relative because the csproj sits at the project root.
                    var objDir = McpPaths.ProjectRelative(McpPaths.Temp("verify", "obj", baseName)) + "/";
                    var binDir = McpPaths.ProjectRelative(McpPaths.Temp("verify", "bin", baseName)) + "/";
                    var extra = $"--no-incremental -p:BaseIntermediateOutputPath={objDir} " +
                                $"-p:IntermediateOutputPath={objDir} -p:OutputPath={binDir}";

                    var build = await RunBuildAsync(genPath, configuration, timeoutSeconds, cancellationToken, extra);
                    merged.Errors.AddRange(build.Errors);
                    merged.Warnings.AddRange(build.Warnings);
                    merged.OutputFileLocks.AddRange(build.OutputFileLocks);
                    merged.Success &= build.Success;
                    merged.TimedOut |= build.TimedOut;
                    if (build.ExitCode != 0) merged.ExitCode = build.ExitCode;
                    outputs.Append(build.Output);
                }
                catch (Exception ex)
                {
                    outputs.Append($"[verify build error for {Path.GetFileName(csproj)}: {ex.Message}]\n");
                }
                finally
                {
                    try { File.Delete(genPath); } catch { /* best effort cleanup */ }
                }
            }

            merged.Output = outputs.ToString();
            return merged;
        }

        // .MaxymumGen files persist and are regenerated each build. .MaxymumVerify.csproj is deleted after its build. A leaked one is harmless because Unity does not import .csproj or .slnx files.
        internal const string GeneratedCsprojSuffix = ".MaxymumGen.csproj";
        internal const string GeneratedSolutionSuffix = ".MaxymumGen.slnx";
        internal const string VerifyCsprojSuffix = ".MaxymumVerify.csproj";

        /// <summary>Write a solution that builds the current scripts, including ones Unity has not added to its csproj files yet.</summary>
        /// <remarks>Each default assembly entry points to a glob based copy, and other projects stay unchanged. Returns the original solution when there is nothing to rewrite. Pure file IO, so safe off the main thread.</remarks>
        public static string ResolveGlobSolution(string projectRoot)
        {
            var solution = FindDefaultSolution(projectRoot);
            if (solution == null) return null;

            try
            {
                var solutionText = File.ReadAllText(solution);

                // A quoted .csproj token matches entries in both .sln and .slnx. Paths are relative to the solution folder.
                var solutionDir = Path.GetDirectoryName(solution);
                bool rewroteAny = false;

                string rewritten = Regex.Replace(
                    solutionText,
                    "\"([^\"]+\\.csproj)\"",
                    m =>
                    {
                        var relProj = m.Groups[1].Value;
                        var assemblyName = Path.GetFileNameWithoutExtension(relProj);
                        var globRoots = TryBuildDefaultAssemblyGlob(assemblyName, projectRoot);
                        if (globRoots == null)
                            return m.Value;
                        var g = globRoots.Value;

                        var absProj = Path.GetFullPath(Path.Combine(solutionDir, relProj.Replace('\\', Path.DirectorySeparatorChar)));
                        if (!File.Exists(absProj)) return m.Value;

                        var genAbs = Path.Combine(Path.GetDirectoryName(absProj),
                            Path.GetFileNameWithoutExtension(absProj) + GeneratedCsprojSuffix);
                        File.WriteAllText(genAbs, ReplaceCompileItemsWithGlob(File.ReadAllText(absProj), g.include, g.exclude));
                        rewroteAny = true;

                        // Keep the relative directory and swap only the file name.
                        var genRel = relProj.Substring(0, relProj.Length - Path.GetFileName(relProj).Length)
                                     + Path.GetFileNameWithoutExtension(relProj) + GeneratedCsprojSuffix;
                        return "\"" + genRel + "\"";
                    },
                    RegexOptions.IgnoreCase);

                if (!rewroteAny) return solution;

                var genSolution = Path.Combine(solutionDir,
                    Path.GetFileNameWithoutExtension(solution) + GeneratedSolutionSuffix);
                File.WriteAllText(genSolution, rewritten);
                return genSolution;
            }
            catch (Exception ex)
            {
                // Fall back to the real solution, so the build still runs without the new loose scripts.
                UnityEngine.Debug.LogWarning($"[Maxymum MCP] New script files could not be added to the script check, so it checks the project as it was ({ex.GetType().Name}: {ex.Message}); " +
                                             "brand-new scripts are checked once Unity has imported them.");
                return solution;
            }
        }

        // Add the new files as <Compile> items before </Project>. ResolveNewFiles already dropped listed files, so nothing duplicates.
        internal static string InjectCompileItems(string csprojContent, List<string> relBackslashFiles)
        {
            var sb = new StringBuilder("  <ItemGroup>\r\n");
            foreach (var f in relBackslashFiles)
                sb.Append("    <Compile Include=\"").Append(f).Append("\" />\r\n");
            sb.Append("  </ItemGroup>\r\n");

            int idx = csprojContent.LastIndexOf("</Project>", StringComparison.Ordinal);
            return idx < 0 ? csprojContent + "\r\n" + sb : csprojContent.Insert(idx, sb.ToString());
        }

        // Replace every <Compile> item with one glob and keep references, defines and analyzers, so scripts Unity has not listed still compile.
        internal static string ReplaceCompileItemsWithGlob(string csprojContent, string includeGlob, string excludeGlob)
        {
            // Strip each self closing or paired <Compile> item with its line.
            var stripped = Regex.Replace(
                csprojContent,
                @"[\t ]*<Compile\b[^>]*?(?:/>|>.*?</Compile>)\s*?\r?\n?",
                string.Empty,
                RegexOptions.Singleline);

            var sb = new StringBuilder("  <ItemGroup>\r\n");
            sb.Append("    <Compile Include=\"").Append(includeGlob).Append('"');
            if (!string.IsNullOrEmpty(excludeGlob))
                sb.Append(" Exclude=\"").Append(excludeGlob).Append('"');
            sb.Append(" />\r\n  </ItemGroup>\r\n");

            // Insert before the Sdk.targets import that ends Unity's csproj, or else before </Project>.
            int idx = stripped.IndexOf("<Import Project=\"Sdk.targets\"", StringComparison.Ordinal);
            if (idx < 0) idx = stripped.LastIndexOf("</Project>", StringComparison.Ordinal);
            return idx < 0 ? stripped + "\r\n" + sb : stripped.Insert(idx, sb.ToString());
        }

        // Unity's default assemblies for scripts outside any asmdef. Their source set can be derived from disk alone, so they are globbed.
        private static readonly Dictionary<string, (string include, bool editorOnly)> s_defaultAssemblyGlobs =
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase)
            {
                { "Assembly-CSharp",                 ("Assets", false) },
                { "Assembly-CSharp-firstpass",       ("Assets", false) },
                { "Assembly-CSharp-Editor",          ("Assets", true) },
                { "Assembly-CSharp-Editor-firstpass",("Assets", true) },
            };

        /// <summary>Build the include and exclude globs that reproduce a default assembly's source set.</summary>
        /// <remarks>Editor assemblies take only Editor folders, the others take everything else, and both skip asmdef subtrees. Pure IO, so safe off the main thread.</remarks>
        internal static (string include, string exclude)? TryBuildDefaultAssemblyGlob(string assemblyName, string projectRoot)
        {
            if (string.IsNullOrEmpty(assemblyName) ||
                !s_defaultAssemblyGlobs.TryGetValue(assemblyName, out var spec))
                return null;

            var root = spec.include;
            var excludes = new List<string>();

            if (spec.editorOnly)
            {
                var include = root + @"\**\Editor\**\*.cs";
                AppendAsmdefExcludes(excludes, projectRoot, root);
                return (include, string.Join(";", excludes));
            }
            else
            {
                excludes.Add(root + @"\**\Editor\**\*.cs");
                AppendAsmdefExcludes(excludes, projectRoot, root);
                return (root + @"\**\*.cs", string.Join(";", excludes));
            }
        }

        // Exclude every asmdef subtree under root, since those scripts belong to the asmdef's assembly.
        private static void AppendAsmdefExcludes(List<string> excludes, string projectRoot, string root)
        {
            try
            {
                var rootAbs = Path.Combine(projectRoot, root);
                if (!Directory.Exists(rootAbs)) return;
                foreach (var asmdef in Directory.GetFiles(rootAbs, "*.asmdef", SearchOption.AllDirectories))
                {
                    var dir = Path.GetDirectoryName(asmdef);
                    var rel = MakeProjectRelative(projectRoot, dir).Replace('/', '\\').TrimEnd('\\');
                    if (!string.IsNullOrEmpty(rel))
                        excludes.Add(rel + @"\**\*.cs");
                }
            }
            catch (Exception ex)
            {
                // Including a few extra scripts beats failing the verify build.
                UnityEngine.Debug.LogWarning($"[Maxymum MCP] Could not read the assembly definitions under '{root}': {ex.Message}");
            }
        }

        // Falls back to the full path when abs is outside the project.
        private static string MakeProjectRelative(string projectRoot, string abs)
        {
            return McpPaths.RelativeTo(abs, projectRoot) ?? Path.GetFullPath(abs);
        }

        // Guess the default assembly of an Assets script Unity has not imported yet.
        private static string GuessAssembly(string relForward)
        {
            if (!relForward.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return null;
            var padded = "/" + relForward.ToLowerInvariant() + "/";
            return padded.Contains("/editor/") ? "Assembly-CSharp-Editor" : "Assembly-CSharp";
        }

        private static bool CsprojListsFile(string csprojPath, string relBackslashPath)
        {
            try
            {
                return File.ReadAllText(csprojPath)
                    .IndexOf("Include=\"" + relBackslashPath + "\"", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }
    }
}
