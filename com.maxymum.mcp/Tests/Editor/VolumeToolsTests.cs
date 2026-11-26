// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Volume needs SRP core. Under the Built-in pipeline the tools return Unsupported or MissingPackage, which these tests accept.
    [TestFixture]
    public class VolumeToolsTests : ToolTestBase
    {
        const string FixtureFolder = "VolumeToolsTests";
        string _scratch;

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratch = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        static void AssertOkOrNoPipeline(object result)
        {
            var r = Normalize(result);
            if (!r.IsError) { AssertSuccess(r); return; }
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            Assert.IsTrue(kind == "Unsupported" || kind == "MissingPackage" || kind == "Conflict" || kind == "NotFound",
                "unexpected error kind: " + kind);
        }

        [Test]
        public void CreateProfile_SucceedsOrReportsNoPipeline()
        {
            AssertOkOrNoPipeline(VolumeTools.CreateProfile(_scratch + "/" + TestContext.CurrentContext.Test.Name + ".asset"));
        }

        [Test]
        public void ListAvailableOverrides_SucceedsOrReportsNoPipeline()
        {
            AssertOkOrNoPipeline(VolumeTools.ListAvailableOverrides());
        }

        [Test]
        public void AddOverride_MissingProfileOrNoPipeline_Errors()
        {
            var r = Normalize(VolumeTools.AddOverride("Assets/__no_volume_profile__.asset", "Bloom"));
            Assert.IsTrue(r.IsError, "expected an error for a missing profile / absent pipeline");
        }
    }
}
