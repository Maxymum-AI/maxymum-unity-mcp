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
    /// Checks a client leaving mid response counts as normal traffic, since the socket is already closed and nobody receives the 500.
    /// The check goes by exception type, because Windows localises the message text.
    /// </summary>
    [TestFixture]
    public class ClientDisconnectTests
    {
        [Test]
        public void ASocketExceptionIsADisconnect()
        {
            Assert.IsTrue(HttpTransport.IsClientDisconnect(new SocketException(10054)));
        }

        [Test]
        public void TheMonoTransportIOExceptionIsADisconnect()
        {
            // Mono reports a disconnect as a bare IOException carrying the transport message.
            var ex = new IOException(
                "Unable to write data to the transport connection: An existing connection was forcibly closed by the remote host.");
            Assert.IsTrue(HttpTransport.IsClientDisconnect(ex));
        }

        [Test]
        public void AWrappedSocketExceptionIsADisconnect()
        {
            // Async plumbing often wraps the socket error as an inner exception.
            var ex = new IOException("write failed", new SocketException(10053));
            Assert.IsTrue(HttpTransport.IsClientDisconnect(ex));
        }

        [Test]
        public void ADeeplyWrappedSocketExceptionIsStillADisconnect()
        {
            var ex = new AggregateException("outer",
                new InvalidOperationException("middle", new SocketException(10054)));
            Assert.IsTrue(HttpTransport.IsClientDisconnect(ex));
        }

        [Test]
        public void ADisposedResponseStreamIsADisconnect()
        {
            Assert.IsTrue(HttpTransport.IsClientDisconnect(new ObjectDisposedException("stream")));
        }

        [Test]
        public void AnHttpListenerExceptionIsADisconnect()
        {
            Assert.IsTrue(HttpTransport.IsClientDisconnect(new HttpListenerException(64)));
        }

        [Test]
        public void ARealDiskFailureIsNotADisconnect()
        {
            // A file fault arrives as an IOException subclass and must still count as an error.
            Assert.IsFalse(HttpTransport.IsClientDisconnect(new FileNotFoundException("missing.cs")));
            Assert.IsFalse(HttpTransport.IsClientDisconnect(new DirectoryNotFoundException("no dir")));
        }

        [Test]
        public void AnOrdinaryBugIsNotADisconnect()
        {
            Assert.IsFalse(HttpTransport.IsClientDisconnect(new NullReferenceException()));
            Assert.IsFalse(HttpTransport.IsClientDisconnect(new InvalidOperationException("Collection was modified")));
        }

        [Test]
        public void NullIsNotADisconnect()
        {
            Assert.IsFalse(HttpTransport.IsClientDisconnect(null));
        }
    }
}
