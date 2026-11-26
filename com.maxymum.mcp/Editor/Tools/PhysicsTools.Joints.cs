// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Add joints and create or assign physics materials, which component_set_property reaches only once they exist.</summary>
    internal static partial class PhysicsTools
    {
        static string[] JointTypes => new[] { "Fixed", "Hinge", "Spring", "Character", "Configurable" };
        static string[] CombineModes => Enum.GetNames(typeof(PhysicsMaterialCombine));

        [McpTool("Add a joint to a GameObject, connected to another body or, without one, to a fixed point in the world. Adds a Rigidbody when the object has none. Set the type's own settings (hinge axis, spring, limits...) afterwards with component_set_property.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddJoint(
            GameObject gameObject,
            [McpDescription("Fixed, Hinge, Spring, Character or Configurable")] string jointType,
            [McpDescription("The body to connect to; it needs a Rigidbody. Omit to connect to the world")] GameObject connectedBody = null,
            [McpDescription("Force that breaks the joint; omit for unbreakable")] float? breakForce = null,
            [McpDescription("Torque that breaks the joint; omit for unbreakable")] float? breakTorque = null,
            [McpDescription("Let the two connected bodies collide with each other")] bool enableCollision = false)
        {
            var type = JointTypeOf(jointType);
            if (type == null)
                return ToolError.InvalidArgument("jointType", jointType, allowed: JointTypes);
            if (connectedBody == gameObject)
                return ToolError.InvalidArgument($"'{gameObject.name}' cannot be connected to itself.", hint: "Pass another object as connectedBodyPath, or omit it to connect to the world.");
            Rigidbody other = null;
            if (connectedBody != null && (other = connectedBody.GetComponent<Rigidbody>()) == null)
                return ToolError.InvalidArgument($"'{connectedBody.name}' has no Rigidbody, so a joint cannot connect to it. Nothing was added.",
                    hint: $"Add one with {ToolName.Of(typeof(PhysicsTools), nameof(AddRigidbody))} first, or omit connectedBodyPath to connect to the world.");
            if (breakForce.HasValue && breakForce.Value <= 0 || breakTorque.HasValue && breakTorque.Value <= 0)
                return ToolError.InvalidArgument("A break force or torque must be greater than 0.", hint: "Omit it for an unbreakable joint.");

            var joint = (Joint)Undo.AddComponent(gameObject, type);
            if (joint == null)
                return ToolError.UnityRefused($"Unity did not add a {type.Name} to '{gameObject.name}'.");
            Undo.RecordObject(joint, "Configure joint");
            joint.connectedBody = other;
            if (breakForce.HasValue) joint.breakForce = breakForce.Value;
            if (breakTorque.HasValue) joint.breakTorque = breakTorque.Value;
            joint.enableCollision = enableCollision;
            return new
            {
                joint = type.Name,
                gameObject = GameObjectPath.ToPath(gameObject),
                connectedBody = connectedBody != null ? GameObjectPath.ToPath(connectedBody) : null,
                breakForce = float.IsInfinity(joint.breakForce) ? (float?)null : joint.breakForce,
                breakTorque = float.IsInfinity(joint.breakTorque) ? (float?)null : joint.breakTorque,
                enableCollision,
            };
        }

        static Type JointTypeOf(string name)
        {
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "fixed": return typeof(FixedJoint);
                case "hinge": return typeof(HingeJoint);
                case "spring": return typeof(SpringJoint);
                case "character": return typeof(CharacterJoint);
                case "configurable": return typeof(ConfigurableJoint);
                default: return null;
            }
        }

        [McpTool("Create a PhysicsMaterial asset (friction and bounciness for 3D colliders). Refused when something is already at the path.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateMaterial(
            [McpDescription("Asset path ending in .physicMaterial, e.g. 'Assets/Physics/Ice.physicMaterial'")] string path,
            [McpDescription("Friction while moving, 0 to 1")] [McpRange(0, 1)] float dynamicFriction = 0.6f,
            [McpDescription("Friction at rest, 0 to 1")] [McpRange(0, 1)] float staticFriction = 0.6f,
            [McpDescription("0 = no bounce, 1 = keeps all its energy")] [McpRange(0, 1)] float bounciness = 0f,
            [McpDescription("How two frictions combine: Average, Minimum, Maximum or Multiply")] string frictionCombine = "Average",
            [McpDescription("How two bouncinesses combine: Average, Minimum, Maximum or Multiply")] string bounceCombine = "Average")
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".physicMaterial", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "Pass a path under Assets/ ending in .physicMaterial.");
            if (!Enum.TryParse(frictionCombine, true, out PhysicsMaterialCombine friction))
                return ToolError.InvalidArgument("frictionCombine", frictionCombine, allowed: CombineModes);
            if (!Enum.TryParse(bounceCombine, true, out PhysicsMaterialCombine bounce))
                return ToolError.InvalidArgument("bounceCombine", bounceCombine, allowed: CombineModes);
            if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return ToolError.Conflict($"'{path}' already exists. Nothing was changed.", hint: "Pass another path.");
            var folderError = AssetFolders.EnsureParentFolder(path);
            if (folderError != null) return folderError;

            var material = new PhysicsMaterial(System.IO.Path.GetFileNameWithoutExtension(path))
            {
                dynamicFriction = dynamicFriction,
                staticFriction = staticFriction,
                bounciness = bounciness,
                frictionCombine = friction,
                bounceCombine = bounce,
            };
            AssetDatabase.CreateAsset(material, path);
            return new { path, dynamicFriction, staticFriction, bounciness, frictionCombine = friction.ToString(), bounceCombine = bounce.ToString() };
        }

        [McpTool("Put a PhysicsMaterial on a GameObject's 3D colliders, all of them or one by index; omit materialPath to take the material off.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetColliderMaterial(
            GameObject gameObject,
            [McpDescription("PhysicsMaterial asset path; omit to remove the material")] string materialPath = null,
            [McpDescription("Which collider, counted from 0 in component order; omit for all of them")] int? colliderIndex = null)
        {
            var colliders = gameObject.GetComponents<Collider>();
            if (colliders.Length == 0)
                return ToolError.MissingComponent("Collider", GameObjectPath.ToPath(gameObject), hint: $"Add one with {ToolName.Of(typeof(PhysicsTools), nameof(AddCollider))} first.");
            if (colliderIndex.HasValue && (colliderIndex.Value < 0 || colliderIndex.Value >= colliders.Length))
                return ToolError.InvalidArgument("colliderIndex", colliderIndex.Value, hint: $"'{gameObject.name}' has {colliders.Length} collider(s), numbered 0 to {colliders.Length - 1}.");
            PhysicsMaterial material = null;
            if (!string.IsNullOrEmpty(materialPath))
            {
                if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(materialPath, AssetPathToGUIDOptions.OnlyExistingAssets)))
                    return ToolError.NotFound("Asset", materialPath, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
                material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(materialPath);
                if (material == null) return ToolError.WrongAssetType(materialPath, "a PhysicsMaterial");
            }
            var targets = colliderIndex.HasValue ? new[] { colliders[colliderIndex.Value] } : colliders;
            Undo.RecordObjects(targets, "Set physics material");
            foreach (var c in targets) c.sharedMaterial = material;
            return new { gameObject = GameObjectPath.ToPath(gameObject), material = materialPath, colliders = targets.Select(c => c.GetType().Name).ToArray() };
        }
    }
}
