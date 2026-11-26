// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers a listener that is bound but never accepts, which answers nothing, so a client waits out its whole timeout.
    /// Two defects cause it. The accept loop gives up without releasing the socket, or a busy port that is our own orphan is skipped in silence.
    /// </summary>
    [TestFixture]
    public class OrphanedPortTests
    {
        private sealed class FakeHistory : IMcpPortHistory
        {
            internal readonly List<int> Bound = new List<int>();
            internal readonly List<int> Released = new List<int>();
            internal readonly HashSet<int> Earlier = new HashSet<int>();

            public void NoteBound(int port) => Bound.Add(port);
            public void NoteReleased(int port) => Released.Add(port);
            public bool WasBoundEarlierThisSession(int port) => Earlier.Contains(port);
        }

        private IMcpPortHistory _saved;
        private FakeHistory _history;

        [SetUp]
        public void SetUp()
        {
            _saved = HttpTransport.PortHistory;
            _history = new FakeHistory();
            HttpTransport.PortHistory = _history;
        }

        [TearDown]
        public void TearDown() => HttpTransport.PortHistory = _saved;

        /// <summary>Create a transport with the least wiring that still binds a real socket.</summary>
        private static HttpTransport NewTransport(int port) => new HttpTransport(
            port, "orphan-test",
            new JsonRpcProcessor(new JsonRpcRouter(), logRequests: false),
            new SessionManager(), new OriginValidator(null), allowRemoteAccess: false);

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        [Test]
        public void ABoundPortIsRecorded_BeforeAnythingElseCanThrow()
        {
            // An unrecorded held port is the orphan the history names, so record at bind time.
            var port = FreePort();
            using (var t = NewTransport(port))
            {
                t.Start();
                Assert.IsTrue(t.IsRunning, "precondition: the transport bound a port");
                CollectionAssert.Contains(_history.Bound, t.BoundPort);
            }
        }

        [Test]
        public void ACleanTeardownFORGETSThePort()
        {
            // Otherwise every closed port stays listed and the orphan warning fires for healthy ports.
            var port = FreePort();
            int bound;
            using (var t = NewTransport(port))
            {
                t.Start();
                bound = t.BoundPort;
            }

            CollectionAssert.Contains(_history.Released, bound);
        }

        [Test]
        public void DisposingReleasesThePort_SoItBindsAgainImmediately()
        {
            // Port reuse relies on a released port being reclaimable.
            var port = FreePort();
            using (var first = NewTransport(port))
            {
                first.Start();
                Assert.AreEqual(port, first.BoundPort, "precondition: bound the port we asked for");
            }

            using (var second = NewTransport(port))
            {
                second.Start();
                Assert.AreEqual(port, second.BoundPort,
                    "the same port must be reclaimable, or every restart drifts one port higher");
            }
        }

        /// <summary>Hold the port with a bare listener and no owning transport, as a domain reload leaves it.</summary>
        private static System.Net.HttpListener Squat(int port)
        {
            var l = new System.Net.HttpListener();
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            l.Start();   // bound, never accepting
            return l;
        }

        [Test]
        public void AnOrphanedPortIsDIAGNOSED_NotSilentlyDriftedPast()
        {
            // Clients pinned to the old port hang, so the log must name the orphan and not only the fallback.
            var port = FreePort();
            var orphan = Squat(port);
            try
            {
                _history.Earlier.Add(port);   // "we bound this earlier and never released it"

                using (var next = NewTransport(port))
                {
                    LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex(
                        "ORPHANED listener from this same editor session"));
                    next.Start();

                    Assert.AreNotEqual(port, next.BoundPort, "it still has to fall back and serve");
                    Assert.IsTrue(next.IsRunning);
                }
            }
            finally
            {
                try { orphan.Stop(); } catch { }
                try { orphan.Close(); } catch { }
            }
        }

        [Test]
        public void APortHeldByOurOwnLIVETransportIsNotAnOrphan()
        {
            // A live transport's port is in the history too. Only a port missing from the live set is an orphan.
            var port = FreePort();
            using (var live = NewTransport(port))
            {
                live.Start();
                Assert.IsTrue(live.IsRunning, "precondition: our own transport holds the port");

                _history.Earlier.Add(port);   // the session history legitimately lists it

                using (var next = NewTransport(port))
                {
                    // Unity fails the test on any stray Debug.LogError, so no LogAssert.Expect is needed.
                    next.Start();
                    Assert.AreNotEqual(port, next.BoundPort, "still falls back, just without alarm");
                    Assert.IsTrue(next.IsRunning);
                }
            }
        }

        [Test]
        public void APortHeldBySOMEONEELSEIsNotReportedAsOurOrphan()
        {
            // The history tells another app's port from our leak. Restarting Unity fixes only the leak.
            var port = FreePort();
            using (var squatter = NewTransport(port))
            {
                squatter.Start();
                // not added to _history.Earlier

                using (var next = NewTransport(port))
                {
                    next.Start();
                    Assert.AreNotEqual(port, next.BoundPort);
                    Assert.IsTrue(next.IsRunning, "a busy port is still just a fallback, not an error");
                }
            }
        }

        [Test]
        public void TheTransportSurvivesAHistoryThatThrows()
        {
            // The history is diagnostics. It must never be able to stop the server starting.
            HttpTransport.PortHistory = new ThrowingHistory();
            var port = FreePort();
            using (var t = NewTransport(port))
            {
                Assert.DoesNotThrow(() => t.Start());
                Assert.IsTrue(t.IsRunning);
            }
        }

        private sealed class ThrowingHistory : IMcpPortHistory
        {
            public void NoteBound(int port) => throw new System.InvalidOperationException("boom");
            public void NoteReleased(int port) => throw new System.InvalidOperationException("boom");
            public bool WasBoundEarlierThisSession(int port) => throw new System.InvalidOperationException("boom");
        }
    }
}
