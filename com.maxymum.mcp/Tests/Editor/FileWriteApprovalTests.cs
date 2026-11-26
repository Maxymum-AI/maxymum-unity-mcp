// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a tool that creates a file on disk asks first, unless the file is scratch under Temp.
    /// A new file outlives the session and travels in a commit. A Temp capture is gone on restart, so prompting for it trains users to click through.
    /// The sweep keys on approval, so a tool marked Mutates without approval cannot escape it.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class FileWriteApprovalTests
    {
        /// <summary>Calls that create a new file or folder. In place edits such as SetDirty and Undo are left out.</summary>
        private static readonly string[] CreatesAFile =
        {
            "File.WriteAllText(", "File.WriteAllBytes(", "File.WriteAllLines(",
            "File.AppendAllText(", "File.AppendAllLines(",
            "File.Create(", "File.Copy(", "File.Move(",
            "AssetDatabase.CreateAsset(", "AssetDatabase.CopyAsset(",
            "AssetDatabase.CreateFolder(", "Directory.CreateDirectory(",
            "ZipFile.CreateFromDirectory(", "ZipFile.ExtractToDirectory(",
            "new StreamWriter(", "new FileStream(", "File.OpenWrite(",
            "DownloadHandlerFile(", "ScreenCapture.CaptureScreenshot(",
        };

        /// <summary>The scratch reason. An entry must say where the file goes and what stops a caller redirecting it.</summary>
        private const string ScratchOnly =
            "writes only into Temp/MaxymumMcp/Captures. ResolveScratchPath keeps ONLY the file name, " +
            "so '..', an absolute path and a drive letter all collapse into that folder, and the " +
            "extension is forced to .png. Temp/ is wiped on editor " +
            "restart, sits outside Assets/ so Unity never imports it, and is not a location anything " +
            "executes from. The unconstrained write is screenshot_save_to_file, which asks.";

        // The cleanup generator cannot rebuild an indexed initializer, so this constant table opts out.
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_scratchAllowed =
            new Dictionary<string, string>
        {
            ["screenshot_scene_view"] = ScratchOnly,
            ["screenshot_game_view"] = ScratchOnly,
            ["screenshot_camera"] = ScratchOnly,
            ["screenshot_material"] = ScratchOnly,
        };

        private static IEnumerable<(MethodInfo Method, string Name, McpToolAttribute Attr)> Tools()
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
        public void EveryToolThatCreatesAFileOnDiskRequiresApproval()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it " +
                "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var unasked = new List<string>();
            var unreadable = new List<string>();
            var examined = 0;

            foreach (var (method, name, attr) in Tools())
            {
                if (attr.RequiresApproval) continue;
                if (s_scratchAllowed.ContainsKey(name)) continue;

                var body = SceneOnlyToolTests.MethodBody(root, method);
                if (body == null) { unreadable.Add(name); continue; }
                examined++;

                var hits = CreatesAFile.Where(api => body.Contains(api)).ToList();
                if (hits.Count > 0)
                    unasked.Add($"{name} calls {string.Join(" + ", hits)}");
            }

            // A tool whose source cannot be read was not checked, so it fails instead of passing.
            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: " +
                string.Join(", ", unreadable));

            CollectionAssert.IsEmpty(unasked,
                "these put a file on the user's disk without asking. Add RequiresApproval = true — " +
                "or, if the file is scratch under Temp/ and a caller cannot redirect it out, add the " +
                "tool to s_scratchAllowed with the reason that confinement holds:\n  " +
                string.Join("\n  ", unasked));

            Assert.Greater(examined, 150,
                "almost no approval-free tools were examined — the scan is broken, not the package " +
                "clean.");
        }

        [Test]
        public void TheScratchAllowListHasNoStaleEntries()
        {
            var live = new HashSet<string>(Tools().Select(t => t.Name));
            var stale = s_scratchAllowed.Keys.Where(k => !live.Contains(k)).ToList();

            CollectionAssert.IsEmpty(stale,
                "these are allow-listed but are not tools any more: " + string.Join(", ", stale));
        }

        /// <summary>Every allow listed tool must still call the helper that keeps its save path in the scratch folder.</summary>
        [Test]
        public void EveryScratchAllowedToolStillGoesThroughTheConfiningHelper()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable.");

            var byName = Tools().ToDictionary(t => t.Name, t => t.Method);
            foreach (var name in s_scratchAllowed.Keys)
            {
                Assert.IsTrue(byName.ContainsKey(name), name + " is not registered — was it renamed?");
                var body = SceneOnlyToolTests.MethodBody(root, byName[name]);
                Assert.IsNotNull(body, "could not read the source of " + name);
                Assert.IsTrue(body.Contains("SaveToScratch") || body.Contains("ResolveScratchPath"),
                    name + " is allow-listed as writing only to the scratch folder, but no longer " +
                    "goes through the helper that confines it. Either restore that, or make the " +
                    "tool require approval — the allow-list entry is now describing something that " +
                    "is not true.");
            }
        }
    }
}
