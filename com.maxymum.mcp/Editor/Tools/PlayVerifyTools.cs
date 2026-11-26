// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Run a short scripted play session and check observed values against expectations.</summary>
    /// <remarks>Steps may only be input and frame tools, so a verification cannot make an unapproved edit.</remarks>
    [McpToolGroup("Play")]
    internal static class PlayVerifyTools
    {
        const int MaxWatches = 8;
        const int MaxSamples = 2000;

        [McpTool("Verify behaviour in play mode. Runs 'steps' (play_* input tools and editor_step, as {tool, arguments}) while sampling 'watches' ({gameObjectPath, componentType, memberPath}) every game frame, keeps sampling until durationSeconds has passed, then checks 'expect' ({watch: index, op, value, of}) and the console. ops: == != > >= < <= changed unchanged; of: last (default), first, min, max. passed is true only if every step succeeded, every expectation held, the log checks held and game frames actually ran, in the window after the steps too. The game RUNS for whatever the steps leave of durationSeconds, even if the editor was paused or a stepped play_* step (tap, click, touch) paused it, and the editor is then left paused or running as it was before the call; durationSeconds 0 observes only the steps' own frames, so a paused run stays frame-exact. Edits are not allowed as steps — use batch_execute for those.",
            RequiresApproval = true)]
        public static async Task<object> Verify(
            [McpDescription("Steps as JSON array of {tool, arguments}; only play_* tools and editor_step.")] JArray steps = null,
            [McpDescription("Watches as JSON array of {gameObjectPath, componentType, memberPath}. Max 8.")] JArray watches = null,
            [McpDescription("Expectations as JSON array of {watch (index into watches), op, value, of}.")] JArray expect = null,
            [McpDescription("Regex patterns that must each match at least one console message during the run.")] JArray logsMustContain = null,
            [McpDescription("Regex patterns that must match no console message during the run.")] JArray logsMustNotContain = null,
            [McpDescription("Allow new console errors/exceptions during the run without failing it.")] bool allowNewErrors = false,
            [McpDescription("Minimum seconds to observe, counted from the first step; the game runs for what the steps leave of it. 0 = only the steps' own frames.")] [McpRange(0f, 30f)] float durationSeconds = 1f,
            CancellationToken cancellationToken = default)
        {
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("play mode", "edit mode",
                    hint: "behaviour is only observable while the game runs — enter play mode first via editor_play");

            var stepList = (steps ?? new JArray()).OfType<JObject>().ToList();
            foreach (var step in stepList)
            {
                var name = step["tool"]?.Value<string>();
                if (!IsAllowedStep(name))
                    return ToolError.InvalidArgument("steps", name ?? "<missing tool>",
                        hint: "steps may only be play_* input tools or editor_step; make edits with batch_execute first." + ToolNameSuggester.DidYouMean(name, AllowedStepNames(BatchTools.ServerResolver())));
            }
            var watchStates = (watches ?? new JArray()).Select(t => RuntimeTools.ResolveWatch(t as JObject)).ToList();
            if (watchStates.Count > MaxWatches)
                return ToolError.InvalidArgument("watches", watchStates.Count.ToString(), hint: $"max {MaxWatches} watches per call");
            if (!TryCompilePatterns(logsMustContain, out var mustContain, out var badPattern)
                || !TryCompilePatterns(logsMustNotContain, out var mustNotContain, out badPattern))
                return ToolError.InvalidArgument("logs pattern", badPattern, hint: "not a valid regular expression");

            // Sample on every editor tick, so frames that pass while a step is awaited are seen too.
            var start = EditorApplication.timeSinceStartup;
            var firstFrame = Time.frameCount;
            var lastFrame = -1;
            var sawPaused = false;
            void Tick()
            {
                sawPaused |= EditorApplication.isPaused;
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                var t = EditorApplication.timeSinceStartup - start;
                foreach (var w in watchStates) w.Sample(t, MaxSamples);
            }
            // The threaded log callback hears every thread, so a job's exception fails the check too. Hence the lock.
            var messages = new List<(string text, LogType type)>();
            void OnLog(string text, string stack, LogType type) { lock (messages) messages.Add((text, type)); }

            var stepResults = new List<object>();
            var stepsFailed = 0;
            // The pause state belongs to the caller, so the finally restores it.
            var pausedAtStart = EditorApplication.isPaused;
            var pausedAfterSteps = false;
            var windowLeft = false;
            var framesObserved = 0;
            EditorApplication.update += Tick;
            Application.logMessageReceivedThreaded += OnLog;
            try
            {
                Tick();
                var server = BatchTools.ServerResolver();
                foreach (var step in stepList)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = step["tool"].Value<string>();
                    var tool = server?.FindTool(name);
                    if (tool == null)
                    {
                        stepResults.Add(new { tool = name, ok = false, error = $"There is no tool '{name}'." + ToolNameSuggester.DidYouMean(name, AllowedStepNames(server)) });
                        stepsFailed++;
                        break;
                    }
                    var result = await tool.Handler(step["arguments"] as JObject ?? new JObject(), cancellationToken);
                    var text = result?.Content?.FirstOrDefault()?.Text;
                    stepResults.Add(new { tool = name, ok = result != null && !result.IsError, result = Truncate(text) });
                    if (result == null || result.IsError) { stepsFailed++; break; }
                }

                // Stepped play_* tools leave the editor paused, so the window resumes play. It clears the
                // pause on every tick, because Step() pauses again on each call.
                var framesBeforeWindow = Time.frameCount;
                windowLeft = EditorApplication.timeSinceStartup - start < durationSeconds;
                pausedAfterSteps = EditorApplication.isPaused;
                var resume = windowLeft && pausedAfterSteps;
                while (EditorApplication.isPlaying && KeepObserving(EditorApplication.timeSinceStartup - start,
                           durationSeconds, windowLeft, Time.frameCount != framesBeforeWindow))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (resume && EditorApplication.isPaused) EditorApplication.isPaused = false;
                    await Task.Yield();
                }
                Tick();
                framesObserved = Time.frameCount - framesBeforeWindow;
            }
            finally
            {
                EditorApplication.update -= Tick;
                Application.logMessageReceivedThreaded -= OnLog;
                if (EditorApplication.isPlaying && EditorApplication.isPaused != pausedAtStart)
                    EditorApplication.isPaused = pausedAtStart;
            }

            var framesAdvanced = Math.Max(0, Time.frameCount - firstFrame);
            List<(string text, LogType type)> seen;
            lock (messages) seen = messages.ToList();
            var expectations = (expect ?? new JArray()).OfType<JObject>()
                .Select(e => Evaluate(e, watchStates)).ToList();
            var errors = seen.Where(m => m.type == LogType.Error || m.type == LogType.Exception || m.type == LogType.Assert)
                .Select(m => Truncate(m.text)).ToList();
            var containResults = mustContain.Select(r => new { pattern = r.ToString(), matched = seen.Any(m => r.IsMatch(m.text)) }).ToList();
            var notContainResults = mustNotContain.Select(r => new { pattern = r.ToString(), matched = seen.Any(m => r.IsMatch(m.text)) }).ToList();

            var passed = stepsFailed == 0
                         && framesAdvanced > 0
                         && (!windowLeft || framesObserved > 0)
                         && expectations.All(e => e.Passed)
                         && containResults.All(r => r.matched)
                         && notContainResults.All(r => !r.matched)
                         && (allowNewErrors || errors.Count == 0);

            return new
            {
                passed,
                framesAdvanced,
                // The state the caller is left with, read after the finally put it back.
                editorPaused = EditorApplication.isPaused,
                note = ObservationNote(framesAdvanced, sawPaused, windowLeft, framesObserved,
                    pausedAfterSteps, EditorApplication.isPaused),
                steps = stepResults,
                expectations = expectations.Select(e => e.ToResult()).ToList(),
                logs = new
                {
                    newErrors = errors.Count,
                    firstErrors = errors.Take(5).ToList(),
                    mustContain = containResults,
                    mustNotContain = notContainResults
                },
                watches = watchStates.Select(w => w.ToResult()).ToList()
            };
        }

        /// <summary>Seconds past durationSeconds the window waits for its first game frame.</summary>
        internal const double FirstFrameGraceSeconds = 1.0;

        /// <summary>Decide whether the observation window goes on.</summary>
        /// <remarks>It runs for durationSeconds, then up to FirstFrameGraceSeconds more until a frame runs after the steps, since a sliver of window can miss a frame by chance.</remarks>
        internal static bool KeepObserving(double elapsedSeconds, float durationSeconds, bool windowLeft, bool frameRanSinceSteps)
            => elapsedSeconds < durationSeconds
               || (windowLeft && !frameRanSinceSteps && elapsedSeconds < durationSeconds + FirstFrameGraceSeconds);

        /// <summary>Explain a run where no game frame ran or a step's pause note no longer holds.</summary>
        /// <remarks>editor_pause toggles, so following a stale pause note would pause the running game.</remarks>
        internal static string ObservationNote(int framesAdvanced, bool sawPaused, bool windowLeft, int framesObserved,
            bool pausedAfterSteps, bool pausedNow)
        {
            var coverage = RuntimeTools.WatchCoverageNote(framesAdvanced, sawPaused);
            if (coverage != null) return coverage;
            if (windowLeft && framesObserved == 0)
                return "No game frame ran after the steps, so the window watched a FROZEN game and the run does "
                       + "not pass: \"unchanged\", the log checks and every value after the steps would hold "
                       + "trivially. The editor may not be ticking play mode (it can stall while unfocused) — "
                       + "focus the Game view and verify again.";
            if (pausedAfterSteps && !pausedNow)
                return "The steps paused the editor; play_verify ran the game for the window and left it RUNNING, "
                       + "as it was before the call. A step's \"editor_pause to resume\" is out of date: "
                       + "editor_pause toggles, so it would pause the game now.";
            return null;
        }

        static IEnumerable<string> AllowedStepNames(Maxymum.Mcp.Core.Server.McpServer server)
            => server?.Tools.Select(t => t.Name).Where(IsAllowedStep) ?? Enumerable.Empty<string>();

        /// <summary>Check that a step names a tool that never asks for approval.</summary>
        /// <remarks>Steps run through their handlers, past the approval gate.</remarks>
        internal static bool IsAllowedStep(string toolName)
            => !string.IsNullOrEmpty(toolName)
               && ((toolName.StartsWith("play_", StringComparison.Ordinal)
                    && toolName != ToolName.Of(typeof(PlayVerifyTools), nameof(Verify))
                    && toolName != "play_watch_values")
                   || toolName == "editor_step");

        static bool TryCompilePatterns(JArray patterns, out List<Regex> compiled, out string bad)
        {
            compiled = new List<Regex>();
            bad = null;
            foreach (var p in (patterns ?? new JArray()).Select(t => t.Value<string>()))
            {
                try { compiled.Add(new Regex(p)); }
                catch (ArgumentException) { bad = p; return false; }
            }
            return true;
        }

        static string Truncate(string text) => text == null || text.Length <= 500 ? text : text.Substring(0, 500) + "…";

        internal sealed class Outcome
        {
            public int Watch;
            public string Op, Of, Error;
            public JToken Expected;
            public object Actual;
            public bool Passed;

            public object ToResult() => new { watch = Watch, op = Op, of = Of, expected = Expected, actual = Actual, passed = Passed, error = Error };
        }

        /// <summary>Evaluate one expectation against the sampled watch it names.</summary>
        internal static Outcome Evaluate(JObject e, IReadOnlyList<RuntimeTools.WatchState> watches)
        {
            var o = new Outcome
            {
                Watch = e["watch"]?.Value<int?>() ?? -1,
                Op = e["op"]?.Value<string>() ?? "==",
                Of = e["of"]?.Value<string>() ?? "last",
                Expected = e["value"],
            };
            if (o.Watch < 0 || o.Watch >= watches.Count) { o.Error = "watch index out of range"; return o; }
            var w = watches[o.Watch];
            if (w.Error != null) { o.Error = w.Error; return o; }
            if (w.SampleCount == 0) { o.Error = "no samples"; return o; }

            if (o.Op == "changed" || o.Op == "unchanged")
            {
                var changed = w.IsNumeric ? w.Min != w.Max : w.ChangeCount > 0;
                o.Actual = changed;
                o.Passed = o.Op == "changed" ? changed : !changed;
                return o;
            }

            if (w.IsNumeric)
            {
                double? actual = o.Of switch
                {
                    "first" => w.FirstNumeric,
                    "min" => w.Min,
                    "max" => w.Max,
                    _ => w.LastNumeric
                };
                o.Actual = actual;
                if (actual == null || !TryReadNumber(o.Expected, out var expected))
                {
                    o.Error = "numeric watch needs a numeric value";
                    return o;
                }
                o.Passed = o.Op switch
                {
                    "==" => Math.Abs(actual.Value - expected) < 1e-4,
                    "!=" => Math.Abs(actual.Value - expected) >= 1e-4,
                    ">" => actual > expected,
                    ">=" => actual >= expected,
                    "<" => actual < expected,
                    "<=" => actual <= expected,
                    _ => false
                };
                if (!IsKnownOp(o.Op)) o.Error = $"unknown op '{o.Op}'";
                return o;
            }

            // A non numeric value compares by its serialized text.
            var text = o.Of == "first" ? w.FirstText : w.LastText;
            o.Actual = text == null ? null : JToken.Parse(text);
            var equal = o.Actual is JToken actualToken && JToken.DeepEquals(actualToken, o.Expected);
            if (o.Op == "==") o.Passed = equal;
            else if (o.Op == "!=") o.Passed = !equal;
            else o.Error = $"op '{o.Op}' needs a numeric watch";
            return o;
        }

        /// <summary>Read the expected number from the token, since JValue.ToString() uses the current culture.</summary>
        /// <remarks>A numeric string is read invariantly. A boolean is not a number.</remarks>
        static bool TryReadNumber(JToken token, out double value)
        {
            value = 0;
            switch (token?.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    value = (double)token;
                    return true;
                case JTokenType.String:
                    return double.TryParse((string)token, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out value);
                default:
                    return false;
            }
        }

        static bool IsKnownOp(string op) => op is "==" or "!=" or ">" or ">=" or "<" or "<=";
    }
}
