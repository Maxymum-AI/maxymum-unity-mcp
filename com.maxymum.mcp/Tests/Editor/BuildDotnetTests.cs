// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// <c>build_dotnet</c> runs <c>dotnet build</c> and caps the errors and warnings it returns, so a
    /// broken project does not answer with thousands.
    /// </summary>
    [TestFixture]
    public class BuildDotnetTests
    {
        [Test]
        public void TheToolIsCalledBuildDotnet_AndCapsItsDiagnostics()
        {
            var method = typeof(BuildTools).GetMethod("Dotnet", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(method, "there is no build_dotnet");
            Assert.AreEqual("build_dotnet", ToolName.Of(typeof(BuildTools), "Dotnet"));
            Assert.IsTrue(method.GetParameters().Any(p => p.Name == "maxDiagnostics"), "the diagnostics are not capped");
        }

        [Test]
        public void TheCapKeepsTheFirstOnes_AndSaysHowManyWereLeftOut()
        {
            var capped = BuildTools.Capped(Enumerable.Range(1, 250).ToList(), 100, out var truncated);
            Assert.AreEqual(100, capped.Count);
            Assert.AreEqual(1, capped[0]);
            Assert.IsTrue(truncated);

            BuildTools.Capped(Enumerable.Range(1, 5).ToList(), 100, out var notTruncated);
            Assert.IsFalse(notTruncated);
        }
    }
}
