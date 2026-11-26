// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Tool behaviour that shows only in play mode.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class AnimationPlayModeTests
    {
        private GameObject _go;
        private AnimatorController _controller;

        [UnitySetUp]
        public IEnumerator EnterPlayMode()
        {
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            EditorApplication.isPaused = false;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (_go != null) Object.Destroy(_go);
            if (_controller != null) Object.DestroyImmediate(_controller);
            if (EditorApplication.isPlaying)
            {
                EditorApplication.isPaused = false;
                yield return new ExitPlayMode();
            }
        }

        [UnityTest]
        public IEnumerator PlayingAStateThatDoesNotExistIsRefused()
        {
            _controller = new AnimatorController();
            _controller.AddLayer("Base Layer");
            _controller.layers[0].stateMachine.AddState("Idle");
            _go = new GameObject("AnimationPlayModeTests Animator");
            var animator = _go.AddComponent<Animator>();
            animator.runtimeAnimatorController = _controller;
            yield return null;

            var missing = ToolTestBase.Normalize(AnimationTools.PlayClip(animator, "NoSuchState"));
            Assert.IsTrue(missing.IsError, "a state that does not exist was reported as playing: " + missing.Content[0].Text);

            var real = ToolTestBase.Normalize(AnimationTools.PlayClip(animator, "Idle"));
            Assert.IsFalse(real.IsError, real.Content[0].Text);
        }
    }
}
