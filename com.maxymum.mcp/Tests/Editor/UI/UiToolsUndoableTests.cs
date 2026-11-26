// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>ui_create_text declares Undoable. UndoableBehaviourUITests runs only tools that declare it, so it cannot catch the flag going missing.</summary>
    [TestFixture]
    public class UiToolsUndoableTests
    {
        [Test]
        public void CreateText_IsDiscoveredAndUndoable()
        {
            var tools = new MethodRegistry().ScanAll();
            var tool = tools.FirstOrDefault(t =>
                t.Method.DeclaringType == typeof(UITools) && t.Method.Name == nameof(UITools.CreateText));

            Assert.IsNotNull(tool, "UITools.CreateText must be a discovered tool");
            Assert.IsTrue(tool.Undoable, "UITools.CreateText should be Undoable (scene-revertible).");
        }
    }
}
