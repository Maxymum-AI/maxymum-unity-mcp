// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Prefab")]
    internal static class PrefabTools
    {
        [McpTool("Create a prefab from a scene GameObject.", RequiresApproval = true, Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            GameObject gameObject,
            [McpDescription("Save path, e.g. 'Assets/Prefabs/MyPrefab.prefab'")] string path)
        {
            var precheck = CreatePrecheck(gameObject, path);
            if (precheck != null) return precheck;

            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            PrefabUtility.SaveAsPrefabAssetAndConnect(gameObject, path, InteractionMode.UserAction, out bool success);
            return success
                ? (object)$"Created prefab: {path} (scene object is now a connected prefab instance)"
                : ToolError.Conflict($"Failed to create prefab at: {path}",
                    hint: "ensure the target folder exists and the path ends in .prefab");
        }

        private static McpToolResult CreatePrecheck(GameObject gameObject, string path)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create prefab '{path}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            return null;
        }

        [McpTool("Save a prefab instance as a prefab VARIANT of its source prefab. The scene instance reconnects to the new variant; its current overrides become the variant's overrides.",
            RequiresApproval = true, Precheck = nameof(CreateVariantPrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateVariant(
            GameObject gameObject,
            [McpDescription("Save path for the variant, e.g. 'Assets/Prefabs/FastEnemy.prefab'")] string path)
        {
            var precheck = CreateVariantPrecheck(gameObject, path);
            if (precheck != null) return precheck;

            // Capture the base first. After saving, the instance's source is the new variant.
            var baseAsset = PrefabUtility.GetCorrespondingObjectFromSource(gameObject);
            var basePrefabPath = baseAsset != null ? AssetDatabase.GetAssetPath(baseAsset) : null;

            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            var variant = PrefabUtility.SaveAsPrefabAssetAndConnect(gameObject, path, InteractionMode.UserAction, out bool success);
            if (!success || variant == null)
                return ToolError.Conflict($"Failed to create prefab variant at: {path}",
                    hint: "ensure the target folder exists and the path ends in .prefab");

            return new
            {
                savePath = path,
                basePrefabPath,
                isVariant = PrefabUtility.GetPrefabAssetType(variant) == PrefabAssetType.Variant
            };
        }

        private static McpToolResult CreateVariantPrecheck(GameObject gameObject, string path)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject)
                || !PrefabUtility.IsAnyPrefabInstanceRoot(gameObject)
                || PrefabUtility.GetOutermostPrefabInstanceRoot(gameObject) != gameObject)
                return ToolError.Conflict($"Not the root of a prefab instance: {gameObject.name}",
                    hint: "prefab_create_variant needs a scene instance of the base prefab. prefab_instantiate the base prefab first, then save that instance as the variant.");
            return CreatePrecheck(gameObject, path);
        }

        [McpTool("Instantiate a prefab into the current scene. Coordinates are LOCAL to the parent (world when there is no parent); omit them to place the instance at the parent's origin.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Instantiate(
            [McpDescription("Prefab asset path")] GameObject prefab,
            [McpDescription("Parent hierarchy path. Omit for scene root.")] GameObject parent = null,
            [McpDescription("X position, local to the parent")] float x = 0,
            [McpDescription("Y position, local to the parent")] float y = 0,
            [McpDescription("Z position, local to the parent")] float z = 0)
        {
            var parentTransform = parent != null ? parent.transform : null;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parentTransform);

            // Set localPosition so an object under a parent lands relative to it.
            instance.transform.localPosition = new Vector3(x, y, z);

            Undo.RegisterCreatedObjectUndo(instance, $"Instantiate {prefab.name}");

            // Callers read result["path"] at the top level, so the info stays flat.
            var info = Newtonsoft.Json.Linq.JObject.FromObject(ToolHelpers.SerializeGameObjectInfo(instance));
            info["localPosition"] = new JObject
            {
                ["x"] = instance.transform.localPosition.x,
                ["y"] = instance.transform.localPosition.y,
                ["z"] = instance.transform.localPosition.z,
            };
            info["worldPosition"] = new JObject
            {
                ["x"] = instance.transform.position.x,
                ["y"] = instance.transform.position.y,
                ["z"] = instance.transform.position.z,
            };
            return info;
        }

        [McpTool("Get prefab status and override info for a GameObject (scene instance or prefab asset): instance status, prefab asset type, variant base, override counts.")]
        public static object GetInfo(GameObject gameObject)
        {
            var status = PrefabUtility.GetPrefabInstanceStatus(gameObject);
            var hasOverrides = PrefabUtility.HasPrefabInstanceAnyOverrides(gameObject, false);
            var assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(gameObject);
            var isAsset = PrefabUtility.IsPartOfPrefabAsset(gameObject);
            var isInstance = PrefabUtility.IsPartOfPrefabInstance(gameObject);

            // Report on the asset itself when the input is a prefab asset, else on the nearest instance root's source.
            GameObject assetRoot = null;
            if (isAsset)
                assetRoot = gameObject;
            else if (!string.IsNullOrEmpty(assetPath))
                assetRoot = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);

            var prefabAssetType = assetRoot != null
                ? PrefabUtility.GetPrefabAssetType(assetRoot)
                : PrefabAssetType.NotAPrefab;
            var isVariant = prefabAssetType == PrefabAssetType.Variant;

            string basePrefabPath = null;
            if (isVariant)
            {
                var baseAsset = PrefabUtility.GetCorrespondingObjectFromSource(assetRoot);
                basePrefabPath = baseAsset != null ? AssetDatabase.GetAssetPath(baseAsset) : null;
            }

            object overrideCounts = null;
            if (isInstance)
            {
                var instanceRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(gameObject);
                overrideCounts = new
                {
                    propertyOverrides = PrefabUtility.GetObjectOverrides(instanceRoot, includeDefaultOverrides: false).Count,
                    addedComponents = PrefabUtility.GetAddedComponents(instanceRoot).Count,
                    addedGameObjects = PrefabUtility.GetAddedGameObjects(instanceRoot).Count,
                    removedComponents = PrefabUtility.GetRemovedComponents(instanceRoot).Count
                };
            }

            var overrides = hasOverrides
                ? (PrefabUtility.GetPropertyModifications(gameObject) ?? new PropertyModification[0])
                    .Select(mod => new
                    {
                        target = mod.target != null ? mod.target.name : "null",
                        propertyPath = mod.propertyPath,
                        value = mod.value
                    })
                    .ToList()
                : null;

            return new
            {
                instanceStatus = status.ToString(),
                isPartOfPrefab = PrefabUtility.IsPartOfAnyPrefab(gameObject),
                isPartOfPrefabInstance = isInstance,
                isPrefabAsset = isAsset,
                prefabAssetType,
                isVariant,
                basePrefabPath,
                hasOverrides,
                overrideCounts,
                prefabAssetPath = !string.IsNullOrEmpty(assetPath)
                    ? assetPath
                    : (isAsset ? AssetDatabase.GetAssetPath(gameObject) : null),
                overrides
            };
        }

        [McpTool("List overrides on a prefab instance: per-object property overrides, added components, added GameObjects, removed components. Each list capped at 100 (see *Truncated flags).")]
        public static object GetOverrides(GameObject gameObject)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject))
                return ToolError.Conflict($"Not a prefab instance: {gameObject.name}",
                    hint: "use prefab_get_info to check the prefab status of a GameObject.");

            const int cap = 100;
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(gameObject);

            var objectOverrides = PrefabUtility.GetObjectOverrides(root, includeDefaultOverrides: false);
            var addedComponents = PrefabUtility.GetAddedComponents(root);
            var addedGameObjects = PrefabUtility.GetAddedGameObjects(root);
            var removedComponents = PrefabUtility.GetRemovedComponents(root);

            return new
            {
                instanceRoot = ToolHelpers.GameObjectToPath(root),
                propertyOverrides = objectOverrides.Take(cap)
                    .Select(o => DescribeOverriddenObject(o.instanceObject))
                    .ToArray(),
                propertyOverridesTruncated = objectOverrides.Count > cap,
                addedComponents = addedComponents.Take(cap)
                    .Select(a => new
                    {
                        componentType = a.instanceComponent != null ? a.instanceComponent.GetType().Name : null,
                        gameObjectPath = a.instanceComponent != null ? ToolHelpers.GameObjectToPath(a.instanceComponent.gameObject) : null
                    })
                    .ToArray(),
                addedComponentsTruncated = addedComponents.Count > cap,
                addedGameObjects = addedGameObjects.Take(cap)
                    .Select(a => ToolHelpers.GameObjectToPath(a.instanceGameObject))
                    .ToArray(),
                addedGameObjectsTruncated = addedGameObjects.Count > cap,
                removedComponents = removedComponents.Take(cap)
                    .Select(r => new
                    {
                        componentType = r.assetComponent != null ? r.assetComponent.GetType().Name : null,
                        sourceGameObjectPath = r.containingInstanceGameObject != null ? ToolHelpers.GameObjectToPath(r.containingInstanceGameObject) : null
                    })
                    .ToArray(),
                removedComponentsTruncated = removedComponents.Count > cap
            };
        }

        private static object DescribeOverriddenObject(UnityEngine.Object instanceObject)
        {
            switch (instanceObject)
            {
                case GameObject go:
                    return new { objectPath = ToolHelpers.GameObjectToPath(go), type = "GameObject" };
                case Component component:
                    return new { objectPath = ToolHelpers.GameObjectToPath(component.gameObject), type = component.GetType().Name };
                default:
                    return new
                    {
                        objectPath = instanceObject != null ? instanceObject.name : null,
                        type = instanceObject != null ? instanceObject.GetType().Name : null
                    };
            }
        }

        [McpTool("Apply a single overridden property on a prefab instance back to the prefab asset. Other overrides stay untouched.", RequiresApproval = true)]
        public static object ApplyPropertyOverride(
            GameObject gameObject,
            [McpDescription("Serialized property path using serialized names, e.g. 'm_IsTrigger'. Use component_get_properties to discover them.")] string propertyPath,
            [McpDescription("Component type owning the property, e.g. 'BoxCollider'. Omit to target the GameObject itself.")] string componentType = null)
        {
            var (property, error) = ResolveOverriddenProperty(gameObject, componentType, propertyPath);
            if (error != null) return error;

            var assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(gameObject);
            PrefabUtility.ApplyPropertyOverride(property, assetPath, InteractionMode.UserAction);
            return $"Applied override '{propertyPath}' to prefab: {assetPath}";
        }

        // Lost: the override someone set on purpose.
        [McpTool("Revert a single overridden property on a prefab instance to the prefab asset's value. Other overrides stay untouched.",
            RequiresApproval = true, Undoable = true, Effect = McpToolEffect.Mutates)]
        public static object RevertPropertyOverride(
            GameObject gameObject,
            [McpDescription("Serialized property path using serialized names, e.g. 'm_IsTrigger'. Use component_get_properties to discover them.")] string propertyPath,
            [McpDescription("Component type owning the property, e.g. 'BoxCollider'. Omit to target the GameObject itself.")] string componentType = null)
        {
            var (property, error) = ResolveOverriddenProperty(gameObject, componentType, propertyPath);
            if (error != null) return error;

            PrefabUtility.RevertPropertyOverride(property, InteractionMode.UserAction);
            return $"Reverted override '{propertyPath}' on: {gameObject.name}";
        }

        private static (SerializedProperty property, McpToolResult error) ResolveOverriddenProperty(
            GameObject gameObject, string componentType, string propertyPath)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject))
                return (null, ToolError.Conflict($"Not a prefab instance: {gameObject.name}",
                    hint: "use prefab_get_info to check the prefab status of a GameObject."));

            UnityEngine.Object target = gameObject;
            if (!string.IsNullOrEmpty(componentType))
            {
                var type = ToolHelpers.FindType(componentType);
                if (type == null || !typeof(Component).IsAssignableFrom(type))
                    return (null, ToolError.NotFound("Component type", componentType));
                var component = gameObject.GetComponent(type);
                if (component == null)
                    return (null, ToolError.NotFound("Component", $"{componentType} on '{gameObject.name}'"));
                target = component;
            }

            var serialized = new SerializedObject(target);
            var property = serialized.FindProperty(propertyPath);
            if (property == null)
                return (null, ToolError.NotFound("Property", propertyPath,
                    hint: "propertyPath uses serialized names (e.g. 'm_IsTrigger'); use component_get_properties to discover them."));

            if (!property.prefabOverride)
                return (null, ToolError.Conflict($"Property '{propertyPath}' is not overridden on this instance",
                    hint: "applying/reverting a non-overridden property is a no-op. Use prefab_get_overrides to see which objects carry overrides."));

            return (property, null);
        }

        [McpTool("Apply all overrides on a prefab instance back to the source prefab.", RequiresApproval = true)]
        public static object ApplyOverrides(GameObject gameObject)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject))
                return ToolError.Conflict($"Not a prefab instance: {gameObject.name}",
                    hint: "use prefab_get_info to check the prefab status of a GameObject.");

            var assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(gameObject);
            PrefabUtility.ApplyPrefabInstance(gameObject, InteractionMode.UserAction);
            return $"Applied overrides to prefab: {assetPath}";
        }

        [McpTool("Revert all overrides on a prefab instance to match source.", RequiresApproval = true)]
        public static object RevertOverrides(GameObject gameObject)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject))
                return ToolError.Conflict($"Not a prefab instance: {gameObject.name}",
                    hint: "use prefab_get_info to check the prefab status of a GameObject.");

            PrefabUtility.RevertPrefabInstance(gameObject, InteractionMode.UserAction);
            return $"Reverted overrides on: {gameObject.name}";
        }

        [McpTool("Unpack a prefab instance, breaking the prefab connection.", RequiresApproval = true)]
        public static object Unpack(
            GameObject gameObject,
            [McpDescription("Include nested prefabs")] bool completely = false)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject))
                return ToolError.Conflict($"Not a prefab instance: {gameObject.name}",
                    hint: "use prefab_get_info to check the prefab status of a GameObject.");

            if (completely)
                PrefabUtility.UnpackPrefabInstance(gameObject, PrefabUnpackMode.Completely, InteractionMode.UserAction);
            else
                PrefabUtility.UnpackPrefabInstance(gameObject, PrefabUnpackMode.OutermostRoot, InteractionMode.UserAction);

            return $"Unpacked prefab: {gameObject.name}";
        }

        [McpTool("Open a prefab asset in prefab editing mode. Its objects are then reached by path from the prefab's root, like scene objects, by every tool; prefab_close saves or discards the edits.", RequiresApproval = true)]
        public static string Open(GameObject prefab)
        {
            AssetDatabase.OpenAsset(prefab);
            return $"Opened prefab for editing: {AssetDatabase.GetAssetPath(prefab)}";
        }

        [McpTool("Close prefab editing mode and return to scene.", RequiresApproval = true)]
        public static object Close(
            [McpDescription("Save before closing")] bool save = true)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage == null)
                return ToolError.Conflict("Not currently editing a prefab",
                    hint: "call prefab_open first to enter prefab editing mode.");

            if (save)
                PrefabUtility.SaveAsPrefabAsset(stage.prefabContentsRoot, stage.assetPath);

            StageUtility.GoToMainStage();
            return "Closed prefab editing mode";
        }

        [McpTool("prefab_set_properties",
            "Set MULTIPLE serialized properties on a component of a PREFAB ASSET, in place, and save it. " +
            "Every instance and every spawn picks the change up — use this to retune a thing itself rather " +
            "than pointing a reference at a different prefab. component_set_property and friends resolve " +
            "SCENE objects only, so they cannot reach a prefab that isn't instantiated; this is the " +
            "asset-path equivalent. Same value formats and `values` map as component_set_properties. " +
            "Unknown property names are skipped (reported in `skipped`) rather than failing the whole call.",
            RequiresApproval = true)]
        public static object SetProperties(
            [McpDescription("Prefab asset path, e.g. 'Assets/Prefab/Enemies/Sniper.prefab'")] string path,
            [McpDescription("Component type name on the target GameObject, e.g. 'SniperController', 'Rigidbody'")] string componentType,
            [McpDescription("Map of SerializedProperty path → JSON value (same formats as component_set_property), applied together. Unity built-ins use `m_`-prefixed names; custom MonoBehaviour fields use the C# field name. Call component_get_schema on an instance to list them.")] JObject values,
            [McpDescription("Path to a child GameObject INSIDE the prefab, relative to its root, e.g. 'Body/Muzzle'; a name siblings share takes its 0-based index, 'Wheel[1]'. Omit to target the prefab root.")] string childPath = null,
            [McpDescription("Index if the GameObject has multiple components of the same type (0-based)")] int index = 0)
        {
            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("path is required, e.g. 'Assets/Prefab/Enemies/Sniper.prefab'.");
            if (values == null || values.Count == 0)
                return ToolError.InvalidArgument("values must contain at least one property.");

            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null)
                return ToolError.NotFound("Prefab", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            // Resolve the child in the asset itself. The prefab never enters the scene, so a failure leaves nothing behind.
            var target = root;
            if (!string.IsNullOrWhiteSpace(childPath))
            {
                var child = Maxymum.Mcp.Editor.Unity.GameObjectPath.FindRelative(root.transform, childPath.Trim('/'), out var why);
                // A name the prefab has twice is ambiguous, not missing. No tool lists a prefab's
                // hierarchy, so the error carries the indexed spelling.
                if (child == null && why != null)
                    return ToolError.InvalidArgument($"childPath does not name one object inside '{path}': {why}");
                if (child == null)
                    return ToolError.NotFound("GameObject inside prefab", childPath,
                        hint: "childPath is relative to the prefab root: it starts with a child's name, not the root's.");
                target = child.gameObject;
            }

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ToolError.NotFound("Component type", componentType, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.ListAvailable)));

            var components = target.GetComponents(type);
            if (components == null || components.Length == 0)
                return McpToolResult.Error($"'{target.name}' in the prefab has no {componentType} component.",
                    hint: $"Call {ToolName.Of(typeof(PrefabTools), nameof(PrefabTools.GetInfo))} to see which components the prefab has.", kind: "NotFound");
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range (found {components.Length}).");

            var component = components[index];
            Undo.RecordObject(component, "Set prefab properties");

            var applied = new JArray();
            var skipped = new JArray();
            SerializedPropertyHelpers.ApplyEach(component, values, applied, skipped);

            // Fail only when nothing applied, and before saving so the asset is not rewritten.
            if (applied.Count == 0)
                return ToolError.InvalidArgument(
                    "No properties applied, so the prefab was not saved. Check property names against the " +
                    "component's serialized fields. Skipped: " + string.Join("; ", skipped.ToObject<string[]>()));

            // ApplyModifiedProperties only changes memory, so save or a reimport loses the edit.
            PrefabUtility.SavePrefabAsset(root);

            return new { assetPath = path, applied, skipped };
        }

    }
}
