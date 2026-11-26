// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class InitializeHandlerTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;
        private SessionManager _sessionManager;

        [SetUp]
        public void SetUp()
        {
            _sessionManager = new SessionManager();
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);

            var handler = new InitializeHandler(_sessionManager, "Test Server");
            handler.Register(_router);
        }

        [Test]
        public async Task Initialize_NoVersionRequested_ReturnsLatestSupported()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["result"]["protocolVersion"]);
            // A client that requests nothing gets the server's latest supported revision.
            Assert.AreEqual("2025-06-18", response["result"]["protocolVersion"].Value<string>());
        }

        [Test]
        public async Task Initialize_ClientRequestsLatest_EchoesIt()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2025-06-18""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.AreEqual("2025-06-18", response["result"]["protocolVersion"].Value<string>());
        }

        [Test]
        public async Task Initialize_ClientRequestsSupportedOlderVersion_EchoesIt()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2025-03-26""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.AreEqual("2025-03-26", response["result"]["protocolVersion"].Value<string>());
        }

        [Test]
        public async Task Initialize_ClientRequestsUnsupportedVersion_ReturnsLatestSupported()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2099-01-01""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.AreEqual("2025-06-18", response["result"]["protocolVersion"].Value<string>());
        }

        [Test]
        public async Task Initialize_ReturnsServerInfo()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var serverInfo = response["result"]["serverInfo"];
            Assert.IsNotNull(serverInfo);
            Assert.AreEqual("Test Server", serverInfo["name"].Value<string>());
            Assert.IsNotNull(serverInfo["version"]);
        }

        [Test]
        public async Task Initialize_ReportsTheTitleAndVersionItWasGiven()
        {
            var router = new JsonRpcRouter();
            new InitializeHandler(new SessionManager(), "test-server",
                serverTitle: "Test Server", serverVersion: "1.2.3").Register(router);
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await new JsonRpcProcessor(router).ProcessAsync(request);

            var serverInfo = JObject.Parse(result.ResponseJson)["result"]["serverInfo"];
            Assert.AreEqual("test-server", serverInfo["name"].Value<string>());
            Assert.AreEqual("Test Server", serverInfo["title"].Value<string>());
            Assert.AreEqual("1.2.3", serverInfo["version"].Value<string>());
        }

        [Test]
        public void TheServerAndItsWebRequests_ReportThePackageVersion()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(McpServerBootstrap).Assembly);
            Assert.IsNotNull(package, "the package that holds the bootstrap was not found");
            var declared = JObject.Parse(File.ReadAllText(Path.Combine(package.resolvedPath, "package.json")))["version"].Value<string>();

            Assert.AreEqual(declared, McpServerBootstrap.PackageVersion);
            Assert.AreEqual("MaxymumUnityMCP/" + declared, McpServerBootstrap.UserAgent);
        }

        [Test]
        public void TheServerName_IsTheKeyTheClientConfigFilesUse()
        {
            Assert.AreEqual(ProjectMcpConfigWriter.ServerKey, new McpServerConfig().ServerName);
        }

        [Test]
        public async Task Initialize_AdvertisesToolCapability()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var capabilities = response["result"]["capabilities"];
            Assert.IsNotNull(capabilities);
            Assert.IsNotNull(capabilities["tools"]);
            Assert.IsTrue(capabilities["tools"]["listChanged"].Value<bool>());
        }

        [Test]
        public async Task Initialize_AdvertisesLoggingCapability()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var capabilities = response["result"]["capabilities"];
            Assert.IsNotNull(capabilities["logging"],
                "Server emits notifications/message and honors logging/setLevel — must declare logging.");
            Assert.AreEqual(JTokenType.Object, capabilities["logging"].Type,
                "Spec: the logging capability is declared as an (empty) object.");
        }

        [Test]
        public async Task Initialize_AdvertisesResourcesCapability()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var capabilities = response["result"]["capabilities"];
            Assert.IsNotNull(capabilities["resources"],
                "Editor-context providers are exposed via resources/list + resources/read — must declare resources.");
            Assert.AreEqual(JTokenType.Object, capabilities["resources"].Type,
                "Spec: the resources capability is declared as an object.");
        }

        [Test]
        public async Task Initialize_DoesNotAdvertiseElicitationAsServerCapability()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var capabilities = response["result"]["capabilities"];
            Assert.IsNull(capabilities["elicitation"],
                "Elicitation is a CLIENT capability in the MCP spec; the server must not declare it.");
        }

        [Test]
        public async Task Initialize_ClientDeclaresElicitation_SetsSessionFlag()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""capabilities"":{""elicitation"":{}}}}";
            await _processor.ProcessAsync(request);

            var session = _sessionManager.GetAllSessions().Single();
            Assert.IsTrue(session.ClientDeclaredElicitation);
        }

        [Test]
        public async Task Initialize_ClientWithoutElicitationCapability_FlagIsFalse()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""capabilities"":{}}}";
            await _processor.ProcessAsync(request);

            var session = _sessionManager.GetAllSessions().Single();
            Assert.IsFalse(session.ClientDeclaredElicitation);
        }

        [Test]
        public async Task Initialize_NoCapabilitiesAtAll_ElicitationFlagIsFalse()
        {
            // Clients before 2025-06-18 cannot declare elicitation, so missing capabilities mean no elicitation.
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            await _processor.ProcessAsync(request);

            var session = _sessionManager.GetAllSessions().Single();
            Assert.IsFalse(session.ClientDeclaredElicitation);
        }

        [Test]
        public async Task Initialize_CreatesSession()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            await _processor.ProcessAsync(request);

            var sessions = _sessionManager.GetAllSessions();
            Assert.IsTrue(sessions.Count() > 0);
        }

        [Test]
        public async Task Initialize_MultipleRequests_CreateSeparateSessions()
        {
            var request1 = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{}}";
            var request2 = @"{""jsonrpc"":""2.0"",""id"":2,""method"":""initialize"",""params"":{}}";

            await _processor.ProcessAsync(request1);
            await _processor.ProcessAsync(request2);

            var sessions = _sessionManager.GetAllSessions();
            Assert.AreEqual(2, sessions.Count());
        }

        [Test]
        public async Task Initialized_Notification_IsAccepted()
        {
            var notification = @"{""jsonrpc"":""2.0"",""method"":""notifications/initialized"",""params"":{}}";
            var result = await _processor.ProcessAsync(notification);

            Assert.IsTrue(result.IsNotification);
        }
    }
}
