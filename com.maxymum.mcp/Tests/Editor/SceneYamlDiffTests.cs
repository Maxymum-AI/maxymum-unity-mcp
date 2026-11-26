// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests the scene YAML differ on hand written YAML in the shape Unity emits, with no scene loaded.</summary>
    [TestFixture]
    public class SceneYamlDiffTests
    {
        const string Header = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

        // A GameObject (class 1) named `name` owning a Transform (class 4) at the given fileIDs.
        static string GameObjectWithTransform(long goId, long transformId, string name, int active = 1)
        {
            return
$@"--- !u!1 &{goId}
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {{fileID: {transformId}}}
  m_Layer: 0
  m_Name: {name}
  m_TagString: Untagged
  m_IsActive: {active}
--- !u!4 &{transformId}
Transform:
  m_ObjectHideFlags: 0
  m_GameObject: {{fileID: {goId}}}
  serializedVersion: 2
  m_LocalPosition: {{x: 0, y: 0, z: 0}}
  m_LocalScale: {{x: 1, y: 1, z: 1}}
  m_Father: {{fileID: 0}}
";
        }

        [Test]
        public void AddedGameObject_IsReported()
        {
            var before = Header + GameObjectWithTransform(100, 101, "Alpha");
            var after = before + GameObjectWithTransform(200, 201, "Beta");

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.AreEqual(1, diff.AddedGameObjects.Count, "expected one added GameObject");
            Assert.AreEqual(200, diff.AddedGameObjects[0].FileId);
            Assert.AreEqual("Beta", diff.AddedGameObjects[0].Name);
            Assert.AreEqual(0, diff.RemovedGameObjects.Count);
            Assert.IsTrue(diff.HasChanges);
        }

        [Test]
        public void RemovedGameObject_IsReported()
        {
            var before = Header + GameObjectWithTransform(100, 101, "Alpha") + GameObjectWithTransform(200, 201, "Beta");
            var after = Header + GameObjectWithTransform(100, 101, "Alpha");

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.AreEqual(1, diff.RemovedGameObjects.Count, "expected one removed GameObject");
            Assert.AreEqual(200, diff.RemovedGameObjects[0].FileId);
            Assert.AreEqual("Beta", diff.RemovedGameObjects[0].Name);
            Assert.AreEqual(0, diff.AddedGameObjects.Count);
        }

        [Test]
        public void RenamedGameObject_IsReported()
        {
            var before = Header + GameObjectWithTransform(100, 101, "Alpha");
            var after = Header + GameObjectWithTransform(100, 101, "AlphaRenamed");

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.AreEqual(1, diff.RenamedGameObjects.Count, "expected one rename");
            Assert.AreEqual(100, diff.RenamedGameObjects[0].FileId);
            Assert.AreEqual("Alpha", diff.RenamedGameObjects[0].From);
            Assert.AreEqual("AlphaRenamed", diff.RenamedGameObjects[0].To);
            Assert.AreEqual(0, diff.AddedGameObjects.Count);
            Assert.AreEqual(0, diff.RemovedGameObjects.Count);
            Assert.IsFalse(diff.ChangedScalars.Any(s => s.Property == "m_Name"),
                "m_Name change should surface only as a rename");
        }

        [Test]
        public void ChangedScalar_IsReported()
        {
            // m_IsActive flips from 1 to 0.
            var before = Header + GameObjectWithTransform(100, 101, "Alpha", active: 1);
            var after = Header + GameObjectWithTransform(100, 101, "Alpha", active: 0);

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.AreEqual(0, diff.RenamedGameObjects.Count);
            var change = diff.ChangedScalars.FirstOrDefault(s => s.Property == "m_IsActive");
            Assert.IsNotNull(change, "expected m_IsActive scalar change. changes: " +
                string.Join(",", diff.ChangedScalars.Select(s => s.Property)));
            Assert.AreEqual("1", change.From);
            Assert.AreEqual("0", change.To);
            Assert.AreEqual("GameObject", change.OwnerType);
            Assert.AreEqual("Alpha", change.OwnerName);
        }

        [Test]
        public void ChangedNestedScalar_UsesDottedPath()
        {
            // A flow value such as {x, y} is one scalar leaf.
            var before = Header + GameObjectWithTransform(100, 101, "Alpha");
            var after = before.Replace("m_LocalPosition: {x: 0, y: 0, z: 0}",
                                       "m_LocalPosition: {x: 0, y: 5, z: 0}");

            var diff = SceneYamlDiff.Diff(before, after);

            var change = diff.ChangedScalars.FirstOrDefault(s => s.Property == "m_LocalPosition");
            Assert.IsNotNull(change, "expected m_LocalPosition change");
            Assert.AreEqual("{x: 0, y: 0, z: 0}", change.From);
            Assert.AreEqual("{x: 0, y: 5, z: 0}", change.To);
            Assert.AreEqual("Transform", change.OwnerType);
        }

        [Test]
        public void RemovedComponent_IsReported()
        {
            // GameObject 100 with a Transform and a Light.
            var withLight =
$@"--- !u!1 &100
GameObject:
  serializedVersion: 6
  m_Component:
  - component: {{fileID: 101}}
  - component: {{fileID: 102}}
  m_Layer: 0
  m_Name: Lit
  m_IsActive: 1
--- !u!4 &101
Transform:
  m_GameObject: {{fileID: 100}}
  m_LocalPosition: {{x: 0, y: 0, z: 0}}
--- !u!108 &102
Light:
  m_GameObject: {{fileID: 100}}
  m_Intensity: 1
";
            // The Light is gone from m_Component and as a document.
            var withoutLight =
$@"--- !u!1 &100
GameObject:
  serializedVersion: 6
  m_Component:
  - component: {{fileID: 101}}
  m_Layer: 0
  m_Name: Lit
  m_IsActive: 1
--- !u!4 &101
Transform:
  m_GameObject: {{fileID: 100}}
  m_LocalPosition: {{x: 0, y: 0, z: 0}}
";
            var before = Header + withLight;
            var after = Header + withoutLight;

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.AreEqual(1, diff.RemovedComponents.Count, "expected one removed component. removed GOs: " +
                diff.RemovedGameObjects.Count);
            var removed = diff.RemovedComponents[0];
            Assert.AreEqual(100, removed.GameObjectFileId);
            Assert.AreEqual("Lit", removed.GameObjectName);
            Assert.AreEqual(102, removed.ComponentFileId);
            Assert.AreEqual("Light", removed.ComponentType);
            Assert.AreEqual(0, diff.AddedComponents.Count);
            Assert.AreEqual(0, diff.RemovedGameObjects.Count);
        }

        [Test]
        public void AddedComponent_IsReported()
        {
            var before =
$@"--- !u!1 &100
GameObject:
  serializedVersion: 6
  m_Component:
  - component: {{fileID: 101}}
  m_Name: Obj
  m_IsActive: 1
--- !u!4 &101
Transform:
  m_GameObject: {{fileID: 100}}
";
            var after =
$@"--- !u!1 &100
GameObject:
  serializedVersion: 6
  m_Component:
  - component: {{fileID: 101}}
  - component: {{fileID: 103}}
  m_Name: Obj
  m_IsActive: 1
--- !u!4 &101
Transform:
  m_GameObject: {{fileID: 100}}
--- !u!114 &103
MonoBehaviour:
  m_GameObject: {{fileID: 100}}
  m_Script: {{fileID: 11500000, guid: abcdef0123456789abcdef0123456789, type: 3}}
  m_Name:
";
            var diff = SceneYamlDiff.Diff(Header + before, Header + after);

            Assert.AreEqual(1, diff.AddedComponents.Count, "expected one added component");
            var added = diff.AddedComponents[0];
            Assert.AreEqual(100, added.GameObjectFileId);
            Assert.AreEqual(103, added.ComponentFileId);
            // Scripted components annotate the type with the script guid.
            StringAssert.StartsWith("MonoBehaviour", added.ComponentType);
            StringAssert.Contains("abcdef0123456789abcdef0123456789", added.ComponentType);
            Assert.AreEqual(0, diff.RemovedComponents.Count);
        }

        [Test]
        public void PrefabInstance_EmitsNote_NotGuesses()
        {
            // A PrefabInstance document with an m_Modifications block. The differ records a note and does not read it.
            var prefabInstance =
$@"--- !u!1001 &500
PrefabInstance:
  m_ObjectHideFlags: 0
  serializedVersion: 3
  m_Modification:
    m_TransformParent: {{fileID: 0}}
    m_Modifications:
    - target: {{fileID: 111, guid: 1111, type: 3}}
      propertyPath: m_Name
      value: Overridden
      objectReference: {{fileID: 0}}
  m_SourcePrefab: {{fileID: 100100000, guid: 2222, type: 3}}
";
            var before = Header + GameObjectWithTransform(100, 101, "Alpha");
            var after = before + prefabInstance;

            var diff = SceneYamlDiff.Diff(before, after);

            Assert.GreaterOrEqual(diff.Notes.Count, 1, "expected a note for the unparsed PrefabInstance");
            StringAssert.Contains("PrefabInstance", diff.Notes[0]);
            Assert.IsFalse(diff.AddedGameObjects.Any(g => g.FileId == 500),
                "PrefabInstance should not be reported as an added GameObject");
            Assert.IsFalse(diff.ChangedScalars.Any(s => s.FileId == 500),
                "PrefabInstance internals should not produce scalar changes");
        }

        [Test]
        public void IdenticalInput_HasNoChanges()
        {
            var text = Header + GameObjectWithTransform(100, 101, "Alpha") + GameObjectWithTransform(200, 201, "Beta");

            var diff = SceneYamlDiff.Diff(text, text);

            Assert.IsFalse(diff.HasChanges, "identical input should report no changes");
            Assert.AreEqual(0, diff.AddedGameObjects.Count);
            Assert.AreEqual(0, diff.RemovedGameObjects.Count);
            Assert.AreEqual(0, diff.RenamedGameObjects.Count);
            Assert.AreEqual(0, diff.ChangedScalars.Count);
            Assert.AreEqual(0, diff.AddedComponents.Count);
            Assert.AreEqual(0, diff.RemovedComponents.Count);
        }
    }
}
