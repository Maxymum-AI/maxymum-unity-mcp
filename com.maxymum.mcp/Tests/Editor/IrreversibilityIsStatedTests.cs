// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every tool that deletes without Undo says so in its description.
    /// The approval prompt names the tool and its arguments but not what they cost, and the description is the only text a client shows before a click.
    /// Only tools that call a delete API, require approval and are not <c>Undoable</c> are checked. A wider rule would fire on a hundred tools and teach people to paste a phrase.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class IrreversibilityIsStatedTests
    {
        /// <summary>Calls that destroy something on disk with no undo record. File writes are left out because overwriting is the tool's job.</summary>
        private static readonly string[] DeleteApis =
        {
            "AssetDatabase.DeleteAsset(",
            "File.Delete(",
            "Directory.Delete(",
            "EditorPrefs.DeleteKey(",
            "EditorPrefs.DeleteAll(",
            "Provider.Delete(",
            "Provider.Revert(",
        };

        /// <summary>Any one of these in the description passes. A fixed sentence would turn the rule into copy and paste.</summary>
        private static readonly string[] IrreversibilityMarkers =
        {
            "not undoable", "no undo", "cannot be undone", "does not bring it back",
            "irreversible", "permanent", "discard", "is gone", "are gone", "lost",
        };

        [Test]
        public void EveryNonUndoableDeleteToolSaysSo()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it "
                + "asserts nothing until it can — and a skip in a suite this size is a pass.");

            var examined = new List<string>();
            var silent = new List<string>();
            var unreadable = new List<string>();

            foreach (var t in new Unity.Discovery.MethodRegistry().ScanAll())
            {
                if (!SceneOnlyToolTests.IsThisPackagesTool(t.Method)) continue;
                var attr = t.Method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null) continue;

                // Undoable tools need no warning. A deleting tool without approval is AnnotationHonestyTests' failure.
                if (!attr.RequiresApproval || attr.Undoable) continue;

                var body = SceneOnlyToolTests.MethodBody(root, t.Method);
                if (body == null) { unreadable.Add(t.Name); continue; }
                if (!DeleteApis.Any(api => body.Contains(api))) continue;

                examined.Add(t.Name);

                var description = (attr.Description ?? "").ToLowerInvariant();
                if (!IrreversibilityMarkers.Any(m => description.Contains(m)))
                    silent.Add(t.Name);
            }

            // A tool whose source could not be read was not checked, so it must not pass.
            CollectionAssert.IsEmpty(unreadable,
                "could not read the source of these tools, so they were NOT checked: "
                + string.Join(", ", unreadable));

            // An empty scan also passes, so require a floor one below the deleting tool count.
            Assert.GreaterOrEqual(examined.Count, 4,
                "only " + examined.Count + " deleting tools were found (" + string.Join(", ", examined)
                + "). The scan is broken, not the package clean — an empty sweep and a clean sweep "
                + "look identical from here.");

            CollectionAssert.IsEmpty(silent,
                "these tools delete something, require approval, and are NOT Undoable — so one "
                + "Ctrl+Z will not undo them — and their description does not say so. The "
                + "description is the entire warning the user gets. Say what is taken and that it "
                + "does not come back (see versioncontrol_revert for the house phrasing): "
                + string.Join(", ", silent));
        }

        [Test]
        public void TheMarkerListMatchesTheHousePhrasing()
        {
            // versioncontrol_revert is the reference for the marker list. If it stops matching, the list has drifted.
            var revert = new Unity.Discovery.MethodRegistry().ScanAll()
                .FirstOrDefault(t => t.Name == "versioncontrol_revert");

            Assert.IsNotNull(revert, "versioncontrol_revert is gone — re-anchor this check on "
                + "another tool that states its irreversibility, or the marker list stops being "
                + "checked against anything real.");

            var description = (revert.Method.GetCustomAttribute<McpToolAttribute>()?.Description ?? "")
                .ToLowerInvariant();
            Assert.IsTrue(IrreversibilityMarkers.Any(m => description.Contains(m)),
                "the reference tool's own warning no longer matches any marker: " + description);
        }
    }
}
