// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    // Base for tests that call [McpTool] methods directly. Each test gets a fresh _root that teardown destroys.
    public abstract class ToolTestBase
    {
        protected GameObject _root;

        // A dirty scene raises a save modal that blocks every MCP call. TearDown clears the flag only if the scene started clean, so real unsaved work keeps its marker.
        private bool _sceneWasClean;

        [SetUp]
        public virtual void SetUp()
        {
            _sceneWasClean = !UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty;

            // An aborted test can leave a stale root behind, and path lookup would find it first.
            DestroyAllNamed("__McpToolTestRoot__");
            _root = new GameObject("__McpToolTestRoot__");
        }

        private static void DestroyAllNamed(string name)
        {
            for (var s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    if (root != null && root.name == name)
                        Object.DestroyImmediate(root);
                }
            }
        }

        [TearDown]
        public virtual void TearDown()
        {
            if (_root != null)
            {
                Object.DestroyImmediate(_root);
                _root = null;
            }
            Selection.activeGameObject = null;
            Undo.ClearAll();
            if (_sceneWasClean) ClearSceneDirtiness();
        }

        /// <summary>Clear the active scene's dirty flag through the non-public EditorSceneManager.ClearSceneDirtiness.</summary>
        private static void ClearSceneDirtiness()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!scene.isDirty) return;
            var clear = typeof(UnityEditor.SceneManagement.EditorSceneManager).GetMethod("ClearSceneDirtiness",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (clear == null)
                Debug.LogWarning("[tests] EditorSceneManager.ClearSceneDirtiness is gone — tool tests leave the "
                    + "scene dirty, which puts a save modal before the next run.");
            else
                clear.Invoke(null, new object[] { scene });
        }

        protected static GameObject Spawn(string name, Transform parent)
        {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, worldPositionStays: false);
            return go;
        }

        // Uses the production path rules for indexed siblings and escaped slashes.
        protected static string PathOf(GameObject go) => GameObjectPath.ToPath(go);

        // Turn a tool's raw return value into an McpToolResult. A result passes through, a string becomes its text and anything else is serialized to JSON.
        public static McpToolResult Normalize(object result)
        {
            if (result == null) return McpToolResult.Success("");
            if (result is McpToolResult toolResult) return toolResult;
            if (result is string str) return McpToolResult.Success(str);
            return McpToolResult.Success(McpJsonSerializer.Serialize(result));
        }

        protected static void AssertSuccess(object result)
        {
            var r = Normalize(result);
            Assert.IsNotNull(r, "result was null");
            Assert.IsFalse(r.IsError,
                "expected success but got error: " + (r.Content.Count > 0 ? r.Content[0].Text : "<no content>"));
            Assert.GreaterOrEqual(r.Content.Count, 1, "expected at least one content block");
        }

        protected static void AssertError(object result, string expectedKind = null)
        {
            var r = Normalize(result);
            Assert.IsNotNull(r, "result was null");
            Assert.IsTrue(r.IsError, "expected error but got success");
            Assert.GreaterOrEqual(r.Content.Count, 1, "expected at least one content block");
            if (expectedKind != null)
            {
                var body = JObject.Parse(r.Content[0].Text);
                Assert.AreEqual(expectedKind, body["kind"]?.Value<string>(),
                    "wrong error kind. body: " + r.Content[0].Text);
            }
        }

        /// <summary>Parse a dispatched tool result as TOON or JSON.</summary>
        /// <remarks>The name says JSON, but dispatched results are TOON unless the tool declares an outputSchema. The payload shape is the same in both.</remarks>
        protected static JObject ParseJson(object result) => (JObject)ParsePayload(result, "object");

        protected static JArray ParseJsonArray(object result) => (JArray)ParsePayload(result, "array");

        private static JToken ParsePayload(object result, string expected)
        {
            var r = Normalize(result);
            AssertSuccess(r);
            var text = r.Content[0].Text;

            JToken token = null;
            var trimmed = (text ?? "").TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
            {
                try { token = JToken.Parse(text); }
                catch (Newtonsoft.Json.JsonException) { token = null; }
            }
            if (token == null && !Maxymum.Mcp.Core.Serialization.ToonReader.TryRead(text, out token))
                Assert.Fail("result is neither JSON nor TOON:\n" + text);

            if (expected == "object" && !(token is JObject))
                Assert.Fail("expected an object payload, got " + token.Type + ":\n" + text);
            if (expected == "array" && !(token is JArray))
                Assert.Fail("expected an array payload, got " + token.Type + ":\n" + text);
            return token;
        }

        protected static string ResultText(object result)
        {
            var r = Normalize(result);
            AssertSuccess(r);
            return r.Content[0].Text;
        }

        /// <summary>Invoke a tool method through the full dispatcher.</summary>
        /// <remarks>Use it to test resolver and schema behaviour. Call the method directly when the test already holds the Unity object.</remarks>
        protected static async Task<McpToolResult> InvokeAsync(MethodInfo method, object args)
        {
            var jargs = args switch
            {
                null => new JObject(),
                JObject jo => jo,
                _ => JObject.FromObject(args)
            };
            // Unity 6 sometimes throws in the UI Toolkit text job during async dispatch, so ignore log failures until it ends.
            var previousIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                return await UnityToolRegistration.CreateHandler(method).Invoke(jargs, default);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = previousIgnore;
            }
        }

        public const string ScratchRoot = "Assets/__McpToolTestScratch__";

        // The last folder given to each fixture. A domain reload clears it, which is safe because the purge finds folders by name.
        [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        static readonly System.Collections.Generic.Dictionary<string, string> s_scratchFolders =
            new System.Collections.Generic.Dictionary<string, string>();

        /// <summary>Create a fresh folder for the fixture under a new name, after deleting its earlier ones.</summary>
        /// <remarks>Windows sometimes fails to recreate a path deleted moments before, so no scratch path is reused.</remarks>
        protected static string EnsureScratchFolder(string fixtureName)
        {
            const string root = ScratchRoot;
            if (!AssetDatabase.IsValidFolder(root))
                AssetDatabase.CreateFolder("Assets", "__McpToolTestScratch__");
            var own = new System.Text.RegularExpressions.Regex(
                "^" + System.Text.RegularExpressions.Regex.Escape(fixtureName) + "(_[0-9a-f]{8})?$");
            foreach (var folder in AssetDatabase.GetSubFolders(root))
                if (own.IsMatch(Path.GetFileName(folder)))
                    AssetDatabase.DeleteAsset(folder);
            var name = fixtureName + "_" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            AssetDatabase.CreateFolder(root, name);
            return s_scratchFolders[fixtureName] = root + "/" + name;
        }

        // Keeps the shared root, since Windows sometimes fails to recreate a path deleted moments before. ScratchFolderSetUp prunes it when the run ends.
        protected static void DeleteScratchFolder(string fixtureName)
        {
            if (!s_scratchFolders.TryGetValue(fixtureName, out var full)) return;
            s_scratchFolders.Remove(fixtureName);
            if (AssetDatabase.IsValidFolder(full))
                AssetDatabase.DeleteAsset(full);
        }

        /// <summary>Delete the shared root when it is empty.</summary>
        public static void PruneScratchRoot()
        {
            if (!AssetDatabase.IsValidFolder(ScratchRoot)) return;
            var diskPath = Path.Combine(Directory.GetCurrentDirectory(), ScratchRoot);
            if (Directory.Exists(diskPath) && Directory.GetFileSystemEntries(diskPath).Length == 0)
                AssetDatabase.DeleteAsset(ScratchRoot);
        }
    }
}
