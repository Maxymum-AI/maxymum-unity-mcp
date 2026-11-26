// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// script_find_by_type's NotFound hint names a file as "probably written and not yet
    /// recompiled" and tells the model not to rewrite it, so the file it names must be one that can
    /// be that type's uncompiled source. A name such as "Spinner.Update" must not point at a
    /// compiled package script in another namespace, such as Visual Scripting's Update.cs.
    /// </summary>
    [TestFixture]
    public class ScriptFileGuessTests
    {
        const string VisualScriptingUpdate =
            "namespace Unity.VisualScripting\n{\n    public sealed class Update : MachineEventUnit<EmptyEventArgs> { }\n}\n";

        [Test]
        public void AQualifiedName_NeedsTheFileToDeclareThatNamespace()
        {
            Assert.IsFalse(ScriptTools.CouldDefine("Spinner.Update", "Assets/Scripts/Update.cs", VisualScriptingUpdate, editable: true));
            Assert.IsFalse(ScriptTools.CouldDefine("Spinner.Update", "Assets/Scripts/Update.cs", "public class Update : MonoBehaviour { }", editable: true),
                "no namespace at all is not namespace Spinner");
            Assert.IsTrue(ScriptTools.CouldDefine("Game.Player.PlayerController", "Assets/Scripts/PlayerController.cs",
                "namespace Game.Player\n{\n    public class PlayerController : MonoBehaviour { }\n}\n", editable: true));
            Assert.IsTrue(ScriptTools.CouldDefine("Game.Player.PlayerController", "Assets/Scripts/PlayerController.cs",
                "namespace Game.Player;\n\npublic class PlayerController : MonoBehaviour { }\n", editable: true), "a file-scoped namespace");
        }

        [Test]
        public void AnInstalledPackage_IsNeverTheUncompiledScript()
        {
            Assert.IsFalse(ScriptTools.CouldDefine("Update", "Packages/com.unity.visualscripting/Runtime/Update.cs", VisualScriptingUpdate, editable: false),
                "a package from the cache is compiled with the editor, so it is not a script waiting for a recompile");
        }

        [Test]
        public void TheFileMustDeclareTheType()
        {
            Assert.IsTrue(ScriptTools.CouldDefine("PlayerController", "Assets/PlayerController.cs", "public class PlayerController : MonoBehaviour { }", editable: true));
            Assert.IsTrue(ScriptTools.CouldDefine("Settings", "Assets/Settings.cs", "public struct Settings { }", editable: true),
                "structs, enums, interfaces and records are types too");
            Assert.IsFalse(ScriptTools.CouldDefine("PlayerController", "Assets/PlayerController.cs", "public class SomethingElse : MonoBehaviour { }", editable: true));
            Assert.IsFalse(ScriptTools.CouldDefine("PlayerController", "Assets/Other.cs", "public class PlayerController { }", editable: true),
                "Unity needs the file named after the type");
        }
    }
}
