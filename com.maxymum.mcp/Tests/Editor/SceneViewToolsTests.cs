// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // The SceneView tools need an active Scene view and return Conflict without one, so these accept success or that Conflict.
    [TestFixture]
    public class SceneViewToolsTests : ToolTestBase
    {
        static void AssertSuccessOrConflict(object result)
        {
            var r = Normalize(result);
            if (r.IsError) AssertError(r, "Conflict");
            else AssertSuccess(r);
        }

        [Test]
        public void Frame_SucceedsOrConflict()
        {
            var go = Spawn("framed", _root.transform);
            go.AddComponent<MeshRenderer>();
            AssertSuccessOrConflict(SceneViewTools.Frame(go));
        }

        [Test]
        public void LookAt_SucceedsOrConflict()
        {
            AssertSuccessOrConflict(SceneViewTools.LookAt(pivot: new float[] { 0, 0, 0 }, size: 10f));
        }

        [Test]
        public void AlignToCamera_SucceedsOrConflict()
        {
            var cam = Spawn("cam", _root.transform).AddComponent<Camera>();
            AssertSuccessOrConflict(SceneViewTools.AlignToCamera(cam));
        }
    }
}
