// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Track each .unitypackage import as a record the caller polls with assetstore_import_status.
    /// A held call would outlast the client's idle timeout, and a signature modal can block the main thread, so the launch waits a tick.
    /// Records live in SessionState because a script import reloads the domain.
    /// Only one import runs at a time because Unity's import events carry only a package name.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static partial class PackageImportJobs
    {
        public const string Starting = "starting";
        public const string Running = "running";
        public const string Imported = "imported";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";
        public const string NoCallback = "no-callback";

        /// <summary>Seconds the editor must sit idle before a running job becomes NoCallback. Busy or blocked time does not count.</summary>
        internal const int IdleGraceSeconds = 60;

        /// <summary>How often a running job is checked.</summary>
        internal static readonly TimeSpan EvaluateInterval = TimeSpan.FromSeconds(1);

        /// <summary>A frame gap longer than this means the main thread was blocked, and blocked time never counts as idle.</summary>
        internal static readonly TimeSpan BlockedGap = TimeSpan.FromSeconds(5);

        /// <summary>Records kept per editor session, newest first. Ids beyond it are forgotten.</summary>
        internal const int MaxJobs = 20;

        private const string DefaultSessionKey = "MaxymumMcp_PackageImports";

        /// <summary>Persisted with the job but never shown to a caller.</summary>
        private const string IdleSinceField = "_idleSince";

        // Seams that tests replace
        private static string s_sessionKey = DefaultSessionKey;
        private static Action<string, bool> s_launch = LaunchWithUnity;
        private static Action<Action> s_schedule = ScheduleOnNextTick;
        private static Func<bool> s_isEditorWorking = EditorIsWorking;
        private static Func<DateTime> s_utcNow = () => DateTime.UtcNow;

        private static List<JObject> s_jobs;          // hydrated from SessionState once per domain
        private static DateTime s_lastFrameUtc;       // Default at load, so the first gap reads as blocked.
        private static DateTime s_lastEvaluateUtc;
        private static bool s_blockedSinceEvaluate;

        static PackageImportJobs()
        {
            AssetDatabase.importPackageCompleted -= OnCompleted;
            AssetDatabase.importPackageCompleted += OnCompleted;
            AssetDatabase.importPackageFailed -= OnFailed;
            AssetDatabase.importPackageFailed += OnFailed;
            // On 6000.7.0a4 this event never fires, since its add accessor mutates a struct copy.
            // A cancelled import then ends as NoCallback after the idle grace.
            AssetDatabase.importPackageCancelled -= OnCancelled;
            AssetDatabase.importPackageCancelled += OnCancelled;
            EditorApplication.update -= OnUpdate;
            EditorApplication.update += OnUpdate;

            // Hydrate at load so a job the previous domain never launched is reconciled at the reload.
            _ = Jobs;
        }

        // Starting

        /// <summary>Record an import and schedule its launch for a later tick.</summary>
        internal static McpToolResult TryStart(string path, bool interactive, out JObject started)
        {
            started = null;
            var active = Jobs.FirstOrDefault(IsActive);
            if (active != null)
            {
                return ToolError.Conflict(
                    $"Import {active["importId"]} ('{active["requested"]}') is still {active["status"]}. "
                    + "Unity imports one package at a time, and its completion events carry only a "
                    + "package name, so a second import in flight would make both results unattributable.",
                    hint: "Poll assetstore_import_status until it is no longer running, then start the next import.");
            }

            var id = Guid.NewGuid().ToString("N").Substring(0, 12);
            var job = new JObject
            {
                ["importId"] = id,
                ["status"] = Starting,
                ["requested"] = Path.GetFileNameWithoutExtension(path),
                ["path"] = path,
                ["interactive"] = interactive,
                ["startedAt"] = Stamp(s_utcNow()),
            };
            Jobs.Insert(0, job);
            if (Jobs.Count > MaxJobs) Jobs.RemoveRange(MaxJobs, Jobs.Count - MaxJobs);
            Save();

            s_schedule(() => Launch(id));

            started = new JObject
            {
                ["status"] = "started",
                ["importId"] = id,
                ["requested"] = job["requested"],
                ["path"] = path,
                ["interactive"] = interactive,
                ["nextStep"] = $"The import runs in the background. Poll assetstore_import_status with "
                             + $"importId '{id}' every few seconds until status is imported, failed, "
                             + "cancelled or no-callback."
                             + (interactive ? " Unity's import dialog needs the user to confirm it." : ""),
            };
            return null;
        }

        private static void Launch(string id)
        {
            var job = Find(id);
            if (job == null || (string)job["status"] != Starting) return;

            // Save first, because a synchronous import raises its completion event inside the call.
            job["status"] = Running;
            job["launchedAt"] = Stamp(s_utcNow());
            Save();

            try
            {
                s_launch((string)job["path"], (bool?)job["interactive"] ?? true);
            }
            catch (Exception ex)
            {
                if ((string)job["status"] == Running)
                {
                    Finish(job, Failed, reported: null);
                    job["error"] = $"{ex.GetType().Name}: {ex.Message}";
                    Save();
                }
                return;
            }

            // Time spent behind a modal is not idleness.
            if ((string)job["status"] == Running && job.Remove(IdleSinceField)) Save();
            s_lastFrameUtc = s_utcNow();
        }

        private static void LaunchWithUnity(string path, bool interactive)
        {
            // ImportPackage is obsolete from 6000.7. Package.Import raises the same events but is missing earlier.
#if UNITY_6000_7_OR_NEWER
            UnityEditor.AssetPackage.Package.Import(path, interactive);
#else
            AssetDatabase.ImportPackage(path, interactive);
#endif
        }

        /// <summary>Run an action on the next EditorApplication.update tick.</summary>
        /// <remarks>delayCall does not fire while the editor is unfocused. A handler added during a tick first runs on the next one.</remarks>
        internal static void ScheduleOnNextTick(Action action)
        {
            EditorApplication.CallbackFunction once = null;
            once = () =>
            {
                EditorApplication.update -= once;
                action();
            };
            EditorApplication.update += once;
        }

        // Unity's reports

        private static void OnCompleted(string name) => Report(Imported, name, null);
        private static void OnFailed(string name, string error) => Report(Failed, name, error);
        private static void OnCancelled(string name) => Report(Cancelled, name, null);

        /// <summary>Attribute one of Unity's import events to a job.</summary>
        /// <remarks>A running job takes the event whatever its name, since Unity's name can differ from the file name.
        /// A NoCallback job takes a late event only under the requested name, since another name is likely the user's own import.</remarks>
        internal static void Report(string status, string reportedName, string error)
        {
            var job = Jobs.FirstOrDefault(j => (string)j["status"] == Running);
            var late = false;
            if (job == null)
            {
                job = Jobs.FirstOrDefault(j => (string)j["status"] == NoCallback
                                           && string.Equals((string)j["requested"], reportedName, StringComparison.Ordinal));
                late = job != null;
            }
            if (job == null) return;   // An import this package did not start.

            Finish(job, status, reportedName);
            if (error != null) job["error"] = error;
            if (late)
            {
                job["lateCallback"] = true;
                job.Remove("note");
            }
            Save();
        }

        private static void Finish(JObject job, string status, string reported)
        {
            job["status"] = status;
            job["finishedAt"] = Stamp(s_utcNow());
            job.Remove(IdleSinceField);
            if (reported != null)
            {
                job["package"] = reported;
                job["nameMismatch"] = !string.Equals(LastSegment(reported), (string)job["requested"], StringComparison.Ordinal);
            }
        }

        /// <summary>Strip the folders Unity may put before a package name.</summary>
        /// <remarks>Unity can report the Asset Store cache path, such as Unity\Asset Store-5.x\Publisher\Category\MyPack.</remarks>
        internal static string LastSegment(string reported)
        {
            if (string.IsNullOrEmpty(reported)) return reported;
            var cut = reported.LastIndexOfAny(new[] { '/', '\\' });
            return cut < 0 ? reported : reported.Substring(cut + 1);
        }

        // Watching a running job

        private static void OnUpdate()
        {
            var now = s_utcNow();
            if (now - s_lastFrameUtc > BlockedGap) s_blockedSinceEvaluate = true;
            s_lastFrameUtc = now;

            if (now - s_lastEvaluateUtc < EvaluateInterval) return;
            s_lastEvaluateUtc = now;

            var blocked = s_blockedSinceEvaluate;
            s_blockedSinceEvaluate = false;
            Evaluate(now, blocked);
        }

        /// <summary>Check the running job once. editorWasBlocked means a frame gap longer than BlockedGap happened since the last check.</summary>
        internal static void Evaluate(DateTime now, bool editorWasBlocked)
        {
            var job = Jobs.FirstOrDefault(j => (string)j["status"] == Running);
            if (job == null) return;

            if (editorWasBlocked || s_isEditorWorking())
            {
                if (job.Remove(IdleSinceField)) Save();   // The editor is busy, so the idle clock restarts.
                return;
            }

            var idleSince = ParseStamp(job[IdleSinceField]);
            if (idleSince == null)
            {
                job[IdleSinceField] = Stamp(now);
                Save();
                return;
            }
            if (now - idleSince.Value < TimeSpan.FromSeconds(IdleGraceSeconds)) return;

            Finish(job, NoCallback, reported: null);
            job["note"] = $"Unity never reported this import finishing, and the editor has been idle "
                        + $"for {IdleGraceSeconds}s, so nothing is still running. Either it finished "
                        + "or it was CANCELLED — Unity 6000.7.0a4 drops its cancel event — so check "
                        + "the Project window for the assets rather than assuming either. Not a "
                        + "timeout: nothing was cut short, and if Unity reports late this still changes.";
            Save();
        }

        /// <summary>Report whether the editor is doing work that could still be this import.</summary>
        /// <remarks>It errs toward busy, since a false idle ends a live import early. Unity has no flag for one package still importing.</remarks>
        private static bool EditorIsWorking()
        {
            try
            {
                if (EditorApplication.isUpdating) return true;     // asset database busy
                if (EditorApplication.isCompiling) return true;    // an imported script recompiling
                return UnityEditor.Progress.GetRunningProgressCount() > 0;
            }
            catch (Exception)
            {
                // Reading editor state must never be the reason an import reports a failure.
                return true;
            }
        }

        // Reading

        /// <summary>Read the caller's view of a job. A null or empty id reads the most recent import.</summary>
        internal static JObject Read(string importId)
        {
            var job = string.IsNullOrWhiteSpace(importId) ? Jobs.FirstOrDefault() : Find(importId.Trim());
            if (job == null) return null;

            var view = (JObject)job.DeepClone();
            view.Remove(IdleSinceField);

            var started = ParseStamp(job["startedAt"]);
            var ended = ParseStamp(job["finishedAt"]) ?? s_utcNow();
            if (started != null) view["elapsedSeconds"] = Math.Max(0, (int)(ended - started.Value).TotalSeconds);

            if (IsActive(job))
                view["nextStep"] = "Still importing — poll again in a few seconds.";
            return view;
        }

        // Persistence

        private static List<JObject> Jobs => s_jobs ??= Hydrate();

        private static bool IsActive(JObject job)
        {
            var s = (string)job["status"];
            return s == Starting || s == Running;
        }

        private static JObject Find(string id) =>
            Jobs.FirstOrDefault(j => string.Equals((string)j["importId"], id, StringComparison.Ordinal));

        /// <summary>Read the session's jobs into a fresh domain.</summary>
        /// <remarks>A job still Starting lost its launch handler with the previous domain, so it is marked failed.</remarks>
        private static List<JObject> Hydrate()
        {
            var jobs = new List<JObject>();
            try
            {
                var raw = SessionState.GetString(s_sessionKey, null);
                if (!string.IsNullOrEmpty(raw))
                    jobs.AddRange(JArray.Parse(raw).OfType<JObject>());
            }
            catch (JsonException)
            {
                // A corrupt record costs the history, never the tool.
            }

            var changed = false;
            foreach (var job in jobs.Where(j => (string)j["status"] == Starting))
            {
                Finish(job, Failed, reported: null);
                job["error"] = "The editor reloaded before this import was launched, so nothing was "
                             + "imported. Call assetstore_import again.";
                changed = true;
            }
            if (changed) Write(jobs);
            return jobs;
        }

        private static void Save() => Write(Jobs);

        private static void Write(List<JObject> jobs) =>
            SessionState.SetString(s_sessionKey, new JArray(jobs).ToString(Formatting.None));

        private static string Stamp(DateTime utc) => utc.ToString("o");

        private static DateTime? ParseStamp(JToken token)
        {
            var s = (string)token;
            if (string.IsNullOrEmpty(s)) return null;
            return DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                ? t.ToUniversalTime()
                : (DateTime?)null;
        }

        // Test seams

        /// <summary>Point the store at a private session key with fake collaborators. RestoreAfterTests reads the real records again.</summary>
        internal static void UseForTests(string sessionKey, Action<string, bool> launch,
            Action<Action> schedule, Func<bool> isEditorWorking, Func<DateTime> utcNow)
        {
            s_sessionKey = sessionKey;
            s_launch = launch;
            s_schedule = schedule;
            s_isEditorWorking = isEditorWorking;
            s_utcNow = utcNow;
            s_jobs = null;
        }

        /// <summary>Drop every static as a domain reload does.</summary>
        /// <remarks>Pending launches die too, so the caller also drops what it captured from the schedule seam.</remarks>
        internal static void SimulateDomainReloadForTests() => s_jobs = null;

        internal static void RestoreAfterTests()
        {
            // Erase only a key a test chose. The default key holds the live session's import history.
            if (s_sessionKey != DefaultSessionKey) SessionState.EraseString(s_sessionKey);
            s_sessionKey = DefaultSessionKey;
            s_launch = LaunchWithUnity;
            s_schedule = ScheduleOnNextTick;
            s_isEditorWorking = EditorIsWorking;
            s_utcNow = () => DateTime.UtcNow;
            s_jobs = null;
        }
    }
}
