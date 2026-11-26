// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Run C# snippets in the live editor domain, inside an Undo group that reverts on throw.</summary>
    [McpToolGroup("Eval")]
    [AutoStaticsCleanup]
    internal static partial class EvalTools
    {
        // Substring match on qualified names. It catches accidents and is not a security boundary.
        // System.IO.Path stays allowed because it does no I/O.
        static readonly string[] DefaultBannedTokens =
        {
            "System.Diagnostics.Process",
            "System.Net.",
            "System.IO.File",
            "System.IO.Directory",
            "System.IO.StreamWriter",
            "System.IO.BinaryWriter",
            "System.Reflection.Assembly.Load",
            "Application.Quit",
        };

        static readonly string[] ReadOnlyExtraBannedTokens =
        {
            "AssetDatabase.Delete",
            "AssetDatabase.Create",
            "AssetDatabase.Save",
            "AssetDatabase.Move",
            "AssetDatabase.CopyAsset",
            "AssetDatabase.Import",
            "Object.Destroy",
            "GameObject.Destroy",
            "UnityEngine.Object.Destroy",
            "DestroyImmediate",
            "EditorSceneManager.Save",
            "EditorSceneManager.Open",
            "EditorSceneManager.New",
        };

        // Tool

        [McpTool("script_evaluate",
            "Evaluate a C# snippet against the live editor AppDomain (UnityEditor, UnityEngine, project assemblies referenced). Wrap an expression in `return <expr>;` to capture value. Debug.Log output captured, BOUNDED: past 8,000 characters only the first and last lines are kept, one line counts what was left out between them, and the error lines from that part are kept (up to 4,000 characters); outputLines and outputLinesLeftOut appear then. Return a value rather than logging many lines. Scene/asset mutations wrapped in Undo group; reverted on exception. readOnly=true rejects destructive APIs (AssetDatabase writes, Destroy, scene save). Not a security sandbox — approval-gated. "
            + "RUNS ON THE EDITOR MAIN THREAD, so it blocks the editor while it runs: keep snippets short. Every while, for and do-while loop is automatically rewritten to check a stop flag, so timeoutSeconds (default 15) can unwind a runaway one — but a foreach loop is not, and a block in no such loop (a long sleep, a synchronous network read, deep recursion) cannot be interrupted by anything and freezes the editor until it finishes. Prefer a bounded query over a wait. "
            + "SAFE IN PLAY MODE: evaluating compiles into Temp/, which Unity never imports, so it does NOT reload the domain or the scene. What DOES reset a playing scene is a real script compile — so avoid writing a .cs file or calling asset_refresh while playing. Play-mode scene changes are discarded when play STOPS; asset and script writes persist.",
            RequiresApproval = true,
            // Eval runs arbitrary C#, so one "always allow" would approve every later snippet.
            AllowAlwaysAllow = false)]
        public static Task<McpToolResult> Evaluate(
            [McpDescription("C# statements (not a full file). Injected into a generated `public static object Run() { ... }` — do NOT include `using`/`namespace`/`class`. UnityEngine, UnityEditor, System.Linq imported plus `using static UnityEngine.Object` so Destroy/DestroyImmediate/Instantiate/FindObjectsByType work bare. Bare `Object` is aliased to UnityEngine.Object (use `object` for System.Object). Use `return <expr>;` to capture a value.")] string code,
            [McpDescription("Reject destructive APIs. Default false.")] bool readOnly = false,
            [McpDescription("Allow System.IO/Process/Net tokens otherwise rejected. Default false.")] bool allowIO = false,
            [McpDescription("Stop the snippet after this many seconds (default 15, max 600). The snippet runs ON THE EDITOR MAIN THREAD, so a loop that never ends freezes the whole editor; while, for and do-while loops are rewritten to check a stop flag (foreach is not), and this is when that flag is raised.")] double timeoutSeconds = DefaultTimeoutSeconds)
        {
            if (string.IsNullOrWhiteSpace(code))
                return Task.FromResult(ToolError.InvalidArgument("code is empty"));

            // Blank strings and comments so Debug.Log("System.Net.Http") passes. Interpolation holes stay visible.
            var banned = new List<string>();
            if (!allowIO) banned.AddRange(DefaultBannedTokens);
            if (readOnly) banned.AddRange(ReadOnlyExtraBannedTokens);
            var scanned = code.Contains("$\"") || code.Contains("$@\"") || code.Contains("@$\"")
                ? code
                : DeprecationCatalog.StripCommentsAndStrings(code);
            foreach (var token in banned)
            {
                if (scanned.Contains(token))
                    return Task.FromResult(ToolError.Conflict(
                        $"Rejected: snippet contains banned token '{token}'.",
                        hint: (readOnly ? "Set readOnly=false to permit mutations. " : "") +
                              "Set allowIO=true only if you really need file/process/net APIs."));
            }

            // EvalGuard explains why stop checks are injected.
            var instrumented = EvalLoopGuard.Instrument(code, out var guardedLoops);
            return BuildAndRun(instrumented, code, guardedLoops, ClampTimeout(timeoutSeconds), isRetry: false);
        }

        internal const double DefaultTimeoutSeconds = 15;
        internal const double MaxTimeoutSeconds = 600;

        /// <summary>
        /// How long a snippet's build may take before the call reports it as failed. Unity starts
        /// the build only after any script compile it has requested, and a requested compile can
        /// be held back, for example by a reload lock. Without a limit the call then waits forever.
        /// A test shortens it to reach the late build path.
        /// </summary>
        internal static double BuildTimeLimitSeconds = 60;

        /// <summary>Time the watchdog gives a stopped snippet to unwind before it answers the caller.</summary>
        const int UnwindGraceMs = 2000;

        static double ClampTimeout(double seconds)
            => double.IsNaN(seconds) || seconds <= 0 ? DefaultTimeoutSeconds
             : seconds > MaxTimeoutSeconds ? MaxTimeoutSeconds : seconds;

        /// <summary>File whose creation stops a running snippet. A pool thread polls it, since the blocked main thread queues every button and tool call.</summary>
        internal static string StopSentinelPath => McpPaths.Temp("stop-eval");

        /// <summary>
        /// Eval types loaded into this domain, by type name. It dies with the domain that holds its assemblies, so it never goes stale and needs no play mode hook.
        /// TypeCache misses assemblies loaded after a domain reload. Main thread only.
        /// </summary>
        static readonly Dictionary<string, Type> s_loaded = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>Hash a snippet so identical source reuses its loaded assembly, since none unloads before a domain reload. A collision in the 64 bit key would run another snippet's code.</summary>
        internal static string SourceKey(string snippet)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(snippet));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Compile and run one snippet. <paramref name="original"/> is the uninstrumented source, retried when the instrumented one fails to compile.</summary>
        static Task<McpToolResult> BuildAndRun(string snippet, string original, int guardedLoops,
                                               double timeoutSeconds, bool isRetry)
        {
            var className = "__McpEval_" + SourceKey(snippet);
            var runtimeNamespace = "Maxymum.Mcp.Eval";
            var fullTypeName = runtimeNamespace + "." + className;

            // AssemblyBuilder takes this path, so it stays project relative.
            var tempDir = McpPaths.ProjectRelative(McpPaths.Temp("Eval"));
            Directory.CreateDirectory(tempDir);
            var srcPath = tempDir + "/" + className + ".cs";
            var dllPath = tempDir + "/" + className + ".dll";

            // Already loaded in this domain, so skip the compile. The unguarded retry hashes differently.
            if (s_loaded.ContainsKey(fullTypeName))
            {
                var reuse = new TaskCompletionSource<McpToolResult>();
                RunCompiledAssembly(dllPath, fullTypeName, reuse, timeoutSeconds, guardedLoops, isRetry);
                return reuse.Task;
            }

            var wrapped = BuildWrappedSource(runtimeNamespace, className, snippet);
            File.WriteAllText(srcPath, wrapped);

#pragma warning disable CS0618 // AssemblyBuilder is marked obsolete in newer Unity but still the supported in-editor path.
            var builder = new AssemblyBuilder(dllPath, new[] { srcPath });
            builder.flags = AssemblyBuilderFlags.EditorAssembly;
            builder.referencesOptions = ReferencesOptions.UseEngineModules;
            builder.additionalReferences = GetReferenceAssemblyPaths(builder.defaultReferences);
#pragma warning restore CS0618

            var tcs = new TaskCompletionSource<McpToolResult>();
            // Set by whichever comes first, the build finishing or the build time limit.
            var settled = 0;

            builder.buildFinished += (outputPath, messages) =>
            {
                try
                {
                    // The call already reported this build as too slow, so its snippet must not
                    // run behind the caller's back.
                    if (Interlocked.Exchange(ref settled, 1) == 1) return;

                    var errors = messages
                        .Where(m => m.type == CompilerMessageType.Error)
                        .Select(m => $"{Path.GetFileName(m.file)}({m.line},{m.column}): {m.message}")
                        .ToArray();

                    if (errors.Length > 0)
                    {
                        // A failed compile most likely comes from the loop rewrite, so retry the untouched source once.
                        if (!isRetry && guardedLoops > 0)
                        {
                            // Complete the tcs on every path, since t.Result throws for a faulted or cancelled retry.
                            BuildAndRun(original, original, 0, timeoutSeconds, isRetry: true)
                                .ContinueWith(t =>
                                {
                                    if (t.IsCompletedSuccessfully) { tcs.TrySetResult(t.Result); return; }
                                    tcs.TrySetResult(McpToolResult.Error(
                                        "Compilation failed, and the unguarded retry did not "
                                        + "complete either: "
                                        + (t.Exception?.GetBaseException().Message ?? "cancelled")
                                        + "\nOriginal errors:\n" + string.Join("\n", errors)));
                                });
                            return;
                        }

                        tcs.TrySetResult(McpToolResult.Error(
                            "Compilation failed:\n" + string.Join("\n", errors)));
                        return;
                    }

                    if (!File.Exists(outputPath))
                    {
                        tcs.TrySetResult(ToolError.UnityRefused("Build reported success but DLL not produced."));
                        return;
                    }

                    RunCompiledAssembly(outputPath, runtimeNamespace + "." + className, tcs,
                                        timeoutSeconds, guardedLoops, isRetry);
                }
                finally
                {
                    try { if (File.Exists(srcPath)) File.Delete(srcPath); } catch { }
                }
            };

            if (!builder.Build())
            {
                tcs.TrySetResult(ToolError.UnityRefused("Failed to start AssemblyBuilder. Another build may be in progress."));
                return tcs.Task;
            }

            var limitSeconds = BuildTimeLimitSeconds;
            Task.Delay(TimeSpan.FromSeconds(limitSeconds)).ContinueWith(_ =>
            {
                if (Interlocked.Exchange(ref settled, 1) == 1) return;
                tcs.TrySetResult(ToolError.UnityRefused(
                    $"Unity did not finish building the snippet within {limitSeconds:0.#}s, so it did not run. "
                    + "The likeliest cause is a script compile Unity has requested but not started, "
                    + "because a snippet's build waits for it.",
                    hint: $"Check the compile with {ToolName.Of(typeof(DebugTools), nameof(DebugTools.WaitForCompilation))}, then evaluate again.",
                    kind: "Timeout"));
            });

            PollUntilFinished(builder, tcs.Task);
            return tcs.Task;
        }

        /// <summary>
        /// Read the builder's status every editor update until <paramref name="done"/> completes.
        /// </summary>
        /// <remarks>Reading the status is what delivers buildFinished while Unity holds its compile tick, as it
        /// does in Play mode with Recompile After Finished Playing.</remarks>
