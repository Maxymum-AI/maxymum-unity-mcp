// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests the readOnlyHint and destructiveHint derivation, which clients read to decide whether to ask before a call.</summary>
    [TestFixture]
    public class McpToolAnnotationDerivationTests
    {
        [Test]
        public void TheDefaultStillDerivesFromApproval()
        {
            // A tool that sets no effect keeps the annotation its approval gives it.
            Assert.IsTrue(McpToolAnnotations.IsReadOnly(McpToolEffect.FromApproval, requiresApproval: false));
            Assert.IsFalse(McpToolAnnotations.IsReadOnly(McpToolEffect.FromApproval, requiresApproval: true));
        }

        [Test]
        public void AnExplicitEffectOverridesTheApprovalFlag()
        {
            // Approval and effect can disagree, in both directions.

            // Read only but gated because it is expensive or sensitive. It must not be advertised as mutating.
            Assert.IsTrue(McpToolAnnotations.IsReadOnly(McpToolEffect.ReadOnly, requiresApproval: true));

            // Mutating but auto approved. As read only it would run unasked on clients that trust the hint.
            Assert.IsFalse(McpToolAnnotations.IsReadOnly(McpToolEffect.Mutates, requiresApproval: false));
        }

        [Test]
        public void ReadOnlyIsNeverDestructive()
        {
            // The helper derives the pair, so two call sites cannot disagree.
            Assert.IsFalse(McpToolAnnotations.IsDestructive(McpToolEffect.ReadOnly, requiresApproval: true, undoable: false));
            Assert.IsFalse(McpToolAnnotations.IsDestructive(McpToolEffect.FromApproval, requiresApproval: false, undoable: false));
        }

        [Test]
        public void UndoableIsOnlyTheFALLBACK_AndOnlyWhenNothingWasDeclared()
        {
            // Undoable stands in for additive when no effect is declared, so additive tools do not flood the user with prompts.
            Assert.IsFalse(McpToolAnnotations.IsDestructive(McpToolEffect.FromApproval, requiresApproval: true, undoable: true));
            Assert.IsTrue(McpToolAnnotations.IsDestructive(McpToolEffect.FromApproval, requiresApproval: true, undoable: false));
        }

        [Test]
        public void ADeclaredEffectOUTRANKS_Undoable_InBothDirections()
        {
            // Undoable means recoverable, destructiveHint means something was removed. gameobject_destroy is both.
            Assert.IsTrue(McpToolAnnotations.IsDestructive(McpToolEffect.Mutates, requiresApproval: true, undoable: true));
            Assert.IsTrue(McpToolAnnotations.IsDestructive(McpToolEffect.Mutates, requiresApproval: false, undoable: false));

            // script_create adds a file Ctrl+Z cannot remove. Falling back to Undoable would rank it with asset_delete.
            Assert.IsFalse(McpToolAnnotations.IsDestructive(McpToolEffect.MutatesAdditively, requiresApproval: true, undoable: false));

            // Additive is still a mutation, so it never reads as read only.
            Assert.IsFalse(McpToolAnnotations.IsReadOnly(McpToolEffect.MutatesAdditively, requiresApproval: false));
            Assert.IsFalse(McpToolAnnotations.IsReadOnly(McpToolEffect.MutatesAdditively, requiresApproval: true));
        }
    }
}
