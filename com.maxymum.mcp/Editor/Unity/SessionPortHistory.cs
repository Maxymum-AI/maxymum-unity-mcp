// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Core.Server;
using UnityEditor;
// Core.Server has its own SessionState, so name Unity's to avoid CS0104.
using SessionState = UnityEditor.SessionState;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Records the ports this editor process has bound, across domain reloads. A listener orphaned by a failed teardown keeps its port until Unity quits and never answers, so the history lets the transport name that case. SessionState has the same lifetime as such an orphan.</summary>
    internal sealed class SessionPortHistory : IMcpPortHistory
    {
        private const string Key = "MaxymumMcp.BoundPorts";

        private static List<int> Read()
        {
            var raw = SessionState.GetString(Key, string.Empty);
            if (string.IsNullOrEmpty(raw)) return new List<int>();
            return raw.Split(',')
                      .Select(p => int.TryParse(p, out var v) ? v : -1)
                      .Where(v => v > 0)
                      .ToList();
        }

        private static void Write(IEnumerable<int> ports) =>
            SessionState.SetString(Key, string.Join(",", ports.Distinct().OrderBy(p => p)));

        public void NoteBound(int port)
        {
            var ports = Read();
            if (ports.Contains(port)) return;
            ports.Add(port);
            Write(ports);
        }

        /// <summary>Forget a port released cleanly, so it is never reported as an orphan.</summary>
        public void NoteReleased(int port)
        {
            var ports = Read();
            if (!ports.Remove(port)) return;
            Write(ports);
        }

        public bool WasBoundEarlierThisSession(int port) => Read().Contains(port);
    }

    /// <summary>Registers the port history with HttpTransport.</summary>
    [InitializeOnLoad]
    internal static class SessionPortHistoryInstaller
    {
        static SessionPortHistoryInstaller()
        {
            // Runs again on every domain reload, which is safe because the history keeps its state in SessionState.
            HttpTransport.PortHistory = new SessionPortHistory();
        }
    }
}
