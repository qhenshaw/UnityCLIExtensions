using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityCLIExtensions.Assets;
using UnityCLIExtensions.UIToolkit;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityCLIExtensions.Tests
{
    /// <summary>An editor tool window for cliext.uitk --window: a button that counts its clicks into a label.</summary>
    public class CliExtTestWindow : EditorWindow
    {
        public int clicks;

        private void CreateGUI()
        {
            var label = new Label("clicks: 0") { name = "count" };
            var button = new Button(() => { clicks++; label.text = "clicks: " + clicks; }) { name = "ping", text = "Ping" };
            rootVisualElement.Add(button);
            rootVisualElement.Add(label);
            rootVisualElement.Add(new TextField("Name") { name = "title-field" });
        }
    }

    /// <summary>The features asked for in the fourth field report: USS placement and layout, editor windows, asset references.</summary>
    public class FieldReport4FeatureTests
    {
        private const string Folder = "Assets/CliExtFieldReport4FeatureTests";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtFieldReport4FeatureTests");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var w in Resources.FindObjectsOfTypeAll<CliExtTestWindow>()) w.Close();
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        private static string Uss(string text)
        {
            string path = $"{Folder}/S{Guid.NewGuid():N}.uss";
            File.WriteAllText(path, text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return path;
        }

        [Test]
        public void SetRule_After_PlacesTheNewRuleThere_InTheFilesOneLineStyle()
        {
            string path = Uss("#map-image { width: 10px; }\n#map-fog { opacity: 0.5; }\n#hud { height: 4px; }\n");
            var outcome = UITKCommands.EditFile(path, new[] { new UxmlOp { op = "set_rule", selector = "#map-stack", properties = "position: absolute; width: 100%", after = "#map-fog" } });
            Assert.IsTrue(outcome.saved, outcome.error);
            Assert.AreEqual("#map-image { width: 10px; }\n#map-fog { opacity: 0.5; }\n#map-stack { position: absolute; width: 100%; }\n#hud { height: 4px; }\n",
                            File.ReadAllText(path).Replace("\r\n", "\n"));
        }

        [Test]
        public void SetRule_KeepsARulesOwnLayout_AndStyleOverridesIt()
        {
            string path = Uss(".a { color: red; }\n\n.b {\n    width: 1px;\n}\n");
            Assert.IsTrue(UITKCommands.EditFile(path, new[] { new UxmlOp { op = "set_rule", selector = ".a", properties = "width: 2px" } }).saved);
            Assert.IsTrue(UITKCommands.EditFile(path, new[] { new UxmlOp { op = "set_rule", selector = ".b", properties = "height: 3px" } }).saved);
            string text = File.ReadAllText(path).Replace("\r\n", "\n");
            StringAssert.Contains(".a { color: red; width: 2px; }", text);
            StringAssert.Contains(".b {\n    width: 1px;\n    height: 3px;\n}", text);
            Assert.IsTrue(UITKCommands.EditFile(path, new[] { new UxmlOp { op = "set_rule", selector = ".b", properties = "height: 4px", style = "compact" } }).saved);
            StringAssert.Contains(".b { width: 1px; height: 4px; }", File.ReadAllText(path));
        }

        [Test]
        public void SetRule_After_NamesTheRulesWhenTheAnchorIsMissing()
        {
            string path = Uss(".a { color: red; }\n");
            var outcome = UITKCommands.EditFile(path, new[] { new UxmlOp { op = "set_rule", selector = ".b", properties = "width: 1px", after = ".nope" } });
            Assert.IsFalse(outcome.saved);
            StringAssert.Contains("no rule '.nope'", outcome.error);
        }

        [Test]
        public void WindowRoots_FindAnOpenEditorWindowByTitleOrType_WithRealRects()
        {
            var w = EditorWindow.GetWindow<CliExtTestWindow>(false, "Cliext Test Tool", false);
            var byType = UITKCommands.WindowRoots(nameof(CliExtTestWindow));
            var byTitle = UITKCommands.WindowRoots("cliext test tool");
            Assert.AreEqual(1, byType.Count);
            Assert.AreSame(byType[0].root, byTitle[0].root);
            var button = byType[0].root.Q<Button>("ping");
            Assert.IsNotNull(button);
            Assert.IsFalse(float.IsNaN(button.worldBound.width), "the window's layout ran");
            var missing = Assert.Throws<Animation.AnimNotFoundException>(() => UITKCommands.WindowRoots("No Such Tool Window"));
            StringAssert.Contains("Open windows:", missing.Message);
            w.Close();
        }

        [Test]
        public void ImportBatch_TakesAnAvatarFromAnotherModelsPath()
        {
            const string idle = "Assets/TestLevel/Animations/kenney idle.fbx", run = "Assets/TestLevel/Animations/kenney run.fbx";
            if (!File.Exists(idle) || !File.Exists(run)) Assert.Ignore("AgentTraining's humanoid test models aren't in this project.");
            string source = $"{Folder}/Source.fbx", target = $"{Folder}/Target.fbx";
            AssetDatabase.CopyAsset(run, source); // kenney run has the human bone mapping
            AssetDatabase.CopyAsset(idle, target); // the same rig, so its Avatar fits
            var setting = ImportCommands.Setting(typeof(ModelImporter), "sourceAvatar");
            var avatar = (Avatar)ImportCommands.Value(setting, source);
            Assert.IsNotNull(avatar);
            Assert.AreEqual(source, AssetDatabase.GetAssetPath(avatar));
            var importer = (ModelImporter)AssetImporter.GetAtPath(target);
            ImportCommands.Set(setting, importer, avatar);
            importer.SaveAndReimport();
            importer = (ModelImporter)AssetImporter.GetAtPath(target);
            Assert.AreEqual(ModelImporterAvatarSetup.CopyFromOther, importer.avatarSetup);
            Assert.AreEqual(source, AssetDatabase.GetAssetPath(importer.sourceAvatar));
        }
    }
}
