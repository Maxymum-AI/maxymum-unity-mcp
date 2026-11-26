// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Parses Unity scene and prefab YAML and diffs two versions by fileID. It reads only the regular subset Unity writes and needs no Unity runtime. PrefabInstance override blocks stay uninterpreted and surface as notes.</summary>
    internal static class SceneYamlDiff
    {
        const int PrefabInstanceClassId = 1001;
        const int GameObjectClassId = 1;

        // Parsed model

        internal sealed class YamlDocument
        {
            public long FileId;
            public int ClassId;
            public string RootType;          // e.g. "GameObject", "Transform", "MonoBehaviour"
            // Scalar leaves by dotted property path. A sequence item adds an [n] segment.
            public readonly Dictionary<string, string> Scalars = new Dictionary<string, string>(StringComparer.Ordinal);
            // Set on GameObject documents only.
            public string GameObjectName;
            public readonly List<long> ComponentFileIds = new List<long>();
            // Set on MonoBehaviour documents only.
            public string ScriptGuid;
            public bool IsPrefabInstance;
        }

        internal sealed class SceneModel
        {
            public readonly Dictionary<long, YamlDocument> Documents = new Dictionary<long, YamlDocument>();
            // Documents in file order, so the diff output is stable.
            public readonly List<long> Order = new List<long>();
            // fileIDs of PrefabInstance documents.
            public readonly List<long> UnparsedFileIds = new List<long>();
        }

        // Diff result

        internal sealed class GameObjectChange
        {
            public long FileId;
            public string Name;
        }

        internal sealed class RenameChange
        {
            public long FileId;
            public string From;
            public string To;
        }

        internal sealed class ComponentChange
        {
            public long GameObjectFileId;
            public string GameObjectName;
            public long ComponentFileId;
            public string ComponentType;   // Root type, followed by the script guid in parentheses for a scripted component.
        }

        internal sealed class ScalarChange
        {
            public long FileId;
            public string OwnerType;        // root type of the document the property lives on
            public string OwnerName;        // Set only when the document is a GameObject.
            public string Property;         // dotted property path
            public string From;
            public string To;
        }

        internal sealed class DiffModel
        {
            public readonly List<GameObjectChange> AddedGameObjects = new List<GameObjectChange>();
            public readonly List<GameObjectChange> RemovedGameObjects = new List<GameObjectChange>();
            public readonly List<RenameChange> RenamedGameObjects = new List<RenameChange>();
            public readonly List<ComponentChange> AddedComponents = new List<ComponentChange>();
            public readonly List<ComponentChange> RemovedComponents = new List<ComponentChange>();
            public readonly List<ScalarChange> ChangedScalars = new List<ScalarChange>();
            // Notes on blocks the differ skipped, such as PrefabInstance.
            public readonly List<string> Notes = new List<string>();

            public bool HasChanges =>
                AddedGameObjects.Count > 0 || RemovedGameObjects.Count > 0 ||
                RenamedGameObjects.Count > 0 || AddedComponents.Count > 0 ||
                RemovedComponents.Count > 0 || ChangedScalars.Count > 0;
        }

        /// <summary>Diff two scene or prefab texts, matching objects by fileID.</summary>
        public static DiffModel Diff(string beforeText, string afterText)
        {
            var before = Parse(beforeText ?? string.Empty);
            var after = Parse(afterText ?? string.Empty);
            return Compare(before, after);
        }

        // Parser

        public static SceneModel Parse(string text)
        {
            var model = new SceneModel();
            if (string.IsNullOrEmpty(text)) return model;

            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            int i = 0;
            // Skip leading directives (%YAML, %TAG) before the first document marker.
            while (i < lines.Length && !lines[i].StartsWith("--- ", StringComparison.Ordinal))
                i++;

            while (i < lines.Length)
            {
                var marker = lines[i];
                if (!marker.StartsWith("--- ", StringComparison.Ordinal)) { i++; continue; }

                ParseMarker(marker, out var classId, out var fileId);
                i++;

                var body = new List<string>();
                while (i < lines.Length && !lines[i].StartsWith("--- ", StringComparison.Ordinal))
                {
                    body.Add(lines[i]);
                    i++;
                }

                if (fileId == 0) continue; // The marker had no fileID.

                var doc = BuildDocument(classId, fileId, body);
                if (!model.Documents.ContainsKey(fileId))
                {
                    model.Documents[fileId] = doc;
                    model.Order.Add(fileId);
                    if (doc.IsPrefabInstance) model.UnparsedFileIds.Add(fileId);
                }
            }

            return model;
        }

        static void ParseMarker(string marker, out int classId, out long fileId)
        {
            classId = 0;
            fileId = 0;

            // Markers look like "--- !u!1 &410087039" or "--- !u!1001 &123 stripped".
            int bang = marker.IndexOf("!u!", StringComparison.Ordinal);
            int amp = marker.IndexOf('&');
            if (bang >= 0)
            {
                int start = bang + 3;
                int end = start;
                while (end < marker.Length && char.IsDigit(marker[end])) end++;
                int.TryParse(marker.Substring(start, end - start), out classId);
            }
            if (amp >= 0)
            {
                int start = amp + 1;
                int end = start;
                while (end < marker.Length && char.IsDigit(marker[end])) end++;
                long.TryParse(marker.Substring(start, end - start), out fileId);
            }
        }

        static YamlDocument BuildDocument(int classId, long fileId, List<string> body)
        {
            var doc = new YamlDocument { FileId = fileId, ClassId = classId };

            // The first nonblank body line is the root type key, such as "GameObject:".
            int start = 0;
            while (start < body.Count && body[start].Trim().Length == 0) start++;
            if (start < body.Count)
            {
                var rootLine = body[start].Trim();
                int colon = rootLine.IndexOf(':');
                doc.RootType = colon >= 0 ? rootLine.Substring(0, colon).Trim() : rootLine;
            }

            doc.IsPrefabInstance = classId == PrefabInstanceClassId ||
                                   string.Equals(doc.RootType, "PrefabInstance", StringComparison.Ordinal);

            if (doc.IsPrefabInstance)
                return doc;

            ParseProperties(doc, body, start + 1);

            if (classId == GameObjectClassId || string.Equals(doc.RootType, "GameObject", StringComparison.Ordinal))
            {
                doc.Scalars.TryGetValue("m_Name", out var name);
                doc.GameObjectName = name;
            }

            return doc;
        }

        /// <summary>Walk the property block under the root key into dotted scalar paths. Indentation drives nesting and a sequence item adds an [n] segment.</summary>
        static void ParseProperties(YamlDocument doc, List<string> body, int startIndex)
        {
            // Open mapping scopes, as parallel stacks of indent and path.
            var scopeIndents = new List<int>();
            var scopePaths = new List<string>();
            // Next sequence index for each open scope, keyed by indent.
            var seqCounters = new Dictionary<int, int>();

            for (int li = startIndex; li < body.Count; li++)
            {
                var raw = body[li];
                if (raw.TrimEnd().Length == 0) continue;
                if (raw.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;

                int indent = CountIndent(raw);
                var content = raw.Substring(indent);
                bool isSeqItem = content.StartsWith("- ", StringComparison.Ordinal) || content == "-";

                // Close the scopes this line is not inside. A key at a scope's indent is its sibling,
                // but a sequence item there is its child, because Unity writes items flush with their parent key.
                while (scopeIndents.Count > 0)
                {
                    int top = scopeIndents[scopeIndents.Count - 1];
                    if (indent < top || (indent == top && !isSeqItem))
                        PopScope(scopeIndents, scopePaths, seqCounters);
                    else
                        break;
                }

                string currentPrefix = scopePaths.Count > 0 ? scopePaths[scopePaths.Count - 1] : string.Empty;

                if (isSeqItem)
                {
                    int parentIndent = scopePaths.Count > 0 ? scopeIndents[scopeIndents.Count - 1] : -1;
                    int idx;
                    if (!seqCounters.TryGetValue(parentIndent, out idx)) idx = 0;
                    seqCounters[parentIndent] = idx + 1;

                    var itemBody = content.Length > 1 ? content.Substring(2).Trim() : string.Empty;
                    var itemPrefix = JoinPath(currentPrefix, "[" + idx + "]");

                    HandleEntry(doc, itemPrefix, itemBody);
                    continue;
                }

                int colon = FindKeyColon(content);
                if (colon < 0) continue;
                var key = content.Substring(0, colon).Trim();
                var value = content.Substring(colon + 1).Trim();
                var path = JoinPath(currentPrefix, key);

                if (value.Length == 0)
                {
                    // A key with no value opens a nested scope.
                    scopeIndents.Add(indent);
                    scopePaths.Add(path);
                    continue;
                }

                RecordKeyValue(doc, path, value);
            }
        }

        // Handle a "key: value" living directly on a sequence element (e.g. "- component: {fileID: N}").
        static void HandleEntry(YamlDocument doc, string itemPrefix, string itemBody)
        {
            if (itemBody.Length == 0) return;
            int colon = FindKeyColon(itemBody);
            if (colon < 0)
            {
                RecordKeyValue(doc, itemPrefix, itemBody);
                return;
            }
            var key = itemBody.Substring(0, colon).Trim();
            var value = itemBody.Substring(colon + 1).Trim();
            RecordKeyValue(doc, JoinPath(itemPrefix, key), value);
        }

        static void RecordKeyValue(YamlDocument doc, string path, string value)
        {
            if (path.StartsWith("m_Component.[", StringComparison.Ordinal) &&
                path.EndsWith(".component", StringComparison.Ordinal))
            {
                var fid = ExtractFileId(value);
                if (fid != 0) doc.ComponentFileIds.Add(fid);
                return;
            }

            // Keep m_Script out of the scalars and label the component with its guid.
            if (path == "m_Script")
            {
                var guid = ExtractGuid(value);
                if (!string.IsNullOrEmpty(guid)) doc.ScriptGuid = guid;
                return;
            }

            doc.Scalars[path] = value;
        }

        static void PopScope(List<int> scopeIndents, List<string> scopePaths, Dictionary<int, int> seqCounters)
        {
            int last = scopeIndents.Count - 1;
            int indent = scopeIndents[last];
            scopeIndents.RemoveAt(last);
            scopePaths.RemoveAt(last);
            seqCounters.Remove(indent);
        }

        // Find the colon that ends a mapping key, skipping colons inside inline flow values.
        static int FindKeyColon(string content)
        {
            int depth = 0;
            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') { if (depth > 0) depth--; }
                else if (c == ':' && depth == 0)
                {
                    // A key colon is followed by a space or the line end.
                    if (i + 1 >= content.Length || content[i + 1] == ' ') return i;
                }
            }
            return -1;
        }

        static int CountIndent(string line)
        {
            int n = 0;
            while (n < line.Length && line[n] == ' ') n++;
            return n;
        }

        static string JoinPath(string prefix, string segment)
        {
            return string.IsNullOrEmpty(prefix) ? segment : prefix + "." + segment;
        }

        static long ExtractFileId(string flow)
        {
            return ExtractLongField(flow, "fileID");
        }

        static long ExtractLongField(string flow, string field)
        {
            int idx = flow.IndexOf(field, StringComparison.Ordinal);
            if (idx < 0) return 0;
            int i = idx + field.Length;
            while (i < flow.Length && (flow[i] == ':' || flow[i] == ' ')) i++;
            int start = i;
            if (start < flow.Length && (flow[start] == '-' || flow[start] == '+')) i++;
            while (i < flow.Length && char.IsDigit(flow[i])) i++;
            if (i == start) return 0;
            return long.TryParse(flow.Substring(start, i - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        static string ExtractGuid(string flow)
        {
            int idx = flow.IndexOf("guid", StringComparison.Ordinal);
            if (idx < 0) return null;
            int i = idx + 4;
            while (i < flow.Length && (flow[i] == ':' || flow[i] == ' ')) i++;
            int start = i;
            while (i < flow.Length && IsHex(flow[i])) i++;
            return i > start ? flow.Substring(start, i - start) : null;
        }

        static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        // Comparison

        static DiffModel Compare(SceneModel before, SceneModel after)
        {
            var diff = new DiffModel();

            foreach (var fid in after.Order)
            {
                var ad = after.Documents[fid];
                if (!IsGameObject(ad)) continue;
                if (!before.Documents.TryGetValue(fid, out var bd) || !IsGameObject(bd))
                {
                    diff.AddedGameObjects.Add(new GameObjectChange { FileId = fid, Name = ad.GameObjectName });
                }
                else if (!string.Equals(bd.GameObjectName, ad.GameObjectName, StringComparison.Ordinal))
                {
                    diff.RenamedGameObjects.Add(new RenameChange
                    {
                        FileId = fid,
                        From = bd.GameObjectName,
                        To = ad.GameObjectName
                    });
                }
            }
            foreach (var fid in before.Order)
            {
                var bd = before.Documents[fid];
                if (!IsGameObject(bd)) continue;
                if (!after.Documents.TryGetValue(fid, out var ad) || !IsGameObject(ad))
                    diff.RemovedGameObjects.Add(new GameObjectChange { FileId = fid, Name = bd.GameObjectName });
            }

            CompareComponents(before, after, diff);

            foreach (var fid in after.Order)
            {
                var ad = after.Documents[fid];
                if (ad.IsPrefabInstance) continue;
                if (!before.Documents.TryGetValue(fid, out var bd) || bd.IsPrefabInstance) continue;

                bool isGo = IsGameObject(ad);

                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var k in ad.Scalars.Keys) keys.Add(k);
                foreach (var k in bd.Scalars.Keys) keys.Add(k);

                foreach (var key in keys)
                {
                    // m_Name changes are reported as renames.
                    if (isGo && key == "m_Name") continue;
                    bd.Scalars.TryGetValue(key, out var bv);
                    ad.Scalars.TryGetValue(key, out var av);
                    if (!string.Equals(bv, av, StringComparison.Ordinal))
                    {
                        diff.ChangedScalars.Add(new ScalarChange
                        {
                            FileId = fid,
                            OwnerType = ad.RootType,
                            OwnerName = ad.GameObjectName,
                            Property = key,
                            From = bv,
                            To = av
                        });
                    }
                }
            }

            EmitUnparsedNotes(before, after, diff);

            return diff;
        }

        static void CompareComponents(SceneModel before, SceneModel after, DiffModel diff)
        {
            // A component's identity is its fileID. Its type and script only label it.
            foreach (var fid in after.Order)
            {
                var ad = after.Documents[fid];
                if (!IsGameObject(ad)) continue;
                if (!before.Documents.TryGetValue(fid, out var bd) || !IsGameObject(bd)) continue;

                var beforeSet = new HashSet<long>(bd.ComponentFileIds);
                var afterSet = new HashSet<long>(ad.ComponentFileIds);

                foreach (var cfid in ad.ComponentFileIds)
                {
                    if (!beforeSet.Contains(cfid))
                        diff.AddedComponents.Add(MakeComponentChange(after, ad, cfid));
                }
                foreach (var cfid in bd.ComponentFileIds)
                {
                    if (!afterSet.Contains(cfid))
                        diff.RemovedComponents.Add(MakeComponentChange(before, bd, cfid));
                }
            }
        }

        static ComponentChange MakeComponentChange(SceneModel model, YamlDocument owner, long componentFileId)
        {
            string type = "Unknown";
            if (model.Documents.TryGetValue(componentFileId, out var comp))
            {
                type = comp.RootType ?? "Unknown";
                if (!string.IsNullOrEmpty(comp.ScriptGuid))
                    type = $"{type} ({comp.ScriptGuid})";
            }
            return new ComponentChange
            {
                GameObjectFileId = owner.FileId,
                GameObjectName = owner.GameObjectName,
                ComponentFileId = componentFileId,
                ComponentType = type
            };
        }

        static void EmitUnparsedNotes(SceneModel before, SceneModel after, DiffModel diff)
        {
            int beforePI = before.UnparsedFileIds.Count;
            int afterPI = after.UnparsedFileIds.Count;
            if (beforePI > 0 || afterPI > 0)
            {
                diff.Notes.Add(
                    $"Skipped {beforePI + afterPI} PrefabInstance/override block(s): m_Modifications " +
                    "and reparenting are not interpreted by the semantic differ. Use the raw unified diff " +
                    "(checkpoint_diff nameOnly=false) to inspect prefab overrides.");
            }
        }

        static bool IsGameObject(YamlDocument doc)
        {
            return doc != null && !doc.IsPrefabInstance &&
                   (doc.ClassId == GameObjectClassId ||
                    string.Equals(doc.RootType, "GameObject", StringComparison.Ordinal));
        }
    }
}
