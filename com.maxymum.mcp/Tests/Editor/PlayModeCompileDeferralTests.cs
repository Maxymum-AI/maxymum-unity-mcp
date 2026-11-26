// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers the answer the compile waits give while Unity holds a compile until Play mode stops.
    /// </summary>
    /// <remarks>
    /// An EditMode test cannot enter that state, so the decision is a pure function tested over every input.
    /// Unity's own enum and default are read back so a renumbering fails, and the wiring points carry source guards.
    /// </remarks>
    [TestFixture]
    public class PlayModeCompileDeferralTests
    {
        [TestCase(true, PlayModeCompileDeferral.RecompileAfterFinishedPlaying, true)]
        [TestCase(true, PlayModeCompileDeferral.RecompileAndContinuePlaying, false)]
        [TestCase(true, PlayModeCompileDeferral.StopPlayingAndRecompile, false)]
        [TestCase(false, PlayModeCompileDeferral.RecompileAfterFinishedPlaying, false)]
        [TestCase(false, PlayModeCompileDeferral.RecompileAndContinuePlaying, false)]
        [TestCase(false, PlayModeCompileDeferral.StopPlayingAndRecompile, false)]
        // An option a later Unity adds is not assumed to hold the compile, which keeps the wait.
        [TestCase(true, 3, false)]
        [TestCase(true, -1, false)]
        public void OnlyPlayModeWithRecompileAfterPlayingHoldsTheCompile(bool isPlaying, int setting, bool expected)
        {
            Assert.AreEqual(expected, PlayModeCompileDeferral.CompileWaitsForPlayModeToEnd(isPlaying, setting));
        }

        [Test]
        public void AMissingPreferenceReadsAsRecompileAndContinue()
        {
            Assert.IsFalse(PlayModeCompileDeferral.CompileWaitsForPlayModeToEnd(true, PlayModeCompileDeferral.DefaultSetting),
                "a project that never set the preference does not hold compiles in Play mode");
        }

        /// <summary>Checks the stored values against Unity's own enum, read back from the editor.</summary>
        [Test]
        public void TheValuesAreUnitysScriptChangesDuringPlayOptions()
        {
            var type = typeof(EditorWindow).Assembly.GetType("UnityEditor.ScriptChangesDuringPlayOptions");
            Assert.IsNotNull(type, "UnityEditor.ScriptChangesDuringPlayOptions is gone; re-read the preference's values");
            Assert.AreEqual(PlayModeCompileDeferral.RecompileAndContinuePlaying,
                Convert.ToInt32(Enum.Parse(type, "RecompileAndContinuePlaying")));
            Assert.AreEqual(PlayModeCompileDeferral.RecompileAfterFinishedPlaying,
                Convert.ToInt32(Enum.Parse(type, "RecompileAfterFinishedPlaying")));
            Assert.AreEqual(PlayModeCompileDeferral.StopPlayingAndRecompile,
                Convert.ToInt32(Enum.Parse(type, "StopPlayingAndRecompile")));
        }

        /// <summary>
        /// Checks the key and the default against Unity's Preferences page, which reads
        /// <c>EditorPrefs.GetInt("ScriptCompilationDuringPlay", 0)</c> in <c>PreferencesProvider.ReadPreferences</c>.
        /// </summary>
        [Test]
        public void UnityReadsTheSameKeyWithTheSameDefault()
        {
            var provider = typeof(EditorWindow).Assembly.GetType("UnityEditor.PreferencesProvider");
            Assert.IsNotNull(provider, "UnityEditor.PreferencesProvider is gone; find where the preference is read now");

            int? defaultPushed = null;
            foreach (var method in provider.GetMethods(BindingFlags.Instance | BindingFlags.Static |
                                                       BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il == null) continue;
                for (int i = 0; i + 5 < il.Length; i++)
                {
                    if (il[i] != 0x72) continue; // ldstr
                    string s;
                    try { s = method.Module.ResolveString(BitConverter.ToInt32(il, i + 1)); }
                    catch { continue; }
                    if (s != PlayModeCompileDeferral.PrefKey) continue;
                    var next = il[i + 5];
                    // ldc.i4.0 to ldc.i4.8 are 0x16 to 0x1E. A SetInt pushes a field instead.
                    if (next >= 0x16 && next <= 0x1E) defaultPushed = next - 0x16;
                }
            }

            Assert.IsNotNull(defaultPushed,
                $"Unity no longer reads EditorPrefs '{PlayModeCompileDeferral.PrefKey}' with a constant default");
            Assert.AreEqual(PlayModeCompileDeferral.DefaultSetting, defaultPushed.Value);
        }

        [Test]
        public void AHeldCompileIsReportedAtOnce_NotAsACompile()
        {
            var result = BatchResult.DeferredUntilPlayModeEnds();
            Assert.IsFalse(result.RecompiledAtAll, "nothing compiled; saying so would claim a clean build");
            Assert.AreEqual(PlayModeCompileDeferral.WrittenNote, result.Note);
            StringAssert.Contains("The file is written", result.Note);
            StringAssert.Contains("when Play mode stops", result.Note);
            StringAssert.Contains("editor_stop", result.Note, "the note names the call that compiles it now");
        }

        [Test]
        public void TheWaitAnswersWithAPlainMessageAndTheNextCallInTheHint()
        {
            var body = JObject.Parse(DebugTools.DeferredCompileError().Content[0].Text);
            Assert.AreEqual("WrongMode", body["kind"].Value<string>());

            var message = body["message"].Value<string>();
            Assert.IsFalse(Regex.IsMatch(message, @"\b[a-z0-9]+(_[a-z0-9]+)+\b"),
                $"the message is for the person and names no tool: '{message}'");
            StringAssert.Contains("Play mode stops", message);

            var hint = body["hint"].Value<string>();
            StringAssert.Contains("editor_stop", hint, "the hint names the call that starts the compile");
            StringAssert.Contains("Script Changes While Playing", hint, "the hint says which setting causes it");
        }

        /// <summary>
        /// Checks that the deferral check comes before the start probe in <c>WaitForBatchCompileAsync</c>. A held
        /// compile reads isCompiling true, which the probe takes as started, and the finish wait then runs to its timeout.
        /// </summary>
        [Test]
        public void TheBatchWaitChecksForAHeldCompileBeforeWaiting()
        {
            var source = TestSourceCache.AllPartsOf(
                Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor", "Unity"), nameof(ToolBatch));
            var method = source.IndexOf("Task<BatchResult> WaitForBatchCompileAsync(", StringComparison.Ordinal);
            Assert.GreaterOrEqual(method, 0, "WaitForBatchCompileAsync not found");
            var check = source.IndexOf("PlayModeCompileDeferral.IsDeferredNow()", method, StringComparison.Ordinal);
            var probe = source.IndexOf("SafeEditorState.IsCompilingOrUnknown()", method, StringComparison.Ordinal);
            Assert.GreaterOrEqual(check, 0, "the batch wait no longer checks for a held compile");
            Assert.Less(check, probe, "the check must run before the start probe reads isCompiling");
        }

        [Test]
        public void TheCompileWaitToolChecksForAHeldCompile()
        {
            var source = TestSourceCache.AllPartsOf(
                Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor", "Tools"), nameof(DebugTools));
            var method = source.IndexOf("Task<object> WaitForCompilation(", StringComparison.Ordinal);
            var check = source.IndexOf("PlayModeCompileDeferral.IsDeferredNow()", method, StringComparison.Ordinal);
            var wait = source.IndexOf("UnityEventBridge.CompilationFinished += handler", method, StringComparison.Ordinal);
            Assert.GreaterOrEqual(check, 0, "debug_wait_for_compilation no longer checks for a held compile");
            Assert.Less(check, wait, "the check must come before the wait starts");
        }

        /// <summary>
        /// Checks that script_evaluate reads <c>AssemblyBuilder.status</c> itself, because Unity's held
        /// compile tick does not and <c>buildFinished</c> arrives only on a read.
        /// </summary>
        [Test]
        public void TheSnippetBuildIsPolledSoItsCallbackArrivesWhileACompileIsHeld()
        {
            var source = TestSourceCache.AllPartsOf(
                Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor", "Tools"), nameof(EvalTools));
            var build = source.IndexOf("builder.Build()", StringComparison.Ordinal);
            Assert.GreaterOrEqual(build, 0, "the snippet build call moved");
            StringAssert.Contains("PollUntilFinished(builder, tcs.Task)", source.Substring(build),
                "nothing reads the builder's status after Build(), so a held compile tick leaves the call waiting");
            StringAssert.Contains("EditorApplication.update += poll", source,
                "the poll must run on update: delayCall does not run while the editor is unfocused");
        }
    }
}
