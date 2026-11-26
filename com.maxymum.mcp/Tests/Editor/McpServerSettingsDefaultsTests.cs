// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity.Settings;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A project that never saved its settings asks the user before a client's write runs.
    /// <para/>
    /// Read from the source, because a fresh <c>McpServerSettings</c> cannot be made in a test. It
    /// is a <c>ScriptableSingleton</c>, so a second instance competes with the live one, and the
    /// live one holds this project's saved choice rather than the default.
    /// </summary>
    [TestFixture]
    public class McpServerSettingsDefaultsTests
    {
        static string Source() => TestSourceCache.Text(Path.Combine(
            ToolNameReferenceTests.PackageRoot(), "Editor", "Unity", "Settings", "McpServerSettings.cs"));

        [Test]
        public void AFreshProjectAsksExternalClients()
        {
            var field = typeof(McpServerSettings).GetField("_externalApprovalLevel", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "the serialized approval field was renamed, so this test reads nothing");
            Assert.AreEqual(typeof(int), field.FieldType);

            var source = Source();
            var initializer = Regex.Match(source, @"\bint\s+_externalApprovalLevel\s*=\s*(\d+)\s*;");
            Assert.IsTrue(initializer.Success, "_externalApprovalLevel has no initializer, so a fresh project defaults to 0 and never asks");
            Assert.AreNotEqual("0", initializer.Groups[1].Value,
                "a fresh project would run every client's writes unasked");
            StringAssert.Contains("_externalApprovalLevel != 0", source,
                "AskExternalClients no longer reads any value but 0 as on, so the default above may not mean asking");
        }
    }
}
