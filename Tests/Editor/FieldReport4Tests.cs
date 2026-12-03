using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityCLIExtensions.UIToolkit;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityCLIExtensions.Tests
{
    /// <summary>A project's own element, for cliext.uitk add by full or bare name.</summary>
    [UxmlElement]
    public partial class CliExtFieldReportElement : VisualElement { }

    /// <summary>Fixes from the fourth field report (Guildies, 0.36.0).</summary>
    public class FieldReport4Tests
    {
        private const string Folder = "Assets/CliExtFieldReport4Tests";

        [Serializable] private class Op { public string op; public string value; public string other; }
        [Serializable] private class OpList { public Op[] ops; }

        private static Op[] Read(string json) => JsonUtility.FromJson<OpList>("{\"ops\":" + OpsInput.StringifyValues(json) + "}").ops;

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void OpValues_WrittenAsJson_ArriveAsTheirText()
        {
            var ops = Read("[{\"op\":\"set\",\"value\":[[0, 1], [1, 0]]}, {\"op\":\"set\",\"value\":{\"x\":3,\"y\":2}}, {\"op\":\"set\",\"value\":120}, " +
                           "{\"op\":\"set\",\"value\":true}, {\"op\":\"set\",\"value\":\"[1,2,3]\"}, {\"op\":\"set\",\"other\":\"has \\\"value\\\": [9]\"}, {\"op\":\"set\",\"value\":null}]");
            Assert.AreEqual("[[0, 1], [1, 0]]", ops[0].value);
            Assert.AreEqual("{\"x\":3,\"y\":2}", ops[1].value);
            Assert.AreEqual("120", ops[2].value);
            Assert.AreEqual("true", ops[3].value);
            Assert.AreEqual("[1,2,3]", ops[4].value, "a string stays as it was");
            Assert.AreEqual("has \"value\": [9]", ops[5].other, "text inside another string is left alone");
            Assert.IsTrue(string.IsNullOrEmpty(ops[6].value));
        }

        [Test]
        public void OpValues_WithQuotesInsideJson_StayValid()
        {
            var ops = Read("[{\"op\":\"set\",\"value\":{\"name\":\"a \\\"b\\\"\"}}]");
            Assert.AreEqual("{\"name\":\"a \\\"b\\\"\"}", ops[0].value);
        }

        [Test]
        public void FailureLog_LeavesOutTheProjectsOwnExceptions()
        {
            string project = "UnityException: InitializeNavMeshPath is not allowed\n" +
                             "Game.EnemyBrain..ctor () (at Assets/Game/EnemyBrain.cs:12)\n" +
                             "UnityEngine.Object:Instantiate(Object)\n" +
                             "UnityCLIExtensions.Workflow.Something:Run () (at ./Library/PackageCache/x/Editor/A.cs:3)\n";
            string package = "NullReferenceException\nUnityCLIExtensions.VFX.VfxGraphOps:Apply (VfxOp) (at ./Library/PackageCache/x/Editor/B.cs:9)\n" +
                             "Game.Caller:Go () (at Assets/Game/Caller.cs:1)\n";
            Assert.IsTrue(FailureLog.ThrownByProjectCode(project));
            Assert.IsFalse(FailureLog.ThrownByProjectCode(package));
        }

        [Test]
        public void UxmlAdd_TakesAProjectElementByFullOrBareName()
        {
            Assert.AreEqual(typeof(CliExtFieldReportElement).FullName, UITKCommands.CustomElementName(typeof(CliExtFieldReportElement).FullName));
            Assert.AreEqual(typeof(CliExtFieldReportElement).FullName, UITKCommands.CustomElementName(nameof(CliExtFieldReportElement)));
            Assert.IsNull(UITKCommands.CustomElementName("Button"), "a built-in keeps its own name");
            Assert.IsNull(UITKCommands.CustomElementName("NoSuchElementAnywhere"));

            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtFieldReport4Tests");
            string path = $"{Folder}/Custom.uxml";
            File.WriteAllText(path, "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n    <ui:VisualElement name=\"root\" />\n</ui:UXML>\n");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var outcome = UITKCommands.EditFile(path, new[]
            {
                new UxmlOp { op = "add", selector = "#root", type = typeof(CliExtFieldReportElement).FullName, name = "full" },
                new UxmlOp { op = "add", selector = "#root", type = nameof(CliExtFieldReportElement), name = "bare" },
            });
            Assert.IsTrue(outcome.saved, outcome.error);
            string text = File.ReadAllText(path);
            StringAssert.Contains($"<{typeof(CliExtFieldReportElement).FullName} name=\"full\"", text);
            StringAssert.Contains($"<{typeof(CliExtFieldReportElement).FullName} name=\"bare\"", text);
        }

        [Test]
        public void QualitySettingsFile_IsNotBehindWhenNothingChanged()
        {
            var quality = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset").FirstOrDefault();
            Assert.IsNotNull(quality);
            Assert.IsFalse(UnityCLIExtensions.Project.ProjectSettingsCommands.SettingsFileIsBehind(quality, "ProjectSettings/QualitySettings.asset"),
                "the Editor's copy and the file agree after a save");
        }

        [Test]
        public void YamlBlocks_SplitsAUnityTextAssetByFileId()
        {
            string text = "%YAML 1.1\n--- !u!1 &100\nGameObject:\n  m_Name: A\n--- !u!114 &200\nMonoBehaviour:\n  m_Lens:\n    FieldOfView: 40\n";
            var blocks = HierarchySnapshot.YamlBlocks(text);
            CollectionAssert.AreEquivalent(new[] { "100", "200" }, blocks.Keys);
            CollectionAssert.Contains(blocks["200"], "    FieldOfView: 40");
        }

        [Test]
        public void ARefusedTestRun_IsReportedInsteadOfThePreviousRun()
        {
            string refused = TestRuner.LastRefusalForTest();
            try
            {
                UnityCLIExtensions.TestRunner.TestRuns.RecordRefusal("The Editor is compiling.");
                StringAssert.Contains("started nothing: The Editor is compiling.", UnityCLIExtensions.TestRunner.TestRuns.LastRefusal());
            }
            finally { TestRuner.Restore(refused); }
        }

        /// <summary>Keeps the project's own refusal marker as it was.</summary>
        private static class TestRuner
        {
            private static string File => Path.Combine(CliExtPaths.StateDirectory, "test-runs", "refused.txt");
            public static string LastRefusalForTest() => System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : null;
            public static void Restore(string text)
            {
                if (text == null) { if (System.IO.File.Exists(File)) System.IO.File.Delete(File); }
                else System.IO.File.WriteAllText(File, text);
            }
        }
    }
}
