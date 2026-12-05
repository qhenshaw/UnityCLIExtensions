using System;
using System.IO;
using NUnit.Framework;
using UnityCLIExtensions.TestRunner;
using UnityCLIExtensions.UIToolkit;
using UnityEditor;
using UnityEngine.UIElements;

namespace UnityCLIExtensions.Tests
{
    /// <summary>
    /// Fixes from the fifth field report (Guildies, on 0.38.0): cliext.test filters with alternatives, picking a UI
    /// element by its text, and cliext.uitk edit importing a referenced UXML written to disk but not imported yet.
    /// </summary>
    public class FieldReport5Tests
    {
        [Test]
        public void TestFilter_PipeAndComma_AreAlternatives_ButACommaInACasesArgumentsIsNot()
        {
            CollectionAssert.AreEqual(new[] { "DungeonTests", "LostWeaponTests" }, TestRuns.Alternatives("DungeonTests|LostWeaponTests"));
            CollectionAssert.AreEqual(new[] { "SwingTests", "WeaponTraitTests", "MenuTests" }, TestRuns.Alternatives("SwingTests,WeaponTraitTests, MenuTests"));
            CollectionAssert.AreEqual(new[] { "Game.Tests.Spawn" }, TestRuns.Alternatives("  Game.Tests.Spawn "));
            CollectionAssert.AreEqual(new[] { "Fixture.Case(1,2)" }, TestRuns.Alternatives("Fixture.Case(1,2)"), "A comma in a test case's arguments stays.");
            CollectionAssert.AreEqual(new[] { "Fixture.Case(1,2)", "Other" }, TestRuns.Alternatives("Fixture.Case(1,2)|Other"));
            CollectionAssert.AreEqual(new[] { "A" }, TestRuns.Alternatives("A||A|"), "Empty and repeated alternatives drop out.");
            CollectionAssert.IsEmpty(TestRuns.Alternatives(""));
            CollectionAssert.IsEmpty(TestRuns.Alternatives(null));
        }

        [Test]
        public void LabelOf_IsAnElementsOwnText_FoldoutButtonOrFieldLabel()
        {
            Assert.AreEqual("Magic", UITKCommands.LabelOf(new Foldout { text = "Magic" }));
            Assert.AreEqual("Start", UITKCommands.LabelOf(new Button { text = "Start" }));
            Assert.AreEqual("idle", UITKCommands.LabelOf(new Label("idle")));
            Assert.AreEqual("Volume", UITKCommands.LabelOf(new Slider("Volume", 0, 1)));
            Assert.IsNull(UITKCommands.LabelOf(new VisualElement()));
            Assert.IsNull(UITKCommands.LabelOf(new TextField()), "A field with no label has no text of its own (its value isn't one).");
        }

        private const string Folder = "Assets/CliExtFieldReport5Tests";

        [Test]
        public void UitkEdit_AddingATemplateWrittenButNotImported_ImportsItFirst_AndSaves()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtFieldReport5Tests");
            try
            {
                string main = $"{Folder}/Main_{Guid.NewGuid():N}.uxml";
                File.WriteAllText(FileUtil.GetPhysicalPath(main), "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n    <ui:VisualElement name=\"root\" />\n</ui:UXML>\n");
                AssetDatabase.ImportAsset(main, ImportAssetOptions.ForceUpdate);

                // Written to disk as an agent's Write tool does: no refresh, so no asset yet.
                string panelName = $"Panel_{Guid.NewGuid():N}";
                string panel = $"{Folder}/{panelName}.uxml";
                File.WriteAllText(FileUtil.GetPhysicalPath(panel), "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n    <ui:Label text=\"quest\" />\n</ui:UXML>\n");
                Assert.IsEmpty(AssetDatabase.AssetPathToGUID(panel, AssetPathToGUIDOptions.OnlyExistingAssets), "The test needs the panel not imported yet.");

                var outcome = UITKCommands.EditFile(main, new[]
                {
                    new UxmlOp { op = "add", type = "Template", attributes = $"name=Panel;src={panelName}.uxml", index = 0 }
                });

                Assert.IsTrue(outcome.saved, outcome.error);
                CollectionAssert.AreEqual(new[] { panel }, outcome.importedReferences);
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(panel), "The template is an asset now.");
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
            }
        }
    }
}
