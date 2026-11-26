// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks BatchResult counts deprecation warnings apart from other warnings and still lists them.
    /// </summary>
    [TestFixture]
    public class BatchResultDeprecationTests
    {
        private static UnityEventBridge.CompilerMessageInfo Msg(string message, bool isError = false)
            => new UnityEventBridge.CompilerMessageInfo
            {
                Message = message,
                File = "Assets/Scripts/Foo.cs",
                Line = 1,
                Column = 1,
                IsError = isError,
            };

        [Test]
        public void FromMessages_CountsDeprecationsApartFromOtherWarnings()
        {
            var messages = new[]
            {
                Msg("error CS0103: name 'foo' does not exist", isError: true),
                Msg("warning CS0168: variable declared but never used"),
                Msg("warning CS0618: 'Rigidbody.velocity' is obsolete: 'Please use Rigidbody.linearVelocity instead.'"),
            };

            var result = BatchResult.FromMessages(messages);

            Assert.AreEqual(1, result.ErrorCount, "one real error");
            Assert.AreEqual(1, result.WarningCount, "the CS0168 is a warning and the CS0618 is not counted as one");
        }

        [Test]
        public void FromMessages_UnityUpgradableIsNotCountedAsAWarning()
        {
            var result = BatchResult.FromMessages(new[]
            {
                Msg("warning: Rigidbody.drag is deprecated. Use linearDamping. (UnityUpgradable) -> linearDamping"),
            });

            Assert.AreEqual(0, result.WarningCount);
        }

        [Test]
        public void FromMessages_OnlyDeprecations_CountsNothing_ButStillListsThem()
        {
            var result = BatchResult.FromMessages(new[]
            {
                Msg("warning CS0618: 'X' is obsolete"),
            });

            Assert.AreEqual(0, result.ErrorCount);
            Assert.AreEqual(0, result.WarningCount);
            StringAssert.Contains("DEPRECATION", result.FormattedBlock,
                "the returned block still lists the deprecation");
        }

        [Test]
        public void IsDeprecationWarning_Classification()
        {
            Assert.IsTrue(DiagnosticsFormatter.IsDeprecationWarning("warning CS0618: obsolete"));
            Assert.IsTrue(DiagnosticsFormatter.IsDeprecationWarning("warning CS0612: deprecated"));
            Assert.IsTrue(DiagnosticsFormatter.IsDeprecationWarning("something (UnityUpgradable) -> bar"));
            Assert.IsFalse(DiagnosticsFormatter.IsDeprecationWarning("warning CS0168: unused variable"));
            Assert.IsFalse(DiagnosticsFormatter.IsDeprecationWarning(""));
        }
    }
}
