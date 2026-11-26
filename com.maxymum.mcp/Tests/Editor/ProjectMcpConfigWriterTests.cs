// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests the .mcp.json writer through its path based seams on a temp directory, so the real project file is never touched.</summary>
    [TestFixture]
    public class ProjectMcpConfigWriterTests
    {
        private const string Key = ProjectMcpConfigWriter.ServerKey;

        private string _dir;
        private string _path;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "maxymum-mcpjson-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _path = Path.Combine(_dir, ".mcp.json");
        }

        [TearDown]
        public void TearDown()
        {
            ProjectMcpConfigWriter.ProjectRootOverride = null;
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
        }

        // WriteOrUpdate

        [Test]
        public void WriteOrUpdate_CreatesFile_WithHttpEntry()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/abc123");

            Assert.IsTrue(File.Exists(_path));
            var entry = (JObject)JObject.Parse(File.ReadAllText(_path))["mcpServers"][Key];
            Assert.AreEqual("http", (string)entry["type"]);
            Assert.AreEqual("http://127.0.0.1:3100/mcp/abc123", (string)entry["url"]);
        }

        [Test]
        public void WriteOrUpdate_PreservesOtherServersAndUnknownKeys()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject { ["other"] = new JObject { ["type"] = "http", ["url"] = "http://x" } },
                ["someTopLevel"] = 42,
            };
            File.WriteAllText(_path, existing.ToString());

            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3200, "/mcp/id");

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual("http://x", (string)root["mcpServers"]["other"]["url"], "sibling server preserved");
            Assert.AreEqual(42, (int)root["someTopLevel"], "unknown top-level key preserved");
            Assert.AreEqual("http://127.0.0.1:3200/mcp/id", (string)root["mcpServers"][Key]["url"]);
        }

        [Test]
        public void WriteOrUpdate_UpdatesUrl_OnPortChange()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3101, "/mcp/id");

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual("http://127.0.0.1:3101/mcp/id", (string)root["mcpServers"][Key]["url"]);
        }

        [Test]
        public void WriteOrUpdate_WithAuthToken_WritesAuthorizationHeader()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id", authToken: "abc123token");

            var entry = (JObject)JObject.Parse(File.ReadAllText(_path))["mcpServers"][Key];
            Assert.AreEqual("Bearer abc123token", (string)entry["headers"]["Authorization"]);
        }

        [Test]
        public void WriteOrUpdate_NullToken_ScrubsStaleHeaders()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id", authToken: "abc123token");
            // With remote access off the token is gone, so the header must go too.
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id", authToken: null);

            var entry = (JObject)JObject.Parse(File.ReadAllText(_path))["mcpServers"][Key];
            Assert.IsNull(entry["headers"], "stale Authorization header must be scrubbed");
        }

        [Test]
        public void WriteOrUpdate_WithAuthToken_PreservesOtherServers()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject { ["other"] = new JObject { ["type"] = "http", ["url"] = "http://x" } },
            };
            File.WriteAllText(_path, existing.ToString());

            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id", authToken: "tok");

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual("http://x", (string)root["mcpServers"]["other"]["url"]);
            Assert.AreEqual("Bearer tok", (string)root["mcpServers"][Key]["headers"]["Authorization"]);
        }

        [Test]
        public void WriteOrUpdate_Idempotent_DoesNotRewriteUnchangedFile()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            // An unchanged rewrite must keep this old mtime.
            var marker = new System.DateTime(2001, 2, 3, 4, 5, 6, System.DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(_path, marker);

            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            Assert.AreEqual(marker, File.GetLastWriteTimeUtc(_path),
                "identical content must skip the write (no churn on domain reloads)");
        }

        [Test]
        public void WriteOrUpdate_WhitespaceOnlyFile_IsHealed()
        {
            File.WriteAllText(_path, "   \n  \t");

            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual("http://127.0.0.1:3100/mcp/id", (string)root["mcpServers"][Key]["url"]);
        }

        [Test]
        public void WriteOrUpdate_MalformedExistingFile_LeftUntouched()
        {
            const string junk = "{ this is not valid json";
            File.WriteAllText(_path, junk);

            // The console warning names the parser's complaint and the URL to set by hand.
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"^\[Maxymum MCP\] \.mcp\.json is not valid JSON \(.+\); leaving it untouched\. Fix it, or point its 'maxymum-unity' entry at http://127\.0\.0\.1:3100/mcp/id by hand\.$"));
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            Assert.AreEqual(junk, File.ReadAllText(_path), "must not clobber an unparseable file");
        }

        [Test]
        public void WriteOrUpdate_NonObjectTopLevel_LeftUntouched()
        {
            const string arr = "[1, 2, 3]";
            File.WriteAllText(_path, arr);

            LogAssert.Expect(LogType.Warning, "[Maxymum MCP] .mcp.json top level is not a JSON object; leaving it untouched.");
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            Assert.AreEqual(arr, File.ReadAllText(_path), "must not clobber a non-object top level");
        }

        [Test]
        public void WriteOrUpdate_WritesUtf8WithoutBom()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            var bytes = File.ReadAllBytes(_path);
            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Assert.IsFalse(hasBom, "file must be UTF-8 without a BOM (other tools parse it)");
            Assert.AreEqual((byte)'{', bytes[0]);
        }

        // Sync

        [Test]
        public void Sync_Running_PointsAtTheBoundPort()
        {
            ProjectMcpConfigWriter.SyncAt(_path, isRunning: true, 3100, "/mcp/id");
            // The fallback scan bound port+1 because another Unity holds 3100.
            ProjectMcpConfigWriter.SyncAt(_path, isRunning: true, 3101, "/mcp/id");

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual("http://127.0.0.1:3101/mcp/id", (string)root["mcpServers"][Key]["url"]);
        }

        [Test]
        public void Sync_NotRunning_DropsTheEntry_RatherThanLeavingAStalePort()
        {
            // A failed Start resets BoundPort to 0. The old URL must go, since another Unity may hold 3100.
            ProjectMcpConfigWriter.SyncAt(_path, isRunning: true, 3100, "/mcp/id");

            ProjectMcpConfigWriter.SyncAt(_path, isRunning: false, 0, null);

            Assert.IsFalse(File.Exists(_path), "no live server must read as no entry, not as a stale one");
        }

        [Test]
        public void Sync_NotRunning_KeepsTheUsersOtherServers()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject { ["other"] = new JObject { ["type"] = "http", ["url"] = "http://x" } },
            };
            File.WriteAllText(_path, existing.ToString());
            ProjectMcpConfigWriter.SyncAt(_path, isRunning: true, 3100, "/mcp/id");

            ProjectMcpConfigWriter.SyncAt(_path, isRunning: false, 0, null);

            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.IsNull(root["mcpServers"][Key], "our entry is gone");
            Assert.AreEqual("http://x", (string)root["mcpServers"]["other"]["url"], "theirs is not");
        }

        // Remove

        [Test]
        public void Remove_DeletesFile_WhenOnlyOurEntry()
        {
            ProjectMcpConfigWriter.WriteOrUpdateAt(_path, 3100, "/mcp/id");

            ProjectMcpConfigWriter.RemoveAt(_path);

            Assert.IsFalse(File.Exists(_path), "a file holding only our entry should be deleted");
        }

        [Test]
        public void Remove_KeepsFileAndOtherServers()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject
                {
                    [Key] = new JObject { ["type"] = "http", ["url"] = "http://127.0.0.1:3100/mcp/id" },
                    ["other"] = new JObject { ["type"] = "http", ["url"] = "http://x" },
                },
            };
            File.WriteAllText(_path, existing.ToString());

            ProjectMcpConfigWriter.RemoveAt(_path);

            Assert.IsTrue(File.Exists(_path));
            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.IsNull(root["mcpServers"][Key], "our entry removed");
            Assert.IsNotNull(root["mcpServers"]["other"], "other server kept");
        }

        [Test]
        public void Remove_KeepsFile_WhenOtherTopLevelKeysPresent()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject { [Key] = new JObject { ["type"] = "http", ["url"] = "http://127.0.0.1:3100/mcp/id" } },
                ["foo"] = 1,
            };
            File.WriteAllText(_path, existing.ToString());

            ProjectMcpConfigWriter.RemoveAt(_path);

            Assert.IsTrue(File.Exists(_path), "file kept because of an unrelated top-level key");
            var root = JObject.Parse(File.ReadAllText(_path));
            Assert.AreEqual(1, (int)root["foo"]);
            Assert.IsNull(root["mcpServers"][Key]);
        }

        [Test]
        public void Remove_LeavesFile_WhenOurEntryAbsent()
        {
            var existing = new JObject
            {
                ["mcpServers"] = new JObject { ["other"] = new JObject { ["type"] = "http", ["url"] = "http://x" } },
            };
            File.WriteAllText(_path, existing.ToString());
            var before = File.ReadAllText(_path);

            ProjectMcpConfigWriter.RemoveAt(_path);

            Assert.AreEqual(before, File.ReadAllText(_path), "untouched when we have no entry");
        }

        [Test]
        public void Remove_NoOp_WhenFileAbsent()
        {
            Assert.DoesNotThrow(() => ProjectMcpConfigWriter.RemoveAt(_path));
            Assert.IsFalse(File.Exists(_path));
        }

        // ProjectRootOverride

        [Test]
        public void WriteOrUpdate_UsesProjectRootOverride()
        {
            ProjectMcpConfigWriter.ProjectRootOverride = _dir;

            ProjectMcpConfigWriter.WriteOrUpdate(3100, "/mcp/id");
            Assert.IsTrue(File.Exists(_path), "writes to <root>/.mcp.json");

            ProjectMcpConfigWriter.Remove();
            Assert.IsFalse(File.Exists(_path), "removes the same file");
        }
    }
}
