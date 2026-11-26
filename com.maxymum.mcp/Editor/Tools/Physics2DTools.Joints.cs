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
    /// <summary>
    /// 2D joints and physics materials, the 2D side of <see cref="PhysicsTools"/>' joint tools.
    /// </summary>
    internal static partial class Physics2DTools
    {
        static string[] JointTypes => new[] { "Fixed", "Hinge", "Spring", "Distance", "Slider", "Wheel", "Relative", "Friction", "Target" };

        [McpTool("Add a 2D joint to a GameObject, connected to another body or, without one, to a fixed point in the world. Adds a Rigidbody2D when the object has none. Set the type's own settings (motor, limits, distance...) afterwards with component_set_property.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddJoint(
            GameObject gameObject,
            [McpDescription("Fixed, Hinge, Spring, Distance, Slider, Wheel, Relative, Friction or Target")] string jointType,
            [McpDescription("The body to connect to; it needs a Rigidbody2D. Omit to connect to the world. Target joints take none")] GameObject connectedBody = null,
            [McpDescription("Force that breaks the joint; omit for unbreakable")] float? breakForce = null,
            [McpDescription("Torque that breaks the joint; omit for unbreakable")] float? breakTorque = null,
            [McpDescription("Let the two connected bodies collide with each other")] bool enableCollision = false)
        {
            var type = JointTypeOf(jointType);
            if (type == null)
                return ToolError.InvalidArgument("jointType", jointType, allowed: JointTypes);
            if (connectedBody == gameObject)
                return ToolError.InvalidArgument($"'{gameObject.name}' cannot be connected to itself.", hint: "Pass another object as connectedBodyPath, or omit it to connect to the world.");
            if (type == typeof(TargetJoint2D) && connectedBody != null)
                return ToolError.InvalidArgument("A target joint pulls towards a point, not another body.", hint: "Omit connectedBodyPath for a Target joint.");
            Rigidbody2D other = null;
            if (connectedBody != null && (other = connectedBody.GetComponent<Rigidbody2D>()) == null)
                return ToolError.InvalidArgument($"'{connectedBody.name}' has no Rigidbody2D, so a joint cannot connect to it. Nothing was added.",
                    hint: $"Add one with {ToolName.Of(typeof(Physics2DTools), nameof(AddRigidbody))} first, or omit connectedBodyPath to connect to the world.");
            if (breakForce.HasValue && breakForce.Value <= 0 || breakTorque.HasValue && breakTorque.Value <= 0)
                return ToolError.InvalidArgument("A break force or torque must be greater than 0.", hint: "Omit it for an unbreakable joint.");

            var joint = (Joint2D)Undo.AddComponent(gameObject, type);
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
                case "fixed": return typeof(FixedJoint2D);
                case "hinge": return typeof(HingeJoint2D);
                case "spring": return typeof(SpringJoint2D);
                case "distance": return typeof(DistanceJoint2D);
                case "slider": return typeof(SliderJoint2D);
                case "wheel": return typeof(WheelJoint2D);
                case "relative": return typeof(RelativeJoint2D);
                case "friction": return typeof(FrictionJoint2D);
                case "target": return typeof(TargetJoint2D);
                default: return null;
            }
        }

        [McpTool("Create a PhysicsMaterial2D asset (friction and bounciness for 2D colliders). Refused when something is already at the path.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateMaterial(
            [McpDescription("Asset path ending in .physicsMaterial2D, e.g. 'Assets/Physics/Ice.physicsMaterial2D'")] string path,
            [McpDescription("Friction, 0 or more")] [McpRange(0, 100000)] float friction = 0.4f,
            [McpDescription("0 = no bounce, 1 = keeps all its energy")] [McpRange(0, 1)] float bounciness = 0f)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".physicsMaterial2D", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "Pass a path under Assets/ ending in .physicsMaterial2D.");
            if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return ToolError.Conflict($"'{path}' already exists. Nothing was changed.", hint: "Pass another path.");
            var folderError = AssetFolders.EnsureParentFolder(path);
            if (folderError != null) return folderError;

            var material = new PhysicsMaterial2D(System.IO.Path.GetFileNameWithoutExtension(path)) { friction = friction, bounciness = bounciness };
            AssetDatabase.CreateAsset(material, path);
            return new { path, friction, bounciness };
        }

        [McpTool("Put a PhysicsMaterial2D on a GameObject's 2D colliders, all of them or one by index; omit materialPath to take the material off.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetColliderMaterial(
            GameObject gameObject,
            [McpDescription("PhysicsMaterial2D asset path; omit to remove the material")] string materialPath = null,
            [McpDescription("Which collider, counted from 0 in component order; omit for all of them")] int? colliderIndex = null)
        {
            var colliders = gameObject.GetComponents<Collider2D>();
            if (colliders.Length == 0)
                return ToolError.MissingComponent("Collider2D", GameObjectPath.ToPath(gameObject), hint: $"Add one with {ToolName.Of(typeof(Physics2DTools), nameof(AddCollider))} first.");
            if (colliderIndex.HasValue && (colliderIndex.Value < 0 || colliderIndex.Value >= colliders.Length))
                return ToolError.InvalidArgument("colliderIndex", colliderIndex.Value, hint: $"'{gameObject.name}' has {colliders.Length} 2D collider(s), numbered 0 to {colliders.Length - 1}.");
            PhysicsMaterial2D material = null;
            if (!string.IsNullOrEmpty(materialPath))
            {
                if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(materialPath, AssetPathToGUIDOptions.OnlyExistingAssets)))
                    return ToolError.NotFound("Asset", materialPath, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
                material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial2D>(materialPath);
                if (material == null) return ToolError.WrongAssetType(materialPath, "a PhysicsMaterial2D");
            }
            var targets = colliderIndex.HasValue ? new[] { colliders[colliderIndex.Value] } : colliders;
            Undo.RecordObjects(targets, "Set 2D physics material");
            foreach (var c in targets) c.sharedMaterial = material;
            return new { gameObject = GameObjectPath.ToPath(gameObject), material = materialPath, colliders = targets.Select(c => c.GetType().Name).ToArray() };
        }
    }
}
