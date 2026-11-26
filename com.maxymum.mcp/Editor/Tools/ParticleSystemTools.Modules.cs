// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read and write any particle module as serialized properties, under its ParticleSystem API name.</summary>
    internal static partial class ParticleSystemTools
    {
        // ParticleSystem API name -> the module's serialized property on the ParticleSystem.
        static Dictionary<string, string> Modules => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = "InitialModule", ["emission"] = "EmissionModule", ["shape"] = "ShapeModule",
            ["velocityOverLifetime"] = "VelocityModule", ["limitVelocityOverLifetime"] = "ClampVelocityModule",
            ["inheritVelocity"] = "InheritVelocityModule", ["lifetimeByEmitterSpeed"] = "LifetimeByEmitterSpeedModule",
            ["forceOverLifetime"] = "ForceModule", ["colorOverLifetime"] = "ColorModule", ["colorBySpeed"] = "ColorBySpeedModule",
            ["sizeOverLifetime"] = "SizeModule", ["sizeBySpeed"] = "SizeBySpeedModule",
            ["rotationOverLifetime"] = "RotationModule", ["rotationBySpeed"] = "RotationBySpeedModule",
            ["externalForces"] = "ExternalForcesModule", ["noise"] = "NoiseModule", ["collision"] = "CollisionModule",
            ["trigger"] = "TriggerModule", ["subEmitters"] = "SubModule", ["textureSheetAnimation"] = "UVModule",
            ["lights"] = "LightsModule", ["trails"] = "TrailModule", ["customData"] = "CustomDataModule",
        };

        [McpTool("List one particle module's settings (velocityOverLifetime, noise, collision, trails, textureSheetAnimation... any module) as property paths with values, one level at a time; pass a path as parentPath to list inside it, e.g. a curve. Paged.")]
        public static object GetModule(
            GameObject gameObject,
            [McpDescription("Module name as the ParticleSystem API has it, e.g. 'noise', 'trails', 'velocityOverLifetime'")] string module,
            [McpDescription("A property inside the module to list the children of, e.g. 'strength'; omit for the module's top level")] string parentPath = null,
            [McpDescription("Properties to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Properties to return")] [McpRange(1, 1000)] int limit = 200)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (!Modules.TryGetValue(module ?? "", out var serializedName))
                return ToolError.InvalidArgument("module", module, allowed: Modules.Keys);
            var all = new List<JObject>();
            using (var so = new SerializedObject(ps))
            {
                var root = so.FindProperty(serializedName);
                if (root == null) return ToolError.UnsupportedVersion("ParticleSystem", serializedName);
                var parent = string.IsNullOrEmpty(parentPath) ? root : root.FindPropertyRelative(parentPath);
                if (parent == null)
                    return ToolError.InvalidArgument("parentPath", parentPath, hint: $"Not a property of the {module} module. Call this tool without parentPath to list the module's properties.");
                var it = parent.Copy();
                var end = parent.GetEndProperty();
                for (var more = it.NextVisible(enterChildren: true); more && !SerializedProperty.EqualContents(it, end); more = it.NextVisible(enterChildren: false))
                    all.Add(new JObject
                    {
                        ["path"] = it.propertyPath.Substring(root.propertyPath.Length + 1),
                        ["type"] = it.propertyType.ToString(),
                        ["value"] = SerializedPropertyHelpers.ReadValue(it),
                        ["hasChildren"] = it.hasVisibleChildren,
                    });
            }
            var page = ToolPaging.Page(all, offset, limit);
            return new JObject
            {
                ["gameObject"] = GameObjectPath.ToPath(gameObject),
                ["module"] = module,
                ["parentPath"] = parentPath,
                ["totalCount"] = page.TotalCount,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["truncated"] = page.Truncated,
                ["properties"] = new JArray(page.Items),
            };
        }

        [McpTool("Set settings of any particle module by property path within it (from particle_get_module), e.g. {\"enabled\": true, \"strength.scalar\": 0.5} on 'noise'. Every value is checked first: one that does not fit changes nothing.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetModule(
            GameObject gameObject,
            [McpDescription("Module name as the ParticleSystem API has it, e.g. 'noise', 'trails', 'collision'")] string module,
            [McpDescription("Map of property path within the module to JSON value; same value shapes as component_set_property")] JObject properties)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (!Modules.TryGetValue(module ?? "", out var serializedName))
                return ToolError.InvalidArgument("module", module, allowed: Modules.Keys);
            if (properties == null || properties.Count == 0)
                return ToolError.InvalidArgument("properties", null, hint: "Pass at least one property path and value.");
            using (var so = new SerializedObject(ps))
            {
                var problems = new List<string>();
                foreach (var p in properties.Properties())
                {
                    var prop = so.FindProperty(serializedName + "." + p.Name);
                    if (prop == null) { problems.Add($"{p.Name}: the module has no such property"); continue; }
                    var problem = SerializedPropertyHelpers.ApplyValueToProperty(prop, p.Value);
                    if (problem != null) problems.Add($"{p.Name}: {problem}");
                }
                if (problems.Count > 0)
                    return ToolError.InvalidArgument($"Nothing was changed: {problems.Count} of the settings could not be set.",
                        hint: string.Join(" ", problems) + $" {ToolName.Of(typeof(ParticleSystemTools), nameof(GetModule))} lists the module's properties.");
                Undo.RecordObject(ps, $"Set {module} module");
                so.ApplyModifiedProperties();
            }
            return new { gameObject = GameObjectPath.ToPath(gameObject), module, changed = properties.Properties().Select(p => p.Name).ToList() };
        }

        [McpTool("Set what a ParticleSystem draws with: its material, its trail material and its render mode (Billboard, Stretch, HorizontalBillboard, VerticalBillboard, Mesh, None). Omit a field to leave it unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetRenderer(
            GameObject gameObject,
            [McpDescription("Material asset path")] string materialPath = null,
            [McpDescription("Material asset path for trails (the trails module)")] string trailMaterialPath = null,
            [McpDescription("Billboard, Stretch, HorizontalBillboard, VerticalBillboard, Mesh or None")] string renderMode = null)
        {
            if (!TryGetPs(gameObject, out _, out var err)) return err;
            var renderer = gameObject.GetComponent<ParticleSystemRenderer>();
            if (renderer == null) return ToolError.MissingComponent("ParticleSystemRenderer", GameObjectPath.ToPath(gameObject));
            Material material = null, trail = null;
            if (materialPath != null && (material = LoadMaterial(materialPath, out err)) == null) return err;
            if (trailMaterialPath != null && (trail = LoadMaterial(trailMaterialPath, out err)) == null) return err;
            ParticleSystemRenderMode mode = renderer.renderMode;
            if (renderMode != null && !Enum.TryParse(renderMode, true, out mode))
                return ToolError.InvalidArgument("renderMode", renderMode, allowed: Enum.GetNames(typeof(ParticleSystemRenderMode)));

            Undo.RecordObject(renderer, "Set particle renderer");
            if (material != null) renderer.sharedMaterial = material;
            if (trail != null) renderer.trailMaterial = trail;
            if (renderMode != null) renderer.renderMode = mode;
            return new
            {
                gameObject = GameObjectPath.ToPath(gameObject),
                material = renderer.sharedMaterial != null ? AssetDatabase.GetAssetPath(renderer.sharedMaterial) : null,
                trailMaterial = renderer.trailMaterial != null ? AssetDatabase.GetAssetPath(renderer.trailMaterial) : null,
                renderMode = renderer.renderMode.ToString(),
            };
        }

        static Material LoadMaterial(string path, out McpToolResult err)
        {
            err = null;
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
            {
                err = ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
                return null;
            }
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) err = ToolError.WrongAssetType(path, "a material");
            return material;
        }
    }
}
