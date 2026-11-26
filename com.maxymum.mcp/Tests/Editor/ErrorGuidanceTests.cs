// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// What a failed call tells its two readers. The message is one short sentence a person can
    /// read. The hint tells the caller what to do next.
    /// </summary>
    [TestFixture]
    public class ErrorGuidanceTests : ToolTestBase
    {
        const string ProbeName = "__ErrorGuidanceProbe";
        GameObject _probe;

        [TearDown]
        public void DestroyProbe()
        {
            if (_probe != null) Object.DestroyImmediate(_probe);
        }

        static JObject Body(object result)
        {
            var r = Normalize(result);
            Assert.IsTrue(r.IsError, "expected an error result");
            return JObject.Parse(r.Content[0].Text);
        }

        // Suggestions point at a tool

        [Test]
        public void ANotFoundSuggestion_PointsAtTheTool_WithoutRepeatingWhatWasMissing()
        {
            var hint = Body(ToolError.NotFound("Virtual camera component on GameObject", "Rig", suggestion: "component_list"))["hint"].Value<string>();

            StringAssert.StartsWith("Call component_list", hint);
            StringAssert.DoesNotContain("Virtual camera", hint, "the hint pluralises what was missing into nonsense");
        }

        [Test]
        public void EveryNotFoundSuggestion_IsAToolName()
        {
            // A suggestion names a tool. Free text belongs in the hint.
            var real = ToolNameReferenceTests.RealToolNames();
            var offenders = new List<string>();
            int seen = 0;
            foreach (var file in Directory.GetFiles(Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor"), "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "ToolError.cs") continue;
                var src = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(src, @"suggestion:\s*"))
                {
                    // Prose in a comment ("/// suggestion: it is built at domain reload") is not a call.
                    int lineStart = src.LastIndexOf('\n', m.Index) + 1;
                    var before = src.Substring(lineStart, m.Index - lineStart).TrimStart();
                    if (before.StartsWith("//") || before.StartsWith("*")) continue;
                    var arg = ArgumentAt(src, m.Index + m.Length);
                    seen++;
                    if (arg.StartsWith("ToolName.Of(") || arg.StartsWith("McpToolNames.")) continue;
                    if (arg.Length > 1 && arg[0] == '"' && arg[arg.Length - 1] == '"' && real.Contains(arg.Substring(1, arg.Length - 2))) continue;
                    offenders.Add($"{Path.GetFileName(file)}:{src.Substring(0, m.Index).Split('\n').Length}  {arg}");
                }
            }
            Assert.Greater(seen, 100, "found almost no suggestions; the sweep would pass vacuously");
            Assert.IsEmpty(offenders, "a NotFound suggestion that is not a tool name (put prose in hint:):\n" + string.Join("\n", offenders));
        }

        [Test]
        public void NoErrorMessageNamesATool_ThatIsTheHintsJob()
        {
            // A client shows the person the message, never the hint, so a tool to call goes in the hint.
            var real = ToolNameReferenceTests.RealToolNames();
            var offenders = new List<string>();
            int seen = 0;
            foreach (var file in Directory.GetFiles(Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor"), "*.cs", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name == "ToolError.cs" || name == "McpToolResult.cs") continue;
                var src = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(src, @"\b(McpToolResult\.Error|ToolError\.(Conflict|Unsupported|InvalidArgument|WrongMode|UnityRefused))\s*\("))
                {
                    int lineStart = src.LastIndexOf('\n', m.Index) + 1;
                    var before = src.Substring(lineStart, m.Index - lineStart).TrimStart();
                    if (before.StartsWith("//") || before.StartsWith("*") || before.Contains("static McpToolResult")) continue;
                    seen++;
                    var message = ArgumentAt(src, m.Index + m.Length);
                    var hits = Regex.Matches(message, @"[a-z][a-z0-9]*(?:_[a-z0-9]+)+").Cast<Match>().Select(t => t.Value).Where(real.Contains).ToList();
                    if (message.Contains("ToolName.Of(")) hits.Add("ToolName.Of(...)");
                    if (message.Contains("McpToolNames.")) hits.Add("McpToolNames.*");
                    if (hits.Count > 0)
                        offenders.Add($"{name}:{src.Substring(0, m.Index).Split('\n').Length}  [{string.Join(", ", hits.Distinct())}]");
                }
            }
            Assert.Greater(seen, 300, "found almost no error calls; the sweep would pass vacuously");
            Assert.IsEmpty(offenders, "an error message (shown to the person) names a tool; move it to hint:\n" + string.Join("\n", offenders));
        }

        // Read the argument expression at start, up to the comma or parenthesis that ends it.
        static string ArgumentAt(string src, int start)
        {
            int depth = 0;
            bool inString = false;
            for (int i = start; i < src.Length; i++)
            {
                char c = src[i];
                if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }
                if (c == '"') inString = true;
                else if (c == '(') depth++;
                else if (c == ')') { if (depth == 0) return src.Substring(start, i - start).Trim(); depth--; }
                else if (c == ',' && depth == 0) return src.Substring(start, i - start).Trim();
            }
            return src.Substring(start).Trim();
        }

        [Test]
        public void AnImportSettingsCallOnTheWrongKindOfAsset_SaysWhatTheAssetIs()
        {
            // An asset that exists but is not an image is called that, not reported as missing.
            var message = Body(SpriteTools.GetImportSettings("Packages/com.maxymum.mcp/package.json"))["message"].Value<string>();

            StringAssert.DoesNotContain(" for not found", message);
            StringAssert.Contains("not an image", message);
        }

        // A tool that gave up waiting reads as a timeout

        [Test]
        public void ACancellationTheToolRaisedItself_ReadsAsATimeout()
        {
            // The client's cancel is caught earlier, so what reaches Unexpected is a tool's own timeout.
            foreach (var cause in new System.Exception[] { new System.Threading.Tasks.TaskCanceledException(), new System.TimeoutException("x") })
            {
                var body = Body(ToolError.Unexpected(cause, "debug_wait_for_compilation"));
                Assert.AreEqual("Timeout", body["kind"]?.Value<string>(), cause.GetType().Name);
                StringAssert.DoesNotContain("went wrong", body["message"].Value<string>());
                StringAssert.Contains("again", body["hint"]?.Value<string>() ?? "", "the caller is not told it may retry");
            }
        }

        // A missing component names what the object has

        [Test]
        public async Task AGameObjectWithoutTheComponent_SaysSo_AndTheHintNamesWhatItHas()
        {
            _probe = new GameObject(ProbeName);
            _probe.AddComponent<Light>();

            var result = await InvokeAsync(typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)), new JObject { ["gameObjectPath"] = ProbeName });
            var body = Body(result);

            StringAssert.Contains("has no Camera", body["message"].Value<string>());
            var hint = body["hint"]?.Value<string>();
            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("Light", hint);
            StringAssert.Contains("component_add", hint);
        }

        // A GameObject path that names nothing

        [Test]
        public void AGameObjectPathWithALeadingSlash_IsExplained()
        {
            _probe = new GameObject(ProbeName);
            var hint = Body(ToolError.NotFound("GameObject", "/" + ProbeName))["hint"]?.Value<string>();

            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("'" + ProbeName + "'", hint, "the hint does not give the path without the slash");
        }

        [Test]
        public void ANearMissGameObjectName_GetsADidYouMean()
        {
            _probe = new GameObject(ProbeName);
            var hint = Body(ToolError.NotFound("GameObject", ProbeName.Substring(0, ProbeName.Length - 1)))["hint"]?.Value<string>();

            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("Did you mean '" + ProbeName + "'", hint);
        }

        [Test]
        public void AMissingGameObject_PointsAtTheToolsThatFindOne()
        {
            var hint = Body(ToolError.NotFound("GameObject", "__NoSuchObjectAnywhere__"))["hint"]?.Value<string>();

            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("gameobject_find", hint);
        }

        // Bare not found errors tell the caller where to look

        [Test]
        public void AFileThatIsNotThere_TellsTheCallerHowPathsWork()
        {
            Assert.IsNotNull(Body(ToolError.FileNotFound("Nope.txt"))["hint"], "the caller is not told what to do");
        }

        [Test]
        public void AMissingAsset_PointsAtTheToolThatFindsOne()
        {
            var hint = Body(ToolError.NotFound("Asset", "Assets/__NoSuchAsset__.mat"))["hint"]?.Value<string>();
            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("asset_find", hint);
        }

        [Test]
        public void AComponentIndexOutOfRange_SaysHowManyThereAre()
        {
            _probe = new GameObject(ProbeName);
            var message = Body(ComponentTools.SetProperty(ProbeName, "Transform", "m_LocalPosition",
                new JObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 }, index: 3))["message"].Value<string>();

            StringAssert.Contains("has 1", message);
        }

        [Test]
        public void AnImportGivenANameInsteadOfAPath_AsksForTheFullPath()
        {
            // A bare package name is not looked up anywhere. The caller is told to pass the full path.
            var body = Body(AssetStoreTools.Import("My Pack Pro", interactive: false));

            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            StringAssert.Contains("full", body["hint"]?.Value<string>() ?? "");
        }

        [Test]
        public void AScriptingNameForAProperty_GetsTheSerializedName()
        {
            _probe = new GameObject(ProbeName);
            _probe.AddComponent<Rigidbody>();

            var hint = Body(ComponentTools.SetProperty(ProbeName, "Rigidbody", "mass", new JValue(2f)))["hint"]?.Value<string>();

            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("'m_Mass'", hint);
        }
    }
}
