// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Bake occlusion culling. Only geometry marked OccluderStatic or OccludeeStatic takes part.</summary>
    [McpToolGroup("Occlusion")]
    internal static class OcclusionTools
    {
        [McpTool("occlusion_bake", "Start an async occlusion-culling bake for open scenes. Returns immediately — poll occlusion_get_status. Needs geometry marked OccluderStatic/OccludeeStatic (gameobject_set_static_flags).",
            RequiresApproval = true)]
        public static object Bake()
        {
            if (StaticOcclusionCulling.isRunning)
                return ToolError.Conflict("An occlusion bake is already running.",
                    hint: "poll occlusion_get_status, or occlusion_cancel to stop it");

            if (!StaticOcclusionCulling.GenerateInBackground())
                return ToolError.Conflict("Unity could not start the occlusion bake.",
                    hint: "check that the scene has geometry marked OccluderStatic/OccludeeStatic (gameobject_set_static_flags)");

            return new { started = true, note = "Occlusion bake running in background — poll occlusion_get_status." };
        }

        [McpTool("occlusion_get_status", "Occlusion-culling bake status: whether a bake is running and the size of the baked umbra data (0 = no data baked).")]
        public static object GetStatus()
        {
            return new
            {
                isRunning = StaticOcclusionCulling.isRunning,
                umbraDataSizeBytes = StaticOcclusionCulling.umbraDataSize
            };
        }

        [McpTool("occlusion_cancel", "Cancel the running occlusion-culling bake.", RequiresApproval = true)]
        public static object Cancel()
        {
            if (!StaticOcclusionCulling.isRunning)
                return ToolError.Conflict("No occlusion bake is running.");

            StaticOcclusionCulling.Cancel();
            return "Occlusion bake cancelled";
        }

        [McpTool("occlusion_clear", "Delete the baked occlusion-culling data for open scenes.", RequiresApproval = true)]
        public static object Clear()
        {
            if (StaticOcclusionCulling.isRunning)
                return ToolError.Conflict("An occlusion bake is running — clearing now would race it.",
                    hint: "occlusion_cancel first, then clear");

            StaticOcclusionCulling.Clear();
            return "Cleared baked occlusion data";
        }
    }
}
