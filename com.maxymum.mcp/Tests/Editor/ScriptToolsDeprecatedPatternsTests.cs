// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ScriptToolsDeprecatedPatternsTests
    {
        // CheckDeprecatedPatterns
        // DeprecationCatalog reads the installed Unity's [Obsolete] members, so these tests depend on Unity 6 deprecations.

        [Test]
        public void CheckDeprecated_NullOrEmpty_PassesThrough()
        {
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(null));
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(""));
        }

        [Test]
        public void CheckDeprecated_CleanScript_PassesThrough()
        {
            // FindFirstObjectByType and FindObjectsByType(FindObjectsSortMode) are deprecated in 6000.5,
            // so the clean script uses FindAnyObjectByType.
            const string clean = @"
using UnityEngine;
public class Player : MonoBehaviour
{
    void Start()
    {
        var camera = Object.FindAnyObjectByType<Camera>();
        var light = Object.FindAnyObjectByType<Light>();
    }
}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(clean));
        }

        [Test]
        public void CheckDeprecated_FindObjectOfTypeGeneric_Rejected()
        {
            const string code = @"
public class Foo : MonoBehaviour
{
    void Start() { var c = FindObjectOfType<Camera>(); }
}";
            var err = ScriptTools.CheckDeprecatedPatterns(code);
            Assert.IsNotNull(err);
            Assert.IsTrue(err.IsError);
            StringAssert.Contains("FindObjectOfType", err.Content[0].Text);
        }

        [Test]
        public void CheckDeprecated_ObjectQualifiedFindObjectOfType_Rejected()
        {
            const string code = @"var c = Object.FindObjectOfType<Camera>();";
            var err = ScriptTools.CheckDeprecatedPatterns(code);
            Assert.IsNotNull(err);
        }

        [Test]
        public void CheckDeprecated_FullyQualifiedFindObjectOfType_Rejected()
        {
            const string code = @"var c = UnityEngine.Object.FindObjectOfType<Camera>();";
            Assert.IsNotNull(ScriptTools.CheckDeprecatedPatterns(code));
        }

        [Test]
        public void CheckDeprecated_FindObjectsOfTypeGeneric_Rejected()
        {
            const string code = @"var ls = FindObjectsOfType<Light>();";
            Assert.IsNotNull(ScriptTools.CheckDeprecatedPatterns(code));
        }

        [Test]
        public void CheckDeprecated_NonGenericFindObjectOfType_Rejected()
        {
            // The typeof overload is also deprecated, so the pattern matches "FindObjectOfType(" too.
            const string code = @"var c = Object.FindObjectOfType(typeof(Camera));";
            Assert.IsNotNull(ScriptTools.CheckDeprecatedPatterns(code));
        }

        [Test]
        public void CheckDeprecated_ErrorMessageNamesTheReplacement()
        {
            const string code = @"var c = FindObjectOfType<Camera>();";
            var err = ScriptTools.CheckDeprecatedPatterns(code);
            Assert.IsTrue(err.IsError);
            var body = JObject.Parse(err.Content[0].Text);
            var msg = body["message"]?.Value<string>() ?? "";
            var hint = body["hint"]?.Value<string>() ?? "";
            StringAssert.Contains("FindObjectOfType", msg);
            // The hint quotes Unity's own [Obsolete] message, which varies by version, so any modern finder passes.
            Assert.That(hint, Does.Match(@"Find(First|Any)ObjectByType"),
                $"hint should name a concrete FindXObjectByType replacement; got: {hint}");
        }

        [Test]
        public void CheckDeprecated_LineNumberReported()
        {
            const string code = "// line 1\n// line 2\n// line 3\nvar c = FindObjectOfType<Camera>();";
            var err = ScriptTools.CheckDeprecatedPatterns(code);
            Assert.IsNotNull(err);
            var body = JObject.Parse(err.Content[0].Text);
            StringAssert.Contains("line 4", body["message"]?.Value<string>() ?? "");
        }

        [Test]
        public void CheckDeprecated_SubstringMatchInsideOtherIdentifier_NotRejected()
        {
            // The word boundary keeps a wrapper such as MyFindObjectOfType from matching.
            const string code = @"
public class Util
{
    public static T MyFindObjectOfType<T>() where T : Object => Object.FindAnyObjectByType<T>();
}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "Identifier prefix shouldn't trip the deprecation regex.");
        }

        // DeprecationCatalog

        [Test]
        public void Catalog_IsNonEmpty()
        {
            // Unity ships hundreds of [Obsolete] members, so an empty catalog means the feature is dead.
            Assert.Greater(DeprecationCatalog.EntryCount, 10,
                "Catalog should have reflected over UnityEngine/UnityEditor and found obsolete members.");
        }

        [Test]
        public void Catalog_FindObjectOfType_IsHighConfidence()
        {
            // FindObjectOfType reaches BareHighConfidenceMinLength, so its bare call is High.
            // A shorter name gets no bare pattern at all.
            const string code = @"var c = FindObjectOfType<Camera>();";
            var violations = DeprecationCatalog.Scan(code);
            Assert.That(violations.Any(v =>
                v.Api.EndsWith("FindObjectOfType") &&
                v.Confidence == DeprecationConfidence.High));
        }

        [Test]
        public void Catalog_MonoBehaviourMessage_DoesNotFalseMatch()
        {
            // The deny list skips bare MonoBehaviour message names, so a user Update passes.
            const string code = @"
public class Player : MonoBehaviour
{
    void Update() { /* user update logic */ }
    void Reset() { /* user reset logic */ }
    void Start() { /* user start logic */ }
}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "MonoBehaviour message names shouldn't trigger bare matches even if Unity has obsoleted some method with the same name on a specific type.");
        }

        [Test]
        public void Catalog_ScanReturnsLineAndApiOnHit()
        {
            const string code = "// l1\n// l2\nvar c = Object.FindObjectOfType<Camera>();";
            var violations = DeprecationCatalog.Scan(code);
            var hit = violations.FirstOrDefault(v => v.Api.EndsWith("FindObjectOfType"));
            Assert.AreNotEqual(default(DeprecationViolation), hit, "Expected a violation for FindObjectOfType.");
            Assert.AreEqual(3, hit.Line, "Line should be 1-based; the call is on line 3.");
            StringAssert.Contains("FindObjectOfType", hit.Api);
        }

        [Test]
        public void Catalog_FirstBlocking_OnlyReturnsHighConfidence()
        {
            // The clean script qualifies many names but none are deprecated, so FirstBlocking must not block.
            const string clean = @"
using UnityEngine;
public class Player : MonoBehaviour
{
    void Start()
    {
        var camera = Object.FindAnyObjectByType<Camera>();
    }
}";
            Assert.IsNull(DeprecationCatalog.FirstBlocking(clean));
        }

        // script_check_deprecations

        [Test]
        public void ScriptCheckDeprecations_CleanContent_ReturnsClean()
        {
            var result = (object)ScriptTools.CheckDeprecations(
                "public class C { void M() { var c = Object.FindAnyObjectByType<Camera>(); } }");
            var jo = Maxymum.Mcp.Core.Serialization.McpJsonSerializer.SerializeToJObject(result);
            Assert.IsTrue(jo["clean"].Value<bool>());
            Assert.AreEqual(0, (jo["violations"] as JArray)?.Count ?? -1);
        }

        [Test]
        public void ScriptCheckDeprecations_DeprecatedContent_ReportsViolation()
        {
            var result = ScriptTools.CheckDeprecations("var c = FindObjectOfType<Camera>();");
            var jo = Maxymum.Mcp.Core.Serialization.McpJsonSerializer.SerializeToJObject(result);
            Assert.IsFalse(jo["clean"].Value<bool>());
            var violations = jo["violations"] as JArray;
            Assert.IsNotNull(violations);
            Assert.Greater(violations.Count, 0);

            // McpJsonSerializer registers StringEnumConverter, so confidence arrives as a name, not a number.
            var first = violations[0];
            Assert.AreEqual("High", first["confidence"].Value<string>());
            StringAssert.Contains("FindObjectOfType", first["api"].Value<string>());
        }

        // False positives
        // An obsolete Unity type name such as `State` inside a comment must not block a
        // legitimate write.

        [Test]
        public void CheckDeprecated_DeprecatedNameInComment_NotBlocked()
        {
            // `State` is an obsolete Unity type, but here it's only a comment word.
            const string code = "public class Foo\n{\n    // State variables below\n    private int x;\n}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "A deprecated name appearing only inside a comment must not block the write.");
        }

        [Test]
        public void CheckDeprecated_DeprecatedNameInString_NotBlocked()
        {
            // FindObjectOfType inside a string literal must not trip either.
            const string code = "public class Foo { string note = \"avoid FindObjectOfType here\"; }";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "A deprecated name inside a string literal must not block the write.");
        }

        [Test]
        public void CheckDeprecated_UserDefinedStateType_NotBlocked()
        {
            // Users define their own `State` types, and Unity's obsolete `State` must not block them.
            const string code = @"
public enum State { Idle, Running, Jumping }
public class Machine
{
    private State current = State.Idle;
    public State Current => current;
}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "A user-defined type sharing a name with an obsolete Unity type must not block.");
        }

        [Test]
        public void CheckDeprecated_SectionCommentInController_NotBlocked()
        {
            // A `// State` section comment in an otherwise clean controller.
            const string code = @"
using UnityEngine;
public class FPSController : MonoBehaviour
{
    private Rigidbody rb;

    // State
    private Vector2 moveInput;
    private bool isGrounded;

    private void OnEnable() { rb = GetComponent<Rigidbody>(); }
}";
            Assert.IsNull(ScriptTools.CheckDeprecatedPatterns(code),
                "A controller with a // State section comment must write cleanly.");
        }

        [Test]
        public void Catalog_ObsoleteTypeNameBare_IsNeverHighConfidence()
        {
            // A bare obsolete type name may raise a Low advisory but never High, since it can match a user type.
            var violations = DeprecationCatalog.Scan("public class C { State s; }");
            Assert.IsFalse(violations.Any(v => v.Confidence == DeprecationConfidence.High),
                "Bare type-name references must not be high-confidence.");
        }

        // StripCommentsAndStrings

        [Test]
        public void Strip_BlanksCommentsAndStrings_PreservesLines()
        {
            const string src = "a // FindObjectOfType\nb \"FindObjectOfType\" c\n/* FindObjectOfType */ d";
            var stripped = DeprecationCatalog.StripCommentsAndStrings(src);
            Assert.IsFalse(stripped.Contains("FindObjectOfType"),
                "Deprecated tokens inside comments/strings should be blanked.");
            StringAssert.Contains("a", stripped);
            StringAssert.Contains("b", stripped);
            StringAssert.Contains("d", stripped);
            // Newlines stay so line numbers do not shift.
            Assert.AreEqual(src.Count(ch => ch == '\n'), stripped.Count(ch => ch == '\n'));
            Assert.AreEqual(src.Length, stripped.Length);
        }

        [Test]
        public void Strip_VerbatimAndCharLiterals_Handled()
        {
            const string src = "var p = @\"C:\\FindObjectOfType\\x\"; char c = '\"';";
            var stripped = DeprecationCatalog.StripCommentsAndStrings(src);
            Assert.IsFalse(stripped.Contains("FindObjectOfType"));
            // A char literal holding a quote must not leave the scanner inside a string.
            StringAssert.Contains("char c", stripped);
        }
    }
}
