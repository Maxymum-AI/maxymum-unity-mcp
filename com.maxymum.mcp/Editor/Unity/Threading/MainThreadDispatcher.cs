// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Threading
{
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static partial class MainThreadDispatcher
    {
        private static readonly ConcurrentQueue<Action> s_queue = new ConcurrentQueue<Action>();

        static MainThreadDispatcher()
        {
            EditorApplication.update -= DrainQueue;
            EditorApplication.update += DrainQueue;

            // Core has no Unity reference, so the editor hands HttpTransport its stall check.
            Maxymum.Mcp.Core.Server.HttpTransport.StallDescriber = MainThreadLiveness.DescribeIfStalled;
        }

        /// <summary>Run a function on the main thread and await its result.</summary>
        /// <remarks>Continuations run asynchronously, so a pool thread awaiter serializes the result off the main thread and outside MaxActionsPerFrame. After awaiting on a pool thread, touch no Unity API.</remarks>
        public static Task<T> InvokeAsync<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_queue.Enqueue(() =>
            {
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            return tcs.Task;
        }

        /// <inheritdoc cref="InvokeAsync{T}(Func{T})"/>
        public static Task InvokeAsync(Action action)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_queue.Enqueue(() =>
            {
                try
                {
                    action();
                    tcs.SetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            return tcs.Task;
        }

        private sealed class DispatchState { public int Value; }

        /// <summary>Run a function on the main thread unless the token fires while it still waits, and report a stalled main thread to whileStalled.</summary>
        /// <remarks>A queued call has no cutoff, because a long import is legitimate. An abandoned call never runs, and a started call is never abandoned.</remarks>
        internal static Task<T> InvokeUnlessCancelledAsync<T>(Func<T> func, System.Threading.CancellationToken cancellationToken,
            Action<TimeSpan> whileStalled = null, TimeSpan? reportEvery = null,
            Func<TimeSpan> sinceLastTick = null, int pollMs = 500)
        {
            sinceLastTick ??= () => MainThreadLiveness.SinceLastTick;
            var every = reportEvery ?? TimeSpan.FromSeconds(15);
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = new DispatchState();

            s_queue.Enqueue(() =>
            {
                if (System.Threading.Interlocked.CompareExchange(ref state.Value, 1, 0) != 0) return;
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            if (cancellationToken.CanBeCanceled)
            {
                var registration = cancellationToken.Register(() =>
                {
                    if (System.Threading.Interlocked.CompareExchange(ref state.Value, 2, 0) == 0)
                        tcs.TrySetCanceled(cancellationToken);
                });
                tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            }

            if (whileStalled != null) _ = ReportWhileStalledAsync();
            return tcs.Task;

            async Task ReportWhileStalledAsync()
            {
                var lastReport = DateTime.MinValue;
                while (!tcs.Task.IsCompleted && System.Threading.Volatile.Read(ref state.Value) == 0)
                {
                    await Task.Delay(pollMs).ConfigureAwait(false);
                    var since = sinceLastTick();
                    if (since < MainThreadLiveness.StallThreshold) continue;
                    if (DateTime.UtcNow - lastReport < every) continue;
                    if (tcs.Task.IsCompleted || System.Threading.Volatile.Read(ref state.Value) != 0) return;
                    lastReport = DateTime.UtcNow;
                    try { whileStalled(since); }
                    catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
                }
            }
        }

        /// <summary>Cap on queued actions run in one editor tick, so a burst of dispatches cannot stall a frame.</summary>
        internal const int MaxActionsPerFrame = 50;

        // Internal so tests can drain the queue without waiting for a tick.
        internal static void DrainQueue()
        {
            // Beat before the loop. An empty queue is the normal state, and the main thread still ran.
            MainThreadLiveness.NoteTick();

            int processed = 0;
            while (processed < MaxActionsPerFrame && s_queue.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogException(ex);
                }
                processed++;
            }
        }
    }
}
