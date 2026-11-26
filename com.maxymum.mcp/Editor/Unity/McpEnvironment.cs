// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Evaluate <see cref="McpToolRequirements"/> against this editor, so tools that cannot run here are never registered.</summary>
    /// <remarks>The probed conditions do not change within a domain, so they are cached until the next reload clears the statics.</remarks>
    [NoAutoStaticsCleanup]
    internal static partial class McpEnvironment
    {
        private static bool s_probed;
        private static bool s_hasGraphicsDevice;
        private static bool s_isInteractive;
        private static bool s_hasTextMeshPro;

        private static void EnsureProbed()
        {
            if (s_probed) return;
            // Both are valid on the main thread, even during a domain reload.
            s_hasGraphicsDevice = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;
            s_isInteractive = !Application.isBatchMode;
            // Scan for the type, because TMP ships as its own package or inside com.unity.ugui depending on the editor.
            s_hasTextMeshPro = LoadedAssemblies.All()
                .Any(a => a.GetType("TMPro.TMP_Text", throwOnError: false) != null);
            s_probed = true;
        }

        /// <summary>True if the current editor satisfies every flag in <paramref name="requires"/>.</summary>
        public static bool Supports(McpToolRequirements requires)
        {
            if (requires == McpToolRequirements.None) return true;
            EnsureProbed();
            if (requires.HasFlag(McpToolRequirements.GraphicsDevice) && !s_hasGraphicsDevice) return false;
            if (requires.HasFlag(McpToolRequirements.InteractiveEditor) && !s_isInteractive) return false;
            if (requires.HasFlag(McpToolRequirements.TextMeshPro) && !s_hasTextMeshPro) return false;
            return true;
        }
    }
}
