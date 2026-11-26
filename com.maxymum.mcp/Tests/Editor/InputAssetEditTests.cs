// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Edits to an existing .inputactions asset. Maps and actions are added and removed, and one
    /// binding is edited or removed. Checked against the file on disk.
    /// </summary>
    [TestFixture]
    public class InputAssetEditTests : ToolTestBase
    {
        const string Fixture = "InputAssetEdit";
        string _path;

        [SetUp]
        public void MakeAsset()
        {
            if (ToolHelpers.FindType("UnityEngine.InputSystem.InputActionAsset") == null) Assert.Ignore("InputSystem not installed");
            _path = EnsureScratchFolder(Fixture) + "/Edits.inputactions";
            AssertSuccess(InputSystemTools.CreateAsset(_path, new JArray(new JObject
            {
                ["name"] = "Player",
                ["actions"] = new JArray(new JObject
                {
                    ["name"] = "Jump",
                    ["bindings"] = new JArray(new JObject { ["path"] = "<Keyboard>/space" }, new JObject { ["path"] = "<Gamepad>/buttonSouth" }),
                }),
            })));
        }

        [TearDown]
        public void RemoveAsset() => DeleteScratchFolder(Fixture);

        Task<McpToolResult> Call(string method, JObject args)
        {
            args["path"] = _path;
            return InvokeAsync(typeof(InputSystemTools).GetMethod(method, BindingFlags.Public | BindingFlags.Static), args);
        }

        JObject OnDisk() => JObject.Parse(File.ReadAllText(Path.GetFullPath(_path)));
        JObject Map(string name) => OnDisk()["maps"].Cast<JObject>().FirstOrDefault(m => m["name"]?.Value<string>() == name);
        JArray Bindings(string map, string action) =>
            new JArray(Map(map)["bindings"].Where(b => b["action"]?.Value<string>() == action));

        [Test]
        public async Task MapsAndActionsAreAddedAndRemoved()
        {
            AssertSuccess(await Call("AddActionMap", new JObject { ["map"] = "UI" }));
            Assert.IsNotNull(Map("UI"), "the map was not added");

            AssertSuccess(await Call("AddAction", new JObject
            {
                ["map"] = "Player", ["action"] = "Fire", ["type"] = "Button", ["bindingPath"] = "<Mouse>/leftButton",
            }));
            Assert.IsTrue(Map("Player")["actions"].Any(a => a["name"]?.Value<string>() == "Fire"), "the action was not added");
            Assert.AreEqual("<Mouse>/leftButton", Bindings("Player", "Fire").Single()["path"]?.Value<string>());

            AssertSuccess(await Call("RemoveAction", new JObject { ["map"] = "Player", ["action"] = "Jump" }));
            Assert.IsFalse(Map("Player")["actions"].Any(a => a["name"]?.Value<string>() == "Jump"), "the action is still there");
            Assert.AreEqual(0, Bindings("Player", "Jump").Count, "its bindings were left behind");

            AssertSuccess(await Call("RemoveActionMap", new JObject { ["map"] = "UI" }));
            Assert.IsNull(Map("UI"), "the map is still there");

            AssertError(await Call("AddAction", new JObject { ["map"] = "NoSuchMap", ["action"] = "X" }), "NotFound");
        }

        [Test]
        public async Task OneBindingIsEditedOrRemoved()
        {
            AssertSuccess(await Call("SetBinding", new JObject
            {
                ["map"] = "Player", ["action"] = "Jump", ["bindingIndex"] = 1, ["bindingPath"] = "<Gamepad>/buttonEast",
            }));
            Assert.AreEqual("<Gamepad>/buttonEast", Bindings("Player", "Jump")[1]["path"]?.Value<string>());

            AssertSuccess(await Call("RemoveBinding", new JObject { ["map"] = "Player", ["action"] = "Jump", ["bindingIndex"] = 0 }));
            var left = Bindings("Player", "Jump");
            Assert.AreEqual(1, left.Count);
            Assert.AreEqual("<Gamepad>/buttonEast", left[0]["path"]?.Value<string>());

            AssertError(await Call("RemoveBinding", new JObject { ["map"] = "Player", ["action"] = "Jump", ["bindingIndex"] = 5 }), "InvalidArgument");
        }
    }
}
