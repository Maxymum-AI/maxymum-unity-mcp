// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;
using Debug = UnityEngine.Debug;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Run a child process without letting it freeze a domain reload.</summary>
    /// <remarks>A reload freezes when an aborted thread disposes a Process whose async readers still wait on its pipes. So every child is killed with its tree before a reload, the reload waits for the calling thread, and a process is disposed only after both readers see end of stream. A child without redirected output cannot hold a reload.</remarks>
    [InitializeOnLoad]
    // Clearing the live child registry on a play mode change would leave children nothing can stop.
    [NoAutoStaticsCleanup]
    internal static class ChildProcess
    {
        /// <summary>How long a reload waits for killed children's calls before it goes ahead with a warning.</summary>
        internal const int ReloadWaitMs = 5000;

        /// <summary>The same wait on quit, shorter because the editor is exiting anyway.</summary>
        internal const int QuitWaitMs = 2000;

        /// <summary>How long to wait for end-of-stream once the child has exited, or been killed.
        /// It normally arrives within milliseconds.</summary>
        internal const int DrainMs = 10000;

        const int KillerWaitMs = 5000;

        static int s_drainMs = DrainMs;
        static int s_leftUndisposed;

        internal readonly struct Result
        {
            /// <summary>The child's exit code, or -1 when it did not run to completion.</summary>
            public readonly int ExitCode;
            public readonly string StdOut;
            public readonly string StdErr;
            /// <summary>It outlived its timeout, and was killed with its tree.</summary>
            public readonly bool TimedOut;
            /// <summary>Killed, or never started, because the editor is reloading scripts or
            /// quitting. Says nothing about the child's own behaviour.</summary>
            public readonly bool Stopped;
            /// <summary>When a process tree was killed on this call's behalf (timeout or stop), or
            /// <see cref="DateTime.MinValue"/>. Whatever it had locked, it did not unlock.</summary>
            public readonly DateTime KilledUtc;

            public Result(int exitCode, string stdOut, string stdErr, bool timedOut, bool stopped, DateTime killedUtc)
            {
                ExitCode = exitCode;
                StdOut = stdOut;
                StdErr = stdErr;
                TimedOut = timedOut;
                Stopped = stopped;
                KilledUtc = killedUtc;
            }
        }

        /// <summary>One live child. Its lock keeps a kill apart from the release, so a PID is used only while a handle stops Windows reusing it.</summary>
        internal sealed class Entry
        {
            public Process Process;
            public string Description;
            /// <summary>The call has let go of the process: disposed it, or left it to the
            /// collector because a reader was still waiting on it.</summary>
            public bool Released;
            public bool Stopped;
            public DateTime KilledUtc = DateTime.MinValue;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        }

        /// <summary>The live children of one owner, and whether that owner has stopped them.</summary>
        /// <remarks>The editor's registry is stopped by the reload and quit hooks. A test that stops children uses its own, since stopping the editor's refuses every new child.</remarks>
        internal sealed class Registry
        {
            readonly List<Entry> _live = new List<Entry>();
            bool _stopping;

            /// <summary>True once this registry has begun stopping its children. Nothing new starts in it after that.</summary>
            internal bool IsStopping
            {
                get { lock (_live) return _stopping; }
            }

            internal int LiveCount
            {
                get { lock (_live) return _live.Count; }
            }

            /// <summary>Start and register the entry's process unless this registry is stopping.</summary>
            /// <remarks>Runs under <see cref="StopAll"/>'s lock, so no child starts after the sweep.</remarks>
            internal bool TryStart(Entry entry)
            {
                lock (_live)
                {
                    if (_stopping) return false;
                    entry.Process.Start();
                    _live.Add(entry);
                    return true;
                }
            }

            internal void Remove(Entry entry)
            {
                lock (_live) _live.Remove(entry);
            }

            /// <summary>Kill every live child with its tree, then wait up to <paramref name="waitMs"/> for their calls to return. Nothing new starts afterwards.</summary>
            internal void StopAll(int waitMs)
            {
                Entry[] live;
                lock (_live)
                {
                    _stopping = true;
                    live = _live.ToArray();
                }
                if (live.Length == 0) return;

                foreach (var e in live)
                {
                    lock (e)
                    {
                        if (e.Released || e.Stopped) continue;
                        e.Stopped = true;
                        // A call draining a child that has already exited has nothing left to kill.
                        if (KillTree(e.Process)) e.KilledUtc = DateTime.UtcNow;
                    }
                }

                var clock = Stopwatch.StartNew();
                var stuck = new List<string>();
                foreach (var e in live)
                    if (!e.Done.Wait(Math.Max(0, waitMs - (int)clock.ElapsedMilliseconds)))
                        stuck.Add(e.Description);

                if (stuck.Count > 0)
                    Debug.LogWarning($"[Maxymum MCP] {stuck.Count} child process(es) did not stop within "
                                     + $"{waitMs / 1000.0:0.#}s: {string.Join("; ", stuck)}. The reload or quit goes "
                                     + "ahead without them; whatever is still holding their output is left running.");
            }

            /// <summary>Undo <see cref="StopAll"/>, for tests only. In production nothing may start between a stop and its reload or quit.</summary>
            internal void ResumeAfterStopForTests()
            {
                lock (_live) _stopping = false;
            }
        }

        static readonly Registry s_editorRegistry = new Registry();

        /// <summary>True once this domain has begun stopping its children for a reload or quit.</summary>
        internal static bool IsStopping => s_editorRegistry.IsStopping;

        static ChildProcess()
        {
            AssemblyReloadEvents.beforeAssemblyReload += () => StopAll(ReloadWaitMs);
            EditorApplication.quitting += () => StopAll(QuitWaitMs);
        }

        /// <summary>Run <paramref name="psi"/> to completion and return its output. Call it off the main thread when the child is slow.</summary>
        /// <remarks>This sets redirection and the window, and the caller sets the rest. On timeout the whole tree is killed, because with Git for Windows the grandchild is git. A null <paramref name="registry"/> means the editor's own.</remarks>
        internal static Result Run(ProcessStartInfo psi, int timeoutMs, string description, Registry registry = null)
        {
            registry ??= s_editorRegistry;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var outEnded = new ManualResetEventSlim();
            var errEnded = new ManualResetEventSlim();

            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => Collect(stdout, outEnded, e.Data);
            p.ErrorDataReceived += (_, e) => Collect(stderr, errEnded, e.Data);

            var entry = new Entry { Process = p, Description = description };
            bool started;
            try { started = registry.TryStart(entry); }
            catch
            {
                p.Dispose();
                throw;
            }
            if (!started)
            {
                p.Dispose();
                return new Result(-1, "", StoppedMessage, false, true, DateTime.MinValue);
            }

            try
            {
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                var exited = p.WaitForExit(timeoutMs);
                if (!exited)
                {
                    lock (entry)
                    {
                        if (KillTree(p)) entry.KilledUtc = DateTime.UtcNow;
                    }
                }

                // Bounded, because a descendant that inherited a pipe can hold it open after the child exits.
                if (!WaitForBoth(outEnded, errEnded, s_drainMs))
                {
                    bool killedTree;
                    lock (entry)
                    {
                        killedTree = KillTree(p);
                        if (killedTree && entry.KilledUtc == DateTime.MinValue) entry.KilledUtc = DateTime.UtcNow;
                    }
                    // Callers clear lock files after a kill, so record one only for a live root. No kill means no second drain.
                    if (!killedTree || !WaitForBoth(outEnded, errEnded, s_drainMs))
                        Debug.LogWarning($"[Maxymum MCP] {description} finished, but a process it started still holds "
                                         + "its output open, out of reach of the tree kill, and is left running.");
                }

                int exitCode;
                bool stopped;
                DateTime killed;
                lock (entry)
                {
                    stopped = entry.Stopped;
                    killed = entry.KilledUtc;
                }
                exitCode = -1;
                if (exited && !stopped)
                {
                    try { exitCode = p.ExitCode; }
                    catch (InvalidOperationException) { }
                }

                return new Result(exitCode, Read(stdout), stopped ? StoppedMessage : Read(stderr),
                    timedOut: !exited && !stopped, stopped: stopped, killedUtc: killed);
            }
            finally
            {
                registry.Remove(entry);
                lock (entry)
                {
                    entry.Released = true;
                    // Dispose only after both readers end. Disposing earlier on an aborted thread freezes the reload.
                    if (outEnded.IsSet && errEnded.IsSet) p.Dispose();
                    else Interlocked.Increment(ref s_leftUndisposed);
                }
                entry.Done.Set();
            }
        }

        internal const string StoppedMessage = "stopped: the editor is reloading scripts or quitting";

        static void Collect(StringBuilder sb, ManualResetEventSlim ended, string line)
        {
            try
            {
                if (line == null) ended.Set();   // DataReceivedEventArgs.Data is null exactly once, at end of stream
                else lock (sb) sb.AppendLine(line);
            }
            catch (Exception) { /* a reader's callback must never throw into the pool */ }
        }

        static string Read(StringBuilder sb)
        {
            lock (sb) return sb.ToString();
        }

        static bool WaitForBoth(ManualResetEventSlim a, ManualResetEventSlim b, int ms)
        {
            var clock = Stopwatch.StartNew();
            if (!a.Wait(ms)) return false;
            return b.Wait(Math.Max(0, ms - (int)clock.ElapsedMilliseconds));
        }

        /// <summary>Stop the editor's children, on <c>beforeAssemblyReload</c> and on quit.</summary>
        internal static void StopAll(int waitMs) => s_editorRegistry.StopAll(waitMs);

        /// <summary>Kill <paramref name="p"/> and everything it started.</summary>
        /// <remarks>Unity's .NET profile lacks <c>Kill(entireProcessTree)</c>, so this runs <c>taskkill /T</c> on Windows and walks <c>ps</c> elsewhere. The root dies last because both walks start from a live root. Returns whether a live root was found, and callers must not report a kill otherwise.</remarks>
        internal static bool KillTree(Process p)
        {
            int pid;
            try
            {
                if (p.HasExited) return false;
                pid = p.Id;
            }
            catch (Exception) { return false; }

#if UNITY_EDITOR_WIN
            try
            {
                using var killer = Process.Start(new ProcessStartInfo
                {
                    FileName = "taskkill",
                    Arguments = $"/T /F /PID {pid}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    // Redirected to keep it out of Unity's output. A line per process never fills the pipe, so nothing reads it.
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                killer?.WaitForExit(KillerWaitMs);
            }
            catch (Exception) { /* fall through to the direct kill */ }
#else
            KillDescendants(pid);
#endif
            try { if (!p.HasExited) p.Kill(); }
            catch (Exception) { }
            return true;
        }

#if !UNITY_EDITOR_WIN
        /// <summary>Kill every descendant of <paramref name="root"/>, leaves first, from one <c>ps</c> listing.</summary>
        static void KillDescendants(int root)
        {
            string listing;
            try
            {
                using var ps = Process.Start(new ProcessStartInfo("/bin/ps", "-A -o pid= -o ppid=")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                });
                // A synchronous read has no reader thread, so it cannot freeze a reload.
                listing = ps.StandardOutput.ReadToEnd();
                ps.WaitForExit(KillerWaitMs);
            }
            catch (Exception) { return; }

            var children = new Dictionary<int, List<int>>();
            foreach (var line in listing.Split('\n'))
            {
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !int.TryParse(parts[0], out var pid) || !int.TryParse(parts[1], out var ppid)) continue;
                if (!children.TryGetValue(ppid, out var list)) children[ppid] = list = new List<int>();
                list.Add(pid);
            }

            var order = new List<int>();
            var seen = new HashSet<int> { root };
            var stack = new Stack<(int pid, bool expanded)>();
            stack.Push((root, false));
            while (stack.Count > 0)
            {
                var (pid, expanded) = stack.Pop();
                if (expanded)
                {
                    if (pid != root) order.Add(pid);
                    continue;
                }
                stack.Push((pid, true));
                if (!children.TryGetValue(pid, out var kids)) continue;
                foreach (var k in kids)
                    if (seen.Add(k)) stack.Push((k, false));
            }

            foreach (var pid in order)
            {
                try
                {
                    using var d = Process.GetProcessById(pid);
                    d.Kill();
                }
                catch (Exception) { /* gone already */ }
            }
        }
#endif

        // Test seams

        /// <summary>How many children are live in the editor's own registry.</summary>
        internal static int LiveCountForTests => s_editorRegistry.LiveCount;

        /// <summary>How many calls have let go of a process without disposing it, because a
        /// reader was still waiting on its output.</summary>
        internal static int LeftUndisposedForTests => Volatile.Read(ref s_leftUndisposed);

        /// <summary>Set the end of stream wait for tests. Zero restores <see cref="DrainMs"/>.</summary>
        internal static void SetDrainMsForTests(int ms) => s_drainMs = ms > 0 ? ms : DrainMs;

        /// <summary>Create a registry for a test that stops children.</summary>
        /// <remarks>Pass it to Run. Swapping the editor's registry would also catch the editor's own calls on other threads.</remarks>
        internal static Registry NewRegistryForTests() => new Registry();
    }
}
