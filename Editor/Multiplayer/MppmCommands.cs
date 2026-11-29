using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using UnityEditor;

namespace UnityCLIExtensions.Multiplayer
{
    /// <summary>
    /// <c>cliext.mppm</c>: Multiplayer Play Mode's virtual players (list, activate, deactivate) without its window.
    /// MPPM has no public API for this, so it goes through the Editor's MultiplayerModule by reflection
    /// (MultiplayerPlaymode.Players, UnityPlayer.Activate/Deactivate/PlayerState) and says so plainly when that changes.
    /// </summary>
    internal static class MppmCommands
    {
        private const string Group = "cliext.mppm";
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private const string PlayerArg = "The player: its number (1 is the main Editor, 2 to 4 are virtual players) or its name (see cliext.mppm players)";

        /// <summary>A reflection failure: the module or a member isn't there (no MPPM, or another Unity version).</summary>
        private sealed class MppmMissingException : Exception { public MppmMissingException(string m) : base(m) { } }

        private static Type PlaymodeType()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "UnityEditor.MultiplayerModule");
            var t = asm?.GetType("Unity.Multiplayer.PlayMode.Editor.MultiplayerPlaymode");
            if (t == null) throw new MppmMissingException("This Editor has no Multiplayer Play Mode (UnityEditor.MultiplayerModule). It needs Unity 6 with the com.unity.multiplayer.playmode package.");
            return t;
        }

        private static object Member(object target, Type type, string name)
        {
            var p = type.GetProperty(name, Any);
            if (p == null) throw new MppmMissingException($"Multiplayer Play Mode has no {type.Name}.{name} in this Unity version: cliext.mppm can't drive it. Use the Multiplayer Play Mode window (Window > Multiplayer > Multiplayer Play Mode).");
            return p.GetValue(target);
        }

        /// <summary>The players, main Editor first; throws when MPPM isn't set up in this project.</summary>
        private static List<object> Players()
        {
            var t = PlaymodeType();
            bool ready = Member(null, t, "IsVirtualProjectWorkflowInitialized") is bool b && b;
            var players = Member(null, t, "Players") as Array;
            if (!ready || players == null)
                throw new MppmMissingException("Multiplayer Play Mode isn't set up in this project: add the package (unity command package add, com.unity.multiplayer.playmode), " +
                                               "wait for the import (cliext.wait idle), then run cliext.mppm players again.");
            return players.Cast<object>().Where(p => p != null).ToList();
        }

        private static string Text(object player, string member) => Member(player, player.GetType(), member)?.ToString();

        private static object Describe(object player, int index) => new
        {
            number = index + 1,
            name = Text(player, "Name"),
            type = Text(player, "Type"),
            state = Text(player, "PlayerState"),
            role = Text(player, "Role"),
            tags = Member(player, player.GetType(), "Tags") as string[] ?? new string[0],
        };

        private static int Find(List<object> players, string player)
        {
            string p = (player ?? "").Trim();
            if (p.Length == 0) throw new ArgumentException("--player is required: a number (2 to 4 for virtual players) or a name.");
            if (int.TryParse(p, out int n))
            {
                if (n >= 1 && n <= players.Count) return n - 1;
                throw new ArgumentException($"There are {players.Count} players: --player takes 1 to {players.Count} (1 is the main Editor).");
            }
            for (int i = 0; i < players.Count; i++)
                if (string.Equals(Text(players[i], "Name"), p, StringComparison.OrdinalIgnoreCase)) return i;
            throw new ArgumentException($"No player '{p}'. Players: {string.Join(", ", players.Select((x, i) => $"{i + 1} {Text(x, "Name")}"))}.");
        }

        [CliGroupCommand(Group, "Multiplayer Play Mode's players: number (1 is the main Editor, 2 to 4 virtual players), name, type, state (NotLaunched, Launching, Launched, UnexpectedlyStopped), role and tags. " +
                                "Exit 13 when the project doesn't have Multiplayer Play Mode set up.",
            Name = "players", Tags = new[] { "cliext", "multiplayer" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(CommandContext cmd)
        {
            try
            {
                var players = Players();
                foreach (var r in players.Select((p, i) => Describe(p, i))) cmd.Result.WriteRecord(r);
                return ExitCode.Success;
            }
            catch (MppmMissingException e) { cmd.Fail(e.Message); return ExitCode.NotFound; }
        }

        [CliGroupCommand(Group, "Activate a virtual player, as its checkbox in the Multiplayer Play Mode window does: it opens a clone Editor of the project, which then enters and leaves Play mode with the main one. " +
                                "--wait true (default) waits until it is Launched. Fails on compile errors (a clone can't start then). Exit 13 without Multiplayer Play Mode, 2 for a bad --player, 14 when it doesn't launch in --timeout.",
            Name = "activate", Tags = new[] { "cliext", "multiplayer" }, MainThreadRequired = true, Effect = CommandEffect.Destructive)]
        internal static Task<ExitCode> Activate(
            CommandContext cmd,
            [CliArg("player", PlayerArg, Required = true)] string player,
            [CliArg("wait", "Wait until the player is Launched")] bool wait = true,
            [CliArg("timeout", "Seconds to wait")] double timeoutInSeconds = 180)
            => Switch(cmd, player, true, wait, timeoutInSeconds);

        [CliGroupCommand(Group, "Deactivate a virtual player, as unticking it in the Multiplayer Play Mode window does: its clone Editor closes. --wait true (default) waits until it is NotLaunched. " +
                                "Exit 13 without Multiplayer Play Mode, 2 for a bad --player or the main Editor, 14 when it doesn't stop in --timeout.",
            Name = "deactivate", Tags = new[] { "cliext", "multiplayer" }, MainThreadRequired = true, Effect = CommandEffect.Destructive)]
        internal static Task<ExitCode> Deactivate(
            CommandContext cmd,
            [CliArg("player", PlayerArg, Required = true)] string player,
            [CliArg("wait", "Wait until the player is NotLaunched")] bool wait = true,
            [CliArg("timeout", "Seconds to wait")] double timeoutInSeconds = 60)
            => Switch(cmd, player, false, wait, timeoutInSeconds);

        private static async Task<ExitCode> Switch(CommandContext cmd, string player, bool on, bool wait, double timeoutInSeconds)
        {
            cmd.Track();
            try
            {
                var players = Players();
                int index;
                try { index = Find(players, player); }
                catch (ArgumentException e) { cmd.Fail(e.Message); return ExitCode.InvalidUsage; }
                var p = players[index];
                string name = Text(p, "Name");
                if (Text(p, "Type") == "Main") { cmd.Fail($"Player {index + 1} ({name}) is the main Editor: pick a virtual player (2 to {players.Count})."); return ExitCode.InvalidUsage; }
                if (on && EditorUtility.scriptCompilationFailed) { cmd.Fail("The project has compile errors, so a virtual player can't start: fix them first (cliext.compile diagnostics)."); return ExitCode.Failed; }

                string target = on ? "Launched" : "NotLaunched";
                string before = Text(p, "PlayerState");
                bool already = on ? before == "Launched" || before == "Launching" : before == "NotLaunched";
                if (!already)
                {
                    var method = p.GetType().GetMethod(on ? "Activate" : "Deactivate", Any);
                    if (method == null) throw new MppmMissingException($"Multiplayer Play Mode has no UnityPlayer.{(on ? "Activate" : "Deactivate")} in this Unity version. Use the Multiplayer Play Mode window.");
                    var args = on ? new object[] { null, new List<string>() } : new object[] { null };
                    bool ok = method.Invoke(p, args) is bool r && r;
                    string error = args[0]?.ToString();
                    if (!ok || (error != null && error != "None"))
                    {
                        string why = error == "CompileErrors" ? "the project has compile errors (cliext.compile diagnostics)"
                            : error == "CouldNotGetOrCreate" ? "Unity couldn't make the player's clone project (look in Library/VP and the console)"
                            : $"Multiplayer Play Mode said {error ?? "no"}";
                        cmd.Fail($"{(on ? "Activating" : "Deactivating")} {name} failed: {why}.");
                        return ExitCode.Failed;
                    }
                }

                var clock = Stopwatch.StartNew();
                string state = Text(p, "PlayerState");
                while (wait && state != target)
                {
                    if (on && state == "UnexpectedlyStopped" && clock.Elapsed.TotalSeconds > 2)
                    {
                        cmd.Result.Write(Describe(p, index));
                        cmd.Fail($"{name} stopped while launching (UnexpectedlyStopped). Its clone Editor's log is in Library/VP/<clone>/Logs.");
                        return ExitCode.Failed;
                    }
                    if (clock.Elapsed.TotalSeconds >= Math.Max(1, timeoutInSeconds - 1))
                    {
                        cmd.Result.Write(Describe(p, index));
                        cmd.Fail($"{name} was still {state} after {clock.Elapsed.TotalSeconds:0} s. A clone Editor can take minutes the first time (it imports the project).");
                        return ExitCode.TimedOut;
                    }
                    cmd.CancellationToken.ThrowIfCancellationRequested();
                    EditorApplication.QueuePlayerLoopUpdate();
                    await Task.Delay(500);
                    state = Text(p, "PlayerState");
                }
                cmd.Result.Write(new { player = Describe(p, index), before, already, waitedMs = (long)clock.Elapsed.TotalMilliseconds });
                return ExitCode.Success;
            }
            catch (MppmMissingException e) { cmd.Fail(e.Message); return ExitCode.NotFound; }
            catch (TargetInvocationException e) { cmd.Fail($"Multiplayer Play Mode threw: {e.InnerException?.Message ?? e.Message}"); return ExitCode.Failed; }
        }
    }
}
