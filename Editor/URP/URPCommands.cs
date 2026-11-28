using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Pipeline.Commands;
using UnityCLIExtensions.Animation;
using UnityEditor;

namespace UnityCLIExtensions.URP
{
    /// <summary>
    /// <c>cliext.urp</c>: a URP renderer's features (list, add with field values, change, remove) without the renderer's Inspector.
    /// </summary>
    internal static class URPCommands
    {
        private const string Group = "cliext.urp";
        private const string RendererArg = "The renderer asset (Universal Renderer Data) or a URP asset (its default renderer), by path or GUID. Default: the active URP asset's default renderer";

        [CliGroupCommand(Group, "A URP renderer's features in order: index, name, type, active and serialized fields. Default renderer: the active URP asset's default one. " +
                                "Also lists the feature classes that can be added (available).",
            Name = "renderer_features", Tags = new[] { "cliext", "urp" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(
            CommandContext cmd,
            [CliArg("renderer", RendererArg)] string renderer = "")
        {
            try
            {
                var data = RendererFeatures.Renderer(renderer);
                var features = RendererFeatures.Features(data);
                cmd.Result.Write(new
                {
                    renderer = AssetDatabase.GetAssetPath(data),
                    features = features.Select((f, i) => RendererFeatures.Describe(f, i)).ToList(),
                    available = TypeCache.GetTypesDerivedFrom<UnityEngine.Rendering.Universal.ScriptableRendererFeature>()
                        .Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition).Select(t => t.FullName).OrderBy(x => x).ToList(),
                });
                return ExitCode.Success;
            }
            catch (ArgumentException e) { cmd.Fail(e.Message); return AnimationErrors.Exit(e); }
        }

        [CliGroupCommand(Group, "Add a renderer feature to a URP renderer as the Inspector's Add Renderer Feature does (a sub-asset, listed in m_RendererFeatures and m_RendererFeatureMap), " +
                                "set its serialized fields and save. --set takes field=value pairs separated by ';' (an asset field takes a path, an enum its name; m_ may be left off). " +
                                "Fails, adding nothing, on an unknown class (with the ones that exist) or field (with the ones it has). A name already taken gets a number.",
            Name = "add_renderer_feature", Tags = new[] { "cliext", "urp" }, Effect = CommandEffect.Destructive)]
        internal static ExitCode Add(
            CommandContext cmd,
            [CliArg("type", "The ScriptableRendererFeature class (name or full name), e.g. FullScreenPassRendererFeature", Required = true)] string type,
            [CliArg("renderer", RendererArg)] string renderer = "",
            [CliArg("name", "The feature's name (default: the class name)")] string name = "",
            [CliArg("set", "Serialized field values: field=value;field=value")] string set = "",
            [CliArg("active", "true (default) or false: whether the feature is on")] string active = "true")
        {
            try
            {
                var data = RendererFeatures.Renderer(renderer);
                var featureType = RendererFeatures.FindFeatureType(type);
                if (!bool.TryParse((active ?? "true").Trim(), out bool on)) throw new AnimUsageException($"--active takes true or false, not '{active}'.");
                var feature = RendererFeatures.Add(data, featureType, name, set, on, out List<string> done);
                int index = RendererFeatures.Features(data).IndexOf(feature);
                cmd.Result.Write(new { renderer = AssetDatabase.GetAssetPath(data), added = RendererFeatures.Describe(feature, index), set = done });
                return ExitCode.Success;
            }
            catch (ArgumentException e) { cmd.Fail(e.Message); return AnimationErrors.Exit(e); }
        }

        [CliGroupCommand(Group, "Change a renderer feature: its serialized fields (--set field=value;...), --active true|false, or --name. Saves the renderer and returns the feature as it is now.",
            Name = "set_renderer_feature", Tags = new[] { "cliext", "urp" }, Effect = CommandEffect.Destructive)]
        internal static ExitCode Set(
            CommandContext cmd,
            [CliArg("feature", "The feature's name or index (see renderer_features)", Required = true)] string feature,
            [CliArg("renderer", RendererArg)] string renderer = "",
            [CliArg("set", "Serialized field values: field=value;field=value")] string set = "",
            [CliArg("active", "true or false (default: unchanged)")] string active = "",
            [CliArg("name", "A new name (default: unchanged)")] string name = "")
        {
            try
            {
                var data = RendererFeatures.Renderer(renderer);
                int index = RendererFeatures.IndexOf(data, feature);
                var f = RendererFeatures.Set(data, index, set, active, name, out List<string> done);
                cmd.Result.Write(new { renderer = AssetDatabase.GetAssetPath(data), feature = RendererFeatures.Describe(f, index), set = done });
                return ExitCode.Success;
            }
            catch (ArgumentException e) { cmd.Fail(e.Message); return AnimationErrors.Exit(e); }
        }

        [CliGroupCommand(Group, "Remove a renderer feature (its list entries and its sub-asset) from a URP renderer and save. A missing-script entry is removed by its index.",
            Name = "remove_renderer_feature", Tags = new[] { "cliext", "urp" }, Effect = CommandEffect.Destructive)]
        internal static ExitCode Remove(
            CommandContext cmd,
            [CliArg("feature", "The feature's name or index (see renderer_features)", Required = true)] string feature,
            [CliArg("renderer", RendererArg)] string renderer = "")
        {
            try
            {
                var data = RendererFeatures.Renderer(renderer);
                int index = RendererFeatures.IndexOf(data, feature);
                string removed = RendererFeatures.Remove(data, index);
                cmd.Result.Write(new { renderer = AssetDatabase.GetAssetPath(data), removed, index, remaining = RendererFeatures.Features(data).Count });
                return ExitCode.Success;
            }
            catch (ArgumentException e) { cmd.Fail(e.Message); return AnimationErrors.Exit(e); }
        }
    }
}
