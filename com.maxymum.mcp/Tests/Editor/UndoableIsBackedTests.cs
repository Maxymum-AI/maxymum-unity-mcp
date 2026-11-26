// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A tool that declares Undoable registers an undo step.
    /// Undoable tools can run without asking, so one that cannot be undone changes the scene with no prompt and no way back.
    /// Reading the flag proves nothing, so this reads the source of every Undoable tool.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class UndoableIsBackedTests
    {
        /// <summary>Calls that put a step on Unity's undo stack.</summary>
        /// <remarks>InteractionMode.UserAction is here because it makes PrefabUtility and GameObjectUtility record undo for the caller.</remarks>
        private static readonly string[] UndoRegistrars =
        {
            "Undo.RecordObject", "Undo.RecordObjects", "Undo.AddComponent",
            "Undo.DestroyObjectImmediate", "Undo.RegisterCreatedObjectUndo",
            "Undo.RegisterCompleteObjectUndo", "Undo.RegisterFullObjectHierarchyUndo",
            "Undo.SetTransformParent", "Undo.MoveGameObjectToScene",
            "Undo.IncrementCurrentGroup", "UndoScope.Begin",
            "InteractionMode.UserAction",
        };

        /// <summary>Tools whose undo is registered outside the body this sweep reads, each with the reason the read misses it.</summary>
        private static readonly Dictionary<string, string> s_allowed = new Dictionary<string, string>();

        /// <summary>Calls whose effect undo cannot reach, because it persists to disk, a settings asset or the editor session.</summary>
        /// <remarks>EditorUtility.SetDirty is absent because undoing the change also undoes the dirty mark.</remarks>
        private static readonly string[] BeyondUndo =
        {
            "AssetDatabase.CreateAsset(", "AssetDatabase.DeleteAsset(",
            "AssetDatabase.MoveAsset(", "AssetDatabase.CopyAsset(",
            "AssetDatabase.RenameAsset(", "AssetDatabase.CreateFolder(",
            "AssetDatabase.MoveAssetToTrash(", "AssetDatabase.ImportAsset(",
            // Writes to disk, and with no argument it saves every dirty asset in the project.
            "AssetDatabase.SaveAssets(",
            "AssetImporter.SaveAndReimport(",
            "File.WriteAllText(", "File.WriteAllBytes(", "File.WriteAllLines(",
            "File.AppendAllText(", "File.Delete(", "File.Move(", "File.Copy(",
            "Directory.CreateDirectory(", "Directory.Delete(",
            "EditorPrefs.SetBool(", "EditorPrefs.SetInt(", "EditorPrefs.SetFloat(",
            "EditorPrefs.SetString(", "EditorPrefs.DeleteKey(",
            "PlayerPrefs.SetInt(", "PlayerPrefs.SetFloat(", "PlayerPrefs.SetString(",
            "EditorSceneManager.SaveScene(", "EditorSceneManager.OpenScene(",
            "EditorSceneManager.NewScene(", "EditorSceneManager.CloseScene(",
            "EditorApplication.EnterPlaymode(", "EditorApplication.ExitPlaymode(",
            "PlayerSettings.Set", "EditorUserBuildSettings.",
            "QualitySettings.SetQualityLevel(", "Client.Add(", "Client.Remove(",
            "Lightmapping.Bake(", "Lightmapping.Clear(",
        };

        /// <summary>
        /// Undoable tools that reach a <see cref="BeyondUndo"/> entry and are still honestly
        /// undoable, each with the reason the match is spurious.
        /// </summary>
        private static readonly Dictionary<string, string> s_beyondUndoAllowed =
            new Dictionary<string, string>();

        private static IEnumerable<(MethodInfo Method, string Name, McpToolAttribute Attr)> UndoableTools()
        {
            foreach (var t in new MethodRegistry().ScanAll())
            {
                if (!SceneOnlyToolTests.IsThisPackagesTool(t.Method)) continue;
                var attr = t.Method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null || !attr.Undoable) continue;
                yield return (t.Method, t.Name, attr);
            }
        }

        [Test]
        public void EveryUndoableToolActuallyRegistersUndo()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it " +
                "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var unbacked = new List<string>();
            var unreadable = new List<string>();
            var examined = 0;

            foreach (var (method, name, _) in UndoableTools())
            {
                if (s_allowed.ContainsKey(name)) continue;

                var body = SceneOnlyToolTests.MethodBody(root, method);
                if (body == null) { unreadable.Add(name); continue; }
                examined++;

                if (!UndoRegistrars.Any(api => body.Contains(api)))
                    unbacked.Add(name);
            }

            // A tool the sweep cannot read is unchecked, so it fails.
            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: " +
                string.Join(", ", unreadable));

            CollectionAssert.IsEmpty(unbacked,
                "these declare Undoable, which AUTO-APPROVES them so the user is never asked, " +
                "while registering nothing on the undo stack. The user's way back does not " +
                "exist. Either register undo, or drop Undoable so the tool asks first:\n  " +
                string.Join("\n  ", unbacked));

            Assert.Greater(examined, 80,
                "almost no undoable tools were examined — the scan is broken, not the package clean.");
        }

        /// <summary>Drop comment lines, since a comment can name a call the code no longer makes.</summary>
        private static string CodeOnly(string body) =>
            string.Join("\n", body.Split('\n')
                .Where(l => { var t = l.TrimStart(); return !t.StartsWith("//") && !t.StartsWith("*"); }));

        /// <summary>
        /// Undoable means the server may run the tool without asking, so nothing it does may sit beyond undo.
        /// The other undo checks see only the scene, so a tool that also writes an asset, file or setting passes them.
        /// </summary>
        [Test]
        public void NoUndoableToolHasAnEffectUndoCannotReach()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it " +
                "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var offenders = new List<string>();
            var unreadable = new List<string>();
            var examined = 0;

            foreach (var (method, name, _) in UndoableTools())
            {
                if (s_beyondUndoAllowed.ContainsKey(name)) continue;

                var body = SceneOnlyToolTests.MethodBody(root, method);
                if (body == null) { unreadable.Add(name); continue; }
                examined++;

                var hits = BeyondUndo.Where(api => CodeOnly(body).Contains(api)).ToList();
                if (hits.Count > 0)
                    offenders.Add($"{name} calls {string.Join(" + ", hits)}");
            }

            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: " +
                string.Join(", ", unreadable));

            CollectionAssert.IsEmpty(offenders,
                "these are Undoable, so the server runs them WITHOUT ASKING, while doing " +
                "something one Ctrl+Z does not take back. Either drop Undoable (the user gets asked " +
                "instead), or add the tool to s_beyondUndoAllowed with the reason the match is " +
                "spurious:\n  " + string.Join("\n  ", offenders));

            Assert.Greater(examined, 50,
                "almost no undoable tools were examined — the scan is broken, not the package clean.");
        }

        [Test]
        public void TheAllowListHasNoStaleEntries()
        {
            var live = new HashSet<string>(UndoableTools().Select(t => t.Name));
            var stale = s_allowed.Keys.Where(k => !live.Contains(k)).ToList();

            CollectionAssert.IsEmpty(stale,
                "these are allow-listed but are not undoable tools any more: " + string.Join(", ", stale));
        }

        /// <summary>Tool assemblies with a behavioural undo fixture. A tool in an unlisted assembly has no fixture.</summary>
        // The cleanup generator cannot rebuild an indexed initializer, so this constant table opts out.
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_behaviourFixtures =
            new Dictionary<string, string>
            {
                ["com.maxymum.mcp.Tools"] = nameof(UndoableBehaviourTests),
                ["com.maxymum.mcp.Tools.UI"] = "UndoableBehaviourUITests",
            };

        [Test]
        public void EveryAssemblyDeclaringAnUndoableToolHasABehaviourFixture()
        {
            // Each fixture filters by assembly name, so a new assembly's first undoable tool appears in no fixture.
            var uncovered = UndoableTools()
                .Select(t => t.Method.DeclaringType?.Assembly.GetName().Name)
                .Where(a => a != null && !s_behaviourFixtures.ContainsKey(a))
                .Distinct()
                .ToList();

            CollectionAssert.IsEmpty(uncovered,
                "these assemblies declare an Undoable tool and have no behavioural undo fixture, " +
                "so nothing proves one Ctrl+Z reverts their tools. Add a fixture modelled on " +
                nameof(UndoableBehaviourTests) + " (its cases come from " +
                "UndoBehaviourHarness.UndoableToolsIn) and list it here: " +
                string.Join(", ", uncovered));
        }
    }
}
