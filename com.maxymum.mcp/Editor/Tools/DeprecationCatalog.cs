// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Maxymum.Mcp.Editor.Unity;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    internal enum DeprecationConfidence { High, Low }

    internal struct DeprecationViolation
    {
        public string Api;
        public int Line;
        public string Message;
        public string Replacement;
        public DeprecationConfidence Confidence;
        public bool IsError;
    }

    /// <summary>Catalog of Unity's Obsolete types and members, used to flag deprecated calls in script text.</summary>
    /// <remarks>
    /// A qualified member or an ambient static call is High and blocks the write. A bare type name is Low and only advises.
    /// Regex cannot resolve an instance receiver such as rb.velocity, so the compiler reports those.
    /// </remarks>
    [AutoStaticsCleanup]
    internal static partial class DeprecationCatalog
    {
        internal enum EntryKind { Type, Member }

        internal class Entry
        {
            public EntryKind Kind;
            public string TypeName;
            public string MemberName;
            public string ObsoleteMessage;
            public bool IsError;
            // Strongest confidence first, since TryMatch returns the first hit.
            public List<(Regex Pattern, DeprecationConfidence Confidence)> Patterns;
        }

        private static Lazy<List<Entry>> s_entries =
            new Lazy<List<Entry>>(Build, LazyThreadSafetyMode.ExecutionAndPublication);

        // Names too common in user code to match without a type prefix.
        private static readonly HashSet<string> s_bareDeny = new HashSet<string>(StringComparer.Ordinal)
        {
            "Awake", "Start", "Update", "LateUpdate", "FixedUpdate",
            "OnEnable", "OnDisable", "OnDestroy", "Reset",
            "OnGUI", "OnValidate", "OnDrawGizmos", "OnDrawGizmosSelected",
            "OnApplicationPause", "OnApplicationFocus", "OnApplicationQuit",
            "OnCollisionEnter", "OnCollisionExit", "OnCollisionStay",
            "OnCollisionEnter2D", "OnCollisionExit2D", "OnCollisionStay2D",
            "OnTriggerEnter", "OnTriggerExit", "OnTriggerStay",
            "OnTriggerEnter2D", "OnTriggerExit2D", "OnTriggerStay2D",
            "OnMouseDown", "OnMouseUp", "OnMouseUpAsButton",
            "OnMouseEnter", "OnMouseExit", "OnMouseOver", "OnMouseDrag",
            "OnBecameVisible", "OnBecameInvisible",
            "OnAnimatorIK", "OnAnimatorMove",
            "OnPreCull", "OnPreRender", "OnPostRender", "OnRenderImage", "OnRenderObject", "OnWillRenderObject",
            "OnParticleCollision", "OnParticleTrigger", "OnParticleSystemStopped",
            "OnControllerColliderHit",
            "OnJointBreak", "OnJointBreak2D",
            "OnTransformChildrenChanged", "OnTransformParentChanged",
            "OnAudioFilterRead",
            "OnLevelWasLoaded",
            "OnAfterDeserialize", "OnBeforeSerialize",
            "OnSceneGUI", "OnInspectorGUI",
            "Equals", "GetHashCode", "ToString", "GetType", "Finalize", "MemberwiseClone",
            "Dispose", "Close", "Initialize", "Init", "Setup", "Cleanup", "Open",
        };

        // Types whose obsolete statics a MonoBehaviour can call without a prefix. Only these get a bare High pattern.
        private static readonly HashSet<string> s_ambientStaticTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "UnityEngine.Object",
            "UnityEngine.Component",
            "UnityEngine.Behaviour",
            "UnityEngine.MonoBehaviour",
            "UnityEngine.GameObject",
            "UnityEngine.ScriptableObject",
        };

        // A shorter unqualified static call needs the type prefix to count as High.
        internal const int BareHighConfidenceMinLength = 10;

        // Captures the replacement after "Use" without needing "instead", which Unity sometimes leaves out.
        private static readonly Regex s_useInstead = new Regex(
            @"[Uu]se\s+(?<repl>[\w\.]+(?:<[^>]*>)?(?:\s*\([^\)]*\))?)",
            RegexOptions.Compiled);

        /// <summary>Find each catalog entry the script text uses, sorted by line.</summary>
        public static IReadOnlyList<DeprecationViolation> Scan(string content)
        {
            var results = new List<DeprecationViolation>();
            if (string.IsNullOrEmpty(content)) return results;

            var scanText = StripCommentsAndStrings(content);

            foreach (var entry in s_entries.Value)
            {
                var hit = TryMatch(scanText, entry);
                if (hit.HasValue) results.Add(hit.Value);
            }
            results.Sort((a, b) => a.Line.CompareTo(b.Line));
            return results;
        }

        /// <summary>Find the first High confidence violation, which blocks a write.</summary>
        public static DeprecationViolation? FirstBlocking(string content)
        {
            foreach (var v in Scan(content))
                if (v.Confidence == DeprecationConfidence.High) return v;
            return null;
        }

        internal static int EntryCount => s_entries.Value.Count;

        // Matching

        private static DeprecationViolation? TryMatch(string content, Entry entry)
        {
            foreach (var (pattern, conf) in entry.Patterns)
            {
                var m = pattern.Match(content);
                if (!m.Success) continue;
                return new DeprecationViolation
                {
                    Api = entry.Kind == EntryKind.Type
                        ? entry.TypeName
                        : entry.TypeName + "." + entry.MemberName,
                    Line = LineNumberAt(content, m.Index),
                    Message = entry.ObsoleteMessage,
                    Replacement = ExtractReplacement(entry.ObsoleteMessage),
                    Confidence = conf,
                    IsError = entry.IsError,
                };
            }
            return null;
        }

        private static int LineNumberAt(string content, int index)
        {
            int line = 1;
            for (int i = 0; i < index && i < content.Length; i++)
                if (content[i] == '\n') line++;
            return line;
        }

        /// <summary>Blank comments and string and char literals with spaces, keeping newlines so line numbers hold.</summary>
        /// <remarks>Interpolated strings are blanked whole, so a deprecated call inside a hole is left to the compiler.</remarks>
        internal static string StripCommentsAndStrings(string s)
        {
            var sb = new StringBuilder(s.Length);
            int i = 0, n = s.Length;
            while (i < n)
            {
                char c = s[i];

                // Line comment // … to end of line
                if (c == '/' && i + 1 < n && s[i + 1] == '/')
                {
                    while (i < n && s[i] != '\n') { sb.Append(' '); i++; }
                    continue;
                }

                // Block comment /* … */ (may span lines)
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    sb.Append("  "); i += 2;
                    while (i < n && !(s[i] == '*' && i + 1 < n && s[i + 1] == '/'))
                    {
                        sb.Append(s[i] == '\n' ? '\n' : ' '); i++;
                    }
                    if (i < n) { sb.Append("  "); i += 2; }
                    continue;
                }

                // Verbatim string, where "" is an escaped quote and newlines are allowed.
                if (c == '@' && i + 1 < n && s[i + 1] == '"')
                {
                    sb.Append("  "); i += 2;
                    while (i < n)
                    {
                        if (s[i] == '"')
                        {
                            if (i + 1 < n && s[i + 1] == '"') { sb.Append("  "); i += 2; continue; }
                            sb.Append(' '); i++; break;
                        }
                        sb.Append(s[i] == '\n' ? '\n' : ' '); i++;
                    }
                    continue;
                }

                // Regular or interpolated string, on one line with backslash escapes.
                if (c == '"' || (c == '$' && i + 1 < n && s[i + 1] == '"'))
                {
                    if (c == '$') { sb.Append(' '); i++; }
                    sb.Append(' '); i++; // opening quote
                    while (i < n && s[i] != '"' && s[i] != '\n')
                    {
                        if (s[i] == '\\' && i + 1 < n) { sb.Append("  "); i += 2; continue; }
                        sb.Append(' '); i++;
                    }
                    if (i < n && s[i] == '"') { sb.Append(' '); i++; }
                    continue;
                }

                // Char literal '.'
                if (c == '\'')
                {
                    sb.Append(' '); i++;
                    while (i < n && s[i] != '\'' && s[i] != '\n')
                    {
                        if (s[i] == '\\' && i + 1 < n) { sb.Append("  "); i += 2; continue; }
                        sb.Append(' '); i++;
                    }
                    if (i < n && s[i] == '\'') { sb.Append(' '); i++; }
                    continue;
                }

                sb.Append(c); i++;
            }
            return sb.ToString();
        }

        private static string ExtractReplacement(string message)
        {
            if (string.IsNullOrEmpty(message)) return null;
            var m = s_useInstead.Match(message);
            if (!m.Success) return null;
            var candidate = m.Groups["repl"].Value;
            // Reject plain English such as "the". A real replacement has a dot, a bracket or a capital.
            bool looksLikeCode = false;
            foreach (var c in candidate)
            {
                if (c == '.' || c == '<' || c == '(' || (c >= 'A' && c <= 'Z'))
                {
                    looksLikeCode = true;
                    break;
                }
            }
            return looksLikeCode ? candidate : null;
        }

        // Catalog build

        private static List<Entry> Build()
        {
            var list = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var asm in LoadedAssemblies.All())
            {
                if (!IsUnityAssembly(asm)) continue;

                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types?.Where(t => t != null).ToArray() ?? Array.Empty<Type>();
                }
                catch
                {
                    // An assembly that refuses reflection is skipped so the catalog still builds.
                    continue;
                }

                foreach (var type in types)
                {
                    if (type == null) continue;
                    if (!type.IsPublic && !type.IsNestedPublic) continue;

                    var typeObs = SafeGetObsolete(type);
                    if (typeObs != null)
                    {
                        var key = "T:" + (type.FullName ?? type.Name);
                        if (seen.Add(key))
                            list.Add(BuildTypeEntry(type, typeObs));
                        // Members of an obsolete type would only repeat its match.
                        continue;
                    }

                    MemberInfo[] members;
                    try
                    {
                        members = type.GetMembers(
                            BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (var member in members)
                    {
                        var memberObs = SafeGetObsolete(member);
                        if (memberObs == null) continue;
                        // Skip accessors, since the property or event carries the match.
                        if (member is MethodInfo mi && mi.IsSpecialName) continue;
                        // A constructor needs a new Foo( pattern, which the matcher does not build.
                        if (member is ConstructorInfo) continue;

                        var key = "M:" + (type.FullName ?? type.Name) + "." + member.Name;
                        if (!seen.Add(key)) continue;
                        list.Add(BuildMemberEntry(type, member, memberObs));
                    }
                }
            }

            return list;
        }

        private static ObsoleteAttribute SafeGetObsolete(MemberInfo m)
        {
            try { return m.GetCustomAttribute<ObsoleteAttribute>(inherit: false); }
            catch { return null; }
        }

        private static bool IsUnityAssembly(Assembly asm)
        {
            var name = asm.GetName().Name ?? "";
            return name == "UnityEngine"
                || name == "UnityEditor"
                || name.StartsWith("UnityEngine.", StringComparison.Ordinal)
                || name.StartsWith("UnityEditor.", StringComparison.Ordinal)
                || name.StartsWith("Unity.", StringComparison.Ordinal);
        }

        private static Entry BuildTypeEntry(Type type, ObsoleteAttribute obs)
        {
            // A bare type name like State is common, so a type match is only Low. The lookbehind skips member access.
            var typeName = type.Name;
            var pattern = new Regex(@"(?<![\w.])" + Regex.Escape(typeName) + @"\b", RegexOptions.Compiled);
            return new Entry
            {
                Kind = EntryKind.Type,
                TypeName = typeName,
                MemberName = null,
                ObsoleteMessage = obs.Message,
                IsError = obs.IsError,
                Patterns = new List<(Regex, DeprecationConfidence)>
                {
                    (pattern, DeprecationConfidence.Low),
                },
            };
        }

        private static Entry BuildMemberEntry(Type type, MemberInfo member, ObsoleteAttribute obs)
        {
            var typeName = type.Name;
            var memberName = member.Name;
            var escMember = Regex.Escape(memberName);
            var escType = Regex.Escape(typeName);

            var patterns = new List<(Regex, DeprecationConfidence)>();

            // High, since the qualifier names the type. \b allows a namespace prefix but rejects MyObject.
            patterns.Add((
                new Regex(@"\b" + escType + @"\s*\.\s*" + escMember + @"\b", RegexOptions.Compiled),
                DeprecationConfidence.High));

            // A bare call is High only for an ambient static. An instance member's receiver type is unknown.
            bool isStatic = member is MethodInfo m && m.IsStatic;
            if (isStatic
                && s_ambientStaticTypes.Contains(type.FullName ?? string.Empty)
                && !s_bareDeny.Contains(memberName)
                && memberName.Length >= BareHighConfidenceMinLength)
            {
                patterns.Add((
                    new Regex(@"(?<![\w.])" + escMember + @"\s*[<(]", RegexOptions.Compiled),
                    DeprecationConfidence.High));
            }

            return new Entry
            {
                Kind = EntryKind.Member,
                TypeName = typeName,
                MemberName = memberName,
                ObsoleteMessage = obs.Message,
                IsError = obs.IsError,
                Patterns = patterns,
            };
        }
    }
}
