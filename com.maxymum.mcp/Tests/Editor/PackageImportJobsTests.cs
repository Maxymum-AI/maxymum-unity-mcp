// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a .unitypackage import is a job the caller polls. The client idle timeout resets only on a response or a progress notification, so a held call on a big pack dies.
    /// The store takes its clock, launcher, scheduler and liveness probe as seams and runs against a private SessionState key, so nothing touches the scene or asset database.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class PackageImportJobsTests
    {
        private readonly List<(string path, bool interactive)> _launched = new List<(string, bool)>();
        private readonly List<Action> _scheduled = new List<Action>();
        private DateTime _now;
        private bool _working;
        private Action<string, bool> _launch;

        [SetUp]
        public void SetUp()
        {
            _launched.Clear();
            _scheduled.Clear();
            _now = new DateTime(2026, 9, 23, 12, 0, 0, DateTimeKind.Utc);
            _working = false;
            _launch = (p, i) => _launched.Add((p, i));
            PackageImportJobs.UseForTests(
                "MaxymumMcp_PackageImports_Test_" + Guid.NewGuid().ToString("N"),
                (p, i) => _launch(p, i),
                a => _scheduled.Add(a),
                () => _working,
                () => _now);
        }

        [TearDown]
        public void TearDown() => PackageImportJobs.RestoreAfterTests();

        private JObject Start(string path = "C:/cache/Pub/Cat/Knights.unitypackage", bool interactive = false)
        {
            var refused = PackageImportJobs.TryStart(path, interactive, out var started);
            Assert.IsNull(refused, "start was refused: " + refused?.Content[0].Text);
            return started;
        }

        private void RunScheduled()
        {
            var pending = _scheduled.ToArray();
            _scheduled.Clear();
            foreach (var a in pending) a();
        }

        private static string Status(string id)
        {
            var job = PackageImportJobs.Read(id);
            Assert.IsNotNull(job, $"import {id} is unknown — its record was lost. If a reload came "
                + "before this, the job did not survive it, and a caller polling right after an "
                + "import that compiled scripts would be told its id does not exist.");
            return (string)job["status"];
        }

        // No long running call

        /// <summary>The dispatcher holds a Task returning tool open until it completes, which a client idle timeout kills.</summary>
        [Test]
        public void NeitherImportToolIsALongRunningCall()
        {
            foreach (var name in new[] { nameof(AssetStoreTools.Import), nameof(AssetStoreTools.ImportStatus) })
            {
                var method = typeof(AssetStoreTools).GetMethod(name);
                Assert.IsNotNull(method, name + " is gone — re-point this guard rather than dropping it.");
                Assert.IsFalse(typeof(Task).IsAssignableFrom(method.ReturnType),
                    $"{name} returns a Task, so the dispatcher holds the call open until the import "
                    + "finishes — and a client-side idle timeout (300s in Claude Code) kills it while the "
                    + "import succeeds. It must return a handle and let assetstore_import_status report.");
            }
        }

        /// <summary>Unity raises a modal for an unsigned package even on a non interactive import, so launching inline would hold the response behind it.</summary>
        [Test]
        public void StartReturnsAHandleBeforeTheImportIsLaunched()
        {
            var started = Start();

            Assert.AreEqual("started", (string)started["status"]);
            var id = (string)started["importId"];
            Assert.IsFalse(string.IsNullOrEmpty(id), "no importId, so there is nothing to poll with");
            StringAssert.Contains("assetstore_import_status", (string)started["nextStep"]);
            Assert.AreEqual("Knights", (string)started["requested"]);

            Assert.AreEqual(0, _launched.Count,
                "the import was launched inside the tool call. A modal raised by the launch would then "
                + "block the response.");
            Assert.AreEqual(PackageImportJobs.Starting, Status(id));

            RunScheduled();

            Assert.AreEqual(1, _launched.Count, "the scheduled launch never ran the import");
            Assert.IsFalse(_launched[0].interactive, "interactive was not carried to the launch");
            Assert.AreEqual(PackageImportJobs.Running, Status(id));
        }

        // Unity's reports

        [Test]
        public void ACompletionEventFinishesTheJob()
        {
            var id = (string)Start()["importId"];
            RunScheduled();

            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);

            var job = PackageImportJobs.Read(id);
            Assert.AreEqual(PackageImportJobs.Imported, (string)job["status"]);
            Assert.AreEqual("Knights", (string)job["package"]);
            Assert.AreEqual("Knights", (string)job["requested"]);
            Assert.IsFalse((bool)job["nameMismatch"]);
            Assert.IsNotNull(job["finishedAt"]);
            Assert.IsNull(job["nextStep"], "a finished job still tells the caller to poll again");
        }

        /// <summary>Unity's name for an import can differ from its filename.</summary>
        [Test]
        public void AnEventUnderAnotherNameFinishesTheJobAndSaysSo()
        {
            var id = (string)Start()["importId"];
            RunScheduled();

            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights Pack Pro", null);

            var job = PackageImportJobs.Read(id);
            Assert.AreEqual(PackageImportJobs.Imported, (string)job["status"],
                "an event whose name differs from the filename was dropped — the import finishes and "
                + "the job never does");
            Assert.AreEqual("Knights Pack Pro", (string)job["package"]);
            Assert.AreEqual("Knights", (string)job["requested"]);
            Assert.IsTrue((bool)job["nameMismatch"]);
        }

        /// <summary>
        /// Unity can report a package as its cache path, such as
        /// <c>Unity\Asset Store-5.x\Some Publisher\Some Category\Knights</c>, for a request of
        /// <c>Knights</c>. That is not a name mismatch.
        /// </summary>
        [Test]
        public void AReportedCachePathIsNotANameMismatch()
        {
            var id = (string)Start()["importId"];
            RunScheduled();

            PackageImportJobs.Report(PackageImportJobs.Imported,
                @"Unity\Asset Store-5.x\Some Publisher\Some Category\Knights", null);

            var job = PackageImportJobs.Read(id);
            Assert.IsFalse((bool)job["nameMismatch"], "the requested package, reported by its path, read as a different one");
            Assert.AreEqual(@"Unity\Asset Store-5.x\Some Publisher\Some Category\Knights", (string)job["package"],
                "Unity's report is data and is kept as it came");
            Assert.AreEqual("Knights", PackageImportJobs.LastSegment("a/b/Knights"), "forward slashes too");
        }

        [Test]
        public void FailedAndCancelledAreRecordedWithTheirDetail()
        {
            var failedId = (string)Start()["importId"];
            RunScheduled();
            PackageImportJobs.Report(PackageImportJobs.Failed, "Knights", "disk full");
            Assert.AreEqual(PackageImportJobs.Failed, Status(failedId));
            Assert.AreEqual("disk full", (string)PackageImportJobs.Read(failedId)["error"]);

            var cancelledId = (string)Start()["importId"];
            RunScheduled();
            PackageImportJobs.Report(PackageImportJobs.Cancelled, "Knights", null);
            Assert.AreEqual(PackageImportJobs.Cancelled, Status(cancelledId));
        }

        /// <summary>A small non interactive import can finish inside the launch call.</summary>
        [Test]
        public void AnImportThatCompletesDuringTheLaunchStaysCompleted()
        {
            _launch = (p, i) => PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);
            var id = (string)Start()["importId"];
            RunScheduled();

            Assert.AreEqual(PackageImportJobs.Imported, Status(id),
                "a completion raised inside the launch was overwritten by the launch's own bookkeeping");
        }

        [Test]
        public void ALaunchThatThrowsIsAFailedJobNotAnException()
        {
            _launch = (p, i) => throw new IOException("package is locked");
            var id = (string)Start()["importId"];

            Assert.DoesNotThrow(RunScheduled);

            Assert.AreEqual(PackageImportJobs.Failed, Status(id));
            StringAssert.Contains("package is locked", (string)PackageImportJobs.Read(id)["error"]);
        }

        [Test]
        public void AnEventWithNoJobOfOursIsIgnored()
        {
            // An import the user started has no job of ours to record.
            Assert.DoesNotThrow(() => PackageImportJobs.Report(PackageImportJobs.Imported, "Theirs", null));
            Assert.IsNull(PackageImportJobs.Read(null));
        }

        // A reload during an import

        /// <summary>Importing scripts recompiles and reloads the domain. The job must outlive it and still take the completion.</summary>
        [Test]
        public void AJobSurvivesADomainReloadAndStillCompletes()
        {
            var id = (string)Start()["importId"];
            RunScheduled();

            PackageImportJobs.SimulateDomainReloadForTests();

            Assert.AreEqual(PackageImportJobs.Running, Status(id),
                "the job did not survive a domain reload. Every import containing a script reloads "
                + "the domain, so its id would come back unknown right when the caller polls it.");

            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);
            PackageImportJobs.SimulateDomainReloadForTests();

            Assert.AreEqual(PackageImportJobs.Imported, Status(id),
                "the completion was not persisted — a second reload forgot the outcome");
        }

        /// <summary>
        /// The launch is a <c>delayCall</c>, and a reload before it fires loses it. The record must
        /// say the import never ran rather than read "starting" forever.
        /// </summary>
        [Test]
        public void AJobWhoseLaunchDiedInAReloadIsReportedAsNeverRun()
        {
            var id = (string)Start()["importId"];

            _scheduled.Clear();   // a reload drops pending delayCalls with the domain
            PackageImportJobs.SimulateDomainReloadForTests();

            Assert.AreEqual(PackageImportJobs.Failed, Status(id),
                "a job whose launch died with the domain still reads as pending, and would forever");
            StringAssert.Contains("nothing was imported", (string)PackageImportJobs.Read(id)["error"]);
            Assert.AreEqual(0, _launched.Count);
        }

        // Ending without a callback

        private string RunningJob()
        {
            var id = (string)Start()["importId"];
            RunScheduled();
            return id;
        }

        private void IdleFor(int seconds, bool blocked = false)
        {
            for (var i = 0; i < seconds; i++)
            {
                _now = _now.AddSeconds(1);
                PackageImportJobs.Evaluate(_now, blocked);
            }
        }

        [Test]
        public void AnIdleEditorWithNoCallbackEndsAsNoCallbackAfterTheGrace()
        {
            var id = RunningJob();

            PackageImportJobs.Evaluate(_now, editorWasBlocked: false);    // idle clock starts
            IdleFor(PackageImportJobs.IdleGraceSeconds - 1);
            Assert.AreEqual(PackageImportJobs.Running, Status(id), "gave up before the grace ran out");

            IdleFor(1);
            var job = PackageImportJobs.Read(id);
            Assert.AreEqual(PackageImportJobs.NoCallback, (string)job["status"]);
            StringAssert.Contains("Project window", (string)job["note"]);
            Assert.IsNull(job["_idleSince"], "bookkeeping leaked into the caller's view");
        }

        /// <summary>A human reading a modal must never read as an import that finished in silence. The store tells them apart by the frame gap.</summary>
        [Test]
        public void TimeTheEditorSpentBlockedNeverCountsAsIdle()
        {
            var id = RunningJob();

            PackageImportJobs.Evaluate(_now, editorWasBlocked: false);
            IdleFor(PackageImportJobs.IdleGraceSeconds - 5);

            // A modal held the main thread for 80s, and the first frame after it sees the gap.
            _now = _now.AddSeconds(80);
            PackageImportJobs.Evaluate(_now, editorWasBlocked: true);
            Assert.AreEqual(PackageImportJobs.Running, Status(id),
                "time the editor spent blocked was counted as idle — a dialog left open would end a "
                + "live import as no-callback");

            IdleFor(PackageImportJobs.IdleGraceSeconds - 1);
            Assert.AreEqual(PackageImportJobs.Running, Status(id), "the block did not restart the idle clock");
        }

        [Test]
        public void ABusyEditorNeverGivesUp()
        {
            var id = RunningJob();
            _working = true;

            IdleFor(PackageImportJobs.IdleGraceSeconds * 10);

            Assert.AreEqual(PackageImportJobs.Running, Status(id),
                "a busy editor reached the give-up path. There is no deadline: while the editor is "
                + "doing anything, the import may still be running.");
        }

        /// <summary>After giving up, a late completion counts only under the requested name, since another name is more likely the user's own import.</summary>
        [Test]
        public void ALateCallbackUpgradesNoCallbackOnlyUnderTheRequestedName()
        {
            var id = RunningJob();
            PackageImportJobs.Evaluate(_now, editorWasBlocked: false);
            IdleFor(PackageImportJobs.IdleGraceSeconds);
            Assert.AreEqual(PackageImportJobs.NoCallback, Status(id));

            PackageImportJobs.Report(PackageImportJobs.Imported, "Somebody Else's Pack", null);
            Assert.AreEqual(PackageImportJobs.NoCallback, Status(id),
                "a given-up job claimed an event under another name — likely a different import");

            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);
            var job = PackageImportJobs.Read(id);
            Assert.AreEqual(PackageImportJobs.Imported, (string)job["status"]);
            Assert.IsTrue((bool)job["lateCallback"]);
            Assert.IsNull(job["note"], "the no-callback note survived the upgrade and now contradicts it");
        }

        /// <summary>
        /// Unity 6000.7.0a4 drops every importPackageCancelled subscription, because the event field is a static readonly mutable struct and the add accessor mutates a copy. A cancelled import then ends as no callback.
        /// While a cancel subscription does not land on the running editor, the no callback note must name cancellation. The test is ignored when Unity's internals are not where it looks.
        /// </summary>
        [Test]
        public void WhileUnityDropsCancelEventsTheNoCallbackNoteSaysItMayHaveBeenCancelled()
        {
            var landed = CancelSubscriptionLands();
            if (landed == null)
                Assert.Ignore("AssetDatabase's cancel-event backing field is not where this looks on "
                    + UnityEngine.Application.unityVersion + " — the bug cannot be measured here.");

            var id = RunningJob();
            PackageImportJobs.Evaluate(_now, editorWasBlocked: false);
            IdleFor(PackageImportJobs.IdleGraceSeconds);
            var note = (string)PackageImportJobs.Read(id)["note"];

            if (landed == true)
                Assert.Pass("cancel subscriptions land on " + UnityEngine.Application.unityVersion
                    + "; the note's caveat is harmless here.");

            StringAssert.Contains("CANCELLED", note,
                "Unity is dropping cancel events on this editor, so a cancelled import ends as no-callback "
                + "— and the note no longer says it might have been cancelled. A caller would go looking "
                + "for assets that were never imported.");
        }

        /// <summary>Measure whether a cancel subscription lands. Null means Unity's internals are not where this looks.</summary>
        private static bool? CancelSubscriptionLands()
        {
            const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;

            var field = typeof(UnityEditor.AssetDatabase).GetField("m_importPackageCancelledEvent", Static);
            var inner = field?.FieldType.GetField("m_Delegate", Instance);
            if (inner == null) return null;

            object Read() => inner.GetValue(field.GetValue(null));
            var before = Read();
            UnityEditor.AssetDatabase.ImportPackageCallback probe = _ => { };
            UnityEditor.AssetDatabase.importPackageCancelled += probe;
            try
            {
                var during = Read();
                // Ours is subscribed already, so "landed" means the store changed, not "non-null".
                return !Equals(before, during) || (before == null && during != null);
            }
            finally
            {
                UnityEditor.AssetDatabase.importPackageCancelled -= probe;
            }
        }

        // One at a time, and reading

        [Test]
        public void ASecondImportWhileOneIsActiveIsRefusedWithTheActiveId()
        {
            var first = (string)Start()["importId"];

            var refused = PackageImportJobs.TryStart("C:/cache/Other.unitypackage", false, out var second);

            Assert.IsNotNull(refused, "a second import was started while one was in flight");
            Assert.IsTrue(refused.IsError);
            Assert.IsNull(second);
            StringAssert.Contains(first, refused.Content[0].Text, "the refusal does not name the import to poll");

            RunScheduled();
            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);
            Assert.IsNull(PackageImportJobs.TryStart("C:/cache/Other.unitypackage", false, out _),
                "a finished import still blocks the next one");
        }

        [Test]
        public void ReadWithoutAnIdIsTheMostRecentImport()
        {
            var first = (string)Start()["importId"];
            RunScheduled();
            PackageImportJobs.Report(PackageImportJobs.Imported, "Knights", null);
            var second = (string)Start("C:/cache/Other.unitypackage")["importId"];

            Assert.AreEqual(second, (string)PackageImportJobs.Read(null)["importId"]);
            Assert.AreEqual(first, (string)PackageImportJobs.Read(first)["importId"]);
            Assert.IsNull(PackageImportJobs.Read("no-such-id"));
        }

        [Test]
        public void TheStatusToolReportsNoneAndNotFoundAsDifferentThings()
        {
            var none = ToolTestBase.Normalize(AssetStoreTools.ImportStatus(null));
            Assert.IsFalse(none.IsError, "no import yet is a state, not an error");
            StringAssert.Contains("none", none.Content[0].Text);

            var unknown = ToolTestBase.Normalize(AssetStoreTools.ImportStatus("deadbeef0000"));
            Assert.IsTrue(unknown.IsError, "an unknown id read as success");
            StringAssert.Contains("editor session", unknown.Content[0].Text,
                "the not-found error does not say ids are forgotten on restart — the likely cause");
        }

        // Source guard

        /// <summary>A false busy costs another look, but a false idle ends a live import early. Unity's property reads cannot be made to throw in a test, so this reads the source.</summary>
        [Test]
        public void TheLivenessProbeFailsSafe()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it "
                + "asserts nothing until it can — and a skip in a suite this size is a pass.");
            var path = Path.Combine(root, "PackageImportJobs.cs");
            Assert.IsTrue(File.Exists(path), "PackageImportJobs.cs is not where this guard looks (" + path + ").");
            var src = TestSourceCache.Text(path);

            var at = src.IndexOf("private static bool EditorIsWorking()", StringComparison.Ordinal);
            Assert.Greater(at, 0, "EditorIsWorking is gone — re-point this guard rather than dropping it.");

            var body = src.Substring(at, Math.Min(900, src.Length - at));
            var caught = body.IndexOf("catch (Exception)", StringComparison.Ordinal);
            Assert.Greater(caught, 0, "the probe no longer catches — a throw there would surface as "
                + "a failed import rather than another look.");
            StringAssert.Contains("return true", body.Substring(caught),
                "the probe's catch does not fail SAFE. Returning false on an unreadable editor state "
                + "would treat 'I could not tell' as 'nothing is happening' and end a live import.");
        }
    }
}
