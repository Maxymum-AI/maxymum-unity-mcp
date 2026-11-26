// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A run can leave the play mode tests out by category, and test_count with the same categories
    /// must count the same tests. So the run and the count read a category list the way the test
    /// framework does. A name includes and a "!name" excludes.
    /// </summary>
    [TestFixture]
    public class TestCategoryFilterTests
    {
        [Test]
        public void NoCategories_MatchesEveryTest()
        {
            Assert.IsTrue(TestTools.MatchesCategories(new[] { "EntersPlayMode" }, null));
            Assert.IsTrue(TestTools.MatchesCategories(new string[0], new string[0]));
        }

        [Test]
        public void AnExcludedCategory_DropsOnlyTheTestsCarryingIt()
        {
            var exclude = new[] { "!" + TestCategories.EntersPlayMode };
            Assert.IsFalse(TestTools.MatchesCategories(new[] { TestCategories.EntersPlayMode }, exclude));
            Assert.IsTrue(TestTools.MatchesCategories(new[] { "Uncategorized" }, exclude));
            Assert.IsTrue(TestTools.MatchesCategories(null, exclude));
        }

        [Test]
        public void AnIncludedCategory_KeepsOnlyTheTestsCarryingIt()
        {
            var include = new[] { TestCategories.EntersPlayMode };
            Assert.IsTrue(TestTools.MatchesCategories(new[] { "Other", TestCategories.EntersPlayMode }, include));
            Assert.IsFalse(TestTools.MatchesCategories(new[] { "Other" }, include));
        }

        [Test]
        public void TheRunAndTheCountTakeTheSameCategories()
        {
            foreach (var method in new[] { nameof(TestTools.RunByName), nameof(TestTools.Count), nameof(TestTools.List) })
            {
                var parameters = typeof(TestTools).GetMethod(method).GetParameters();
                Assert.IsTrue(parameters.Any(p => p.Name == "categories" && p.ParameterType == typeof(string[])),
                    $"TestTools.{method} takes no string[] categories, so a run leaving a category out cannot be "
                    + "counted the same way");
            }
        }

        /// <summary>Found by scanning the source, so a new play mode test cannot miss the category.</summary>
        [Test]
        public void EveryTestThatEntersPlayMode_IsInTheEntersPlayModeCategory()
        {
            var testsRoot = Path.Combine(ToolNameReferenceTests.PackageRoot(), "Tests");
            var entering = Directory.GetFiles(testsRoot, "*.cs", SearchOption.AllDirectories)
                .Where(f => File.ReadAllLines(f).Any(l => !l.TrimStart().StartsWith("//") && l.Contains("new EnterPlayMode(")))
                .ToList();
            Assert.GreaterOrEqual(entering.Count, 5, "the sweep found almost no play-mode tests; it is reading the wrong place");

            var untagged = entering
                .Where(f => !File.ReadAllText(f).Contains("[Category(TestCategories.EntersPlayMode)]"))
                .Select(f => Path.GetFileName(f))
                .ToList();
            CollectionAssert.IsEmpty(untagged,
                "these enter play mode without [Category(TestCategories.EntersPlayMode)]:\n" + string.Join("\n", untagged));
        }
    }
}
