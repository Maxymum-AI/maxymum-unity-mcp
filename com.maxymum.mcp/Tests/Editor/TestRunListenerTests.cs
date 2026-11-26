// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

#if MAXYMUM_HAS_TEST_FRAMEWORK
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using UnityEditor.TestTools.TestRunner.Api;
// NUnit.Framework.Interfaces has types of the same names, so these aliases pick the TestRunner.Api ones.
using RunState = UnityEditor.TestTools.TestRunner.Api.RunState;
using TestStatus = UnityEditor.TestTools.TestRunner.Api.TestStatus;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Drives TestRunListener.Callbacks with stub adaptors, since TestRunnerApi cannot start a run inside a running one.</summary>
    [TestFixture]
    public class TestRunListenerTests
    {
        string _tempPath;

        [SetUp]
        public void SetUp()
        {
            _tempPath = Path.Combine(Path.GetTempPath(), "maxymum-mcp-listener-" + Guid.NewGuid().ToString("N") + ".json");
            TestRunResultStore.OverridePathForTesting(_tempPath);
        }

        [TearDown]
        public void TearDown()
        {
            TestRunResultStore.ClearForTesting();
            if (File.Exists(_tempPath)) File.Delete(_tempPath);
        }

        [Test]
        public void TestFinished_LeafResultsOnly_SuitesIgnored()
        {
            var callbacks = new TestRunListener.Callbacks();
            callbacks.RunStarted(new StubTest { TestMode = TestMode.EditMode });

            callbacks.TestFinished(Result(Leaf("A"), TestStatus.Passed));
            callbacks.TestFinished(Result(Suite("Fixture"), TestStatus.Passed)); // must be ignored
            callbacks.TestFinished(Result(Leaf("B"), TestStatus.Failed, "assert blew up", "at Fixture.B()"));

            var snap = TestRunResultStore.Read();
            Assert.AreEqual(2, snap.total, "suite results must not be counted");
            Assert.AreEqual(1, snap.passed);
            Assert.AreEqual(1, snap.failed);
            Assert.AreEqual("assert blew up", snap.failures[0].message);
            Assert.AreEqual("at Fixture.B()", snap.failures[0].stackTrace);
        }

        [Test]
        public void RunFinished_WalksTreeForFailures_AndSetsAuthoritativeTotals()
        {
            var callbacks = new TestRunListener.Callbacks();
            callbacks.RunStarted(new StubTest { TestMode = TestMode.PlayMode });

            // A root suite holding a passing leaf and a child suite with a failing leaf.
            var root = Result(Suite("root"), TestStatus.Failed);
            root.SetChildren(
                Result(Leaf("ok"), TestStatus.Passed),
                ChildSuite(Result(Leaf("broken"), TestStatus.Failed, "nope", "stack")));
            root.PassCount = 1;
            root.FailCount = 1;
            root.SkipCount = 0;
            root.InconclusiveCount = 0;
            root.Duration = 4.2;

            callbacks.RunFinished(root);

            var snap = TestRunResultStore.Read();
            Assert.AreEqual("finished", snap.status);
            Assert.AreEqual(2, snap.total);
            Assert.AreEqual(1, snap.failed);
            Assert.AreEqual(4.2, snap.durationSeconds, 0.001);
            Assert.AreEqual(1, snap.failures.Count);
            Assert.AreEqual("Fixture.broken", snap.failures[0].fullName);
        }

        // Stub helpers

        static StubTest Leaf(string name) => new StubTest { Name = name, FullName = "Fixture." + name, HasChildren = false };
        static StubTest Suite(string name) => new StubTest { Name = name, FullName = name, HasChildren = true, IsSuite = true };

        static StubResult Result(StubTest test, TestStatus status, string message = null, string stack = null) =>
            new StubResult
            {
                Test = test,
                Name = test.Name,
                FullName = test.FullName,
                TestStatus = status,
                Message = message,
                StackTrace = stack,
                Duration = 0.05,
            };

        static StubResult ChildSuite(params StubResult[] children)
        {
            var suite = Result(Suite("child"), TestStatus.Failed);
            suite.SetChildren(children);
            return suite;
        }

        sealed class StubTest : ITestAdaptor
        {
            public string Id { get; set; } = Guid.NewGuid().ToString("N");
            public string Name { get; set; }
            public string FullName { get; set; }
            public int TestCaseCount { get; set; }
            public bool HasChildren { get; set; }
            public bool IsSuite { get; set; }
            public IEnumerable<ITestAdaptor> Children { get; set; } = Enumerable.Empty<ITestAdaptor>();
            public ITestAdaptor Parent { get; set; }
            public int TestCaseTimeout { get; set; }
            public ITypeInfo TypeInfo { get; set; }
            public IMethodInfo Method { get; set; }
            public string[] Categories { get; set; } = Array.Empty<string>();
            public bool IsTestAssembly { get; set; }
            public RunState RunState { get; set; } = RunState.Runnable;
            public string Description { get; set; }
            public string SkipReason { get; set; }
            public string ParentId { get; set; }
            public string ParentFullName { get; set; }
            public string UniqueName { get; set; }
            public string ParentUniqueName { get; set; }
            public int ChildIndex { get; set; }
            public TestMode TestMode { get; set; } = TestMode.EditMode;
            public object[] Arguments { get; set; } = Array.Empty<object>();
        }

        sealed class StubResult : ITestResultAdaptor
        {
            readonly List<ITestResultAdaptor> _children = new List<ITestResultAdaptor>();

            public ITestAdaptor Test { get; set; }
            public string Name { get; set; }
            public string FullName { get; set; }
            public string ResultState { get; set; }
            public TestStatus TestStatus { get; set; }
            public double Duration { get; set; }
            public DateTime StartTime { get; set; }
            public DateTime EndTime { get; set; }
            public string Message { get; set; }
            public string StackTrace { get; set; }
            public int AssertCount { get; set; }
            public int FailCount { get; set; }
            public int PassCount { get; set; }
            public int SkipCount { get; set; }
            public int InconclusiveCount { get; set; }
            public bool HasChildren => _children.Count > 0;
            public IEnumerable<ITestResultAdaptor> Children => _children;
            public string Output { get; set; }
            public TNode ToXml() => null;

            public void SetChildren(params ITestResultAdaptor[] children)
            {
                _children.Clear();
                _children.AddRange(children);
            }
        }
    }
}
#endif
