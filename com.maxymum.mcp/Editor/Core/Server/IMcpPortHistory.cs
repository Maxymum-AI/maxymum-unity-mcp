// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Core.Server
{
    /// <summary>
    /// Records the ports this process bound across domain reloads, so a busy port held by our own orphan
    /// can be named. It is an interface because the storage is SessionState and Editor/Core stays free of Unity.
    /// </summary>
    internal interface IMcpPortHistory
    {
        void NoteBound(int port);

        /// <summary>Forget a port. Call it only after the listener closes, or a clean teardown reads as an orphan.</summary>
        void NoteReleased(int port);

        bool WasBoundEarlierThisSession(int port);
    }
}
