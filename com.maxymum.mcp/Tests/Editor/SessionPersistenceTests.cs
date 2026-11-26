// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Session capture and restore across a simulated domain reload, without the SessionState wiring.</summary>
    [TestFixture]
    public class SessionPersistenceTests
    {
        [Test]
        public void CaptureThenRestore_PreservesIdsAndFields()
        {
            var sm = new SessionManager();
            var a = sm.CreateSession();
            a.ClientName = "claude-code";
            a.ClientVersion = "2.1.160";
            var b = sm.CreateSession();

            var json = SessionPersistence.Capture(sm);
            Assert.IsFalse(string.IsNullOrEmpty(json));
            StringAssert.DoesNotContain("isUnityInternal", json, "a capture writes the retired key");

            var restoredMgr = new SessionManager();
            var count = SessionPersistence.Restore(restoredMgr, json);

            Assert.AreEqual(2, count);

            var ra = restoredMgr.GetSession(a.Id);
            Assert.IsNotNull(ra, "session id is preserved across capture/restore");
            Assert.AreEqual("claude-code", ra.ClientName);
            Assert.AreEqual("2.1.160", ra.ClientVersion);

            Assert.IsNotNull(restoredMgr.GetSession(b.Id));
        }

        [Test]
        public void ASavedSessionThatStillCarriesIsUnityInternal_Restores()
        {
            // Restoring must accept the retired isUnityInternal key, so the client keeps its session id.
            const string savedJson =
                @"[{""id"":""saved-internal"",""clientName"":""claude-code"",""clientVersion"":""2.0"",""isUnityInternal"":true,""createdAt"":""2026-01-01T00:00:00.0000000Z""}]";

            var sm = new SessionManager();
            Assert.AreEqual(1, SessionPersistence.Restore(sm, savedJson));

            var s = sm.GetSession("saved-internal");
            Assert.IsNotNull(s, "the session was dropped because of the retired key");
            Assert.AreEqual("claude-code", s.ClientName);
            Assert.AreEqual("2.0", s.ClientVersion);
        }

        [Test]
        public void CaptureThenRestore_PreservesMinLogLevelAndElicitationFlag()
        {
            var sm = new SessionManager();
            var a = sm.CreateSession();
            a.MinLogLevel = McpLogLevel.Error;
            a.ClientDeclaredElicitation = true;
            var b = sm.CreateSession(); // never called setLevel, never declared elicitation

            var json = SessionPersistence.Capture(sm);

            var restoredMgr = new SessionManager();
            Assert.AreEqual(2, SessionPersistence.Restore(restoredMgr, json));

            var ra = restoredMgr.GetSession(a.Id);
            Assert.IsNotNull(ra);
            Assert.IsTrue(ra.MinLogLevel.HasValue,
                "A reload must not silently un-mute a client that asked for error-only logs.");
            Assert.AreEqual(McpLogLevel.Error, ra.MinLogLevel.Value);
            Assert.IsTrue(ra.ClientDeclaredElicitation);

            var rb = restoredMgr.GetSession(b.Id);
            Assert.IsNotNull(rb);
            Assert.IsNull(rb.MinLogLevel, "Never-set level restores as null (send everything).");
            Assert.IsFalse(rb.ClientDeclaredElicitation);
        }

        [Test]
        public void Restore_LegacyJsonWithoutNewKeys_DefaultsLevelNullAndFlagFalse()
        {
            const string legacyJson =
                @"[{""id"":""legacy-1"",""clientName"":""claude-code"",""clientVersion"":""1.0"",""isUnityInternal"":false,""createdAt"":""2026-01-01T00:00:00.0000000Z""}]";

            var sm = new SessionManager();
            Assert.AreEqual(1, SessionPersistence.Restore(sm, legacyJson));

            var s = sm.GetSession("legacy-1");
            Assert.IsNotNull(s);
            Assert.IsNull(s.MinLogLevel);
            Assert.IsFalse(s.ClientDeclaredElicitation);
        }

        [Test]
        public void Capture_NoSessions_ReturnsNullOrEmpty()
        {
            Assert.IsTrue(string.IsNullOrEmpty(SessionPersistence.Capture(new SessionManager())));
        }

        [Test]
        public void Capture_NullManager_ReturnsNull()
        {
            Assert.IsNull(SessionPersistence.Capture(null));
        }

        [Test]
        public void Restore_MalformedJson_DoesNotThrow_AndRestoresNothing()
        {
            var sm = new SessionManager();
            var count = 0;
            Assert.DoesNotThrow(() => count = SessionPersistence.Restore(sm, "{ not valid json"));
            Assert.AreEqual(0, count);
        }

        [Test]
        public void Restore_NullOrEmpty_IsNoOp()
        {
            var sm = new SessionManager();
            Assert.AreEqual(0, SessionPersistence.Restore(sm, null));
            Assert.AreEqual(0, SessionPersistence.Restore(sm, ""));
        }

        [Test]
        public void RestoreSession_ReusesProvidedId()
        {
            var sm = new SessionManager();
            var s = sm.RestoreSession("fixed-id-123", "c", "1.0", System.DateTime.UtcNow);

            Assert.IsNotNull(s);
            Assert.AreEqual("fixed-id-123", s.Id);
            Assert.AreSame(s, sm.GetSession("fixed-id-123"));
        }
    }
}
