// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Package")]
    [NoAutoStaticsCleanup]
    internal static partial class PackageTools
    {
        private static Task WaitForRequest(Request request)
        {
            var tcs = new TaskCompletionSource<bool>();
            void Check()
            {
                if (!request.IsCompleted) return;
                EditorApplication.update -= Check;
                tcs.TrySetResult(true);
            }
            EditorApplication.update += Check;
            return tcs.Task;
        }

        [McpTool("List the project's direct package dependencies (those in Packages/manifest.json), with versions. Packages pulled in only as dependencies of others are not listed.")]
        public static async Task<object> List()
        {
            var request = Client.List(true);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to list packages: {request.Error?.message}");

            var packages = request.Result.Select(pkg => new
            {
                name = pkg.name,
                version = pkg.version,
                displayName = pkg.displayName,
                source = pkg.source
            }).ToArray();

            return new
            {
                count = packages.Length,
                packages = packages
            };
        }

        [McpTool("Get detailed info about a package")]
        public static async Task<object> GetInfo(
            [McpDescription("Package name (e.g. 'com.unity.textmeshpro')")] string packageName)
        {
            var request = Client.List(true);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to list packages: {request.Error?.message}");

            var pkg = request.Result.FirstOrDefault(p => p.name == packageName);
            if (pkg == null)
                return ToolError.NotFound("Package", packageName, suggestion: ToolName.Of(typeof(PackageTools), nameof(PackageTools.List)));

            var deps = pkg.dependencies != null
                ? pkg.dependencies.Select(dep => new { name = dep.name, version = dep.version }).ToArray()
                : System.Array.Empty<object>();

            return new
            {
                name = pkg.name,
                version = pkg.version,
                displayName = pkg.displayName,
                description = pkg.description,
                source = pkg.source.ToString(),
                category = pkg.category,
                resolvedPath = pkg.resolvedPath,
                // NullValueHandling.Ignore drops these when not available
                compatibleVersions = pkg.versions?.compatible,
                latestCompatible = pkg.versions?.latestCompatible,
                dependencies = deps
            };
        }

        [McpTool("Add package by name, version, git URL, or file path. Local: 'file:<path>'. Reports what actually happened, read against the packages installed BEFORE the call: outcome is added, unchanged (it was already installed exactly so — alreadyInstalled: true), changed (another version or source was installed; previousVersion says which) or madeDirect (it was only an indirect dependency).", RequiresApproval = true)]
        public static async Task<object> Add(
            [McpDescription("Identifier. Examples: 'com.unity.textmeshpro', 'com.unity.textmeshpro@3.0.0', 'https://github.com/x/y.git', 'file:../my-local-pkg'")] string packageIdentifier)
        {
            // Client.Add is a silent no op for an installed package, so compare before and after.
            // Comparing by resolved name also covers git URLs and file paths.
            var before = await SnapshotInstalledAsync();

            var request = Client.Add(packageIdentifier);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to add package: {request.Error?.message}");

            var r = request.Result;
            return DescribeAdd(before, r.name, r.version, r.source.ToString());
        }

        /// <summary>What a package looked like before <c>package_add</c> touched it.</summary>
        internal readonly struct InstalledPackage
        {
            public readonly string Version;
            public readonly string Source;
            public readonly bool IsDirect;

            public InstalledPackage(string version, string source, bool isDirect)
            {
                Version = version;
                Source = source;
                IsDirect = isDirect;
            }
        }

        /// <summary>List installed packages by name from disk, without a registry round trip.</summary>
        private static async Task<Dictionary<string, InstalledPackage>> SnapshotInstalledAsync()
        {
            var list = Client.List(offlineMode: true, includeIndirectDependencies: true);
            await WaitForRequest(list);
            if (list.Status != StatusCode.Success || list.Result == null) return null;

            var map = new Dictionary<string, InstalledPackage>();
            foreach (var p in list.Result)
                map[p.name] = new InstalledPackage(p.version, p.source.ToString(), p.isDirectDependency);
            return map;
        }

        /// <summary>Build the package_add result by comparing the resolved package with the earlier snapshot.</summary>
        internal static JObject DescribeAdd(IReadOnlyDictionary<string, InstalledPackage> before,
                                            string name, string version, string source)
        {
            var result = new JObject
            {
                ["package"] = name,
                ["version"] = version,
                ["source"] = source,
            };

            if (before == null)
            {
                // Saying "added" here would claim something nobody observed.
                result["outcome"] = "unknown";
                result["message"] = $"Package {name}@{version} is installed (whether it was already "
                                  + "installed could not be checked: listing packages failed).";
                return result;
            }

            if (!before.TryGetValue(name, out var prior))
            {
                result["outcome"] = "added";
                result["alreadyInstalled"] = false;
                result["message"] = $"Added package: {name}@{version}";
                return result;
            }

            result["alreadyInstalled"] = true;
            if (prior.Version != version || prior.Source != source)
            {
                result["outcome"] = "changed";
                result["previousVersion"] = prior.Version;
                if (prior.Source != source) result["previousSource"] = prior.Source;
                result["message"] = $"Changed package {name}: {prior.Version} → {version}";
            }
            else if (!prior.IsDirect)
            {
                result["outcome"] = "madeDirect";
                result["message"] = $"{name}@{version} was already installed as a dependency; it is "
                                  + "now a direct dependency of the project";
            }
            else
            {
                result["outcome"] = "unchanged";
                result["message"] = $"Already installed: {name}@{version} — nothing changed";
            }
            return result;
        }

        [McpTool("Remove a package from the project", RequiresApproval = true)]
        public static async Task<object> Remove(
            [McpDescription("Package name, e.g. 'com.unity.textmeshpro'")] string packageName)
        {
            var request = Client.Remove(packageName);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to remove package: {request.Error?.message}");

            return $"Removed package: {packageName}";
        }

        [McpTool("packagemanager_search", "Search Unity Package Manager registry (com.unity.* + scoped packages installed via Window > Package Manager). NOT Asset Store — use assetstore_search for that, search_search for GitHub/Sketchfab/Kenney/etc. Query is a name fragment like 'textmeshpro' or 'com.unity.cinemachine', not prose. Returns { totalCount, returned, truncated, packages } — capped at 50; truncated means the registry matched more, so a short list is not proof a package is absent.")]
        public static async Task<object> Search(
            [McpDescription("Name fragment, e.g. 'textmeshpro', 'com.unity.cinemachine'. NOT free-form like 'knight model'.")] string query)
        {
            var request = Client.Search(query);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to search packages: {request.Error?.message}");

            // The total is reported so a short list reads as truncated, not as proof a package is absent.
            const int maxResults = 50;
            var all = request.Result;
            var packages = all.Take(maxResults).Select(pkg => new
            {
                name = pkg.name,
                version = pkg.version,
                displayName = pkg.displayName,
                description = pkg.description
            }).ToArray();

            return new
            {
                totalCount = all.Length,
                returned = packages.Length,
                truncated = all.Length > packages.Length,
                packages
            };
        }

        // Embedded and local package management

        [McpTool("Embed an installed package by copying from cache into Packages/ for in-place editing.",
                 RequiresApproval = true)]
        public static async Task<object> Embed(
            [McpDescription("Package name (must already be installed)")] string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName))
                return ToolError.InvalidArgument("Package name is required.");

            var request = Client.Embed(packageName);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to embed: {request.Error?.message}");

            return $"Embedded {packageName} at {request.Result.resolvedPath}";
        }

        [McpTool("List packages that are embedded or referenced via local file path.")]
        public static async Task<object> ListLocal()
        {
            var request = Client.List(true);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to list packages: {request.Error?.message}");

            var packages = request.Result
                .Where(pkg => pkg.source == PackageSource.Embedded || pkg.source == PackageSource.Local || pkg.source == PackageSource.LocalTarball)
                .Select(pkg => new
                {
                    name = pkg.name,
                    version = pkg.version,
                    displayName = pkg.displayName,
                    source = pkg.source,
                    resolvedPath = pkg.resolvedPath
                })
                .ToArray();

            return new
            {
                count = packages.Length,
                packages = packages
            };
        }

        [McpTool("Scaffold a new local package under Packages/ (package.json, optional Runtime/Editor asmdefs).", RequiresApproval = true)]
        public static object CreateLocal(
            [McpDescription("Reverse-DNS name, e.g. 'com.mycompany.mytool'. Lowercase, max 214 chars.")] string name,
            [McpDescription("Display name, e.g. 'My Tool'")] string displayName,
            [McpDescription("Semver version (default '0.1.0')")] string version = "0.1.0",
            [McpDescription("Short description")] string description = "",
            [McpDescription("Create Runtime/ folder with asmdef (default true)")] bool createRuntime = true,
            [McpDescription("Create Editor/ folder with editor-only asmdef (default false)")] bool createEditor = false,
            [McpDescription("Unity version compatibility, e.g. '2021.3'")] string unityVersion = null)
        {
            var err = ValidatePackageName(name);
            if (err != null) return ToolError.InvalidArgument(err);
            if (string.IsNullOrWhiteSpace(displayName))
                return ToolError.InvalidArgument("displayName is required.");
            if (string.IsNullOrWhiteSpace(version))
                version = "0.1.0";

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var packagesDir = Path.Combine(projectRoot, "Packages");
            var pkgDir = Path.Combine(packagesDir, name);

            if (Directory.Exists(pkgDir))
                return ToolError.Conflict($"A folder already exists at Packages/{name}.");

            Directory.CreateDirectory(pkgDir);

            var manifest = new JObject
            {
                ["name"] = name,
                ["version"] = version,
                ["displayName"] = displayName,
                ["description"] = description ?? ""
            };
            if (!string.IsNullOrEmpty(unityVersion))
                manifest["unity"] = unityVersion;

            File.WriteAllText(Path.Combine(pkgDir, "package.json"),
                manifest.ToString(Newtonsoft.Json.Formatting.Indented));

            var created = new System.Collections.Generic.List<string> { "package.json" };

            if (createRuntime)
            {
                var runtimeDir = Path.Combine(pkgDir, "Runtime");
                Directory.CreateDirectory(runtimeDir);
                var asmdefName = $"{name}";
                File.WriteAllText(Path.Combine(runtimeDir, $"{asmdefName}.asmdef"),
                    BuildAsmdef(asmdefName, editorOnly: false));
                created.Add("Runtime/");
            }

            if (createEditor)
            {
                var editorDir = Path.Combine(pkgDir, "Editor");
                Directory.CreateDirectory(editorDir);
                var asmdefName = $"{name}.Editor";
                File.WriteAllText(Path.Combine(editorDir, $"{asmdefName}.asmdef"),
                    BuildAsmdef(asmdefName, editorOnly: true));
                created.Add("Editor/");
            }

            // A README so Unity doesn't flag an empty package
            File.WriteAllText(Path.Combine(pkgDir, "README.md"),
                $"# {displayName}\n\n{description}\n");
            created.Add("README.md");

            AssetDatabase.Refresh();

            return new
            {
                name = name,
                path = $"Packages/{name}",
                created = created,
                message = $"Created local package '{name}' at Packages/{name}"
            };
        }

        [McpTool("Update package to a specific version, or latest compatible when version is null. 'Latest' comes from Unity's cached registry view, which can lag; pass an explicit version to be sure.",
                 RequiresApproval = true)]
        public static async Task<object> Update(
            [McpDescription("Package name, e.g. 'com.unity.textmeshpro'")] string packageName,
            [McpDescription("Target version. Defaults to latest compatible.")] string version = null)
        {
            if (string.IsNullOrWhiteSpace(packageName))
                return ToolError.InvalidArgument("Package name is required.");

            string target = version;
            if (string.IsNullOrWhiteSpace(target))
            {
                var listReq = Client.List(true);
                await WaitForRequest(listReq);
                if (listReq.Status == StatusCode.Failure)
                    return ToolError.Conflict($"Failed to list packages: {listReq.Error?.message}");

                var pkg = listReq.Result.FirstOrDefault(p => p.name == packageName);
                if (pkg == null)
                    return ToolError.NotFound("Installed package", packageName, suggestion: ToolName.Of(typeof(PackageTools), nameof(PackageTools.List)));
                target = pkg.versions?.latestCompatible;
                if (string.IsNullOrEmpty(target))
                    return ToolError.Conflict($"No latest compatible version known for {packageName}.");
                if (target == pkg.version)
                    return $"{packageName} is already at the latest compatible version ({pkg.version}).";
            }

            var request = Client.Add($"{packageName}@{target}");
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to update package: {request.Error?.message}");

            return $"Updated {request.Result.name} to {request.Result.version}";
        }

        [McpTool("Pack a package folder into a .tgz tarball (Unity `pack`).",
                 RequiresApproval = true)]
        public static async Task<object> Pack(
            [McpDescription("Source package folder, e.g. 'Packages/com.my.pkg' or absolute path")] string sourcePath,
            [McpDescription("Destination folder for .tgz, e.g. 'Builds/packages'")] string destinationFolder)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                return ToolError.InvalidArgument("sourcePath is required.");
            if (string.IsNullOrWhiteSpace(destinationFolder))
                return ToolError.InvalidArgument("destinationFolder is required.");

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var absSource = Path.IsPathRooted(sourcePath) ? sourcePath : Path.Combine(projectRoot, sourcePath);
            var absDest = Path.IsPathRooted(destinationFolder) ? destinationFolder : Path.Combine(projectRoot, destinationFolder);

            if (!Directory.Exists(absSource))
                return ToolError.FileNotFound(sourcePath,
                    hint: "pass a folder containing package.json.");
            if (!File.Exists(Path.Combine(absSource, "package.json")))
                return ToolError.Conflict($"Source folder is missing package.json: {sourcePath}",
                    hint: "a valid package folder must contain package.json.");

            Directory.CreateDirectory(absDest);

            var request = InvokePack(absSource, absDest);
            await WaitForRequest(request);

            if (request.Status == StatusCode.Failure)
                return ToolError.Conflict($"Failed to pack: {request.Error?.message}");

            return new
            {
                tarballPath = request.Result.tarballPath,
                message = $"Packed to {request.Result.tarballPath}"
            };
        }

        // Helpers

        private static readonly Regex s_packageNameRegex =
            new Regex(@"^[a-z0-9][a-z0-9\-_\.]{2,213}$", RegexOptions.Compiled);

        private static string ValidatePackageName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Package name is required.";
            if (name != name.ToLowerInvariant())
                return "Package name must be lowercase.";
            if (!s_packageNameRegex.IsMatch(name))
                return "Package name must be lowercase letters/digits/hyphens/underscores/dots, starting with a letter or digit (e.g. 'com.mycompany.mytool').";
            if (!name.Contains('.'))
                return "Package name should be in reverse-DNS form (contain at least one dot), e.g. 'com.mycompany.mytool'.";
            return null;
        }

        private static string BuildAsmdef(string name, bool editorOnly)
        {
            var obj = new JObject
            {
                ["name"] = name,
                ["rootNamespace"] = "",
                ["references"] = new JArray(),
                ["includePlatforms"] = editorOnly ? new JArray("Editor") : new JArray(),
                ["excludePlatforms"] = new JArray(),
                ["allowUnsafeCode"] = false,
                ["overrideReferences"] = false,
                ["precompiledReferences"] = new JArray(),
                ["autoReferenced"] = true,
                ["defineConstraints"] = new JArray(),
                ["versionDefines"] = new JArray(),
                ["noEngineReferences"] = false
            };
            return obj.ToString(Newtonsoft.Json.Formatting.Indented);
        }

        /// <summary>Call whichever Client.Pack overload the running editor has.</summary>
        /// <remarks>The two argument overload is deprecated, and its replacement's third parameter varies by version.</remarks>
        private static PackRequest InvokePack(string source, string destination)
        {
            var packMethods = typeof(Client).GetMethods(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

            System.Reflection.MethodInfo threeArg = null;
            System.Reflection.MethodInfo twoArg = null;
            foreach (var m in packMethods)
            {
                if (m.Name != "Pack") continue;
                var ps = m.GetParameters();
                if (ps.Length == 3 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(string))
                    threeArg = m;
                else if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(string))
                    twoArg = m;
            }

            if (threeArg != null)
            {
                var third = threeArg.GetParameters()[2];
                object defaultValue = third.HasDefaultValue
                    ? third.DefaultValue
                    : (third.ParameterType.IsValueType ? System.Activator.CreateInstance(third.ParameterType) : null);
                return (PackRequest)threeArg.Invoke(null, new[] { source, destination, defaultValue });
            }

            if (twoArg != null)
                return (PackRequest)twoArg.Invoke(null, new object[] { source, destination });

            throw new System.InvalidOperationException("UnityEditor.PackageManager.Client.Pack is not available on this Unity version.");
        }
    }
}
