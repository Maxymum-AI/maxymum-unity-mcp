// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SseWriterTests
    {
        private static string Read(MemoryStream ms) =>
            Encoding.UTF8.GetString(ms.ToArray());

        [Test]
        public async Task WriteEventAsync_WithoutId_WritesDataAndDoubleNewline()
        {
            using var ms = new MemoryStream();
            await SseWriter.WriteEventAsync(ms, "hello");

            Assert.AreEqual("data: hello\n\n", Read(ms));
        }

        [Test]
        public async Task WriteEventAsync_WithId_WritesIdLineBeforeData()
        {
            using var ms = new MemoryStream();
            await SseWriter.WriteEventAsync(ms, "payload", id: "42");

            Assert.AreEqual("id: 42\ndata: payload\n\n", Read(ms));
        }

        [Test]
        public async Task WriteEventAsync_EncodesAsUtf8()
        {
            using var ms = new MemoryStream();
            await SseWriter.WriteEventAsync(ms, "héllo… 🎮");

            Assert.AreEqual("data: héllo… 🎮\n\n", Read(ms));
        }

        [Test]
        public async Task WriteEventAsync_EmptyData_WritesOnlyFraming()
        {
            using var ms = new MemoryStream();
            await SseWriter.WriteEventAsync(ms, "");

            Assert.AreEqual("data: \n\n", Read(ms));
        }

        [Test]
        public async Task WriteEventAsync_FlushesBeforeReturning()
        {
            // An unflushed event sits in the buffer where the client never sees it.
            using var ms = new TrackingStream();
            await SseWriter.WriteEventAsync(ms, "x");

            Assert.GreaterOrEqual(ms.FlushCount, 1, "Stream should be flushed before WriteEventAsync returns");
        }

        [Test]
        public async Task WriteEventAsync_ForwardsCancellationTokenToTheStream()
        {
            // SseWriter passes the caller's token to every WriteAsync. Honouring it is the stream's job.
            using var cts = new CancellationTokenSource();
            using var stream = new TokenCapturingStream();

            await SseWriter.WriteEventAsync(stream, "data", id: "1", ct: cts.Token);

            Assert.Greater(stream.WriteCalls, 0, "WriteAsync should have been invoked at least once");
            Assert.IsTrue(stream.AllCallsSawSameToken,
                "SseWriter must forward the caller's CancellationToken to the stream");
            Assert.AreEqual(cts.Token, stream.LastToken);
        }

        private sealed class TrackingStream : MemoryStream
        {
            public int FlushCount { get; private set; }
            public override void Flush() { FlushCount++; base.Flush(); }
            public override Task FlushAsync(CancellationToken ct) { FlushCount++; return base.FlushAsync(ct); }
        }

        private sealed class TokenCapturingStream : MemoryStream
        {
            public int WriteCalls { get; private set; }
            public CancellationToken LastToken { get; private set; }
            public bool AllCallsSawSameToken { get; private set; } = true;
            private bool _haveSeenAToken;

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            {
                if (_haveSeenAToken && !ct.Equals(LastToken)) AllCallsSawSameToken = false;
                LastToken = ct;
                _haveSeenAToken = true;
                WriteCalls++;
                return base.WriteAsync(buffer, offset, count, ct);
            }
        }
    }
}
