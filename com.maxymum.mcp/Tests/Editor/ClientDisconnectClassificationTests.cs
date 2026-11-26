// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks which exceptions mean the client left, which stays silent, and which mean a server fault, which logs a red Console error.
    /// A TaskCanceledException from the SSE writer on reload and an IOException from a hang up are disconnects. Anything else is an error.
    /// </summary>
    [TestFixture]
    public class ClientDisconnectClassificationTests
    {
        [Test]
        public void TheDisconnectFamily_IsRecognised()
        {
            // Each of these arrives on a response the peer has already abandoned.
            Assert.IsTrue(HttpTransport.IsClientGone(
                new IOException("Unable to write data to the transport connection: " +
                                "An existing connection was forcibly closed by the remote host.")));
            Assert.IsTrue(HttpTransport.IsClientGone(new SocketException(10054)));
            Assert.IsTrue(HttpTransport.IsClientGone(new HttpListenerException(64)));
            Assert.IsTrue(HttpTransport.IsClientGone(new ObjectDisposedException("response")));
            Assert.IsTrue(HttpTransport.IsClientGone(new OperationCanceledException()));
            Assert.IsTrue(HttpTransport.IsClientGone(new TaskCanceledExceptionStandIn()));
        }

        [Test]
        public void ItLooksThroughWRAPPING()
        {
            // A disconnect can arrive nested inside async wrappers, so a top level type check would miss it.
            var nested = new AggregateException("outer",
                new InvalidOperationException("middle", new IOException("connection closed")));
            Assert.IsTrue(HttpTransport.IsClientGone(nested));
        }

        [Test]
        public void ARealServerBug_IsStillAnError()
        {
            // A real server fault must reach the console.
            Assert.IsFalse(HttpTransport.IsClientGone(new NullReferenceException()));
            Assert.IsFalse(HttpTransport.IsClientGone(new InvalidOperationException("bad state")));
            Assert.IsFalse(HttpTransport.IsClientGone(new ArgumentOutOfRangeException("index")));
            Assert.IsFalse(HttpTransport.IsClientGone(
                new AggregateException(new FormatException("bad json"))));
        }

        [Test]
        public void NullIsNotADisconnect()
        {
            Assert.IsFalse(HttpTransport.IsClientGone(null));
        }

        // TaskCanceledException derives from OperationCanceledException. Naming it covers the
        // domain reload case without relying on the base type.
        private sealed class TaskCanceledExceptionStandIn : System.Threading.Tasks.TaskCanceledException
        {
        }
    }
}
