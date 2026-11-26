// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests the VS Code and Codex config files that <see cref="ProjectMcpConfigWriter"/> keeps in step with .mcp.json. One call must keep all three current, so lifecycle tests drive the real entry points on a temp root.</summary>
    [TestFixture]
    public class ProjectMcpClientConfigTests
    {
        private const string Key = ProjectMcpConfigWriter.ServerKey;
        private const string Url = "http://127.0.0.1:3100/mcp/id";

        private string _root;
        private string _claude;
        private string _vscode;
        private string _codex;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "maxymum-clientcfg-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            ProjectMcpConfigWriter.ProjectRootOverride = _root;
            // These are the direct-HTTP entries; the relay's stdio entry has its own fixture.
            ProjectMcpConfigWriter.ForceDirectForTests = true;
            _claude = Path.Combine(_root, ".mcp.json");
            _vscode = Path.Combine(_root, ".vscode", "mcp.json");
            _codex = Path.Combine(_root, ".codex", "config.toml");
        }

        [TearDown]
        public void TearDown()
        {
            ProjectMcpConfigWriter.ProjectRootOverride = null;
            ProjectMcpConfigWriter.ForceDirectForTests = false;
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
        }

        /// <summary>Run act and collect the by hand warnings it logged, since an unexpected warning does not fail a test.</summary>
        private static List<string> HandFixWarningsDuring(System.Action act)
        {
            var seen = new List<string>();
            Application.LogCallback collect = (message, stackTrace, type) =>
            {
                if (type == LogType.Warning && message.Contains("by hand")) seen.Add(message);
            };
            Application.logMessageReceived += collect;
            try { act(); }
            finally { Application.logMessageReceived -= collect; }
            return seen;
        }

        // Fan out

        [Test]
        public void WriteOrUpdate_WritesAllThreeFiles_AtTheSameEndpoint()
        {
            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            Assert.AreEqual(Url, (string)JObject.Parse(File.ReadAllText(_claude))["mcpServers"][Key]["url"]);
            var vs = (JObject)JObject.Parse(File.ReadAllText(_vscode))["servers"][Key];
            Assert.AreEqual("http", (string)vs["type"]);
            Assert.AreEqual(Url, (string)vs["url"]);
            StringAssert.Contains("url = \"" + Url + "\"", File.ReadAllText(_codex));
        }

        [Test]
        public void Sync_FollowsAPortChange_InEveryFile()
        {
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");
            ProjectMcpConfigWriter.Sync(isRunning: true, 3101, "/mcp/id");

            const string moved = "http://127.0.0.1:3101/mcp/id";
            Assert.AreEqual(moved, (string)JObject.Parse(File.ReadAllText(_claude))["mcpServers"][Key]["url"]);
            Assert.AreEqual(moved, (string)JObject.Parse(File.ReadAllText(_vscode))["servers"][Key]["url"]);
            var toml = File.ReadAllText(_codex);
            StringAssert.Contains("url = \"" + moved + "\"", toml);
            StringAssert.DoesNotContain("3100", toml, "the old port must not survive anywhere in the file");
        }

        [Test]
        public void Sync_NotRunning_RemovesEveryFile_AndTheFoldersWeCreated()
        {
            ProjectMcpConfigWriter.Sync(isRunning: true, 3100, "/mcp/id");

            ProjectMcpConfigWriter.Sync(isRunning: false, 0, null);

            Assert.IsFalse(File.Exists(_claude));
            Assert.IsFalse(File.Exists(_vscode));
            Assert.IsFalse(File.Exists(_codex));
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, ".vscode")), "an empty .vscode we created goes with our file");
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, ".codex")), "an empty .codex we created goes with our file");
        }

        [Test]
        public void Remove_KeepsAVsCodeFolderHoldingTheUsersFiles()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            var settings = Path.Combine(_root, ".vscode", "settings.json");
            File.WriteAllText(settings, "{}");
            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            ProjectMcpConfigWriter.Remove();

            Assert.IsFalse(File.Exists(_vscode));
            Assert.IsTrue(File.Exists(settings), "the user's settings.json is not ours to delete");
        }

        [Test]
        public void WriteOrUpdate_WithAuthToken_WritesTheBearerHeader_InEveryFile()
        {
            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id", authToken: "tok");

            Assert.AreEqual("Bearer tok",
                (string)JObject.Parse(File.ReadAllText(_claude))["mcpServers"][Key]["headers"]["Authorization"]);
            Assert.AreEqual("Bearer tok",
                (string)JObject.Parse(File.ReadAllText(_vscode))["servers"][Key]["headers"]["Authorization"]);
            StringAssert.Contains("http_headers = { Authorization = \"Bearer tok\" }", File.ReadAllText(_codex));

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id", authToken: null);

            Assert.IsNull(JObject.Parse(File.ReadAllText(_vscode))["servers"][Key]["headers"]);
            StringAssert.DoesNotContain("tok", File.ReadAllText(_codex), "a stale token must be scrubbed");
        }

        [Test]
        public void OneUnusableFile_DoesNotStopTheOthersBeingUpdated()
        {
            File.WriteAllText(_claude, "{ not json");
            // The console warning names the parser's complaint and the URL to set by hand.
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"^\[Maxymum MCP\] \.mcp\.json is not valid JSON \(.+\); leaving it untouched\. Fix it, or point its 'maxymum-unity' entry at http://127\.0\.0\.1:3100/mcp/id by hand\.$"));

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            Assert.AreEqual("{ not json", File.ReadAllText(_claude));
            Assert.AreEqual(Url, (string)JObject.Parse(File.ReadAllText(_vscode))["servers"][Key]["url"]);
            Assert.IsTrue(File.Exists(_codex));
        }

        // VS Code config

        [Test]
        public void VsCode_PreservesOtherServersAndInputs()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            var existing = new JObject
            {
                ["servers"] = new JObject { ["other"] = new JObject { ["type"] = "stdio", ["command"] = "x" } },
                ["inputs"] = new JArray(new JObject { ["id"] = "key", ["type"] = "promptString" }),
            };
            File.WriteAllText(_vscode, existing.ToString());

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");
            var written = JObject.Parse(File.ReadAllText(_vscode));
            Assert.AreEqual("x", (string)written["servers"]["other"]["command"]);
            Assert.AreEqual("key", (string)written["inputs"][0]["id"]);
            Assert.IsNull(written["mcpServers"], "VS Code's container is 'servers' — never Claude's key");

            ProjectMcpConfigWriter.Remove();
            var after = JObject.Parse(File.ReadAllText(_vscode));
            Assert.IsNull(after["servers"][Key]);
            Assert.IsNotNull(after["servers"]["other"]);
        }

        [Test]
        public void VsCode_ACommentedFile_IsLeftUntouched_AndSaysWhatToDoByHand()
        {
            // VS Code reads mcp.json as JSONC. JToken.Parse would accept this and drop the comment on rewrite.
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            const string jsonc = "{\n  // my servers\n  \"servers\": {}\n}";
            File.WriteAllText(_vscode, jsonc);
            LogAssert.Expect(LogType.Warning, new Regex(@"\.vscode/mcp\.json contains comments; leaving it untouched.*" + Regex.Escape(Url)));

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            Assert.AreEqual(jsonc, File.ReadAllText(_vscode));
        }

        [Test]
        public void VsCode_ACommentedFileAlreadyPointingHere_SaysNothing()
        {
            // The files are rewritten on every reload, so a warning for a correct file would repeat forever.
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            var jsonc = "{\n  // my servers\n  \"servers\": { \"" + Key + "\": { \"type\": \"http\", \"url\": \"" + Url + "\" } }\n}";
            File.WriteAllText(_vscode, jsonc);

            var atTheLiveUrl = HandFixWarningsDuring(() => ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id"));
            var afterThePortMoved = HandFixWarningsDuring(() => ProjectMcpConfigWriter.WriteOrUpdate(3101, "/mcp/id"));

            CollectionAssert.IsEmpty(atTheLiveUrl, "the entry already holds the live url: nothing to change by hand");
            Assert.AreEqual(1, afterThePortMoved.Count,
                "the port moved, so now the entry does need changing:\n" + string.Join("\n", afterThePortMoved));
            StringAssert.Contains("http://127.0.0.1:3101/mcp/id", afterThePortMoved[0]);
            Assert.AreEqual(jsonc, File.ReadAllText(_vscode));
        }

        [Test]
        public void VsCode_ACommentedFileWithNoEntryOfOurs_SaysNothingOnRemove()
        {
            // Remove runs on every reload while the server is off. With no entry of ours it does nothing.
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            const string jsonc = "{\n  // my servers\n  \"servers\": {}\n}";
            File.WriteAllText(_vscode, jsonc);

            var warnings = HandFixWarningsDuring(ProjectMcpConfigWriter.Remove);

            CollectionAssert.IsEmpty(warnings);
            Assert.AreEqual(jsonc, File.ReadAllText(_vscode));
        }

        [Test]
        public void VsCode_ACommentedFileHoldingOurEntry_SaysToRemoveItByHand()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_vscode));
            var jsonc = "{\n  // my servers\n  \"servers\": { \"" + Key + "\": { \"type\": \"http\", \"url\": \"" + Url + "\" } }\n}";
            File.WriteAllText(_vscode, jsonc);
            LogAssert.Expect(LogType.Warning, new Regex(@"\.vscode/mcp\.json contains comments; leaving it untouched.*Remove its 'maxymum-unity' entry by hand"));

            ProjectMcpConfigWriter.Remove();

            Assert.AreEqual(jsonc, File.ReadAllText(_vscode), "a rewrite would lose the comments");
        }

        // Codex config file

        [Test]
        public void Codex_AForeignDefinition_IsLeftUntouched()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_codex));
            const string toml = "[mcp_servers]\nmaxymum-unity = { url = \"http://elsewhere\" }\n";
            File.WriteAllText(_codex, toml);
            LogAssert.Expect(LogType.Warning, new Regex(@"\.codex/config\.toml defines 'mcp_servers\.maxymum-unity' outside"));

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            Assert.AreEqual(toml, File.ReadAllText(_codex), "a second definition would make Codex reject the whole file");
        }

        [Test]
        public void Codex_AForeignDefinitionAlreadyPointingHere_SaysNothing()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_codex));
            var toml = "[mcp_servers]\nmaxymum-unity = { url = \"" + Url + "\" }\n";
            File.WriteAllText(_codex, toml);

            var warnings = HandFixWarningsDuring(() => ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id"));

            CollectionAssert.IsEmpty(warnings, "the entry already holds the live url: nothing to change by hand");
            Assert.AreEqual(toml, File.ReadAllText(_codex));
        }

        [Test]
        public void Codex_ARootInlineMcpServersTable_IsLeftUntouched()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_codex));
            const string toml = "mcp_servers = { context7 = { command = \"npx\" } }\n";
            File.WriteAllText(_codex, toml);
            LogAssert.Expect(LogType.Warning, new Regex(@"\.codex/config\.toml assigns 'mcp_servers' an inline value.*Point its 'maxymum-unity' server at " + Regex.Escape(Url) + " by hand"));

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            Assert.AreEqual(toml, File.ReadAllText(_codex), "no table header can extend an inline table, so appending ours breaks the file");
        }

        [Test]
        public void Codex_Remove_KeepsTheRestOfTheUsersConfig()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_codex));
            const string theirs = "model = \"o3\"\n";
            File.WriteAllText(_codex, theirs);
            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            ProjectMcpConfigWriter.Remove();

            Assert.AreEqual(theirs, File.ReadAllText(_codex));
        }

        [Test]
        public void Codex_IsWrittenAsUtf8WithoutABom()
        {
            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");

            var bytes = File.ReadAllBytes(_codex);
            Assert.AreEqual((byte)'[', bytes[0]);
        }

        // Codex config text transforms

        private static string Apply(string existing, string token = null)
        {
            Assert.IsTrue(ProjectMcpConfigWriter.TryApplyCodexEntry(existing, Url, token, out var updated, out var problem),
                "unexpected refusal: " + problem);
            return updated;
        }

        [Test]
        public void Toml_EmptyFile_GetsExactlyOurTable()
        {
            Assert.AreEqual(
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"" + Url + "\"\n" +
                "tool_timeout_sec = 86400\n",
                Apply(""));
        }

        [Test]
        public void Toml_AppendingThenRemoving_RestoresTheOriginalBytes_CrlfIncluded()
        {
            const string original = "# my config\r\nmodel = \"o3\"\r\n\r\n[profiles.fast]\r\nmodel = \"o4-mini\"\r\n";

            var applied = Apply(original);
            StringAssert.StartsWith(original, applied, "everything that was there stays, byte for byte");
            StringAssert.DoesNotContain("\n", applied.Replace("\r\n", ""),
                "no bare-LF line was introduced into a CRLF file");

            Assert.AreEqual(original, ProjectMcpConfigWriter.RemoveCodexEntry(applied));
        }

        [Test]
        public void Toml_Apply_IsIdempotent()
        {
            var once = Apply("model = \"o3\"\n", token: "t");
            Assert.AreEqual(once, Apply(once, token: "t"));
        }

        [Test]
        public void Toml_UpdatesTheUrlInPlace_AndKeepsTheUsersOtherKeys()
        {
            const string existing =
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"http://127.0.0.1:3000/mcp/old\"\n" +
                "enabled = false\n" +
                "tool_timeout_sec = 120\n" +
                "\n" +
                "[other]\n" +
                "x = 1\n";

            Assert.AreEqual(
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"" + Url + "\"\n" +
                "enabled = false\n" +
                "tool_timeout_sec = 120\n" +
                "\n" +
                "[other]\n" +
                "x = 1\n",
                Apply(existing),
                "enabled and the user's own timeout are theirs; only url is rewritten");
        }

        [Test]
        public void Toml_TokenIsWrittenInline_AndAHeadersSubTableIsReplacedByIt()
        {
            const string existing =
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"" + Url + "\"\n" +
                "tool_timeout_sec = 86400\n" +
                "\n" +
                "[mcp_servers.maxymum-unity.http_headers]\n" +
                "Authorization = \"Bearer old\"\n";

            var updated = Apply(existing, token: "new");

            StringAssert.Contains("http_headers = { Authorization = \"Bearer new\" }", updated);
            StringAssert.DoesNotContain("[mcp_servers.maxymum-unity.http_headers]", updated,
                "both forms at once is a duplicate key, which makes Codex reject the file");
            StringAssert.DoesNotContain("old", updated);
        }

        [Test]
        public void Toml_QuotedTableName_IsRecognisedAsOurs()
        {
            var updated = Apply("[mcp_servers.\"maxymum-unity\"]\nurl = \"http://x\"\n");

            StringAssert.Contains("url = \"" + Url + "\"", updated);
            StringAssert.DoesNotContain("http://x", updated);
            StringAssert.DoesNotContain("[mcp_servers.maxymum-unity]", updated, "no second table was appended");
        }

        [Test]
        public void Toml_AMultiLineArrayInOurTable_DoesNotEndItEarly()
        {
            const string existing =
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"http://x\"\n" +
                "disabled_tools = [\n" +
                "  [\"nested\", \"array\"],\n" +
                "  \"b\",\n" +
                "]\n";

            Assert.AreEqual("", ProjectMcpConfigWriter.RemoveCodexEntry(existing),
                "the whole table goes — a '[' line inside the array is not a header");
        }

        // Strings may hold [, ], =, # and ., and none of them is TOML structure.

        [Test]
        public void Toml_OurTableNameInsideAString_IsNotOurTable()
        {
            const string existing =
                "[other]\n" +
                "note = \"[mcp_servers.maxymum-unity]\"\n" +
                "text = \"\"\"\n" +
                "[mcp_servers.maxymum-unity]\n" +
                "url = \"http://inside-a-string\"\n" +
                "\"\"\"\n";

            Assert.IsNull(ProjectMcpConfigWriter.RemoveCodexEntry(existing), "nothing here is ours");
            var updated = Apply(existing);
            StringAssert.StartsWith(existing, updated, "the strings are untouched");
            Assert.AreEqual(existing, ProjectMcpConfigWriter.RemoveCodexEntry(updated));
        }

        [Test]
        public void Toml_BracketsEqualsAndHashesInsideValues_AreJustText()
        {
            const string existing =
                "[mcp_servers.maxymum-unity]\n" +
                "\"a=b\" = \"x]y # [z]\"\n" +
                "url = \"http://old/#a=[b]\"\n" +
                "enabled = false\n" +
                "\n" +
                "[other.\"weird]name\"]\n" +
                "k = '[not a header]'\n";

            var updated = Apply(existing);

            StringAssert.Contains("\"a=b\" = \"x]y # [z]\"\n", updated);
            StringAssert.Contains("url = \"" + Url + "\"\n", updated);
            StringAssert.Contains("enabled = false\n", updated);
            StringAssert.EndsWith("[other.\"weird]name\"]\nk = '[not a header]'\n", updated);
            StringAssert.DoesNotContain("http://old", updated);
        }

        [Test]
        public void Toml_RefusesDefinitionsItCannotEditSafely()
        {
            foreach (var foreign in new[]
                     {
                         "[mcp_servers]\nmaxymum-unity = { url = \"http://x\" }\n",
                         "mcp_servers.maxymum-unity.url = \"http://x\"\n",
                         "[mcp_servers]\nmaxymum-unity.url = \"http://x\"\n",
                         "[[mcp_servers.maxymum-unity]]\nurl = \"http://x\"\n",
                         "[mcp_servers.maxymum-unity]\nurl = \"a\"\n[mcp_servers.maxymum-unity]\nurl = \"b\"\n",
                     })
            {
                Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(foreign, Url, null, out _, out var problem),
                    "should refuse:\n" + foreign);
                Assert.IsNotEmpty(problem);
            }
        }

        [Test]
        public void Toml_RefusesARootInlineMcpServersTable()
        {
            // No [table] header may extend an inline table, so appending ours would break the whole config.
            foreach (var inline in new[]
                     {
                         "mcp_servers = { context7 = { command = \"npx\", args = [\"-y\", \"@upstash/context7-mcp\"] } }\n",
                         "mcp_servers = { maxymum-unity = { url = \"http://elsewhere\" } }\n",
                     })
            {
                Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(inline, Url, null, out var updated, out var problem),
                    "should refuse:\n" + inline + "not become:\n" + updated);
                StringAssert.Contains("inline", problem);
            }
        }

        [Test]
        public void Toml_ARootDottedMcpServersKey_IsStillExtended()
        {
            // Dotted keys are not an inline table, so a header may add ours beside them.
            StringAssert.Contains("[mcp_servers.maxymum-unity]", Apply("mcp_servers.context7.command = \"npx\"\n"));
        }

        [Test]
        public void Toml_AForeignDefinitionAlreadyPointingHere_NeedsNoChange()
        {
            foreach (var (current, token) in new (string, string)[]
                     {
                         ("[mcp_servers]\nmaxymum-unity = { url = \"" + Url + "\" }\n", null),
                         ("[mcp_servers]\nmaxymum-unity = { url = '" + Url + "', enabled = true } # mine\n", null),
                         ("mcp_servers.maxymum-unity.url = \"" + Url + "\"\n", null),
                         ("[mcp_servers]\nmaxymum-unity.url = \"" + Url + "\"\nmaxymum-unity.tool_timeout_sec = 600\n", null),
                         ("mcp_servers = { other = { command = \"npx\" }, maxymum-unity = { url = \"" + Url + "\" } }\n", null),
                         ("[mcp_servers]\nmaxymum-unity = { url = \"" + Url + "\", http_headers = { Authorization = \"Bearer tok\" } }\n", "tok"),
                     })
            {
                Assert.IsTrue(ProjectMcpConfigWriter.TryApplyCodexEntry(current, Url, token, out var updated, out var problem),
                    "already says what we would write, so there is nothing to refuse:\n" + current + problem);
                Assert.AreEqual(current, updated, "and nothing to change");
            }
        }

        [Test]
        public void Toml_AForeignDefinitionWithTheWrongHeader_IsStillRefused()
        {
            // A matching url is not enough. A wrong, stale or missing token and an unreadable form are all refused.
            var withOldToken = "[mcp_servers]\nmaxymum-unity = { url = \"" + Url + "\", http_headers = { Authorization = \"Bearer old\" } }\n";
            var withoutToken = "[mcp_servers]\nmaxymum-unity = { url = \"" + Url + "\" }\n";
            var arrayOfTables = "[[mcp_servers.maxymum-unity]]\nurl = \"" + Url + "\"\n";

            Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(withOldToken, Url, null, out _, out _), "a stale token to scrub");
            Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(withOldToken, Url, "new", out _, out _), "the wrong token");
            Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(withoutToken, Url, "tok", out _, out _), "a token to add");
            Assert.IsFalse(ProjectMcpConfigWriter.TryApplyCodexEntry(arrayOfTables, Url, null, out _, out _), "not a table Codex reads");
        }

        [Test]
        public void Toml_AnotherServerMentioningOurName_IsNotForeign()
        {
            var updated = Apply("[mcp_servers.other]\nurl = \"http://maxymum.example\"\n");
            StringAssert.Contains("[mcp_servers.maxymum-unity]", updated);
            StringAssert.Contains("http://maxymum.example", updated);
        }

        [Test]
        public void Toml_Remove_ReturnsNull_WhenNothingIsOurs()
        {
            Assert.IsNull(ProjectMcpConfigWriter.RemoveCodexEntry("model = \"o3\"\n"));
        }

        [Test]
        public void TomlString_EscapesWhatTomlRequires()
        {
            Assert.AreEqual("\"a\\\\b\\\"c\\u0009\"", ProjectMcpConfigWriter.TomlString("a\\b\"c\t"));
        }
    }
}
