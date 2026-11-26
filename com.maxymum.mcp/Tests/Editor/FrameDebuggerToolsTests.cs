// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the Frame Debugger tools, which reach Unity internals by reflection. Capturing needs play mode or focus, so it is not tested.
    /// The tests pin the binding, field formatting, turn taking between calls and restoring the person's debugger, the last three against a fake.
    /// </summary>
    [TestFixture]
    public class FrameDebuggerToolsTests : ToolTestBase
    {
        [Test]
        public void TheInternalsBindInThisEditor()
        {
            // If a Unity version moves these members, every call answers Unsupported, and this test fails.
            Assert.IsTrue(FrameDebuggerTools.CanBind(),
                "FrameDebuggerUtility members did not bind — check the names/signatures for this Unity version");
        }

        sealed class FakeEventData
        {
#pragma warning disable 0414 // read by reflection
            int m_VertexCount = 36;
            int m_InstanceCount = 0;
            string m_RealShaderName = "Universal Render Pipeline/Lit";
            string m_PassLightMode = "";
            bool m_RayTracingIndirectDispatch = false;
            string[] m_Keywords = { "_MAIN_LIGHT_SHADOWS" };
            int[] m_Table = { 1, 2 };
#pragma warning restore 0414
        }

        [Test]
        public void DumpFields_KeepsSetValues_DropsUnsetOnesAndThePrefix()
        {
            var fields = FrameDebuggerTools.DumpFields(new FakeEventData());

            Assert.AreEqual(36, fields["vertexCount"]);
            Assert.AreEqual("Universal Render Pipeline/Lit", fields["realShaderName"]);
            CollectionAssert.AreEqual(new[] { "_MAIN_LIGHT_SHADOWS" }, (string[])fields["keywords"]);
            Assert.IsFalse(fields.ContainsKey("instanceCount"), "a zero count is unset");
            Assert.IsFalse(fields.ContainsKey("passLightMode"), "an empty string is unset");
            Assert.IsFalse(fields.ContainsKey("rayTracingIndirectDispatch"), "false is unset");
            Assert.IsFalse(fields.ContainsKey("table"), "struct/number tables are left out");
            Assert.IsFalse(fields.ContainsKey("m_VertexCount"), "the m_ prefix is dropped");
        }

        /// <summary>
        /// Stands in for FrameDebuggerUtility under the names FrameDebuggerTools binds. Events exist only while the debugger is on, and event data arrives only while stepped to it.
        /// <c>limit</c> counts from 1. Each test that drives it resets it.
        /// </summary>
        [NoAutoStaticsCleanup]
        static class FakeDebugger
        {
            public static bool Enabled;
            public static int Stepped;
            /// <summary>When false, no frame renders and a call waits out its timeout.</summary>
            public static bool Renders;
            /// <summary>When false, event data never arrives and a read waits out its timeout.</summary>
            public static bool Delivers;
            public static readonly List<string> Switches = new List<string>();

            public static void Reset()
            {
                Enabled = false;
                Stepped = 0;
                Renders = true;
                Delivers = true;
                Switches.Clear();
            }

            public static int count => Enabled && Renders ? 5 : 0;
            public static int limit { get => Stepped; set => Stepped = value; }
            public static bool locallySupported => true;
            /// <summary>Stands in for the public <c>UnityEngine.FrameDebugger.enabled</c>.</summary>
            public static bool enabled => Enabled;

            public static void SetEnabled(bool on, int profiler)
            {
                Enabled = on;
                Switches.Add(on ? "on" : "off");
            }

            public static object[] GetFrameEvents() => new object[count];
            public static string GetFrameEventInfoName(int index) => "Draw " + index;
            public static UnityEngine.Object GetFrameEventObject(int index) => null;

            public static bool GetFrameEventData(int index, FakeEventRecord data)
            {
                if (!Enabled || !Delivers || Stepped != index + 1) return false;
                data.m_VertexCount = 100 + index;   // not the index, since DumpFields drops a 0 as unset
                return true;
            }
        }

        sealed class FakeEventRecord
        {
            public int m_VertexCount;
        }

        /// <summary>
        /// Two event reads sent together, which is what a client running read-only tools in
        /// parallel does with "details of events 1 and 3". Interleaved, the second call would step
        /// the debugger before the first reads its data, and whichever finishes first would switch
        /// the debugger off under the other.
        /// </summary>
        [UnityTest]
        public IEnumerator TwoEventReadsSentTogether_EachReadsItsOwnEvent()
        {
            FakeDebugger.Reset();
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var first = FrameDebuggerTools.GetEvent(1, timeoutSeconds: 3);
                var second = FrameDebuggerTools.GetEvent(3, timeoutSeconds: 3);
                // Tick the editor and never call .Result on an unfinished call, since both need the main thread.
                var clock = Stopwatch.StartNew();
                while (!(first.IsCompleted && second.IsCompleted) && clock.Elapsed.TotalSeconds < 30)
                    yield return null;
                Assert.IsTrue(first.IsCompleted && second.IsCompleted, "the calls did not finish within 30s");

                Assert.AreEqual(101, ParseJson(first.Result)["data"]["vertexCount"].Value<int>(),
                    "the first call did not read event 1");
                Assert.AreEqual(103, ParseJson(second.Result)["data"]["vertexCount"].Value<int>(),
                    "the second call did not read event 3");
                AssertEachCallHadTheDebuggerToItself();
            }
        }

        /// <summary>
        /// A listing and an event read sent together. Interleaved, the listing would switch the
        /// debugger off while the read still waits, and the read would report that nothing was
        /// captured.
        /// </summary>
        [UnityTest]
        public IEnumerator AListingAndAnEventReadSentTogether_BothSucceed()
        {
            FakeDebugger.Reset();
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var list = FrameDebuggerTools.ListEvents(timeoutSeconds: 3);
                var read = FrameDebuggerTools.GetEvent(0, timeoutSeconds: 3);
                var clock = Stopwatch.StartNew();
                while (!(list.IsCompleted && read.IsCompleted) && clock.Elapsed.TotalSeconds < 30)
                    yield return null;
                Assert.IsTrue(list.IsCompleted && read.IsCompleted, "the calls did not finish within 30s");

                Assert.AreEqual(5, ParseJson(list.Result)["totalEvents"].Value<int>());
                Assert.AreEqual(100, ParseJson(read.Result)["data"]["vertexCount"].Value<int>(),
                    "the event read lost its capture to the listing");
                AssertEachCallHadTheDebuggerToItself();
            }
        }

        /// <summary>
        /// A person stepping through a frame in Unity's Frame Debugger window asks about one event.
        /// The call must leave their debugger on and the window's selection on their event.
        /// </summary>
        [UnityTest]
        public IEnumerator AnEventRead_LeavesADebuggerThePersonSwitchedOn_OnAndAtTheirEvent()
        {
            FakeDebugger.Reset();
            FakeDebugger.Enabled = true;
            FakeDebugger.Stepped = 4;   // their window shows event 3
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var read = FrameDebuggerTools.GetEvent(1, timeoutSeconds: 3);
                var clock = Stopwatch.StartNew();
                while (!read.IsCompleted && clock.Elapsed.TotalSeconds < 30) yield return null;
                Assert.IsTrue(read.IsCompleted, "the call did not finish within 30s");

                Assert.AreEqual(101, ParseJson(read.Result)["data"]["vertexCount"].Value<int>(),
                    "the call did not read the event it was asked for");
                Assert.IsTrue(FakeDebugger.Enabled, "the call switched off a debugger the person had on");
                Assert.AreEqual(4, FakeDebugger.Stepped, "the window's selection was left on the event the call read");
                CollectionAssert.IsEmpty(FakeDebugger.Switches, "the call switched a debugger that was already on");
            }
        }

        [UnityTest]
        public IEnumerator AListing_LeavesADebuggerThePersonSwitchedOn_On()
        {
            FakeDebugger.Reset();
            FakeDebugger.Enabled = true;
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var list = FrameDebuggerTools.ListEvents(timeoutSeconds: 3);
                var clock = Stopwatch.StartNew();
                while (!list.IsCompleted && clock.Elapsed.TotalSeconds < 30) yield return null;
                Assert.IsTrue(list.IsCompleted, "the call did not finish within 30s");

                Assert.AreEqual(5, ParseJson(list.Result)["totalEvents"].Value<int>());
                Assert.IsTrue(FakeDebugger.Enabled, "the listing switched off a debugger the person had on");
                CollectionAssert.IsEmpty(FakeDebugger.Switches, "the listing switched a debugger that was already on");
            }
        }

        /// <summary>
        /// A reload while a call waits for its frame kills the call before its finally runs, leaving the debugger on and a paused game paused.
        /// The test calls what a reload runs, since it must not reload the domain.
        /// </summary>
        [UnityTest]
        public IEnumerator AReloadDuringTheWait_SwitchesTheDebuggerBackOff()
        {
            FakeDebugger.Reset();
            FakeDebugger.Renders = false;
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var call = FrameDebuggerTools.ListEvents(timeoutSeconds: 1);
                var onDuringTheWait = FakeDebugger.Enabled;
                FrameDebuggerTools.RestoreInterruptedCall();   // beforeAssemblyReload
                var leftOn = FakeDebugger.Enabled;
                FrameDebuggerTools.RestoreInterruptedCall();   // the next domain load
                var switches = new List<string>(FakeDebugger.Switches);

                // A reload would end the call here. This one waits out its timeout and must finish before the next test.
                var clock = Stopwatch.StartNew();
                while (!call.IsCompleted && clock.Elapsed.TotalSeconds < 30) yield return null;

                Assert.IsTrue(onDuringTheWait, "the call was not holding the debugger when the reload came");
                Assert.IsFalse(leftOn, "a reload during the call left the debugger on");
                CollectionAssert.AreEqual(new[] { "on", "off" }, switches,
                    "the second run switched again: the dead call's record was not cleared");
            }
        }

        /// <summary>The same reload during an event read puts back the person's selected event and leaves their debugger on.</summary>
        [UnityTest]
        public IEnumerator AReloadDuringAnEventRead_PutsThePersonsSessionBack()
        {
            FakeDebugger.Reset();
            FakeDebugger.Enabled = true;
            FakeDebugger.Stepped = 4;
            FakeDebugger.Delivers = false;
            using (FrameDebuggerTools.UseInternalsForTests(typeof(FakeDebugger), typeof(FakeEventRecord)))
            {
                var read = FrameDebuggerTools.GetEvent(1, timeoutSeconds: 1);
                var clock = Stopwatch.StartNew();
                while (FakeDebugger.Stepped != 2 && !read.IsCompleted && clock.Elapsed.TotalSeconds < 30)
                    yield return null;
                var steppedToItsEvent = FakeDebugger.Stepped == 2;
                FrameDebuggerTools.RestoreInterruptedCall();   // beforeAssemblyReload
                var stepped = FakeDebugger.Stepped;
                var on = FakeDebugger.Enabled;

                while (!read.IsCompleted && clock.Elapsed.TotalSeconds < 30) yield return null;

                Assert.IsTrue(steppedToItsEvent, "the call never stepped to its event");
                Assert.AreEqual(4, stepped, "the reload left the window's selection on the event the call read");
                Assert.IsTrue(on, "the reload switched off a debugger the person had on");
            }
        }

        /// <summary>
        /// The restore helps only if a reload runs it. Nothing of ours runs when a reload kills the
        /// call, so it has to be subscribed to <c>beforeAssemblyReload</c>, and run again on domain
        /// load for a reload that skipped the event.
        /// </summary>
        [Test]
        public void TheRestoreRunsOnEveryReload()
        {
            var source = TestSourceCache.AllPartsOf(
                System.IO.Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor", "Tools"), nameof(FrameDebuggerTools));
            StringAssert.Contains("AssemblyReloadEvents.beforeAssemblyReload += RestoreInterruptedCall", source,
                "nothing runs the restore when a reload kills a call");
            Assert.IsTrue(typeof(FrameDebuggerTools)
                    .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .Any(m => m.IsDefined(typeof(UnityEditor.InitializeOnLoadMethodAttribute), false)),
                "nothing runs the restore on domain load, for a reload that skipped beforeAssemblyReload");
        }

        static void AssertEachCallHadTheDebuggerToItself()
        {
            CollectionAssert.AreEqual(new[] { "on", "off", "on", "off" }, FakeDebugger.Switches,
                "each call must hold the debugger from switching it on to switching it off");
            Assert.IsFalse(FakeDebugger.Enabled, "the debugger was left on");
        }
    }
}