#pragma warning disable CS0618 // AssemblyBuilder is obsolete.
        static void PollUntilFinished(AssemblyBuilder builder, Task done)
        {
            EditorApplication.CallbackFunction poll = null;
            poll = () =>
            {
                if (done.IsCompleted) { EditorApplication.update -= poll; return; }
                try { _ = builder.status; }
                catch { EditorApplication.update -= poll; }
            };
            EditorApplication.update += poll;
#pragma warning restore CS0618
        }

        /// <summary>
        /// Load the compiled snippet into a Unity load context from its bytes, so no file lock is held on Temp/.
        /// Under CoreCLR an assembly outside Unity's load contexts never unloads (UAC0020). CurrentAssemblies exists from 6000.5 only.
        /// </summary>
        // Both System.Reflection and UnityEditor.Compilation declare Assembly.
        static System.Reflection.Assembly LoadEvalAssembly(string dllPath)
        {
            var bytes = File.ReadAllBytes(dllPath);
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(bytes);
#else
            return System.Reflection.Assembly.Load(bytes);
#endif
        }

        /// <summary>Return the generated type from the domain cache, or load it from the built DLL. A cache hit never reads <paramref name="dllPath"/>, since Unity may clear Temp/.</summary>
        static Type ResolveType(string dllPath, string fullTypeName)
        {
            if (s_loaded.TryGetValue(fullTypeName, out var cached)) return cached;

            var asm = LoadEvalAssembly(dllPath);
            var type = asm?.GetType(fullTypeName);
            // A cached null would fail this snippet for the rest of the domain's life.
            if (type != null) s_loaded[fullTypeName] = type;
            return type;
        }

        static void RunCompiledAssembly(string dllPath, string fullTypeName, TaskCompletionSource<McpToolResult> tcs,
                                        double timeoutSeconds, int guardedLoops, bool ranUnguarded)
        {
            // The group is named only when the snippet records something, so a read only eval keeps redo history.
            var undoGroup = ConditionalUndoGroup.Open();

            var logCapture = new List<EvalLogOutput.Line>();
            if (ranUnguarded)
                logCapture.Add(new EvalLogOutput.Line(EvalLogOutput.WarningTag,
                               "The loop-stop instrumentation did not compile, so this ran on " +
                               "the ORIGINAL snippet: the time limit could not have interrupted it. " +
                               "Please report the snippet — the rewriter should handle any valid C#."));
            Application.LogCallback logHandler = (condition, stack, type) =>
                logCapture.Add(new EvalLogOutput.Line(TagOf(type), condition));
            Application.logMessageReceived += logHandler;

            // The watchdog runs on a pool thread because the snippet is about to block the main thread.
            var finished = new System.Threading.ManualResetEventSlim(false);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var stopFile = StopSentinelPath;
            try { if (File.Exists(stopFile)) File.Delete(stopFile); } catch { }

            int stopping = 0;
            EvalGuard.Arm();
            var watchdog = new System.Threading.Timer(_ =>
            {
                if (finished.IsSet) return;

                string reason = null;
                try
                {
                    if (File.Exists(stopFile)) reason = "was stopped by hand";
                    else if (elapsed.Elapsed.TotalSeconds >= timeoutSeconds)
                        reason = $"ran past its {timeoutSeconds:0.#}s limit";
                }
                catch { /* a transient IO failure must not kill the watchdog */ }
                if (reason == null) return;
                if (System.Threading.Interlocked.Exchange(ref stopping, 1) != 0) return;

                EvalGuard.Stop("The evaluation " + reason + ".");

                // Nothing can free a snippet that does not unwind, so answer the caller instead.
                if (!finished.Wait(UnwindGraceMs))
                    tcs.TrySetResult(StillRunningResult(reason, guardedLoops));
            }, null, 200, 200);

            object ret = null;
            string errorText = null;
            try
            {
                var type = ResolveType(dllPath, fullTypeName);
                if (type == null)
                {
                    tcs.TrySetResult(BuildResult(false, null, logCapture, $"Generated type {fullTypeName} not found in DLL."));
                    return;
                }

                var run = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
                if (run == null)
                {
                    tcs.TrySetResult(BuildResult(false, null, logCapture, "Generated Run() method not found."));
                    return;
                }

                ret = run.Invoke(null, null);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is EvalCancelledException)
            {
                errorText = tie.InnerException.Message +
                    " The snippet was unwound at a loop check, so the editor is responsive; any " +
                    "Undo-aware changes it made have been rolled back.";
            }
            catch (TargetInvocationException tie)
            {
                errorText = FormatException(tie.InnerException ?? tie);
            }
            catch (Exception ex)
            {
                errorText = FormatException(ex);
            }
            finally
            {
                finished.Set();
                try { watchdog.Dispose(); } catch { }
                EvalGuard.Disarm();
                try { if (File.Exists(stopFile)) File.Delete(stopFile); } catch { }
                Application.logMessageReceived -= logHandler;
            }

            var recorded = undoGroup.Close("MCP Evaluate");

            if (errorText != null)
            {
                // With nothing recorded, PerformUndo would revert the user's previous change.
                if (recorded) Undo.PerformUndo();
                tcs.TrySetResult(BuildResult(false, null, logCapture, errorText));
                return;
            }

            tcs.TrySetResult(BuildResult(true, ret, logCapture, null));
        }

        /// <summary>Report that the snippet ignored its stop request and still blocks the main thread.</summary>
        internal static McpToolResult StillRunningResult(string reason, int guardedLoops)
        {
            var why = guardedLoops == 0
                ? "The stop check goes into while, for and do-while conditions, and the snippet " +
                  "has none, so the stop request has nothing to act on. A foreach loop is not " +
                  "guarded, and neither is recursion or a single blocking call (a long " +
                  "Thread.Sleep, a synchronous read)."
                : $"The stop request was raised but none of the {guardedLoops} guarded loop(s) has " +
                  "reached its next check, so the block is inside a single long operation rather " +
                  "than the loop itself.";

            return ToolError.Conflict(
                "The evaluation " + reason + " and IS STILL RUNNING. " + why + " The Unity editor " +
                "is blocked and will stay blocked until it finishes on its own; nothing can " +
                "interrupt code already running on the main thread.",
                hint: "Do not re-run this snippet. If the editor does not recover, it has to be " +
                      "killed and restarted — unsaved scene changes will be lost.");
        }

        /// <summary>
        /// The tag a captured log line carries. An Assert counts as an error: the Console files it
        /// with errors, and the bounded output keeps error lines it would otherwise leave out.
        /// </summary>
        internal static string TagOf(LogType type)
            => type == LogType.Error || type == LogType.Exception || type == LogType.Assert ? EvalLogOutput.ErrorTag
             : type == LogType.Warning ? EvalLogOutput.WarningTag
             : EvalLogOutput.LogTag;

        static McpToolResult BuildResult(bool success, object ret, List<EvalLogOutput.Line> logCapture, string error)
        {
            var output = EvalLogOutput.Bound(logCapture);

            // The body's success field carries the eval outcome.
            return McpToolResult.Success(new
            {
                success,
                output = output.Text,
                outputLines = output.OmittedLines > 0 ? output.TotalLines : (int?)null,
                outputLinesLeftOut = output.OmittedLines > 0 ? output.OmittedLines : (int?)null,
                result = success ? FormatResult(ret) : null,
                errors = !string.IsNullOrEmpty(error) ? new[] { error } : null,
                playModeWarning = PlayModeWarning(Application.isPlaying),
            });
        }

        /// <summary>Build the play mode warning. Eval compiles into Temp/, which Unity never imports, so only a real script compile resets a playing scene.</summary>
        internal static string PlayModeWarning(bool isPlaying)
        {
            if (!isPlaying) return null;
            return "This ran while the editor was in PLAY MODE, which is safe: evaluating does NOT "
                 + "reload the scene. The snippet compiles into Temp/, which Unity never imports, "
                 + "so no domain reload follows it. What DOES reset a playing scene is a real "
                 + "script compile — so do not write a .cs file or call asset_refresh while "
                 + "playing, and if the hierarchy looks emptied, that is where to look rather than "
                 + "at this call. Separately, play-mode scene changes are discarded when play "
                 + "STOPS; only asset and script writes survive it.";
        }
        internal static string BuildWrappedSource(string ns, string className, string body)
        {
            return
@"using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using static UnityEngine.Object;
// `using System` + `using UnityEngine` makes bare `Object` ambiguous (CS0104), and the snippet
// author cannot add a using — the wrapper owns them. In an editor eval `Object` means the Unity one (which is also what the
// `using static UnityEngine.Object` above assumes), and `System.Object` is still spelled
// `object`, so nothing becomes unreachable.
using Object = UnityEngine.Object;

namespace " + ns + @"
{
    internal static class " + className + @"
    {
        public static object Run()
        {
            " + body + @"
            return null;
        }
    }
}
";
        }

        static string[] GetReferenceAssemblyPaths(string[] defaultReferences)
        {
            // Unity already references its .NET Standard shims, so a loaded assembly with the same
            // name would be a second copy. Mono's own facades are such copies once anything loads
            // one, and the compiler then refuses every snippet with CS1703.
            var referencedByUnity = new HashSet<string>(
                defaultReferences.Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);

            // Keep the highest version of each name, or Mono's forwarders make HttpClient ambiguous (CS0433).
            var byName = new Dictionary<string, (Version Version, string Path)>(StringComparer.OrdinalIgnoreCase);
            foreach (var asm in LoadedAssemblies.All())
            {
                try
                {
                    if (asm.IsDynamic) continue;
                    var loc = LoadedAssemblies.PathOf(asm);
                    if (string.IsNullOrEmpty(loc) || !File.Exists(loc)) continue;

                    var name = asm.GetName();
                    var simple = name.Name;
                    if (string.IsNullOrEmpty(simple) || referencedByUnity.Contains(simple)) continue;

                    if (!byName.TryGetValue(simple, out var existing) ||
                        (name.Version != null && (existing.Version == null || name.Version > existing.Version)))
                    {
                        byName[simple] = (name.Version, loc);
                    }
                }
                catch { /* Some dynamic assemblies throw on Location or GetName. */ }
            }

            var paths = new string[byName.Count];
            int i = 0;
            foreach (var entry in byName.Values) paths[i++] = entry.Path;
            return paths;
        }

        static string FormatResult(object value)
        {
            if (value == null) return "null";
            if (value is string s) return "\"" + s + "\"";
            if (value is UnityEngine.Object uo)
                return uo == null ? "null (destroyed UnityEngine.Object)" : $"{uo.GetType().Name} \"{uo.name}\"";
            try { return value.ToString(); }
            catch (Exception ex) { return $"<ToString() threw: {ex.Message}>"; }
        }

        static string FormatException(Exception ex)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(ex.GetType().Name).Append(": ").AppendLine(ex.Message);
            if (!string.IsNullOrEmpty(ex.StackTrace))
            {
                sb.AppendLine(ex.StackTrace);
            }
            return sb.ToString();
        }
    }
}
