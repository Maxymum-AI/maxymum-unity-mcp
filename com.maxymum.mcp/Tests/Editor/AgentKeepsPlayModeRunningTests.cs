// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests that an agent driving play mode keeps the game running while the editor is unfocused. Fakes cover the rules here, and <see cref="AgentKeepsPlayModeRunningInPlayModeTests"/> covers a real play session.</summary>
    [TestFixture]
    public class AgentKeepsPlayModeRunningTests
    {
        private bool _playing;
        private bool _runInBackground;
        private DateTime _now;
        private long _lastToolCall;
        private List<string> _logs;

        private Func<bool> _isPlaying, _get;
        private Action<bool> _set;
        private Func<DateTime> _utcNow;
        private Func<long> _read;
        private Action<long> _write;
        private Action<string> _log;

        [SetUp]
        public void SetUp()
        {
            (_isPlaying, _get, _set, _utcNow, _read, _write, _log) = (AgentKeepsPlayModeRunning.IsPlaying,
                AgentKeepsPlayModeRunning.GetRunInBackground, AgentKeepsPlayModeRunning.SetRunInBackground,
                AgentKeepsPlayModeRunning.UtcNow, AgentKeepsPlayModeRunning.ReadLastToolCall,
                AgentKeepsPlayModeRunning.WriteLastToolCall, AgentKeepsPlayModeRunning.Log);

            _playing = false;
            _runInBackground = false;
            _now = new DateTime(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc);
            _lastToolCall = 0;
            _logs = new List<string>();
            AgentKeepsPlayModeRunning.IsPlaying = () => _playing;
            AgentKeepsPlayModeRunning.GetRunInBackground = () => _runInBackground;
            AgentKeepsPlayModeRunning.SetRunInBackground = v => _runInBackground = v;
            AgentKeepsPlayModeRunning.UtcNow = () => _now;
            AgentKeepsPlayModeRunning.ReadLastToolCall = () => _lastToolCall;
            AgentKeepsPlayModeRunning.WriteLastToolCall = t => _lastToolCall = t;
            AgentKeepsPlayModeRunning.Log = _logs.Add;
            AgentKeepsPlayModeRunning.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            AgentKeepsPlayModeRunning.ResetForTests();
            (AgentKeepsPlayModeRunning.IsPlaying, AgentKeepsPlayModeRunning.GetRunInBackground,
                AgentKeepsPlayModeRunning.SetRunInBackground, AgentKeepsPlayModeRunning.UtcNow,
                AgentKeepsPlayModeRunning.ReadLastToolCall, AgentKeepsPlayModeRunning.WriteLastToolCall,
                AgentKeepsPlayModeRunning.Log) = (_isPlaying, _get, _set, _utcNow, _read, _write, _log);
        }

        [Test]
        public void AToolCallDuringPlayKeepsTheGameRunningAndItGoesBackOnExit()
        {
            _playing = true;
            AgentKeepsPlayModeRunning.NoteToolCall();

            Assert.IsTrue(_runInBackground, "an agent is driving play mode and the game still stops when unfocused");
            Assert.AreEqual(1, _logs.Count, "the user was not told why the game keeps running");

            AgentKeepsPlayModeRunning.NoteToolCall();
            Assert.AreEqual(1, _logs.Count, "announced on every call, not once per play session");

            AgentKeepsPlayModeRunning.Restore();   // ExitingPlayMode
            Assert.IsFalse(_runInBackground, "the project's own setting did not come back when play mode ended");
            Assert.IsFalse(AgentKeepsPlayModeRunning.IsEngaged);
        }

        [Test]
        public void AToolCallInEditModeChangesNothing()
        {
            AgentKeepsPlayModeRunning.NoteToolCall();
            Assert.IsFalse(_runInBackground);
            Assert.IsFalse(AgentKeepsPlayModeRunning.IsEngaged);
        }

        [Test]
        public void EnteringPlaySoonAfterAToolCallCountsAsTheAgentPressingPlay()
        {
            AgentKeepsPlayModeRunning.NoteToolCall();   // editor_play, in edit mode
            _now = _now.AddSeconds(5);
            _playing = true;
            AgentKeepsPlayModeRunning.OnEnteredPlayMode();

            Assert.IsTrue(_runInBackground, "the agent pressed Play and the game still stops when unfocused");
        }

        [Test]
        public void APersonPressingPlayWithNoAgentAroundChangesNothing()
        {
            AgentKeepsPlayModeRunning.NoteToolCall();
            _now = _now.AddMinutes(5);
            _playing = true;
            AgentKeepsPlayModeRunning.OnEnteredPlayMode();
            Assert.IsFalse(_runInBackground, "a tool call five minutes ago made a person's play session run in background");

            AgentKeepsPlayModeRunning.ResetForTests();
            _lastToolCall = 0;
            AgentKeepsPlayModeRunning.OnEnteredPlayMode();
            Assert.IsFalse(_runInBackground, "with no tool call at all, play mode was changed");
        }

        [Test]
        public void AProjectThatAlreadyRunsInBackgroundIsLeftAloneAndSaysNothing()
        {
            _runInBackground = true;
            _playing = true;
            AgentKeepsPlayModeRunning.NoteToolCall();
            AgentKeepsPlayModeRunning.Restore();

            Assert.IsTrue(_runInBackground, "the project's own runInBackground=true was switched off on exit");
            Assert.IsEmpty(_logs, "announced a change that did not happen");
        }

        /// <summary>Dispatch through the UnityToolRegistration handler that every transport uses.</summary>
        [Test]
        public async System.Threading.Tasks.Task EveryDispatchedToolCallIsNoted()
        {
            var handler = UnityToolRegistration.CreateHandler(typeof(EndToEndTestTools).GetMethod(nameof(EndToEndTestTools.Echo)));
            var call = handler(new Newtonsoft.Json.Linq.JObject { ["text"] = "x" }, System.Threading.CancellationToken.None);
            Maxymum.Mcp.Editor.Unity.Threading.MainThreadDispatcher.DrainQueue();
            await call;

            Assert.AreNotEqual(0, _lastToolCall, "a dispatched tool call never reached AgentKeepsPlayModeRunning");
        }
    }
}
