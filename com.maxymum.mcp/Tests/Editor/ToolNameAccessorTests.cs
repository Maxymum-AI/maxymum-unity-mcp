// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// ToolName.Of names a tool through its method, so a rename cannot leave a stale literal.
    /// MethodRegistry.ScanAll uses the same method, and the first test fails if discovery names tools another way.
    /// A tool can override its derived name, and anything that derives without honouring the override is wrong.
    /// </summary>
    [TestFixture]
    public class ToolNameAccessorTests
    {
        [Test]
        public void EveryDiscoveredTool_RoundTripsThroughTheAccessor()
        {
            var tools = new MethodRegistry().ScanAll();
            Assert.Greater(tools.Count, 100, "Tool discovery returned almost nothing — this would pass vacuously.");

            var mismatches = new List<string>();
            foreach (var tool in tools)
            {
                var type = tool.Method?.DeclaringType;
                if (type == null) continue;

                string resolved;
                try { resolved = ToolName.Of(type, tool.Method.Name); }
                catch (Exception ex) { mismatches.Add($"{type.Name}.{tool.Method.Name}: threw {ex.GetType().Name} — {ex.Message}"); continue; }

                if (!string.Equals(resolved, tool.Name, StringComparison.Ordinal))
                    mismatches.Add($"{type.Name}.{tool.Method.Name}: accessor says '{resolved}', registry publishes '{tool.Name}'");
            }

            CollectionAssert.IsEmpty(mismatches,
                "ToolName.Of disagrees with the registry, which should be impossible: "
                + "MethodRegistry.ScanAll names every tool by calling ToolName.Of. If this fails, "
                + "discovery has grown a second naming path — put it back rather than teaching "
                + "ToolName to match it:\n  " + string.Join("\n  ", mismatches));
        }

        [Test]
        public void AnExplicitlyNamedTool_ReturnsTheExplicitName_NotTheDerivedOne()
        {
            // EvalTools.Evaluate would derive as eval_evaluate but publishes as script_evaluate.
            Assert.AreEqual("script_evaluate", ToolName.Of(typeof(EvalTools), nameof(EvalTools.Evaluate)));
        }

        [Test]
        public void ADerivedTool_ReturnsTheSnakeCaseForm()
        {
            Assert.AreEqual("asset_refresh", ToolName.Of(typeof(AssetTools), nameof(AssetTools.Refresh)));
            Assert.AreEqual(Maxymum.Mcp.McpToolNames.AssetRefresh, ToolName.Of(typeof(AssetTools), nameof(AssetTools.Refresh)),
                "the Runtime const cannot call this (Runtime does not see Editor), so it is pinned against it here");
        }

        [Test]
        public void AMethodThatIsNotATool_ThrowsRatherThanGuessing()
        {
            // A name that only looks derived would hide that the method is not a tool.
            var ex = Assert.Throws<InvalidOperationException>(
                () => ToolName.Of(typeof(ToolNameAccessorTests), nameof(AMethodThatIsNotATool_ThrowsRatherThanGuessing)));
            StringAssert.Contains("not a tool", ex.Message);
        }

        [Test]
        public void AMethodThatDoesNotExist_ThrowsAndSaysSo()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => ToolName.Of(typeof(AssetTools), "NoSuchMethodHere"));
            StringAssert.Contains("does not exist", ex.Message);
        }
    }
}
