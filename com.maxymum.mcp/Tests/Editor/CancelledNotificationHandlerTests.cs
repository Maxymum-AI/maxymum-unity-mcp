// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class CancelledNotificationHandlerTests
    {
        private JsonRpcRouter _router;
        private System.IDisposable _isolation;

        [SetUp]
        public void SetUp()
        {
            _router = new JsonRpcRouter();
            CancelledNotificationHandler.Register(_router);
            // ClearAll on the real store would cancel every request in flight, this test run included.
            _isolation = CancellationRegistry.IsolateForTests();
        }

        [TearDown]
        public void TearDown()
        {
            CancellationRegistry.ClearAll();   // this fixture's own entries only
            _isolation?.Dispose();
        }

        [Test]
        public void Register_AddsHandlerForNotificationsCancelled()
        {
            Assert.IsTrue(
                _router.TryGetNotificationHandler("notifications/cancelled", out var handler),
                "notifications/cancelled handler should be registered");
            Assert.IsNotNull(handler);
        }

        [Test]
        public async Task Notification_WithKnownRequestId_CancelsThatRequest()
        {
            var cts = CancellationRegistry.Begin("req-42");
            var token = cts.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject { ["requestId"] = "req-42" });

            Assert.IsTrue(token.IsCancellationRequested);
            Assert.IsFalse(CancellationRegistry.Cancel("req-42"),
                "After the notification handler runs, the id should be removed from the registry");
        }

        [Test]
        public async Task Notification_WithNumericRequestId_CancelsThatRequest()
        {
            // JSON-RPC ids may be numbers. The registry keys by string, so a numeric id must still match.
            var cts = CancellationRegistry.Begin("17");
            var token = cts.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject { ["requestId"] = 17 });

            Assert.IsTrue(token.IsCancellationRequested);
        }

        [Test]
        public async Task Notification_WithUnknownRequestId_IsANoOp()
        {
            // A client often cancels a request that has just completed.
            var cts = CancellationRegistry.Begin("req-other");
            var token = cts.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject { ["requestId"] = "req-unknown" });

            Assert.IsFalse(token.IsCancellationRequested,
                "Unknown id must not collaterally cancel another in-flight request");
        }

        [Test]
        public async Task Notification_WithMissingRequestId_IsANoOp()
        {
            var cts = CancellationRegistry.Begin("req-still-alive");
            var token = cts.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject());

            Assert.IsFalse(token.IsCancellationRequested);
        }

        [Test]
        public async Task Notification_WithNullParams_IsANoOp()
        {
            var cts = CancellationRegistry.Begin("req-null-test");
            var token = cts.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(null);

            Assert.IsFalse(token.IsCancellationRequested);
        }

        [Test]
        public async Task Notification_OnlyCancelsTheMatchingRequest()
        {
            var ctsA = CancellationRegistry.Begin("a");
            var ctsB = CancellationRegistry.Begin("b");
            var ctsC = CancellationRegistry.Begin("c");
            var tokenA = ctsA.Token;
            var tokenB = ctsB.Token;
            var tokenC = ctsC.Token;
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject { ["requestId"] = "b" });

            Assert.IsFalse(tokenA.IsCancellationRequested);
            Assert.IsTrue(tokenB.IsCancellationRequested);
            Assert.IsFalse(tokenC.IsCancellationRequested);
        }

        [Test]
        public async Task Notification_TriggersTokenCallback()
        {
            var cts = CancellationRegistry.Begin("req-callback");
            int fired = 0;
            cts.Token.Register(() => Interlocked.Increment(ref fired));
            _router.TryGetNotificationHandler("notifications/cancelled", out var handler);

            await handler(new JObject { ["requestId"] = "req-callback" });

            Assert.AreEqual(1, fired);
        }
    }
}
