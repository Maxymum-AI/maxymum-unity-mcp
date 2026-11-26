// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class PrefabToolsTests : ToolTestBase
    {
        const string FixtureFolder = "PrefabToolsTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        string PrefabPath() => _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".prefab";
        string PrefabPath(string suffix) => _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + "_" + suffix + ".prefab";

        [Test]
        public void Create_FromSceneObject_PersistsPrefabAsset()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var path = PrefabPath();

            AssertSuccess(PrefabTools.Create(go, path));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        }

        [Test]
        public void Create_ConnectsSceneObjectToPrefab()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var path = PrefabPath();

            AssertSuccess(PrefabTools.Create(go, path));

            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(go),
                "scene object should be connected to the prefab it was created from");
            Assert.AreEqual(path, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go));
        }

        [Test]
        public async Task Create_MissingSourceObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Create)),
                new { gameObjectPath = "nope", path = PrefabPath() });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Create_AlreadyExists_ReturnsConflict()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));

            // A second create fails with Conflict before SaveAsPrefabAsset touches the existing asset.
            var result = PrefabTools.Create(go, path);
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public void Instantiate_PersistedPrefab_AddsToScene()
        {
            var src = Spawn("src", _root.transform);
            src.AddComponent<BoxCollider>();
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var info = ParseJson(PrefabTools.Instantiate(prefab, _root, x: 1, y: 2, z: 3));

            var instance = _root.transform.Find(info["name"].Value<string>())?.gameObject;
            Assert.IsNotNull(instance);
            Assert.AreEqual(new Vector3(1, 2, 3), instance.transform.position);
        }

        [Test]
        public async Task Instantiate_MissingPrefab_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Instantiate)),
                new { prefabPath = "Assets/no_such_prefab.prefab", parentPath = PathOf(_root) });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task Instantiate_MissingParent_ReturnsNotFound()
        {
            var src = Spawn("src", _root.transform);
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Instantiate)),
                new { prefabPath = path, parentPath = "no/such/parent" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetInfo_OnPrefabInstance_ReportsAsInstance()
        {
            var src = Spawn("src", _root.transform);
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var info2 = ParseJson(PrefabTools.Instantiate(prefab, _root));
            var instancePath = info2["path"].Value<string>();
            var instance = GameObject.Find(instancePath) ?? _root.transform.Find(info2["name"].Value<string>())?.gameObject;

            var info = ParseJson(PrefabTools.GetInfo(instance));
            Assert.IsTrue(info["isPartOfPrefabInstance"].Value<bool>());
        }

        [Test]
        public void GetInfo_OnPlainObject_ReportsNotPartOfPrefab()
        {
            var go = Spawn("plain", _root.transform);
            var info = ParseJson(PrefabTools.GetInfo(go));
            Assert.IsFalse(info["isPartOfPrefabInstance"].Value<bool>());
        }

        [Test]
        public async Task GetInfo_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.GetInfo)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void RevertOverrides_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.RevertOverrides(go), "Conflict");
        }

        [Test]
        public void Unpack_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.Unpack(go), "Conflict");
        }

        [Test]
        public async Task Open_MissingPrefab_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Open)),
                new { prefabPath = "Assets/no_such.prefab" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Close_NoPrefabOpen_ReturnsConflict()
        {
            // No prefab editor is open during normal test runs.
            AssertError(PrefabTools.Close(save: false), "Conflict");
        }

        [Test]
        public void ApplyOverrides_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.ApplyOverrides(go), "Conflict");
        }

        // Variants

        [Test]
        public void CreateVariant_FromPrefabInstance_ProducesVariantOfBase()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var basePath = PrefabPath("base");
            var variantPath = PrefabPath("variant");
            AssertSuccess(PrefabTools.Create(go, basePath));

            var info = ParseJson(PrefabTools.CreateVariant(go, variantPath));

            Assert.IsTrue(info["isVariant"].Value<bool>());
            Assert.AreEqual(basePath, info["basePrefabPath"].Value<string>());

            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            Assert.IsNotNull(variant);
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variant));
        }

        [Test]
        public void CreateVariant_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.CreateVariant(go, PrefabPath()), "Conflict");
        }

        [Test]
        public void CreateVariant_PathAlreadyExists_ReturnsConflict()
        {
            var go = Spawn("source", _root.transform);
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));

            // go is now a prefab instance, but the path collides with its own base asset.
            AssertError(PrefabTools.CreateVariant(go, path), "Conflict");
        }

        [Test]
        public void GetInfo_OnVariantAsset_ReportsVariantAndBase()
        {
            var go = Spawn("source", _root.transform);
            var basePath = PrefabPath("base");
            var variantPath = PrefabPath("variant");
            AssertSuccess(PrefabTools.Create(go, basePath));
            AssertSuccess(PrefabTools.CreateVariant(go, variantPath));

            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            var info = ParseJson(PrefabTools.GetInfo(variant));

            Assert.IsTrue(info["isVariant"].Value<bool>());
            Assert.AreEqual("Variant", info["prefabAssetType"].Value<string>());
            Assert.AreEqual(basePath, info["basePrefabPath"].Value<string>());
            Assert.IsTrue(info["isPrefabAsset"].Value<bool>());
        }

        [Test]
        public void GetInfo_OnRegularPrefabInstance_ReportsAssetTypeAndOverrideCounts()
        {
            var go = Spawn("source", _root.transform);
            var collider = go.AddComponent<BoxCollider>();
            AssertSuccess(PrefabTools.Create(go, PrefabPath()));

            var so = new SerializedObject(collider);
            so.FindProperty("m_IsTrigger").boolValue = true;
            so.ApplyModifiedProperties();

            var info = ParseJson(PrefabTools.GetInfo(go));
            Assert.AreEqual("Regular", info["prefabAssetType"].Value<string>());
            Assert.IsFalse(info["isVariant"].Value<bool>());
            Assert.IsNotNull(info["overrideCounts"]);
            Assert.AreEqual(1, info["overrideCounts"]["propertyOverrides"].Value<int>());
            Assert.AreEqual(0, info["overrideCounts"]["addedComponents"].Value<int>());
        }

        // Property overrides

        [Test]
        public void GetOverrides_AfterPropertyChange_ListsOneObjectOverride()
        {
            var go = Spawn("source", _root.transform);
            var collider = go.AddComponent<BoxCollider>();
            AssertSuccess(PrefabTools.Create(go, PrefabPath()));

            var so = new SerializedObject(collider);
            so.FindProperty("m_IsTrigger").boolValue = true;
            so.ApplyModifiedProperties();

            var info = ParseJson(PrefabTools.GetOverrides(go));
            var propertyOverrides = (JArray)info["propertyOverrides"];
            Assert.AreEqual(1, propertyOverrides.Count);
            Assert.AreEqual("BoxCollider", propertyOverrides[0]["type"].Value<string>());
            Assert.AreEqual(PathOf(go), propertyOverrides[0]["objectPath"].Value<string>());
            Assert.IsFalse(info["propertyOverridesTruncated"].Value<bool>());
            Assert.AreEqual(0, ((JArray)info["addedComponents"]).Count);
            Assert.AreEqual(0, ((JArray)info["addedGameObjects"]).Count);
            Assert.AreEqual(0, ((JArray)info["removedComponents"]).Count);
        }

        [Test]
        public void GetOverrides_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.GetOverrides(go), "Conflict");
        }

        [Test]
        public void ApplyPropertyOverride_PropagatesValueToAssetAndClearsOverride()
        {
            var go = Spawn("source", _root.transform);
            var collider = go.AddComponent<BoxCollider>();
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));

            var so = new SerializedObject(collider);
            so.FindProperty("m_IsTrigger").boolValue = true;
            so.ApplyModifiedProperties();

            AssertSuccess(PrefabTools.ApplyPropertyOverride(go, "m_IsTrigger", "BoxCollider"));

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.IsTrue(asset.GetComponent<BoxCollider>().isTrigger,
                "prefab asset should carry the applied value");
            var info = ParseJson(PrefabTools.GetOverrides(go));
            Assert.AreEqual(0, ((JArray)info["propertyOverrides"]).Count,
                "override should be gone after apply");
        }

        [Test]
        public void RevertPropertyOverride_RestoresInstanceToAssetValue()
        {
            var go = Spawn("source", _root.transform);
            var collider = go.AddComponent<BoxCollider>();
            AssertSuccess(PrefabTools.Create(go, PrefabPath()));

            var so = new SerializedObject(collider);
            so.FindProperty("m_IsTrigger").boolValue = true;
            so.ApplyModifiedProperties();
            Assert.IsTrue(collider.isTrigger);

            AssertSuccess(PrefabTools.RevertPropertyOverride(go, "m_IsTrigger", "BoxCollider"));

            Assert.IsFalse(collider.isTrigger, "instance should match the asset value again");
            var info = ParseJson(PrefabTools.GetOverrides(go));
            Assert.AreEqual(0, ((JArray)info["propertyOverrides"]).Count);
        }

        [Test]
        public void ApplyPropertyOverride_NotOverridden_ReturnsConflict()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            AssertSuccess(PrefabTools.Create(go, PrefabPath()));

            AssertError(PrefabTools.ApplyPropertyOverride(go, "m_IsTrigger", "BoxCollider"), "Conflict");
        }

        [Test]
        public void ApplyPropertyOverride_UnknownProperty_ReturnsNotFound()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            AssertSuccess(PrefabTools.Create(go, PrefabPath()));

            AssertError(PrefabTools.ApplyPropertyOverride(go, "m_NoSuchProperty", "BoxCollider"), "NotFound");
        }

        [Test]
        public void ApplyPropertyOverride_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.ApplyPropertyOverride(go, "m_IsTrigger", "BoxCollider"), "Conflict");
        }

        [Test]
        public void RevertPropertyOverride_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);
            AssertError(PrefabTools.RevertPropertyOverride(go, "m_IsTrigger", "BoxCollider"), "Conflict");
        }

        // Dispatcher round trip

        [Test]
        public async Task Create_ViaDispatcher_WithGameObjectPath_PersistsPrefabAsset()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var path = PrefabPath();

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Create)),
                new { gameObjectPath = PathOf(go), path = path });

            AssertSuccess(result);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        }

        [Test]
        public async Task Instantiate_ViaDispatcher_WithPrefabAndParentPath_AddsToScene()
        {
            var src = Spawn("src", _root.transform);
            src.AddComponent<BoxCollider>();
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Instantiate)),
                new { prefabPath = path, parentPath = PathOf(_root), x = 1f, y = 2f, z = 3f });

            var info = ParseJson(result);
            var instance = _root.transform.Find(info["name"].Value<string>())?.gameObject;
            Assert.IsNotNull(instance);
            Assert.AreEqual(new Vector3(1, 2, 3), instance.transform.position);
        }

        [Test]
        public async Task GetInfo_ViaDispatcher_WithGameObjectPath_ReturnsExpectedKeys()
        {
            var go = Spawn("plain", _root.transform);

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.GetInfo)),
                new { gameObjectPath = PathOf(go) });

            var info = ParseJson(result);
            Assert.IsNotNull(info["instanceStatus"]);
            Assert.IsFalse(info["isPartOfPrefabInstance"].Value<bool>());
        }

        [Test]
        public async Task ApplyOverrides_ViaDispatcher_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.ApplyOverrides)),
                new { gameObjectPath = PathOf(go) });

            AssertError(result, "Conflict");
        }

        [Test]
        public async Task RevertOverrides_ViaDispatcher_OnPlainObject_ReturnsConflict()
        {
            var go = Spawn("plain", _root.transform);

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.RevertOverrides)),
                new { gameObjectPath = PathOf(go) });

            AssertError(result, "Conflict");
        }

        [Test]
        public async Task Unpack_ViaDispatcher_OnPrefabInstance_BreaksConnection()
        {
            var src = Spawn("src", _root.transform);
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var info = ParseJson(PrefabTools.Instantiate(prefab, _root));
            var instance = _root.transform.Find(info["name"].Value<string>())?.gameObject;
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(instance));

            var result = await InvokeAsync(
                typeof(PrefabTools).GetMethod(nameof(PrefabTools.Unpack)),
                new { gameObjectPath = PathOf(instance) });

            AssertSuccess(result);
            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(instance));
        }

        [Test]
        public async Task Open_ViaDispatcher_WithPrefabPath_EntersPrefabStage()
        {
            var src = Spawn("src", _root.transform);
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(src, path));

            try
            {
                var result = await InvokeAsync(
                    typeof(PrefabTools).GetMethod(nameof(PrefabTools.Open)),
                    new { prefabPath = path });

                AssertSuccess(result);
                Assert.IsNotNull(PrefabStageUtility.GetCurrentPrefabStage(),
                    "expected a prefab stage to be open after prefab_open");
            }
            finally
            {
                StageUtility.GoToMainStage();
            }
        }

        // prefab_set_properties
        // prefab_set_properties edits a prefab asset in place, since the component tools resolve scene objects only. Every assertion reloads from disk, because persisting is the hard half.

        string MakeColliderPrefab(bool isTrigger = false)
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>().isTrigger = isTrigger;
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));
            return path;
        }

        static BoxCollider ReloadCollider(string path) =>
            AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<BoxCollider>();

        [Test]
        public void SetProperties_PersistsToTheAssetOnDisk()
        {
            var path = MakeColliderPrefab(isTrigger: false);

            AssertSuccess(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }));

            Assert.IsTrue(ReloadCollider(path).isTrigger,
                "the prefab asset itself should carry the new value after a reload");
        }

        [Test]
        public void SetProperties_UnknownProperty_IsSkippedButTheRestStillApplies()
        {
            var path = MakeColliderPrefab(isTrigger: false);

            var result = PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true, ["nope"] = 1 });

            AssertSuccess(result);
            Assert.IsTrue(ReloadCollider(path).isTrigger,
                "one bad name must not discard the good ones");
        }

        [Test]
        public void SetProperties_AllPropertiesUnknown_ErrorsAndLeavesTheAssetAlone()
        {
            var path = MakeColliderPrefab(isTrigger: false);

            AssertError(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["nope"] = 1 }), "InvalidArgument");

            Assert.IsFalse(ReloadCollider(path).isTrigger,
                "a call that applied nothing must not rewrite the asset");
        }

        [Test]
        public void SetProperties_MissingPrefab_ReturnsNotFound()
        {
            AssertError(PrefabTools.SetProperties("Assets/no_such_prefab.prefab", "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }), "NotFound");
        }

        [Test]
        public void SetProperties_NoValues_ReturnsInvalidArgument()
        {
            var path = MakeColliderPrefab();
            AssertError(PrefabTools.SetProperties(path, "BoxCollider", new JObject()), "InvalidArgument");
        }

        [Test]
        public void SetProperties_ComponentMissingFromPrefab_ReturnsNotFound()
        {
            var path = MakeColliderPrefab();
            AssertError(PrefabTools.SetProperties(path, "Rigidbody",
                new JObject { ["m_Mass"] = 2 }), "NotFound");
        }

        [Test]
        public void SetProperties_ChildPath_TargetsTheChildInsideThePrefab()
        {
            var go = Spawn("source", _root.transform);
            go.AddComponent<BoxCollider>();
            var child = Spawn("Body", go.transform);
            child.AddComponent<BoxCollider>().isTrigger = false;
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));

            AssertSuccess(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }, childPath: "Body"));

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.IsTrue(asset.transform.Find("Body").GetComponent<BoxCollider>().isTrigger);
            Assert.IsFalse(asset.GetComponent<BoxCollider>().isTrigger,
                "childPath must not fall back to the prefab root");
        }

        [Test]
        public void SetProperties_MissingChildPath_ReturnsNotFound()
        {
            var path = MakeColliderPrefab();
            AssertError(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }, childPath: "NoSuchChild"), "NotFound");
        }

        // A child the prefab has twice is not missing. The error says the path is ambiguous and
        // shows the Muzzle[1] spelling, so the caller does not hunt for an object it named correctly.
        [Test]
        public void SetProperties_ChildPathSharedBySiblings_SaysSoAndTheIndexedSpellingWorks()
        {
            var go = Spawn("source", _root.transform);
            var body = Spawn("Body", go.transform);
            Spawn("Muzzle", body.transform).AddComponent<BoxCollider>();
            Spawn("Muzzle", body.transform).AddComponent<BoxCollider>();
            var path = PrefabPath();
            AssertSuccess(PrefabTools.Create(go, path));

            var result = Normalize(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }, childPath: "Body/Muzzle"));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("ambiguous", result.Content[0].Text);
            StringAssert.Contains("'Body/Muzzle[1]'", result.Content[0].Text,
                "the indexed spelling must be relative to the prefab root, as childPath is");

            AssertSuccess(PrefabTools.SetProperties(path, "BoxCollider",
                new JObject { ["m_IsTrigger"] = true }, childPath: "Body/Muzzle[1]"));
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform.Find("Body");
            Assert.IsFalse(asset.GetChild(0).GetComponent<BoxCollider>().isTrigger, "the first Muzzle was edited");
            Assert.IsTrue(asset.GetChild(1).GetComponent<BoxCollider>().isTrigger);
        }
    }
}
