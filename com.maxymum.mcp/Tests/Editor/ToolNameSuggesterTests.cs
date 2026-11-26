// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>"Did you mean …?" for a tool name that names no tool.</summary>
    [TestFixture]
    [NoAutoStaticsCleanup] // a constant table of names

    public class ToolNameSuggesterTests
    {
        static readonly string[] Known =
        {
            "prefab_edit", "prefab_create", "gameobject_destroy", "gameobject_create",
            "play_tap_key", "play_click_mouse", "play_verify", "play_press_key", "play_release_key",
            "play_move_mouse", "play_set_gamepad", "editor_play", "scene_open",
        };

        [TestCase("PrefabEdit", "prefab_edit")]
        [TestCase("prefab-edit", "prefab_edit")]
        [TestCase("mcp__maxymum-unity__PrefabEdit", "prefab_edit")]
        [TestCase("GameObjectDestroy", "gameobject_destroy")]
        [TestCase("gameobject_destory", "gameobject_destroy")]
        public void ASpellingOfOneTool_SuggestsExactlyIt(string requested, string expected)
        {
            var (names, _) = ToolNameSuggester.Suggest(requested, Known);
            Assert.AreEqual(expected, names[0]);
        }

        [Test]
        public void AWordAlone_SuggestsTheToolsContainingIt_FewestExtraWordsFirst()
        {
            var (names, wordMatches) = ToolNameSuggester.Suggest("Play", Known);

            Assert.AreEqual(ToolNameSuggester.MaxSuggestions, names.Count);
            Assert.AreEqual(8, wordMatches, "every tool with a 'play' word");
            CollectionAssert.Contains(names, "play_verify");
            CollectionAssert.Contains(names, "editor_play");
            CollectionAssert.DoesNotContain(names, "scene_open");
        }

        [Test]
        public void TheSentence_CountsTheMatchesItCouldNotList()
        {
            var text = ToolNameSuggester.DidYouMean("play", Known);
            StringAssert.StartsWith(" Did you mean ", text);
            StringAssert.Contains("3 more tools contain 'play'", text);
        }

        [Test]
        public void NothingClose_SaysNothing()
        {
            Assert.AreEqual("", ToolNameSuggester.DidYouMean("zzzz", Known));
            Assert.AreEqual("", ToolNameSuggester.DidYouMean("", Known));
        }

        [Test]
        public async Task TheServer_SuggestsFromItsRegisteredTools()
        {
            var tools = new System.Collections.Generic.List<CoreToolRegistration>
            {
                new CoreToolRegistration("prefab_edit", "", null, (a, _) => Task.FromResult(McpToolResult.Success("ok"))),
                new CoreToolRegistration("scene_open", "", null, (a, _) => Task.FromResult(McpToolResult.Success("ok"))),
            };
            var router = new JsonRpcRouter();
            new ToolsHandler(() => tools, n => tools.Find(t => t.Name == n)).Register(router);
            var processor = new JsonRpcProcessor(router);

            var response = JObject.Parse((await processor.ProcessAsync(
                @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""PrefabEditor""}}")).ResponseJson);
            var message = response["error"]["message"].Value<string>();

            StringAssert.Contains("Did you mean prefab_edit", message);
            StringAssert.DoesNotContain("scene_open", message, "a tool nothing like the request was suggested");
        }
    }
}
