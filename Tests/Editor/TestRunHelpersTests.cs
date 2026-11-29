using NUnit.Framework;
using UnityCLIExtensions.TestRunner;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace UnityCLIExtensions.Tests
{
    /// <summary>cliext.test run's handling of what a stopped or hung Play Mode run leaves behind.</summary>
    public class TestRunHelpersTests
    {
        [Test]
        public void LeftoverTestScene_IsTheTestRunnersUnsavedInitTestScene_Only()
        {
            Assert.IsTrue(TestRuns.IsLeftoverTestScene("Assets/InitTestScene102ee8f4-7687-4401-8383-28b290e9e0f4.unity"));
            Assert.IsTrue(TestRuns.IsLeftoverTestScene("Assets/InitTestScene638000000000000000.unity"));
            Assert.IsFalse(TestRuns.IsLeftoverTestScene("Assets/Scenes/InitTestScene.unity"), "A project scene of that name has no id.");
            Assert.IsFalse(TestRuns.IsLeftoverTestScene("Assets/Game/Scenes/Bootstrap.unity"));
            Assert.IsFalse(TestRuns.IsLeftoverTestScene(""));
        }

        [Test]
        public void RestoreStartScene_PutsBackOnlyWhatWasCleared_AndLeavesAStartSceneSetSince()
        {
            var before = EditorSceneManager.playModeStartScene;
            try
            {
                EditorSceneManager.playModeStartScene = null;
                SessionState.EraseString("CliExt.TestRuns.StartScene");
                TestRuns.RestoreStartScene();
                Assert.IsNull(EditorSceneManager.playModeStartScene, "Nothing was cleared, so nothing comes back.");

                string any = AssetDatabase.GUIDToAssetPath(AssetDatabase.FindAssets("t:SceneAsset", new[] { "Assets" })[0]);
                SessionState.SetString("CliExt.TestRuns.StartScene", any);
                TestRuns.RestoreStartScene();
                Assert.AreEqual(any, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                Assert.AreEqual("", SessionState.GetString("CliExt.TestRuns.StartScene", ""), "Restored once.");
            }
            finally
            {
                SessionState.EraseString("CliExt.TestRuns.StartScene");
                EditorSceneManager.playModeStartScene = before;
            }
        }
    }
}
