// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Recognises the one call whose approval asks the user to type a word, a delete of the whole
    /// Assets folder.
    /// </summary>
    internal static class DestructiveConfirmation
    {
        /// <summary>Warn about an asset delete that names the project root.</summary>
        internal static string WholeProjectWarning(string toolName, string assetPath)
        {
            if (toolName != "asset_delete" || string.IsNullOrEmpty(assetPath)) return null;
            // Compare the whole path, not a prefix, so "Assets Backup" gets no warning.
            var normalisedPath = assetPath.Replace('\\', '/').TrimEnd('/');
            return string.Equals(normalisedPath, "Assets", StringComparison.OrdinalIgnoreCase)
                ? "THIS IS THE ENTIRE PROJECT. Everything under Assets/ (every scene, script, prefab and texture) is deleted by this one call."
                : null;
        }

        /// <summary>Word the user types to delete the whole project, since a click becomes a reflex and typing does not.</summary>
        internal const string TypedConfirmationWord = "DELETE";

        /// <summary>Tell whether the call needs the confirmation word typed before it runs.</summary>
        internal static bool RequiresTypedConfirmation(string toolName, JObject input)
        {
            if (toolName != "asset_delete" || input == null) return false;
            var path = input["path"]?.Type == JTokenType.String ? input["path"].Value<string>() : null;
            return WholeProjectWarning(toolName, path) != null;
        }
    }
}
