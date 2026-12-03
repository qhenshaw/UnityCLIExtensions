using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.VFX;
using UnityEngine;
using UnityEngine.VFX;

namespace UnityCLIExtensions.VFX
{
    /// <summary>
    /// A VFX Graph's asset-level settings, the ones its asset Inspector shows above the graph: culling, update mode,
    /// pre-warm, the initial event, motion vectors and instancing. They live on the VisualEffectResource
    /// (<c>m_Infos</c>), not on any model of the graph.
    /// </summary>
    internal static class VfxAssetSettings
    {
        private sealed class Entry
        {
            public string name, path, help;
            public Type type;
        }

        private static readonly Entry[] s_Entries =
        {
            new Entry { name = "cullingFlags", path = "m_Infos.m_CullingFlags", type = typeof(VFXCullingFlags),
                        help = "CullDefault (recompute bounds and simulate only when visible), CullSimulation (always recompute bounds, simulate when visible), CullNone (always simulate: for an effect that must already be running when it comes into view)" },
            new Entry { name = "updateMode", path = "m_Infos.m_UpdateMode", type = typeof(VFXUpdateMode),
                        help = "FixedDeltaTime, DeltaTime, IgnoreTimeScale, ExactFixedTimeStep (flags: \"DeltaTime, IgnoreTimeScale\")" },
            new Entry { name = "preWarmDeltaTime", path = "m_Infos.m_PreWarmDeltaTime", type = typeof(float), help = "seconds per pre-warm step" },
            new Entry { name = "preWarmStepCount", path = "m_Infos.m_PreWarmStepCount", type = typeof(uint), help = "pre-warm steps (0: none)" },
            new Entry { name = "initialEventName", path = "m_Infos.m_InitialEventName", type = typeof(string), help = "the event sent when the effect starts (default OnPlay; empty: none)" },
            new Entry { name = "motionVectors", path = "m_Infos.m_RendererSettings.motionVectorGenerationMode", type = typeof(MotionVectorGenerationMode), help = "Camera, Object, ForceNoMotion" },
            new Entry { name = "instancingMode", path = "m_Infos.m_InstancingMode", type = typeof(VFXInstancingMode), help = "Disabled, Automatic, Custom" },
            new Entry { name = "instancingCapacity", path = "m_Infos.m_InstancingCapacity", type = typeof(uint), help = "instances per batch, for Custom" },
        };

        internal static IEnumerable<string> Names => s_Entries.Select(e => e.name).Concat(new[] { "preWarmTotalTime" });

        private static SerializedObject Serialized(VisualEffectResource resource) => new SerializedObject(resource);

        private static object Read(SerializedProperty p, Type type)
        {
            if (type == typeof(float)) return p.floatValue;
            if (type == typeof(uint)) return p.uintValue;
            if (type == typeof(string)) return p.stringValue;
            if (type.IsEnum) return Enum.ToObject(type, p.intValue);
            return p.intValue;
        }

        /// <summary>The settings as name → value text, with preWarmTotalTime (delta time × steps) for convenience.</summary>
        internal static Dictionary<string, string> Describe(VisualEffectResource resource)
        {
            var so = Serialized(resource);
            var result = new Dictionary<string, string>();
            foreach (var e in s_Entries)
            {
                var p = so.FindProperty(e.path);
                if (p == null) continue;
                result[e.name] = ValueText.Format(Read(p, e.type));
            }
            var dt = so.FindProperty("m_Infos.m_PreWarmDeltaTime");
            var steps = so.FindProperty("m_Infos.m_PreWarmStepCount");
            if (dt != null && steps != null) result["preWarmTotalTime"] = (dt.floatValue * steps.uintValue).ToString("0.###", CultureInfo.InvariantCulture);
            return result;
        }

        /// <summary>
        /// Applies "name=value;name=value" to the resource (all checked before any is written). Returns the changes as
        /// "name: old -> new". preWarmTotalTime sets the step count from the delta time (default 0.05 s when it is 0).
        /// </summary>
        internal static List<string> Apply(VisualEffectResource resource, string assignments)
        {
            var so = Serialized(resource);
            var pairs = new List<(Entry entry, string text)>();
            string totalTime = null;
            foreach (string part in (assignments ?? "").Split(';'))
            {
                if (part.Trim().Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) throw new ArgumentException($"'{part.Trim()}' isn't name=value. Settings: {string.Join(", ", Names)}.");
                string name = part.Substring(0, eq).Trim(), value = part.Substring(eq + 1).Trim();
                if (string.Equals(name, "preWarmTotalTime", StringComparison.OrdinalIgnoreCase)) { totalTime = value; continue; }
                var entry = s_Entries.FirstOrDefault(e => string.Equals(e.name, name, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    throw new ArgumentException($"No asset setting '{name}'. Settings: {string.Join(", ", Names)}.");
                pairs.Add((entry, value));
            }
            if (pairs.Count == 0 && totalTime == null) throw new ArgumentException($"Nothing to set: pass --set \"name=value;...\". Settings: {string.Join(", ", Names)}.");

            var before = Describe(resource);
            foreach (var (entry, text) in pairs)
            {
                var p = so.FindProperty(entry.path) ?? throw new ArgumentException($"This VFX Graph version has no '{entry.name}' setting.");
                object parsed;
                try { parsed = entry.type == typeof(string) ? text : ValueText.Parse(text, entry.type); }
                catch (ArgumentException e) { throw new ArgumentException($"{entry.name}: {e.Message} Use {entry.help}."); }
                if (entry.type == typeof(float)) p.floatValue = (float)parsed;
                else if (entry.type == typeof(uint)) p.uintValue = (uint)parsed;
                else if (entry.type == typeof(string)) p.stringValue = (string)parsed;
                else p.intValue = Convert.ToInt32(parsed, CultureInfo.InvariantCulture);
            }
            if (totalTime != null)
            {
                if (!float.TryParse(totalTime, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) || seconds < 0)
                    throw new ArgumentException($"preWarmTotalTime: '{totalTime}' isn't a number of seconds (0 or more).");
                var dt = so.FindProperty("m_Infos.m_PreWarmDeltaTime");
                var steps = so.FindProperty("m_Infos.m_PreWarmStepCount");
                if (dt.floatValue <= 0) dt.floatValue = 0.05f;
                steps.uintValue = seconds <= 0 ? 0u : (uint)Math.Max(1, Math.Round(seconds / dt.floatValue));
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            var after = Describe(resource);
            var changes = after.Where(kv => !before.TryGetValue(kv.Key, out string old) || old != kv.Value)
                               .Select(kv => $"{kv.Key}: {(before.TryGetValue(kv.Key, out string old) ? old : "?")} -> {kv.Value}").ToList();
            if (changes.Count == 0) throw new ArgumentException("The graph already has those asset settings: nothing would change.");
            return changes;
        }
    }
}
