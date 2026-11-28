using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityCLIExtensions.Animation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityCLIExtensions.URP.Tests
{
    public class RendererFeatureTests
    {
        private const string Folder = "Assets/CliExtURPTests";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtURPTests");
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        private static UniversalRendererData MakeRenderer(out string path)
        {
            path = $"{Folder}/Renderer_{Guid.NewGuid():N}.asset";
            var data = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(data, path);
            AssetDatabase.SaveAssets();
            return data;
        }

        private static List<ScriptableRendererFeature> SubAssets(string path) =>
            AssetDatabase.LoadAllAssetsAtPath(path).OfType<ScriptableRendererFeature>().ToList();

        [Test]
        public void AddSetAndRemove_KeepTheListTheMapAndTheSubAssetsInStep()
        {
            var data = MakeRenderer(out string path);
            var renderer = RendererFeatures.Renderer(path);
            Assert.AreSame(data, renderer);

            var type = RendererFeatures.FindFeatureType("fullscreenpassrendererfeature");
            var added = RendererFeatures.Add(renderer, type, "Outline", "passIndex=2;injectionPoint=BeforeRenderingPostProcessing", true, out var done);
            CollectionAssert.AreEquivalent(new[] { "passIndex", "injectionPoint" }, done);
            var second = RendererFeatures.Add(renderer, type, "Outline", "", false, out _);
            Assert.AreNotEqual("Outline", second.name, "A taken name gets a number.");
            Assert.IsFalse(second.isActive);

            var so = new SerializedObject(AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path));
            Assert.AreEqual(2, so.FindProperty("m_RendererFeatures").arraySize);
            Assert.AreEqual(2, so.FindProperty("m_RendererFeatureMap").arraySize);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(added, out _, out long id);
            Assert.AreEqual(id, so.FindProperty("m_RendererFeatureMap").GetArrayElementAtIndex(0).longValue);
            Assert.AreEqual(2, SubAssets(path).Count);
            var fields = new SerializedObject(added);
            Assert.AreEqual(2, fields.FindProperty("passIndex").intValue);

            int index = RendererFeatures.IndexOf(renderer, "outline");
            Assert.AreEqual(0, index);
            RendererFeatures.Set(renderer, index, "passIndex=0", "false", "Glow", out var changed);
            CollectionAssert.AreEquivalent(new[] { "passIndex", "m_Active", "name" }, changed);
            Assert.AreEqual("Glow", added.name);
            Assert.IsFalse(added.isActive);

            Assert.AreEqual("Glow", RendererFeatures.Remove(renderer, 0));
            so = new SerializedObject(AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path));
            Assert.AreEqual(1, so.FindProperty("m_RendererFeatures").arraySize);
            Assert.AreEqual(1, so.FindProperty("m_RendererFeatureMap").arraySize);
            Assert.AreEqual(1, SubAssets(path).Count);
        }

        [Test]
        public void Errors_NameWhatExists_AndABadFieldAddsNothing()
        {
            MakeRenderer(out string path);
            var renderer = RendererFeatures.Renderer(path);
            var type = RendererFeatures.FindFeatureType("FullScreenPassRendererFeature");

            var unknown = Assert.Throws<AnimNotFoundException>(() => RendererFeatures.FindFeatureType("NoSuchFeature"));
            StringAssert.Contains("FullScreenPassRendererFeature", unknown.Message);

            var field = Assert.Throws<ArgumentException>(() => RendererFeatures.Add(renderer, type, "", "nope=1", true, out _));
            StringAssert.Contains("no serialized field 'nope'", field.Message);
            StringAssert.Contains("passIndex", field.Message);
            Assert.AreEqual(0, RendererFeatures.Features(renderer).Count);
            Assert.AreEqual(0, SubAssets(path).Count);

            var missing = Assert.Throws<AnimNotFoundException>(() => RendererFeatures.IndexOf(renderer, "Outline"));
            StringAssert.Contains("has no feature 'Outline'", missing.Message);
            var notRenderer = Assert.Throws<AnimNotFoundException>(() => RendererFeatures.Renderer($"{Folder}/Nothing.asset"));
            StringAssert.Contains("No asset at", notRenderer.Message);
        }
    }
}
