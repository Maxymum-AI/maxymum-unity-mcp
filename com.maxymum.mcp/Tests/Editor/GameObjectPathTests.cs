// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A hierarchy path names exactly one object or nothing. Siblings sharing a name get indexed
    /// paths, and a '/' inside a name is escaped.
    /// </summary>
    [TestFixture]
    public class GameObjectPathTests : ToolTestBase
    {
        [Test]
        public void AUniqueNameHasNoIndex()
        {
            var child = Spawn("Solo", _root.transform);
            Assert.AreEqual("__McpToolTestRoot__/Solo", GameObjectPath.ToPath(child));
            Assert.AreSame(child, GameObjectPath.FindByPath("__McpToolTestRoot__/Solo"));
        }

        [Test]
        public void SiblingsSharingANameGetDistinctIndexedPathsThatResolveToEachOfThem()
        {
            var first = Spawn("Enemy", _root.transform);
            Spawn("Other", _root.transform);
            var second = Spawn("Enemy", _root.transform);

            var p1 = GameObjectPath.ToPath(first);
            var p2 = GameObjectPath.ToPath(second);
            Assert.AreEqual("__McpToolTestRoot__/Enemy[0]", p1);
            Assert.AreEqual("__McpToolTestRoot__/Enemy[1]", p2);
            Assert.AreSame(first, GameObjectPath.FindByPath(p1));
            Assert.AreSame(second, GameObjectPath.FindByPath(p2));
        }

        [Test]
        public void ABareNameMatchingTwoSiblingsResolvesToNothingAndSaysWhy()
        {
            Spawn("Enemy", _root.transform);
            Spawn("Enemy", _root.transform);

            Assert.IsNull(GameObjectPath.FindByPath("__McpToolTestRoot__/Enemy"),
                "an ambiguous path must not silently pick the first match");
            var why = GameObjectPath.Explain("__McpToolTestRoot__/Enemy");
            StringAssert.Contains("ambiguous", why);
            StringAssert.Contains("'__McpToolTestRoot__/Enemy[1]'", why);
        }

        [Test]
        public void AnIndexPastTheEndIsExplained()
        {
            Spawn("Enemy", _root.transform);
            Spawn("Enemy", _root.transform);
            Assert.IsNull(GameObjectPath.FindByPath("__McpToolTestRoot__/Enemy[2]"));
            StringAssert.Contains("out of range", GameObjectPath.Explain("__McpToolTestRoot__/Enemy[2]"));
        }

        [Test]
        public void ASlashInsideANameIsEscapedAndRoundTrips()
        {
            var odd = Spawn("Left/Right", _root.transform);
            var grandchild = Spawn("Leaf", odd.transform);

            Assert.AreEqual(@"__McpToolTestRoot__/Left\/Right", GameObjectPath.ToPath(odd));
            Assert.AreSame(odd, GameObjectPath.FindByPath(@"__McpToolTestRoot__/Left\/Right"));
            Assert.AreSame(grandchild, GameObjectPath.FindByPath(@"__McpToolTestRoot__/Left\/Right/Leaf"));
        }

        [Test]
        public void AnUnescapedSlashNameIsNotFoundButTheEscapedSpellingIsSuggested()
        {
            Spawn("Left/Right", _root.transform);
            Assert.IsNull(GameObjectPath.FindByPath("__McpToolTestRoot__/Left/Right"));
            StringAssert.Contains(@"'__McpToolTestRoot__/Left\/Right'", GameObjectPath.Explain("__McpToolTestRoot__/Left/Right"));
        }

        [Test]
        public void BracketsAndBackslashesInANameRoundTrip()
        {
            var a = Spawn("Slot[2]", _root.transform);
            var b = Spawn(@"C:\x", _root.transform);
            var c = Spawn("Slot [A]", _root.transform);
            foreach (var go in new[] { a, b, c })
                Assert.AreSame(go, GameObjectPath.FindByPath(GameObjectPath.ToPath(go)), GameObjectPath.ToPath(go));
            // A bracket that is not "[digits]" at a segment's end is no index, so the unescaped name resolves.
            Assert.AreSame(c, GameObjectPath.FindByPath("__McpToolTestRoot__/Slot [A]"));
        }

        [Test]
        public void FindRelativeReadsTheSameSyntaxBelowARoot()
        {
            var first = Spawn("Muzzle", _root.transform);
            var second = Spawn("Muzzle", _root.transform);
            Assert.AreSame(second.transform, GameObjectPath.FindRelative(_root.transform, "Muzzle[1]", out _));
            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Muzzle", out _), "ambiguous");
            Assert.AreEqual("Muzzle[0]", GameObjectPath.ToPath(first.transform, _root.transform));
            Assert.AreSame(_root.transform, GameObjectPath.FindRelative(_root.transform, "", out _));
        }

        // The prefab tools read child paths through FindRelative. A child the prefab has twice must
        // come back with the reason, in the caller's own relative syntax.
        [Test]
        public void FindRelativeSaysWhyAPathNamesNoOneObjectInTheRelativeSpelling()
        {
            var body = Spawn("Body", _root.transform);
            Spawn("Muzzle", _root.transform);
            Spawn("Muzzle", _root.transform);
            Spawn("Muzzle", body.transform);
            Spawn("Muzzle", body.transform);

            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Muzzle", out var why));
            StringAssert.Contains("ambiguous", why);
            StringAssert.Contains("'Muzzle[1]'", why);
            StringAssert.DoesNotContain("__McpToolTestRoot__", why,
                "the spellings offered must be relative to the root, as the path given was");
            StringAssert.DoesNotContain("scene root", why);

            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Body/Muzzle", out why));
            StringAssert.Contains("'Body/Muzzle[1]'", why);

            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Muzzle[2]", out why));
            StringAssert.Contains("out of range", why);

            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Muzzle\\", out why));
            StringAssert.Contains("not a valid hierarchy path", why);

            Assert.IsNull(GameObjectPath.FindRelative(_root.transform, "Nobody", out why));
            Assert.IsNull(why, "a plain miss has nothing to add to 'not found'");
        }

        [Test]
        public void TheWalkCacheSpellsEveryPathExactlyAsToPathDoes()
        {
            var twin = Spawn("Twin", _root.transform);
            var other = Spawn("Twin", _root.transform);
            Spawn("Left/Right", twin.transform);
            Spawn("Leaf", other.transform);
            Spawn("Leaf", other.transform);
            Spawn("Slot[2]", other.transform);
            // A second root of the fixture root's name, so the root segment carries an index too.
            var rootTwin = new GameObject("__McpToolTestRoot__");
            try
            {
                var all = _root.GetComponentsInChildren<Transform>(true).ToList();
                all.Add(rootTwin.transform);

                var cache = new GameObjectPath.Cache();
                foreach (var t in all)
                    Assert.AreEqual(GameObjectPath.ToPath(t), cache.ToPath(t));
                StringAssert.EndsWith("Twin[1]/Leaf[1]", cache.ToPath(other.transform.GetChild(1)));

                // Leaves first, so each parent is first reached through a child rather than asked for.
                var fresh = new GameObjectPath.Cache();
                for (int i = all.Count - 1; i >= 0; i--)
                    Assert.AreEqual(GameObjectPath.ToPath(all[i]), fresh.ToPath(all[i]));
            }
            finally
            {
                Object.DestroyImmediate(rootTwin);
            }
        }

        // Time the best of three BuildHierarchy runs over size children and size extra roots. Collect first so fixture garbage stays out of the timed runs.
        private double MillisToListAWideHierarchy(int size)
        {
            var wide = Spawn("Wide", _root.transform);
            var extraRoots = new List<GameObject>();
            try
            {
                for (int i = 0; i < size; i++) Spawn("N" + i, wide.transform);
                // Named like the fixture root, so ToolTestBase cleans them up if the test stops before the finally.
                for (int i = 0; i < size; i++) extraRoots.Add(new GameObject("__McpToolTestRoot__"));

                System.GC.Collect();
                var best = double.MaxValue;
                for (int run = 0; run < 3; run++)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    ToolHelpers.BuildHierarchy(wide.transform, new JArray(), currentDepth: 0, maxDepth: 0, new GameObjectPath.Cache());
                    best = System.Math.Min(best, clock.Elapsed.TotalMilliseconds);
                }
                return best;
            }
            finally
            {
                foreach (var go in extraRoots) Object.DestroyImmediate(go);
                Object.DestroyImmediate(wide);
            }
        }

        // Indexed paths read each ancestor's siblings and every loaded root, so a naive walk goes
        // quadratic. Timed as a ratio of two sizes of the same walk, so the machine's speed cancels
        // out.
        [Test]
        public void ListingAWideHierarchyGrowsLinearlyWithItsSiblingsAndRoots()
        {
            var small = MillisToListAWideHierarchy(300);
            var large = MillisToListAWideHierarchy(1200);
            // Reading each list once scales linearly. Rereading both per object scales quadratically.
            Assert.Less(large / small, 8.0,
                $"300 children and roots: {small:F1} ms; 1200 of each: {large:F1} ms");
        }

        // Through the tools

        [Test]
        public void GameObjectFindReturnsDistinctPathsThatOtherToolsAccept()
        {
            var name = "__DupFind_" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var a = Spawn(name, _root.transform);
            var b = Spawn(name, _root.transform);
            b.AddComponent<BoxCollider>();

            var found = ParseJson(GameObjectTools.Find(name: name));
            var paths = ((JArray)found["gameObjects"]).Select(g => g["path"].Value<string>()).ToList();
            Assert.AreEqual(2, paths.Count);
            Assert.AreNotEqual(paths[0], paths[1], "gameobject_find returned identical paths");

            // The second match is the one with the component.
            var second = paths.Single(p => GameObjectPath.FindByPath(p) == b);
            AssertSuccess(ComponentTools.Remove(second, "BoxCollider"));
            Assert.IsNull(b.GetComponent<BoxCollider>());
            Assert.AreSame(a, GameObjectPath.FindByPath(paths.Single(p => p != second)));
        }

        [Test]
        public void AToolGivenAnAmbiguousPathSaysSoInsteadOfActingOnTheFirstMatch()
        {
            Spawn("Twin", _root.transform);
            var withCollider = Spawn("Twin", _root.transform);
            withCollider.AddComponent<BoxCollider>();

            var result = Normalize(ComponentTools.Remove("__McpToolTestRoot__/Twin", "BoxCollider"));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("ambiguous", result.Content[0].Text);
            StringAssert.DoesNotContain("out of range (found 0)", result.Content[0].Text,
                "acting on the first 'Twin' gives a misleading error");
            Assert.IsNotNull(withCollider.GetComponent<BoxCollider>(), "nothing may have been removed");
        }

        [Test]
        public async Task TheBinderReportsAnAmbiguousGameObjectParameterToo()
        {
            Spawn("Twin", _root.transform);
            Spawn("Twin", _root.transform);
            var result = await InvokeAsync(typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.GetInfo)),
                new { gameObjectPath = "__McpToolTestRoot__/Twin" });
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("Twin[1]", result.Content[0].Text);
        }

        [Test]
        public void APlainMissingPathIsStillNotFound()
        {
            AssertError(ComponentTools.Remove("__McpToolTestRoot__/Nobody", "BoxCollider"), "NotFound");
        }
    }
}
