// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Relay;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers the relay's side of the client configs and of the editor. That is the stdio entry, the switch
    /// between it and the HTTP entry, the build plan against this editor's Mono, and the paths the editor and
    /// the relay must both spell.
    /// </summary>
    [TestFixture]
    public class McpRelayConfigTests
    {
        private const string Key = ProjectMcpConfigWriter.ServerKey;
        private string _root;
        private RelayLaunch _launch;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "maxymum-relaycfg-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            ProjectMcpConfigWriter.ProjectRootOverride = _root;
            _launch = new RelayLaunch { Command = "C:/Unity/mono.exe", RelayExe = "C:/p/relay.exe", MonoPath = "C:/Unity/lib/net_4_x-win32" };
            ProjectMcpConfigWriter.RelayOverride = _launch;
        }

        [TearDown]
        public void TearDown()
        {
            ProjectMcpConfigWriter.ProjectRootOverride = null;
            ProjectMcpConfigWriter.RelayOverride = null;
            ProjectMcpConfigWriter.ForceDirectForTests = false;
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        private JObject Entry(string file, string container) =>
            (JObject)JObject.Parse(File.ReadAllText(Path.Combine(_root, file)))[container][Key];

        [Test]
        public void WithARelay_ClaudeAndVsCodeStartIt_OverStdio()
        {
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");

            foreach (var (file, container) in new[] { (".mcp.json", "mcpServers"), (".vscode/mcp.json", "servers") })
            {
                var e = Entry(file, container);
                Assert.AreEqual("stdio", (string)e["type"], file);
                Assert.AreEqual(_launch.Command, (string)e["command"], file);
                CollectionAssert.AreEqual(new[] { _launch.RelayExe, "--project", _root }, e["args"].ToObject<string[]>(), file);
                Assert.AreEqual(_launch.MonoPath, (string)e["env"]["MONO_PATH"], file);
                Assert.IsNull(e["url"], file + ": no port in a relay entry, so nothing in it can go stale");
            }
            StringAssert.Contains("url = \"http://127.0.0.1:3100/mcp/id\"", File.ReadAllText(Path.Combine(_root, ".codex", "config.toml")),
                "Codex keeps the HTTP entry");
        }

        [Test]
        public void WithARelay_TheEntryOutlivesTheServer()
        {
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");
            ProjectMcpConfigWriter.Sync(isRunning: false, 0, null);

            Assert.AreEqual("stdio", (string)Entry(".mcp.json", "mcpServers")["type"],
                "the relay answers 'Unity is not running' itself; removing it would strand a client started later");
            Assert.IsFalse(File.Exists(Path.Combine(_root, ".codex", "config.toml")), "the HTTP entry still goes");
        }

        [Test]
        public void SwitchingBetweenRelayAndHttp_LeavesNoKeysOfTheOther()
        {
            var path = Path.Combine(_root, ".mcp.json");
            File.WriteAllText(path, "{\"mcpServers\":{\"maxymum-unity\":{\"env\":{\"MINE\":\"1\"}}}}");

            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");
            ProjectMcpConfigWriter.ForceDirectForTests = true;
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");

            var e = Entry(".mcp.json", "mcpServers");
            Assert.AreEqual("http", (string)e["type"]);
            Assert.IsNull(e["command"]);
            Assert.IsNull(e["args"]);
            Assert.IsNull(e["env"]["MONO_PATH"]);
            Assert.AreEqual("1", (string)e["env"]["MINE"], "the person's own environment variables stay");

            ProjectMcpConfigWriter.ForceDirectForTests = false;
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");
            e = Entry(".mcp.json", "mcpServers");
            Assert.IsNull(e["url"]);
            Assert.AreEqual("1", (string)e["env"]["MINE"]);
        }

        [Test]
        public void ThePlan_FindsThisEditorsMonoCompilerAndSources()
        {
            var relayRoot = Path.Combine(_root, "relay");
            var plan = McpRelayBuilder.Plan(EditorApplication.applicationContentsPath, McpRelayBuilder.RelaySourceFolder(), relayRoot);

            Assert.IsNull(plan.Error, plan.Error);
            FileAssert.Exists(plan.Launch.Command);
            FileAssert.Exists(plan.Compiler);
            FileAssert.Exists(Path.Combine(plan.Launch.MonoPath, "mscorlib.dll"));
            Assert.That(plan.Sources, Has.Some.EndsWith("McpRelay.cs"));
            Assert.That(plan.Sources, Has.Some.EndsWith("RelayProgram.cs"));
            StringAssert.StartsWith(Path.GetFullPath(relayRoot), plan.Launch.RelayExe);

            var again = McpRelayBuilder.Plan(EditorApplication.applicationContentsPath, McpRelayBuilder.RelaySourceFolder(), relayRoot);
            Assert.AreEqual(plan.Launch.RelayExe, again.Launch.RelayExe, "the same sources build to the same place");
        }

        [Test]
        public void ThePlan_SaysWhyWhenThereIsNoMono()
        {
            var plan = McpRelayBuilder.Plan(_root, McpRelayBuilder.RelaySourceFolder(), _root);
            StringAssert.Contains("no Mono", plan.Error);
        }

        [Test]
        public void TheEditorAndTheRelay_NameTheSameFiles()
        {
            Assert.AreEqual(Path.GetFullPath(McpEndpointFile.FilePath),
                Path.GetFullPath(RelayEndpoint.FilePath(McpPaths.ProjectRoot)));
            Assert.AreEqual(Path.GetFullPath(McpPaths.LibraryRoot("McpAuthToken")),
                Path.GetFullPath(RelayEndpoint.AuthTokenPath(McpPaths.ProjectRoot)));
            Assert.AreEqual(Path.GetFullPath(McpPaths.Persistent("relay", "initialize.json")),
                Path.GetFullPath(RelayEndpoint.InitializeCachePath(McpPaths.ProjectRoot)));
        }
    }
}
