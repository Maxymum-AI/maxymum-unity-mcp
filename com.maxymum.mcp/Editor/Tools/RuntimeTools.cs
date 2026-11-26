// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read live runtime state that SerializedObject cannot see, such as Rigidbody.linearVelocity.</summary>
    /// <remarks>Invoking a method runs arbitrary code, so it needs approval. Reading does not.</remarks>
    [McpToolGroup("Runtime")]
    internal static class RuntimeTools
    {
        const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        [McpTool("Read a live field/property from a component via reflection — runtime state invisible to component_get_properties (Rigidbody.linearVelocity, AudioSource.isPlaying, …). Dotted paths walk nested values ('linearVelocity.magnitude'). Fields and properties only; methods → runtime_invoke_method. Indexers unsupported. Note: property getters execute.")]
        public static object GetMember(
            GameObject gameObject,
            [McpDescription("Component type name, e.g. 'Rigidbody', 'UnityEngine.AI.NavMeshAgent', or a user script name")] string componentType,
            [McpDescription("Dotted member path, e.g. 'isPlaying' or 'linearVelocity.magnitude'")] string memberPath,
            [McpDescription("Index when multiple components of the same type (0-based)")] int componentIndex = 0)
        {
            var resolveError = ResolveComponent(gameObject, componentType, componentIndex, out var component);
            if (resolveError != null) return resolveError;

            var walkError = WalkMemberPath(component, memberPath, out var value, out var declaredType, out var nullAt);
            if (walkError != null) return walkError;

            if (nullAt != null)
                return new { value = (object)null, isNull = true, type = declaredType?.FullName, nullAt };

            return new
            {
                value = SmartSerialize(value, depth: 0),
                type = value?.GetType().FullName ?? declaredType?.FullName,
                isNull = value == null
            };
        }

        [McpTool("Invoke a method on a live component via reflection and return the serialized result — e.g. Animator GetCurrentAnimatorStateInfo(0), NavMeshAgent SetDestination. Arbitrary code execution: approval required every call.",
            RequiresApproval = true, AllowAlwaysAllow = false)]
        public static object InvokeMethod(
            GameObject gameObject,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("Method name (no parentheses)")] string methodName,
            [McpDescription("Arguments as JSON array: strings, numbers, bools, or {x,y}/{x,y,z}/{x,y,z,w} vector objects. Omit for no args.")] JArray args = null,
            [McpDescription("Index when multiple components of the same type (0-based)")] int componentIndex = 0)
        {
            var resolveError = ResolveComponent(gameObject, componentType, componentIndex, out var component);
            if (resolveError != null) return resolveError;

            args ??= new JArray();

            var candidates = component.GetType().GetMethods(MemberFlags)
                .Where(m => m.Name == methodName)
                .ToList();
            if (candidates.Count == 0)
            {
                candidates = component.GetType().GetMethods(MemberFlags)
                    .Where(m => m.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            if (candidates.Count == 0)
                return ToolError.NotFound("Method", $"{component.GetType().Name}.{methodName}",
                    hint: "use reflection_get_methods to list available methods");

            // Candidates with the right parameter count whose every argument coerces.
            var matches = new List<(MethodInfo method, object[] coerced)>();
            foreach (var method in candidates)
            {
                var parameters = method.GetParameters();
                var requiredCount = parameters.Count(p => !p.HasDefaultValue);
                if (args.Count > parameters.Length || args.Count < requiredCount) continue;

                if (TryCoerceArgs(args, parameters, out var coerced))
                    matches.Add((method, coerced));
            }

            if (matches.Count == 0)
            {
                var signatures = candidates.Select(SignatureOf);
                return ToolError.InvalidArgument(
                    $"No overload of {methodName} accepts the given {args.Count} argument(s).",
                    hint: "available: " + string.Join(" | ", signatures));
            }
            if (matches.Count > 1)
            {
                // Prefer an exact JTokenType match on every parameter. Two such matches are an error.
                var exact = matches.Where(m => IsExactMatch(args, m.method.GetParameters())).ToList();
                if (exact.Count == 1) matches = exact;
                else
                    return ToolError.InvalidArgument(
                        $"Ambiguous overloads for {methodName}.",
                        hint: "candidates: " + string.Join(" | ", matches.Select(m => SignatureOf(m.method))));
            }

            var (chosen, finalArgs) = matches[0];
            object result;
            try
            {
                result = chosen.Invoke(component, finalArgs);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                // Unwrap so the error names the real exception type.
                throw ex.InnerException;
            }

            return new
            {
                returned = chosen.ReturnType == typeof(void) ? null : SmartSerialize(result, depth: 0),
                returnType = chosen.ReturnType.FullName,
                isVoid = chosen.ReturnType == typeof(void)
            };
        }

        [McpTool("play_watch_values",
            "Sample component member values every frame for N seconds during play mode. Numeric members get min/max/avg + downsampled timeline; non-numeric record value-change transitions (animator state flips, isPlaying toggles). One sample per GAME FRAME: framesAdvanced says how many ran, and a note says so when none did (e.g. the editor is paused) — then the values are one frame, not a series.",
            Group = "Runtime")]
        public static async Task<object> WatchValues(
            [McpDescription("Watches as JSON array of {gameObjectPath, componentType, memberPath}. Max 8.")] JArray watches,
            [McpDescription("Seconds to sample")] [McpRange(1f, 30f)] float durationSeconds = 5f,
            CancellationToken cancellationToken = default)
        {
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("play mode", "edit mode",
                    hint: "live values only change while the game runs — enter play mode first via editor_play");
            if (watches == null || watches.Count == 0)
                return ToolError.InvalidArgument("watches", "<empty>",
                    hint: "pass at least one {gameObjectPath, componentType, memberPath}");
            if (watches.Count > 8)
                return ToolError.InvalidArgument("watches", watches.Count.ToString(),
                    hint: "max 8 watches per call");

            // A watch that fails to resolve reports its own error and does not fail the call.
            var states = watches.Select(token => ResolveWatch(token as JObject)).ToList();
            if (states.All(s => s.Error != null))
                return ToolError.NotFound("watch targets", "(all failed to resolve)",
                    hint: string.Join("; ", states.Select(s => s.Error)));

            const int maxSamples = 2000;
            var start = EditorApplication.timeSinceStartup;
            var lastFrame = -1;
            var firstFrame = Time.frameCount;
            var sawPaused = false;
            var stoppedEarly = false;

            while (EditorApplication.timeSinceStartup - start < durationSeconds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!EditorApplication.isPlaying) { stoppedEarly = true; break; }
                sawPaused |= EditorApplication.isPaused;

                // One sample per game frame, since Task.Yield can tick faster than frames advance.
                if (Time.frameCount != lastFrame)
                {
                    lastFrame = Time.frameCount;
                    var t = EditorApplication.timeSinceStartup - start;
                    foreach (var state in states)
                        state.Sample(t, maxSamples);
                }

                await Task.Yield();
            }

            // A paused or unfocused editor advances no frames, which would read as a steady value.
            var framesAdvanced = stoppedEarly ? (int?)null : Math.Max(0, Time.frameCount - firstFrame);
            return new
            {
                durationSeconds,
                stoppedEarly,
                framesAdvanced,
                editorPaused = sawPaused,
                note = WatchCoverageNote(framesAdvanced, sawPaused),
                watches = states.Select(s => s.ToResult()).ToList()
            };
        }

        /// <summary>Explain why a watch covered no real series.</summary>
        internal static string WatchCoverageNote(int? framesAdvanced, bool editorPaused)
        {
            if (framesAdvanced == null || framesAdvanced > 0) return null;
            return editorPaused
                ? "The editor is PAUSED, so no game frame ran during the watch: every value is ONE frame, "
                  + "not a series. Call editor_pause to resume (or editor_step to advance frames) and watch again."
                : "The game advanced no frames during the watch, so every value is ONE frame, not a series. "
                  + "The editor may not be ticking play mode (it can stall while unfocused) — focus the "
                  + "Game view or use editor_step, then watch again.";
        }

        // Watch state

        /// <summary>Resolve one watch spec, keeping any failure on WatchState.Error.</summary>
        internal static WatchState ResolveWatch(JObject spec)
        {
            var state = new WatchState
            {
                GameObjectPath = spec?["gameObjectPath"]?.Value<string>(),
                ComponentType = spec?["componentType"]?.Value<string>(),
                MemberPath = spec?["memberPath"]?.Value<string>(),
            };
            if (string.IsNullOrEmpty(state.GameObjectPath) || string.IsNullOrEmpty(state.ComponentType) ||
                string.IsNullOrEmpty(state.MemberPath))
            {
                state.Error = "watch needs gameObjectPath, componentType, and memberPath";
                return state;
            }
            var go = ToolHelpers.FindGameObjectByPath(state.GameObjectPath);
            if (go == null) state.Error = $"GameObject not found: '{state.GameObjectPath}'";
            else if (ResolveComponent(go, state.ComponentType, 0, out var component) != null)
                state.Error = $"component not found: '{state.ComponentType}'";
            else state.Component = component;
            return state;
        }

        internal sealed class WatchState
        {
            public string GameObjectPath;
            public string ComponentType;
            public string MemberPath;
            public Component Component;
            public string Error;

            public int SampleCount;
            public bool IsNumeric = true;
            public double Min = double.MaxValue, Max = double.MinValue, Sum;
            public double? FirstNumeric, LastNumeric;
            public readonly List<(double t, double value)> NumericTimeline = new List<(double, double)>();
            int _timelineStride = 1;        // the timeline keeps every Nth sample, see AddToTimeline
            bool _timelineTailOnly;         // its last point is kept only as the newest sample
            public string FirstText, LastText;
            public int ChangeCount;
            public bool TransitionsTruncated;
            public readonly List<object> Transitions = new List<object>();
            public double? EndedAt;

            public void Sample(double t, int maxSamples)
            {
                if (Error != null || EndedAt.HasValue) return;
                if (Component == null) // destroyed mid-run (Unity fake-null)
                {
                    EndedAt = Math.Round(t, 3);
                    return;
                }

                var walkError = WalkMemberPath(Component, MemberPath, out var value, out _, out var nullAt);
                if (walkError != null || nullAt != null)
                {
                    EndedAt = Math.Round(t, 3);
                    return;
                }
                SampleCount++;

                if (IsNumeric && TryToDouble(value, out var number))
                {
                    FirstNumeric ??= number;
                    LastNumeric = number;
                    if (number < Min) Min = number;
                    if (number > Max) Max = number;
                    Sum += number;
                    AddToTimeline(t, number, maxSamples);
                    return;
                }

                // A non numeric value records transitions by its serialized text.
                if (IsNumeric && SampleCount > 1)
                {
                    // A value that turns non numeric mid run treats every later sample as a transition.
                }
                IsNumeric = false;
                var text = SampleText(value);
                FirstText ??= text;
                if (LastText != null && LastText != text)
                {
                    ChangeCount++;
                    if (Transitions.Count < 50)
                        Transitions.Add(new { t = Math.Round(t, 3), from = LastText, to = text });
                    else
                        TransitionsTruncated = true;
                }
                LastText = text;
            }

            /// <summary>Serialize a non numeric sample as JSON text.</summary>
            /// <remarks>A null member or destroyed Unity reference becomes JSON null, so a "value": null expectation matches it.</remarks>
            internal static string SampleText(object value)
                => value == null || (value is UnityEngine.Object unityObject && unityObject == null)
                    ? "null"
                    : JToken.FromObject(SmartSerialize(value, 0) ?? JValue.CreateNull()).ToString(Newtonsoft.Json.Formatting.None);

            /// <summary>Add a numeric sample to the timeline, bounded by maxSamples.</summary>
            /// <remarks>When full, every other point drops and the stride doubles, so the timeline still spans the run. The newest sample is always the tail.</remarks>
            void AddToTimeline(double t, double number, int maxSamples)
            {
                if (_timelineTailOnly) NumericTimeline.RemoveAt(NumericTimeline.Count - 1);
                if (NumericTimeline.Count >= maxSamples)
                {
                    var kept = 0;
                    for (var i = 0; i < NumericTimeline.Count; i += 2) NumericTimeline[kept++] = NumericTimeline[i];
                    NumericTimeline.RemoveRange(kept, NumericTimeline.Count - kept);
                    _timelineStride *= 2;
                }
                NumericTimeline.Add((t, number));
                _timelineTailOnly = (SampleCount - 1) % _timelineStride != 0;
            }

            public object ToResult()
            {
                if (Error != null)
                    return new { gameObjectPath = GameObjectPath, componentType = ComponentType, memberPath = MemberPath, kind = "error", error = Error };

                if (IsNumeric)
                {
                    return new
                    {
                        gameObjectPath = GameObjectPath,
                        componentType = ComponentType,
                        memberPath = MemberPath,
                        kind = "numeric",
                        sampleCount = SampleCount,
                        first = FirstNumeric,
                        last = LastNumeric,
                        min = SampleCount > 0 ? (double?)Min : null,
                        max = SampleCount > 0 ? (double?)Max : null,
                        avg = SampleCount > 0 ? (double?)(Sum / SampleCount) : null,
                        timeline = Downsample(NumericTimeline, 50),
                        endedAt = EndedAt
                    };
                }
                return new
                {
                    gameObjectPath = GameObjectPath,
                    componentType = ComponentType,
                    memberPath = MemberPath,
                    kind = "transitions",
                    sampleCount = SampleCount,
                    first = FirstText,
                    last = LastText,
                    changeCount = ChangeCount,
                    transitions = Transitions,
                    transitionsTruncated = TransitionsTruncated,
                    endedAt = EndedAt
                };
            }

            static List<object> Downsample(List<(double t, double value)> samples, int maxEntries)
            {
                var result = new List<object>();
                if (samples.Count == 0) return result;
                var stride = Math.Max(1, samples.Count / maxEntries);
                for (var i = 0; i < samples.Count; i += stride)
                    result.Add(new { t = Math.Round(samples[i].t, 3), value = samples[i].value });
                // Always include the final sample so `last` matches the timeline tail.
                var (lastT, lastValue) = samples[samples.Count - 1];
                if ((samples.Count - 1) % stride != 0)
                    result.Add(new { t = Math.Round(lastT, 3), value = lastValue });
                return result;
            }
        }

        // Resolution and path walking

        static McpToolResult ResolveComponent(GameObject gameObject, string componentType, int componentIndex, out Component component)
        {
            component = null;
            var type = ToolHelpers.FindType(componentType);
            if (type == null || !typeof(Component).IsAssignableFrom(type))
                return ToolError.NotFound("Component type", componentType,
                    hint: $"Call {ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.List))} on the GameObject for the component types it has.");

            var components = gameObject.GetComponents(type);
            if (components.Length == 0)
                return ToolError.NotFound("Component", $"{componentType} on '{gameObject.name}'",
                    suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.List)));
            if (componentIndex < 0 || componentIndex >= components.Length)
                return ToolError.InvalidArgument("componentIndex", componentIndex,
                    hint: $"GameObject has {components.Length} component(s) of type {componentType}");

            component = components[componentIndex];
            return null;
        }

        /// <summary>Walk a dotted member path through public and non public fields and properties. A null midway succeeds with nullAt set to the prefix walked so far.</summary>
        internal static McpToolResult WalkMemberPath(object root, string memberPath, out object value, out Type declaredType, out string nullAt)
        {
            value = root;
            declaredType = root?.GetType();
            nullAt = null;

            var segments = memberPath.Split('.');
            var resolvedPrefix = "";
            foreach (var segment in segments)
            {
                if (value == null || (value is UnityEngine.Object unityObject && unityObject == null))
                {
                    nullAt = resolvedPrefix.TrimEnd('.');
                    return null;
                }

                var currentType = value.GetType();
                var property = currentType.GetProperty(segment, MemberFlags)
                    ?? currentType.GetProperty(segment, MemberFlags | BindingFlags.IgnoreCase);
                if (property != null)
                {
                    if (property.GetIndexParameters().Length > 0)
                        return ToolError.InvalidArgument("memberPath", memberPath, hint: "indexers are not supported");
                    declaredType = property.PropertyType;
                    var owner = value; // an out parameter cannot be captured by the lambda
                    value = Unwrapped(() => property.GetValue(owner));
                }
                else
                {
                    var field = currentType.GetField(segment, MemberFlags)
                        ?? currentType.GetField(segment, MemberFlags | BindingFlags.IgnoreCase);
                    if (field == null)
                    {
                        var candidates = currentType.GetProperties(MemberFlags).Select(p => p.Name)
                            .Concat(currentType.GetFields(MemberFlags).Select(f => f.Name))
                            .Where(n => !n.Contains("<")) // skip compiler-generated backing fields
                            .Distinct().Take(15);
                        return ToolError.NotFound("Member", $"{currentType.Name}.{segment}",
                            hint: "candidates: " + string.Join(", ", candidates));
                    }
                    declaredType = field.FieldType;
                    var fieldOwner = value;
                    value = Unwrapped(() => field.GetValue(fieldOwner));
                }
                resolvedPrefix += segment + ".";
            }
            return null;
        }

        // A throwing getter arrives wrapped in TargetInvocationException. Rethrow the inner exception with its stack so the error names it.
        internal static object Unwrapped(Func<object> read)
        {
            try { return read(); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw; // unreachable
            }
        }

        // Argument coercion

        static bool TryCoerceArgs(JArray args, ParameterInfo[] parameters, out object[] coerced)
        {
            coerced = new object[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i >= args.Count)
                {
                    if (!parameters[i].HasDefaultValue) return false;
                    coerced[i] = parameters[i].DefaultValue;
                    continue;
                }
                if (!TryCoerce(args[i], parameters[i].ParameterType, out coerced[i])) return false;
            }
            return true;
        }

        static bool TryCoerce(JToken token, Type targetType, out object value)
        {
            value = null;
            try
            {
                switch (token.Type)
                {
                    case JTokenType.Null:
                        if (targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null) return false;
                        return true;
                    case JTokenType.String:
                        var text = token.Value<string>();
                        if (targetType == typeof(string)) { value = text; return true; }
                        if (targetType.IsEnum) { value = Enum.Parse(targetType, text, ignoreCase: true); return true; }
                        return false;
                    case JTokenType.Boolean:
                        if (targetType != typeof(bool)) return false;
                        value = token.Value<bool>();
                        return true;
                    case JTokenType.Integer:
                    case JTokenType.Float:
                        if (targetType.IsEnum) { value = Enum.ToObject(targetType, token.Value<long>()); return true; }
                        if (!IsNumericType(targetType)) return false;
                        value = Convert.ChangeType(token.Value<double>(), targetType);
                        return true;
                    case JTokenType.Object:
                        var obj = (JObject)token;
                        if (targetType == typeof(Vector2) && obj["x"] != null && obj["y"] != null && obj["z"] == null)
                        { value = new Vector2(obj["x"].Value<float>(), obj["y"].Value<float>()); return true; }
                        if (targetType == typeof(Vector3) && obj["x"] != null && obj["y"] != null)
                        { value = new Vector3(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"]?.Value<float>() ?? 0f); return true; }
                        if (targetType == typeof(Vector4) && obj["x"] != null)
                        { value = new Vector4(obj["x"].Value<float>(), obj["y"]?.Value<float>() ?? 0f, obj["z"]?.Value<float>() ?? 0f, obj["w"]?.Value<float>() ?? 0f); return true; }
                        if (targetType == typeof(Quaternion) && obj["x"] != null && obj["w"] != null)
                        { value = new Quaternion(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"].Value<float>(), obj["w"].Value<float>()); return true; }
                        if (targetType == typeof(Color) && obj["r"] != null)
                        { value = new Color(obj["r"].Value<float>(), obj["g"]?.Value<float>() ?? 0f, obj["b"]?.Value<float>() ?? 0f, obj["a"]?.Value<float>() ?? 1f); return true; }
                        return false;
                    default:
                        return false;
                }
            }
            catch
            {
                // A failed coercion means this overload does not fit.
                return false;
            }
        }

        static bool IsExactMatch(JArray args, ParameterInfo[] parameters)
        {
            for (var i = 0; i < args.Count && i < parameters.Length; i++)
            {
                var parameterType = parameters[i].ParameterType;
                var exact = args[i].Type switch
                {
                    JTokenType.String => parameterType == typeof(string),
                    JTokenType.Boolean => parameterType == typeof(bool),
                    JTokenType.Integer => parameterType == typeof(int) || parameterType == typeof(long),
                    JTokenType.Float => parameterType == typeof(float) || parameterType == typeof(double),
                    JTokenType.Object => parameterType == typeof(Vector2) || parameterType == typeof(Vector3)
                                         || parameterType == typeof(Vector4) || parameterType == typeof(Quaternion)
                                         || parameterType == typeof(Color),
                    _ => false
                };
                if (!exact) return false;
            }
            return true;
        }

        static string SignatureOf(MethodInfo method) =>
            $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})";

        static bool IsNumericType(Type type) =>
            type == typeof(int) || type == typeof(float) || type == typeof(double) || type == typeof(long) ||
            type == typeof(short) || type == typeof(byte) || type == typeof(uint) || type == typeof(ulong) ||
            type == typeof(ushort) || type == typeof(sbyte) || type == typeof(decimal);

        static bool TryToDouble(object value, out double number)
        {
            switch (value)
            {
                case int i: number = i; return true;
                case float f: number = f; return true;
                case double d: number = d; return true;
                case long l: number = l; return true;
                case short s: number = s; return true;
                case byte b: number = b; return true;
                case uint u: number = u; return true;
                case ulong ul: number = ul; return true;
                case ushort us: number = us; return true;
                case sbyte sb: number = sb; return true;
                case decimal m: number = (double)m; return true;
                default: number = 0; return false;
            }
        }

        // Smart serialization

        internal static object SmartSerialize(object value, int depth)
        {
            if (value == null) return null;

            switch (value)
            {
                case string s: return s;
                case bool b: return b;
                case int or long or short or byte or uint or ulong or ushort or sbyte or decimal:
                    return value;
                case float f: return float.IsFinite(f) ? f : (object)f.ToString();
                case double d: return double.IsFinite(d) ? d : (object)d.ToString();
                case Enum e: return e.ToString();
                case Vector2 v2: return ToolHelpers.SerializeVector2(v2);
                case Vector3 v3: return ToolHelpers.SerializeVector3(v3);
                case Vector4 v4: return new JObject { ["x"] = v4.x, ["y"] = v4.y, ["z"] = v4.z, ["w"] = v4.w };
                case Quaternion q: return ToolHelpers.SerializeQuaternion(q);
                case Color c: return ToolHelpers.SerializeColor(c);
            }

            if (value is UnityEngine.Object unityObject)
            {
                if (unityObject == null) return new JObject { ["isNull"] = true };
                var entry = new JObject { ["name"] = unityObject.name, ["type"] = unityObject.GetType().Name };
                if (unityObject is GameObject go) entry["path"] = ToolHelpers.GameObjectToPath(go);
                else if (unityObject is Component component) entry["path"] = ToolHelpers.GameObjectToPath(component.gameObject);
                else
                {
                    var assetPath = AssetDatabase.GetAssetPath(unityObject);
                    if (!string.IsNullOrEmpty(assetPath)) entry["path"] = assetPath;
                }
                return entry;
            }

            if (value is IEnumerable enumerable && !(value is string))
            {
                var items = new JArray();
                var count = 0;
                var truncated = false;
                foreach (var item in enumerable)
                {
                    count++;
                    if (items.Count < 10)
                        items.Add(JToken.FromObject(SmartSerialize(item, depth + 1) ?? JValue.CreateNull()));
                    else
                        truncated = true;
                }
                return new JObject { ["count"] = count, ["items"] = items, ["truncated"] = truncated };
            }

            // Structs such as AnimatorStateInfo and plain objects get a shallow dump capped by depth.
            if (depth >= 2) return value.ToString();

            var dump = new JObject();
            var members = 0;
            var type = value.GetType();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (members >= 20) break;
                if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
                object propertyValue;
                try { propertyValue = property.GetValue(value); }
                catch { continue; } // getters can throw (e.g. context-dependent Unity properties)
                dump[property.Name] = JToken.FromObject(SmartSerialize(propertyValue, depth + 1) ?? JValue.CreateNull());
                members++;
            }
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (members >= 20) break;
                dump[field.Name] = JToken.FromObject(SmartSerialize(field.GetValue(value), depth + 1) ?? JValue.CreateNull());
                members++;
            }
            return dump.Count > 0 ? dump : (object)value.ToString();
        }
    }
}
