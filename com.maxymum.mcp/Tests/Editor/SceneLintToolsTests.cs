// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // Probe with a serialized object reference so tests can manufacture the
    // "Missing (destroyed reference)" state the dangling-reference lint detects.
    public class SceneLintProbe : MonoBehaviour
    {
        public GameObject target;
    }

    // The lint walks every loaded scene, so each assertion filters to issues under _root.
    [TestFixture]
    public class SceneLintToolsTests : ToolTestBase
    {
        Material _material;
        Texture2D _texture;

        [TearDown]
        public override void TearDown()
        {
            if (_material != null) { Object.DestroyImmediate(_material); _material = null; }
            if (_texture != null) { Object.DestroyImmediate(_texture); _texture = null; }
            base.TearDown();
        }

        JObject RunLint(int maxIssues = 1000, int topTextures = 0)
            => ParseJson(SceneLintTools.Lint(maxIssues, topTextures));

        JArray IssuesUnderRoot(JObject info)
        {
            var mine = new JArray();
            foreach (var issue in (JArray)info["issues"])
            {
                var path = issue["path"]?.Value<string>();
                if (path != null && path.Contains(_root.name)) mine.Add(issue);
            }
            return mine;
        }

        static bool HasIssue(JArray issues, string kind, string path = null)
        {
            foreach (var issue in issues)
            {
                if (issue["kind"]?.Value<string>() != kind) continue;
                if (path != null && issue["path"]?.Value<string>() != path) continue;
                return true;
            }
            return false;
        }

        // DanglingReference

        [Test]
        public void Lint_DestroyedSerializedReference_FlagsDanglingReference()
        {
            var holder = Spawn("Holder", _root.transform);
            var probe = holder.AddComponent<SceneLintProbe>();
            var other = Spawn("Other", _root.transform);
            using (var serialized = new SerializedObject(probe))
            {
                serialized.FindProperty("target").objectReferenceValue = other;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            Object.DestroyImmediate(other);

            var mine = IssuesUnderRoot(RunLint());

            Assert.IsTrue(HasIssue(mine, "DanglingReference", PathOf(holder)),
                "expected a DanglingReference issue at the holder's path. issues: " + mine);
        }

        [Test]
        public void Lint_NeverAssignedReference_NotFlaggedAsDangling()
        {
            var holder = Spawn("CleanHolder", _root.transform);
            holder.AddComponent<SceneLintProbe>();

            var mine = IssuesUnderRoot(RunLint());

            Assert.IsFalse(HasIssue(mine, "DanglingReference", PathOf(holder)),
                "a legitimately-unassigned field must not be flagged. issues: " + mine);
        }

        // DuplicateSiblingName

        [Test]
        public void Lint_TwoSiblingsSameName_FlagsDuplicateSiblingName()
        {
            var parent = Spawn("Parent", _root.transform);
            Spawn("Twin", parent.transform);
            Spawn("Twin", parent.transform);

            var mine = IssuesUnderRoot(RunLint());

            var found = false;
            foreach (var issue in mine)
            {
                if (issue["kind"]?.Value<string>() == "DuplicateSiblingName" &&
                    issue["message"].Value<string>().Contains("Twin")) { found = true; break; }
            }
            Assert.IsTrue(found, "expected a DuplicateSiblingName issue mentioning 'Twin'. issues: " + mine);
        }

        // RigidbodyWithoutCollider

        [Test]
        public void Lint_RigidbodyWithoutCollider_FlagsOnlyTheBareBody()
        {
            var bare = Spawn("BareBody", _root.transform);
            bare.AddComponent<Rigidbody>();

            var covered = Spawn("CoveredBody", _root.transform);
            covered.AddComponent<Rigidbody>();
            var child = Spawn("ChildCollider", covered.transform);
            child.AddComponent<BoxCollider>();

            var mine = IssuesUnderRoot(RunLint());

            Assert.IsTrue(HasIssue(mine, "RigidbodyWithoutCollider", PathOf(bare)),
                "collider-less Rigidbody must be flagged. issues: " + mine);
            Assert.IsFalse(HasIssue(mine, "RigidbodyWithoutCollider", PathOf(covered)),
                "a Rigidbody with a collider on a child must NOT be flagged. issues: " + mine);
        }

        // AudioListenerCount

        [Test]
        public void Lint_TwoEnabledAudioListeners_FlagsAudioListenerCount()
        {
            // The scene may already hold a listener, so two of our own push the count past one either way.
            Spawn("ListenerA", _root.transform).AddComponent<AudioListener>();
            Spawn("ListenerB", _root.transform).AddComponent<AudioListener>();

            var info = RunLint();

            var found = false;
            foreach (var issue in (JArray)info["issues"])
            {
                // Only the message for more than one listener uses the plural.
                if (issue["kind"]?.Value<string>() == "AudioListenerCount" &&
                    issue["message"].Value<string>().Contains("AudioListeners")) { found = true; break; }
            }
            Assert.IsTrue(found, "expected an AudioListenerCount issue for >1 listeners");
        }

        // maxIssues cap

        [Test]
        public void Lint_MaxIssues_CapsAndReportsTruncated()
        {
            var parent = Spawn("CapParent", _root.transform);
            for (var i = 0; i < 120; i++)
            {
                Spawn("Dup" + i, parent.transform);
                Spawn("Dup" + i, parent.transform);
            }

            var info = RunLint(maxIssues: 10);

            Assert.AreEqual(10, info["issueCount"].Value<int>());
            Assert.AreEqual(10, ((JArray)info["issues"]).Count);
            Assert.IsTrue(info["truncated"].Value<bool>());
        }

        // topTexturesByMemory

        [Test]
        public void Lint_TextureOnSceneRenderer_AppearsInTopTextures()
        {
            var shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("Unlit/Texture");
            if (shader == null) Assert.Ignore("no texture-capable shader found in this environment");

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            _texture = new Texture2D(16, 16) { name = "__LintTopTexture__" };
            _material = new Material(shader) { mainTexture = _texture };
            cube.GetComponent<MeshRenderer>().sharedMaterial = _material;

            var info = RunLint(topTextures: 50);

            var top = info["topTexturesByMemory"] as JArray;
            Assert.IsNotNull(top, "topTexturesByMemory must be present when topTextures > 0");
            var found = false;
            foreach (var entry in top)
                if (entry["name"]?.Value<string>() == _texture.name) { found = true; break; }
            Assert.IsTrue(found, "expected '" + _texture.name + "' in topTexturesByMemory: " + top);
        }
    }
}
