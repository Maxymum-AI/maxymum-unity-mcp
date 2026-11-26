// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests.TypeProbes
{
    // Each probe shares its short name with a type outside the project. This assembly counts as project code because it sits in a local package.
    public class StrongName { }     // System.Security.Policy.StrongName, and others
    public class WindZone { }       // UnityEngine.WindZone
}

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A bare type name resolves to the project's own type, since the first type found can be a Visual Scripting example or an editor class.
    /// A project type that shares its name with an engine type is reported as ambiguous, not as not found.
    /// </summary>
    [TestFixture]
    public class TypeResolutionTests
    {
        [Test]
        public void TheProjectsOwnTypeWinsOverAnotherAssemblysTypeOfTheSameName()
        {
            Assert.AreEqual(typeof(TypeProbes.StrongName), ToolHelpers.FindType("StrongName"));
        }

        [Test]
        public void ANestedTypeDoesNotAnswerABareName()
        {
            var found = ToolHelpers.FindType("PlayerController");
            Assert.IsTrue(found == null || !found.IsNested, "a bare name resolved to the nested " + found?.FullName);
        }

        [Test]
        public void AProjectTypeNamedLikeAnEngineType_IsRefusedAndNamesBoth()
        {
            Assert.IsNull(ToolHelpers.FindType("WindZone"), "one of two types was picked silently");

            var body = JObject.Parse(ToolError.NotFound("Component type", "WindZone").Content[0].Text);
            var message = body["message"].Value<string>();
            StringAssert.Contains("UnityEngine.WindZone", message);
            StringAssert.Contains(typeof(TypeProbes.WindZone).FullName, message);
        }

        [Test]
        public void AnAmbiguousTypeName_DropsTheCallersNotFoundHint()
        {
            // A compile does not settle an ambiguity, so the hint that says to wait for one is dropped.
            var body = JObject.Parse(ToolError.NotFound("Component type", "WindZone",
                hint: "Script file exists; wait for the compile to finish (debug_wait_for_compilation), then retry.").Content[0].Text);
            var hint = body["hint"]?.Value<string>() ?? "";

            StringAssert.DoesNotContain("compile", hint);
            StringAssert.Contains("full name", hint);
        }

        [Test]
        public void AnAmbiguousGameObjectPath_DropsTheCallersNotFoundHint()
        {
            var parent = new UnityEngine.GameObject("__AmbiguityProbe");
            try
            {
                new UnityEngine.GameObject("Twin").transform.SetParent(parent.transform);
                new UnityEngine.GameObject("Twin").transform.SetParent(parent.transform);
                var body = JObject.Parse(ToolError.NotFound("GameObject", "__AmbiguityProbe/Twin",
                    hint: "Create it first with gameobject_create.").Content[0].Text);
                var hint = body["hint"]?.Value<string>() ?? "";

                StringAssert.DoesNotContain("Create it first", hint);
                StringAssert.Contains("[", hint, "the hint does not say how to name one of them");
            }
            finally { UnityEngine.Object.DestroyImmediate(parent); }
        }

        [Test]
        public void AnEngineTypeStillResolvesByItsShortName()
        {
            Assert.AreEqual(typeof(UnityEngine.Rigidbody), ToolHelpers.FindType("Rigidbody"));
            Assert.AreEqual(typeof(UnityEngine.UI.Image), ToolHelpers.FindType("Image"));
        }
    }
}
