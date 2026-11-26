// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the script_find_symbol scanner finds the declaring line of each type and member and
    /// never takes a mention for a declaration. Reflection decides what exists.
    /// </summary>
    [TestFixture]
    public class CSharpDeclarationsTests
    {
        static List<CSharpDeclarations.Declaration> Scan(params string[] lines) =>
            CSharpDeclarations.Scan(string.Join("\n", lines));

        static CSharpDeclarations.Declaration One(List<CSharpDeclarations.Declaration> all, string name)
        {
            var found = all.Where(d => d.Name == name).ToList();
            Assert.AreEqual(1, found.Count, $"'{name}' declared once; found: {string.Join(", ", all.Select(d => d.Kind + " " + d.Name))}");
            return found[0];
        }

        [Test]
        public void Types_GetTheirReflectionFullNames()
        {
            var all = Scan(
                "namespace Game.Core",
                "{",
                "    public class Outer<T> where T : class, new()",
                "    {",
                "        public struct Inner { }",
                "        private enum Mode { A, B = 2, C }",
                "        public delegate void Done(int code);",
                "    }",
                "    interface IThing { }",
                "    public record Point(int X, int Y);",
                "}");
            var outer = One(all, "Outer");
            Assert.AreEqual(("class", "Game.Core.Outer`1", 3), (outer.Kind, outer.FullName, outer.Line));
            Assert.AreEqual("Game.Core.Outer`1+Inner", One(all, "Inner").FullName);
            Assert.AreEqual("Game.Core.Outer`1+Mode", One(all, "Mode").FullName);
            Assert.AreEqual(("delegate", "Game.Core.Outer`1+Done"), (One(all, "Done").Kind, One(all, "Done").FullName));
            Assert.AreEqual(("interface", "Game.Core.IThing"), (One(all, "IThing").Kind, One(all, "IThing").FullName));
            Assert.AreEqual(("record", "Game.Core.Point"), (One(all, "Point").Kind, One(all, "Point").FullName));
            foreach (var member in new[] { "A", "B", "C" })
                Assert.AreEqual(("enumMember", "Game.Core.Outer`1+Mode"), (One(all, member).Kind, One(all, member).Container));
            Assert.AreEqual(1, all.Count(d => d.Kind == "class"), "a 'where T : class' constraint is not a class");
        }

        [Test]
        public void AFileScopedNamespace_NamesWhatFollows()
        {
            var all = Scan("namespace A.B;", "class C { void M() { } }");
            Assert.AreEqual("A.B.C", One(all, "C").FullName);
            Assert.AreEqual(("method", "A.B.C"), (One(all, "M").Kind, One(all, "M").Container));
        }

        [Test]
        public void Members_OfEveryKind_AreFoundAtTheirLines()
        {
            var all = Scan(
                "class Player : MonoBehaviour",
                "{",
                "    [SerializeField, Range(0, 10)] float speed = 2f, jump;",
                "    public const int Max = 3;",
                "    public event System.Action Died;",
                "    public event System.Action Hit { add { } remove { } }",
                "    public int Health { get; private set; } = 100;",
                "    public bool Alive => Health > 0;",
                "    public int this[int i] => i;",
                "    public Player() { }",
                "    ~Player() { }",
                "    public void Move(Vector3 to) { }",
                "    public void Move(float x, float y) => Move(new Vector3(x, y, 0));",
                "    T Get<T>() where T : class { return null; }",
                "    (int a, int b) Pair() => (1, 2);",
                "    void System.IDisposable.Dispose() { }",
                "    public static Player operator +(Player a, Player b) => a;",
                "    System.Collections.Generic.Dictionary<int, string> map = new System.Collections.Generic.Dictionary<int, string> { { 1, \"a\" } };",
                "    public string @default, @ref, async;",
                "    public fixed byte buffer[16], spare[2];",
                "}");
            var members = all.Where(d => d.Container == "Player").ToList();
            void Is(string name, string kind, int line)
            {
                var d = members.SingleOrDefault(m => m.Name == name && m.Line == line);
                Assert.IsNotNull(d, $"{kind} '{name}' at line {line}; found: {string.Join(", ", members.Select(m => m.Kind + " " + m.Name + "@" + m.Line))}");
                Assert.AreEqual(kind, d.Kind, name);
            }
            Is("speed", "field", 3); Is("jump", "field", 3); Is("Max", "field", 4);
            Is("Died", "event", 5); Is("Hit", "event", 6);
            Is("Health", "property", 7); Is("Alive", "property", 8); Is("this", "indexer", 9);
            Is("Player", "constructor", 10); Is("Player", "finalizer", 11);
            Is("Move", "method", 12); Is("Move", "method", 13);
            Is("Get", "method", 14); Is("Pair", "method", 15); Is("Dispose", "method", 16);
            Is("operator +", "operator", 17); Is("map", "field", 18);
            Is("default", "field", 19); Is("ref", "field", 19); // a verbatim identifier is a name, never a keyword
            Is("async", "field", 19); // a contextual keyword is a name where it is not a modifier
            Is("buffer", "field", 20); Is("spare", "field", 20); // in a fixed buffer the size follows the name
            Assert.AreEqual(22, members.Count, "nothing else: " + string.Join(", ", members.Select(m => m.Kind + " " + m.Name)));
        }

        [Test]
        public void AMention_IsNotADeclaration()
        {
            var all = Scan(
                "class C",
                "{",
                "    // void Ghost1() { }",
                "    /* void Ghost2() { } */",
                "    string s = \"void Ghost3() { }\";",
                // Read as code, a lone brace in a string inside an interpolation hole closes the class early.
                "    string t = $\"{(flag ? \"}\" : \"\")} void Ghost4() {{ }}\";",
                "    string v = @\"void Ghost5() { \"\" }\";",
                "    char brace = '{';",
                "#if NEVER",
                "#endif",
                "    void Real(int Ghost6)",
                "    {",
                "        Ghost7();",
                "        void Local() { }",
                "        System.Action a = () => { Ghost8(); };",
                "    }",
                "    int After;",
                "}");
            CollectionAssert.AreEquivalent(new[] { "C", "s", "t", "v", "brace", "Real", "After" }, all.Select(d => d.Name).ToArray());
            Assert.AreEqual("C", One(all, "After").Container, "the braces in the strings did not shift the nesting");
        }

        [Test]
        public void LinesAndColumns_AreOneBased()
        {
            var d = One(Scan("class A", "{", "    void B() { }", "}"), "B");
            Assert.AreEqual((3, 10), (d.Line, d.Column));
        }
    }
}
