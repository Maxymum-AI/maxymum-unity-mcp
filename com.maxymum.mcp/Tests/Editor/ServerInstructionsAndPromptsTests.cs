// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity.Skills;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>A client gets the package conventions at initialize and the skills as prompts.</summary>
    [TestFixture]
    public class ServerInstructionsAndPromptsTests
    {
        static async Task<JObject> Call(JsonRpcProcessor processor, string method, JObject @params) =>
            JObject.Parse((await processor.ProcessAsync(new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = @params ?? new JObject()
            }.ToString())).ResponseJson);

        static (JsonRpcProcessor processor, SessionManager sessions) Server()
        {
            var sessions = new SessionManager();
            var router = new JsonRpcRouter();
            new InitializeHandler(sessions, "Test Server").Register(router);
            new PromptsHandler().Register(router);
            return (new JsonRpcProcessor(router), sessions);
        }

        [Test]
        public async Task AnExternalClientIsToldThePackagesConventionsOnInitialize()
        {
            var (processor, _) = Server();
            var instructions = (await Call(processor, "initialize", null))["result"]?["instructions"]?.Value<string>();

            Assert.IsNotNull(instructions, "initialize carries no instructions");
            foreach (var convention in new[] { "gameObjectPath", "[1]", "Assets/", "play mode", "offset" })
                StringAssert.Contains(convention, instructions, "the instructions leave out: " + convention);
            Assert.LessOrEqual(instructions.Length, 2000, "instructions ride on every session of every client; keep them short");
        }

        [Test]
        public async Task EveryInitializeCarriesTheInstructions()
        {
            var (processor, sessions) = Server();
            var unnamed = (await Call(processor, "initialize", null))["result"]?["instructions"]?.Value<string>();
            var named = (await Call(processor, "initialize", new JObject
            {
                ["clientInfo"] = new JObject { ["name"] = "claude-code", ["version"] = "2.1" },
                ["capabilities"] = new JObject { ["elicitation"] = new JObject() },
            }))["result"]?["instructions"]?.Value<string>();

            Assert.IsFalse(string.IsNullOrEmpty(unnamed), "an initialize without client info carries no instructions");
            Assert.IsFalse(string.IsNullOrEmpty(named), "a named client's initialize carries no instructions");
            Assert.AreEqual(unnamed, named, "the instructions do not depend on who asks");
            Assert.AreEqual(2, sessions.GetAllSessions().Count(), "each initialize opens its own session");
        }

        [Test]
        public async Task TheInstalledSkillsArePrompts()
        {
            var skills = SkillManager.ScanAll();
            if (skills.Count == 0) Assert.Ignore("no skills are installed in this project");
            var (processor, _) = Server();

            var init = await Call(processor, "initialize", null);
            Assert.IsNotNull(init["result"]?["capabilities"]?["prompts"], "the prompts capability is not declared");

            var listed = (await Call(processor, "prompts/list", null))["result"]?["prompts"] as JArray;
            Assert.IsNotNull(listed, "prompts/list answered no list");
            CollectionAssert.AreEquivalent(skills.Select(s => s.Name).ToList(), listed.Select(p => p["name"].Value<string>()).ToList());

            var first = skills[0];
            var got = (await Call(processor, "prompts/get", new JObject { ["name"] = first.Name }))["result"];
            Assert.AreEqual(first.Body, got?["messages"]?[0]?["content"]?["text"]?.Value<string>());
            Assert.AreEqual("user", got?["messages"]?[0]?["role"]?.Value<string>());

            var missing = await Call(processor, "prompts/get", new JObject { ["name"] = "__no_such_skill__" });
            Assert.AreEqual(JsonRpcError.InvalidParams, missing["error"]?["code"]?.Value<int>());
        }

        // A client that asks for resource templates gets an empty list, not "method not found".
        [Test]
        public async Task ResourceTemplatesAreAnsweredWithAnEmptyList()
        {
            var router = new JsonRpcRouter();
            new ResourcesHandler().Register(router);
            var answer = await Call(new JsonRpcProcessor(router), "resources/templates/list", null);
            Assert.IsNull(answer["error"], answer.ToString());
            Assert.AreEqual(0, (answer["result"]?["resourceTemplates"] as JArray)?.Count, answer.ToString());
        }
    }
}
