// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ClientResponseRouterTests
    {
        [SetUp]
        public void SetUp()
        {
            // The router's pending requests are static and shared with the live server, so each test starts from empty.
            ClientResponseRouter.ClearAll();
        }

        [TearDown]
        public void TearDown()
        {
            ClientResponseRouter.ClearAll();
        }

        [Test]
        public void CreatePending_ReturnsSequentialIds()
        {
            var (id1, _) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));
            var (id2, _) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));

            Assert.IsTrue(id1.StartsWith("srv-"));
            Assert.IsTrue(id2.StartsWith("srv-"));
            Assert.AreNotEqual(id1, id2);

            // Clean up by resolving them
            ClientResponseRouter.HandleResponse(new JValue(id1), new JObject());
            ClientResponseRouter.HandleResponse(new JValue(id2), new JObject());
        }

        [Test]
        public void IdsAreNeverReused_AfterAReload()
        {
            // A reload clears the router but not the session, and the spec forbids reusing an id in a session.
            var (before, _) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));
            ClientResponseRouter.ClearAll();   // as before a reload
            var (after, _) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));
            StringAssert.StartsWith("srv-", after);
            Assert.AreNotEqual(before, after);
        }

        [Test]
        public void AnAnswerFromAnotherSession_ResolvesNothing()
        {
            var (id, response) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30), sessionId: "session-A");

            ClientResponseRouter.HandleResponse(new JValue(id), new JObject(), sessionId: "session-B");
            Assert.IsFalse(response.IsCompleted, "another session's answer must not resolve it");
            ClientResponseRouter.HandleResponse(new JValue(id), new JObject(), sessionId: null);
            Assert.IsFalse(response.IsCompleted, "nor an answer that names no session");

            ClientResponseRouter.HandleResponse(new JValue(id), new JObject(), sessionId: "session-A");
            Assert.IsTrue(response.IsCompleted);
        }

        [Test]
        public void HandleResponse_CompletesPendingTask()
        {
            var (requestId, responseTask) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));

            var responseMessage = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = requestId,
                ["result"] = new JObject
                {
                    ["action"] = "accept",
                    ["content"] = new JObject { ["value"] = "test" }
                }
            };

            ClientResponseRouter.HandleResponse(new JValue(requestId), responseMessage);

            // HandleResponse completes the task synchronously. Awaiting could deadlock on Unity's SyncContext.
            Assert.IsTrue(responseTask.IsCompleted, "task not completed after HandleResponse");
            var result = responseTask.Result;
            Assert.AreEqual("accept", result["result"]["action"].Value<string>());
        }

        [Test]
        public void HandleResponse_UnknownId_DoesNotThrow()
        {
            Assert.DoesNotThrow(() =>
            {
                ClientResponseRouter.HandleResponse(new JValue("srv-nonexistent"), new JObject());
            });
        }

        [Test, Timeout(5000)]
        public void Timeout_FaultsTaskWithTimeoutException()
        {
            var (_, responseTask) = ClientResponseRouter.CreatePending(TimeSpan.FromMilliseconds(50));

            // The timeout fires on the thread pool, so blocking the main thread is safe.
            var ex = Assert.Throws<AggregateException>(() => responseTask.Wait(TimeSpan.FromSeconds(2)));
            Assert.IsInstanceOf<TimeoutException>(ex.InnerException);
            Assert.IsTrue(ex.InnerException.Message.Contains("did not respond"));
        }

        [Test]
        public void MultiplePendingRequests_ResolveIndependently()
        {
            var (id1, task1) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));
            var (id2, task2) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(30));

            var msg2 = new JObject { ["result"] = new JObject { ["which"] = "second" } };
            var msg1 = new JObject { ["result"] = new JObject { ["which"] = "first" } };

            ClientResponseRouter.HandleResponse(new JValue(id2), msg2);
            ClientResponseRouter.HandleResponse(new JValue(id1), msg1);

            // Task.Wait bounds the wait. NUnit's [Timeout] aborts threads, which is unreliable in EditMode.
            var timeout = TimeSpan.FromSeconds(5);
            if (!task1.Wait(timeout))
                Assert.Fail($"task1 did not complete within {timeout.TotalSeconds}s of HandleResponse");
            if (!task2.Wait(timeout))
                Assert.Fail($"task2 did not complete within {timeout.TotalSeconds}s of HandleResponse");

            var result1 = task1.Result;
            var result2 = task2.Result;

            Assert.AreEqual("first", result1["result"]["which"].Value<string>());
            Assert.AreEqual("second", result2["result"]["which"].Value<string>());
        }
    }
}
