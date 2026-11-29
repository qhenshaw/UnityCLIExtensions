using System.IO;
using NUnit.Framework;
using UnityCLIExtensions.Assets;
using UnityEditor;
using UnityEngine;

namespace UnityCLIExtensions.Tests
{
    /// <summary>cliext.import batch on a texture also takes TextureImporterSettings fields the importer has no property for.</summary>
    public class ImportTextureSettingsTests
    {
        private const string Folder = "Assets/CliExtImportTextureSettingsTests";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtImportTextureSettingsTests");
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void FlipbookRowsAndColumns_AreSettable_AndStayAfterTheReimport()
        {
            var settable = ImportCommands.Settable(typeof(TextureImporter));
            Assert.IsTrue(settable.ContainsKey("flipbookRows"));
            Assert.IsTrue(settable.ContainsKey("flipbookColumns"));
            Assert.IsFalse(ImportCommands.Settable(typeof(ModelImporter)).ContainsKey("flipbookRows"), "Only textures take texture settings.");

            string path = $"{Folder}/Flipbook.png";
            var texture = new Texture2D(64, 64);
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path);

            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            var shape = ImportCommands.Setting(typeof(TextureImporter), "textureShape");
            var rows = ImportCommands.Setting(typeof(TextureImporter), "flipbookRows");
            var columns = ImportCommands.Setting(typeof(TextureImporter), "flipbookColumns");
            ImportCommands.Set(shape, importer, ImportCommands.Value(shape, "Texture2DArray"));
            ImportCommands.Set(rows, importer, ImportCommands.Value(rows, "4"));
            ImportCommands.Set(columns, importer, ImportCommands.Value(columns, "2"));
            importer.SaveAndReimport();

            importer = (TextureImporter)AssetImporter.GetAtPath(path);
            Assert.AreEqual(4, ImportCommands.Get(rows, importer));
            Assert.AreEqual(2, ImportCommands.Get(columns, importer));
            Assert.AreEqual(TextureImporterShape.Texture2DArray, importer.textureShape);
        }
    }
}
