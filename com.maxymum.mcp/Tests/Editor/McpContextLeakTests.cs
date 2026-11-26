// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks a tool call's context does not outlive the call on the main thread, where it would leak into every later update callback.</summary>
    [TestFixture]
    public class McpContextLeakTests
    {
        internal static string SessionProbe() => "session=" + McpContext.SessionId;

        internal static async Task<string> AsyncSessionProbe()
        {
            await Task.Delay(1).ConfigureAwait(false);
            return "session=" + McpContext.SessionId;
        }

        [TearDown]
        public void TearDown()
        {
            McpContext.SetSessionId(null);
            McpContext.SetClientInfo(null, null);
            McpContext.SetProgressToken(null);
        }

        /// <summary>Call the binder's handler from a pool thread with the request context, while this main thread drains the queue.</summary>
        private static string Call(string probe)
        {
            var handler = UnityToolRegistration.CreateHandler(
                typeof(McpContextLeakTests).GetMethod(probe, BindingFlags.Static | BindingFlags.NonPublic));

            var task = Task.Run(() =>
            {
                McpContext.SetSessionId("request");
                McpContext.SetClientInfo("request-client", "2");
                McpContext.SetProgressToken(new JValue(42));
                return handler(new JObject(), CancellationToken.None);
            });
            var clock = Stopwatch.StartNew();
            while (!task.IsCompleted && clock.ElapsedMilliseconds < 10000)
            {
                MainThreadDispatcher.DrainQueue();
                Thread.Sleep(5);
            }
            Assert.IsTrue(task.IsCompleted, "the call never ran");
            return task.Result.Content[0].Text;
        }

        [TestCase(nameof(SessionProbe))]
        [TestCase(nameof(AsyncSessionProbe))]
        public void AToolCallLeavesTheMainThreadsContextAsItFoundIt(string probe)
        {
            McpContext.SetSessionId("ambient");
            McpContext.SetClientInfo("ambient-client", "1");

            var text = Call(probe);

            StringAssert.Contains("session=request", text, "the tool body did not see its own request's session");
            Assert.AreEqual("ambient", McpContext.SessionId, "the call's session id leaked into the main thread");
            Assert.AreEqual("ambient-client", McpContext.ClientName, "the call's client leaked into the main thread");
            Assert.IsNull(McpContext.ProgressToken, "the call's progress token leaked into the main thread");
        }
    }
}
