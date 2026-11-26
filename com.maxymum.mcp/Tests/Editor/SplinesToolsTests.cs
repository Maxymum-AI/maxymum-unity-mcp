// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SplinesToolsTests : ToolTestBase
    {
        static bool PackageAvailable() =>
            ToolHelpers.FindType("UnityEngine.Splines.SplineContainer") != null;

        // Call only when the Splines package is installed.
        string CreateContainerForTest(string name)
        {
            var go = Spawn(name, _root.transform);
            var path = PathOf(go);
            AssertSuccess(SplinesTools.CreateContainer(path));
            return path;
        }

        // Without the package

        // Without the package the call returns MissingPackage instead of throwing.
        [Test]
        public void CreateContainer_NoPackage_ReturnsMissingPackage()
        {
            var go = Spawn("SplineHolder", _root.transform);
            var r = Normalize(SplinesTools.CreateContainer(PathOf(go)));
            if (!r.IsError)
            {
                return;
            }
            AssertError(r, "MissingPackage");
        }

        [Test]
        public void GetInfo_NoPackage_ReturnsMissingPackageOrContainerNotFound()
        {
            var go = Spawn("SplineHolder2", _root.transform);
            var r = Normalize(SplinesTools.GetInfo(PathOf(go)));
            Assert.IsTrue(r.IsError, "fresh GameObject has no container (and maybe no package)");
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            // MissingPackage without the package, NotFound without a container.
            Assert.IsTrue(kind == "MissingPackage" || kind == "NotFound",
                "unexpected error kind: " + kind);
        }

        // With the package

        [Test]
        public void CreateContainer_WithPackage_ReportsSplineCount()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var go = Spawn("Container", _root.transform);
            var json = ParseJson(SplinesTools.CreateContainer(PathOf(go)));
            Assert.GreaterOrEqual(json["splineCount"]?.Value<int>() ?? 0, 1,
                "a fresh SplineContainer should have at least one spline");
        }

        [Test]
        public void AddKnot_WithPackage_IncrementsKnotCount()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("AddKnot");

            ParseJson(SplinesTools.AddKnot(path, new Vector3(0, 0, 0)));
            var json = ParseJson(SplinesTools.AddKnot(path, new Vector3(1, 0, 0)));
            Assert.AreEqual(2, json["knotCount"]?.Value<int>(), "two knots added → count 2");
        }

        [Test]
        public void InsertKnot_OutOfRange_ReturnsInvalidArgument()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("InsertOob");
            // An empty spline accepts only index 0.
            AssertError(SplinesTools.InsertKnot(path, 5, new Vector3(0, 0, 0)), "InvalidArgument");
        }

        [Test]
        public void RemoveKnot_OutOfRange_ReturnsInvalidArgument()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("RemoveOob");
            AssertError(SplinesTools.RemoveKnot(path, 0), "InvalidArgument");
        }

        [Test]
        public void RemoveKnot_WithPackage_DecrementsKnotCount()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("Remove");
            ParseJson(SplinesTools.AddKnot(path, new Vector3(0, 0, 0)));
            ParseJson(SplinesTools.AddKnot(path, new Vector3(1, 0, 0)));
            var json = ParseJson(SplinesTools.RemoveKnot(path, 0));
            Assert.AreEqual(1, json["knotCount"]?.Value<int>(), "one removed from two → count 1");
        }

        [Test]
        public void SetTangent_WithPackage_RoundTrips()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("Tangent");
            ParseJson(SplinesTools.AddKnot(path, new Vector3(0, 0, 0)));

            var json = ParseJson(SplinesTools.SetTangent(path, 0,
                tangentIn: new Vector3(-1, 0, 0),
                tangentOut: new Vector3(1, 0, 0)));

            Assert.AreEqual(-1f, json["tangentIn"]?["x"]?.Value<float>() ?? 0f, 0.001f);
            Assert.AreEqual(1f, json["tangentOut"]?["x"]?.Value<float>() ?? 0f, 0.001f);
        }

        [Test]
        public void Evaluate_TooFewKnots_ReturnsConflict()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("EvalEmpty");
            ParseJson(SplinesTools.AddKnot(path, new Vector3(0, 0, 0)));
            // Evaluate needs at least two knots.
            AssertError(SplinesTools.Evaluate(path, 0.5f), "Conflict");
        }

        [Test]
        public void Evaluate_WithPackage_ReturnsPositionTangentUp()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("Eval");
            // Matching tangents along +X give a nearly straight segment.
            ParseJson(SplinesTools.AddKnot(path, new Vector3(0, 0, 0),
                tangentIn: new Vector3(-1, 0, 0), tangentOut: new Vector3(1, 0, 0)));
            ParseJson(SplinesTools.AddKnot(path, new Vector3(10, 0, 0),
                tangentIn: new Vector3(-1, 0, 0), tangentOut: new Vector3(1, 0, 0)));

            var json = ParseJson(SplinesTools.Evaluate(path, 0.5f));
            Assert.IsNotNull(json["position"], "evaluate should report a position");
            Assert.IsNotNull(json["tangent"], "evaluate should report a tangent");
            Assert.IsNotNull(json["up"], "evaluate should report an up vector");
            Assert.AreEqual(5f, json["position"]?["x"]?.Value<float>() ?? -1f, 1.0f,
                "midpoint x should be near 5");
        }

        [Test]
        public void Close_WithPackage_SetsClosedFlag()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("Close");
            var json = ParseJson(SplinesTools.Close(path, true));
            Assert.IsTrue(json["closed"]?.Value<bool>() ?? false, "closed flag should be true");

            var reopened = ParseJson(SplinesTools.Close(path, false));
            Assert.IsFalse(reopened["closed"]?.Value<bool>() ?? true, "closed flag should be false");
        }

        [Test]
        public void GetInfo_WithPackage_ReportsKnots()
        {
            if (!PackageAvailable()) Assert.Ignore("Splines not installed");
            var path = CreateContainerForTest("Info");
            ParseJson(SplinesTools.AddKnot(path, new Vector3(1, 2, 3)));
            ParseJson(SplinesTools.AddKnot(path, new Vector3(4, 5, 6)));

            var json = ParseJson(SplinesTools.GetInfo(path));
            Assert.AreEqual(2, json["knotCount"]?.Value<int>(), "two knots");
            Assert.GreaterOrEqual(json["splineCount"]?.Value<int>() ?? 0, 1);
            var knots = json["knots"] as JArray;
            Assert.IsNotNull(knots);
            Assert.AreEqual(2, knots.Count);
            Assert.AreEqual(1f, knots[0]?["position"]?["x"]?.Value<float>() ?? -1f, 0.001f);
        }
    }
}
