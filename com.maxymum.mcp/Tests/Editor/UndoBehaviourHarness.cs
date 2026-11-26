// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Runs an Undoable tool for real and checks that one undo restores every loaded scene.
    /// UndoableIsBackedTests only proves a tool calls an undo API, so this catches the wrong object, late recording or half a scope.
    /// It compares the whole serialized scene so untested side effects count, and it asserts the snapshot changed so a no-op fails.
    /// </summary>
    public static class UndoBehaviourHarness
    {
        /// <summary>Serialize every loaded scene plus the watched assets, which a scene walk cannot see.</summary>
        public static string Snapshot(IEnumerable<Object> watched)
        {
            var sb = new StringBuilder();

            for (var s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                sb.Append("SCENE ").Append(scene.name).Append('\n');
                foreach (var root in scene.GetRootGameObjects())
                    Walk(root, sb, 1);
            }

            foreach (var o in watched ?? Enumerable.Empty<Object>())
            {
                sb.Append("WATCHED ");
                if (o == null) { sb.Append("<destroyed>\n"); continue; }
                sb.Append(o.GetType().Name).Append(' ').Append(o.name).Append(' ')
                  .Append(Serialize(o)).Append('\n');
                AppendObjectReferences(o, sb, "  ");
            }

            return sb.ToString();
        }

        private static void Walk(GameObject go, StringBuilder sb, int depth)
        {
            var pad = new string(' ', depth * 2);
            sb.Append(pad).Append(go.name)
              .Append("|active=").Append(go.activeSelf)
              .Append("|tag=").Append(go.tag)
              .Append("|layer=").Append(go.layer)
              .Append("|static=").Append(GameObjectUtility.GetStaticEditorFlags(go))
              .Append('\n');

            foreach (var c in go.GetComponents<Component>())
            {
                sb.Append(pad).Append("  <");
                // A null component is a missing script, which a bad undo of a removal can leave.
                sb.Append(c == null ? "missing script" : c.GetType().FullName);
                if (c != null) sb.Append(' ').Append(Serialize(c));
                sb.Append(">\n");
                if (c != null) AppendObjectReferences(c, sb, pad + "    ");
            }

            for (var i = 0; i < go.transform.childCount; i++)
                Walk(go.transform.GetChild(i).gameObject, sb, depth + 1);
        }

        /// <summary>Append every object reference property, which EditorJsonUtility.ToJson leaves out.</summary>
        /// <remarks>Each target carries its GlobalObjectId, so a different object with the same name shows as a difference.</remarks>
        private static void AppendObjectReferences(Object o, StringBuilder sb, string pad)
        {
            try
            {
                using var so = new SerializedObject(o);
                var it = so.GetIterator();
                while (it.Next(enterChildren: true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    sb.Append(pad).Append("ref ").Append(it.propertyPath).Append(" = ");
                    var target = it.objectReferenceValue;
                    // GetInstanceID is obsolete on newer editors and GetEntityId is missing on 6000.0, so GlobalObjectId identifies the target.
                    sb.Append(target == null
                        ? "<null>"
                        : target.GetType().Name + " '" + target.name + "' @" +
                          GlobalObjectId.GetGlobalObjectIdSlow(target));
                    sb.Append('\n');
                }
            }
            catch (Exception)
            {
                // A type SerializedObject refuses reads the same every time.
                sb.Append(pad).Append("ref <unreadable>\n");
            }
        }

        private static string Serialize(Object o)
        {
            // Fixed text, since exception messages can differ between calls.
            try { return EditorJsonUtility.ToJson(o); }
            catch (Exception) { return "<unserializable " + o.GetType().FullName + ">"; }
        }

        /// <summary>Run one recipe and assert a single undo restores everything.</summary>
        /// <remarks>The snapshot is taken after arrange builds its objects and before the tool runs.</remarks>
        public static void AssertOneUndoRestoresEverything(
            string toolName, Func<List<Object>, Func<object>> arrange)
        {
            var watched = new List<Object>();
            var act = arrange(watched);
            Assert.IsNotNull(act, toolName + ": the recipe returned no call to make.");

            var before = Snapshot(watched);

            // The tool records into this group, so one PerformUndo is one Ctrl+Z, as Undoable promises.
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("undo-behaviour probe: " + toolName);

            // Check the tool's own result first, so a refusal fails as a refusal and not as nothing changed.
            var result = ToolTestBase.Normalize(act());
            Assert.IsFalse(result.IsError,
                toolName + " returned an error, so its undo was never exercised: " +
                (result.Content.Count > 0 ? result.Content[0].Text : "<no content>"));

            var after = Snapshot(watched);
            Assert.AreNotEqual(before, after,
                toolName + ": nothing observable changed, so this case proves NOTHING about undo. " +
                "Either the tool no-opped on these arguments, or it changed something the scene " +
                "snapshot cannot see (an asset? add it to the watched list).");

            Undo.PerformUndo();

            var restored = Snapshot(watched);
            Assert.AreEqual(before, restored,
                toolName + " declares Undoable -- which AUTO-APPROVES it, so the user was never " +
                "asked -- but one Ctrl+Z did NOT put the project back. That promise is what bought " +
                "the missing prompt.\n" + FirstDifference(before, restored));
        }

        /// <summary>Find the first differing line, since a full scene diff is unreadable in a test runner.</summary>
        private static string FirstDifference(string expected, string actual)
        {
            var e = expected.Split('\n');
            var a = actual.Split('\n');
            for (var i = 0; i < Math.Max(e.Length, a.Length); i++)
            {
                var le = i < e.Length ? e[i] : "<end of snapshot>";
                var la = i < a.Length ? a[i] : "<end of snapshot>";
                if (le != la)
                    return "first difference at line " + (i + 1) +
                           ":\n  before undo (expected): " + le +
                           "\n  after  undo (actual)  : " + la;
            }
            return "<snapshots differ in length only>";
        }

        /// <summary>List every Undoable tool implemented in the assembly, one NUnit case each, so a new one cannot ship without a recipe.</summary>
        public static IEnumerable<string> UndoableToolsIn(string assemblyName)
        {
            var names = new List<string>();
            foreach (var t in new MethodRegistry().ScanAll())
            {
                var attr = t.Method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null || !attr.Undoable) continue;
                if (t.Method.DeclaringType?.Assembly.GetName().Name != assemblyName) continue;
                names.Add(t.Name);
            }
            names.Sort(StringComparer.Ordinal);
            return names;
        }
    }
}
