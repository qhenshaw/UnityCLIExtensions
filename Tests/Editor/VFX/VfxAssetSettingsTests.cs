using System;
using NUnit.Framework;
using UnityEditor;

namespace UnityCLIExtensions.VFX.Tests
{
    /// <summary>cliext.vfx asset_settings: culling, pre-warm and the other asset-level settings, read and written.</summary>
    public class VfxAssetSettingsTests
    {
        private const string Folder = "Assets/CliExtVfxAssetSettingsTests";

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void AssetSettings_AreReadAndWritten_AndSurviveAReopen()
        {
            VfxGraphDocument doc = VfxGraphDocument.Create($"{Folder}/Settings_{Guid.NewGuid():N}.vfx");
            var before = VfxAssetSettings.Describe(doc.resource);
            Assert.AreEqual("CullDefault", before["cullingFlags"]);
            var changes = VfxAssetSettings.Apply(doc.resource, "cullingFlags=CullNone;preWarmTotalTime=1;initialEventName=Begin");
            // preWarmTotalTime also shows as the step count it sets.
            Assert.AreEqual(4, changes.Count, string.Join("; ", changes));
            CollectionAssert.Contains(changes, "preWarmStepCount: 0 -> 20");
            doc.Save();

            var after = VfxAssetSettings.Describe(VfxGraphDocument.Open(doc.path).resource);
            Assert.AreEqual("CullNone", after["cullingFlags"]);
            Assert.AreEqual("Begin", after["initialEventName"]);
            Assert.AreEqual("1", after["preWarmTotalTime"]);
        }

        [Test]
        public void AssetSettings_RefuseAnUnknownNameABadValueAndNoChange()
        {
            VfxGraphDocument doc = VfxGraphDocument.Create($"{Folder}/Bad_{Guid.NewGuid():N}.vfx");
            StringAssert.Contains("cullingFlags", Assert.Throws<ArgumentException>(() => VfxAssetSettings.Apply(doc.resource, "culling=CullNone")).Message);
            StringAssert.Contains("CullNone", Assert.Throws<ArgumentException>(() => VfxAssetSettings.Apply(doc.resource, "cullingFlags=Never")).Message);
            StringAssert.Contains("nothing would change", Assert.Throws<ArgumentException>(() => VfxAssetSettings.Apply(doc.resource, "cullingFlags=CullDefault")).Message);
        }
    }
}
