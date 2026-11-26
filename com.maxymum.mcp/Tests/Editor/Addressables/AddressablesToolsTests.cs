// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // A test that needs the Addressables settings asset is ignored when the asset does not exist, so a project without one never reports it green.
    [TestFixture]
    public class AddressablesToolsTests : ToolTestBase
    {
        const string TestGroupName = "__McpAddressablesTestGroup__";

        // Check whether a result is the Conflict for a missing settings asset.
        static bool SettingsMissing(McpToolResult r)
        {
            if (!r.IsError) return false;
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            return kind == "Conflict"
                   && r.Content[0].Text.Contains("Addressables settings asset not found");
        }

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            // Remove a test group an aborted run left behind.
            var list = Normalize(AddressablesTools.ListGroups());
            if (list.IsError) return; // No settings, so nothing to clean.
            if (ParseJsonArray(AddressablesTools.ListGroups())
                .Any(g => g["name"]?.Value<string>() == TestGroupName))
            {
                AddressablesTools.RemoveGroup(TestGroupName);
            }
        }

        [TearDown]
        public override void TearDown()
        {
            var list = Normalize(AddressablesTools.ListGroups());
            if (!list.IsError
                && JArray.Parse(list.Content[0].Text)
                    .Any(g => g["name"]?.Value<string>() == TestGroupName))
            {
                AddressablesTools.RemoveGroup(TestGroupName);
            }
            base.TearDown();
        }

        [Test]
        public async System.Threading.Tasks.Task EntriesArePaged_AndAnUnknownGroupOrLabelIsNotFound()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            var folder = EnsureScratchFolder("AddressablesPaging");
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    var path = $"{folder}/E{i}.mat";
                    UnityEditor.AssetDatabase.CreateAsset(new UnityEngine.Material(UnityEngine.Shader.Find("Hidden/InternalErrorShader")), path);
                    AssertSuccess(AddressablesTools.AddEntry(path, group: TestGroupName));
                }
                var list = typeof(AddressablesTools).GetMethod(nameof(AddressablesTools.ListEntries));

                var page = await InvokeAsync(list, new JObject { ["group"] = TestGroupName, ["offset"] = 1, ["limit"] = 1 });
                AssertSuccess(page);
                var body = ParseJson(page);
                Assert.AreEqual(3, body["totalCount"]?.Value<int>(), body.ToString());
                Assert.AreEqual(1, (body["entries"] as JArray)?.Count, body.ToString());
                Assert.AreEqual(true, body["truncated"]?.Value<bool>(), body.ToString());

                AssertError(await InvokeAsync(list, new JObject { ["group"] = "__no_such_group__" }), "NotFound");
                AssertError(await InvokeAsync(list, new JObject { ["label"] = "__no_such_label__" }), "NotFound");
            }
            finally
            {
                DeleteScratchFolder("AddressablesPaging");
            }
        }

        [Test]
        public void ListGroups_ReturnsResultOrConflict()
        {
            var r = Normalize(AddressablesTools.ListGroups());
            // A missing settings asset gives a Conflict.
            if (r.IsError)
            {
                AssertError(r, "Conflict");
                return;
            }
            AssertSuccess(r);
        }

        [Test]
        public void AddEntry_MissingAsset_ReturnsNotFoundOrConflict()
        {
            var r = Normalize(AddressablesTools.AddEntry("Assets/__no_such_addressable_asset__.prefab"));
            Assert.IsTrue(r.IsError, "expected error for missing asset");
            // A missing settings asset gives a Conflict.
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            Assert.IsTrue(kind == "NotFound" || kind == "Conflict",
                "unexpected kind: " + kind);
        }

        [Test]
        public void CreateGroup_AppearsInList_ThenSchemaRoundtrip_ThenRemove()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(created);

            var createdJson = JObject.Parse(created.Content[0].Text);
            Assert.AreEqual(TestGroupName, createdJson["groupName"]?.Value<string>());
            Assert.IsFalse(string.IsNullOrEmpty(createdJson["guid"]?.Value<string>()), "expected a guid");
            var schemas = createdJson["schemas"]?.Values<string>().ToList() ?? new System.Collections.Generic.List<string>();
            Assert.Contains("BundledAssetGroupSchema", schemas, "expected the bundled schema");
            Assert.Contains("ContentUpdateGroupSchema", schemas, "expected the content-update schema");

            var groups = ParseJsonArray(AddressablesTools.ListGroups());
            Assert.IsTrue(groups.Any(g => g["name"]?.Value<string>() == TestGroupName),
                "new group did not appear in list");

            // SetGroupSchema echoes the applied values, with the enum as its name.
            var schemaSet = ParseJson(AddressablesTools.SetGroupSchema(TestGroupName, compression: "LZMA"));
            Assert.AreEqual("LZMA", schemaSet["compression"]?.Value<string>(),
                "compression did not round-trip");

            var removed = Normalize(AddressablesTools.RemoveGroup(TestGroupName));
            AssertSuccess(removed);
            var afterRemoval = ParseJsonArray(AddressablesTools.ListGroups());
            Assert.IsFalse(afterRemoval.Any(g => g["name"]?.Value<string>() == TestGroupName),
                "group was not removed");
        }

        [Test]
        public void CreateGroup_Duplicate_ReturnsConflict()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(created);

            var dup = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            AssertError(dup, "Conflict");
        }

        [Test]
        public void RemoveGroup_Missing_ReturnsNotFound()
        {
            var r = Normalize(AddressablesTools.RemoveGroup("__no_such_group_at_all__"));
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            AssertError(r, "NotFound");
        }

        [Test]
        public void RemoveGroup_Default_ReturnsConflict()
        {
            var list = Normalize(AddressablesTools.ListGroups());
            if (SettingsMissing(list)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(list);

            var defaultGroup = JArray.Parse(list.Content[0].Text)
                .FirstOrDefault(g => g["isDefault"]?.Value<bool>() == true);
            if (defaultGroup == null) Assert.Ignore("No default group configured.");

            var r = Normalize(AddressablesTools.RemoveGroup(defaultGroup["name"].Value<string>()));
            AssertError(r, "Conflict");
        }

        [Test]
        public void SetGroupSchema_MissingGroup_ReturnsNotFound()
        {
            var r = Normalize(AddressablesTools.SetGroupSchema("__no_such_group_at_all__", compression: "LZ4"));
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            AssertError(r, "NotFound");
        }

        [Test]
        public void SetGroupSchema_InvalidCompression_ReturnsInvalidArgument()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(created);

            var r = Normalize(AddressablesTools.SetGroupSchema(TestGroupName, compression: "NotAMode"));
            AssertError(r, "InvalidArgument");
        }

        [Test]
        public void ListProfiles_ReturnsAtLeastDefault()
        {
            var r = Normalize(AddressablesTools.ListProfiles());
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            var profiles = ParseJsonArray(AddressablesTools.ListProfiles());
            Assert.GreaterOrEqual(profiles.Count, 1, "expected at least the Default profile");
            Assert.IsTrue(profiles.Any(p => p["isActive"]?.Value<bool>() == true),
                "expected exactly one active profile");
        }

        [Test]
        public void CreateProfile_ThenActivate_Roundtrip_RestoresOriginal()
        {
            var listResult = Normalize(AddressablesTools.ListProfiles());
            if (SettingsMissing(listResult)) Assert.Ignore("Addressables settings asset not created.");

            var originalActive = ParseJsonArray(AddressablesTools.ListProfiles())
                .FirstOrDefault(p => p["isActive"]?.Value<bool>() == true)?["name"]?.Value<string>();

            const string profileName = "__McpAddressablesTestProfile__";
            try
            {
                // An aborted run may have left the profile behind.
                var created = Normalize(AddressablesTools.CreateProfile(profileName));
                if (created.IsError)
                    AssertError(created, "Conflict");
                else
                    AssertSuccess(created);

                var activated = ParseJson(AddressablesTools.SetActiveProfile(profileName));
                Assert.AreEqual(profileName, activated["name"]?.Value<string>());
                Assert.IsTrue(activated["isActive"]?.Value<bool>() == true);

                var active = ParseJsonArray(AddressablesTools.ListProfiles())
                    .FirstOrDefault(p => p["isActive"]?.Value<bool>() == true)?["name"]?.Value<string>();
                Assert.AreEqual(profileName, active, "active profile did not switch");
            }
            finally
            {
                // The active profile is saved in the settings, so restore it.
                if (!string.IsNullOrEmpty(originalActive))
                    AddressablesTools.SetActiveProfile(originalActive);
                var profiles = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings?.profileSettings;
                var scratchId = profiles?.GetProfileId(profileName);
                if (!string.IsNullOrEmpty(scratchId)) profiles.RemoveProfile(scratchId);
            }
        }

        [Test]
        public void SetActiveProfile_Missing_ReturnsNotFound()
        {
            var r = Normalize(AddressablesTools.SetActiveProfile("__no_such_profile_at_all__"));
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            AssertError(r, "NotFound");
        }

        [Test]
        public void CleanBuild_DoesNotError()
        {
            // A smoke test, because a real build is too slow for tests.
            var r = Normalize(AddressablesTools.CleanBuild());
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(r);
        }

        [Test]
        public void BuildContentUpdate_MissingState_ReturnsConflict()
        {
            var r = Normalize(AddressablesTools.BuildContentUpdate("Assets/__no_such_content_state__.bin"));
            if (SettingsMissing(r)) Assert.Ignore("Addressables settings asset not created.");
            AssertError(r, "Conflict");
        }

        [Test]
        public void ABadLoadPathLeavesTheBuildPathAlone()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(created);

            var settings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            var schema = settings.FindGroup(TestGroupName)
                .GetSchema<UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema>();
            if (schema == null) Assert.Ignore("the new group has no BundledAssetGroupSchema");
            var before = schema.BuildPath.GetName(settings);
            var other = before == "Remote.BuildPath" ? "Local.BuildPath" : "Remote.BuildPath";

            AssertError(AddressablesTools.SetGroupSchema(TestGroupName, buildPath: other, loadPath: "NoSuchProfileVariable"));
            Assert.AreEqual(before, schema.BuildPath.GetName(settings), "buildPath was changed by a call that failed");
        }

        // Group schema read, default group, rename and settings creation

        static System.Threading.Tasks.Task<McpToolResult> Call(string method, JObject args)
        {
            var info = typeof(AddressablesTools).GetMethod(method,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no AddressablesTools.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async System.Threading.Tasks.Task AGroupsSchemaIsReadWithoutChangingIt()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            AssertSuccess(AddressablesTools.SetGroupSchema(TestGroupName, compression: "LZMA", includeInBuild: false));

            var read = await Call("GetGroupSchema", new JObject { ["groupName"] = TestGroupName });
            AssertSuccess(read);
            var body = ParseJson(read);
            Assert.AreEqual("LZMA", body["bundled"]?["compression"]?.Value<string>(), body.ToString());
            Assert.AreEqual(false, body["bundled"]?["includeInBuild"]?.Value<bool>(), body.ToString());
            Assert.IsNotNull(body["contentUpdate"]?["staticContent"], body.ToString());

            AssertError(await Call("GetGroupSchema", new JObject { ["groupName"] = "__no_such_group_at_all__" }), "NotFound");
        }

        [Test]
        public async System.Threading.Tasks.Task AGroupIsRenamed_AndANameInUseIsRefused()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            var settings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            const string renamed = TestGroupName + "Renamed";
            try
            {
                var defaultName = settings.DefaultGroup.Name;
                AssertError(await Call("RenameGroup", new JObject { ["groupName"] = TestGroupName, ["newName"] = defaultName }), "Conflict");
                Assert.IsNotNull(settings.FindGroup(TestGroupName), "a refused rename renamed the group");

                AssertSuccess(await Call("RenameGroup", new JObject { ["groupName"] = TestGroupName, ["newName"] = renamed }));
                Assert.IsNull(settings.FindGroup(TestGroupName), "the old name still finds the group");
                Assert.IsNotNull(settings.FindGroup(renamed), "the new name finds nothing");
            }
            finally
            {
                if (settings.FindGroup(renamed) != null) AddressablesTools.RemoveGroup(renamed);
            }
        }

        [Test]
        public async System.Threading.Tasks.Task AGroupIsMadeTheDefault_ButNotAReadOnlyOne()
        {
            var created = Normalize(AddressablesTools.CreateGroup(TestGroupName));
            if (SettingsMissing(created)) Assert.Ignore("Addressables settings asset not created.");
            var settings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            var oldDefault = settings.DefaultGroup;
            const string readOnlyGroup = TestGroupName + "ReadOnly";
            try
            {
                AssertSuccess(await Call("SetDefaultGroup", new JObject { ["groupName"] = TestGroupName }));
                Assert.AreEqual(TestGroupName, settings.DefaultGroup.Name);

                AssertSuccess(AddressablesTools.CreateGroup(readOnlyGroup, readOnly: true));
                AssertError(await Call("SetDefaultGroup", new JObject { ["groupName"] = readOnlyGroup }), "Conflict");
                Assert.AreEqual(TestGroupName, settings.DefaultGroup.Name, "a refused call changed the default group");
            }
            finally
            {
                settings.DefaultGroup = oldDefault;
                if (settings.FindGroup(readOnlyGroup) != null) AddressablesTools.RemoveGroup(readOnlyGroup);
            }
        }

        [Test]
        public async System.Threading.Tasks.Task CreatingSettingsThatExistIsRefused()
        {
            if (!UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.SettingsExists)
                Assert.Ignore("Addressables settings asset not created.");
            var r = await Call("CreateSettings", new JObject());
            AssertError(r, "Conflict");
        }
    }
}
