// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Small tests of tool behaviour. Each asserts what the project looks like afterwards, not only
    /// the result kind, because a plausible result can hide a wrong state.
    /// </summary>
    [TestFixture]
    public class ToolOutcomeTests : ToolTestBase
    {
        const string FixtureFolder = "ToolOutcomeTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratchFolder = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        static JToken Payload(object result)
        {
            var text = ResultText(result);
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("[")) return JToken.Parse(text);
            Assert.IsTrue(Maxymum.Mcp.Core.Serialization.ToonReader.TryRead(text, out var token), text);
            return token;
        }

        [Test]
        public async Task APartialVectorArgumentIsRefusedAndChangesNothing()
        {
            var go = Spawn("PartialVector", _root.transform);
            go.transform.position = new Vector3(3, 0, -10);

            var result = await InvokeAsync(typeof(TransformTools).GetMethod(nameof(TransformTools.Set)),
                new JObject { ["gameObjectPath"] = PathOf(go), ["position"] = new JObject { ["y"] = 1 } });

            AssertError(result, "InvalidArgument");
            StringAssert.Contains("position", result.Content[0].Text);
            Assert.AreEqual(new Vector3(3, 0, -10), go.transform.position, "the object must not have moved");
        }

        [Test]
        public void APartialVectorPropertyIsRefusedAndChangesNothing()
        {
            var go = Spawn("PartialVectorProperty", _root.transform);

            var result = ComponentTools.SetProperty(PathOf(go), "Transform", "m_LocalScale", new JObject { ["x"] = 2 });

            AssertError(result);
            Assert.AreEqual(Vector3.one, go.transform.localScale, "the scale must be untouched");
        }

        [Test]
        public void AnArrayWithABadElementIsSkippedWhole_TheOthersStillApply()
        {
            var go = Spawn("BadArrayElement", _root.transform);
            var renderer = go.AddComponent<MeshRenderer>();
            var before = renderer.sharedMaterials.Length;

            // A bad element must not leave the array resized, and the other properties still apply.
            var result = ComponentTools.SetProperties(PathOf(go), "MeshRenderer", new JObject
            {
                ["m_Materials"] = new JArray("Assets/__no_such_material_a.mat", "Assets/__no_such_material_b.mat", "Assets/__no_such_material_c.mat"),
                ["m_CastShadows"] = 0,
            });

            AssertSuccess(result);
            StringAssert.Contains("m_Materials", result is McpToolResult r ? r.Content[0].Text : Newtonsoft.Json.JsonConvert.SerializeObject(result));
            Assert.AreEqual(before, renderer.sharedMaterials.Length, "the failed array left its resize behind");
            Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, renderer.shadowCastingMode, "the good property was not applied");
        }

        // Euler rotations

        [Test]
        public void ARotationWrittenAsEulerAnglesIsThatRotation()
        {
            var go = Spawn("EulerRotation", _root.transform);

            AssertSuccess(ComponentTools.SetProperty(PathOf(go), "Transform", "m_LocalRotation",
                new JObject { ["x"] = 0, ["y"] = 90, ["z"] = 0 }));

            Assert.Less(Quaternion.Angle(go.transform.localRotation, Quaternion.Euler(0, 90, 0)), 0.01f,
                "{x:0,y:90,z:0} must mean 90 degrees about Y; got " + go.transform.localEulerAngles);
        }

        [Test]
        public void ARotationReadAndWrittenBackIsUnchanged()
        {
            var go = Spawn("RotationRoundTrip", _root.transform);
            var rotation = Quaternion.Euler(10.123f, -30.456f, 5.789f);
            go.transform.localRotation = rotation;

            var read = Payload(ComponentTools.GetProperty(PathOf(go), "Transform", "m_LocalRotation"));
            AssertSuccess(ComponentTools.SetProperty(PathOf(go), "Transform", "m_LocalRotation", read["value"]));

            Assert.Less(Quaternion.Angle(go.transform.localRotation, rotation), 0.01f,
                "read " + read["value"] + ", wrote it back, got " + go.transform.localEulerAngles);
        }

        // A property read keeps full precision in any culture

        [Test]
        public void AVectorPropertyIsReadAsFullPrecisionNumbers()
        {
            var go = Spawn("FullPrecision", _root.transform);
            go.transform.localPosition = new Vector3(0.123456f, 1f, 2.5f);

            var value = Payload(ComponentTools.GetProperty(PathOf(go), "Transform", "m_LocalPosition"))["value"];

            Assert.AreEqual(JTokenType.Object, value.Type, "expected {x,y,z}, got " + value);
            Assert.AreEqual(0.123456f, value["x"].Value<float>(), 1e-6f);
            Assert.AreEqual(2.5f, value["z"].Value<float>(), 1e-6f);
        }

        // [Serializable] is a pseudo attribute

        [Test]
        public void SerializableTypesAreFound()
        {
            var result = Payload(ReflectionTools.FindTypesWithAttribute("Serializable", "com.maxymum.mcp.Editor"));
            Assert.Greater(result["totalCount"].Value<int>(), 0, "the tool's own example found nothing");
        }

        [Test]
        public void ReorderingKeepsDisabledScenesDisabledAndRefusesToDropOne()
        {
            var a = _scratchFolder + "/ReorderA.unity";
            var b = _scratchFolder + "/ReorderB.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), a, saveAsCopy: true));
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), b, saveAsCopy: true));
            AssetDatabase.ImportAsset(a, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(b, ImportAssetOptions.ForceSynchronousImport);

            var original = EditorBuildSettings.scenes;
            try
            {
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(a, true), new EditorBuildSettingsScene(b, false) };

                AssertSuccess(BuildTools.SetSceneOrder(new[] { b, a }));
                var now = EditorBuildSettings.scenes;
                Assert.AreEqual(b, now[0].path);
                Assert.IsFalse(now[0].enabled, "a disabled scene must stay disabled after a reorder");
                Assert.IsTrue(now[1].enabled);

                AssertError(BuildTools.SetSceneOrder(new[] { a }));
                Assert.AreEqual(2, EditorBuildSettings.scenes.Length, "a reorder must not drop a scene");
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
        }

        [Test]
        public void UnloadingADirtySceneIsRefusedAndKeepsTheScene()
        {
            var path = _scratchFolder + "/DirtyUnload.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), path, saveAsCopy: true));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                EditorSceneManager.MarkSceneDirty(scene);

                var result = SceneTools.Unload(scene.name);

                AssertError(result);
                Assert.IsTrue(scene.isLoaded, "the scene with unsaved edits must still be loaded");
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void ABadConditionAddsNoTransition()
        {
            var controller = new AnimatorController();
            try
            {
                controller.AddLayer("Base Layer");
                var sm = controller.layers[0].stateMachine;
                var from = sm.AddState("Idle");
                sm.AddState("Run");

                var result = AnimationTools.AddTransition(controller, "Idle", "Run", conditionParam: "NoSuchParameter");

                AssertError(result);
                Assert.AreEqual(0, from.transitions.Length, "an unconditional transition was left behind");
            }
            finally
            {
                Object.DestroyImmediate(controller);
            }
        }

        // script_read does not hand out the plugin's credentials

        [Test]
        public void ReadingAFileInThePluginsCredentialFolderIsRefused()
        {
            var probe = McpPaths.Persistent("__credential_probe__.txt");
            McpPaths.EnsureDirFor(probe);
            File.WriteAllText(probe, "probe, not a secret");
            try
            {
                AssertError(ScriptTools.Read(probe));
                AssertError(ScriptTools.Read("Library/MaxymumMcp/__credential_probe__.txt"));
            }
            finally
            {
                File.Delete(probe);
            }
        }

        [Test]
        public void ReadingAFileOutsideTheProjectIsRefused()
        {
            var outside = Path.Combine(Path.GetTempPath(), "maxymum-probe-" + System.Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(outside, "probe");
            try
            {
                AssertError(ScriptTools.Read(outside));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Test]
        public void ProjectAndPackageFilesStillRead()
        {
            AssertSuccess(ScriptTools.Read("Packages/manifest.json", maxLines: 3));
            AssertSuccess(ScriptTools.Read("Packages/com.maxymum.mcp/package.json", maxLines: 3));
        }

        [Test]
        public void ACredentialLookingEditorPrefIsNotRead()
        {
            const string key = "MaxymumProbe_ApiKey";
            EditorPrefs.SetString(key, "probe, not a secret");
            try
            {
                var result = Normalize(SettingsTools.GetPref(key));
                AssertError(result);
                StringAssert.DoesNotContain("probe", result.Content[0].Text);
            }
            finally
            {
                EditorPrefs.DeleteKey(key);
            }
        }

        // A filtered console read counts what it filtered

        [Test]
        public void AFilteredReadReportsTheFilteredTotal()
        {
            Debug.Log("[ToolOutcomeTests] probe: a plain log line, so the console holds a non-error entry");
            LogEntriesBridge.GetCountsByType(out var errors, out _, out _);

            var page = Payload(ConsoleTools.GetLogs(limit: 1, logType: "Error"));

            Assert.AreEqual(errors, page["totalCount"].Value<int>(), "totalCount must count errors, not every entry");
        }

        [Test]
        public void AnUnknownLogTypeIsRefused()
        {
            AssertError(ConsoleTools.GetLogs(limit: 1, logType: "Errors"), "InvalidArgument");
        }

        [Test]
        public void AddingAnExistingParameterIsRefused()
        {
            var controller = new AnimatorController();
            try
            {
                AssertSuccess(AnimationTools.AddParameter(controller, "Speed", "Float"));
                AssertError(AnimationTools.AddParameter(controller, "Speed", "Float"));
                Assert.AreEqual(1, controller.parameters.Length, "a second parameter 'Speed 0' was created");
            }
            finally
            {
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void AnUnknownBodyPartIsRefusedAndNoMaskIsWritten()
        {
            var path = _scratchFolder + "/UnknownBodyPart.mask";
            AssertError(AnimationTools.CreateAvatarMask(path, "Head, LeftArmm"));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<AvatarMask>(path), "a mask was written anyway");
        }

        [Test]
        public void AnObjectKeyframeWithoutTimeIsRefused()
        {
            var clip = new AnimationClip();
            try
            {
                var keys = new JArray(new JObject { ["asset"] = "Packages/com.maxymum.mcp/package.json" });
                AssertError(AnimationTools.SetObjectCurve(clip, "", "SpriteRenderer", "m_Sprite", keys));
            }
            finally
            {
                Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void ASharedDependencyIsNotReportedCircular()
        {
            // The prefab's two materials share one texture, so it is reached twice without a loop.
            var texPath = _scratchFolder + "/SharedDependency.png";
            var tex = new Texture2D(2, 2);
            File.WriteAllBytes(texPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceSynchronousImport);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);

            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m1 = new Material(shader); m1.mainTexture = texture;
            var m2 = new Material(shader); m2.mainTexture = texture;
            AssetDatabase.CreateAsset(m1, _scratchFolder + "/SharedDependencyA.mat");
            AssetDatabase.CreateAsset(m2, _scratchFolder + "/SharedDependencyB.mat");

            var go = Spawn("SharedDependency", _root.transform);
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { m1, m2 };
            var prefabPath = _scratchFolder + "/SharedDependency.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, prefabPath);

            var tree = Payload(AssetTools.GetDependencyTree(prefabPath, maxDepth: 3));
            var circular = tree.SelectTokens("$..[?(@.circular == true)]").Select(t => (string)t["path"]).ToList();
            Assert.IsEmpty(circular, "reported circular: " + string.Join(", ", circular));
        }

        [Test]
        public void ABatchStepKeepsItsSecondTextBlock()
        {
            var extract = typeof(BatchTools).GetMethod("ExtractOutput",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            Assert.IsNotNull(extract);
            var step = McpToolResult.Success("first block");
            step.Content.Add(McpContent.TextContent("second block: the play-mode warning"));

            var output = (JToken)extract.Invoke(null, new object[] { step });

            StringAssert.Contains("second block", output.ToString());
        }

        [Test]
        public void ABadClearFlagsChangesNoOtherProperty()
        {
            var cam = Spawn("ClearFlags", _root.transform).AddComponent<Camera>();
            cam.fieldOfView = 60;

            AssertError(CameraTools.SetProperties(cam, fieldOfView: 30, clearFlags: "Bogus"));
            Assert.AreEqual(60, cam.fieldOfView, 1e-4, "the FOV was changed by a call that failed");
        }

        // component_list's index is the one the other component tools take

        [Test]
        public void ComponentListIndexCountsComponentsOfTheSameType()
        {
            var go = Spawn("ComponentIndex", _root.transform);
            go.AddComponent<BoxCollider>();
            go.AddComponent<BoxCollider>();

            var list = (JArray)Payload(ComponentTools.List(go));
            var indexes = list.Where(c => (string)c["type"] == "BoxCollider").Select(c => c["index"].Value<int>()).ToList();

            CollectionAssert.AreEqual(new[] { 0, 1 }, indexes, "component_remove(BoxCollider, index) needs 0 and 1");
        }

        // editor_pause can set a state instead of flipping it

        [Test]
        public async Task PausedFalseLeavesAnUnpausedEditorUnpaused()
        {
            var was = EditorApplication.isPaused;
            EditorApplication.isPaused = false;
            try
            {
                var result = await InvokeAsync(typeof(EditorTools).GetMethod(nameof(EditorTools.Pause)), new JObject { ["paused"] = false });
                AssertSuccess(result);
                Assert.IsFalse(EditorApplication.isPaused, "asking for unpaused paused the editor");
            }
            finally
            {
                EditorApplication.isPaused = was;
            }
        }

        [Test]
        public void EveryLayerCarriesItsIndex()
        {
            var layers = (JArray)Payload(EditorTools.GetLayers());
            Assert.IsNotEmpty(layers);
            foreach (var layer in layers)
            {
                Assert.AreEqual(JTokenType.Object, layer.Type, "expected {name,index}, got " + layer);
                Assert.AreEqual(LayerMask.NameToLayer((string)layer["name"]), layer["index"].Value<int>());
            }
        }

        [Test]
        public void SettingTheAmbientColourMarksTheSceneDirty()
        {
            var before = RenderSettings.ambientLight;
            try
            {
                AssertSuccess(LightingTools.SetAmbient(0.2f, 0.3f, 0.4f));
                Assert.IsTrue(SceneManager.GetActiveScene().isDirty, "the change would not be saved with the scene");
            }
            finally
            {
                RenderSettings.ambientLight = before;
            }
        }

        // Materials

        [Test]
        public void ANewMaterialUsesTheRenderPipelinesDefaultShader()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            if (pipeline == null || pipeline.defaultMaterial == null) Assert.Ignore("no render pipeline asset in this project");

            var path = _scratchFolder + "/DefaultShader.mat";
            AssertSuccess(MaterialTools.Create(path));
            Assert.AreEqual(pipeline.defaultMaterial.shader, AssetDatabase.LoadAssetAtPath<Material>(path).shader);
        }

        [Test]
        public void AShaderIsFoundByItsFilter()
        {
            const string name = "Universal Render Pipeline/Lit";
            if (Shader.Find(name) == null) Assert.Ignore("URP is not installed in this project");

            var names = Payload(MaterialTools.ListShaders(name)).SelectTokens("$..name").Select(t => (string)t).ToList();
            CollectionAssert.Contains(names, name);
        }

        [Test]
        public async Task AnHdrEmissionColourIsAccepted()
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var path = _scratchFolder + "/HdrEmission.mat";
            AssetDatabase.CreateAsset(new Material(shader), path);

            var result = await InvokeAsync(typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetColor)), new JObject
            {
                ["materialPath"] = path, ["propertyName"] = "_EmissionColor", ["r"] = 4f, ["g"] = 2f, ["b"] = 1f
            });

            AssertSuccess(result);
            Assert.AreEqual(4f, AssetDatabase.LoadAssetAtPath<Material>(path).GetColor("_EmissionColor").r, 1e-4);
        }

        [Test]
        public void AnUnknownGroupNameIsRefused()
        {
            // An empty list means every group, so an all unknown list must not become one.
            // Runs only where every group is enabled, so a failure changes no setting.
            if (Maxymum.Mcp.Editor.Unity.Settings.McpServerSettings.instance.EnabledGroups.Length != 0)
                Assert.Ignore("this project limits its tool groups");

            AssertError(McpInfoTools.SetToolset(new[] { "NoSuchGroup" }), "InvalidArgument");
        }

        [Test]
        public void AMisspeltOpenModeIsRefused()
        {
            // The path does not exist, so a misread mode cannot replace the open scenes.
            var result = Normalize(SceneTools.Open("Assets/__no_such_scene__.unity", "Addtive"));
            AssertError(result);
            StringAssert.Contains("Addtive", result.Content[0].Text);
        }

        [Test]
        public async Task WithNothingCompilingTheLastCompileIsReportedNotConsoleErrors()
        {
            // A fresh editor has no compile record, so the test plants a clean compile and puts the real record back.
            var (succeeded, messages, finished) = (UnityEventBridge.LastCompilationSucceeded,
                UnityEventBridge.LastCompilationMessages, UnityEventBridge.LastCompilationFinishedUtc);
            try
            {
                UnityEventBridge.SetCompilationRecordForTests(true,
                    new System.Collections.Generic.List<UnityEventBridge.CompilerMessageInfo>(), System.DateTime.UtcNow);
                UnityEngine.TestTools.LogAssert.Expect(LogType.Error, "[ToolOutcomeTests] probe: a runtime error, not a compile error");
                Debug.LogError("[ToolOutcomeTests] probe: a runtime error, not a compile error");

                var result = Payload(await DebugTools.WaitForCompilation(5));

                Assert.AreEqual(UnityEventBridge.LastCompilationSucceeded, result["success"].Value<bool>(),
                    "a console error that is not a compile error decided the answer: " + result);
            }
            finally
            {
                UnityEventBridge.SetCompilationRecordForTests(succeeded, messages, finished);
            }
        }

        [Test]
        public async Task WaitingForTheModeTheEditorIsAlreadyInReturnsAtOnce()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = await DebugTools.WaitForPlayMode("enterededitmode", timeoutSeconds: 5);
            AssertSuccess(result);
            Assert.Less(watch.Elapsed.TotalSeconds, 2, "it waited for a change that had already happened");
        }

        // test_list and test_count match whole names as the runner does

        public sealed class FakeTestNode
        {
            public string Name { get; set; }
            public string FullName { get; set; }
            public System.Collections.IEnumerable Children { get; set; } = new object[0];
            public string[] Categories { get; set; }
        }

        [Test]
        public void APartialFixtureNameMatchesNothing()
        {
            var collect = typeof(TestTools).GetMethod("CollectLeaves",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(collect);
            var leaf = new FakeTestNode { Name = "T1", FullName = "Ns.FixtureTests.T1" };
            var fixture = new FakeTestNode { Name = "FixtureTests", FullName = "Ns.FixtureTests", Children = new[] { leaf } };

            var partial = new System.Collections.Generic.List<string>();
            collect.Invoke(null, new object[] { fixture, "asm", "Ns.FixtureTest", null, partial });
            var whole = new System.Collections.Generic.List<string>();
            collect.Invoke(null, new object[] { fixture, "asm", "Ns.FixtureTests", null, whole });

            Assert.IsEmpty(partial, "test_run_by_name runs 0 tests for this name, so test_count must count 0");
            Assert.AreEqual(1, whole.Count);
        }

        [Test]
        public void ADescriptionWithAColonIsQuotedAndReadsBack()
        {
            var write = typeof(AiSkillTools).GetMethod("WriteSkillFile", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var parse = typeof(AiSkillTools).GetMethod("ParseSkillFile", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var file = McpPaths.Temp("ToolOutcomeTests", "SKILL.md");
            McpPaths.EnsureDirFor(file);
            const string description = "Use when: the player jumps \"high\"";
            try
            {
                write.Invoke(null, new object[] { file, "colon-probe", description, "Body." });
                var line = File.ReadAllLines(file).First(l => l.StartsWith("description:"));
                StringAssert.StartsWith("description: \"", line, "an unquoted value holding ': ' is not valid YAML");

                var parsed = parse.Invoke(null, new object[] { file, "fallback" });
                Assert.AreEqual(description, parsed.GetType().GetField("Item2").GetValue(parsed));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void SettingOnlyAlphaKeepsTheStartColoursRgb()
        {
            var go = Spawn("StartColour", _root.transform);
            var main = go.AddComponent<ParticleSystem>().main;
            main.startColor = new Color(0.2f, 0.4f, 0.6f, 1f);

            AssertSuccess(ParticleSystemTools.SetMain(go, colorA: 0.5f));

            var c = go.GetComponent<ParticleSystem>().main.startColor.color;
            Assert.AreEqual(0.2f, c.r, 1e-4); Assert.AreEqual(0.4f, c.g, 1e-4); Assert.AreEqual(0.6f, c.b, 1e-4);
            Assert.AreEqual(0.5f, c.a, 1e-4);
        }

        [Test]
        public void DuplicatingAPrefabInstanceKeepsThePrefabLink()
        {
            var go = Spawn("DuplicatedInstance", _root.transform);
            PrefabUtility.SaveAsPrefabAssetAndConnect(go, _scratchFolder + "/DuplicatedInstance.prefab", InteractionMode.AutomatedAction);
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(go));

            var info = Payload(GameObjectTools.Duplicate(go));
            var copy = ToolHelpers.FindGameObjectByPath((string)info["path"]);

            Assert.IsNotNull(copy, "the duplicate was not found at " + info["path"]);
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(copy), "the copy lost its prefab link");
        }

        // A physics query sees where an object is now

        [Test]
        public void ARaycastHitsAColliderWhereItWasJustMoved()
        {
            var box = Spawn("MovedCollider", _root.transform);
            box.AddComponent<BoxCollider>();
            box.transform.position = new Vector3(0, 10, 0);

            var hit = Payload(PhysicsTools.Raycast(0, 50, 0, 0, -1, 0, 100));

            Assert.IsTrue(hit["hit"].Value<bool>(), "no hit: " + hit);
            Assert.AreEqual(10.5f, hit.SelectToken("$..point.y").Value<float>(), 1e-3, "the ray hit the collider's old pose");
        }

        [Test]
        public void A2DRaycastHitsAColliderWhereItWasJustMoved()
        {
            var box = Spawn("MovedCollider2D", _root.transform);
            box.AddComponent<BoxCollider2D>();
            box.transform.position = new Vector3(0, 10, 0);

            var hit = Payload(Physics2DTools.Raycast(0, 50, 0, -1, 100));

            Assert.IsTrue(hit["hit"].Value<bool>(), "no hit: " + hit);
            Assert.AreEqual(10.5f, hit.SelectToken("$..point.y").Value<float>(), 1e-3, "the ray hit the collider's old pose");
        }

        [Test]
        public async Task AScreenshotWiderThanAClientTakesIsRefused()
        {
            var cam = Spawn("WideCapture", _root.transform).AddComponent<Camera>();
            // 9000 x 16 keeps any render small while still past the bound.
            var result = await InvokeAsync(typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.CameraCapture)),
                new JObject { ["gameObjectPath"] = PathOf(cam.gameObject), ["width"] = 9000, ["height"] = 16 });

            AssertError(result, "InvalidArgument");
            StringAssert.Contains("width", result.Content[0].Text);
        }

        [Test]
        public async Task ASceneToolGivenAPrefabAssetPathIsRefused()
        {
            var go = Spawn("PrefabAsset", _root.transform);
            var prefabPath = _scratchFolder + "/PrefabAsset.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, prefabPath);

            var result = await InvokeAsync(typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetActive)),
                new JObject { ["gameObjectPath"] = prefabPath, ["active"] = false });

            AssertError(result);
            Assert.IsTrue(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).activeSelf, "the prefab asset was deactivated");
        }

        [Test]
        public void AddingAPathThatIsNotASceneIsRefused()
        {
            var original = EditorBuildSettings.scenes;
            try
            {
                AssertError(BuildTools.AddScene("Assets/__no_such_scene__.unity"));
                Assert.AreEqual(original.Length, EditorBuildSettings.scenes.Length, "a broken entry was added");
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
        }

        [Test]
        public void DependenciesOfAMissingAssetIsNotFound()
        {
            AssertError(AssetTools.GetDependencies("Assets/__no_such_asset__.mat"), "NotFound");
        }

        [Test]
        public void FindingScriptableObjectsInAMissingFolderIsNotFound()
        {
            AssertError(ScriptableObjectTools.FindByType("ScriptableObject", "Assets/__no_such_folder__"), "NotFound");
        }

        [Test]
        public void APrefabsInstanceInTheSceneIsListed()
        {
            var source = Spawn("InstanceSource", _root.transform);
            var prefabPath = _scratchFolder + "/InstanceSource.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(source, prefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _root.transform);

            var result = Payload(AssetTools.GetReferencesInScene(prefabPath));

            var paths = result["references"].Select(r => (string)r["gameObject"]).ToList();
            CollectionAssert.Contains(paths, PathOf(instance), "the instance was not listed: " + result);
        }

        [Test]
        public void ANewSceneIsMadeTheActiveScene()
        {
            var before = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(before.path))
            {
                // Unity refuses an additive new scene beside an untitled one, so the tool must say what to do.
                var refused = Normalize(SceneTools.Create("NewSceneProbe"));
                AssertError(refused, "Conflict");
                StringAssert.Contains("scene_save", refused.Content[0].Text);
                return;
            }

            var countBefore = SceneManager.sceneCount;
            try
            {
                AssertSuccess(SceneTools.Create("NewSceneProbe"));
                Assert.AreEqual(countBefore + 1, SceneManager.sceneCount);
                Assert.AreNotEqual(before, SceneManager.GetActiveScene(),
                    "the new scene is not active, so the objects a model creates next land in the old one");
            }
            finally
            {
                SceneManager.SetActiveScene(before);
                for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
                {
                    var s = SceneManager.GetSceneAt(i);
                    if (s != before && string.IsNullOrEmpty(s.path)) EditorSceneManager.CloseScene(s, true);
                }
            }
        }

        [Test]
        public void AnAnimatorWithoutAControllerSaysSo()
        {
            var animator = Spawn("NoController", _root.transform).AddComponent<Animator>();
            var result = Normalize(AnimationTools.SetAnimatorProperty(animator, "Speed", "1"));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("no controller", result.Content[0].Text);
        }

        [Test]
        public void ABadImportSettingLeavesTheOthersAlone()
        {
            var source = AssetDatabase.FindAssets("t:Model").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase));
            if (source == null) Assert.Ignore("no .fbx model in this project to copy");
            var path = _scratchFolder + "/ImportSettings.fbx";
            Assert.IsTrue(AssetDatabase.CopyAsset(source, path), "could not copy " + source);
            var before = ((ModelImporter)AssetImporter.GetAtPath(path)).globalScale;

            AssertError(ModelImportTools.SetImportSettings(path, globalScale: before + 2f, importTangents: "Bogus"));

            Assert.AreEqual(before, ((ModelImporter)AssetImporter.GetAtPath(path)).globalScale, 1e-6,
                "globalScale was changed by a call that failed");
        }

        [Test]
        public void AMissingScriptOnAPrefabChildIsReported()
        {
            // The missing script goes into the YAML, since a test cannot create and delete a script.
            var root = Spawn("MissingScriptRoot", _root.transform);
            Spawn("MissingScriptChild", root.transform);
            var path = _scratchFolder + "/MissingScript.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);

            var text = File.ReadAllText(path);
            var child = System.Text.RegularExpressions.Regex.Match(text,
                @"--- !u!1 &(\d+)\nGameObject:(?:(?!\n--- ).)*?m_Name: MissingScriptChild", System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.IsTrue(child.Success, "could not find the child in the prefab YAML");
            var childId = child.Groups[1].Value;
            const string missingId = "4242424242424242424";
            text = text.Replace("--- !u!1 &" + childId + "\nGameObject:", "--- !u!1 &" + childId + "\nGameObject:");
            var componentList = System.Text.RegularExpressions.Regex.Match(text.Substring(child.Index), @"m_Component:\n");
            var insertAt = child.Index + componentList.Index + componentList.Length;
            text = text.Insert(insertAt, "  - component: {fileID: " + missingId + "}\n");
            text += "--- !u!114 &" + missingId + "\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n"
                  + "  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n  m_GameObject: {fileID: " + childId + "}\n"
                  + "  m_Enabled: 1\n  m_EditorHideFlags: 0\n  m_Script: {fileID: 11500000, guid: 0123456789abcdef0123456789abcdef, type: 3}\n"
                  + "  m_Name: \n  m_EditorClassIdentifier: \n";
            File.WriteAllText(path, text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var loaded = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.AreEqual(1, GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(loaded.transform.GetChild(0).gameObject),
                "precondition: the child carries one missing script");

            var result = Payload(AssetTools.Validate(_scratchFolder));

            var missing = result["issues"].Where(i => (string)i["type"] == "MissingScript" && (string)i["path"] == path).ToList();
            Assert.IsNotEmpty(missing, "the missing script on the child was not reported: " + result);
        }

        [Test]
        public void TheSchemaListsANestedStructsFieldsAndAnArraysElementType()
        {
            var go = Spawn("NestedSchema", _root.transform);
            go.AddComponent<ParticleSystem>();
            go.AddComponent<MeshRenderer>();

            var particles = Payload(ComponentSchemaTools.GetSchema(PathOf(go), "ParticleSystem"));
            var main = particles["fields"].FirstOrDefault(f => (string)f["name"] == "InitialModule");
            Assert.IsNotNull(main, "no InitialModule field: " + particles);
            var inner = main["fields"] as JArray;
            Assert.IsNotNull(inner, "a nested struct is listed without its fields: " + main);
            Assert.IsTrue(inner.Any(f => (string)f["name"] == "startLifetime"), "startLifetime missing: " + main);

            var renderer = Payload(ComponentSchemaTools.GetSchema(PathOf(go), "MeshRenderer"));
            var materials = renderer["fields"].FirstOrDefault(f => (string)f["name"] == "m_Materials");
            Assert.IsNotNull(materials);
            Assert.IsFalse(string.IsNullOrEmpty((string)materials["elementType"]), "an array is listed without its element type: " + materials);
        }

        [Test]
        public void ImportingAPathThatIsNoAssetIsNotFound()
        {
            AssertError(AssetTools.Import("Assets/__no_such_asset__.txt"), "NotFound");
        }

        [Test]
        public void AnUndefinedTagIsRefusedWithAHint()
        {
            var go = Spawn("UndefinedTag", _root.transform);
            var result = Normalize(GameObjectTools.SetTag(go, "NoSuchTag"));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("tag_create", result.Content[0].Text);
            Assert.AreEqual("Untagged", go.tag);
        }

        [Test]
        public void AddingASecondRigidbodyIsAConflictNotACrash()
        {
            var go = Spawn("SecondRigidbody", _root.transform);
            go.AddComponent<Rigidbody>();
            AssertError(PhysicsTools.AddRigidbody(go, mass: 5f), "Conflict");
            Assert.AreEqual(1f, go.GetComponent<Rigidbody>().mass, 1e-6, "the existing body was changed");
        }

        [Test]
        public void ChangingTheShapeRadiusLeavesADisabledShapeDisabled()
        {
            var go = Spawn("DisabledShape", _root.transform);
            var shape = go.AddComponent<ParticleSystem>().shape;
            shape.enabled = false;

            AssertSuccess(ParticleSystemTools.SetShape(go, "Sphere", radius: 2f));

            Assert.IsFalse(go.GetComponent<ParticleSystem>().shape.enabled, "a radius change re-enabled the shape module");
        }

        [Test]
        public void AnIntPrefOutsideInt32IsRefused()
        {
            const string key = "MaxymumProbe_IntPref";
            try
            {
                AssertError(SettingsTools.SetPref(key, intValue: 3_000_000_000L), "InvalidArgument");
                Assert.IsFalse(EditorPrefs.HasKey(key), "a wrapped value was written");
            }
            finally
            {
                EditorPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void SelectingAPathThatResolvesToNothingSaysSo()
        {
            var go = Spawn("SelectionTarget", _root.transform);
            var before = Selection.objects;
            try
            {
                var text = ResultText(EditorTools.SetSelection(new[] { "__no_such_object__", PathOf(go) }));
                StringAssert.Contains("__no_such_object__", text, "an unresolved path was dropped in silence");
                Assert.AreEqual(go, Selection.activeGameObject);
            }
            finally
            {
                Selection.objects = before;
            }
        }

        [Test]
        public void ACurveOnAPropertyTheTypeDoesNotHaveIsFlagged()
        {
            var clip = new AnimationClip();
            try
            {
                var curve = JObject.Parse("{\"keys\":[{\"time\":0,\"value\":0},{\"time\":1,\"value\":1}]}");
                var text = ResultText(AnimationTools.SetCurve(clip, "", "Transform", "m_NoSuchProperty.x", curve));
                StringAssert.Contains("warning", text, "a curve that animates nothing was reported like any other");
            }
            finally
            {
                Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void SetPropertyReturnsTheValueThatWasStored()
        {
            var go = Spawn("StoredValue", _root.transform);
            go.AddComponent<Rigidbody>();

            var result = Payload(ComponentTools.SetProperty(PathOf(go), "Rigidbody", "m_Constraints", "FreezePositionX, FreezeRotationZ"));

            Assert.AreEqual((int)(RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotationZ), result["value"].Value<int>());
        }

        [Test]
        public void AnUnknownAssetBundleIsNotFound()
        {
            AssertError(AssetBundleTools.GetAssets("no_such_bundle"), "NotFound");
        }

        [Test]
        public void TilemapEditsDeclareThatTheyChangeTheScene()
        {
            foreach (var name in new[] { "tilemap_set_tile", "tilemap_set_tiles", "tilemap_box_fill", "tilemap_clear" })
            {
                var attr = typeof(TilemapTools).GetMethods()
                    .Select(m => m.GetCustomAttributes(typeof(McpToolAttribute), false).FirstOrDefault() as McpToolAttribute)
                    .FirstOrDefault(a => a != null && a.Name == name);
                Assert.IsNotNull(attr, name + " not found");
                Assert.IsTrue(attr.SceneOnly, name + " paints the scene's Tilemap but is not SceneOnly (no play-mode warning)");
            }
        }

        [Test]
        public async Task ALightIntensityHasNoUpperBound()
        {
            var light = Spawn("BrightLight", _root.transform).AddComponent<Light>();
            var result = await InvokeAsync(typeof(LightingTools).GetMethod(nameof(LightingTools.SetIntensity)),
                new JObject { ["gameObjectPath"] = PathOf(light.gameObject), ["intensity"] = 50f });
            AssertSuccess(result);
            Assert.AreEqual(50f, light.intensity, 1e-4);
        }

        [Test]
        public void AddingASecondNavMeshAgentIsAConflictNotACrash()
        {
            var go = Spawn("SecondAgent", _root.transform);
            go.AddComponent<UnityEngine.AI.NavMeshAgent>();
            AssertError(NavigationTools.AddAgent(go), "Conflict");
        }

        [Test]
        public void AnUnsavedAssetChangeIsReportedAsDirty()
        {
            var path = _scratchFolder + "/UnsavedChange.mat";
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            AssetDatabase.CreateAsset(new Material(shader), path);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            material.renderQueue = 2001;
            EditorUtility.SetDirty(material);
            try
            {
                var state = Payload(EditorStateTools.GetDirtyState());
                var dirty = (state["dirtyAssets"] as JArray)?.Select(t => (string)t["path"]).ToList();
                Assert.IsNotNull(dirty, "no dirtyAssets in " + state);
                CollectionAssert.Contains(dirty, path);
            }
            finally
            {
                AssetDatabase.SaveAssetIfDirty(material);
            }
        }

        [Test]
        public void MaterialInfoDoesNotListAPropertyItsShaderNoLongerHas()
        {
            var material = new Material(Shader.Find("Standard"));
            material.SetFloat("_Glossiness", 0.3f);
            material.shader = Shader.Find("Unlit/Color");
            var path = _scratchFolder + "/StaleProperty.mat";
            AssetDatabase.CreateAsset(material, path);

            var info = Payload(MaterialTools.GetInfo(AssetDatabase.LoadAssetAtPath<Material>(path)));

            Assert.IsNull(info["properties"]?["_Glossiness"], "a property Unlit/Color does not have was listed as live: " + info["properties"]);
        }

        [Test]
        public void ANegativeSampleRateIsRefused()
        {
            var path = _scratchFolder + "/NegativeRate.wav";
            File.WriteAllBytes(path, Wav16(new short[800], 8000));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            AssertError(AudioTools.SetImportSettings(path, sampleRateSetting: "OverrideSampleRate", overrideSampleRate: -1), "InvalidArgument");
        }

        static byte[] Wav16(short[] samples, int rate)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + samples.Length * 2);
                w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(samples.Length * 2);
                foreach (var s in samples) w.Write(s);
                return ms.ToArray();
            }
        }

        [Test]
        public void AnObjectSunkIntoTheFloorIsPlacedOnTopOfIt()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.SetParent(_root.transform, false);
            floor.transform.localScale = new Vector3(10, 1, 10);           // top at y = 0.5
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.transform.SetParent(_root.transform, false);
            box.transform.position = new Vector3(0, 0.3f, 0);               // pivot inside the floor

            AssertSuccess(TransformTools.PlaceOnSurface(box.transform));

            Assert.AreEqual(1.0f, box.transform.position.y, 1e-3, "the ray started at the pivot, inside the floor, and missed its top");
        }

        [Test]
        public async Task ABannedWordInsideAStringIsNotABannedCall()
        {
            // .Result would deadlock, since the evaluation runs on this test's main thread.
            var result = await EvalTools.Evaluate("var label = \"System.Net.Http\"; return label.Length;");
            Assert.IsFalse(result.IsError, "a word in a string literal was refused as an API call: " + result.Content[0].Text);
        }

        /// <summary>
        /// A loaded Mono facade is a second copy of a .NET Standard shim Unity already references,
        /// and the compiler refused every snippet with CS1703 once one was loaded.
        /// </summary>
        [Test]
        public async Task AMonoFacadeLoadedInTheEditorLeavesEvaluationWorking()
        {
            var monoRoot = Path.Combine(EditorApplication.applicationContentsPath, "MonoBleedingEdge", "lib", "mono");
            var facade = Directory.Exists(monoRoot)
                ? Directory.GetFiles(monoRoot, "System.Threading.dll", SearchOption.AllDirectories)
                    .FirstOrDefault(path => Path.GetFileName(Path.GetDirectoryName(path)) == "Facades")
                : null;
            if (facade == null) Assert.Ignore("this editor ships no Mono facade for System.Threading");
#if UNITY_6000_5_OR_NEWER
            UnityEngine.Assemblies.CurrentAssemblies.LoadFromPath(facade);
#else
            System.Reflection.Assembly.LoadFrom(facade);
#endif

            // A snippet compiled before is reused without a compile, so this one is new every run.
            var result = await EvalTools.Evaluate($"return \"{System.Guid.NewGuid():N}\".Length;");
            Assert.IsFalse(result.IsError, "a loaded Mono facade broke the snippet compile: " + result.Content[0].Text);
        }

        /// <summary>
        /// A snippet whose build outlasts the time limit is reported as failed, and it never runs,
        /// even when the build finishes later. Unity holds a snippet's build behind a requested
        /// script compile, and without the limit the call waited for as long as that compile did.
        /// </summary>
        [Test]
        public async Task ASnippetBuildPastItsTimeLimitIsReportedAndNeverRuns()
        {
            var marker = "ToolOutcomeTests.LateBuild." + System.Guid.NewGuid().ToString("N");
            var previousLimit = EvalTools.BuildTimeLimitSeconds;
            EvalTools.BuildTimeLimitSeconds = 0.01;
            try
            {
                AssertError(await EvalTools.Evaluate($"SessionState.SetBool(\"{marker}\", true); return 0;"), "Timeout");
            }
            finally
            {
                EvalTools.BuildTimeLimitSeconds = previousLimit;
            }

            // The build deletes its source file when it finishes, which is when the snippet would run.
            var evalFolder = McpPaths.Temp("Eval");
            var deadline = System.DateTime.UtcNow.AddSeconds(60);
            while (Directory.GetFiles(evalFolder, "__McpEval_*.cs").Length > 0 && System.DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.IsEmpty(Directory.GetFiles(evalFolder, "__McpEval_*.cs"),
                "the late build never finished, so nothing shows whether its snippet runs");
            Assert.IsFalse(SessionState.GetBool(marker, false), "a build that finished after the time limit ran its snippet");
            SessionState.EraseBool(marker);
        }

        [Test]
        public void AStaticArgumentOfTheWrongTypeIsRefusedWithTheExpectedType()
        {
            var button = Spawn("WrongTypeButton", _root.transform).AddComponent<UnityEngine.UI.Button>();
            var target = Spawn("WrongTypeTarget", _root.transform);

            var result = Normalize(EventTools.AddListener(PathOf(button.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive", staticArgument: "maybe"));

            AssertError(result, "InvalidArgument");
            StringAssert.Contains("bool", result.Content[0].Text.ToLowerInvariant());
            Assert.AreEqual(0, button.onClick.GetPersistentEventCount());
        }

        [Test]
        public void AZipThatReplacesFilesOrReachesOutsideSaysSo()
        {
            var dest = McpPaths.Temp("ToolOutcomeTests", "zip-dest");
            var zip = McpPaths.Temp("ToolOutcomeTests", "probe.zip");
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.CreateDirectory(dest);
            File.WriteAllText(Path.Combine(dest, "a.txt"), "old");
            if (File.Exists(zip)) File.Delete(zip);
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(archive.CreateEntry("a.txt").Open())) w.Write("new");
                using (var w = new StreamWriter(archive.CreateEntry("../outside.txt").Open())) w.Write("x");
            }
            try
            {
                var extract = typeof(SearchTools).GetMethod("ExtractZipTo",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                var report = JToken.FromObject(extract.Invoke(null, new object[] { zip, dest }));

                Assert.AreEqual(JTokenType.Object, report.Type, "the extraction reports only a count: " + report);
                CollectionAssert.Contains(report["replaced"].Select(t => (string)t).ToList(), "a.txt");
                CollectionAssert.Contains(report["skipped"].Select(t => (string)t).ToList(), "../outside.txt");
            }
            finally
            {
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                if (File.Exists(zip)) File.Delete(zip);
            }
        }

        [Test]
        public async Task SettingTheSameResolutionAgainAddsNoSizeEntry()
        {
            // The Game view size list is internal, so the probe reads it and restores it.
            using (var list = GameViewSizeListProbe.Capture())
            {
                var before = list.Count;
                var set = typeof(GameViewTools).GetMethod(nameof(GameViewTools.SetResolution));
                for (int i = 0; i < 3; i++)
                    AssertSuccess(await InvokeAsync(set, new JObject { ["width"] = 1234, ["height"] = 567 }));

                Assert.LessOrEqual(list.Count - before, 1, "the same size was added to the Game view's list more than once");
            }
        }

        [Test]
        public void TheBuildReportToolDoesNotClaimToForgetOnRestart()
        {
            // GetLatestReport reads Library/LastBuild.buildreport on every call, so the report outlives the session.
            var attr = (McpToolAttribute)typeof(BuildTools).GetMethod(nameof(BuildTools.GetBuildReport))
                .GetCustomAttributes(typeof(McpToolAttribute), false).First();
            StringAssert.DoesNotContain("this session", attr.Description);
        }
    }
}
