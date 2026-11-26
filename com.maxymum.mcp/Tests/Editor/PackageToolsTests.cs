// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Package Manager calls require EditorApplication.update to pump while we await.
    [TestFixture]
    public class PackageToolsTests
    {
        [Test]
        public async Task List_ReturnsCountAndPackagesArray()
        {
            var result = ToolTestBase.Normalize(await PackageTools.List());
            Assert.IsFalse(result.IsError, result.Content[0].Text);
            var info = JObject.Parse(result.Content[0].Text);
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["packages"]);
            Assert.GreaterOrEqual(((JArray)info["packages"]).Count, 0);
        }

        [Test]
        public async Task GetInfo_UnknownPackage_ReturnsNotFound()
        {
            var result = ToolTestBase.Normalize(await PackageTools.GetInfo("com.definitely-not-a-real-package.xyz"));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("NotFound", body["kind"].Value<string>());
        }

        [Test]
        public async Task ListLocal_ReturnsExpectedShape()
        {
            var result = ToolTestBase.Normalize(await PackageTools.ListLocal());
            Assert.IsFalse(result.IsError, result.Content[0].Text);
            var info = JObject.Parse(result.Content[0].Text);
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["packages"]);
        }

        [Test]
        public void CreateLocal_BadName_ReturnsInvalidArgument()
        {
            // Synchronous, with no Package Manager call.
            var result = ToolTestBase.Normalize(PackageTools.CreateLocal("BadName_With_Caps_NoDot", "Display"));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        [Test]
        public void CreateLocal_MissingDisplayName_ReturnsInvalidArgument()
        {
            var result = ToolTestBase.Normalize(PackageTools.CreateLocal("com.test.valid", ""));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        [Test]
        public async Task Update_MissingPackageName_ReturnsInvalidArgument()
        {
            var result = ToolTestBase.Normalize(await PackageTools.Update(""));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        [Test]
        public async Task Pack_MissingSource_ReturnsInvalidArgument()
        {
            var result = ToolTestBase.Normalize(await PackageTools.Pack("", "Builds/x"));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        // package_add outcomes
        // Client.Add silently succeeds for an installed package, so the tool must tell the cases apart. These are pure, with no UPM call.

        private static Dictionary<string, PackageTools.InstalledPackage> Installed(
            string name, string version, string source = "Registry", bool direct = true) =>
            new Dictionary<string, PackageTools.InstalledPackage>
            {
                [name] = new PackageTools.InstalledPackage(version, source, direct),
            };

        [Test]
        public void Add_AlreadyInstalledExactly_ReportsUnchangedNotAdded()
        {
            var r = PackageTools.DescribeAdd(Installed("com.unity.splines", "2.9.1"),
                                             "com.unity.splines", "2.9.1", "Registry");

            Assert.AreEqual("unchanged", (string)r["outcome"],
                "a package that was already installed was reported as newly added");
            Assert.IsTrue((bool)r["alreadyInstalled"]);
            StringAssert.DoesNotContain("Added", (string)r["message"]);
            Assert.AreEqual("2.9.1", (string)r["version"], "the resolved version is missing");
        }

        [Test]
        public void Add_NotInstalledBefore_ReportsAdded()
        {
            var r = PackageTools.DescribeAdd(Installed("com.unity.other", "1.0.0"),
                                             "com.unity.splines", "2.9.1", "Registry");

            Assert.AreEqual("added", (string)r["outcome"]);
            Assert.IsFalse((bool)r["alreadyInstalled"]);
        }

        [Test]
        public void Add_OtherVersionInstalled_ReportsTheChangeAndThePreviousVersion()
        {
            var r = PackageTools.DescribeAdd(Installed("com.unity.splines", "2.8.0"),
                                             "com.unity.splines", "2.9.1", "Registry");

            Assert.AreEqual("changed", (string)r["outcome"]);
            Assert.IsTrue((bool)r["alreadyInstalled"]);
            Assert.AreEqual("2.8.0", (string)r["previousVersion"],
                "a version change does not say what it changed FROM — the one fact the caller cannot recover");
        }

        [Test]
        public void Add_SameVersionFromAnotherSource_IsAChange()
        {
            var r = PackageTools.DescribeAdd(Installed("com.x.pkg", "1.0.0", source: "Registry"),
                                             "com.x.pkg", "1.0.0", "Git");

            Assert.AreEqual("changed", (string)r["outcome"]);
            Assert.AreEqual("Registry", (string)r["previousSource"]);
        }

        [Test]
        public void Add_OnlyAnIndirectDependencyBefore_ReportsMadeDirect()
        {
            var r = PackageTools.DescribeAdd(Installed("com.unity.mathematics", "1.3.2", direct: false),
                                             "com.unity.mathematics", "1.3.2", "Registry");

            Assert.AreEqual("madeDirect", (string)r["outcome"],
                "promoting an indirect dependency is a real change to the manifest, not a no-op");
        }

        [Test]
        public void Add_WhenThePriorStateCouldNotBeRead_DoesNotClaimAdded()
        {
            var r = PackageTools.DescribeAdd(null, "com.unity.splines", "2.9.1", "Registry");

            Assert.AreEqual("unknown", (string)r["outcome"],
                "with no record of what was installed, 'added' is an unobserved claim");
            Assert.IsNull(r["alreadyInstalled"]);
        }

        /// <summary>The pure tests pass whether or not the tool uses them, so check it snapshots before Client.Add and reports from DescribeAdd.</summary>
        [Test]
        public void Add_SnapshotsBeforeAddingAndReportsFromTheComparison()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");
            var src = TestSourceCache.Text(System.IO.Path.Combine(root, "PackageTools.cs"));

            var start = src.IndexOf("public static async Task<object> Add(", System.StringComparison.Ordinal);
            Assert.Greater(start, 0, "package_add's method is not where this guard looks — re-point it");
            var end = src.IndexOf("internal readonly struct InstalledPackage", start, System.StringComparison.Ordinal);
            Assert.Greater(end, start, "could not find the end of package_add's body");
            var body = src.Substring(start, end - start);

            var snapshot = body.IndexOf("SnapshotInstalledAsync()", System.StringComparison.Ordinal);
            var add = body.IndexOf("Client.Add(", System.StringComparison.Ordinal);
            Assert.Greater(snapshot, 0, "package_add no longer reads the installed packages first");
            Assert.Greater(add, snapshot,
                "the snapshot is taken AFTER Client.Add, so it already contains the package and every "
                + "add reads as 'unchanged'");
            StringAssert.Contains("return DescribeAdd(", body,
                "package_add does not report from the before/after comparison, so it asserts "
                + "'added' without looking");
        }
    }
}
