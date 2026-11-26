// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp
{
    /// <summary>
    /// Turns a tool's declared facts into the MCP readOnlyHint and destructiveHint annotations.
    /// A client without elicitation never sees the approval prompt, so these hints are its only guard.
    /// They are pure functions, so a test can check them without a server.
    /// </summary>
    public static class McpToolAnnotations
    {
        /// <summary>Decide readOnlyHint from the declared effect, falling back to the approval flag.</summary>
        public static bool IsReadOnly(McpToolEffect effect, bool requiresApproval)
        {
            if (effect == McpToolEffect.ReadOnly) return true;
            if (effect == McpToolEffect.Mutates) return false;
            if (effect == McpToolEffect.MutatesAdditively) return false;
            return !requiresApproval;
        }

        /// <summary>
        /// Decide destructiveHint from the declared effect, falling back to Undoable.
        /// Undoable holds only for scene tools, so a tool it gets wrong declares an Effect.
        /// </summary>
        public static bool IsDestructive(McpToolEffect effect, bool requiresApproval, bool undoable)
        {
            if (IsReadOnly(effect, requiresApproval)) return false;
            if (effect == McpToolEffect.MutatesAdditively) return false;
            if (effect == McpToolEffect.Mutates) return true;
            return !undoable;
        }
    }
}
