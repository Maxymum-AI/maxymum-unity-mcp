// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Threading;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SessionManagerTests
    {
        private SessionManager _mgr;

        [SetUp]
        public void SetUp()
        {
            _mgr = new SessionManager();
        }

        [Test]
        public void CreateSession_ReturnsSessionWithUniqueId()
        {
            var a = _mgr.CreateSession();
            var b = _mgr.CreateSession();

            Assert.IsNotNull(a);
            Assert.IsNotNull(b);
            Assert.IsNotEmpty(a.Id);
            Assert.AreNotEqual(a.Id, b.Id);
        }

        [Test]
        public void GetSession_ByKnownId_ReturnsTheSession()
        {
            var s = _mgr.CreateSession();
            Assert.AreSame(s, _mgr.GetSession(s.Id));
        }

        [Test]
        public void GetSession_ByUnknownOrNullId_ReturnsNull()
        {
            _mgr.CreateSession();
            Assert.IsNull(_mgr.GetSession("does-not-exist"));
            Assert.IsNull(_mgr.GetSession(null));
        }

        [Test]
        public void RemoveSession_ForgetsTheSession()
        {
            var s = _mgr.CreateSession();
            _mgr.RemoveSession(s.Id);
            Assert.IsNull(_mgr.GetSession(s.Id));
        }

        [Test]
        public void RemoveSession_ClosesAllSseConnections()
        {
            var s = _mgr.CreateSession();
            using var stream = new MemoryStream();
            using var cts = new CancellationTokenSource();
            var conn = new SseConnection(stream, cts);
            s.AddConnection(conn);

            Assert.IsTrue(conn.IsOpen);
            _mgr.RemoveSession(s.Id);
            Assert.IsFalse(conn.IsOpen, "Connection should be marked closed after RemoveSession");
            Assert.IsTrue(cts.IsCancellationRequested, "Connection's CTS should be cancelled");
        }

        [Test]
        public void GetAllSessions_ReturnsEverySession()
        {
            var a = _mgr.CreateSession();
            var b = _mgr.CreateSession();
            var c = _mgr.CreateSession();

            var all = _mgr.GetAllSessions().ToList();
            Assert.That(all, Has.Count.EqualTo(3));
            CollectionAssert.Contains(all, a);
            CollectionAssert.Contains(all, b);
            CollectionAssert.Contains(all, c);
        }

        [Test]
        public void Clear_RemovesAllSessionsAndClosesTheirConnections()
        {
            var s1 = _mgr.CreateSession();
            var s2 = _mgr.CreateSession();
            using var stream1 = new MemoryStream();
            using var stream2 = new MemoryStream();
            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();
            var conn1 = new SseConnection(stream1, cts1);
            var conn2 = new SseConnection(stream2, cts2);
            s1.AddConnection(conn1);
            s2.AddConnection(conn2);

            _mgr.Clear();

            Assert.That(_mgr.GetAllSessions().ToList(), Is.Empty);
            Assert.IsFalse(conn1.IsOpen);
            Assert.IsFalse(conn2.IsOpen);
            Assert.IsTrue(cts1.IsCancellationRequested);
            Assert.IsTrue(cts2.IsCancellationRequested);
        }
    }

    [TestFixture]
    public class SessionStateTests
    {
        [Test]
        public void Construction_RecordsIdAndCreatedTimestamp()
        {
            var before = System.DateTime.UtcNow;
            var s = new SessionState("abc");
            var after = System.DateTime.UtcNow;

            Assert.AreEqual("abc", s.Id);
            Assert.That(s.CreatedAt, Is.GreaterThanOrEqualTo(before).And.LessThanOrEqualTo(after));
        }

        [Test]
        public void GetOpenConnections_PrunesClosedConnections()
        {
            var s = new SessionState("session");
            using var stream1 = new MemoryStream();
            using var stream2 = new MemoryStream();
            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();
            var open = new SseConnection(stream1, cts1);
            var closed = new SseConnection(stream2, cts2) { IsOpen = false };
            s.AddConnection(open);
            s.AddConnection(closed);

            var result = s.GetOpenConnections();

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.AreSame(open, result[0]);
            // The pruned connection stays gone on the next call.
            Assert.That(s.GetOpenConnections(), Has.Count.EqualTo(1));
        }

        [Test]
        public void GetOpenConnections_ReturnsACopy_NotTheInternalList()
        {
            var s = new SessionState("session");
            using var stream = new MemoryStream();
            using var cts = new CancellationTokenSource();
            var conn = new SseConnection(stream, cts);
            s.AddConnection(conn);

            var snapshot = s.GetOpenConnections();
            snapshot.Clear();

            Assert.That(s.GetOpenConnections(), Has.Count.EqualTo(1),
                "Mutating the returned list must not affect the session's tracked connections");
        }

        [Test]
        public void CloseAll_MarksAndCancelsEveryConnection_ThenForgetsThem()
        {
            var s = new SessionState("session");
            using var stream1 = new MemoryStream();
            using var stream2 = new MemoryStream();
            var cts1 = new CancellationTokenSource();
            var cts2 = new CancellationTokenSource();
            var conn1 = new SseConnection(stream1, cts1);
            var conn2 = new SseConnection(stream2, cts2);
            s.AddConnection(conn1);
            s.AddConnection(conn2);

            // Capture tokens before CloseAll disposes the CTSs.
            var token1 = cts1.Token;
            var token2 = cts2.Token;

            s.CloseAll();

            Assert.IsFalse(conn1.IsOpen);
            Assert.IsFalse(conn2.IsOpen);
            Assert.IsTrue(token1.IsCancellationRequested);
            Assert.IsTrue(token2.IsCancellationRequested);
            Assert.That(s.GetOpenConnections(), Is.Empty);
        }

        [Test]
        public void NextEventId_IncrementsMonotonically()
        {
            using var stream = new MemoryStream();
            using var cts = new CancellationTokenSource();
            var conn = new SseConnection(stream, cts);

            Assert.AreEqual("1", conn.NextEventId());
            Assert.AreEqual("2", conn.NextEventId());
            Assert.AreEqual("3", conn.NextEventId());
        }
    }
}
