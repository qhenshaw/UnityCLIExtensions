using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace UnityCLIExtensions
{
    /// <summary>
    /// <c>cliext.renderdoc</c>: GPU frame captures with RenderDoc from the command line. <c>status</c> says whether RenderDoc
    /// is installed and loaded in the Editor, <c>load</c> loads it, <c>capture</c> captures one frame of the Game or Scene
    /// view to a named .rdc, and <c>analyze</c> replays a capture headlessly in RenderDoc's own Python (qrenderdoc) into a
    /// report: each pass's GPU time, draws, triangles and targets, the shadow work, the most expensive draws and the
    /// overdraw of the geometry passes, with images.
    /// </summary>
    internal static class RenderDocCommands
    {
        private const string Group = "cliext.renderdoc";

        /// <summary>Where Unity's RenderDoc integration writes captures: %TEMP%\RenderDoc.</summary>
        internal static string CaptureFolder => Path.Combine(Path.GetTempPath(), "RenderDoc");

        /// <summary>qrenderdoc.exe: RENDERDOC_PATH (the file or its folder), then the default install folders, then PATH; null when none.</summary>
        internal static string FindReplayTool()
        {
            var candidates = new List<string>();
            string env = Environment.GetEnvironmentVariable("RENDERDOC_PATH");
            if (!string.IsNullOrWhiteSpace(env)) { candidates.Add(env); candidates.Add(Path.Combine(env, "qrenderdoc.exe")); candidates.Add(Path.Combine(env, "qrenderdoc")); }
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "RenderDoc", "qrenderdoc.exe"));
            candidates.Add("/usr/bin/qrenderdoc");
            candidates.Add("/usr/local/bin/qrenderdoc");
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                candidates.Add(Path.Combine(dir.Trim(), "qrenderdoc.exe"));
                candidates.Add(Path.Combine(dir.Trim(), "qrenderdoc"));
            }
            return candidates.FirstOrDefault(c => { try { return File.Exists(c); } catch { return false; } });
        }

        private static IEnumerable<FileInfo> Captures() =>
            Directory.Exists(CaptureFolder) ? new DirectoryInfo(CaptureFolder).GetFiles("*.rdc").OrderByDescending(f => f.LastWriteTimeUtc) : Enumerable.Empty<FileInfo>();

        private static object State() => new
        {
            supported = UnityEditorInternal.RenderDoc.IsSupported(),
            installed = UnityEditorInternal.RenderDoc.IsInstalled(),
            loaded = UnityEditorInternal.RenderDoc.IsLoaded(),
            graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
            gpu = SystemInfo.graphicsDeviceName,
            replayTool = FindReplayTool(),
            captureFolder = CaptureFolder,
            playMode = EditorApplication.isPlaying ? "playing" : "edit",
            recentCaptures = Captures().Take(5).Select(f => new { path = f.FullName, megabytes = Math.Round(f.Length / 1048576.0, 1), modified = f.LastWriteTime.ToString("s") }).ToArray()
        };

        [CliGroupCommand(Group, "Whether RenderDoc can capture here: supported by the graphics API, installed, loaded into the Editor; the qrenderdoc tool that analyze uses " +
                                "(RENDERDOC_PATH, the install folder or PATH), where captures go and the latest ones.",
            Name = "status", Tags = new[] { "cliext", "renderdoc", "profiling" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Status(CommandContext cmd)
        {
            cmd.Result.Write(State());
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Load RenderDoc into the Editor (as the Game view's Load RenderDoc does), which reloads the graphics device: the reply comes first, then the Editor reloads. " +
                                "Where the running Editor can't (status says supported: false, as on Direct3D 12), it exits 13 saying to restart the Editor with -load-renderdoc. " +
                                "Wait with Tools~/cliext-wait.ps1, then check cliext.renderdoc status. Exits 6 when it is already loaded, 13 when RenderDoc isn't installed or the graphics API can't be captured.",
            Name = "load", Tags = new[] { "cliext", "renderdoc", "profiling" }, Effect = CommandEffect.Destructive)]
        internal static ExitCode Load(CommandContext cmd)
        {
            if (UnityEditorInternal.RenderDoc.IsLoaded()) { cmd.Fail("RenderDoc is already loaded: capture with cliext.renderdoc capture."); return ExitCode.Failed; }
            if (!UnityEditorInternal.RenderDoc.IsInstalled())
            {
                cmd.Fail("RenderDoc isn't installed (https://renderdoc.org). Install it, then run cliext.renderdoc load again.");
                return ExitCode.NotFound;
            }
            if (!UnityEditorInternal.RenderDoc.IsSupported())
            {
                cmd.Fail($"This Editor can't load RenderDoc while it runs on {SystemInfo.graphicsDeviceType}: restart it with RenderDoc loaded from the start " +
                         "(unity projects open <project> --args -load-renderdoc), then cliext.renderdoc status shows loaded: true.");
                return ExitCode.NotFound;
            }
            // Loading recreates the graphics device and may reload the window layout: do it after this reply is sent.
            EditorDeferred.Run(UnityEditorInternal.RenderDoc.Load, timeoutSeconds: 10, label: "cliext.renderdoc load");
            cmd.Result.Write(new { loading = true, next = "Wait with Tools~/cliext-wait.ps1, then run cliext.renderdoc status (loaded: true)." });
            return ExitCode.Success;
        }

        private static EditorWindow ViewWindow(string view)
        {
            switch ((view ?? "game").Trim().ToLowerInvariant())
            {
                case "game":
                {
                    var type = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
                    return EditorWindow.GetWindow(type, false, null, false);
                }
                case "scene":
                    return SceneView.lastActiveSceneView ?? (SceneView.sceneViews.Count > 0 ? (SceneView)SceneView.sceneViews[0] : null);
                default:
                    throw new Animation.AnimUsageException($"--view '{view}': use game or scene.");
            }
        }

        [CliGroupCommand(Group, "Capture one frame of the Game view (--view game, the default; use Play mode for the running game) or the Scene view with RenderDoc, " +
                                "and save it to --output (a .rdc path; default: the capture in RenderDoc's folder). Returns the file, its size and what was on screen. " +
                                "Needs RenderDoc loaded (cliext.renderdoc load). Then read it with cliext.renderdoc analyze --capture <file>.",
            Name = "capture", Tags = new[] { "cliext", "renderdoc", "profiling" }, MainThreadRequired = true, Effect = CommandEffect.Destructive)]
        internal static async Task<ExitCode> Capture(
            CommandContext cmd,
            [CliArg("view", "game or scene")] string view = "game",
            [CliArg("output", "Where to save the .rdc (default: leave it in RenderDoc's capture folder)")] string output = "",
            [CliArg("timeout", "Seconds to wait for the capture file")] double timeoutInSeconds = 60)
        {
            cmd.Track();
            if (!UnityEditorInternal.RenderDoc.IsLoaded())
            {
                cmd.Result.Write(State());
                cmd.Fail(UnityEditorInternal.RenderDoc.IsInstalled()
                    ? "RenderDoc isn't loaded in this Editor: run cliext.renderdoc load (it reloads the graphics device; on Direct3D 12 it needs an Editor started with -load-renderdoc), then capture."
                    : "RenderDoc isn't installed (https://renderdoc.org).");
                return ExitCode.Failed;
            }
            EditorWindow window;
            try { window = ViewWindow(view); }
            catch (ArgumentException e) { cmd.Fail(e.Message); return ExitCode.InvalidUsage; }
            if (window == null) { cmd.Fail($"No {view} view is open to capture."); return ExitCode.NotFound; }

            var capture = typeof(UnityEditorInternal.RenderDoc).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "CaptureRenderDoc" && m.GetParameters().Length == 2);
            if (capture == null) { cmd.Fail("This Unity version has no RenderDoc.CaptureRenderDoc(window, ...) to call: capture from the Game view's RenderDoc button instead."); return ExitCode.Failed; }

            var before = new HashSet<string>(Captures().Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
            DateTime started = DateTime.UtcNow;
            try { capture.Invoke(null, new object[] { window, null }); }
            catch (TargetInvocationException e) { cmd.Fail($"RenderDoc's capture failed: {(e.InnerException ?? e).Message}"); return ExitCode.Failed; }

            // The file appears once RenderDoc has written the frame; wait until its size stops changing.
            var clock = Stopwatch.StartNew();
            FileInfo file = null;
            long lastSize = -1;
            int steady = 0;
            while (clock.Elapsed.TotalSeconds < Math.Max(1, timeoutInSeconds - 1))
            {
                cmd.CancellationToken.ThrowIfCancellationRequested();
                file ??= Captures().FirstOrDefault(f => !before.Contains(f.FullName) || f.LastWriteTimeUtc >= started.AddSeconds(-1));
                if (file != null)
                {
                    file.Refresh();
                    if (file.Length > 0 && file.Length == lastSize) { if (++steady >= 3) break; }
                    else steady = 0;
                    lastSize = file.Length;
                }
                window.Repaint();
                EditorApplication.QueuePlayerLoopUpdate();
                await Task.Delay(200);
            }
            if (file == null || steady < 3)
            {
                cmd.Result.Write(State());
                cmd.Fail($"No capture appeared in {CaptureFolder} within {clock.Elapsed.TotalSeconds:0} s. Make sure the {view} view is visible (not a hidden tab), then capture again.");
                return ExitCode.TimedOut;
            }

            string saved = file.FullName;
            if (!string.IsNullOrWhiteSpace(output))
            {
                string target = Path.GetFullPath(output.Trim());
                if (!target.EndsWith(".rdc", StringComparison.OrdinalIgnoreCase)) target += ".rdc";
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file.FullName, target, true);
                try { File.Delete(file.FullName); } catch (IOException) { }
                saved = target;
            }
            cmd.Result.Write(new
            {
                capture = saved,
                megabytes = Math.Round(new FileInfo(saved).Length / 1048576.0, 1),
                view = view.Trim().ToLowerInvariant(),
                playMode = EditorApplication.isPlaying ? "playing" : "edit",
                scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                next = $"unity command cliext.renderdoc analyze --capture \"{saved}\""
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Replay a .rdc headlessly in RenderDoc's own Python (qrenderdoc --python, run by this command) and report the frame: total GPU time, draws and triangles; " +
                                "each pass in order with its GPU time, draws, triangles and output targets; the shadow passes; the --top most expensive draws with their pass, shader, viewport and targets; " +
                                "and for the depth prepass, opaque and transparent passes the quad overdraw (mean, max, share of pixels shaded twice or more) with an overdraw image and the colour target. " +
                                "Writes report.json and the images to --out (default: a folder next to the capture). The capture must come from this machine's graphics API.",
            Name = "analyze", Tags = new[] { "cliext", "renderdoc", "profiling" }, Effect = CommandEffect.ReadOnly)]
        internal static async Task<ExitCode> Analyze(
            CommandContext cmd,
            [CliArg("capture", "The .rdc file (default: the newest in RenderDoc's capture folder)")] string capture = "",
            [CliArg("out", "Folder for report.json and the images (default: <capture>-report next to it)")] string outFolder = "",
            [CliArg("overdraw", "Measure quad overdraw and save images (slower)")] bool overdraw = true,
            [CliArg("top", "How many of the most expensive draws to list")] int top = 15,
            [CliArg("timeout", "Seconds to wait for the replay")] double timeoutInSeconds = 300)
        {
            cmd.Track();
            string rdc = string.IsNullOrWhiteSpace(capture) ? Captures().FirstOrDefault()?.FullName : Path.GetFullPath(capture.Trim());
            if (rdc == null) { cmd.Fail($"No capture given and none in {CaptureFolder}: capture one with cliext.renderdoc capture."); return ExitCode.NotFound; }
            if (!File.Exists(rdc)) { cmd.Fail($"No capture at '{rdc}'."); return ExitCode.NotFound; }
            string tool = FindReplayTool();
            if (tool == null) { cmd.Fail("Can't find qrenderdoc (RenderDoc's replay UI, whose Python runs the analysis): install RenderDoc, or set RENDERDOC_PATH to its folder."); return ExitCode.NotFound; }
            string script = CliExtPaths.PackageRoot is string root ? Path.Combine(root, "Tools~", "cliext-renderdoc-analyze.py") : null;
            if (script == null || !File.Exists(script)) { cmd.Fail("The package's Tools~/cliext-renderdoc-analyze.py is missing: reinstall the package."); return ExitCode.NotFound; }

            string dir = string.IsNullOrWhiteSpace(outFolder) ? Path.Combine(Path.GetDirectoryName(rdc), Path.GetFileNameWithoutExtension(rdc) + "-report") : Path.GetFullPath(outFolder.Trim());
            Directory.CreateDirectory(dir);
            string json = Path.Combine(dir, "report.json");
            if (File.Exists(json)) File.Delete(json);

            var info = new ProcessStartInfo(tool, $"--python \"{script}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.EnvironmentVariables["RD_CAP"] = rdc;
            info.EnvironmentVariables["RD_OUT"] = json;
            info.EnvironmentVariables["RD_OVERDRAW"] = overdraw ? "1" : "0";
            info.EnvironmentVariables["RD_TOP"] = Math.Max(0, top).ToString();
            var clock = Stopwatch.StartNew();
            using (var process = Process.Start(info))
            {
                if (process == null) { cmd.Fail($"Couldn't start {tool}."); return ExitCode.Failed; }
                process.OutputDataReceived += (_, __) => { };
                process.ErrorDataReceived += (_, __) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                while (!process.HasExited)
                {
                    if (clock.Elapsed.TotalSeconds >= Math.Max(1, timeoutInSeconds - 1))
                    {
                        try { process.Kill(); } catch { }
                        cmd.Fail($"qrenderdoc was still replaying after {clock.Elapsed.TotalSeconds:0} s; stopped it. Pass a larger --timeout, or --overdraw false.");
                        return ExitCode.TimedOut;
                    }
                    cmd.CancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(250);
                }
            }
            if (!File.Exists(json)) { cmd.Fail($"qrenderdoc exited without writing {json}: open the capture in RenderDoc to see why."); return ExitCode.Failed; }
            var report = JsonUtility.FromJson<RenderDocReport>(File.ReadAllText(json));
            if (report == null || !report.ok)
            {
                cmd.Result.Write(new { capture = rdc, report = json, error = report?.error });
                cmd.Fail($"The analysis failed: {report?.error ?? "unreadable report"}");
                return ExitCode.Failed;
            }
            cmd.Result.Write(new
            {
                capture = rdc,
                report = json,
                seconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
                report.api,
                report.frameGpuMs,
                report.frameDraws,
                report.frameTriangles,
                report.passSource,
                costliestPasses = report.passes.OrderByDescending(p => p.gpuMs).Take(8).Select(p => new { p.name, p.gpuMs, p.draws, p.triangles, p.targets }).ToArray(),
                passes = report.passes.Select(p => $"{p.gpuMs:0.000} ms  {p.draws} draws  {p.triangles} tris  {p.name}").ToArray(),
                shadows = report.shadows,
                topDraws = report.topDraws,
                overdraw = report.overdraw,
                notes = report.notes
            });
            return ExitCode.Success;
        }

        // The JSON cliext-renderdoc-analyze.py writes.
        [Serializable] internal class RenderDocReport
        {
            public bool ok;
            public string error, api, passSource;
            public float frameGpuMs;
            public int frameDraws;
            public long frameTriangles;
            public List<Pass> passes = new List<Pass>();
            public List<Pass> shadows = new List<Pass>();
            public List<Draw> topDraws = new List<Draw>();
            public List<Overdraw> overdraw = new List<Overdraw>();
            public List<string> notes = new List<string>();
        }

        [Serializable] internal class Pass { public string name; public int eventId; public float gpuMs; public int draws; public long triangles; public List<string> targets = new List<string>(); }
        [Serializable] internal class Draw { public int eventId; public float gpuMs; public string name, pass, shader, viewport, error; public long triangles; public List<string> targets = new List<string>(); }
        [Serializable] internal class Overdraw { public string pass, image, color; public int eventId; public float max, mean, shadedTwiceOrMore; }
    }
}
