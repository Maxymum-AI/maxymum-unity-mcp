// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// <c>input_create_asset</c> accepts composites, so a full player-input asset takes one call.
    /// <para/>
    /// <c>input_create_asset</c> and <c>input_add_bindings</c> share one validator, one reflection
    /// resolver and one emitter. The composite path drifts easily, because <c>CompositeSyntax</c>
    /// is a struct whose <c>With()</c> returns a new value and its arity varies by package version.
    /// </summary>
    [TestFixture]
    public class CompositeBindingTests
    {
        private const string Folder = "Assets/__CompositeBindingTests";
        private const string AssetPath = Folder + "/Probe.inputactions";

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        private static JArray WasdMaps() => new JArray
        {
            new JObject
            {
                ["name"] = "Player",
                ["actions"] = new JArray
                {
                    new JObject
                    {
                        ["name"] = "Move",
                        ["type"] = "Value",
                        ["expectedControlType"] = "Vector2",
                        ["bindings"] = new JArray
                        {
                            new JObject
                            {
                                ["composite"] = "2DVector(mode=2)",
                                ["parts"] = new JObject
                                {
                                    ["Up"] = "<Keyboard>/w",
                                    ["Down"] = "<Keyboard>/s",
                                    ["Left"] = "<Keyboard>/a",
                                    ["Right"] = "<Keyboard>/d",
                                },
                            },
                        },
                    },
                    new JObject
                    {
                        ["name"] = "Jump",
                        ["type"] = "Button",
                        ["bindings"] = new JArray { new JObject { ["path"] = "<Keyboard>/space" } },
                    },
                },
            },
        };

        /// <summary>Read a tool's success result as JSON.</summary>
        private static JObject Result(object o) => JObject.FromObject(o);

        /// <summary>Read the error body from Content[0].Text.</summary>
        private static JObject ErrorBody(object o)
        {
            var res = o as McpToolResult;
            if (res == null || !res.IsError || res.Content == null || res.Content.Count == 0) return null;
            return JObject.Parse(res.Content[0].Text);
        }

        [Test]
        public void ACompositeIsAcceptedAndCounted()
        {
            var raw = InputSystemTools.CreateAsset(AssetPath, WasdMaps(), overwrite: true);
            var errorBody = ErrorBody(raw);
            var result = errorBody == null ? Result(raw) : new JObject();

            Assert.IsNull(errorBody, "Expected success, got: " + errorBody);
            Assert.AreEqual(1, result["compositesAdded"]?.Value<int>());
            Assert.AreEqual(4, result["partsAdded"]?.Value<int>());
            Assert.AreEqual(1, result["simpleAdded"]?.Value<int>());
            // The asset counts a composite root AND its parts as binding entries.
            Assert.AreEqual(6, result["bindingCount"]?.Value<int>());
        }

        [Test]
        public void TheSerialisedAssetIsARealComposite()
        {
            // The file must hold an isComposite root with isPartOfComposite children on the right keys.
            InputSystemTools.CreateAsset(AssetPath, WasdMaps(), overwrite: true);

            var json = JObject.Parse(File.ReadAllText(Path.GetFullPath(AssetPath)));
            var bindings = (JArray)json["maps"][0]["bindings"];

            var root = bindings.First(b => b["isComposite"]?.Value<bool>() == true);
            Assert.AreEqual("2DVector(mode=2)", root["path"]?.Value<string>());
            Assert.AreEqual("Move", root["action"]?.Value<string>());

            var parts = bindings.Where(b => b["isPartOfComposite"]?.Value<bool>() == true).ToList();
            Assert.AreEqual(4, parts.Count);
            CollectionAssert.AreEquivalent(
                new[] { "Up", "Down", "Left", "Right" },
                parts.Select(b => b["name"]?.Value<string>()).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { "<Keyboard>/w", "<Keyboard>/s", "<Keyboard>/a", "<Keyboard>/d" },
                parts.Select(b => b["path"]?.Value<string>()).ToArray());
        }

        [Test]
        public void EachPartKeepsItsOwnPath()
        {
            // CompositeSyntax.With returns a new value, so a missed reassign writes the last key into every part.
            InputSystemTools.CreateAsset(AssetPath, WasdMaps(), overwrite: true);

            var json = JObject.Parse(File.ReadAllText(Path.GetFullPath(AssetPath)));
            var parts = ((JArray)json["maps"][0]["bindings"])
                .Where(b => b["isPartOfComposite"]?.Value<bool>() == true)
                .ToList();

            var byName = parts.ToDictionary(
                b => b["name"].Value<string>(), b => b["path"].Value<string>());
            Assert.AreEqual("<Keyboard>/w", byName["Up"]);
            Assert.AreEqual("<Keyboard>/s", byName["Down"]);
            Assert.AreEqual("<Keyboard>/a", byName["Left"]);
            Assert.AreEqual("<Keyboard>/d", byName["Right"]);
        }

        [Test]
        public void SimpleBindingsStillWork()
        {
            var maps = new JArray
            {
                new JObject
                {
                    ["name"] = "Player",
                    ["actions"] = new JArray
                    {
                        new JObject
                        {
                            ["name"] = "Jump",
                            ["bindings"] = new JArray { new JObject { ["path"] = "<Keyboard>/space" } },
                        },
                    },
                },
            };
            var raw = InputSystemTools.CreateAsset(AssetPath, maps, overwrite: true);
            var errorBody = ErrorBody(raw);

            Assert.IsNull(errorBody, "Expected success, got: " + errorBody);
            var result = Result(raw);
            Assert.AreEqual(1, result["simpleAdded"]?.Value<int>());
            Assert.AreEqual(0, result["compositesAdded"]?.Value<int>());
        }

        // Rejections

        [Test]
        public void ABindingWithNeitherPathNorCompositeIsRejected()
        {
            var maps = MapsWithBinding(new JObject());
            var body = ErrorBody(InputSystemTools.CreateAsset(AssetPath, maps, overwrite: true));

            Assert.IsNotNull(body, "Expected a rejection.");
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            StringAssert.Contains("exactly one of", body["hint"]?.Value<string>());
        }

        [Test]
        public void ABindingWithBothPathAndCompositeIsRejected()
        {
            // Picking one silently would build an asset that differs from the request.
            var maps = MapsWithBinding(new JObject
            {
                ["path"] = "<Keyboard>/space",
                ["composite"] = "2DVector",
                ["parts"] = new JObject { ["Up"] = "<Keyboard>/w" },
            });
            var body = ErrorBody(InputSystemTools.CreateAsset(AssetPath, maps, overwrite: true));

            Assert.IsNotNull(body, "Expected a rejection.");
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
        }

        [Test]
        public void ACompositeWithNoPartsIsRejected()
        {
            // A composite with no parts looks fine in the inspector but reads zero input at runtime.
            var maps = MapsWithBinding(new JObject { ["composite"] = "2DVector" });
            var body = ErrorBody(InputSystemTools.CreateAsset(AssetPath, maps, overwrite: true));

            Assert.IsNotNull(body, "Expected a rejection.");
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            StringAssert.Contains("needs parts", body["hint"]?.Value<string>());
        }

        [Test]
        public void ACompositePartWithAnEmptyPathIsRejected()
        {
            var maps = MapsWithBinding(new JObject
            {
                ["composite"] = "2DVector",
                ["parts"] = new JObject { ["Up"] = "<Keyboard>/w", ["Down"] = "" },
            });
            var body = ErrorBody(InputSystemTools.CreateAsset(AssetPath, maps, overwrite: true));

            Assert.IsNotNull(body, "Expected a rejection.");
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            StringAssert.Contains("parts.Down", body["message"]?.Value<string>() ?? "");
        }

        [Test]
        public void NothingIsWrittenWhenValidationFails()
        {
            // Validation runs before the asset is built, so a rejected call must leave no file.
            InputSystemTools.CreateAsset(AssetPath, MapsWithBinding(new JObject()), overwrite: true);
            Assert.IsFalse(File.Exists(Path.GetFullPath(AssetPath)));
        }

        private static JArray MapsWithBinding(JObject binding) => new JArray
        {
            new JObject
            {
                ["name"] = "Player",
                ["actions"] = new JArray
                {
                    new JObject { ["name"] = "Move", ["bindings"] = new JArray { binding } },
                },
            },
        };
    }
}
