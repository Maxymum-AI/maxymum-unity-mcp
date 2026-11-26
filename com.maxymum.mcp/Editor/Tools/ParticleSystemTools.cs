// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create and configure ParticleSystems.</summary>
    /// <remarks>Module properties such as ps.main return structs that write through to the system. Capture a module once into a local and set its fields. Call Undo.RecordObject(ps) before capturing.</remarks>
    [McpToolGroup("Particle")]
    internal static partial class ParticleSystemTools
    {
        [McpTool("particle_create", "Add a ParticleSystem to a new or existing GameObject.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Create(
            [McpDescription("Name for a NEW GameObject. Ignored if 'gameObject' is supplied.")] string name = "Particle System",
            [McpDescription("Existing GameObject to add the system to. Omit to create a new one.")] GameObject gameObject = null,
            [McpDescription("Parent for a newly created GameObject. Omit for scene root.")] GameObject parent = null)
        {
            using (var scope = UndoScope.Begin("Create ParticleSystem"))
            {
                GameObject go;
                if (gameObject != null)
                {
                    go = gameObject;
                }
                else
                {
                    go = new GameObject(string.IsNullOrEmpty(name) ? "Particle System" : name);
                    Undo.RegisterCreatedObjectUndo(go, scope.Name);
                    if (parent != null) Undo.SetTransformParent(go.transform, parent.transform, scope.Name);
                }

                var ps = go.GetComponent<ParticleSystem>();
                if (ps == null) ps = Undo.AddComponent<ParticleSystem>(go); // also adds ParticleSystemRenderer

                return ToolHelpers.SerializeGameObjectInfo(go);
            }
        }

        [McpTool("particle_get", "Read a ParticleSystem's main/emission/shape module summary + live state.")]
        public static object Get(GameObject gameObject)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            var main = ps.main;
            var emission = ps.emission;
            var shape = ps.shape;
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(gameObject),
                main = new
                {
                    duration = main.duration,
                    looping = main.loop,
                    startLifetime = DescribeCurve(main.startLifetime),
                    startSpeed = DescribeCurve(main.startSpeed),
                    startSize = DescribeCurve(main.startSize),
                    gravityModifier = DescribeCurve(main.gravityModifier),
                    maxParticles = main.maxParticles,
                    simulationSpace = main.simulationSpace.ToString()
                },
                emission = new
                {
                    enabled = emission.enabled,
                    rateOverTime = DescribeCurve(emission.rateOverTime),
                    burstCount = emission.burstCount
                },
                shape = new
                {
                    enabled = shape.enabled,
                    shapeType = shape.shapeType.ToString(),
                    radius = shape.radius,
                    angle = shape.angle
                },
                colorOverLifetimeEnabled = ps.colorOverLifetime.enabled,
                sizeOverLifetimeEnabled = ps.sizeOverLifetime.enabled,
                isPlaying = ps.isPlaying,
                particleCount = ps.particleCount
            };
        }

        [McpTool("particle_set_main", "Set ParticleSystem main module: duration, looping, start lifetime/speed/size/color, gravity, max particles, simulation space. Omit a field to leave it unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetMain(
            GameObject gameObject,
            [McpDescription("System duration (seconds)")] float? duration = null,
            [McpDescription("Loop the system")] bool? looping = null,
            [McpDescription("Start lifetime (seconds)")] float? startLifetime = null,
            [McpDescription("Start speed")] float? startSpeed = null,
            [McpDescription("Start size")] float? startSize = null,
            [McpDescription("Start color R 0-1")] [McpRange(0f, 1f)] float? colorR = null,
            [McpDescription("Start color G 0-1")] [McpRange(0f, 1f)] float? colorG = null,
            [McpDescription("Start color B 0-1")] [McpRange(0f, 1f)] float? colorB = null,
            [McpDescription("Start color A 0-1")] [McpRange(0f, 1f)] float? colorA = null,
            [McpDescription("Gravity modifier (0 = no gravity)")] float? gravityModifier = null,
            [McpDescription("Max particles")] int? maxParticles = null,
            [McpDescription("'Local', 'World', or 'Custom'")] string simulationSpace = null)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;

            // Check everything before the first change, so a bad simulationSpace changes nothing.
            var space = default(ParticleSystemSimulationSpace);
            if (!string.IsNullOrEmpty(simulationSpace) && !Enum.TryParse(simulationSpace, true, out space))
                return ToolError.InvalidArgument("simulationSpace", simulationSpace,
                    allowed: new[] { "Local", "World", "Custom" }, hint: "nothing was changed.");
            if (duration.HasValue && ps.isPlaying)
                return ToolError.Conflict("Unity cannot change a ParticleSystem's duration while it plays.",
                    hint: "stop it first (particle_stop), then set the duration. Nothing was changed.");
            var anyChannel = colorR.HasValue || colorG.HasValue || colorB.HasValue || colorA.HasValue;
            var allChannels = colorR.HasValue && colorG.HasValue && colorB.HasValue && colorA.HasValue;
            // An omitted channel keeps its current value. A gradient or random colour has none, so it needs all four.
            if (anyChannel && !allChannels && ps.main.startColor.mode != ParticleSystemGradientMode.Color)
                return ToolError.InvalidArgument($"The start colour is a {ps.main.startColor.mode}, not one colour",
                    hint: "pass all of colorR, colorG, colorB and colorA to replace it with a constant colour. Nothing was changed.");

            Undo.RecordObject(ps, "Set ParticleSystem main");
            var main = ps.main;

            if (duration.HasValue) main.duration = duration.Value;
            if (looping.HasValue) main.loop = looping.Value;
            if (startLifetime.HasValue) main.startLifetime = startLifetime.Value;
            if (startSpeed.HasValue) main.startSpeed = startSpeed.Value;
            if (startSize.HasValue) main.startSize = startSize.Value;
            if (anyChannel)
            {
                var current = main.startColor.mode == ParticleSystemGradientMode.Color ? main.startColor.color : Color.white;
                main.startColor = new ParticleSystem.MinMaxGradient(
                    new Color(colorR ?? current.r, colorG ?? current.g, colorB ?? current.b, colorA ?? current.a));
            }
            if (gravityModifier.HasValue) main.gravityModifier = gravityModifier.Value;
            if (maxParticles.HasValue) main.maxParticles = maxParticles.Value;
            if (!string.IsNullOrEmpty(simulationSpace)) main.simulationSpace = space;

            EditorUtility.SetDirty(ps);
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(gameObject),
                duration = main.duration,
                looping = main.loop,
                maxParticles = main.maxParticles
            };
        }

        [McpTool("particle_set_emission", "Set ParticleSystem emission: rateOverTime and bursts. Bursts replace the existing list.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetEmission(
            GameObject gameObject,
            [McpDescription("Enable/disable emission module")] bool? enabled = null,
            [McpDescription("Particles emitted per second")] float? rateOverTime = null,
            [McpDescription("Bursts: [{time,count}] or [{time,minCount,maxCount,cycles?,interval?,probability?}]. Replaces existing bursts.")] JArray bursts = null)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;

            Undo.RecordObject(ps, "Set ParticleSystem emission");
            var emission = ps.emission;
            if (enabled.HasValue) emission.enabled = enabled.Value;
            if (rateOverTime.HasValue) emission.rateOverTime = rateOverTime.Value;

            if (bursts != null)
            {
                var list = new ParticleSystem.Burst[bursts.Count];
                for (int i = 0; i < bursts.Count; i++)
                {
                    if (!(bursts[i] is JObject bo))
                        return ToolError.InvalidArgument($"bursts[{i}] must be an object {{time,count}} or {{time,minCount,maxCount}}");
                    float time = bo["time"]?.Value<float>() ?? 0f;
                    ParticleSystem.Burst burst;
                    if (bo["minCount"] != null || bo["maxCount"] != null)
                    {
                        int min = bo["minCount"]?.Value<int>() ?? 0;
                        int max = bo["maxCount"]?.Value<int>() ?? min;
                        if (min < 0 || max < 0 || min > short.MaxValue || max > short.MaxValue)
                            return ToolError.InvalidArgument($"bursts[{i}] counts must be 0..{short.MaxValue}");
                        int cycles = bo["cycles"]?.Value<int>() ?? 1;
                        float interval = bo["interval"]?.Value<float>() ?? 0.01f;
                        burst = new ParticleSystem.Burst(time, (short)min, (short)max, cycles, interval);
                    }
                    else
                    {
                        int count = bo["count"]?.Value<int>() ?? 0;
                        if (count < 0 || count > short.MaxValue)
                            return ToolError.InvalidArgument($"bursts[{i}].count must be 0..{short.MaxValue}");
                        burst = new ParticleSystem.Burst(time, (short)count);
                    }
                    if (bo["probability"] != null) burst.probability = bo["probability"].Value<float>();
                    list[i] = burst;
                }
                emission.SetBursts(list);
            }

            EditorUtility.SetDirty(ps);
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(gameObject),
                enabled = emission.enabled,
                rateOverTime = emission.rateOverTime.constant,
                burstCount = emission.burstCount
            };
        }

        [McpTool("particle_set_shape", "Set the ParticleSystem emission shape (Sphere/Cone/Box/Circle/...).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetShape(
            GameObject gameObject,
            [McpDescription("'Sphere','Hemisphere','Cone','Box','Circle','Edge','Donut','Rectangle', etc.")] string shapeType,
            [McpDescription("Radius (Sphere/Circle/Cone/...)")] float? radius = null,
            [McpDescription("Angle in degrees (Cone)")] float? angle = null,
            [McpDescription("Scale X (Box)")] float? scaleX = null,
            [McpDescription("Scale Y (Box)")] float? scaleY = null,
            [McpDescription("Scale Z (Box)")] float? scaleZ = null,
            [McpDescription("Enable (true) or disable (false) the shape module. Omit to leave it as it is.")] bool? enabled = null)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (!Enum.TryParse<ParticleSystemShapeType>(shapeType, true, out var st))
                return ToolError.InvalidArgument("shapeType", shapeType,
                    hint: "e.g. Sphere, Hemisphere, Cone, Box, Circle, Edge, Donut, Rectangle.");

            Undo.RecordObject(ps, "Set ParticleSystem shape");
            var shape = ps.shape;
            if (enabled.HasValue) shape.enabled = enabled.Value;
            shape.shapeType = st;
            if (radius.HasValue) shape.radius = radius.Value;
            if (angle.HasValue) shape.angle = angle.Value;
            if (scaleX.HasValue || scaleY.HasValue || scaleZ.HasValue)
            {
                var s = shape.scale;
                shape.scale = new Vector3(scaleX ?? s.x, scaleY ?? s.y, scaleZ ?? s.z);
            }

            EditorUtility.SetDirty(ps);
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(gameObject),
                shapeType = st.ToString(),
                radius = shape.radius,
                angle = shape.angle
            };
        }

        [McpTool("particle_set_color_over_lifetime", "Tint particles over their lifetime with a gradient.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetColorOverLifetime(
            GameObject gameObject,
            [McpDescription("Color keys [{time:0-1, r, g, b}] (>= 2)")] JArray colorKeys,
            [McpDescription("Alpha keys [{time:0-1, alpha:0-1}] (>= 2)")] JArray alphaKeys,
            [McpDescription("Enable the module")] bool enabled = true)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (colorKeys == null || alphaKeys == null || colorKeys.Count < 2 || alphaKeys.Count < 2)
                return ToolError.InvalidArgument("colorKeys/alphaKeys",
                    $"{colorKeys?.Count ?? 0}/{alphaKeys?.Count ?? 0}",
                    hint: "provide >= 2 colorKeys [{time,r,g,b}] and >= 2 alphaKeys [{time,alpha}].");

            var gradient = BuildColorGradient(colorKeys, alphaKeys, out var gerr);
            if (gerr != null) return ToolError.InvalidArgument(gerr);

            Undo.RecordObject(ps, "Set ParticleSystem color over lifetime");
            var col = ps.colorOverLifetime;
            col.enabled = enabled;
            col.color = new ParticleSystem.MinMaxGradient(gradient);

            EditorUtility.SetDirty(ps);
            return new { gameObject = ToolHelpers.GameObjectToPath(gameObject), enabled, colorKeys = colorKeys.Count, alphaKeys = alphaKeys.Count };
        }

        [McpTool("particle_set_size_over_lifetime", "Scale particle size over lifetime with an AnimationCurve.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetSizeOverLifetime(
            GameObject gameObject,
            [McpDescription("Curve keys [{time:0-1, value, inTangent?, outTangent?}]")] JArray curveKeys,
            [McpDescription("Curve multiplier")] float multiplier = 1f,
            [McpDescription("Enable the module")] bool enabled = true)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (curveKeys == null || curveKeys.Count < 1)
                return ToolError.InvalidArgument("curveKeys", curveKeys?.Count ?? 0, hint: "provide >= 1 curve key {time,value}.");

            var curve = SerializedPropertyHelpers.BuildAnimationCurve(new JObject { ["keys"] = curveKeys }, out var cerr);
            if (cerr != null) return ToolError.InvalidArgument(cerr);

            Undo.RecordObject(ps, "Set ParticleSystem size over lifetime");
            var sol = ps.sizeOverLifetime;
            sol.enabled = enabled;
            sol.size = new ParticleSystem.MinMaxCurve(multiplier, curve);

            EditorUtility.SetDirty(ps);
            return new { gameObject = ToolHelpers.GameObjectToPath(gameObject), enabled, keyCount = curveKeys.Count, multiplier };
        }

        [McpTool("particle_play", "Play or deterministically simulate a ParticleSystem. simulateTime > 0 simulates to that time (reliable one-shot editor preview); otherwise live Play().",
            RequiresApproval = true)]
        public static object Play(
            GameObject gameObject,
            [McpDescription("Include child particle systems")] bool withChildren = true,
            [McpDescription("Simulate to this time in seconds (deterministic preview). <= 0 = live Play().")] float simulateTime = 0f)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            if (simulateTime > 0f)
            {
                ps.Simulate(simulateTime, withChildren, true);
                return $"Simulated {ToolHelpers.GameObjectToPath(gameObject)} to {simulateTime}s";
            }
            ps.Play(withChildren);
            return $"Playing {ToolHelpers.GameObjectToPath(gameObject)}";
        }

        [McpTool("particle_stop", "Stop a ParticleSystem.", RequiresApproval = true)]
        public static object Stop(
            GameObject gameObject,
            [McpDescription("Include child particle systems")] bool withChildren = true,
            [McpDescription("Also clear existing particles")] bool clear = true)
        {
            if (!TryGetPs(gameObject, out var ps, out var err)) return err;
            ps.Stop(withChildren, clear ? ParticleSystemStopBehavior.StopEmittingAndClear : ParticleSystemStopBehavior.StopEmitting);
            return $"Stopped {ToolHelpers.GameObjectToPath(gameObject)}";
        }

        // Helpers

        private static bool TryGetPs(GameObject go, out ParticleSystem ps, out McpToolResult err)
        {
            err = null;
            ps = go.GetComponent<ParticleSystem>();
            if (ps == null)
            {
                err = ToolError.MissingComponent("ParticleSystem", ToolHelpers.GameObjectToPath(go),
                    hint: $"Create a particle system with {ToolName.Of(typeof(ParticleSystemTools), nameof(ParticleSystemTools.Create))}.");
                return false;
            }
            return true;
        }

        private static object DescribeCurve(ParticleSystem.MinMaxCurve c)
            => new { mode = c.mode.ToString(), constant = c.constant, min = c.constantMin, max = c.constantMax };

        private static Gradient BuildColorGradient(JArray colorKeys, JArray alphaKeys, out string err)
        {
            err = null;
            if (colorKeys.Count > 8 || alphaKeys.Count > 8) { err = "at most 8 color keys and 8 alpha keys"; return null; }

            var ck = new GradientColorKey[colorKeys.Count];
            for (int i = 0; i < colorKeys.Count; i++)
            {
                if (!(colorKeys[i] is JObject o)) { err = $"colorKeys[{i}] must be {{time,r,g,b}}"; return null; }
                ck[i] = new GradientColorKey(
                    new Color(o["r"]?.Value<float>() ?? 1f, o["g"]?.Value<float>() ?? 1f, o["b"]?.Value<float>() ?? 1f),
                    o["time"]?.Value<float>() ?? 0f);
            }
            var ak = new GradientAlphaKey[alphaKeys.Count];
            for (int i = 0; i < alphaKeys.Count; i++)
            {
                if (!(alphaKeys[i] is JObject o)) { err = $"alphaKeys[{i}] must be {{time,alpha}}"; return null; }
                ak[i] = new GradientAlphaKey(o["alpha"]?.Value<float>() ?? 1f, o["time"]?.Value<float>() ?? 0f);
            }
            var g = new Gradient();
            g.SetKeys(ck, ak);
            return g;
        }
    }
}
