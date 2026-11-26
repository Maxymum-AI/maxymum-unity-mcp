// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Settings;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the project id is the same every session, so the checkpoint store keyed on it stays findable.
    /// UnityConnect fills CloudProjectSettings after ProjectIdResolver.Resolve() runs, so the cloud id is usually but not always empty.
    /// Unity documents productGUID as constant unless changed by hand. CloudProjectSettings.projectId makes no such claim and changes on link or unlink.
    /// </summary>
    [TestFixture]
    public class ProjectIdStabilityTests
    {
        private static string ResolverSource()
        {
            var path = Path.Combine(ToolNameReferenceTests.PackageRoot(),
                                    "Editor", "Unity", "ProjectIdResolver.cs");
            Assert.IsTrue(File.Exists(path),
                "ProjectIdResolver.cs is not where this guard looks (" + path + "). Re-point it "
                + "rather than deleting it — a guard that reads nothing must fail.");
            return TestSourceCache.Text(path);
        }

        /// <summary>Drop comment lines, since the doc comment names the API this test forbids.</summary>
        private static string CodeOnly(string src) =>
            string.Join("\n", src.Split('\n')
                                 .Where(l =>
                                 {
                                     var t = l.TrimStart();
                                     return !t.StartsWith("//", StringComparison.Ordinal)
                                         && !t.StartsWith("*", StringComparison.Ordinal)
                                         && !t.StartsWith("///", StringComparison.Ordinal);
                                 }));

        [Test]
        public void ResolveIsTheProductGuidAndNothingAsynchronous()
        {
            var expected = UnityEditor.PlayerSettings.productGUID.ToString("N");
            Assert.AreEqual(expected, ProjectIdResolver.Resolve(),
                "Resolve() does not return the productGUID. Anything else here is either "
                + "asynchronous (the Cloud UPID, which is empty at InitializeOnLoad and populated "
                + "later — that race is the whole defect) or generated, and the checkpoint store is "
                + "a folder named by this value.");
        }

        /// <summary>The behavioural test above passes whenever the cloud id is empty, which is most of the time, so this reads the source.</summary>
        [Test]
        public void ResolveDoesNotConsultTheCloudProjectId()
        {
            var code = CodeOnly(ResolverSource());
            var at = code.IndexOf("public static string Resolve()", StringComparison.Ordinal);
            Assert.Greater(at, 0, "Resolve() moved — re-point this guard rather than dropping it.");

            // Stop at the next static member, since HistoricalIds() follows and reads the cloud id on purpose.
            var open = code.IndexOf('{', at);
            Assert.Greater(open, at, "could not find Resolve's body.");
            var rest = code.Substring(open);
            var next = rest.IndexOf("static ", StringComparison.Ordinal);
            var body = next > 0 ? rest.Substring(0, next) : rest;

            Assert.Greater(body.Length, 100,
                $"the scanned body is {body.Length} chars — too short to be Resolve(). A window that "
                + "reads almost nothing passes whatever it is pointed at.");
            StringAssert.Contains("TryReadProductGuid", body,
                "the scanned body does not contain the call Resolve is supposed to make, so the "
                + "window is aimed at the wrong code and proves nothing about the right code.");

            StringAssert.DoesNotContain("TryReadCloudProjectId", body,
                "Resolve() consults the Cloud UPID. It is populated asynchronously and this "
                + "runs at InitializeOnLoad, so it wins or loses a race — and the id names the "
                + "folder holding the user's checkpoints.");
        }

        /// <summary>GetOrCreateFallbackProjectId writes a GUID into the committed ProjectSettings folder, so a lookup must never call it.</summary>
        [Test]
        public void SearchingForAnOldIdNeverMintsANewOne()
        {
            var code = CodeOnly(ResolverSource());
            var at = code.IndexOf("HistoricalIds()", StringComparison.Ordinal);
            Assert.Greater(at, 0, "HistoricalIds moved — re-point this guard.");

            var body = code.Substring(at, Math.Min(900, code.Length - at));
            StringAssert.DoesNotContain("GetOrCreateFallbackProjectId", body,
                "the historical-id lookup calls the GENERATING accessor. Reading is not supposed to "
                + "write, and this one writes to committed settings.");
            StringAssert.Contains("StoredFallbackProjectId", body,
                "the read-only accessor is gone, so the lookup has no way to see a persisted id "
                + "without creating one.");
        }

        [Test]
        public void AStoredFallbackIsReadWithoutCreatingOne()
        {
            // An accessor that generated an id would give a different second read.
            var a = McpServerSettings.instance.StoredFallbackProjectId;
            var b = McpServerSettings.instance.StoredFallbackProjectId;
            Assert.AreEqual(a, b);
            Assert.IsNotNull(a, "the accessor must return empty rather than null — callers filter on "
                + "IsNullOrWhiteSpace and a null would read as 'no id' either way, but only one of "
                + "those is a contract.");
        }
    }
}
