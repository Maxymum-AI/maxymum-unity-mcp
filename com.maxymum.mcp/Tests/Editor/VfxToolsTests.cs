// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.VFX;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>VFX tools against copies of the package's Simple Loop template and Lightning sample, since public API cannot author a graph.</summary>
    [TestFixture]
    public class VfxToolsTests : ToolTestBase
    {
        const string Folder = "Assets/__VfxToolsTests";
        string _lightning;

        static bool PackageAvailable() =>
            System.Type.GetType("UnityEngine.VFX.Utility.VFXPropertyBinder, Unity.VisualEffectGraph.Runtime") != null;

        [SetUp]
        public void CopyGraphs()
        {
            if (!PackageAvailable()) Assert.Ignore("VFX Graph not installed");
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.unity.visualeffectgraph");
            var source = Path.Combine(package.resolvedPath, "Samples~", "VFXGraphAdditions", "VFX", "Lightning.vfx");
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "__VfxToolsTests");
            _lightning = Folder + "/Lightning.vfx";
            File.Copy(source, Path.GetFullPath(_lightning), overwrite: true);
            AssetDatabase.ImportAsset(_lightning, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void DeleteGraphs()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        VisualEffect Effect()
        {
            var go = Spawn("vfx", _root.transform);
            var effect = go.AddComponent<VisualEffect>();
            effect.visualEffectAsset = AssetDatabase.LoadAssetAtPath<VisualEffectAsset>(_lightning);
            return effect;
        }

        [Test]
        public void GetAssetInfo_ListsExposedPropertiesAndEvents()
        {
            var asset = AssetDatabase.LoadAssetAtPath<VisualEffectAsset>(_lightning);
            var info = JObject.FromObject(VfxTools.GetAssetInfo(asset));

            StringAssert.Contains("PositionCount", info["exposedProperties"].ToString());
            StringAssert.Contains("OnPlay", info["events"].ToString());
        }

        [Test]
        public void SetProperty_OverridesOnTheComponent_AndResetRestoresTheDefault()
        {
            var effect = Effect();
            var original = effect.GetInt("PositionCount");

            AssertSuccess(VfxTools.SetProperty(effect, "PositionCount", new JValue(original + 3)));
            Assert.AreEqual(original + 3, effect.GetInt("PositionCount"));

            // Saved with the component, not only on the running effect.
            var sheet = new SerializedObject(effect).FindProperty("m_PropertySheet.m_Int.m_Array");
            Assert.IsNotNull(sheet);
            Assert.IsTrue(sheet.GetArrayElementAtIndex(0).FindPropertyRelative("m_Overridden").boolValue);

            AssertSuccess(VfxTools.ResetProperty(effect, "PositionCount"));
            Assert.AreEqual(original, effect.GetInt("PositionCount"));
        }

        [Test]
        public void SetProperty_UnknownName_IsNotFound()
        {
            AssertError(VfxTools.SetProperty(Effect(), "NoSuchProperty", new JValue(1)), "NotFound");
        }

        [Test]
        public void SetProperty_WrongShape_IsInvalidArgument()
        {
            AssertError(VfxTools.SetProperty(Effect(), "PositionCount", JObject.Parse("{\"x\":1}")), "InvalidArgument");
        }

        [Test]
        public void Control_SendEvent_ChecksTheEventExists()
        {
            var effect = Effect();
            AssertSuccess(VfxTools.Control(effect, VfxTools.VfxAction.SendEvent, "OnPlay"));
            AssertError(VfxTools.Control(effect, VfxTools.VfxAction.SendEvent, "NoSuchEvent"), "NotFound");
        }

        [Test]
        public void ToVector_ReadsTheNamedComponents()
        {
            var v = VfxTools.ToVector(JObject.Parse("{\"x\":1,\"y\":2,\"z\":3}"), 3);
            Assert.AreEqual(new Vector4(1, 2, 3, 0), v);
            Assert.Throws<System.FormatException>(() => VfxTools.ToVector(JObject.Parse("{\"x\":1}"), 2));
        }
    }
}
