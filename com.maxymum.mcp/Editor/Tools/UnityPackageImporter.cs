// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using UnityEngine.Networking;

namespace Maxymum.Mcp.Tools
{
    /// <summary>HTTP helper for the Asset Store and FreeAsset tools.</summary>
    internal static class UnityPackageImporter
    {
        /// <summary>Await a UnityWebRequest. The caller owns the request and reads its result.</summary>
        public static Task SendAsync(UnityWebRequest req)
        {
            var tcs = new TaskCompletionSource<bool>();
            var op = req.SendWebRequest();
            op.completed += _ => tcs.TrySetResult(true);
            return tcs.Task;
        }
    }
}
