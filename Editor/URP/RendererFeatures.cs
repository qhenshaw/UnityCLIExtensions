using System;
using System.Collections.Generic;
using System.Linq;
using UnityCLIExtensions.Animation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityCLIExtensions.URP
{
    /// <summary>
    /// A URP renderer's features (ScriptableRendererFeature sub-assets), changed the way the renderer's Inspector does:
    /// a feature is a sub-asset of the renderer asset, listed in m_RendererFeatures with its local file id in
    /// m_RendererFeatureMap. Errors are ArgumentExceptions (AnimNotFoundException for a missing renderer, type or feature).
    /// </summary>
    internal static class RendererFeatures
    {
        /// <summary>The renderer at <paramref name="path"/>, or the active pipeline asset's default renderer when it is empty.</summary>
        public static ScriptableRendererData Renderer(string path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                string p = path.Trim();
                if (!p.StartsWith("Assets/", StringComparison.Ordinal) && !p.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    string byGuid = AssetDatabase.GUIDToAssetPath(p);
                    if (!string.IsNullOrEmpty(byGuid)) p = byGuid;
                }
                var asset = AssetDatabase.LoadMainAssetAtPath(p);
                if (asset == null) throw new AnimNotFoundException($"No asset at '{p}'. {RendererHint()}");
                if (asset is ScriptableRendererData data) return data;
                if (asset is UniversalRenderPipelineAsset pipeline) return DefaultRenderer(pipeline, p);
                throw new ArgumentException($"'{p}' is a {asset.GetType().Name}, not a URP renderer (Universal Renderer Data, Renderer 2D Data) or URP asset. {RendererHint()}");
            }
            var current = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (current == null) throw new AnimNotFoundException("The project isn't using URP (no URP asset in Graphics or Quality settings), so there is no default renderer. Pass --renderer <path>.");
            return DefaultRenderer(current, AssetDatabase.GetAssetPath(current));
        }

        private static ScriptableRendererData DefaultRenderer(UniversalRenderPipelineAsset pipeline, string path)
        {
            var so = new SerializedObject(pipeline);
            var list = so.FindProperty("m_RendererDataList");
            int index = so.FindProperty("m_DefaultRendererIndex")?.intValue ?? 0;
            if (list == null || list.arraySize == 0) throw new AnimNotFoundException($"The URP asset '{path}' has no renderers.");
            if (index < 0 || index >= list.arraySize) index = 0;
            var data = list.GetArrayElementAtIndex(index).objectReferenceValue as ScriptableRendererData;
            if (data == null) throw new AnimNotFoundException($"The URP asset '{path}' has an empty default renderer slot ({index}).");
            return data;
        }

        private static string RendererHint()
        {
            var renderers = AssetDatabase.FindAssets("t:ScriptableRendererData").Select(AssetDatabase.GUIDToAssetPath).Take(10).ToList();
            return renderers.Count > 0 ? $"Renderers in the project: {string.Join(", ", renderers)}." : "The project has no URP renderer assets.";
        }

        /// <summary>The non-abstract ScriptableRendererFeature class named <paramref name="name"/> (class name or full name).</summary>
        public static Type FindFeatureType(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new AnimUsageException("--type is required: the renderer feature's class, e.g. FullScreenPassRendererFeature.");
            string n = name.Trim();
            var all = TypeCache.GetTypesDerivedFrom<ScriptableRendererFeature>().Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition).ToList();
            var hits = all.Where(t => t.FullName == n).ToList();
            if (hits.Count == 0) hits = all.Where(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase) || string.Equals(t.FullName, n, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1) throw new AnimUsageException($"'{n}' names {hits.Count} renderer features: {string.Join(", ", hits.Select(t => t.FullName))}. Pass the full name.");
            var close = all.Where(t => t.Name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf(t.Name, StringComparison.OrdinalIgnoreCase) >= 0).Select(t => t.FullName).ToList();
            throw new AnimNotFoundException($"No ScriptableRendererFeature class '{n}'.{(close.Count > 0 ? $" Did you mean: {string.Join(", ", close)}?" : "")} " +
                                            $"Features in the project: {string.Join(", ", all.Select(t => t.Name).OrderBy(x => x))}. A feature of your own needs a compiled, non-abstract class in a runtime assembly.");
        }

        /// <summary>The renderer's features in order (null entries are missing scripts).</summary>
        public static List<ScriptableRendererFeature> Features(ScriptableRendererData data) => data.rendererFeatures.ToList();

        /// <summary>A feature by name (exact, then case-insensitive) or index.</summary>
        public static int IndexOf(ScriptableRendererData data, string feature)
        {
            var list = Features(data);
            if (string.IsNullOrWhiteSpace(feature)) throw new AnimUsageException("--feature is required: the feature's name or index (cliext.urp renderer_features lists them).");
            string f = feature.Trim();
            if (int.TryParse(f, out int i))
            {
                if (i >= 0 && i < list.Count) return i;
                throw new AnimNotFoundException($"{data.name} has {list.Count} feature(s): index {i} is out of range.");
            }
            var hits = Enumerable.Range(0, list.Count).Where(k => list[k] != null && list[k].name == f).ToList();
            if (hits.Count == 0) hits = Enumerable.Range(0, list.Count).Where(k => list[k] != null && string.Equals(list[k].name, f, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) hits = Enumerable.Range(0, list.Count).Where(k => list[k] != null && string.Equals(list[k].GetType().Name, f, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1) throw new AnimUsageException($"'{f}' matches {hits.Count} features of {data.name} (indexes {string.Join(", ", hits)}). Pass the index.");
            throw new AnimNotFoundException($"{data.name} has no feature '{f}'. It has: {(list.Count == 0 ? "none" : string.Join(", ", list.Select((x, k) => $"{k} {(x != null ? x.name : "(missing script)")}")))}.");
        }

        public static object Describe(ScriptableRendererFeature f, int index) => f == null
            ? (object)new { index, name = (string)null, type = (string)null, missingScript = true }
            : new { index, name = f.name, type = f.GetType().FullName, active = f.isActive, fields = AnimatorEditing.SerializedFields(f).Where(kv => kv.Key != "m_Active").ToDictionary(kv => kv.Key, kv => kv.Value) };

        /// <summary>Adds a feature of <paramref name="type"/>, named (made unique) and with its fields set, and saves the renderer.</summary>
        public static ScriptableRendererFeature Add(ScriptableRendererData data, Type type, string name, string set, bool active, out List<string> done)
        {
            var feature = (ScriptableRendererFeature)ScriptableObject.CreateInstance(type);
            var taken = Features(data).Where(x => x != null).Select(x => x.name).ToArray();
            feature.name = ObjectNames.GetUniqueName(taken, string.IsNullOrWhiteSpace(name) ? ObjectNames.NicifyVariableName(type.Name) : name.Trim());
            try { done = AnimatorEditing.SetSerialized(feature, set); }
            catch { UnityEngine.Object.DestroyImmediate(feature); throw; }
            feature.SetActive(active);

            if (EditorUtility.IsPersistent(data)) AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);
            var so = new SerializedObject(data);
            var features = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            features.arraySize++;
            features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            so.ApplyModifiedPropertiesWithoutUndo();
            Save(data);
            return feature;
        }

        /// <summary>Changes a feature's fields, name or active state and saves the renderer.</summary>
        public static ScriptableRendererFeature Set(ScriptableRendererData data, int index, string set, string active, string rename, out List<string> done)
        {
            var feature = Features(data)[index];
            if (feature == null) throw new ArgumentException($"Feature {index} of {data.name} is a missing script: remove it (cliext.urp remove_renderer_feature --feature {index}).");
            bool? on = null;
            if (!string.IsNullOrWhiteSpace(active))
            {
                if (!bool.TryParse(active.Trim(), out bool b)) throw new AnimUsageException($"--active takes true or false, not '{active}'.");
                on = b;
            }
            if (string.IsNullOrWhiteSpace(set) && on == null && string.IsNullOrWhiteSpace(rename))
                throw new AnimUsageException("Nothing to change: pass --set \"field=value;...\", --active true|false or --name.");
            done = AnimatorEditing.SetSerialized(feature, set);
            if (on != null) { feature.SetActive(on.Value); done.Add("m_Active"); }
            if (!string.IsNullOrWhiteSpace(rename))
            {
                var taken = Features(data).Where(x => x != null && x != feature).Select(x => x.name).ToArray();
                feature.name = ObjectNames.GetUniqueName(taken, rename.Trim());
                done.Add("name");
            }
            EditorUtility.SetDirty(feature);
            Save(data);
            return feature;
        }

        /// <summary>Removes the feature at <paramref name="index"/> (its list entries and its sub-asset) and saves the renderer.</summary>
        public static string Remove(ScriptableRendererData data, int index)
        {
            var so = new SerializedObject(data);
            var features = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            var element = features.GetArrayElementAtIndex(index);
            var feature = element.objectReferenceValue as ScriptableRendererFeature;
            string name = feature != null ? feature.name : "(missing script)";
            element.objectReferenceValue = null;
            features.DeleteArrayElementAtIndex(index);
            if (map != null && index < map.arraySize) map.DeleteArrayElementAtIndex(index);
            so.ApplyModifiedPropertiesWithoutUndo();
            if (feature != null)
            {
                if (EditorUtility.IsPersistent(feature)) AssetDatabase.RemoveObjectFromAsset(feature);
                UnityEngine.Object.DestroyImmediate(feature, true);
            }
            Save(data);
            return name;
        }

        private static void Save(ScriptableRendererData data)
        {
            data.SetDirty();
            EditorUtility.SetDirty(data);
            if (EditorUtility.IsPersistent(data)) AssetDatabase.SaveAssetIfDirty(data);
        }
    }
}
