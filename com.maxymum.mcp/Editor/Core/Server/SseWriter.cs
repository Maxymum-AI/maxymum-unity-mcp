// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Server
{
    [NoAutoStaticsCleanup]
    internal static partial class SseWriter
    {
        private static readonly byte[] s_dataPrefix = Encoding.UTF8.GetBytes("data: ");
        private static readonly byte[] s_idPrefix = Encoding.UTF8.GetBytes("id: ");
        private static readonly byte[] s_newline = Encoding.UTF8.GetBytes("\n");
        private static readonly byte[] s_doubleNewline = Encoding.UTF8.GetBytes("\n\n");

        public static async Task WriteEventAsync(Stream stream, string data, string id = null, CancellationToken ct = default)
        {
            if (id != null)
            {
                await stream.WriteAsync(s_idPrefix, 0, s_idPrefix.Length, ct);
                var idBytes = Encoding.UTF8.GetBytes(id);
                await stream.WriteAsync(idBytes, 0, idBytes.Length, ct);
                await stream.WriteAsync(s_newline, 0, s_newline.Length, ct);
            }

            await stream.WriteAsync(s_dataPrefix, 0, s_dataPrefix.Length, ct);
            var dataBytes = Encoding.UTF8.GetBytes(data);
            await stream.WriteAsync(dataBytes, 0, dataBytes.Length, ct);
            await stream.WriteAsync(s_doubleNewline, 0, s_doubleNewline.Length, ct);

            await stream.FlushAsync(ct);
        }
    }
}
