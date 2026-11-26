// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that change model import settings, extract embedded materials, define clips and set LODGroup levels.</summary>
    [McpToolGroup("Model")]
    internal static class ModelImportTools
    {
        [McpTool("model_set_import_settings",
            "Update ModelImporter settings: scale, normals/tangents, mesh compression, read/write, colliders, rig, cameras/lights, material import mode. Omit field to leave unchanged.",
            RequiresApproval = true)]
        public static object SetImportSettings(
            [McpDescription("Model asset path, e.g. 'Assets/Models/Cube.fbx'")] string path,
            [McpDescription("Global import scale factor")] float? globalScale = null,
            [McpDescription("Apply the file's own unit scale")] bool? useFileScale = null,
            [McpDescription("'None', 'Import', 'Calculate'")] string importNormals = null,
            [McpDescription("'None', 'Import', 'CalculateLegacy', 'CalculateLegacyWithSplitTangents', 'CalculateMikk'")] string importTangents = null,
            [McpDescription("'Off', 'Low', 'Medium', 'High'")] string meshCompression = null,
            [McpDescription("CPU-readable meshes (read/write)")] bool? isReadable = null,
            [McpDescription("Add a MeshCollider to every imported mesh")] bool? generateColliders = null,
            [McpDescription("Import blend shapes")] bool? importBlendShapes = null,
            [McpDescription("Rig type: 'None', 'Legacy', 'Generic', 'Human' (alias 'Humanoid')")] string animationType = null,
            [McpDescription("'NoAvatar', 'CreateFromThisModel', 'CopyFromOther'")] string avatarSetup = null,
            Avatar sourceAvatar = null,
            [McpDescription("Import cameras from the file")] bool? importCameras = null,
            [McpDescription("Import lights from the file")] bool? importLights = null,
            [McpDescription("'None', 'ImportStandard', 'ImportViaMaterialDescription'")] string materialImportMode = null)
        {
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "a model file (FBX, OBJ, DAE, BLEND, 3DS)",
                    hint: $"Pass the path of a model file; call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Model' for the ones in the project.");

            // Parse every value first, or a partial change leaves the importer dirty for the next reimport.
            McpToolResult bad = null;
            T? Parse<T>(string value, string name, System.Collections.Generic.IEnumerable<string> allowed = null) where T : struct
            {
                if (value == null || bad != null) return null;
                if (System.Enum.TryParse<T>(value, ignoreCase: true, result: out var v)) return v;
                bad = ToolError.InvalidArgument(name, value, allowed: allowed ?? System.Enum.GetNames(typeof(T)), hint: "nothing was changed.");
                return null;
            }
            var normals = Parse<ModelImporterNormals>(importNormals, "importNormals");
            var tangents = Parse<ModelImporterTangents>(importTangents, "importTangents");
            var compression = Parse<ModelImporterMeshCompression>(meshCompression, "meshCompression");
            // The Inspector says "Humanoid" where the enum says Human.
            var rig = Parse<ModelImporterAnimationType>(
                animationType != null && animationType.Equals("Humanoid", System.StringComparison.OrdinalIgnoreCase) ? nameof(ModelImporterAnimationType.Human) : animationType,
                "animationType", System.Enum.GetNames(typeof(ModelImporterAnimationType)).Append("Humanoid"));
            var avatar = Parse<ModelImporterAvatarSetup>(avatarSetup, "avatarSetup");
            var materials = Parse<ModelImporterMaterialImportMode>(materialImportMode, "materialImportMode");
            if (bad != null) return bad;

            if (globalScale.HasValue) importer.globalScale = globalScale.Value;
            if (useFileScale.HasValue) importer.useFileScale = useFileScale.Value;
            if (normals.HasValue) importer.importNormals = normals.Value;
            if (tangents.HasValue) importer.importTangents = tangents.Value;
            if (compression.HasValue) importer.meshCompression = compression.Value;
            if (isReadable.HasValue) importer.isReadable = isReadable.Value;
            if (generateColliders.HasValue) importer.addCollider = generateColliders.Value;
            if (importBlendShapes.HasValue) importer.importBlendShapes = importBlendShapes.Value;
            if (rig.HasValue) importer.animationType = rig.Value;
            if (avatar.HasValue) importer.avatarSetup = avatar.Value;
            // The importer reads sourceAvatar only when avatarSetup is CopyFromOther.
            if (sourceAvatar != null) importer.sourceAvatar = sourceAvatar;
            if (importCameras.HasValue) importer.importCameras = importCameras.Value;
            if (importLights.HasValue) importer.importLights = importLights.Value;
            if (materials.HasValue) importer.materialImportMode = materials.Value;

            importer.SaveAndReimport();

            return new
            {
                assetPath = path,
                globalScale = importer.globalScale,
                useFileScale = importer.useFileScale,
                importNormals = importer.importNormals,
                importTangents = importer.importTangents,
                meshCompression = importer.meshCompression,
                isReadable = importer.isReadable,
                generateColliders = importer.addCollider,
                importBlendShapes = importer.importBlendShapes,
                animationType = importer.animationType,
                avatarSetup = importer.avatarSetup,
                sourceAvatar = importer.sourceAvatar != null ? AssetDatabase.GetAssetPath(importer.sourceAvatar) : null,
                importCameras = importer.importCameras,
                importLights = importer.importLights,
                materialImportMode = importer.materialImportMode
            };
        }

        [McpTool("model_extract_materials",
            "Extract a model's embedded materials into standalone .mat assets (default '<modelFolder>/Materials') and remap the model to use them.",
            RequiresApproval = true)]
        public static object ExtractMaterials(
            [McpDescription("Model asset path, e.g. 'Assets/Models/Cube.fbx'")] string path,
            [McpDescription("Destination folder for .mat files; default '<modelFolder>/Materials'")] string destinationFolder = null)
        {
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "a model file (FBX, OBJ, DAE, BLEND, 3DS)",
                    hint: $"Pass the path of a model file; call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Model' for the ones in the project.");
            if (importer.materialImportMode == ModelImporterMaterialImportMode.None)
                return ToolError.Conflict(
                    $"Material import is disabled (materialImportMode=None) on '{path}' — there are no embedded materials to extract",
                    hint: "enable it first via model_set_import_settings (materialImportMode='ImportStandard')");

            var folder = destinationFolder;
            if (string.IsNullOrEmpty(folder))
            {
                var modelFolder = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
                folder = modelFolder + "/Materials";
            }
            var folderError = EnsureFolder(folder);
            if (folderError != null) return folderError;

            var extracted = new List<string>();
            var failures = new JArray();
            foreach (var material in AssetDatabase.LoadAllAssetsAtPath(path)
                         .OfType<Material>()
                         .Where(AssetDatabase.IsSubAsset))
            {
                var dest = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{material.name}.mat");
                var error = AssetDatabase.ExtractAsset(material, dest);
                if (string.IsNullOrEmpty(error))
                    extracted.Add(dest);
                else
                    failures.Add(new JObject { ["material"] = material.name, ["error"] = error });
            }

            if (extracted.Count > 0)
            {
                // ExtractAsset records a remap. Writing it and reimporting makes the model use the new materials.
                AssetDatabase.WriteImportSettingsIfDirty(path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            var result = new JObject
            {
                ["assetPath"] = path,
                ["destinationFolder"] = folder,
                ["count"] = extracted.Count,
                ["extracted"] = new JArray(extracted)
            };
            if (failures.Count > 0) result["failures"] = failures;
            if (extracted.Count == 0 && failures.Count == 0)
                result["note"] = "No embedded materials found";
            return result;
        }

        [McpTool("model_set_clip_animations",
            "Define/patch a model's animation clips. Matches by clip name, patching only the provided fields; unmatched entries are appended and require takeName. NOTE: when the importer has no clip list yet it is seeded from the default takes — that reset clears per-clip masks/curves.",
            RequiresApproval = true)]
        public static object SetClipAnimations(
            [McpDescription("Model asset path, e.g. 'Assets/Models/Hero.fbx'")] string path,
            [McpDescription("Clip entries: [{name, takeName?, firstFrame?, lastFrame?, loopTime?, loopPose?}]. Omitted fields are left unchanged on matched clips")] JArray clips)
        {
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "a model file (FBX, OBJ, DAE, BLEND, 3DS)",
                    hint: $"Pass the path of a model file; call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Model' for the ones in the project.");
            if (clips == null || clips.Count == 0)
                return ToolError.InvalidArgument("clips", clips, hint: "provide at least one clip entry");

            var current = importer.clipAnimations;
            if (current == null || current.Length == 0)
                current = importer.defaultClipAnimations;
            if (current == null || current.Length == 0)
                return ToolError.Conflict($"Model has no animation takes: '{path}'",
                    hint: "the source file (FBX) must contain animation takes before clips can be defined");

            var list = current.ToList();
            for (var i = 0; i < clips.Count; i++)
            {
                if (!(clips[i] is JObject entry))
                    return ToolError.InvalidArgument($"clips[{i}]", clips[i],
                        hint: "each entry must be an object {name, takeName?, firstFrame?, ...}");
                var name = entry["name"]?.Value<string>();
                if (string.IsNullOrEmpty(name))
                    return ToolError.InvalidArgument($"clips[{i}].name", entry["name"],
                        hint: "every clip entry needs a name");

                var clip = list.FirstOrDefault(c => c.name == name);
                if (clip == null)
                {
                    var takeName = entry["takeName"]?.Value<string>();
                    if (string.IsNullOrEmpty(takeName))
                        return ToolError.InvalidArgument(
                            $"clips[{i}] ('{name}') matches no existing clip and has no takeName",
                            hint: "new clips must name their source take via takeName");
                    clip = new ModelImporterClipAnimation { name = name, takeName = takeName };
                    list.Add(clip);
                }
                else if (HasValue(entry, "takeName"))
                {
                    clip.takeName = entry["takeName"].Value<string>();
                }

                if (HasValue(entry, "firstFrame")) clip.firstFrame = entry["firstFrame"].Value<float>();
                if (HasValue(entry, "lastFrame")) clip.lastFrame = entry["lastFrame"].Value<float>();
                if (HasValue(entry, "loopTime")) clip.loopTime = entry["loopTime"].Value<bool>();
                if (HasValue(entry, "loopPose")) clip.loopPose = entry["loopPose"].Value<bool>();
            }

            importer.clipAnimations = list.ToArray();
            importer.SaveAndReimport();

            return new
            {
                assetPath = path,
                clipCount = list.Count,
                clips = list.Select(c => new
                {
                    c.name,
                    c.takeName,
                    c.firstFrame,
                    c.lastFrame,
                    c.loopTime,
                    c.loopPose
                }).ToList()
            };
        }

        // LOD groups

        [McpTool("lodgroup_get_lods",
            "Report a LODGroup's levels: screen-relative transition heights + renderer paths per level.")]
        public static object GetLods(LODGroup lodGroup)
        {
            return SerializeLodGroup(lodGroup);
        }

        // Lost: the levels it replaces, with their renderer assignments.
        [McpTool("lodgroup_set_lods",
            "Replace a LODGroup's levels. lods ordered LOD0-first with strictly descending screenRelativeHeight (0-1); each level lists renderer GameObject hierarchy paths.",
            RequiresApproval = true, Undoable = true, SceneOnly = true,
            Effect = McpToolEffect.Mutates)]
        public static object SetLods(
            LODGroup lodGroup,
            [McpDescription("Levels LOD0 first: [{screenRelativeHeight (0-1, strictly descending), rendererPaths:[GameObject hierarchy paths]}]")] JArray lods,
            [McpDescription("Recalculate the LODGroup bounds after assignment")] bool recalculateBounds = true)
        {
            if (lods == null || lods.Count == 0)
                return ToolError.InvalidArgument("lods", lods, hint: "provide at least one LOD level");

            var newLods = new LOD[lods.Count];
            var previousHeight = float.MaxValue;
            for (var i = 0; i < lods.Count; i++)
            {
                if (!(lods[i] is JObject entry))
                    return ToolError.InvalidArgument($"lods[{i}]", lods[i],
                        hint: "each level must be an object {screenRelativeHeight, rendererPaths}");
                var heightToken = entry["screenRelativeHeight"];
                if (heightToken == null || heightToken.Type == JTokenType.Null)
                    return ToolError.InvalidArgument($"lods[{i}].screenRelativeHeight", null,
                        hint: "every level needs a screenRelativeHeight (0-1)");
                var height = heightToken.Value<float>();
                if (height < 0f || height > 1f)
                    return ToolError.InvalidArgument($"lods[{i}].screenRelativeHeight", height,
                        hint: "must be within 0-1");
                if (height >= previousHeight)
                    return ToolError.InvalidArgument(
                        $"lods[{i}].screenRelativeHeight ({height}) must be strictly descending (previous level: {previousHeight})",
                        hint: "order levels LOD0 first, with each transition height below the previous one");
                previousHeight = height;

                var renderers = new List<Renderer>();
                if (entry["rendererPaths"] is JArray rendererPaths)
                {
                    foreach (var pathToken in rendererPaths)
                    {
                        var path = pathToken?.Value<string>();
                        var go = ToolHelpers.FindGameObjectByPath(path);
                        var renderer = go != null ? go.GetComponent<Renderer>() : null;
                        if (renderer == null)
                            return ToolError.NotFound($"Renderer for lods[{i}]", path,
                                hint: "each rendererPaths entry must be the hierarchy path of a GameObject with a Renderer");
                        renderers.Add(renderer);
                    }
                }
                newLods[i] = new LOD(height, renderers.ToArray());
            }

            Undo.RecordObject(lodGroup, "Set LODs");
            lodGroup.SetLODs(newLods);
            if (recalculateBounds) lodGroup.RecalculateBounds();

            return SerializeLodGroup(lodGroup);
        }

        // Helpers

        static object SerializeLodGroup(LODGroup lodGroup)
        {
            return new
            {
                path = ToolHelpers.GameObjectToPath(lodGroup.gameObject),
                lodCount = lodGroup.lodCount,
                fadeMode = lodGroup.fadeMode,
                levels = lodGroup.GetLODs().Select(lod => new
                {
                    screenRelativeTransitionHeight = lod.screenRelativeTransitionHeight,
                    renderers = (lod.renderers ?? System.Array.Empty<Renderer>())
                        .Where(r => r != null)
                        .Select(r => ToolHelpers.GameObjectToPath(r.gameObject))
                        .ToArray()
                }).ToList()
            };
        }

        static bool HasValue(JObject entry, string key)
        {
            var token = entry[key];
            return token != null && token.Type != JTokenType.Null;
        }

        /// <summary>Create any missing folders on an Assets path.</summary>
        static McpToolResult EnsureFolder(string folder)
        {
            var parts = folder.Replace('\\', '/').TrimEnd('/').Split('/');
            if (parts.Length == 0 || parts[0] != "Assets")
                return ToolError.InvalidArgument("destinationFolder", folder,
                    hint: "must be a project-relative folder under 'Assets/'");
            var current = parts[0];
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
            return null;
        }
    }
}
