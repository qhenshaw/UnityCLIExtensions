using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace UnityCLIExtensions.TestRunner
{
    /// <summary>One test run's outcome, as saved in <c>Library/CLIExtensions/test-runs/&lt;run id&gt;.json</c>.</summary>
    [Serializable]
    public class TestRunRecord
    {
        public string runId;
        /// <summary>started, running, completed, failed (a test failed) or error (the run itself broke).</summary>
        public string status;
        public string mode;
        public string filter;
        public string filterType;
        public string startedUtc;
        public string finishedUtc;
        public int matched;
        public int total;
        public int passed;
        public int failed;
        public int skipped;
        public int inconclusive;
        public double durationSeconds;
        /// <summary>The Play Mode start scene (EditorSceneManager.playModeStartScene) cleared for this run and put back after it, or empty.</summary>
        public string startSceneCleared;
        public List<TestFailure> failures = new List<TestFailure>();
    }

    [Serializable]
    public class TestFailure
    {
        public string fullName;
        public string result;
        public string message;
        public string stackTrace;
    }

    /// <summary>
    /// Starts test runs with the Test Framework API and records each run's own result, so a reader never mistakes the
    /// previous run's status for the new one's, and a filter that matches nothing fails instead of passing. The
    /// callbacks are registered on every domain load, so a Play Mode run's result is recorded after its reload.
    /// </summary>
    [InitializeOnLoad]
    public static class TestRuns
    {
        private static readonly Recorder s_Recorder = new Recorder();

        static TestRuns()
        {
            TestRunnerApi.RegisterTestCallback(s_Recorder);
            // A start scene cleared for a run that has since ended (the Editor reloaded before RunFinished put it back).
            if (!string.IsNullOrEmpty(SessionState.GetString(StartSceneKey, "")))
            {
                var latest = Load(LatestRunId);
                if (latest == null || (latest.status != "started" && latest.status != "running")) EditorApplication.delayCall += RestoreStartScene;
            }
        }

        private const string StartSceneKey = "CliExt.TestRuns.StartScene";

        /// <summary>
        /// Clears EditorSceneManager.playModeStartScene for a Play Mode run: the Test Runner enters Play mode in its own
        /// scene, and a start scene would replace it, so no test runs and the run never leaves "started". Returns the
        /// scene's path (put back by RestoreStartScene when the run ends), or null when none is set.
        /// </summary>
        private static string ClearStartScene()
        {
            var start = EditorSceneManager.playModeStartScene;
            if (start == null) return null;
            string path = AssetDatabase.GetAssetPath(start);
            SessionState.SetString(StartSceneKey, path);
            EditorSceneManager.playModeStartScene = null;
            return path;
        }

        public static void RestoreStartScene()
        {
            string path = SessionState.GetString(StartSceneKey, "");
            if (string.IsNullOrEmpty(path)) return;
            SessionState.EraseString(StartSceneKey);
            // Project code may already have set it again (an [InitializeOnLoad] that sets it on every reload); leave that.
            if (EditorSceneManager.playModeStartScene != null) return;
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            if (scene != null) EditorSceneManager.playModeStartScene = scene;
        }

        /// <summary>
        /// Closes the Test Runner's own InitTestScene&lt;guid&gt;.unity left open (unsaved, never on disk) by a run that
        /// was stopped or hung. It holds nothing of the project's, and the dirty-scene check would otherwise refuse
        /// every run. Returns the scenes discarded.
        /// </summary>
        public static List<string> DiscardLeftoverTestScenes()
        {
            var leftovers = new List<UnityEngine.SceneManagement.Scene>();
            for (int i = 0; i < EditorSceneManager.sceneCount; i++)
            {
                var s = EditorSceneManager.GetSceneAt(i);
                if (IsLeftoverTestScene(s.path)) leftovers.Add(s);
            }
            if (leftovers.Count == 0) return new List<string>();
            var names = leftovers.Select(s => s.path).ToList();
            if (leftovers.Count >= EditorSceneManager.sceneCount)
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            else
                foreach (var s in leftovers) EditorSceneManager.CloseScene(s, true);
            return names;
        }

        public static bool IsLeftoverTestScene(string path) =>
            !string.IsNullOrEmpty(path) && System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^InitTestScene[0-9a-fA-F-]{8,}\.unity$") && !File.Exists(path);

        private static string Folder
        {
            get
            {
                string dir = Path.Combine(CliExtPaths.StateDirectory, "test-runs");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string CurrentFile => Path.Combine(Folder, "current.txt");
        private static string FileFor(string runId) => Path.Combine(Folder, runId + ".json");

        public static TestRunRecord Load(string runId)
        {
            if (string.IsNullOrEmpty(runId)) runId = LatestRunId;
            if (string.IsNullOrEmpty(runId)) return null;
            string file = FileFor(runId);
            try { return File.Exists(file) ? JsonUtility.FromJson<TestRunRecord>(File.ReadAllText(file)) : null; }
            catch (IOException) { return null; }
        }

        /// <summary>The run started last (by this package), or null.</summary>
        public static string LatestRunId => File.Exists(CurrentFile) ? File.ReadAllText(CurrentFile).Trim() : null;

        /// <summary>
        /// The latest run when it is still going (started or running) and the Editor can still be running it: a Play
        /// Mode run while Play mode is on, an Edit Mode run started in this Editor session. Null otherwise, so a run left
        /// "started" by a crashed Editor doesn't count.
        /// </summary>
        public static TestRunRecord Active()
        {
            var latest = Load(LatestRunId);
            if (latest == null || (latest.status != "started" && latest.status != "running")) return null;
            if (latest.mode == "play") return EditorApplication.isPlayingOrWillChangePlaymode ? latest : null;
            return SessionState.GetString(ActiveEditRunKey, "") == latest.runId ? latest : null;
        }

        private const string ActiveEditRunKey = "CliExt.TestRuns.ActiveEditRun";

        private static string RefusedFile => Path.Combine(Folder, "refused.txt");

        /// <summary>
        /// Records that the last <c>cliext.test run</c> started nothing, so <c>cliext.test result</c> without a run id
        /// says so instead of showing the run before it as if it were the new one. Cleared by the next run that starts.
        /// </summary>
        public static void RecordRefusal(string reason)
        {
            try { File.WriteAllText(RefusedFile, DateTime.UtcNow.ToString("o") + "\n" + (reason ?? "").Replace("\r", " ").Replace("\n", " ")); }
            catch (IOException) { }
        }

        /// <summary>When the last cliext.test run was refused, after the latest run that started: its time and reason; else null.</summary>
        public static string LastRefusal()
        {
            try
            {
                if (!File.Exists(RefusedFile)) return null;
                string[] lines = File.ReadAllText(RefusedFile).Split(new[] { '\n' }, 2);
                if (lines.Length < 2) return null;
                return $"the last cliext.test run (at {lines[0].Trim()}) started nothing: {lines[1].Trim()}";
            }
            catch (IOException) { return null; }
        }

        private static void ClearRefusal()
        {
            try { if (File.Exists(RefusedFile)) File.Delete(RefusedFile); }
            catch (IOException) { }
        }

        private static void Save(TestRunRecord record)
        {
            try { File.WriteAllText(FileFor(record.runId), JsonUtility.ToJson(record, true)); }
            catch (IOException e) { Debug.LogWarning($"[CLI Extensions] Could not save test run {record.runId}: {e.Message}"); }
        }

        // ---------------------------------------------------------------------------------------------------------
        // Choosing tests

        /// <summary>Test cases (leaves) of <paramref name="root"/> that match the filter.</summary>
        public static List<ITestAdaptor> Match(ITestAdaptor root, string filter, string filterType)
        {
            var leaves = new List<ITestAdaptor>();
            void Walk(ITestAdaptor t) { if (t.HasChildren) foreach (var c in t.Children) Walk(c); else if (!t.IsSuite) leaves.Add(t); }
            Walk(root);

            string type = (filterType ?? "name").Trim().ToLowerInvariant();
            var alternatives = Alternatives(filter);
            if (alternatives.Count == 0) return leaves;
            switch (type)
            {
                case "name":
                    return leaves.Where(t => alternatives.Any(f => t.FullName.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                case "exact":
                    return leaves.Where(t => alternatives.Any(f => string.Equals(t.FullName, f, StringComparison.Ordinal))).ToList();
                case "assembly":
                {
                    var names = alternatives.Select(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? f.Substring(0, f.Length - 4) : f).ToList();
                    return leaves.Where(t => names.Any(n => string.Equals(AssemblyOf(t), n, StringComparison.OrdinalIgnoreCase))).ToList();
                }
                case "category":
                    return leaves.Where(t => Ancestry(t).Any(a => a.Categories != null && a.Categories.Any(c => alternatives.Any(f => string.Equals(c, f, StringComparison.OrdinalIgnoreCase))))).ToList();
                default:
                    throw new ArgumentException($"Unknown filter type '{filterType}': use name (part of the full name), exact, assembly or category.");
            }
        }

        /// <summary>
        /// A filter's alternatives: "A|B" and "A,B" match either (agents write both, as for Unity's -testFilter). A comma
        /// inside a test case's arguments ("Fixture.Test(1,2)") doesn't split: with a '(' in the filter only '|' does.
        /// </summary>
        public static List<string> Alternatives(string filter)
        {
            string f = (filter ?? "").Trim();
            if (f.Length == 0) return new List<string>();
            char[] separators = f.IndexOf('(') >= 0 ? new[] { '|' } : new[] { '|', ',' };
            return f.Split(separators).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        }

        private static IEnumerable<ITestAdaptor> Ancestry(ITestAdaptor t)
        {
            for (var a = t; a != null; a = a.Parent) yield return a;
        }

        public static string AssemblyOf(ITestAdaptor t)
        {
            var asm = Ancestry(t).FirstOrDefault(a => a.IsTestAssembly);
            if (asm == null) return null;
            string n = asm.Name;
            return n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
        }

        /// <summary>Open scenes with unsaved changes: the Test Runner would stop at a save prompt for them.</summary>
        public static List<string> DirtyScenes()
        {
            var dirty = new List<string>();
            for (int i = 0; i < EditorSceneManager.sceneCount; i++)
            {
                var s = EditorSceneManager.GetSceneAt(i);
                if (s.isDirty) dirty.Add(string.IsNullOrEmpty(s.path) ? "Untitled" : s.path);
            }
            return dirty;
        }

        /// <summary>Starts a run of <paramref name="tests"/>. Returns its record (status "started").</summary>
        public static TestRunRecord Start(TestMode mode, IReadOnlyCollection<ITestAdaptor> tests, string filter, string filterType)
        {
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();
            var settings = new ExecutionSettings(new Filter { testMode = mode, testNames = tests.Select(t => t.FullName).Distinct().ToArray() });
            var record = new TestRunRecord
            {
                status = "started",
                mode = mode == TestMode.PlayMode ? "play" : "edit",
                filter = filter,
                filterType = filterType,
                startedUtc = DateTime.UtcNow.ToString("o"),
                matched = tests.Count
            };
            if (mode == TestMode.PlayMode) record.startSceneCleared = ClearStartScene() ?? "";
            // The id is known only once Execute returns, but callbacks can fire inside it: keep the record pending.
            s_Recorder.pending = record;
            string runId;
            try { runId = api.Execute(settings); }
            catch { s_Recorder.pending = null; RestoreStartScene(); throw; }
            record.runId = runId;
            s_Recorder.pending = null;
            Save(record);
            File.WriteAllText(CurrentFile, runId);
            if (mode == TestMode.EditMode) SessionState.SetString(ActiveEditRunKey, runId);
            ClearRefusal();
            PruneRecords(KeepRecords);
            return Load(runId) ?? record;
        }

        /// <summary>How many run records <see cref="PruneRecords"/> keeps.</summary>
        public const int KeepRecords = 100;

        /// <summary>Deletes all but the newest <paramref name="keep"/> run records (the latest run's is always kept). Returns how many it deleted.</summary>
        public static int PruneRecords(int keep)
        {
            try
            {
                string latest = LatestRunId;
                var old = new DirectoryInfo(Folder).GetFiles("*.json")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(Math.Max(1, keep))
                    .Where(f => Path.GetFileNameWithoutExtension(f.Name) != latest)
                    .ToList();
                foreach (var f in old) f.Delete();
                return old.Count;
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        // ---------------------------------------------------------------------------------------------------------

        private sealed class Recorder : ICallbacks
        {
            public TestRunRecord pending;

            private TestRunRecord Current()
            {
                if (pending != null) return pending;
                return Load(LatestRunId);
            }

            public void RunStarted(ITestAdaptor testsToRun)
            {
                var record = Current();
                if (record == null) return;
                record.status = "running";
                if (record.runId != null) Save(record);
            }

            public void RunFinished(ITestResultAdaptor result)
            {
                RestoreStartScene();
                var record = Current();
                if (record == null || record.status == "completed" || record.status == "failed") return;
                record.finishedUtc = DateTime.UtcNow.ToString("o");
                record.passed = result.PassCount;
                record.failed = result.FailCount;
                record.skipped = result.SkipCount;
                record.inconclusive = result.InconclusiveCount;
                record.total = record.passed + record.failed + record.skipped + record.inconclusive;
                record.durationSeconds = result.Duration;
                record.failures.Clear();
                void Walk(ITestResultAdaptor r)
                {
                    if (r.HasChildren) { foreach (var c in r.Children) Walk(c); return; }
                    if (r.TestStatus == TestStatus.Failed || r.TestStatus == TestStatus.Inconclusive)
                        record.failures.Add(new TestFailure
                        {
                            fullName = r.FullName,
                            result = r.TestStatus.ToString(),
                            message = Clip(r.Message, 1000),
                            stackTrace = Clip(r.StackTrace, 1500)
                        });
                }
                Walk(result);
                record.status = record.failed > 0 || record.inconclusive > 0 ? "failed" : "completed";
                if (record.runId != null) Save(record);
            }

            public void TestStarted(ITestAdaptor test) { }
            public void TestFinished(ITestResultAdaptor result) { }

            private static string Clip(string s, int max) => s == null ? null : s.Length <= max ? s.Trim() : s.Substring(0, max) + "…";
        }
    }
}
