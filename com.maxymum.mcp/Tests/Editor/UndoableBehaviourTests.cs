// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Runs every Undoable tool in com.maxymum.mcp.Tools for real and checks one undo restores the scene.
    /// Cases come from the registry, so a new undoable tool fails here until it has a recipe.
    /// A recipe arranges objects and returns the call, and UndoBehaviourHarness does the checking.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class UndoableBehaviourTests : ToolTestBase
    {
        private const string ToolsAssembly = "com.maxymum.mcp.Tools";
        private const string FixtureFolder = "UndoableBehaviourTests";

        private string _scratch;
        private readonly List<Object> _trash = new List<Object>();
        private readonly List<UnityEngine.SceneManagement.Scene> _openedScenes = new List<UnityEngine.SceneManagement.Scene>();

        public static IEnumerable<string> Cases() => UndoBehaviourHarness.UndoableToolsIn(ToolsAssembly);

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratch = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        [TearDown]
        public override void TearDown()
        {
            // Undo reverts only the call under test, so destroy what the recipes arranged and close the scenes they opened.
            foreach (var o in _trash)
                if (o != null) Object.DestroyImmediate(o, allowDestroyingAssets: false);
            _trash.Clear();
            foreach (var scene in _openedScenes)
                if (scene.IsValid() && scene.isLoaded)
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, removeScene: true);
            _openedScenes.Clear();
            base.TearDown();
        }

        /// <summary>Registers an object for destruction after the test.</summary>
        private T Trash<T>(T o) where T : Object { _trash.Add(o); return o; }

        [Test]
        [TestCaseSource(nameof(Cases))]
        public void OneUndoPutsItBack(string toolName)
        {
            if (!Recipes.TryGetValue(toolName, out var recipe))
                Assert.Fail(toolName + " declares Undoable but has no undo recipe here. Undoable " +
                            "AUTO-APPROVES the tool, so shipping it without proving one Ctrl+Z " +
                            "reverts it hands the user a silent change with no way back. Add a " +
                            "recipe to " + nameof(UndoableBehaviourTests) + ".");

            UndoBehaviourHarness.AssertOneUndoRestoresEverything(toolName, watched => recipe(this, watched));
        }

        private delegate Func<object> Recipe(UndoableBehaviourTests f, List<Object> watched);

        // Arrangement helpers

        private GameObject Obj(string name = "probe") => Spawn(name, _root.transform);

        private T ObjWith<T>(string name = "probe") where T : Component
            => Obj(name).AddComponent<T>();

        private Material NewMaterial(string name)
        {
            var path = _scratch + "/" + name + ".mat";
            AssertSuccess(MaterialTools.Create(path, "Standard"));
            return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        private UnityEngine.Audio.AudioMixer CreateMixer(string name)
        {
            var path = _scratch + "/" + name + ".mixer";
            AssertSuccess(AudioMixerTools.Create(path));
            var mixer = AssetDatabase.LoadAssetAtPath<UnityEngine.Audio.AudioMixer>(path);
            Assert.IsNotNull(mixer, "arrangement failed: no mixer at " + path);
            return mixer;
        }

        /// <summary>Create a vcam through the tool, since the type differs between Cinemachine 2 and 3.</summary>
        private string Vcam(string name)
        {
            var json = ParseJson(CinemachineTools.CreateVcam(name));
            var path = json["path"]?.Value<string>() ?? name;
            var go = GameObject.Find(path);
            Assert.IsNotNull(go, "arrangement failed: no vcam at " + path);
            Trash(go);
            return path;
        }

        // The AutoStaticsCleanup generator copies a field's initializer and breaks on indexed initializers, so a factory method builds this.
        private static Dictionary<string, Recipe> Recipes = BuildRecipes();

        private static Dictionary<string, Recipe> BuildRecipes() =>
            new Dictionary<string, Recipe>
        {
            ["audio_add_source"] = (f, w) =>
            {
                var go = f.Obj();
                return () => AudioTools.AddSource(go);
            },
            ["audio_set_source_clip"] = (f, w) =>
            {
                var src = f.ObjWith<AudioSource>();
                var clip = f.Trash(AudioClip.Create("probeClip", 64, 1, 8000, false));
                return () => AudioTools.SetSourceClip(src, clip);
            },
            ["audio_set_source_config"] = (f, w) =>
            {
                var src = f.ObjWith<AudioSource>();
                return () => AudioTools.SetSourceConfig(src, pitch: 1.75f, loop: true);
            },
            ["audio_set_source_mixer_group"] = (f, w) =>
            {
                var audioSource = f.ObjWith<AudioSource>();
                var mixer = f.CreateMixer("undoMixer");
                return () => AudioTools.SetSourceMixerGroup(audioSource, mixer, "Master");
            },

            ["camera_set_main"] = (f, w) =>
            {
                var cam = f.ObjWith<Camera>();
                cam.gameObject.tag = "Untagged";
                return () => CameraTools.SetMain(cam);
            },
            ["camera_set_render_type"] = (f, w) =>
            {
                var cam = f.ObjWith<Camera>();
                return () => CameraTools.SetRenderType(cam, "Overlay");
            },
            ["camera_set_stack"] = (f, w) =>
            {
                var cam = f.ObjWith<Camera>("stackBase");
                var hud = f.ObjWith<Camera>("stackHud");
                AssertSuccess(CameraTools.SetRenderType(hud, "Overlay"));
                var path = Maxymum.Mcp.Editor.Unity.GameObjectPath.ToPath(hud.gameObject);
                return () => CameraTools.SetStack(cam, new[] { path });
            },
            ["camera_set_properties"] = (f, w) =>
            {
                var cam = f.ObjWith<Camera>();
                return () => CameraTools.SetProperties(cam, fieldOfView: 42f, nearClipPlane: 0.05f);
            },
            ["camera_set_target_texture"] = (f, w) =>
            {
                var cam = f.ObjWith<Camera>();
                var rt = f.Trash(new RenderTexture(32, 32, 0));
                return () => CameraTools.SetTargetTexture(cam, rt);
            },

            ["cinemachine_create_vcam"] = (f, w) =>
                () => CinemachineTools.CreateVcam("__undoProbeVcam"),
            ["cinemachine_set_priority"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamPriority");
                return () => CinemachineTools.SetPriority(path, 77);
            },
            ["cinemachine_set_target"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamTarget");
                var target = f.Obj("followMe");
                return () => CinemachineTools.SetTarget(path, f.PathOfPublic(target), "Follow");
            },
            ["cinemachine_set_lens"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamLens");
                return () => CinemachineTools.SetLens(path, fieldOfView: 33f);
            },
            ["cinemachine_add_follow"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamFollow");
                return () => CinemachineTools.AddFollow(path);
            },
            ["cinemachine_add_rotation_composer"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamComposer");
                return () => CinemachineTools.AddRotationComposer(path);
            },
            ["cinemachine_add_component"] = (f, w) =>
            {
                var path = f.Vcam("__undoVcamComponent");
                return () => CinemachineTools.AddComponent(path, "Noise",
                    "CinemachineBasicMultiChannelPerlin");
            },

            ["component_add"] = (f, w) =>
            {
                var go = f.Obj();
                return () => ComponentTools.Add(f.PathOfPublic(go), "BoxCollider");
            },
            ["component_remove"] = (f, w) =>
            {
                var c = f.ObjWith<BoxCollider>();
                return () => ComponentTools.Remove(f.PathOfPublic(c.gameObject), "BoxCollider");
            },
            ["component_set_property"] = (f, w) =>
            {
                var c = f.ObjWith<BoxCollider>();
                return () => ComponentTools.SetProperty(f.PathOfPublic(c.gameObject), "BoxCollider",
                    "m_IsTrigger", JToken.FromObject(true));
            },
            ["component_set_array"] = (f, w) =>
            {
                var line = f.ObjWith<LineRenderer>();
                return () => ComponentTools.SetArray(f.PathOfPublic(line.gameObject), "LineRenderer",
                    "m_Positions", new JArray
                    {
                        new JObject { ["x"] = 0f, ["y"] = 0f, ["z"] = 0f },
                        new JObject { ["x"] = 1f, ["y"] = 2f, ["z"] = 3f },
                    });
            },
            ["component_set_properties"] = (f, w) =>
            {
                var c = f.ObjWith<BoxCollider>();
                return () => ComponentTools.SetProperties(f.PathOfPublic(c.gameObject),
                    "BoxCollider", new JObject { ["m_IsTrigger"] = true });
            },
            ["component_set_enabled"] = (f, w) =>
            {
                var c = f.ObjWith<BoxCollider>();
                return () => ComponentTools.SetEnabled(f.PathOfPublic(c.gameObject), "BoxCollider", false);
            },

            ["event_add_listener"] = (f, w) =>
            {
                var btn = f.ObjWith<Button>("Btn");
                var target = f.Obj("Target");
                return () => EventTools.AddListener(
                    f.PathOfPublic(btn.gameObject), "Button", "onClick",
                    f.PathOfPublic(target), "GameObject", "SetActive", JToken.FromObject(false));
            },
            ["event_remove_listener"] = (f, w) =>
            {
                var btn = f.ArrangeWiredButton();
                return () => EventTools.RemoveListener(f.PathOfPublic(btn), "Button", "onClick", 0);
            },
            ["event_set_listener_state"] = (f, w) =>
            {
                var btn = f.ArrangeWiredButton();
                return () => EventTools.SetListenerState(f.PathOfPublic(btn), "Button", "onClick", 0, "Off");
            },

            ["gameobject_create"] = (f, w) => () => GameObjectTools.Create("kid", f._root),
            ["gameobject_create_primitive"] = (f, w) =>
                () => GameObjectTools.CreatePrimitive("Cube", "cube", f._root),
            ["gameobject_destroy"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.Destroy(go);
            },
            ["gameobject_duplicate"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.Duplicate(go);
            },
            ["gameobject_rename"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.Rename(go, "renamed");
            },
            ["gameobject_reparent"] = (f, w) =>
            {
                var go = f.Obj("mover");
                var newParent = f.Obj("newParent");
                return () => GameObjectTools.Reparent(go, newParent);
            },
            ["gameobject_set_active"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.SetActive(go, false);
            },
            ["gameobject_set_layer"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.SetLayer(go, "UI");
            },
            ["gameobject_set_static"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.SetStatic(go, true);
            },
            ["gameobject_set_static_flags"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.SetStaticFlags(go, contributeGI: true, batchingStatic: true);
            },
            ["gameobject_set_tag"] = (f, w) =>
            {
                var go = f.Obj();
                return () => GameObjectTools.SetTag(go, "Player");
            },

            ["lighting_create"] = (f, w) => () => LightingTools.Create("Point", "__undoProbeLight"),
            ["lighting_set_color"] = (f, w) =>
            {
                var light = f.ObjWith<Light>();
                return () => LightingTools.SetColor(light, 1f, 0f, 0f);
            },
            ["lighting_set_intensity"] = (f, w) =>
            {
                var light = f.ObjWith<Light>();
                return () => LightingTools.SetIntensity(light, 5.5f);
            },
            ["lighting_set_range"] = (f, w) =>
            {
                var light = f.ObjWith<Light>();
                light.type = LightType.Point;
                return () => LightingTools.SetRange(light, 12.5f);
            },
            ["lighting_add_light_probe_group"] = (f, w) =>
                () => LightingTools.AddLightProbeGroup(0, 0, 0, 2, 2, 2, name: "__undoProbeGroup"),
            ["lighting_add_reflection_probe"] = (f, w) =>
                () => LightingTools.AddReflectionProbe(0, 0, 0, name: "__undoReflProbe"),

            ["lodgroup_set_lods"] = (f, w) =>
            {
                var host = f.Obj("LodHost");
                var group = host.AddComponent<LODGroup>();
                var a = GameObject.CreatePrimitive(PrimitiveType.Cube);
                a.name = "LOD0";
                a.transform.SetParent(host.transform, false);
                var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                b.name = "LOD1";
                b.transform.SetParent(host.transform, false);
                var lods = new JArray
                {
                    new JObject { ["screenRelativeHeight"] = 0.6f, ["rendererPaths"] = new JArray(f.PathOfPublic(a)) },
                    new JObject { ["screenRelativeHeight"] = 0.2f, ["rendererPaths"] = new JArray(f.PathOfPublic(b)) },
                };
                return () => ModelImportTools.SetLods(group, lods);
            },

            // Materials are assets, which a scene walk cannot see, so they are watched.
            ["material_assign"] = (f, w) =>
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(f._root.transform, false);
                var renderer = cube.GetComponent<MeshRenderer>();
                var mat = f.NewMaterial("assign");
                w.Add(mat);
                return () => MaterialTools.Assign(renderer, mat);
            },
            ["material_set_color"] = (f, w) =>
            {
                var mat = f.NewMaterial("color");
                w.Add(mat);
                return () => MaterialTools.SetColor(mat, "_Color", 1f, 0f, 0f);
            },
            ["material_set_float"] = (f, w) =>
            {
                var mat = f.NewMaterial("float");
                w.Add(mat);
                return () => MaterialTools.SetFloat(mat, "_Glossiness", 0.75f);
            },
            ["material_set_keyword"] = (f, w) =>
            {
                var mat = f.NewMaterial("keyword");
                w.Add(mat);
                return () => MaterialTools.SetKeyword(mat, "_EMISSION", true);
            },
            ["material_set_properties"] = (f, w) =>
            {
                var mat = f.NewMaterial("preview");
                w.Add(mat);
                return () => MaterialTools.SetProperties(mat,
                    new JObject { ["_Glossiness"] = 0.25f });
            },
            ["material_set_shader"] = (f, w) =>
            {
                var mat = f.NewMaterial("shader");
                w.Add(mat);
                return () => MaterialTools.SetShader(mat, "Unlit/Color");
            },
            ["material_set_texture"] = (f, w) =>
            {
                var mat = f.NewMaterial("texture");
                w.Add(mat);
                var tex = f.Trash(new Texture2D(4, 4));
                return () => MaterialTools.SetTexture(mat, "_MainTex", tex);
            },

            ["navmesh_add_agent"] = (f, w) =>
            {
                var go = f.Obj();
                return () => NavigationTools.AddAgent(go);
            },
            ["navmesh_add_obstacle"] = (f, w) =>
            {
                var go = f.Obj();
                return () => NavigationTools.AddObstacle(go);
            },

            ["particle_create"] = (f, w) =>
                () => ParticleSystemTools.Create("__undoProbeParticles", parent: f._root),
            ["particle_set_module"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                return () => ParticleSystemTools.SetModule(go, "noise", new JObject { ["enabled"] = true, ["strength.scalar"] = 0.25 });
            },
            ["particle_set_renderer"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                return () => ParticleSystemTools.SetRenderer(go, renderMode: "Stretch");
            },
            ["particle_set_main"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                return () => ParticleSystemTools.SetMain(go, startLifetime: 3.5f, maxParticles: 250);
            },
            ["particle_set_emission"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                return () => ParticleSystemTools.SetEmission(go, enabled: true, rateOverTime: 42f);
            },
            ["particle_set_shape"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                return () => ParticleSystemTools.SetShape(go, "Sphere", radius: 2.5f);
            },
            ["particle_set_color_over_lifetime"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                var colorKeys = new JArray
                {
                    new JObject { ["time"] = 0f, ["r"] = 1f, ["g"] = 0f, ["b"] = 0f },
                    new JObject { ["time"] = 1f, ["r"] = 0f, ["g"] = 0f, ["b"] = 1f },
                };
                var alphaKeys = new JArray
                {
                    new JObject { ["time"] = 0f, ["alpha"] = 1f },
                    new JObject { ["time"] = 1f, ["alpha"] = 0f },
                };
                return () => ParticleSystemTools.SetColorOverLifetime(go, colorKeys, alphaKeys);
            },
            ["particle_set_size_over_lifetime"] = (f, w) =>
            {
                var go = f.ArrangeParticles();
                var curve = new JArray
                {
                    new JObject { ["time"] = 0f, ["value"] = 0f },
                    new JObject { ["time"] = 1f, ["value"] = 1f },
                };
                return () => ParticleSystemTools.SetSizeOverLifetime(go, curve, 2f);
            },

            ["physics2d_add_collider"] = (f, w) =>
            {
                var go = f.Obj();
                return () => Physics2DTools.AddCollider(go, "Box");
            },
            ["physics2d_add_joint"] = (f, w) =>
            {
                var go = f.Obj();
                return () => Physics2DTools.AddJoint(go, "Hinge");
            },
            ["physics2d_add_rigidbody"] = (f, w) =>
            {
                var go = f.Obj();
                return () => Physics2DTools.AddRigidbody(go);
            },
            ["physics2d_set_collider_material"] = (f, w) =>
            {
                var go = f.ObjWith<BoxCollider2D>().gameObject;
                var path = f._scratch + "/undoPhysics2D" + System.Guid.NewGuid().ToString("N") + ".physicsMaterial2D";
                AssertSuccess(Physics2DTools.CreateMaterial(path));
                return () => Physics2DTools.SetColliderMaterial(go, path);
            },
            ["physics3d_add_collider"] = (f, w) =>
            {
                var go = f.Obj();
                return () => PhysicsTools.AddCollider(go, "Box");
            },
            ["physics3d_add_rigidbody"] = (f, w) =>
            {
                var go = f.Obj();
                return () => PhysicsTools.AddRigidbody(go);
            },
            ["physics3d_add_joint"] = (f, w) =>
            {
                var go = f.Obj();
                return () => PhysicsTools.AddJoint(go, "Hinge");
            },
            ["physics3d_set_collider_material"] = (f, w) =>
            {
                var go = f.ObjWith<BoxCollider>().gameObject;
                var path = f._scratch + "/undoPhysics" + System.Guid.NewGuid().ToString("N") + ".physicMaterial";
                AssertSuccess(PhysicsTools.CreateMaterial(path));
                return () => PhysicsTools.SetColliderMaterial(go, path);
            },

            ["prefab_instantiate"] = (f, w) =>
            {
                var prefab = f.ArrangePrefabAsset("instantiate");
                return () => PrefabTools.Instantiate(prefab, f._root);
            },
            ["prefab_revert_property_override"] = (f, w) =>
            {
                var prefab = f.ArrangePrefabAsset("revert");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, f._root.transform);
                // Set through SerializedObject so the prefab system records a real override.
                var so = new SerializedObject(instance.GetComponent<BoxCollider>());
                so.FindProperty("m_IsTrigger").boolValue = true;
                so.ApplyModifiedPropertiesWithoutUndo();
                return () => PrefabTools.RevertPropertyOverride(instance, "m_IsTrigger", "BoxCollider");
            },

            ["probuilder_create_shape"] = (f, w) =>
                () => ProBuilderTools.CreateShape("cube", "__undoProbeShape"),
            ["probuilder_extrude"] = (f, w) =>
            {
                var path = f.ArrangeProBuilderCube("extrude");
                return () => ProBuilderTools.Extrude(path, 0.5f, new[] { 0 });
            },
            ["probuilder_subdivide"] = (f, w) =>
            {
                var path = f.ArrangeProBuilderCube("subdivide");
                return () => ProBuilderTools.Subdivide(path, new[] { 0 });
            },
            ["probuilder_merge_faces"] = (f, w) =>
            {
                var path = f.ArrangeProBuilderCube("merge");
                return () => ProBuilderTools.MergeFaces(path, new[] { 0, 1 });
            },

            ["scene_move_game_object"] = (f, w) =>
            {
                var target = f.OpenSceneBeside("undoMoveTarget");
                // Only a root object can move between scenes. The probe is made after the copy, so the copy holds no duplicate of it.
                var probe = f.Trash(new GameObject("__undoMoveProbe"));
                return () => SceneTools.MoveGameObject(probe, target.name);
            },

            ["scriptableobject_set_property"] = (f, w) =>
            {
                var path = f._scratch + "/undoSo.asset";
                AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));
                var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
                Assert.IsNotNull(so, "arrangement failed: no ScriptableObject at " + path);
                w.Add(so);
                return () => ScriptableObjectTools.SetProperty(so, "health", JToken.FromObject(99));
            },

            ["splines_create_container"] = (f, w) =>
            {
                var go = f.Obj("SplineHost");
                return () => SplinesTools.CreateContainer(f.PathOfPublic(go));
            },
            ["splines_add_knot"] = (f, w) =>
            {
                var path = f.ArrangeSpline("add");
                return () => SplinesTools.AddKnot(path, new Vector3(1, 2, 3));
            },
            ["splines_insert_knot"] = (f, w) =>
            {
                var path = f.ArrangeSpline("insert", knots: 2);
                return () => SplinesTools.InsertKnot(path, 1, new Vector3(5, 5, 5));
            },
            ["splines_remove_knot"] = (f, w) =>
            {
                var path = f.ArrangeSpline("remove", knots: 2);
                return () => SplinesTools.RemoveKnot(path, 1);
            },
            ["splines_set_tangent"] = (f, w) =>
            {
                var path = f.ArrangeSpline("tangent", knots: 2);
                return () => SplinesTools.SetTangent(path, 0, new Vector3(1, 0, 0), new Vector3(0, 0, 1));
            },
            ["splines_close"] = (f, w) =>
            {
                var path = f.ArrangeSpline("close", knots: 3);
                return () => SplinesTools.Close(path, true);
            },

            ["textmeshpro_create_text"] = (f, w) =>
                () => TextMeshProTools.CreateText(f.PathOfPublic(f._root), "hello", "__undoTmp"),
            ["textmeshpro_set_text"] = (f, w) =>
            {
                var path = f.ArrangeTmp("setText");
                return () => TextMeshProTools.SetText(path, "changed");
            },
            ["textmeshpro_set_style"] = (f, w) =>
            {
                var path = f.ArrangeTmp("setStyle");
                return () => TextMeshProTools.SetStyle(path, fontSize: 72f, bold: true);
            },
            ["textmeshpro_set_font_asset"] = (f, w) =>
            {
                var path = f.ArrangeTmp("setFont");
                var fontPath = f.CopyTmpFont("undoFont");
                return () => TextMeshProTools.SetFontAsset(path, fontPath);
            },

            ["tilemap_create"] = (f, w) =>
                () => TilemapTools.Create("__undoGrid", "__undoTilemap", f._root),
            ["tilemap_set_tile"] = (f, w) =>
            {
                var tm = f.ArrangeTilemap();
                var tile = f.ArrangeTile("one");
                return () => TilemapTools.SetTile(tm, tile, 2, 3);
            },
            ["tilemap_set_tiles"] = (f, w) =>
            {
                var tm = f.ArrangeTilemap();
                var tile = f.ArrangeTile("many");
                var tiles = new JArray
                {
                    new JObject { ["x"] = 0, ["y"] = 0, ["tilePath"] = tile },
                    new JObject { ["x"] = 1, ["y"] = 1, ["tilePath"] = tile },
                };
                return () => TilemapTools.SetTiles(tm, tiles);
            },
            ["tilemap_box_fill"] = (f, w) =>
            {
                var tm = f.ArrangeTilemap();
                var tile = f.ArrangeTile("fill");
                return () => TilemapTools.BoxFill(tm, tile, 0, 0, 2, 2);
            },
            ["tilemap_clear"] = (f, w) =>
            {
                var tm = f.ArrangeTilemap();
                var tile = f.ArrangeTile("clear");
                AssertSuccess(TilemapTools.SetTile(tm, tile, 1, 1));
                return () => TilemapTools.Clear(tm);
            },

            ["timeline_set_binding"] = (f, w) =>
            {
                var assetPath = f._scratch + "/undoTimeline.playable";
                AssertSuccess(TimelineTools.Create(assetPath));
                AssertSuccess(TimelineTools.AddTrack(assetPath, "Animation", "Anim"));

                var host = f.Obj("DirectorHost");
                var directorType = ToolHelpers.FindType("UnityEngine.Playables.PlayableDirector");
                Assert.IsNotNull(directorType, "arrangement failed: Timeline not installed");
                var director = host.AddComponent(directorType);
                directorType.GetProperty("playableAsset")
                    .SetValue(director, AssetDatabase.LoadMainAssetAtPath(assetPath));

                var target = f.Obj("BindTarget");
                return () => TimelineTools.SetBinding(f.PathOfPublic(host), "Anim", target);
            },

            ["transform_set"] = (f, w) =>
            {
                var go = f.Obj();
                return () => TransformTools.Set(go.transform, position: new Vector3(3, 4, 5));
            },
            ["transform_look_at"] = (f, w) =>
            {
                var go = f.Obj();
                return () => TransformTools.LookAt(go.transform, 10f, 0f, 10f);
            },
            ["transform_place_on_surface"] = (f, w) =>
            {
                var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
                floor.name = "floor";
                floor.transform.SetParent(f._root.transform, false);
                floor.transform.position = new Vector3(500, 0, 500);

                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "dropMe";
                cube.transform.SetParent(f._root.transform, false);
                cube.transform.position = new Vector3(500, 3, 500);
                return () => TransformTools.PlaceOnSurface(cube.transform);
            },

            ["vfx_set_property"] = (f, w) =>
            {
                var effect = f.ArrangeVfx();
                return () => VfxTools.SetProperty(effect, "PositionCount", new JValue(effect.GetInt("PositionCount") + 3));
            },
            ["vfx_reset_property"] = (f, w) =>
            {
                var effect = f.ArrangeVfx();
                // An override made before the snapshot gives the reset something to undo.
                AssertSuccess(VfxTools.SetProperty(effect, "PositionCount", new JValue(effect.GetInt("PositionCount") + 3)));
                return () => VfxTools.ResetProperty(effect, "PositionCount");
            },

            ["volume_create"] = (f, w) =>
                () => VolumeTools.CreateVolume(name: "__undoProbeVolume", gameObject: f._root),
        };

        // Arrangements that more than one recipe needs

        internal string PathOfPublic(GameObject go) => PathOf(go);

        private GameObject ArrangeWiredButton()
        {
            var btn = ObjWith<Button>("Btn");
            var target = Obj("Target");
            AssertSuccess(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive", JToken.FromObject(false)));
            return btn.gameObject;
        }

        // Public API cannot author a VFX graph, so this copies the Lightning sample, which exposes the Int32 PositionCount.
        private UnityEngine.VFX.VisualEffect ArrangeVfx()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.unity.visualeffectgraph");
            if (package == null) Assert.Ignore("VFX Graph not installed");
            var graph = _scratch + "/Lightning.vfx";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.VFX.VisualEffectAsset>(graph) == null)
            {
                System.IO.File.Copy(
                    System.IO.Path.Combine(package.resolvedPath, "Samples~", "VFXGraphAdditions", "VFX", "Lightning.vfx"),
                    System.IO.Path.GetFullPath(graph), overwrite: true);
                AssetDatabase.ImportAsset(graph, ImportAssetOptions.ForceSynchronousImport);
            }
            var effect = Obj("Vfx").AddComponent<UnityEngine.VFX.VisualEffect>();
            effect.visualEffectAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.VFX.VisualEffectAsset>(graph);
            return effect;
        }

        private GameObject ArrangeParticles()
        {
            var go = Obj("Particles");
            go.AddComponent<ParticleSystem>();
            return go;
        }

        private GameObject ArrangePrefabAsset(string name)
        {
            var src = Obj("prefabSrc");
            src.AddComponent<BoxCollider>();
            var path = _scratch + "/" + name + ".prefab";
            AssertSuccess(PrefabTools.Create(src, path));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.IsNotNull(prefab, "arrangement failed: no prefab at " + path);
            return prefab;
        }

        private string ArrangeProBuilderCube(string name)
        {
            var json = ParseJson(ProBuilderTools.CreateShape("cube", "__undoPb" + name));
            var path = json["path"]?.Value<string>() ?? ("__undoPb" + name);
            var go = GameObject.Find(path);
            Assert.IsNotNull(go, "arrangement failed: no ProBuilder mesh at " + path);
            Trash(go);
            return path;
        }

        private string ArrangeSpline(string name, int knots = 1)
        {
            var host = Obj("Spline" + name);
            var path = PathOf(host);
            AssertSuccess(SplinesTools.CreateContainer(path));
            for (var i = 0; i < knots; i++)
                AssertSuccess(SplinesTools.AddKnot(path, new Vector3(i, 0, 0)));
            return path;
        }

        private string ArrangeTmp(string name)
        {
            var json = ParseJson(TextMeshProTools.CreateText(PathOf(_root), "start", "__undoTmp" + name));
            var path = json["path"]?.Value<string>();
            Assert.IsNotNull(path, "arrangement failed: create_text returned no path");
            return path;
        }

        // A copy of a font the project already has gives a TMP component a second font to switch to.
        private string CopyTmpFont(string name)
        {
            var fontGuids = AssetDatabase.FindAssets("t:TMP_FontAsset");
            Assert.IsNotEmpty(fontGuids, "arrangement failed: the project has no TMP font asset");
            var sourcePath = AssetDatabase.GUIDToAssetPath(fontGuids[0]);
            var copyPath = _scratch + "/" + name + ".asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(sourcePath, copyPath), "arrangement failed: could not copy " + sourcePath);
            return copyPath;
        }

        /// <summary>Opens a saved copy of the active scene beside it, and the active scene stays active. TearDown closes the copy.</summary>
        private UnityEngine.SceneManagement.Scene OpenSceneBeside(string name)
        {
            // Unity refuses a new additive scene beside an untitled one, so this opens a saved copy additively.
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var path = _scratch + "/" + name + ".unity";
            Assert.IsTrue(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(active, path, saveAsCopy: true),
                "arrangement failed: could not save a copy of the active scene");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Additive);
            _openedScenes.Add(scene);
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);
            return scene;
        }

        private Tilemap ArrangeTilemap()
        {
            var json = ParseJson(TilemapTools.Create("__undoGrid", "__undoTilemap", _root));
            var path = json["tilemapPath"]?.Value<string>();
            Assert.IsNotNull(path, "arrangement failed: tilemap_create returned no tilemapPath");
            var go = GameObject.Find(path);
            Assert.IsNotNull(go, "arrangement failed: no tilemap at " + path);
            var tm = go.GetComponent<Tilemap>();
            Assert.IsNotNull(tm, "arrangement failed: no Tilemap component at " + path);
            return tm;
        }

        private string ArrangeTile(string name)
        {
            var path = _scratch + "/tile_" + name + ".asset";
            var tile = ScriptableObject.CreateInstance<Tile>();
            AssetDatabase.CreateAsset(tile, path);
            return path;
        }
    }
}
