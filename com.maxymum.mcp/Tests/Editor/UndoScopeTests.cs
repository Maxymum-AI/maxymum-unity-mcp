// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class UndoScopeTests
    {
        [TearDown]
        public void TearDown()
        {
            Undo.ClearAll();
        }

        [Test]
        public void Begin_ExposesNameProperty()
        {
            using var scope = UndoScope.Begin("create-thing");
            Assert.AreEqual("create-thing", scope.Name);
        }

        [Test]
        public void Begin_AdvancesUndoGroupIndex()
        {
            int before = Undo.GetCurrentGroup();
            using (UndoScope.Begin("scope-a"))
            {
                int inside = Undo.GetCurrentGroup();
                Assert.Greater(inside, before, "Begin should increment the current undo group");
            }
        }

        [Test]
        public void Begin_SetsCurrentGroupName()
        {
            using (UndoScope.Begin("named-group"))
            {
                Assert.AreEqual("named-group", Undo.GetCurrentGroupName());
            }
        }

        [Test]
        public void Dispose_CollapsesMultipleOperationsIntoOneUndoStep()
        {
            GameObject go;
            using (var scope = UndoScope.Begin("collapse-test"))
            {
                go = new GameObject("collapse-test-go");
                Undo.RegisterCreatedObjectUndo(go, scope.Name);

                Undo.RecordObject(go.transform, scope.Name);
                go.transform.position = new Vector3(1, 2, 3);
            }

            Undo.PerformUndo();

            // Without the scope, one undo would revert only the position change and leave the object.
            Assert.IsTrue(go == null,
                "A single PerformUndo should roll back both operations registered inside the scope");
        }

        [Test]
        public void Dispose_DoesNotThrowEvenIfNothingWasRegistered()
        {
            Assert.DoesNotThrow(() =>
            {
                using (UndoScope.Begin("empty")) { }
            });
        }
    }
}
