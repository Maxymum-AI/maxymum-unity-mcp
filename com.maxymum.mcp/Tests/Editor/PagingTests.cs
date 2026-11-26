// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A list that grows with the project is never cut at a fixed count in silence, and the caller
    /// can always read past a page. Every paged tool takes offset/limit and answers totalCount, returned, offset and truncated.
    /// Calls go through the binder, so a parameter a tool does not take fails here, not at compile.
    /// </summary>
    [TestFixture]
    public class PagingTests : ToolTestBase
    {
        const string Fixture = "Paging";
        string _folder;

        [SetUp]
        public void MakeFolder() => _folder = EnsureScratchFolder(Fixture);

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(Type type, string method, JObject args) =>
            InvokeAsync(type.GetMethod(method, BindingFlags.Public | BindingFlags.Static), args);

        static JObject Paged(McpToolResult result, int total, int returned, int offset)
        {
            AssertSuccess(result);
            var body = ParseJson(result);
            Assert.AreEqual(total, body["totalCount"]?.Value<int>(), "totalCount: " + body);
            Assert.AreEqual(returned, body["returned"]?.Value<int>(), "returned: " + body);
            Assert.AreEqual(offset, body["offset"]?.Value<int>(), "offset: " + body);
            Assert.AreEqual(offset + returned < total, body["truncated"]?.Value<bool>(), "truncated: " + body);
            return body;
        }

        // For a list the test does not control, check it pages and the page matches the request.
        static JObject PagedAtLeast(McpToolResult result, int minimumTotal, int limit, string listKey)
        {
            AssertSuccess(result);
            var body = ParseJson(result);
            var total = body["totalCount"]?.Value<int>() ?? -1;
            Assert.Greater(total, minimumTotal, "totalCount: " + body);
            Assert.AreEqual(limit, (body[listKey] as JArray)?.Count, listKey + ": " + body);
            Assert.AreEqual(true, body["truncated"]?.Value<bool>(), "truncated: " + body);
            return body;
        }

        AnimationClip MakeClip(string name, int curves = 0)
        {
            var clip = new AnimationClip();
            for (int i = 0; i < curves; i++)
                clip.SetCurve("", typeof(Transform), "localPosition." + "xyz"[i % 3], AnimationCurve.Linear(0, 0, 1, i + 1));
            AssetDatabase.CreateAsset(clip, $"{_folder}/{name}.anim");
            return clip;
        }

        // Animation clips and controllers

        [Test]
        public async Task ClipsArePaged()
        {
            MakeClip("A"); MakeClip("B"); MakeClip("C");
            var body = Paged(await Call(typeof(AnimationTools), nameof(AnimationTools.ListClips),
                new JObject { ["folder"] = _folder, ["offset"] = 1, ["limit"] = 1 }), total: 3, returned: 1, offset: 1);
            Assert.AreEqual(1, (body["clips"] as JArray)?.Count);
        }

        [Test]
        public async Task ControllersArePaged()
        {
            AnimatorController.CreateAnimatorControllerAtPath($"{_folder}/A.controller");
            AnimatorController.CreateAnimatorControllerAtPath($"{_folder}/B.controller");
            var body = Paged(await Call(typeof(AnimationTools), nameof(AnimationTools.ListControllers),
                new JObject { ["folder"] = _folder, ["limit"] = 1 }), total: 2, returned: 1, offset: 0);
            Assert.AreEqual(1, (body["controllers"] as JArray)?.Count);
        }

        // Animation curves

        [Test]
        public async Task CurveBindingsArePaged()
        {
            MakeClip("Curves", curves: 3);
            var result = await Call(typeof(AnimationTools), nameof(AnimationTools.GetClipInfo),
                new JObject { ["clipPath"] = $"{_folder}/Curves.anim", ["bindingOffset"] = 1, ["bindingLimit"] = 1 });
            AssertSuccess(result);
            var body = ParseJson(result);
            Assert.AreEqual(1, (body["curveBindings"] as JArray)?.Count, body.ToString());
            Assert.AreEqual(3, body["curveBindingCount"]?.Value<int>(), body.ToString());
            Assert.AreEqual(true, body["curveBindingsTruncated"]?.Value<bool>(), body.ToString());
        }

        // Components

        [Test]
        public async Task ComponentTypesArePaged()
        {
            var body = PagedAtLeast(await Call(typeof(ComponentTools), nameof(ComponentTools.ListAvailable),
                new JObject { ["filter"] = "Collider", ["limit"] = 2 }), minimumTotal: 2, limit: 2, listKey: "types");
            var total = body["totalCount"].Value<int>();
            var last = Paged(await Call(typeof(ComponentTools), nameof(ComponentTools.ListAvailable),
                new JObject { ["filter"] = "Collider", ["offset"] = total - 1, ["limit"] = 2 }), total, returned: 1, offset: total - 1);
            Assert.AreEqual(1, (last["types"] as JArray)?.Count);
        }

        // Reflection

        [Test]
        public async Task TypesWithAnAttributeArePaged()
        {
            PagedAtLeast(await Call(typeof(ReflectionTools), nameof(ReflectionTools.FindTypesWithAttribute),
                new JObject { ["attributeTypeName"] = "Serializable", ["limit"] = 3 }), minimumTotal: 3, limit: 3, listKey: "types");
        }

        [Test]
        public async Task FieldsAndPropertiesArePaged()
        {
            var fields = await Call(typeof(ReflectionTools), nameof(ReflectionTools.GetFields),
                new JObject { ["typeName"] = "UnityEngine.Vector3", ["offset"] = 1, ["limit"] = 1 });
            AssertSuccess(fields);
            var body = ParseJson(fields);
            Assert.AreEqual(1, (body["members"] as JArray)?.Count, body.ToString());
            Assert.AreEqual(1, body["offset"]?.Value<int>(), body.ToString());
            Assert.AreEqual(true, body["truncated"]?.Value<bool>(), body.ToString());

            var props = await Call(typeof(ReflectionTools), nameof(ReflectionTools.GetProperties),
                new JObject { ["typeName"] = "UnityEngine.Transform", ["offset"] = 2, ["limit"] = 2 });
            AssertSuccess(props);
            Assert.AreEqual(2, ParseJson(props)["offset"]?.Value<int>());
        }

        [Test]
        public void EveryEnumNameIsListed()
        {
            var body = ParseJson(ReflectionTools.GetTypeInfo("UnityEngine.KeyCode"));
            Assert.AreEqual(Enum.GetNames(typeof(KeyCode)).Length, (body["enumValues"] as JArray)?.Count,
                "not every KeyCode name is listed");
        }

        // Project settings

        [Test]
        public async Task ProjectSettingsPropertiesArePaged_AndNestedOnesReachable()
        {
            var body = PagedAtLeast(await Call(typeof(ProjectSettingsTools), nameof(ProjectSettingsTools.GetProperties),
                new JObject { ["settingsFile"] = "quality", ["limit"] = 2 }), minimumTotal: 2, limit: 2, listKey: "properties");
            Assert.IsNotNull(body);

            var nested = await Call(typeof(ProjectSettingsTools), nameof(ProjectSettingsTools.GetProperties),
                new JObject { ["settingsFile"] = "quality", ["parentPath"] = "m_QualitySettings" });
            AssertSuccess(nested);
            var paths = (ParseJson(nested)["properties"] as JArray)?.Select(p => p["propertyPath"]?.Value<string>()).ToList();
            Assert.IsTrue(paths != null && paths.Any(p => p.StartsWith("m_QualitySettings.Array.data[0]")),
                "a quality level's own properties are not reachable: " + string.Join(", ", paths ?? new System.Collections.Generic.List<string>()));
        }

        // Asset dependencies

        [Test]
        public async Task DependenciesArePaged()
        {
            MakeClip("Dep");
            var controller = AnimatorController.CreateAnimatorControllerAtPath($"{_folder}/Deps.controller");
            controller.AddMotion(AssetDatabase.LoadAssetAtPath<AnimationClip>($"{_folder}/Dep.anim"));
            var second = MakeClip("Dep2");
            controller.AddMotion(second);
            AssetDatabase.SaveAssets();

            var body = Paged(await Call(typeof(AssetTools), nameof(AssetTools.GetDependencies),
                new JObject { ["path"] = $"{_folder}/Deps.controller", ["limit"] = 1 }), total: 2, returned: 1, offset: 0);
            Assert.AreEqual(1, (body["dependencies"] as JArray)?.Count);
        }

        // ScriptableObjects

        [Test]
        public async Task ScriptableObjectsArePaged_AndSubAssetsFound()
        {
            var timeline = ToolHelpers.FindType("TimelineAsset");
            if (timeline == null) Assert.Ignore("Timeline not installed");
            for (int i = 0; i < 3; i++)
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(timeline), $"{_folder}/T{i}.playable");
            var sub = ScriptableObject.CreateInstance(timeline);
            sub.name = "Sub";
            AssetDatabase.AddObjectToAsset(sub, $"{_folder}/T0.playable");
            AssetDatabase.SaveAssets();

            var body = Paged(await Call(typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.FindByType),
                new JObject { ["typeName"] = "TimelineAsset", ["folder"] = _folder, ["offset"] = 1, ["limit"] = 2 }),
                total: 4, returned: 2, offset: 1);
            Assert.AreEqual(2, (body["assets"] as JArray)?.Count);
        }

        // Scene hierarchy

        [Test]
        public async Task TheHierarchyPagesFromAChosenRoot()
        {
            var parent = Spawn("PagingParent", _root.transform);
            Spawn("C0", parent.transform); Spawn("C1", parent.transform); Spawn("C2", parent.transform);
            var body = Paged(await Call(typeof(SceneTools), nameof(SceneTools.GetHierarchy),
                new JObject { ["rootPath"] = PathOf(parent), ["offset"] = 1, ["limit"] = 1 }), total: 3, returned: 1, offset: 1);
            Assert.AreEqual("C1", body["nodes"]?[0]?["name"]?.Value<string>(), body.ToString());
        }

        // Code dependencies

        [Test]
        public async Task DeclarersAndUsagesArePagedInAStableOrder()
        {
            var args = new JObject { ["typeName"] = "UnityEngine.Transform", ["includeUnityTypes"] = true, ["limit"] = 3 };
            var first = PagedAtLeast(await Call(typeof(DependencyTools), nameof(DependencyTools.Declarers), args),
                minimumTotal: 3, limit: 3, listKey: "results");
            args["offset"] = 1; args["limit"] = 2;
            var second = ParseJson(await Call(typeof(DependencyTools), nameof(DependencyTools.Declarers), args));
            Assert.AreEqual(first["results"][1].ToString(), second["results"]?[0]?.ToString(), "the order moved between pages");

            PagedAtLeast(await Call(typeof(DependencyTools), nameof(DependencyTools.Usages),
                new JObject { ["typeName"] = "UnityEngine.Transform", ["includeUnityTypes"] = true, ["limit"] = 2 }),
                minimumTotal: 2, limit: 2, listKey: "results");
        }

        // Console

        [Test]
        public async Task TheConsoleIsSearchedAndPaged()
        {
            var marker = "PagingMarker_" + Guid.NewGuid().ToString("N");
            Debug.Log(marker + " one");
            Debug.Log(marker + " two");
            Paged(await Call(typeof(ConsoleTools), nameof(ConsoleTools.GetLogs),
                new JObject { ["search"] = marker, ["limit"] = 1 }), total: 2, returned: 1, offset: 0);
        }

        // Localization

        [Test]
        public async Task StringTableEntriesArePaged()
        {
            var settings = ToolHelpers.FindType("UnityEditor.Localization.LocalizationEditorSettings");
            if (settings == null) Assert.Ignore("Localization not installed");
            var create = settings.GetMethod("CreateStringTableCollection", new[] { typeof(string), typeof(string) });
            Assert.IsNotNull(create, "LocalizationEditorSettings.CreateStringTableCollection(name, dir) not found");
            // A new table adds Addressables groups, which outlive the deleted scratch folder.
            var groups = AddressableGroupsSnapshot.Take();
            try
            {
                var collection = create.Invoke(null, new object[] { "PagingTable", _folder });
                var shared = collection.GetType().GetProperty("SharedData").GetValue(collection);
                var addKey = shared.GetType().GetMethod("AddKey", new[] { typeof(string) });
                foreach (var key in new[] { "a", "b", "c" }) addKey.Invoke(shared, new object[] { key });
                AssetDatabase.SaveAssets();

                var path = AssetDatabase.GetAssetPath((UnityEngine.Object)collection);
                var body = Paged(await Call(typeof(LocalizationTools), nameof(LocalizationTools.GetStrings),
                    new JObject { ["tableNameOrPath"] = path, ["offset"] = 2, ["limit"] = 5 }), total: 3, returned: 1, offset: 2);
                Assert.AreEqual("c", body["entries"]?[0]?["key"]?.Value<string>());
            }
            finally { groups.RemoveNewGroups(); }
        }
    }
}
