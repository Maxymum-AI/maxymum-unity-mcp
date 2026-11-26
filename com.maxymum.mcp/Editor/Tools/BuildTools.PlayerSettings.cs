// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Player settings and Unity 6 build profiles.</summary>
    internal static partial class BuildTools
    {
        // Player settings

        [McpTool("playersettings_set_identity",
            "Set application identity for the active build target: bundle/application identifier, bundle version, Android versionCode, iOS build number. Omit a field to leave it unchanged. Writes to ProjectSettings.",
            RequiresApproval = true)]
        public static object SetIdentity(
            [McpDescription("Application/bundle identifier, e.g. 'com.company.game'. Applied to the active build target.")] string applicationIdentifier = null,
            [McpDescription("Bundle version string, e.g. '1.2.3'.")] string bundleVersion = null,
            [McpDescription("Android versionCode (integer build number).")] int? androidBundleVersionCode = null,
            [McpDescription("iOS CFBundleVersion / build number string.")] string iosBuildNumber = null)
        {
            var named = CurrentNamedTarget();
            var changed = new List<string>();

            if (applicationIdentifier != null)
            {
                PlayerSettings.SetApplicationIdentifier(named, applicationIdentifier);
                changed.Add("applicationIdentifier");
            }
            if (bundleVersion != null)
            {
                PlayerSettings.bundleVersion = bundleVersion;
                changed.Add("bundleVersion");
            }
            if (androidBundleVersionCode.HasValue)
            {
                PlayerSettings.Android.bundleVersionCode = androidBundleVersionCode.Value;
                changed.Add("androidBundleVersionCode");
            }
            if (iosBuildNumber != null)
            {
                PlayerSettings.iOS.buildNumber = iosBuildNumber;
                changed.Add("iosBuildNumber");
            }

            return new
            {
                changed,
                applicationIdentifier = PlayerSettings.GetApplicationIdentifier(named),
                bundleVersion = PlayerSettings.bundleVersion,
                androidBundleVersionCode = PlayerSettings.Android.bundleVersionCode,
                iosBuildNumber = PlayerSettings.iOS.buildNumber
            };
        }

        [McpTool("playersettings_set_scripting",
            "Set the scripting backend (Mono2x/IL2CPP), IL2CPP compiler configuration, and managed stripping level for a build target. Omit a field to leave it unchanged. Writes to ProjectSettings.",
            RequiresApproval = true)]
        public static object SetScripting(
            [McpDescription("'Mono2x' or 'IL2CPP'.")] string scriptingBackend = null,
            [McpDescription("IL2CPP compiler configuration: 'Debug', 'Release', or 'Master'.")] string il2CppCompilerConfiguration = null,
            [McpDescription("Managed stripping level: 'Disabled', 'Low', 'Medium', or 'High'.")] string managedStrippingLevel = null,
            [McpDescription("Build target group name to apply to, e.g. 'Standalone', 'Android', 'iOS'. Omit for the active group.")] string buildTargetGroup = null)
        {
            var named = ResolveNamedTarget(buildTargetGroup, out var targetErr);
            if (targetErr != null) return targetErr;

            var changed = new List<string>();

            if (scriptingBackend != null)
            {
                if (!System.Enum.TryParse<ScriptingImplementation>(scriptingBackend, ignoreCase: true, result: out var backend))
                    return ToolError.InvalidArgument("scriptingBackend", scriptingBackend,
                        allowed: new[] { "Mono2x", "IL2CPP" });
                PlayerSettings.SetScriptingBackend(named, backend);
                changed.Add("scriptingBackend");
            }
            if (il2CppCompilerConfiguration != null)
            {
                if (!System.Enum.TryParse<Il2CppCompilerConfiguration>(il2CppCompilerConfiguration, ignoreCase: true, result: out var cfg))
                    return ToolError.InvalidArgument("il2CppCompilerConfiguration", il2CppCompilerConfiguration,
                        allowed: new[] { "Debug", "Release", "Master" });
                PlayerSettings.SetIl2CppCompilerConfiguration(named, cfg);
                changed.Add("il2CppCompilerConfiguration");
            }
            if (managedStrippingLevel != null)
            {
                if (!System.Enum.TryParse<ManagedStrippingLevel>(managedStrippingLevel, ignoreCase: true, result: out var lvl))
                    return ToolError.InvalidArgument("managedStrippingLevel", managedStrippingLevel,
                        allowed: new[] { "Disabled", "Low", "Medium", "High" });
                PlayerSettings.SetManagedStrippingLevel(named, lvl);
                changed.Add("managedStrippingLevel");
            }

            return new
            {
                buildTargetGroup = named.TargetName,
                changed,
                scriptingBackend = PlayerSettings.GetScriptingBackend(named),
                il2CppCompilerConfiguration = PlayerSettings.GetIl2CppCompilerConfiguration(named),
                managedStrippingLevel = PlayerSettings.GetManagedStrippingLevel(named)
            };
        }

        [McpTool("playersettings_set_android",
            "Set Android player settings: min/target SDK, target architectures, and (optionally) keystore credentials. Omit a field to leave it unchanged. Keystore passwords are written in plaintext to ProjectSettings — supply with care. Writes to ProjectSettings.",
            RequiresApproval = true)]
        public static object SetAndroid(
            [McpDescription("Minimum Android SDK API level, e.g. 23.")] int? minSdkVersion = null,
            [McpDescription("Target Android SDK API level, e.g. 34.")] int? targetSdkVersion = null,
            [McpDescription("Target architectures: 'ARM64', 'ARMv7', or comma-separated 'ARM64,ARMv7'.")] string targetArchitectures = null,
            [McpDescription("Keystore file path. Written to ProjectSettings.")] string keystoreName = null,
            [McpDescription("Keystore password (plaintext in ProjectSettings).")] string keystorePass = null,
            [McpDescription("Key alias name.")] string keyaliasName = null,
            [McpDescription("Key alias password (plaintext in ProjectSettings).")] string keyaliasPass = null)
        {
            var changed = new List<string>();

            if (minSdkVersion.HasValue)
            {
                PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)minSdkVersion.Value;
                changed.Add("minSdkVersion");
            }
            if (targetSdkVersion.HasValue)
            {
                PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)targetSdkVersion.Value;
                changed.Add("targetSdkVersion");
            }
            if (targetArchitectures != null)
            {
                AndroidArchitecture arch = AndroidArchitecture.None;
                foreach (var raw in targetArchitectures.Split(','))
                {
                    var name = raw.Trim();
                    if (name.Length == 0) continue;
                    if (!System.Enum.TryParse<AndroidArchitecture>(name, ignoreCase: true, result: out var one))
                        return ToolError.InvalidArgument("targetArchitectures", name,
                            allowed: new[] { "ARM64", "ARMv7" },
                            hint: "comma-separate to combine, e.g. 'ARM64,ARMv7'.");
                    arch |= one;
                }
                if (arch == AndroidArchitecture.None)
                    return ToolError.InvalidArgument("targetArchitectures", targetArchitectures,
                        allowed: new[] { "ARM64", "ARMv7", "ARM64,ARMv7" });
                PlayerSettings.Android.targetArchitectures = arch;
                changed.Add("targetArchitectures");
            }
            if (keystoreName != null) { PlayerSettings.Android.keystoreName = keystoreName; changed.Add("keystoreName"); }
            if (keystorePass != null) { PlayerSettings.Android.keystorePass = keystorePass; changed.Add("keystorePass"); }
            if (keyaliasName != null) { PlayerSettings.Android.keyaliasName = keyaliasName; changed.Add("keyaliasName"); }
            if (keyaliasPass != null) { PlayerSettings.Android.keyaliasPass = keyaliasPass; changed.Add("keyaliasPass"); }

            return new
            {
                changed,
                minSdkVersion = (int)PlayerSettings.Android.minSdkVersion,
                targetSdkVersion = (int)PlayerSettings.Android.targetSdkVersion,
                targetArchitectures = PlayerSettings.Android.targetArchitectures.ToString()
            };
        }

        private static UnityEditor.Build.NamedBuildTarget ResolveNamedTarget(string buildTargetGroup, out McpToolResult err)
        {
            err = null;
            if (string.IsNullOrEmpty(buildTargetGroup))
                return CurrentNamedTarget();

            if (!System.Enum.TryParse<BuildTargetGroup>(buildTargetGroup, ignoreCase: true, result: out var group)
                || group == BuildTargetGroup.Unknown)
            {
                err = ToolError.InvalidArgument("buildTargetGroup", buildTargetGroup,
                    allowed: new[] { "Standalone", "Android", "iOS", "WebGL" },
                    hint: "any BuildTargetGroup enum name is accepted — this is the common subset.");
                return default;
            }
            return UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(group);
        }

        // Build Profiles
        // BuildProfile is reached through reflection, so these tools return Unsupported on Unity versions without it instead of failing to compile.
        private const string BuildProfileTypeName = "UnityEditor.Build.Profile.BuildProfile";

        [McpTool("buildprofile_list",
            "List all Build Profile assets in the project (AssetDatabase t:BuildProfile), flagging the active one. Programmatic creation isn't supported here — author profiles in the Build Profiles window.")]
        public static object ListBuildProfiles()
        {
            var profileType = ToolHelpers.FindType(BuildProfileTypeName);
            if (profileType == null)
                return ToolError.Unsupported("Build Profiles are not available in this Unity version.",
                    hint: "the UnityEditor.Build.Profile.BuildProfile type was not found — requires Unity 6 (6000.0+).");

            UnityEngine.Object active = null;
            var getActive = profileType.GetMethod("GetActiveBuildProfile",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (getActive != null)
                active = getActive.Invoke(null, null) as UnityEngine.Object;

            var profiles = new List<object>();
            foreach (var guid in AssetDatabase.FindAssets("t:BuildProfile"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath(path, profileType);
                profiles.Add(new
                {
                    path,
                    name = asset != null ? asset.name : System.IO.Path.GetFileNameWithoutExtension(path),
                    isActive = asset != null && active != null && asset == active
                });
            }

            return new { count = profiles.Count, profiles };
        }

        [McpTool("buildprofile_activate",
            "Make a Build Profile asset the active build profile (BuildProfile.SetActiveBuildProfile). May switch the active build target.",
            RequiresApproval = true)]
        public static object ActivateBuildProfile(
            [McpDescription("Build Profile asset path, e.g. 'Assets/Settings/Android.asset'")] string path)
        {
            var profileType = ToolHelpers.FindType(BuildProfileTypeName);
            if (profileType == null)
                return ToolError.Unsupported("Build Profiles are not available in this Unity version.",
                    hint: "the UnityEditor.Build.Profile.BuildProfile type was not found — requires Unity 6 (6000.0+).");

            var asset = AssetDatabase.LoadAssetAtPath(path, profileType);
            if (asset == null)
                return ToolError.NotFound("Build Profile", path, suggestion: ToolName.Of(typeof(BuildTools), nameof(BuildTools.ListBuildProfiles)));

            var setActive = profileType.GetMethod("SetActiveBuildProfile",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (setActive == null)
                return ToolError.Unsupported("BuildProfile.SetActiveBuildProfile is not available on this Unity version.",
                    hint: "activate the profile manually in the Build Profiles window.");

            setActive.Invoke(null, new object[] { asset });
            return new { activated = path, name = asset.name };
        }
    }
}
