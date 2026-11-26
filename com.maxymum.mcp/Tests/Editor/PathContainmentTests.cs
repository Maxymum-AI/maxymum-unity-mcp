// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every path containment test goes through <c>McpPaths.IsUnder</c>.
    /// A plain <c>StartsWith</c> is a string test, so <c>C:/Proj</c> matches <c>C:/Project2</c>. Inside a zip slip guard that mistake lets an archive write outside its destination.
    /// A wrong check works for every path that is not a sibling prefix, so nothing reports it.
    /// </summary>
    [TestFixture]
    // Holds one compiled Regex, which [AutoStaticsCleanup] cannot reset.
    [NoAutoStaticsCleanup]
    public partial class PathContainmentTests
    {
        // The helper

        private static string Abs(params string[] parts) =>
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), Path.Combine(parts)));

        [Test]
        public void ASiblingWithAMatchingPrefixIsNotInside()
        {
            Assert.IsFalse(McpPaths.IsUnder(Abs("Project2", "file.txt"), Abs("Proj")),
                "a sibling directory whose name merely starts with the root's counts as inside it. "
                + "That is the whole defect: as a zip-slip guard it lets an archive write outside "
                + "its destination, and as a display helper it corrupts the path it returns.");
            Assert.IsFalse(McpPaths.IsUnder(Abs("outside", "evil.dll"), Abs("out")),
                "the canonical zip-slip shape — dest 'out', entry landing in 'outside'.");
        }

        [Test]
        public void ARealChildIsInside()
        {
            Assert.IsTrue(McpPaths.IsUnder(Abs("Proj", "Assets", "x.cs"), Abs("Proj")),
                "a genuine descendant was rejected. A containment check that fails closed on real "
                + "paths breaks the feature instead of the attack.");
        }

        /// <summary>Appending a separator to the root alone turns a false positive into a false negative, and a folder stops containing itself.</summary>
        [Test]
        public void TheRootItselfCountsAsInside()
        {
            Assert.IsTrue(McpPaths.IsUnder(Abs("Proj"), Abs("Proj")));
            Assert.IsTrue(McpPaths.IsUnder(Abs("Proj") + Path.DirectorySeparatorChar, Abs("Proj")),
                "a trailing separator changed the answer — both sides must normalise.");
            Assert.AreEqual("", McpPaths.RelativeTo(Abs("Proj"), Abs("Proj")),
                "the root relative to itself is the empty string, not null: it IS inside itself, "
                + "and callers distinguish 'not inside' (null) from 'the folder itself'.");
        }

        /// <summary>
        /// Both sides resolve first, so <c>..</c> cannot walk out. This is what makes the helper
        /// usable as the check before writing somewhere a model named.
        /// </summary>
        [Test]
        public void DotDotCannotWalkOut()
        {
            var escape = Path.Combine(Abs("Proj", "Assets"), "..", "..", "evil.txt");
            Assert.IsFalse(McpPaths.IsUnder(escape, Abs("Proj")),
                "a path that normalises to outside the root was accepted because it was compared "
                + "unresolved. A caller-supplied '../../..' is exactly the input this guards.");
        }

        [Test]
        public void RelativeToReturnsNullOutsideAndNeverACorruptedTail()
        {
            Assert.IsNull(McpPaths.RelativeTo(Abs("MyGameBackup", "x.txt"), Abs("MyGame")),
                "a sibling produced a relative path, which comes back corrupted, so "
                + "'.../MyGameBackup/x' reads as 'ackup/x'. It is display text, so nothing errors.");
            Assert.AreEqual("Assets/x.cs",
                McpPaths.RelativeTo(Abs("Proj", "Assets", "x.cs"), Abs("Proj")));
        }

        [Test]
        public void AnUnreadablePathIsNotInsideAnything()
        {
            Assert.IsFalse(McpPaths.IsUnder(null, Abs("Proj")));
            Assert.IsFalse(McpPaths.IsUnder(Abs("Proj", "x"), null));
            Assert.IsFalse(McpPaths.IsUnder("\0bad", Abs("Proj")),
                "an unresolvable path must fail CLOSED. Callers gate writes on this, so 'I could "
                + "not tell' has to mean 'not inside'.");
        }

        // The sweep

        /// <summary>A path shaped StartsWith at a call site. Loose on purpose, since a false alarm costs one read and a miss costs an escape.</summary>
        /// <remarks>Keyed on the argument, since the root is named for what it is. A string literal argument is a prefix test on a relative path and is excluded. Folder covers roots such as capturesFolder.</remarks>
        private static readonly Regex PathPrefixCompare = new Regex(
            @"\.\s*StartsWith\s*\(\s*(?:[A-Za-z_]\w*\s*\.\s*)*\w*(?:[Pp]ath|[Rr]oot|[Dd]ir|[Dd]est|[Ff]older)\w*\b",
            RegexOptions.Compiled);

        [Test]
        public void NoCallSiteAnswersContainmentItself()
        {
            var root = ToolNameReferenceTests.PackageRoot();
            var editor = Path.Combine(root, "Editor");
            Assert.IsTrue(Directory.Exists(editor),
                "package sources not locatable — this guard READS source, so it asserts nothing "
                + "until it can, and a silent skip in a suite this size is a pass.");

            var offenders = new System.Collections.Generic.List<string>();
            var scanned = 0;
            foreach (var file in Directory.GetFiles(editor, "*.cs", SearchOption.AllDirectories))
            {
                scanned++;
                // McpPaths is where the answer lives, so it is the one file allowed to write it.
                if (Path.GetFileName(file).Equals("McpPaths.cs", StringComparison.OrdinalIgnoreCase))
                    continue;

                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].TrimStart();
                    // Comments quote the defect, so skip them.
                    if (t.StartsWith("//", StringComparison.Ordinal)
                        || t.StartsWith("*", StringComparison.Ordinal)) continue;
                    if (PathPrefixCompare.IsMatch(lines[i]))
                        offenders.Add($"  {file.Substring(root.Length + 1)}:{i + 1} — {t.Trim()}");
                }
            }

            Assert.Greater(scanned, 100,
                $"scanned only {scanned} files — the walk is broken, not the package clean.");
            CollectionAssert.IsEmpty(offenders,
                "a path containment check is written out at a call site instead of going through "
                + "McpPaths.IsUnder / RelativeTo. Written out it is a string prefix test, which "
                + "accepts a sibling folder whose name starts the same way — harmless in a display "
                + "string, an escape in a zip guard, and it behaves correctly for every path that "
                + "is not a sibling prefix, so nothing will report it.\n"
                + string.Join("\n", offenders));
        }
    }
}
