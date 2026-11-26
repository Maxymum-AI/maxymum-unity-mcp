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
    /// <summary>Checks tool bodies against the readOnlyHint and destructiveHint they advertise. A write mislabelled read only runs unasked in every client, so the claim is checked against the source, not the flags.</summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class AnnotationHonestyTests
    {
        /// <summary>Calls that can only be a mutation. Kept narrow, because false positives teach people to suppress the test. Bare DestroyImmediate is left out, since capture tools destroy their own temporary textures.</summary>
        private static readonly string[] MutationApis =
        {
            "Provider.Checkout(", "Provider.Add(", "Provider.Revert(", "Provider.Delete(",
            "Provider.GetLatest(", "Provider.Lock(", "Provider.Submit(",
            "AssetDatabase.DeleteAsset(", "AssetDatabase.MoveAsset(", "AssetDatabase.RenameAsset(",
            "AssetDatabase.CopyAsset(", "AssetDatabase.CreateAsset(",
            "AssetDatabase.CreateFolder(", "AssetDatabase.SaveAssets(",
            "AssetDatabase.SaveAssetIfDirty(", "AssetDatabase.WriteImportSettingsIfDirty(",
            "Undo.RecordObject(", "Undo.AddComponent(", "Undo.DestroyObjectImmediate(",
            "Undo.RegisterCreatedObjectUndo(", "Undo.SetTransformParent(",
            "Undo.RegisterFullObjectHierarchyUndo(",
            "EditorUtility.SetDirty(", "EditorUtility.CopySerialized(",
            "PrefabUtility.SaveAsPrefabAsset", "PrefabUtility.ApplyPrefabInstance(",
            "PrefabUtility.RevertPrefabInstance(", "PrefabUtility.UnpackPrefabInstance",
            "EditorSceneManager.SaveScene(", "EditorSceneManager.MarkSceneDirty(",
            // Clearing the console destroys state with no undo, so it counts as a mutation.
            "LogEntriesBridge.TryClear(", "Debug.ClearDeveloperConsole(", "LogEntries.Clear(",

            // These change editor, project, machine or session state. Only read only tools are checked.
            "EditorPrefs.SetBool(", "EditorPrefs.SetFloat(", "EditorPrefs.SetInt(",
            "EditorPrefs.SetString(", "EditorPrefs.DeleteKey(", "EditorPrefs.DeleteAll(",
            "PlayerPrefs.SetInt(", "PlayerPrefs.SetFloat(", "PlayerPrefs.SetString(",
            "PlayerPrefs.DeleteKey(", "PlayerPrefs.DeleteAll(",
            "EditorApplication.EnterPlaymode(", "EditorApplication.ExitPlaymode(",
            "EditorApplication.Step(", "EditorApplication.ExecuteMenuItem(",
            "EditorSceneManager.SaveOpenScenes(", "EditorSceneManager.MarkAllScenesDirty(",
            "SceneManager.SetActiveScene(", "SceneManager.LoadScene(",
            "CompilationPipeline.RequestScriptCompilation(",
            "Client.Add(", "Client.Remove(", "Client.Embed(",
            "PlayerSettings.SetScriptingDefineSymbols(", "PlayerSettings.SetApplicationIdentifier(",
            "PlayerSettings.SetScriptingBackend(", "PlayerSettings.SetIcons(",
            "EditorUserBuildSettings.SwitchActiveBuildTarget(",
            "BuildPipeline.BuildPlayer(", "BuildPipeline.BuildAssetBundles(",
            "AssetImporter.SaveAndReimport(", "SpriteAtlasUtility.PackAtlases(",
            "AnimationUtility.SetEditorCurve(", "AnimationUtility.SetAnimationEvents(",
            "AnimationUtility.SetAnimationClipSettings(", "AnimationUtility.SetObjectReferenceCurve(",
            "UnityEventTools.RemovePersistentListener(", "UnityEventTools.UnregisterPersistentListener(",
            "ComponentUtility.PasteComponentValues(", "ComponentUtility.PasteComponentAsNew(",
            "GameObjectUtility.SetStaticEditorFlags(",
            "Lightmapping.Bake(", "Lightmapping.BakeAsync(", "Lightmapping.Clear(",
            "StaticOcclusionCulling.Compute(", "StaticOcclusionCulling.GenerateInBackground(",
            "QualitySettings.SetQualityLevel(", "InputSystem.DisableDevice(", "InputSystem.AddDevice(",
            "SkillManager.Install(", "SkillManager.InstallFrom(",
            "GitCheckpointStore.CreateCommit(", "GitCheckpointStore.CreateOrReplaceTag(",
            "GitCheckpointStore.DeleteTag(", "GitCheckpointStore.Restore(", "GitCheckpointStore.Prune(",
            "ZipFile.CreateFromDirectory(", "ZipFile.ExtractToDirectory(",
            "AddressableAssetSettings.CreateGroup(", "AddressableAssetSettings.RemoveGroup(",
            "AddressableAssetSettings.CreateOrMoveEntry(", "AddressableAssetSettings.RemoveAssetEntry(",
            "File.WriteAllText(", "File.WriteAllBytes(", "File.WriteAllLines(",
            "File.AppendAllText(", "File.AppendAllLines(",
            "File.Delete(", "File.Move(", "File.Copy(", "File.Create(",
            "Directory.Delete(", "Directory.Move(", "Directory.CreateDirectory(",
        };

        /// <summary>Calls that remove or overwrite something, which is what destructiveHint covers. Narrower than MutationApis, because it runs against tools already declared mutating. A file write overwrites unless the tool refuses an occupied path, and that refusal goes in s_additiveAllowed.</summary>
        private static readonly string[] DestructiveApis =
        {
            // Removes an asset, a file or a directory.
            "AssetDatabase.DeleteAsset(", "AssetDatabase.MoveAssetToTrash(",
            "AssetDatabase.RemoveObjectFromAsset(",
            "File.Delete(", "Directory.Delete(",

            // Overwrites in place. CreateAsset replaces whatever is at the path unless the tool checks first.
            "AssetDatabase.CreateAsset(", "AssetDatabase.CopyAsset(",
            "File.WriteAllText(", "File.WriteAllBytes(", "File.WriteAllLines(",
            "File.Move(", "File.Copy(", "Directory.Move(",
            "ZipFile.ExtractToDirectory(",

            // Undo can restore it, but removal is still destructive. Bare DestroyImmediate stays out, as in MutationApis.
            "Undo.DestroyObjectImmediate(",

            // Discards work through a revert, an unpack, a restore or a clear.
            "PrefabUtility.RevertPrefabInstance(", "PrefabUtility.RevertPropertyOverride(",
            "PrefabUtility.RevertObjectOverride(", "PrefabUtility.RevertAddedComponent(",
            "PrefabUtility.RevertAddedGameObject(", "PrefabUtility.UnpackPrefabInstance",
            "Provider.Revert(", "Provider.Delete(",
            "GitCheckpointStore.Restore(", "GitCheckpointStore.DeleteTag(",
            "GitCheckpointStore.Prune(",
            "LogEntriesBridge.TryClear(", "Debug.ClearDeveloperConsole(", "LogEntries.Clear(",
            "Lightmapping.Clear(", "Lightmapping.ClearDiskCache(",
            "Lightmapping.ClearLightingDataAsset(", "StaticOcclusionCulling.Clear(",
            "EditorPrefs.DeleteKey(", "EditorPrefs.DeleteAll(",
            "PlayerPrefs.DeleteKey(", "PlayerPrefs.DeleteAll(",
            "Client.Remove(",
            "AddressableAssetSettings.RemoveGroup(", "AddressableAssetSettings.RemoveAssetEntry(",
            "UnityEventTools.RemovePersistentListener(", "UnityEventTools.UnregisterPersistentListener(",

            // Replaces the loaded scene, discarding anything unsaved in it.
            "EditorSceneManager.NewScene(", "EditorSceneManager.OpenScene(",
            "EditorSceneManager.CloseScene(",
        };

        /// <summary>Reason for a creating tool that checks the path first and returns a Conflict. If a tool drops the check, its entry must go.</summary>
        private const string RefusesToClobber =
            "checks the destination BEFORE writing and returns ToolError.Conflict when something " +
            "is already there, so the overwriting call is unreachable for an occupied path. The " +
            "sweep sees the write; it cannot see the guard in front of it.";

        /// <summary>The same refusal, declared through the tool's Precheck method.</summary>
        private const string RefusesToClobberViaPrecheck =
            "declares Precheck = nameof(...), and that precheck does the LoadAssetAtPath test and " +
            "returns ToolError.Conflict. Same refusal as the inline form, one call away — the body " +
            "sweep sees only the write.";

        private const string InputAssetRewrite =
            "the WriteAllText writes back the asset's own JSON (ToJson of the loaded asset, now with " +
            "the new map or action), which is how an .inputactions edit is saved for the importer. A " +
            "name already in use is refused before anything changes, so nothing in the file is dropped.";

        /// <summary>Tools that call a DestructiveApis entry yet stay additive, each with why the match is spurious.</summary>
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_additiveAllowed =
            new Dictionary<string, string>
        {
            // The two mesh creators replace their target, so they stay out and report destructive.
            ["material_create"] = RefusesToClobber,
            ["shader_create"] = RefusesToClobber,
            ["terrain_create"] = RefusesToClobber,
            ["terrain_add_layer"] = RefusesToClobber,
            ["tilemap_create_tile_asset"] = RefusesToClobber,
            ["timeline_create"] = RefusesToClobber,
            ["uitoolkit_create"] = RefusesToClobber,
            ["uitoolkit_create_panel_settings"] = RefusesToClobber,
            ["uitoolkit_add_document"] = RefusesToClobber,
            ["volume_create_profile"] = RefusesToClobber,
            ["localization_add_locale"] = RefusesToClobber,
            ["physics3d_create_material"] = RefusesToClobber,
            ["physics2d_create_material"] = RefusesToClobber,
            ["script_create"] = RefusesToClobber,
            ["script_create_from_template"] = RefusesToClobber,

            ["animation_create_clip"] = RefusesToClobberViaPrecheck,
            ["animation_create_avatar_mask"] = RefusesToClobberViaPrecheck,
            ["scriptableobject_create"] = RefusesToClobberViaPrecheck,
            ["asset_copy"] = RefusesToClobberViaPrecheck,

            ["script_append"] = "the WriteAllText rewrites the file with its EXISTING content plus " +
                "the addition — it requires the file to exist and inserts before the closing brace, " +
                "so nothing that was in it is dropped. A whole-file write is how appending is spelled " +
                "here, not what the tool does.",

            ["input_add_action_map"] = InputAssetRewrite,
            ["input_add_action"] = InputAssetRewrite,

            ["scene_create"] = "NewSceneMode.Additive. The match looks alarming because " +
                "EditorSceneManager.NewScene CAN replace what is loaded — with NewSceneMode.Single, " +
                "which this does not pass. The new scene opens ALONGSIDE the current one, so nothing " +
                "unsaved is discarded. The mode argument is the whole difference and it is why this " +
                "is an allow-list entry rather than a narrower API string.",

            ["cinemachine_create_vcam"] = "the Undo.DestroyObjectImmediate is on the ERROR path and " +
                "destroys the GameObject this call just made, so the project is left as it was " +
                "found — 'Don't leave a half-configured camera behind when reflection misses'. " +
                "Cleanup of your own failure is not destruction of the user's work.",
        };

        private const string CaptureReason =
            "writes only into Temp/MaxymumMcp/Captures — ResolveScratchPath discards every " +
            "directory part, so no caller-supplied path can leave it; not imported, not executed, " +
            "cleared on editor restart. The unconstrained write lives in screenshot_save_to_file, " +
            "which requires approval.";

        private const string GitPatchReason =
            "the File.Delete removes the patch this call had git write a moment before: RunGitPatch " +
            "passes --output=Temp/MaxymumMcp/git/<new guid>.patch, a path no caller supplies or can " +
            "redirect, reads the file back and deletes it in a finally. Nothing in the repository or " +
            "the project is written; the file exists only so the patch keeps its line endings.";

        /// <summary>Tools that call a MutationApis entry yet stay read only, each with why the match is spurious.</summary>
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_allowed = new Dictionary<string, string>
        {
            ["screenshot_scene_view"] = CaptureReason,
            ["screenshot_game_view"] = CaptureReason,
            ["screenshot_camera"] = CaptureReason,
            ["screenshot_material"] = CaptureReason,

            // The sweep cannot see RunGitPatch, since DeclaredBodies skips tuple return types.
            ["git_diff"] = GitPatchReason,
            ["git_show"] = GitPatchReason,

            ["screenshot_filmstrip"] =
                "EditorApplication.Step() advances a PAUSED play session by the requested frame " +
                "interval, which is the tool's entire purpose -- a filmstrip is successive frames, " +
                "so time advancing is what was asked for. Nothing persists: no file, no asset, no " +
                "setting, and stopping play discards it like any other play-mode state. It is the " +
                "only entry here, and it is a judgement about harm rather than a claim that the " +
                "match is spurious -- the call really is there.",
        };

        private static IEnumerable<(MethodInfo Method, string Name, McpToolAttribute Attr)> ThisPackagesTools()
        {
            foreach (var t in new MethodRegistry().ScanAll())
            {
                if (!SceneOnlyToolTests.IsThisPackagesTool(t.Method)) continue;
                var attr = t.Method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null) continue;
                yield return (t.Method, t.Name, attr);
            }
        }

        [Test]
        public void NoToolClaimingReadOnlyActuallyMutates()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it " +
                "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var liars = new List<string>();
            var unreadable = new List<string>();
            var examined = 0;

            foreach (var (method, name, attr) in ThisPackagesTools())
            {
                // Use the function that builds the wire annotation.
                if (!McpToolAnnotations.IsReadOnly(attr.Effect, attr.RequiresApproval)) continue;
                if (s_allowed.ContainsKey(name)) continue;

                var body = SceneOnlyToolTests.MethodBody(root, method);
                if (body == null) { unreadable.Add(name); continue; }
                examined++;

                var hits = MutationApis.Where(api => body.Contains(api)).ToList();
                if (hits.Count > 0)
                    liars.Add($"{name} calls {string.Join(" + ", hits)}");
            }

            // An unreadable tool went unchecked, so it fails.
            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: " +
                string.Join(", ", unreadable));

            CollectionAssert.IsEmpty(liars,
                "these advertise readOnlyHint:true to every external client while calling an API " +
                "that mutates. Add RequiresApproval = true, or add " +
                "the tool to s_allowed WITH the reason the match is spurious:\n  " +
                string.Join("\n  ", liars));

            Assert.Greater(examined, 100,
                "almost no read-only tools were examined — the scan is broken, not the package clean.");
        }

        /// <summary>Catches a tool that claims destructiveHint false while it removes or overwrites. It cannot catch a tool wrongly marked destructive. Undoable does not make a removal additive, so this axis is checked on its own.</summary>
        [Test]
        public void NoToolClaimingNonDestructiveActuallyRemovesOrOverwrites()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it " +
                "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var liars = new List<string>();
            var unreadable = new List<string>();
            var examined = 0;

            foreach (var (method, name, attr) in ThisPackagesTools())
            {
                // The read only sweep covers these. Checking both would report one defect twice.
                if (McpToolAnnotations.IsReadOnly(attr.Effect, attr.RequiresApproval)) continue;
                if (McpToolAnnotations.IsDestructive(attr.Effect, attr.RequiresApproval, attr.Undoable))
                    continue;
                if (s_additiveAllowed.ContainsKey(name)) continue;

                var body = SceneOnlyToolTests.MethodBody(root, method);
                if (body == null) { unreadable.Add(name); continue; }
                examined++;

                var hits = DestructiveApis.Where(api => body.Contains(api)).ToList();
                if (hits.Count > 0)
                    liars.Add($"{name} calls {string.Join(" + ", hits)}");
            }

            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: " +
                string.Join(", ", unreadable));

            CollectionAssert.IsEmpty(liars,
                "these advertise destructiveHint:false to every external client while removing or " +
                "overwriting something. Declare Effect = McpToolEffect.Mutates, or add the tool to " +
                "s_additiveAllowed WITH the reason the match is spurious:\n  " +
                string.Join("\n  ", liars));

            Assert.Greater(examined, 50,
                "almost no additive-claiming tools were examined — the scan is broken, not the " +
                "package clean.");
        }

        /// <summary>Pins two tools that show Undoable and additive are separate questions.</summary>
        [Test]
        public void UndoableAndAdditiveAreNotTheSameAxis()
        {
            var byName = ThisPackagesTools().ToDictionary(t => t.Name, t => t.Attr);

            Assert.IsTrue(byName.ContainsKey("gameobject_destroy"), "gameobject_destroy is gone?");
            Assert.IsTrue(byName.ContainsKey("script_create"), "script_create is gone?");

            var destroy = byName["gameobject_destroy"];
            Assert.IsTrue(destroy.Undoable, "gameobject_destroy should still be Ctrl+Z-reversible.");
            Assert.IsTrue(
                McpToolAnnotations.IsDestructive(destroy.Effect, destroy.RequiresApproval, destroy.Undoable),
                "destroying a GameObject removes something, whether or not Ctrl+Z brings it back.");

            var create = byName["script_create"];
            Assert.IsFalse(create.Undoable, "a file write is not reversible by Ctrl+Z.");
            Assert.IsFalse(
                McpToolAnnotations.IsDestructive(create.Effect, create.RequiresApproval, create.Undoable),
                "creating a script adds a file and overwrites nothing — it must not shout as " +
                "loudly as asset_delete, which is how a user learns to click through both.");
        }

        [Test]
        public void TheAdditiveAllowListHasNoStaleEntries()
        {
            var live = new HashSet<string>(ThisPackagesTools().Select(t => t.Name));
            var stale = s_additiveAllowed.Keys.Where(k => !live.Contains(k)).ToList();

            CollectionAssert.IsEmpty(stale,
                "these are allow-listed but are not tools any more: " + string.Join(", ", stale));
        }

        [Test]
        public void TheAllowListHasNoStaleEntries()
        {
            // A stale entry hides that nobody checked its reason again.
            var live = new HashSet<string>(ThisPackagesTools().Select(t => t.Name));
            var stale = s_allowed.Keys.Where(k => !live.Contains(k)).ToList();

            CollectionAssert.IsEmpty(stale,
                "these are allow-listed but are not tools any more: " + string.Join(", ", stale));
        }

        [Test]
        public void TheVersionControlMutatorsAllRequireApproval()
        {
            // Named in full so a lost approval flag fails here.
            var expected = new[]
            {
                "versioncontrol_checkout", "versioncontrol_add", "versioncontrol_revert",
                "versioncontrol_delete", "versioncontrol_get_latest", "versioncontrol_lock",
                "versioncontrol_submit",
            };

            var byName = ThisPackagesTools().ToDictionary(t => t.Name, t => t.Attr);
            foreach (var name in expected)
            {
                Assert.IsTrue(byName.ContainsKey(name), name + " is not registered — was it renamed?");
                Assert.IsTrue(byName[name].RequiresApproval,
                    name + " must require approval: it mutates version control, and without the " +
                    "flag it advertises itself to external clients as read-only.");
            }
        }

        [Test]
        public void AnUndoableChangeIsNotAdvertisedAsDestructive()
        {
            var undoable = ThisPackagesTools().Where(t => t.Attr.Undoable).ToList();
            Assert.Greater(undoable.Count, 20, "precondition: the package has plenty of undoable tools");

            foreach (var (_, name, attr) in undoable)
                Assert.IsTrue(attr.RequiresApproval,
                    name + " is Undoable but needs no approval — the pair is contradictory, since " +
                    "Undoable exists to soften an approval, not to replace one.");
        }
    }
}
