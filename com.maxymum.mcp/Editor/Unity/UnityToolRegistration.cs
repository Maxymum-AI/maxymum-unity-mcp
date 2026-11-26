// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    internal static class UnityToolRegistration
    {
        public static Func<JObject, CancellationToken, Task<McpToolResult>> CreateHandler(MethodInfo method)
        {
            var parameters = method.GetParameters();
            var returnType = method.ReturnType;
            var isAsync = typeof(Task).IsAssignableFrom(returnType);
            var toolAttribute = method.GetCustomAttribute<McpToolAttribute>();
            var sceneOnly = toolAttribute?.SceneOnly == true;
            // A read only tool hears nothing about undo records it did not make.
            var readOnly = toolAttribute != null
                           && McpToolAnnotations.IsReadOnly(toolAttribute.Effect, toolAttribute.RequiresApproval);

            return async (arguments, cancellationToken) =>
            {
                // Read the request context before the hop to the main thread.
                var sessionId = McpContext.SessionId;
                var clientName = McpContext.ClientName;
                var clientVersion = McpContext.ClientVersion;
                var progressToken = McpContext.ProgressToken;
                var requestStream = McpContext.RequestStream;

                // Captured here because the hop to the main thread does not carry it.
                var transportCall = TransportCallRecords.CurrentKey;

                // Set on the main thread, where isPlaying is valid, at the moment the body runs.
                var wasPlaying = false;

                // Null until the body runs, so a call abandoned in the queue rolls nothing back.
                CallRollback rollback = null;
                // Set when the main thread already decided a failure, so only a running call hops back.
                CallRollback.Outcome? decided = null;

                // Shared by every progress report on this call, because MCP requires the value to increase.
                var stallReports = 0;
                // Report a stalled main thread as progress, which explains the wait and resets the client's idle timer.
                Action<TimeSpan> whileStalled = since =>
                {
                    if (progressToken == null || string.IsNullOrEmpty(sessionId)) return;
                    var reports = System.Threading.Interlocked.Increment(ref stallReports);
                    _ = McpNotify.ProgressAsync(sessionId, progressToken, reports, null,
                        $"Waiting: the Unity editor's main thread has not responded for {(int)since.TotalSeconds}s, "
                        + "most likely a modal dialog waiting for a person. This call is queued and runs as soon "
                        + "as the editor responds.");
                };
                Action<TimeSpan> whileUndoStalled = since =>
                {
                    if (progressToken == null || string.IsNullOrEmpty(sessionId)) return;
                    var reports = System.Threading.Interlocked.Increment(ref stallReports);
                    _ = McpNotify.ProgressAsync(sessionId, progressToken, reports, null,
                        $"The call failed and is waiting for the Unity editor's main thread to undo what it changed; "
                        + $"it has not responded for {(int)since.TotalSeconds}s, most likely a modal dialog waiting for a person.");
                };

                // A writing call waits while a checkpoint reads the project, or .meta writes fail and the snapshot catches it half done.
                object result;
                TransportCallRecords.NoteQueued(transportCall);
                var snapshotWait = System.Diagnostics.Stopwatch.StartNew();
                var nextSnapshotReport = TimeSpan.FromSeconds(5);
                while (true)
                {
                var waitForSnapshot = false;
                result = await MainThreadDispatcher.InvokeUnlessCancelledAsync(() =>
                    {
                        if (!readOnly && GitCheckpointStore.IsReadingProjectForOthers)
                        {
                            waitForSnapshot = true;
                            return null;
                        }

                        // From here the body runs: a reload can no longer report this call as not run.
                        TransportCallRecords.NoteRan(transportCall);

                        if (sceneOnly) wasPlaying = Application.isPlaying;

                        // An unfocused editor runs no play mode frames unless an agent call keeps it going.
                        AgentKeepsPlayModeRunning.NoteToolCall();

                        // One undo group per call, because back to back calls raise no input events and would share one.
                        rollback = CallRollback.Open(readOnly);

                        // Scoped to this call, because a plain Set inside EditorApplication.update would outlive it.
                        using var requestContext = McpContext.PushRequest(sessionId, clientName, clientVersion,
                            progressToken, requestStream);
                        using var transportCallScope = TransportCallRecords.Push(transportCall);

                        object raw;
                        try
                        {
                            raw = InvokeCore(method, parameters, arguments, cancellationToken);
                        }
                        catch (Exception ex)
                        {
                            CallRollback.Mark(ex, rollback.RollBack());
                            throw;
                        }

                        // A task that already failed rolls back here, so a quick error never waits behind a modal.
                        if (raw is Task pending)
                        {
                            if (!pending.IsCompleted) rollback.MarkBodyEnd();
                            else if (TaskFailed(pending)) decided = rollback.RollBack();
                        }

                        if (raw is McpToolResult failed && failed.IsError)
                            return CallRollback.WithNote(failed, rollback.RollBack());
                        return raw;
                    }, cancellationToken, whileStalled);
                if (!waitForSnapshot) break;

                if (snapshotWait.Elapsed >= nextSnapshotReport && progressToken != null && !string.IsNullOrEmpty(sessionId))
                {
                    nextSnapshotReport += TimeSpan.FromSeconds(15);
                    var reports = System.Threading.Interlocked.Increment(ref stallReports);
                    _ = McpNotify.ProgressAsync(sessionId, progressToken, reports, null,
                        $"Waiting {(int)snapshotWait.Elapsed.TotalSeconds}s for a checkpoint to finish reading the project; this call runs as soon as it has.");
                }
                await Task.Delay(100).ConfigureAwait(false);
                }

                if (result is Task task)
                {
                    // Undo is main thread only, so an async failure rolls back through the dispatcher.
                    try { await task.ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        CallRollback.Mark(ex, decided ?? await RollBackOnMainThreadAsync(rollback, cancellationToken, whileUndoStalled).ConfigureAwait(false));
                        throw;
                    }
                    var taskResult = NormalizeTaskResult(method, task, out var taskEncoding);
                    if (taskResult.IsError)
                        taskResult = CallRollback.WithNote(taskResult,
                            decided ?? await RollBackOnMainThreadAsync(rollback, cancellationToken, whileUndoStalled).ConfigureAwait(false));
                    return WithPlayModeWarning(taskResult, sceneOnly && wasPlaying,
                                               taskEncoding == ResultEncoding.Prose);
                }

                var normalized = NormalizeResult(method, result, out var encoding);
                return WithPlayModeWarning(normalized, sceneOnly && wasPlaying,
                                           encoding == ResultEncoding.Prose);
            };
        }

        /// <summary>Roll back a failed async call on the main thread, reporting progress while it waits. A caller that left is answered at once and the rollback still runs later.</summary>
        private static async Task<CallRollback.Outcome> RollBackOnMainThreadAsync(CallRollback rollback,
            CancellationToken cancellationToken, Action<TimeSpan> whileStalled)
        {
            try
            {
                return await MainThreadDispatcher.InvokeUnlessCancelledAsync(() => rollback.RollBack(),
                    cancellationToken, whileStalled).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Nobody waits for the answer, so log the outcome and catch any throw.
                _ = MainThreadDispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var outcome = rollback.RollBack();
                        if (outcome == CallRollback.Outcome.Undone)
                            McpLogger.Log("[Maxymum MCP] A tool call that failed after its caller left had its changes undone.");
                        else if (outcome != CallRollback.Outcome.Nothing)
                            McpLogger.Warn($"[Maxymum MCP] A tool call that failed after its caller left kept its changes ({outcome}).");
                    }
                    catch (Exception e)
                    {
                        McpLogger.Warn($"[Maxymum MCP] Undoing a cancelled tool call's changes failed. {e}");
                    }
                });
                return CallRollback.Outcome.Nothing;
            }
        }

        // Check whether a finished task threw, was cancelled or returned an error result.
        private static bool TaskFailed(Task task)
        {
            if (task.IsFaulted || task.IsCanceled) return true;
            var type = task.GetType();
            if (!type.IsGenericType) return false;
            return type.GetProperty("Result")?.GetValue(task) is McpToolResult r && r.IsError;
        }

        /// <summary>Parse a JSON looking string for a parameter that is not a string, since some models send arrays and objects as strings. Approval gates read arguments through this too, so they see what the binder binds.</summary>
        internal static JToken CoerceJsonString(JToken token, Type parameterType)
        {
            if (token == null || token.Type != JTokenType.String || parameterType == typeof(string)) return token;
            var raw = token.Value<string>();
            var trimmed = raw?.TrimStart();
            if (string.IsNullOrEmpty(trimmed) || (trimmed[0] != '[' && trimmed[0] != '{')) return token;
            try { return JToken.Parse(raw); }
            catch { return token; /* The binder reports the type mismatch. */ }
        }

        /// <summary>Read batch_execute's calls argument the way the binder binds it.</summary>
        internal static JArray BatchCalls(JObject arguments) => CoerceJsonString(arguments?["calls"], typeof(JArray)) as JArray;

        /// <summary>Add a play mode warning to a SceneOnly tool's result when it ran in play mode. It warns, because scene work in play mode can be intended. A JSON object gets a playModeWarning field, prose gets the text appended, and anything else gets a separate block.</summary>
        internal static McpToolResult WithPlayModeWarning(
            McpToolResult result, bool warn, bool allowProseAppend = true)
        {
            if (!warn || result == null || result.IsError) return result;
            var block = result.Content != null && result.Content.Count > 0 ? result.Content[0] : null;
            var text = block?.Text;
            if (string.IsNullOrEmpty(text)) return AsSeparateBlock(result);

            if (text[0] == '{')
            {
                try
                {
                    var obj = JObject.Parse(text);
                    if (obj["playModeWarning"] != null) return result; // the tool said it better itself
                    obj["playModeWarning"] = PlayModeWarningText;
                    block.Text = obj.ToString(Newtonsoft.Json.Formatting.None);
                    return result;
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    // Not an object, so carry the warning alongside.
                }
            }
            else if (allowProseAppend && text[0] != '[')
            {
                if (text.Contains(PlayModeWarningText)) return result;
                block.Text = text + "\n\n" + PlayModeWarningText;
                return result;
            }

            return AsSeparateBlock(result);
        }

        /// <summary>Add the warning as its own content block, leaving the payload intact. MCP content is a list, so clients render a second text block.</summary>
        private static McpToolResult AsSeparateBlock(McpToolResult result)
        {
            if (result.Content == null) return result;
            foreach (var c in result.Content)
                if (c?.Text != null && c.Text.Contains(PlayModeWarningText)) return result;

            result.Content.Add(McpContent.TextContent(PlayModeWarningText));
            return result;
        }

        internal const string PlayModeWarningText =
            "The editor is in PLAY MODE, and this tool changed the loaded SCENE — so Unity will "
            + "discard this change when play mode stops, along with everything else created since "
            + "Play started. Asset and script writes are NOT affected; only scene state is. If "
            + "that was intentional (building or probing live play-mode state), carry on. If you "
            + "meant the change to persist, stop play mode with editor_stop and redo it in edit "
            + "mode — do not assume it survived, and re-read the scene before concluding anything "
            + "about it.";

        private static object InvokeCore(MethodInfo method, ParameterInfo[] parameters, JObject arguments, CancellationToken cancellationToken)
        {
            // Validate names first, so a typo gets a clear error and not a parameter bound to null.
            var validationError = ValidateInput(parameters, arguments);
            if (validationError != null)
                return validationError;

            var args = new object[parameters.Length];

            // The parameter being bound, named by the catch below.
            string currentParamName = null;

            // A binding error names the parameter. method.Invoke stays outside the try, so a tool error is not blamed on binding.
            try
            {
            for (int i = 0; i < parameters.Length; i++)
            {
                var param = parameters[i];
                currentParamName = param.Name;

                // A CancellationToken parameter is not in the schema and takes the request's token.
                if (param.ParameterType == typeof(CancellationToken))
                {
                    args[i] = cancellationToken;
                    continue;
                }

                if (UnityObjectResolver.IsAbstractComponent(param.ParameterType))
                {
                    var (hostField, typeField) = UnityObjectResolver.GetAbstractComponentFieldNames(param.Name);
                    var hostToken = arguments?[hostField];
                    var typeToken = arguments?[typeField];
                    var hostError = ExpectStringPath(hostField, hostToken, parameters, out var hostPath);
                    if (hostError != null) return hostError;
                    var typeError = ExpectStringPath(typeField, typeToken, parameters, out var typeName);
                    if (typeError != null) return typeError;

                    if (string.IsNullOrEmpty(hostPath) && string.IsNullOrEmpty(typeName) && param.HasDefaultValue)
                    {
                        args[i] = param.DefaultValue;
                        continue;
                    }

                    var component = UnityObjectResolver.ResolveAbstractComponent(hostPath, typeName, out var missingKind);
                    if (component == null)
                    {
                        if (MissingComponentType(missingKind) is string lacking)
                            return ToolError.MissingComponent(lacking, hostPath);
                        var missingValue = missingKind == "Component" ? typeName : hostPath;
                        return ToolError.NotFound(missingKind, missingValue ?? "");
                    }
                    args[i] = component;
                    continue;
                }

                if (UnityObjectResolver.IsResolvable(param.ParameterType))
                {
                    var fieldName = UnityObjectResolver.GetPathFieldName(param);
                    var pathToken = arguments?[fieldName];
                    var pathError = ExpectStringPath(fieldName, pathToken, parameters, out var path);
                    if (pathError != null) return pathError;

                    if (string.IsNullOrEmpty(path))
                    {
                        if (param.HasDefaultValue)
                        {
                            args[i] = param.DefaultValue;
                            continue;
                        }
                        // ValidateInput catches a missing key but not an empty path.
                        return ArgumentError($"Missing required path: '{fieldName}'", null, parameters);
                    }

                    var resolved = UnityObjectResolver.Resolve(param.ParameterType, path, out var missingKind);
                    if (resolved == null)
                    {
                        if (MissingComponentType(missingKind) is string lacking)
                            return ToolError.MissingComponent(lacking, path);
                        return ToolError.NotFound(missingKind, path);
                    }
                    // A path no scene object has falls back to a prefab asset, which a SceneOnly tool must not edit.
                    if (resolved is GameObject && UnityEditor.EditorUtility.IsPersistent(resolved)
                        && method.GetCustomAttribute<McpToolAttribute>()?.SceneOnly == true
                        && !TakesAnAsset(param))
                    {
                        return ArgumentError(
                            $"'{path}' is a prefab asset, and this tool changes objects in the open scene.",
                            "instantiate it first (prefab_instantiate) to change a scene copy, or edit the asset with "
                            + "prefab_set_properties / prefab_open. Nothing was changed.", parameters);
                    }
                    args[i] = resolved;
                    continue;
                }

                JToken token = arguments?[param.Name];

                if (token != null && token.Type != JTokenType.Null)
                {
                    token = CoerceJsonString(token, param.ParameterType);

                    // {"y":1} for a Vector3 would leave x and z at 0, so refuse a partial value.
                    var partial = UnityJsonSchemaExtensions.DescribeMissingComponents(token, param.ParameterType, $"Parameter '{param.Name}'");
                    if (partial != null) return ArgumentError(partial, null, parameters);
                    token = UnityJsonSchemaExtensions.WithDefaults(token, param.ParameterType);

                    object value;
                    try
                    {
                        // A fraction for a whole number parameter would deserialize truncated.
                        if (token.Type == JTokenType.Float && IsWholeNumberType(param.ParameterType)
                            && token.Value<double>() % 1 != 0)
                            return ArgumentError(BadScalarMessage(param, token), null, parameters);
                        value = McpJsonSerializer.DeserializeFromJToken(token, param.ParameterType);
                    }
                    catch (Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is FormatException
                                               || ex is InvalidCastException || ex is OverflowException)
                    {
                        var plain = BadScalarMessage(param, token);
                        if (plain != null) return ArgumentError(plain, null, parameters);

                        // The usual mistake is an array or object sent as a JSON string, so the hint shows the shape.
                        var isList = param.ParameterType == typeof(JArray) || param.ParameterType.IsArray
                            || (param.ParameterType.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(param.ParameterType));
                        var sampleShape = isList
                            ? $"\"{param.Name}\": [ ... ]   (NOT \"{param.Name}\": \"[ ... ]\")"
                            : $"\"{param.Name}\": {{ ... }}   (NOT \"{param.Name}\": \"{{ ... }}\")";
                        return ArgumentError(
                            isList ? $"{param.Name} must be a list of values." : $"{param.Name} has the wrong shape.",
                            $"Pass it as a native JSON value, not a JSON-encoded string: {sampleShape}. Underlying error: {ex.Message}",
                            parameters);
                    }

                    // Some clients send an absent string as "null", so an optional string treats it as unset.
                    if (value is string s && s == "null"
                        && param.ParameterType == typeof(string)
                        && param.HasDefaultValue && param.DefaultValue == null)
                    {
                        value = null;
                    }

                    args[i] = value;
                }
                else if (param.HasDefaultValue)
                {
                    args[i] = param.DefaultValue;
                }
                else if (!param.ParameterType.IsValueType || IsNullable(param.ParameterType))
                {
                    args[i] = null;
                }
                else
                {
                    args[i] = Activator.CreateInstance(param.ParameterType);
                }
            }
            }
            catch (Exception ex)
            {
                // Unwrap one level so a reflection wrapper does not hide the cause.
                var cause = ex.InnerException ?? ex;
                var paramHint = currentParamName != null ? $" while binding parameter '{currentParamName}'" : "";
                return ArgumentError(
                    $"Failed to bind tool arguments{paramHint}: {cause.GetType().Name}: {cause.Message}", null, parameters);
            }

            return method.Invoke(null, args);
        }

        /// <summary>Retired parameter names and their replacements. A call using one still fails, and the error names the replacement.</summary>
        [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // a constant table, not state
        internal static readonly IReadOnlyDictionary<string, string> RetiredParameterNames =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["assetPath"] = "path",
                ["savePath"] = "path",
            };

        /// <summary>Suggest the valid parameter a caller most likely meant. Try a retired name, a case difference, the Path suffix, then one close spelling. A tie suggests nothing, because a wrong guess costs a turn.</summary>
        internal static string SuggestParameter(string unknown, ICollection<string> validNames, out bool renamed,
            IReadOnlyDictionary<string, string> renamedHere = null)
        {
            renamed = false;
            if (string.IsNullOrEmpty(unknown) || validNames == null || validNames.Count == 0) return null;
            if ((RetiredParameterNames.TryGetValue(unknown, out var replacement)
                    || (renamedHere != null && renamedHere.TryGetValue(unknown, out replacement)))
                && validNames.Contains(replacement))
            {
                renamed = true;
                return replacement;
            }
            foreach (var v in validNames)
                if (string.Equals(v, unknown, StringComparison.OrdinalIgnoreCase)) return v;
            // An object parameter is {name}Path on the wire, too far from {name} for the spelling check.
            foreach (var v in validNames)
                if (string.Equals(v, unknown + "Path", StringComparison.OrdinalIgnoreCase)) return v;

            string best = null;
            int bestDistance = int.MaxValue, ties = 0;
            foreach (var v in validNames)
            {
                var d = EditDistance(unknown.ToLowerInvariant(), v.ToLowerInvariant());
                if (d < bestDistance) { best = v; bestDistance = d; ties = 0; }
                else if (d == bestDistance) ties++;
            }
            if (bestDistance <= 2 && ties == 0 && unknown.Length > 3) return best;
            return null;
        }

        private static int EditDistance(string a, string b)
        {
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                (prev, cur) = (cur, prev);
            }
            return prev[b.Length];
        }

        // A schema type is a name, or a list of names for a parameter that takes several kinds of value
        // (a JToken parameter lists them all).
        static string TypeText(JToken type) =>
            type is JArray several ? string.Join(" or ", several.Select(t => t.Value<string>())) : type?.Value<string>();

        /// <summary>Describe the tool's parameters one per line, from the input schema plus the method's defaults. Every argument error ends with it so the model can retry.</summary>
        internal static string DescribeParameters(ParameterInfo[] parameters)
        {
            var schema = JsonSchemaGenerator.GenerateToolSchema(parameters);
            var properties = schema["properties"] as JObject;
            if (properties == null || !properties.HasValues) return "This tool takes no parameters.";
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in (schema["required"] as JArray) ?? new JArray()) required.Add(r.Value<string>());
            var defaults = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var p in parameters)
                if (p.HasDefaultValue && p.DefaultValue != null && !UnityObjectResolver.IsResolvable(p.ParameterType)
                    && !UnityObjectResolver.IsAbstractComponent(p.ParameterType))
                    defaults[p.Name] = p.DefaultValue;

            var sb = new System.Text.StringBuilder("Parameters of this tool:");
            foreach (var prop in properties.Properties())
            {
                var s = prop.Value as JObject ?? new JObject();
                var type = TypeText(s["type"]) ?? "any JSON value";
                var values = s["enum"] as JArray;
                if (type == "array")
                {
                    var itemType = TypeText((s["items"] as JObject)?["type"]);
                    values ??= (s["items"] as JObject)?["enum"] as JArray;
                    type = itemType != null ? $"array of {itemType}" : "array";
                }
                var facts = type;
                if (values != null && values.Count > 0)
                    facts += ", one of: " + string.Join(", ", values.Select(v => v.ToString()));
                var min = s["minimum"]; var max = s["maximum"];
                if (min != null && max != null) facts += $", {FormatRangeValue(min.Value<double>())}..{FormatRangeValue(max.Value<double>())}";
                else if (min != null) facts += $", >= {FormatRangeValue(min.Value<double>())}";
                else if (max != null) facts += $", <= {FormatRangeValue(max.Value<double>())}";
                var need = required.Contains(prop.Name) ? "required"
                    : defaults.TryGetValue(prop.Name, out var d) ? "default " + FormatDefault(d)
                    : "optional";
                facts += (values != null && values.Count > 0 ? "; " : ", ") + need;

                // Strip the schema's "(optional)" or "(default X)" suffix, which the line already states.
                var description = System.Text.RegularExpressions.Regex.Replace(
                    s["description"]?.Value<string>() ?? "", @"\s*\((optional|default [^()]*)\)\s*$", "");
                sb.Append($"\n- {prop.Name} ({facts})");
                if (description.Length > 0) sb.Append(": ").Append(description);
            }
            return sb.ToString();
        }

        private static string FormatDefault(object value) =>
            Maxymum.Mcp.Core.Registration.JsonSchemaGenerator.FormatDefault(value) ?? (value is string ? "\"\"" : value.ToString());

        // Describe a scalar the binder cannot use. Arrays and objects get shape advice instead.
        private static string BadScalarMessage(ParameterInfo param, JToken token)
        {
            var type = Nullable.GetUnderlyingType(param.ParameterType) ?? param.ParameterType;
            var got = token.Type == JTokenType.String ? $"'{token}'" : token.ToString(Newtonsoft.Json.Formatting.None);
            if (got.Length > 60) got = got.Substring(0, 57) + "...";
            if (type.IsEnum) return $"Invalid {param.Name}: {got}. Allowed: {string.Join(", ", Enum.GetNames(type))}";
            if (type == typeof(bool)) return $"{param.Name} must be true or false; got {got}.";
            if (IsWholeNumberType(type)) return $"{param.Name} must be a whole number; got {got}.";
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
                return $"{param.Name} must be a number; got {got}.";
            return null;
        }

        private static bool IsWholeNumberType(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
                || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);
        }

        // Extract the type from UnityObjectResolver's "<Type> component on GameObject" kind, which gets
        // its own error.
        private static string MissingComponentType(string missingKind)
        {
            const string suffix = " component on GameObject";
            return missingKind != null && missingKind.EndsWith(suffix, StringComparison.Ordinal)
                ? missingKind.Substring(0, missingKind.Length - suffix.Length)
                : null;
        }

        /// <summary>Build an argument error that ends with the tool's parameters.</summary>
        private static McpToolResult ArgumentError(string message, string hint, ParameterInfo[] parameters)
        {
            var described = DescribeParameters(parameters);
            return ToolError.InvalidArgument(message, hint: string.IsNullOrEmpty(hint) ? described : hint + "\n" + described);
        }

        /// <summary>Reject unknown keys, missing required parameters and out of range numbers before binding.</summary>
        private static McpToolResult ValidateInput(ParameterInfo[] parameters, JObject arguments)
        {
            // Unity object parameters are addressed by path fields on the wire.
            var validNames = new HashSet<string>();
            Dictionary<string, string> renamedHere = null;
            var requiredNames = new List<string>();
            foreach (var p in parameters)
            {
                if (p.ParameterType == typeof(CancellationToken)) continue;

                if (UnityObjectResolver.IsAbstractComponent(p.ParameterType))
                {
                    var (hostField, typeField) = UnityObjectResolver.GetAbstractComponentFieldNames(p.Name);
                    validNames.Add(hostField);
                    validNames.Add(typeField);
                    if (!p.HasDefaultValue)
                    {
                        requiredNames.Add(hostField);
                        requiredNames.Add(typeField);
                    }
                    continue;
                }

                if (UnityObjectResolver.IsResolvable(p.ParameterType))
                {
                    var fieldName = UnityObjectResolver.GetPathFieldName(p);
                    validNames.Add(fieldName);
                    // Map this tool's old per type name, such as cameraPath, to the current one.
                    var oldName = UnityObjectResolver.GetPathFieldName(p.Name);
                    if (oldName != fieldName) (renamedHere ??= new Dictionary<string, string>())[oldName] = fieldName;
                    if (!p.HasDefaultValue) requiredNames.Add(fieldName);
                    continue;
                }

                validNames.Add(p.Name);
                if (!p.HasDefaultValue && !IsNullable(p.ParameterType))
                    requiredNames.Add(p.Name);
            }

            if (arguments != null)
            {
                List<string> unknown = null;
                foreach (var prop in arguments.Properties())
                {
                    if (validNames.Contains(prop.Name)) continue;
                    (unknown ??= new List<string>()).Add(prop.Name);
                }
                if (unknown != null)
                {
                    var described = new List<string>();
                    foreach (var name in unknown)
                    {
                        var suggestion = SuggestParameter(name, validNames, out var renamed, renamedHere);
                        described.Add(suggestion == null ? name
                            : renamed ? $"{name} (renamed to '{suggestion}')"
                            : $"{name} (did you mean '{suggestion}'?)");
                    }
                    return ArgumentError(
                        $"Unknown parameter(s): {string.Join(", ", described)}. Nothing was run.",
                        validNames.Count > 0 ? "Retry with the corrected name(s)." : null, parameters);
                }
            }

            List<string> missing = null;
            foreach (var name in requiredNames)
            {
                var token = arguments?[name];
                if (token != null && token.Type != JTokenType.Null) continue;
                (missing ??= new List<string>()).Add(name);
            }
            if (missing != null)
            {
                return ArgumentError($"Missing required parameter(s): {string.Join(", ", missing)}", null, parameters);
            }

            // Clients do not always honour the schema's range. Reject rather than clamp, so the model can fix the call.
            List<string> outOfRange = null;
            foreach (var p in parameters)
            {
                var range = p.GetCustomAttribute<McpRangeAttribute>();
                if (range == null) continue;

                var token = arguments?[p.Name];
                if (token == null) continue; // Absent, so the default applies.

                if (!TryReadNumber(token, out var value))
                    continue; // The binder reports a wrong type.

                if (value >= range.Min && value <= range.Max) continue;

                (outOfRange ??= new List<string>()).Add(
                    $"{p.Name}={FormatRangeValue(value)} " +
                    $"(allowed {FormatRangeValue(range.Min)}..{FormatRangeValue(range.Max)})");
            }
            if (outOfRange != null)
            {
                return ArgumentError(
                    $"Parameter(s) out of range: {string.Join("; ", outOfRange)}",
                    "Pass a value inside the stated inclusive range.", parameters);
            }

            return null;
        }

        /// <summary>Read a token as a number for the range check, accepting a numeric string, which the binder also accepts. Parse invariantly, because JSON is not locale bound.</summary>
        private static bool TryReadNumber(JToken token, out double value)
        {
            value = 0;
            switch (token.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    value = token.Value<double>();
                    return true;
                case JTokenType.String:
                    return double.TryParse(
                        token.Value<string>(),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out value);
                default:
                    return false;
            }
        }

        /// <summary>Format a range bound invariantly and without a trailing .0, since the model may echo it back.</summary>
        private static string FormatRangeValue(double d)
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            // The magnitude guard keeps the (long) cast from overflowing on a nonsense value.
            return d == Math.Floor(d) && Math.Abs(d) < 1e15
                ? ((long)d).ToString(invariant)
                : d.ToString("0.####", invariant);
        }

        /// <summary>How a tool's structured payload reached the wire.</summary>
        internal enum ResultEncoding
        {
            /// <summary>The tool produced the text itself, as a string or its own McpToolResult.</summary>
            Prose,
            Json,
            Toon,
        }

        /// <summary>Pick TOON for a tool's result, or JSON when the tool declares an outputSchema. MCP requires structuredContent that matches the schema, and that is built by parsing JSON.</summary>
        internal static ResultEncoding EncodingFor(MethodInfo method)
        {
            var declared = method?.GetCustomAttribute<McpToolAttribute>()?.OutputSchema;
            return string.IsNullOrEmpty(declared) ? ResultEncoding.Toon : ResultEncoding.Json;
        }

        private static McpToolResult NormalizeResult(MethodInfo method, object result,
                                                     out ResultEncoding encoding)
        {
            encoding = ResultEncoding.Prose;

            if (result == null)
                return McpToolResult.Success("");

            // An error result and a raw string go out as the tool made them, whatever the default encoding.
            if (result is McpToolResult toolResult)
                return toolResult;

            if (result is string str)
                return McpToolResult.Success(str);

            encoding = EncodingFor(method);

            if (encoding == ResultEncoding.Toon)
            {
                try
                {
                    return McpToolResult.Success(ToonWriter.Write(result));
                }
                catch (Exception e)
                {
                    // This should not happen, so log the fallback.
                    McpLogger.Error("[Maxymum MCP] TOON encoding failed for '" + (method?.Name ?? "?")
                                    + "'; falling back to JSON. " + e.GetType().Name + ": " + e.Message);
                    encoding = ResultEncoding.Json;
                }
            }

            return McpToolResult.Success(McpJsonSerializer.Serialize(result));
        }

        private static McpToolResult NormalizeTaskResult(MethodInfo method, Task task,
                                                        out ResultEncoding encoding)
        {
            encoding = ResultEncoding.Prose;

            var taskType = task.GetType();
            if (!taskType.IsGenericType)
                return McpToolResult.Success("");

            var resultProp = taskType.GetProperty("Result");
            var result = resultProp?.GetValue(task);
            return NormalizeResult(method, result, out encoding);
        }

        private static bool IsNullable(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>);
        }

        // Check whether a GameObject parameter takes an asset, by its name or description.
        private static bool TakesAnAsset(ParameterInfo param)
        {
            var name = param.Name ?? "";
            if (name.IndexOf("prefab", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            var description = param.GetCustomAttribute<McpDescriptionAttribute>()?.Description ?? "";
            return description.IndexOf("asset", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Read a path field as a string, with a clear error when the token is not a string.</summary>
        private static McpToolResult ExpectStringPath(string fieldName, JToken token, ParameterInfo[] parameters, out string path)
        {
            path = null;
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.String)
            {
                return ArgumentError(
                    $"Parameter '{fieldName}' must be a string path, got JSON {token.Type}. " +
                    $"Pass the path directly, not wrapped in an array or object.", null, parameters);
            }
            var value = token.Value<string>();
            // Some clients send the string "null" for an absent value.
            if (value == "null") return null;
            path = value;
            return null;
        }
    }
}
