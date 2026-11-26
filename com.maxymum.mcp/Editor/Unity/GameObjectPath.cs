// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Build and resolve "Root/Child" hierarchy paths, the one implementation every tool shares.</summary>
    /// <remarks>A path names exactly one object or nothing. A name shared by siblings gets its ordinal, as <c>Enemy[1]</c>, and a bare shared name resolves to nothing. A '/', '[' or '\' in a name is escaped with a backslash, so children are walked by hand and not through <see cref="Transform.Find"/>.</remarks>
    internal static class GameObjectPath
    {
        /// <summary>Resolve a scene path to its GameObject.</summary>
        /// <remarks>Searches every loaded scene, then the open prefab stage as one more scene.</remarks>
        internal static GameObject FindByPath(string path) => Resolve(path, out _);

        /// <summary>Resolve <paramref name="relativePath"/> below <paramref name="root"/> in <see cref="FindByPath"/>'s syntax. An empty path is the root.</summary>
        /// <remarks>For prefab assets, which <see cref="Explain"/> cannot walk. <paramref name="problem"/> says why the path resolves to nothing, with indexed spellings relative to <paramref name="root"/>.</remarks>
        internal static Transform FindRelative(Transform root, string relativePath, out string problem)
        {
            problem = null;
            if (root == null) return null;
            if (string.IsNullOrEmpty(relativePath)) return root;
            if (!TryParse(relativePath, out var segments))
            {
                problem = NotAPath(relativePath);
                return null;
            }
            var current = root;
            foreach (var seg in segments)
            {
                current = PickChild(current, seg, root, out problem);
                if (current == null) return null;
            }
            return current;
        }

        /// <summary>Explain why a path does not resolve, for a shared sibling name or an unescaped '/' in a name.</summary>
        internal static string Explain(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Resolve(path, out var problem);
            if (problem != null) return problem;

            // Look for an object whose name holds the raw '/' the caller did not escape.
            if (path.IndexOf('/') < 0) return null;
            var matches = new List<string>();
            foreach (var root in AllRoots())
                CollectUnescapedMatches(root.transform, path, matches);
            if (matches.Count == 0) return null;
            return "A '/' inside a GameObject's name must be escaped as '\\/'. Did you mean "
                + string.Join(" or ", matches.ConvertAll(m => "'" + m + "'")) + "?";
        }

        private static void CollectUnescapedMatches(Transform t, string rawPath, List<string> matches)
        {
            if (matches.Count >= 5) return;
            var path = ToPath(t);
            var raw = Unescape(path);
            if (raw == rawPath && path != rawPath) matches.Add(path);
            // Only descend where the raw text can still match, so this is not a whole scene walk.
            if (!rawPath.StartsWith(raw, System.StringComparison.Ordinal)) return;
            for (int i = 0; i < t.childCount; i++)
                CollectUnescapedMatches(t.GetChild(i), rawPath, matches);
        }

        /// <summary>Resolve a scene path. <paramref name="problem"/> is set when the path is malformed, ambiguous or indexed past the end.</summary>
        internal static GameObject Resolve(string path, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(path)) return null;
            if (!TryParse(path, out var segments))
            {
                problem = NotAPath(path);
                return null;
            }

            var roots = AllRoots();
            var candidates = new List<Transform>();
            foreach (var r in roots)
                if (r.name == segments[0].Name) candidates.Add(r.transform);
            var current = Pick(candidates, segments[0], null, null, out problem);
            if (current == null) return null;

            for (int i = 1; i < segments.Count; i++)
            {
                current = PickChild(current, segments[i], null, out problem);
                if (current == null) return null;
            }
            return current.gameObject;
        }

        private static string NotAPath(string path)
            => $"'{path}' is not a valid hierarchy path: a trailing '\\' escapes nothing.";

        // stopAt is the root of a relative path, or null for a scene path. Problems spell the parent relative to it.
        private static Transform PickChild(Transform parent, Segment seg, Transform stopAt, out string problem)
        {
            var candidates = new List<Transform>();
            for (int c = 0; c < parent.childCount; c++)
            {
                var child = parent.GetChild(c);
                if (child.name == seg.Name) candidates.Add(child);
            }
            return Pick(candidates, seg, parent, stopAt, out problem);
        }

        // parent is null for the scene roots. Its path is built only once a problem needs it, so a
        // lookup that succeeds never pays for it.
        private static Transform Pick(List<Transform> candidates, Segment seg, Transform parent, Transform stopAt, out string problem)
        {
            problem = null;
            if (candidates.Count == 0) return null;
            if (seg.Index < 0 && candidates.Count == 1) return candidates[0];
            if (seg.Index >= 0 && seg.Index < candidates.Count) return candidates[seg.Index];

            var underRoot = parent != null && parent == stopAt;
            var parentPath = parent == null || underRoot ? null : ToPath(parent, stopAt);
            var parentPrefix = parentPath == null ? "" : parentPath + "/";
            if (seg.Index < 0)
            {
                var options = new List<string>();
                for (int i = 0; i < candidates.Count && i < 5; i++)
                    options.Add($"'{parentPrefix}{Escape(seg.Name)}[{i}]'");
                var location = parent == null ? "at the scene root"
                    : underRoot ? "directly under the root"
                    : "under '" + parentPath + "'";
                problem = $"'{parentPrefix}{Escape(seg.Name)}' is ambiguous: {candidates.Count} GameObjects {location} "
                    + $"are named '{seg.Name}'. Add the sibling index — {string.Join(", ", options)}"
                    + (candidates.Count > 5 ? ", …" : "")
                    + ".";
                return null;
            }
            problem = $"'{parentPrefix}{Escape(seg.Name)}[{seg.Index}]' is out of range: only {candidates.Count} "
                + $"GameObject(s) named '{seg.Name}' there (indices 0..{candidates.Count - 1}).";
            return null;
        }

        /// <summary>Build the scene path of <paramref name="go"/>, the inverse of <see cref="FindByPath"/>.</summary>
        internal static string ToPath(GameObject go)
            => go == null ? null : ToPath(go.transform);

        internal static string ToPath(Transform t) => ToPath(t, null);

        /// <summary>Build the path of <paramref name="t"/> below <paramref name="stopAt"/>, or the full scene path when <paramref name="stopAt"/> is null.</summary>
        internal static string ToPath(Transform t, Transform stopAt)
        {
            if (t == null) return null;
            if (t == stopAt) return "";
            var parts = new List<string>();
            for (var cur = t; cur != null && cur != stopAt; cur = cur.parent)
                parts.Add(Escape(cur.name) + IndexSuffix(cur));
            parts.Reverse();
            return string.Join("/", parts);
        }

        /// <summary><see cref="GameObjectPath.ToPath(Transform)"/> for a walk that paths every object, reading each sibling list once.</summary>
        /// <remarks>Plain ToPath is quadratic over a whole hierarchy. Valid only while the hierarchy is unchanged, so use one per read only walk.</remarks>
        internal sealed class Cache
        {
            private readonly Dictionary<Transform, string> _paths = new Dictionary<Transform, string>();
            private readonly Dictionary<Transform, string> _segments = new Dictionary<Transform, string>();

            internal string ToPath(GameObject go) => go == null ? null : ToPath(go.transform);

            internal string ToPath(Transform t)
            {
                if (t == null) return null;
                if (_paths.TryGetValue(t, out var path)) return path;
                var parent = t.parent;
                path = parent == null ? SegmentOf(t) : ToPath(parent) + "/" + SegmentOf(t);
                _paths[t] = path;
                return path;
            }

            // Number the whole sibling list at once so each name is read once.
            private string SegmentOf(Transform t)
            {
                if (_segments.TryGetValue(t, out var segment)) return segment;
                var siblings = SiblingsOf(t);
                var names = new string[siblings.Count];
                var counts = new Dictionary<string, int>();
                for (int i = 0; i < siblings.Count; i++)
                {
                    names[i] = siblings[i].name;
                    counts.TryGetValue(names[i], out var n);
                    counts[names[i]] = n + 1;
                }
                var seen = new Dictionary<string, int>();
                for (int i = 0; i < siblings.Count; i++)
                {
                    var suffix = "";
                    if (counts[names[i]] > 1)
                    {
                        seen.TryGetValue(names[i], out var ordinal);
                        seen[names[i]] = ordinal + 1;
                        suffix = "[" + ordinal + "]";
                    }
                    _segments[siblings[i]] = Escape(names[i]) + suffix;
                }
                // An object missing from its own sibling list gets no index, as in IndexSuffix.
                if (!_segments.TryGetValue(t, out segment))
                    _segments[t] = segment = Escape(t.name);
                return segment;
            }
        }

        // "[k]" when siblings share this name.
        private static string IndexSuffix(Transform t)
        {
            var name = t.name;
            int ordinal = -1, count = 0;
            foreach (var sibling in SiblingsOf(t))
            {
                if (sibling.name != name) continue;
                if (sibling == t) ordinal = count;
                count++;
            }
            return count > 1 && ordinal >= 0 ? "[" + ordinal + "]" : "";
        }

        // The list t is numbered among, its parent's children or every loaded root. The order must match Resolve, or an index would name another object.
        private static List<Transform> SiblingsOf(Transform t)
        {
            var siblings = new List<Transform>();
            var parent = t.parent;
            if (parent != null)
            {
                for (int c = 0; c < parent.childCount; c++)
                    siblings.Add(parent.GetChild(c));
                return siblings;
            }
            var scene = t.gameObject.scene;
            var roots = scene.isLoaded && IsInSceneManager(scene)
                ? AllRoots()
                : scene.IsValid() ? scene.GetRootGameObjects() : new[] { t.gameObject };
            foreach (var r in roots)
                siblings.Add(r.transform);
            return siblings;
        }

        private static bool IsInSceneManager(Scene scene)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i) == scene) return true;
            var stage = OpenPrefabStageScene();
            return stage.HasValue && stage.Value == scene;
        }

        /// <summary>The scene of the prefab open in prefab mode, if any.</summary>
        internal static Scene? OpenPrefabStageScene()
        {
            var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
            return stage != null && stage.scene.IsValid() && stage.scene.isLoaded ? stage.scene : (Scene?)null;
        }

        /// <summary>Escape a name for a path segment with a backslash before '\', '/' and '['.</summary>
        internal static string Escape(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? "";
            if (name.IndexOf('\\') < 0 && name.IndexOf('/') < 0 && name.IndexOf('[') < 0) return name;
            var sb = new StringBuilder(name.Length + 4);
            foreach (var ch in name)
            {
                if (ch == '\\' || ch == '/' || ch == '[') sb.Append('\\');
                sb.Append(ch);
            }
            return sb.ToString();
        }

        // Strip escapes and indices, giving what a caller types without knowing the syntax.
        private static string Unescape(string path)
        {
            var sb = new StringBuilder(path.Length);
            for (int i = 0; i < path.Length; i++)
            {
                var ch = path[i];
                if (ch == '\\' && i + 1 < path.Length) { sb.Append(path[++i]); continue; }
                if (ch == '[' && TryReadIndex(path, i, out _, out var close)) { i = close; continue; }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private struct Segment
        {
            public string Name;
            public int Index; // -1 = none given
        }

        // Splits on unescaped '/', unescapes each name, and peels an unescaped trailing "[n]".
        private static bool TryParse(string path, out List<Segment> segments)
        {
            segments = new List<Segment>();
            var name = new StringBuilder();
            int index = -1;
            for (int i = 0; i <= path.Length; i++)
            {
                if (i == path.Length || path[i] == '/')
                {
                    segments.Add(new Segment { Name = name.ToString(), Index = index });
                    name.Clear();
                    index = -1;
                    continue;
                }
                var ch = path[i];
                if (ch == '\\')
                {
                    if (i + 1 >= path.Length) return false;
                    name.Append(path[++i]);
                    continue;
                }
                if (ch == '[' && TryReadIndex(path, i, out var value, out var end))
                {
                    index = value;
                    i = end; // TryReadIndex checked that '/' or the end follows.
                    continue;
                }
                name.Append(ch);
            }
            return true;
        }

        // Read "[digits]" followed by '/' or the end. Anything else stays in the name, so "Slot [A]" resolves unescaped.
        private static bool TryReadIndex(string path, int open, out int value, out int close)
        {
            value = 0;
            close = path.IndexOf(']', open);
            if (close <= open + 1) return false;
            if (close + 1 < path.Length && path[close + 1] != '/') return false;
            for (int i = open + 1; i < close; i++)
            {
                if (path[i] < '0' || path[i] > '9') return false;
                value = value * 10 + (path[i] - '0');
                if (value > 1_000_000) return false;
            }
            return true;
        }

        /// <summary>Collect the root GameObjects of every loaded scene, then of the open prefab stage.</summary>
        internal static GameObject[] AllRoots()
        {
            var roots = new List<GameObject>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) roots.AddRange(scene.GetRootGameObjects());
            }
            var stage = OpenPrefabStageScene();
            if (stage.HasValue) roots.AddRange(stage.Value.GetRootGameObjects());
            return roots.ToArray();
        }
    }
}
