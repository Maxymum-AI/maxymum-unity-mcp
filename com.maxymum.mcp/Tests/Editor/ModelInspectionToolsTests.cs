// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ModelInspectionToolsTests : ToolTestBase
    {
        [Test]
        public async Task Stats_MissingModel_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ModelInspectionTools).GetMethod(nameof(ModelInspectionTools.Stats)),
                new { modelPath = "Assets/__no_such_model__.fbx" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task QualityCheck_MissingModel_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ModelInspectionTools).GetMethod(nameof(ModelInspectionTools.QualityCheck)),
                new { modelPath = "Assets/__no_such_model__.fbx" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void ImportSettings_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(ModelInspectionTools.GetImportSettings(""), "InvalidArgument");
        }

        [Test]
        public void ImportSettings_MissingModel_ReturnsNotFound()
        {
            AssertError(
                ModelInspectionTools.GetImportSettings("Assets/__no_such_model__.fbx"),
                "NotFound");
        }
    }
}
