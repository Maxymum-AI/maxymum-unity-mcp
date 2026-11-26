// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Finds the line where each type and member is declared in C# source, for <c>script_find_symbol</c>.
    /// A lexer drops comments, preprocessor lines and literals, including interpolation holes with braces of their own.
    /// A parser reads only namespace and type level declarations and skips bodies whole.
    /// Names follow reflection, such as <c>Ns.Outer`1+Inner</c>, to match <see cref="Type.FullName"/>.
    /// </summary>
    internal static class CSharpDeclarations
    {
        internal sealed class Declaration
        {
            public string Kind;
            public string Name;
            /// <summary>Reflection full name of the declaring type, empty at namespace level.</summary>
            public string Container;
            /// <summary>Reflection full name of a type. Null for a member.</summary>
            public string FullName;
            public int Line, Column;
        }

        internal static List<Declaration> Scan(string source)
        {
            source = source ?? "";
            var parser = new Parser(Tokenize(source), LineStarts(source));
            parser.Run();
            return parser.Result;
        }

        // Lexer

        struct Token
        {
            public string Text;
            public int Pos;
            public bool Ident;
        }

        /// <summary>A literal of any kind becomes this one token, so a declaration around it keeps its shape.</summary>
        const string LiteralToken = "\"\"";

        static List<Token> Tokenize(string s)
        {
            var tokens = new List<Token>();
            int i = 0, n = s.Length;
            var lineStart = true;
            while (i < n)
            {
                var c = s[i];
                if (c == '\n') { lineStart = true; i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (lineStart && c == '#')
                {
                    while (i < n && s[i] != '\n') i++;
                    continue;
                }
                lineStart = false;
                if (c == '/' && i + 1 < n && s[i + 1] == '/')
                {
                    while (i < n && s[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(s[i] == '*' && s[i + 1] == '/')) i++;
                    i = Math.Min(n, i + 2);
                    continue;
                }
                var end = SkipLiteral(s, i);
                if (end > i)
                {
                    tokens.Add(new Token { Text = LiteralToken, Pos = i });
                    i = end;
                    continue;
                }
                if (IsIdentStart(c) || (c == '@' && i + 1 < n && IsIdentStart(s[i + 1])))
                {
                    // A verbatim identifier keeps its @ so it never matches a keyword. Name() drops it to match reflection.
                    var start = i;
                    i = c == '@' ? i + 1 : i;
                    while (i < n && IsIdentPart(s[i])) i++;
                    tokens.Add(new Token { Text = s.Substring(start, i - start), Pos = start, Ident = true });
                    continue;
                }
                if (char.IsDigit(c))
                {
                    var start = i;
                    while (i < n && (char.IsLetterOrDigit(s[i]) || s[i] == '.' || s[i] == '_')) i++;
                    tokens.Add(new Token { Text = "0", Pos = start });
                    continue;
                }
                if (c == '=' && i + 1 < n && s[i + 1] == '>')
                {
                    tokens.Add(new Token { Text = "=>", Pos = i });
                    i += 2;
                    continue;
                }
                tokens.Add(new Token { Text = c.ToString(), Pos = i });
                i++;
            }
            return tokens;
        }

        static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
        static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';

        /// <summary>Skip a string or char literal starting at <paramref name="i"/>.</summary>
        static int SkipLiteral(string s, int i)
        {
            int n = s.Length, j = i;
            bool interpolated = false, verbatim = false;
            while (j < n && j - i < 2 && (s[j] == '$' || s[j] == '@'))
            {
                if (s[j] == '$') interpolated = true; else verbatim = true;
                j++;
            }
            if (j < n && s[j] == '"') return SkipString(s, j + 1, interpolated, verbatim);
            if (j > i) return i;
            if (s[i] == '\'')
            {
                j = i + 1;
                while (j < n && s[j] != '\'' && s[j] != '\n') j += s[j] == '\\' ? 2 : 1;
                return Math.Min(n, j + 1);
            }
            return i;
        }

        static int SkipString(string s, int j, bool interpolated, bool verbatim)
        {
            var n = s.Length;
            while (j < n)
            {
                var c = s[j];
                if (verbatim)
                {
                    if (c == '"')
                    {
                        if (j + 1 < n && s[j + 1] == '"') { j += 2; continue; }
                        return j + 1;
                    }
                }
                else
                {
                    if (c == '\\') { j += 2; continue; }
                    if (c == '"') return j + 1;
                    if (c == '\n') return j;
                }
                if (interpolated && (c == '{' || c == '}') && j + 1 < n && s[j + 1] == c) { j += 2; continue; }
                if (interpolated && c == '{') { j = SkipHole(s, j + 1); continue; }
                j++;
            }
            return n;
        }

        /// <summary>Skip an interpolation hole to its closing brace, skipping literals inside it whole.</summary>
        static int SkipHole(string s, int j)
        {
            int n = s.Length, depth = 0;
            while (j < n)
            {
                var end = SkipLiteral(s, j);
                if (end > j) { j = end; continue; }
                var c = s[j];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']') depth--;
                else if (c == '}')
                {
                    if (depth == 0) return j + 1;
                    depth--;
                }
                j++;
            }
            return n;
        }

        static List<int> LineStarts(string s)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < s.Length; i++)
                if (s[i] == '\n') starts.Add(i + 1);
            return starts;
        }

        // Parser

        enum ScopeKind { Namespace, Type, Enum, Block }

        sealed class Scope
        {
            public ScopeKind Kind;
            public string Name, FullName;
        }

        sealed class Parser
        {
            readonly List<Token> _t;
            readonly List<int> _lineStarts;
            readonly Stack<Scope> _scopes = new Stack<Scope>();
            string _fileNamespace = "";
            public readonly List<Declaration> Result = new List<Declaration>();

            public Parser(List<Token> tokens, List<int> lineStarts)
            {
                _t = tokens;
                _lineStarts = lineStarts;
            }

            int N => _t.Count;
            string Text(int i) => i >= 0 && i < _t.Count ? _t[i].Text : "";
            string Name(int i) => Text(i).TrimStart('@');
            bool Is(int i, string text) => Text(i) == text;
            Scope Top => _scopes.Count > 0 ? _scopes.Peek() : null;

            public void Run()
            {
                var t = 0;
                while (t < N)
                {
                    var top = Top;
                    if (top != null && top.Kind == ScopeKind.Block)
                    {
                        if (Is(t, "{")) Push(ScopeKind.Block, null, null);
                        else if (Is(t, "}")) _scopes.Pop();
                        t++;
                        continue;
                    }
                    if (Is(t, "}"))
                    {
                        if (_scopes.Count > 0) _scopes.Pop();
                        t++;
                        continue;
                    }
                    if (Is(t, ";")) { t++; continue; }
                    var next = top != null && top.Kind == ScopeKind.Enum ? EnumMember(t, top) : Member(t, top);
                    t = Math.Max(next, t + 1);
                }
            }

            void Push(ScopeKind kind, string name, string fullName) =>
                _scopes.Push(new Scope { Kind = kind, Name = name, FullName = fullName });

            void Emit(string kind, int tokenIndex, string name, string container, string fullName = null)
            {
                var pos = _t[tokenIndex].Pos;
                var line = _lineStarts.BinarySearch(pos);
                if (line < 0) line = ~line - 1;
                Result.Add(new Declaration
                {
                    Kind = kind, Name = name, Container = container ?? "", FullName = fullName,
                    Line = line + 1, Column = pos - _lineStarts[line] + 1,
                });
            }

            string NamespacePrefix()
            {
                var parts = new List<string>();
                foreach (var scope in _scopes)
                    if (scope.Kind == ScopeKind.Namespace) parts.Insert(0, scope.Name);
                if (_fileNamespace.Length > 0) parts.Insert(0, _fileNamespace);
                return string.Join(".", parts);
            }

            string TypeFullName(Scope top, string name)
            {
                if (top != null && (top.Kind == ScopeKind.Type || top.Kind == ScopeKind.Enum)) return top.FullName + "+" + name;
                var ns = NamespacePrefix();
                return ns.Length == 0 ? name : ns + "." + name;
            }

            static string ContainerOf(Scope top) =>
                top != null && (top.Kind == ScopeKind.Type || top.Kind == ScopeKind.Enum) ? top.FullName : "";

            /// <summary>Skip past the bracket that closes the one at <paramref name="i"/>.</summary>
            int SkipBalanced(int i)
            {
                var open = Text(i);
                var close = open == "(" ? ")" : open == "[" ? "]" : "}";
                var depth = 0;
                for (; i < N; i++)
                {
                    if (Is(i, open)) depth++;
                    else if (Is(i, close) && --depth == 0) return i + 1;
                }
                return N;
            }

            /// <summary>Skip a generic argument list starting at <paramref name="i"/>, telling it apart from a less than sign in an expression.</summary>
            int SkipGenericArguments(int i)
            {
                if (!Is(i, "<") || i == 0 || !_t[i - 1].Ident) return -1;
                var depth = 0;
                for (var j = i; j < N && j < i + 400; j++)
                {
                    var x = Text(j);
                    if (x == "<") depth++;
                    else if (x == ">") { if (--depth == 0) return j + 1; }
                    else if (!(_t[j].Ident || x == "." || x == "," || x == "[" || x == "]" || x == "?" || x == "*" || x == "(" || x == ")" || x == ":")) return -1;
                }
                return -1;
            }

            /// <summary>Skip past the ";" that ends a declaration, stopping before a "}" that closes the scope.</summary>
            int SkipToSemicolon(int i)
            {
                for (; i < N; i++)
                {
                    var x = Text(i);
                    if (x == ";") return i + 1;
                    if (x == "(" || x == "[" || x == "{") { i = SkipBalanced(i) - 1; continue; }
                    if (x == "}") return i;
                }
                return N;
            }

            static bool IsReserved(string x)
            {
                switch (x)
                {
                    case "abstract": case "as": case "base": case "bool": case "break": case "byte": case "case":
                    case "catch": case "char": case "checked": case "class": case "const": case "continue":
                    case "decimal": case "default": case "delegate": case "do": case "double": case "else":
                    case "enum": case "event": case "explicit": case "extern": case "false": case "finally":
                    case "fixed": case "float": case "for": case "foreach": case "goto": case "if": case "implicit":
                    case "in": case "int": case "interface": case "internal": case "is": case "lock": case "long":
                    case "namespace": case "new": case "null": case "object": case "operator": case "out":
                    case "override": case "params": case "private": case "protected": case "public": case "readonly":
                    case "ref": case "return": case "sbyte": case "sealed": case "short": case "sizeof":
                    case "stackalloc": case "static": case "string": case "struct": case "switch": case "this":
                    case "throw": case "true": case "try": case "typeof": case "uint": case "ulong": case "unchecked":
                    case "unsafe": case "ushort": case "using": case "virtual": case "void": case "volatile":
                    case "while":
                        return true;
                    // Contextual keywords such as async are left out, since they are legal names.
                }
                return false;
            }

            bool IsTypeKeyword(int i)
            {
                switch (Text(i))
                {
                    case "class": case "struct": case "interface": case "enum":
                        return i + 1 < N && _t[i + 1].Ident && !IsReserved(Text(i + 1));
                    case "record":
                        return i + 1 < N && ((_t[i + 1].Ident && !IsReserved(Text(i + 1))) || Is(i + 1, "struct") || Is(i + 1, "class"));
                }
                return false;
            }

            /// <summary>Find the token that names what the "(" at <paramref name="paren"/> belongs to.</summary>
            int NameBefore(int paren, int headerStart)
            {
                var m = paren - 1;
                if (Is(m, ">"))
                {
                    var depth = 0;
                    for (; m >= headerStart; m--)
                    {
                        if (Is(m, ">")) depth++;
                        else if (Is(m, "<") && --depth == 0) { m--; break; }
                    }
                }
                return m >= headerStart && _t[m].Ident && !IsReserved(Text(m)) ? m : -1;
            }

            int Member(int t, Scope top)
            {
                while (Is(t, "[")) t = SkipBalanced(t);
                var headerStart = t;
                var atTypeLevel = top != null && top.Kind == ScopeKind.Type;

                for (var j = t; j < N; j++)
                {
                    var x = Text(j);
                    if (x == "namespace" && !atTypeLevel) return Namespace(j);
                    if (IsTypeKeyword(j)) return TypeDeclaration(j, top);
                    if (x == "delegate") return Delegate(j, top);
                    if (x == "}") return j;
                    if (!atTypeLevel)
                    {
                        if (x == ";") return j + 1;
                        if (x == "{") { Push(ScopeKind.Block, null, null); return j + 1; }
                        continue;
                    }
                    if (x == "<")
                    {
                        var after = SkipGenericArguments(j);
                        if (after > 0) j = after - 1;
                        continue;
                    }
                    if (x == "[") { j = SkipBalanced(j) - 1; continue; }
                    if (x == "event") return Event(j, headerStart, top);
                    if (x == "operator") return Operator(j, top);
                    if (x == "this" && Is(j + 1, "[")) return Indexer(j, top);
                    if (x == "(")
                    {
                        var name = NameBefore(j, headerStart);
                        if (name >= 0) return Method(name, j, top);
                        j = SkipBalanced(j) - 1; // a tuple type
                        continue;
                    }
                    if (x == "{")
                    {
                        if (j > headerStart && _t[j - 1].Ident) Emit("property", j - 1, Name(j - 1), top.FullName);
                        Push(ScopeKind.Block, null, null);
                        return j + 1;
                    }
                    if (x == "=>")
                    {
                        if (j > headerStart && _t[j - 1].Ident) Emit("property", j - 1, Name(j - 1), top.FullName);
                        return SkipToSemicolon(j + 1);
                    }
                    if (x == "=" || x == "," || x == ";") return Fields(headerStart, "field", top);
                }
                return N;
            }

            int Namespace(int j)
            {
                var parts = new List<string>();
                for (j++; j < N; j++)
                {
                    if (_t[j].Ident) parts.Add(Name(j));
                    else if (Is(j, "{")) { Push(ScopeKind.Namespace, string.Join(".", parts), null); return j + 1; }
                    else if (Is(j, ";")) { _fileNamespace = string.Join(".", parts); return j + 1; }
                    else if (!Is(j, ".")) return j;
                }
                return N;
            }

            int TypeDeclaration(int j, Scope top)
            {
                var kind = Text(j);
                if (kind == "record" && (Is(j + 1, "struct") || Is(j + 1, "class"))) j++;
                var nameIndex = j + 1;
                var name = Name(nameIndex);
                var arity = 0;
                var k = nameIndex + 1;
                if (Is(k, "<"))
                {
                    arity = 1;
                    var depth = 0;
                    for (; k < N; k++)
                    {
                        if (Is(k, "<")) depth++;
                        else if (Is(k, ">") && --depth == 0) { k++; break; }
                        else if (Is(k, ",") && depth == 1) arity++;
                    }
                }
                var fullName = TypeFullName(top, arity > 0 ? name + "`" + arity : name);
                Emit(kind, nameIndex, name, ContainerOf(top), fullName);

                for (; k < N; k++)
                {
                    var x = Text(k);
                    if (x == "(" || x == "[") { k = SkipBalanced(k) - 1; continue; }
                    if (x == ";") return k + 1;
                    if (x == "}") return k;
                    if (x == "{")
                    {
                        Push(kind == "enum" ? ScopeKind.Enum : ScopeKind.Type, name, fullName);
                        return k + 1;
                    }
                }
                return N;
            }

            int Delegate(int j, Scope top)
            {
                for (var k = j + 1; k < N; k++)
                {
                    if (Is(k, "<")) { var after = SkipGenericArguments(k); if (after > 0) k = after - 1; continue; }
                    if (!Is(k, "(")) { if (Is(k, ";") || Is(k, "{") || Is(k, "}")) return k; continue; }
                    var nameIndex = NameBefore(k, j + 1);
                    if (nameIndex < 0) return SkipToSemicolon(k);
                    var arity = 0;
                    if (Is(nameIndex + 1, "<"))
                    {
                        arity = 1;
                        for (var m = nameIndex + 1; m < k; m++) if (Is(m, ",")) arity++;
                    }
                    var name = Name(nameIndex);
                    Emit("delegate", nameIndex, name, ContainerOf(top), TypeFullName(top, arity > 0 ? name + "`" + arity : name));
                    return SkipToSemicolon(k);
                }
                return N;
            }

            int Method(int nameIndex, int paren, Scope top)
            {
                var name = Name(nameIndex);
                var kind = name == top.Name ? (Is(nameIndex - 1, "~") ? "finalizer" : "constructor") : "method";
                Emit(kind, nameIndex, name, top.FullName);
                return Body(SkipBalanced(paren));
            }

            /// <summary>Skip the body after a parameter list, whether a block, an expression body or a ";".</summary>
            int Body(int k)
            {
                for (; k < N; k++)
                {
                    var x = Text(k);
                    if (x == "{") { Push(ScopeKind.Block, null, null); return k + 1; }
                    if (x == ";") return k + 1;
                    if (x == "=>") return SkipToSemicolon(k + 1);
                    if (x == "(" || x == "[") { k = SkipBalanced(k) - 1; continue; }
                    if (x == "}") return k;
                }
                return N;
            }

            int Indexer(int j, Scope top)
            {
                Emit("indexer", j, "this", top.FullName);
                return Body(SkipBalanced(j + 1));
            }

            int Operator(int j, Scope top)
            {
                var k = j + 1;
                var name = "";
                for (; k < N && !Is(k, "("); k++) name += Text(k);
                Emit("operator", j, "operator " + name, top.FullName);
                return k < N ? Body(SkipBalanced(k)) : N;
            }

            int Event(int j, int headerStart, Scope top)
            {
                for (var k = j + 1; k < N; k++)
                {
                    if (Is(k, "<")) { var after = SkipGenericArguments(k); if (after > 0) k = after - 1; continue; }
                    if (Is(k, "{"))
                    {
                        if (_t[k - 1].Ident) Emit("event", k - 1, Name(k - 1), top.FullName);
                        Push(ScopeKind.Block, null, null);
                        return k + 1;
                    }
                    if (Is(k, ";") || Is(k, "=") || Is(k, ",")) return Fields(headerStart, "event", top);
                    if (Is(k, "}")) return k;
                }
                return N;
            }

            /// <summary>Emit the name before each "=", "," and ";" in <c>int a = 1, b, c;</c>, skipping each initializer whole.</summary>
            int Fields(int headerStart, string kind, Scope top)
            {
                bool inInitializer = false, fixedBuffer = false;
                for (var k = headerStart; k < N; k++)
                {
                    var x = Text(k);
                    if (x == "<") { var after = SkipGenericArguments(k); if (after > 0) k = after - 1; continue; }
                    if (inInitializer)
                    {
                        if (x == "(" || x == "[" || x == "{") { k = SkipBalanced(k) - 1; continue; }
                        if (x == ",") inInitializer = false;
                        else if (x == ";") return k + 1;
                        else if (x == "}") return k;
                        continue;
                    }
                    if (x == "fixed") fixedBuffer = true;
                    if (x == "(" || x == "[")
                    {
                        // The size of a fixed buffer follows its name, as in fixed byte data[16].
                        if (x == "[" && fixedBuffer && k > headerStart && _t[k - 1].Ident) Emit(kind, k - 1, Name(k - 1), top.FullName);
                        k = SkipBalanced(k) - 1;
                        continue;
                    }
                    if (x == "}") return k;
                    if (x == "=" || x == "," || x == ";")
                    {
                        if (k > headerStart && _t[k - 1].Ident && !IsReserved(Text(k - 1))) Emit(kind, k - 1, Name(k - 1), top.FullName);
                        if (x == "=") inInitializer = true;
                        if (x == ";") return k + 1;
                    }
                }
                return N;
            }

            int EnumMember(int t, Scope top)
            {
                while (Is(t, "[")) t = SkipBalanced(t);
                if (t >= N || Is(t, "}")) return t;
                if (_t[t].Ident) Emit("enumMember", t, Name(t), top.FullName);
                for (var k = t + 1; k < N; k++)
                {
                    var x = Text(k);
                    if (x == "(" || x == "[" || x == "{") { k = SkipBalanced(k) - 1; continue; }
                    if (x == ",") return k + 1;
                    if (x == "}") return k;
                }
                return N;
            }
        }
    }
}
