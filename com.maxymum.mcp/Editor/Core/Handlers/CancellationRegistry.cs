// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Maxymum.Mcp.Core.Server;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>
    /// Tracks the tokens of in-flight requests so notifications/cancelled can cancel a running tool.
    /// Keys include the MCP session, because clients pick their own request ids and two clients often
    /// share id 1. Only the frame that called Begin disposes a source, since it reads the token after
    /// its await returns.
    /// </summary>
    // The in-flight tokens are live state, so automatic statics cleanup must not reset them.
    [NoAutoStaticsCleanup]
    internal static partial class CancellationRegistry
    {
        private static readonly ConcurrentDictionary<string, CancellationTokenSource> s_inFlight =
            new ConcurrentDictionary<string, CancellationTokenSource>();

        // A test's private store and the thread that reaches it. Null while no test holds one.
        private static ConcurrentDictionary<string, CancellationTokenSource> s_testStore;
        private static int s_testThread;

        /// <summary>
        /// The test store on the thread that isolated, the real store on every other thread.
        /// Real requests arrive on HTTP listener pool threads, so they never enter a test's store.
        /// </summary>
        private static ConcurrentDictionary<string, CancellationTokenSource> Store
        {
            get
            {
                var test = Volatile.Read(ref s_testStore);
                return test != null && System.Environment.CurrentManagedThreadId == Volatile.Read(ref s_testThread)
                    ? test
                    : s_inFlight;
            }
        }

        /// <summary>
        /// Build the registry key from the current session and the request id.
        /// Clients without a session share the "-" bucket.
        /// </summary>
        private static string KeyFor(string requestId)
        {
            if (string.IsNullOrEmpty(requestId)) return null;
            return (McpContext.SessionId ?? "-") + "\0" + requestId;
        }

        /// <summary>Register a new source for the request. The caller owns it and passes it to <see cref="End"/>.</summary>
        public static CancellationTokenSource Begin(string requestId)
        {
            var cts = new CancellationTokenSource();
            var key = KeyFor(requestId);
            // A request with no id cannot be cancelled, so it stays unregistered.
            if (key != null) Store[key] = cts;
            return cts;
        }

        /// <summary>
        /// Unregister this exact source and dispose it.
        /// Matching the instance stops one call's completion removing a later call that reused its key.
        /// </summary>
        public static void End(string requestId, CancellationTokenSource cts)
        {
            var key = KeyFor(requestId);
            if (key != null && cts != null)
            {
                var entry = new KeyValuePair<string, CancellationTokenSource>(key, cts);
                // There is no TryRemove(key, value). The ICollection view removes an exact pair atomically.
                ((ICollection<KeyValuePair<string, CancellationTokenSource>>)s_inFlight).Remove(entry);
                // Check the test store on any thread, since a finally runs wherever its last await resumed.
                var test = Volatile.Read(ref s_testStore);
                if (test != null) ((ICollection<KeyValuePair<string, CancellationTokenSource>>)test).Remove(entry);
            }
            // Dispose even when ClearAll dropped the entry. Only the owner knows the token is no longer read.
            try { cts?.Dispose(); } catch { }
        }

        /// <summary>Cancel the request with this id in the current session.</summary>
        public static bool Cancel(string requestId)
        {
            var key = KeyFor(requestId);
            if (key == null) return false;
            // Remove it so a second cancel finds nothing. The owner disposes it, since it still reads the token.
            if (!Store.TryRemove(key, out var cts)) return false;

            try { cts.Cancel(); }
            catch (System.ObjectDisposedException) { return false; }
            catch { }
            return true;
        }

        /// <summary>
        /// Cancel and drop every in-flight token, so requests see cancellation before a domain reload.
        /// Owners still dispose their own sources.
        /// </summary>
        public static void ClearAll()
        {
            var store = Store;
            foreach (var entry in store)
            {
                try { entry.Value.Cancel(); }
                catch { /* already disposed, or a registered callback threw */ }
            }
            store.Clear();
        }

        /// <summary>
        /// Route this thread's calls to a fresh store until the handle is disposed.
        /// A ClearAll on the real store would cancel the test_run_by_name call that started the run. Only this
        /// thread is redirected, so real requests on pool threads keep reaching the real store.
        /// </summary>
        internal static System.IDisposable IsolateForTests()
        {
            var restore = new RestoreStore(Volatile.Read(ref s_testStore), Volatile.Read(ref s_testThread));
            // Write the thread first, so a reader that sees the new store also sees its owner.
            Volatile.Write(ref s_testThread, System.Environment.CurrentManagedThreadId);
            Volatile.Write(ref s_testStore, new ConcurrentDictionary<string, CancellationTokenSource>());
            return restore;
        }

        private sealed class RestoreStore : System.IDisposable
        {
            private readonly ConcurrentDictionary<string, CancellationTokenSource> _priorStore;
            private readonly int _priorThread;
            private int _disposed;
            public RestoreStore(ConcurrentDictionary<string, CancellationTokenSource> priorStore, int priorThread)
            {
                _priorStore = priorStore;
                _priorThread = priorThread;
            }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                Volatile.Write(ref s_testStore, _priorStore);
                Volatile.Write(ref s_testThread, _priorThread);
            }
        }

        /// <summary>Number of requests in the store this thread reaches.</summary>
        internal static int InFlightCount => Store.Count;
    }
}
