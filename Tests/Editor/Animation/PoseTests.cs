using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityCLIExtensions.Animation;
using UnityEditor;
using UnityEngine;

namespace UnityCLIExtensions.Tests
{
    /// <summary>
    /// cliext.anim pose: muscle names (as the Muscles tab and as clips store them), the clip it writes on a humanoid
    /// built here from a bare skeleton, a base pose read back from a clip, grounding, refusing an existing clip, and
    /// arguments that can't work.
    /// </summary>
    public class PoseTests
    {
        private const string Folder = "Assets/CliExtPoseTests";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtPoseTests");
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        // A T-posed skeleton facing +Z (the character's left is -X), its humanoid avatar, and a prefab with an Animator.
        private static string MakeHumanoid()
        {
            var bones = new (string name, string parent, Vector3 world)[]
            {
                ("Hips", null, new Vector3(0, 1, 0)), ("Spine", "Hips", new Vector3(0, 1.1f, 0)), ("Chest", "Spine", new Vector3(0, 1.3f, 0)),
                ("Neck", "Chest", new Vector3(0, 1.5f, 0)), ("Head", "Neck", new Vector3(0, 1.6f, 0)),
                ("LeftUpperArm", "Chest", new Vector3(-0.2f, 1.45f, 0)), ("LeftLowerArm", "LeftUpperArm", new Vector3(-0.45f, 1.45f, 0)), ("LeftHand", "LeftLowerArm", new Vector3(-0.7f, 1.45f, 0)),
                ("RightUpperArm", "Chest", new Vector3(0.2f, 1.45f, 0)), ("RightLowerArm", "RightUpperArm", new Vector3(0.45f, 1.45f, 0)), ("RightHand", "RightLowerArm", new Vector3(0.7f, 1.45f, 0)),
                ("LeftUpperLeg", "Hips", new Vector3(-0.1f, 0.95f, 0)), ("LeftLowerLeg", "LeftUpperLeg", new Vector3(-0.1f, 0.5f, 0)), ("LeftFoot", "LeftLowerLeg", new Vector3(-0.1f, 0.08f, 0)), ("LeftToes", "LeftFoot", new Vector3(-0.1f, 0.02f, 0.12f)),
                ("RightUpperLeg", "Hips", new Vector3(0.1f, 0.95f, 0)), ("RightLowerLeg", "RightUpperLeg", new Vector3(0.1f, 0.5f, 0)), ("RightFoot", "RightLowerLeg", new Vector3(0.1f, 0.08f, 0)), ("RightToes", "RightFoot", new Vector3(0.1f, 0.02f, 0.12f)),
            };
            var root = new GameObject("PoseTestRig");
            try
            {
                var made = new Dictionary<string, Transform>();
                foreach (var b in bones)
                {
                    var t = new GameObject(b.name).transform;
                    t.SetParent(b.parent == null ? root.transform : made[b.parent], false);
                    t.position = b.world;
                    made[b.name] = t;
                }
                var description = new HumanDescription
                {
                    human = bones.Select(b => new HumanBone { boneName = b.name, humanName = b.name, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
                    skeleton = root.GetComponentsInChildren<Transform>().Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray(),
                    upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f, armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0
                };
                var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
                Assume.That(avatar.isValid && avatar.isHuman, "AvatarBuilder made no valid humanoid avatar from the test skeleton.");
                avatar.name = "PoseTestRig";
                AssetDatabase.CreateAsset(avatar, $"{Folder}/PoseTestRig.asset");
                root.AddComponent<Animator>().avatar = avatar;
                string prefab = $"{Folder}/PoseTestRig.prefab";
                PrefabUtility.SaveAsPrefabAsset(root, prefab);
                return prefab;
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        private static float Curve(AnimationClip clip, string property, float time = 0) =>
            AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), property)).Evaluate(time);

        [Test]
        public void MuscleNames_MatchTheMusclesTab_AndTheClipPropertyFingersAreStoredUnder()
        {
            int thumb = Array.IndexOf(HumanTrait.MuscleName, "Left Thumb 1 Stretched");
            Assert.GreaterOrEqual(thumb, 0);
            Assert.AreEqual("LeftHand.Thumb.1 Stretched", PoseCommands.ClipProperty(thumb));
            Assert.AreEqual("RightHand.Index.Spread", PoseCommands.ClipProperty(Array.IndexOf(HumanTrait.MuscleName, "Right Index Spread")));
            int spine = Array.IndexOf(HumanTrait.MuscleName, "Spine Front-Back");
            Assert.AreEqual("Spine Front-Back", PoseCommands.ClipProperty(spine));

            Assert.AreEqual(spine, PoseCommands.MuscleIndex("spine front-back"));
            Assert.AreEqual(spine, PoseCommands.MuscleIndex("SpineFrontBack"));
            Assert.AreEqual(thumb, PoseCommands.MuscleIndex("LeftHand.Thumb.1 Stretched"));
            Assert.AreEqual(-1, PoseCommands.MuscleIndex("Spine Sideways"));
        }

        [Test]
        public void ParseMuscles_RefusesUnknownNamesWithDidYouMean_ValuesOutsideTheLimits_AndRepeats()
        {
            var parsed = PoseCommands.ParseMuscles("Spine Front-Back=0.4; Left Arm Down-Up=-0.6");
            Assert.AreEqual(2, parsed.Count);
            Assert.AreEqual(0.4f, parsed[PoseCommands.MuscleIndex("Spine Front-Back")], 1e-6f);

            var unknown = Assert.Throws<AnimUsageException>(() => PoseCommands.ParseMuscles("Spine Front-Bakc=0.4"));
            StringAssert.Contains("Did you mean: Spine Front-Back", unknown.Message);
            StringAssert.Contains("outside -1 to 1", Assert.Throws<AnimUsageException>(() => PoseCommands.ParseMuscles("Spine Front-Back=1.5")).Message);
            StringAssert.Contains("isn't a number", Assert.Throws<AnimUsageException>(() => PoseCommands.ParseMuscles("Spine Front-Back=lots")).Message);
            StringAssert.Contains("twice", Assert.Throws<AnimUsageException>(() => PoseCommands.ParseMuscles("Spine Front-Back=0.1;spine front-back=0.2")).Message);
            StringAssert.Contains("isn't Muscle=value", Assert.Throws<AnimUsageException>(() => PoseCommands.ParseMuscles("Spine Front-Back")).Message);
        }

        [Test]
        public void Pose_WritesAHumanoidClipWithEveryMuscleAndTheRoot_GivenMusclesOnANeutralBase()
        {
            string rig = MakeHumanoid();
            string output = $"{Folder}/Cower.anim";
            var outcome = PoseCommands.Execute(new PoseCommands.PoseArgs { output = output, model = rig, muscles = "Spine Front-Back=0.4;Left Arm Down-Up=-0.6;Left Thumb 1 Stretched=0.3" });
            Assert.IsNull(outcome.refused);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(output);
            Assert.IsNotNull(clip);
            Assert.IsTrue(clip.humanMotion, "Muscle curves make a humanoid clip.");
            Assert.IsTrue(AnimationUtility.GetAnimationClipSettings(clip).loopTime);
            Assert.AreEqual(1f / 30, clip.length, 1e-4f, "One frame: a pose.");

            var props = new HashSet<string>(AnimationUtility.GetCurveBindings(clip).Select(b => b.propertyName));
            for (int i = 0; i < HumanTrait.MuscleCount; i++) Assert.IsTrue(props.Contains(PoseCommands.ClipProperty(i)), $"No curve for {HumanTrait.MuscleName[i]}");
            foreach (string r in new[] { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" }) Assert.IsTrue(props.Contains(r), r);

            Assert.AreEqual(0.4f, Curve(clip, "Spine Front-Back"), 1e-5f);
            Assert.AreEqual(-0.6f, Curve(clip, "Left Arm Down-Up"), 1e-5f);
            Assert.AreEqual(0.3f, Curve(clip, "LeftHand.Thumb.1 Stretched"), 1e-5f);
            Assert.AreEqual(0f, Curve(clip, "Right Arm Down-Up"), 1e-5f, "Muscles not given are the neutral pose's 0.");
            Assert.Greater(Curve(clip, "RootT.y"), 0.3f, "The body stands above the ground, not at 0.");
        }

        [Test]
        public void Pose_FromAClip_KeepsItsMusclesAndRoot_AndChangesOnlyTheOnesGiven_ThenRefusesToOverwriteUnlessAsked()
        {
            string rig = MakeHumanoid();
            string first = $"{Folder}/Base.anim";
            PoseCommands.Execute(new PoseCommands.PoseArgs { output = first, model = rig, muscles = "Spine Front-Back=0.4;Right Arm Down-Up=0.2" });
            string guid = AssetDatabase.AssetPathToGUID(first);
            var baseClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(first);
            float rootY = Curve(baseClip, "RootT.y");

            string second = $"{Folder}/Derived.anim";
            PoseCommands.Execute(new PoseCommands.PoseArgs { output = second, from = first, muscles = "Spine Front-Back=-0.2" });
            var derived = AssetDatabase.LoadAssetAtPath<AnimationClip>(second);
            Assert.AreEqual(-0.2f, Curve(derived, "Spine Front-Back"), 1e-5f);
            Assert.AreEqual(0.2f, Curve(derived, "Right Arm Down-Up"), 1e-5f, "Kept from --from.");
            Assert.AreEqual(rootY, Curve(derived, "RootT.y"), 1e-5f, "--from keeps its root (no grounding by default).");

            var refused = PoseCommands.Execute(new PoseCommands.PoseArgs { output = first, model = rig, muscles = "Spine Front-Back=0.1" });
            StringAssert.Contains("--overwrite true", refused.refused);
            Assert.AreEqual(0.4f, Curve(AssetDatabase.LoadAssetAtPath<AnimationClip>(first), "Spine Front-Back"), 1e-5f, "Refused: unchanged.");

            PoseCommands.Execute(new PoseCommands.PoseArgs { output = first, model = rig, muscles = "Spine Front-Back=0.1", overwrite = true });
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(first), "Overwriting keeps the GUID.");
            Assert.AreEqual(0.1f, Curve(AssetDatabase.LoadAssetAtPath<AnimationClip>(first), "Spine Front-Back"), 1e-5f);
        }

        [Test]
        public void Pose_Grounding_PutsTheLowestBoneWhereTheBindPosesIs()
        {
            string rig = MakeHumanoid();
            // Knees bent hard: without grounding the feet would float or sink.
            var outcome = PoseCommands.Execute(new PoseCommands.PoseArgs
            {
                output = $"{Folder}/Crouch.anim", model = rig,
                muscles = "Left Upper Leg Front-Back=0.8;Right Upper Leg Front-Back=0.8;Left Lower Leg Stretch=-1;Right Lower Leg Stretch=-1"
            });

            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(rig));
            try
            {
                var animator = go.GetComponent<Animator>();
                float Lowest() => Enum.GetValues(typeof(HumanBodyBones)).Cast<HumanBodyBones>().Where(b => b != HumanBodyBones.LastBone)
                    .Select(animator.GetBoneTransform).Where(t => t != null).Min(t => t.position.y);
                float bind = Lowest();
                using (var handler = new HumanPoseHandler(animator.avatar, animator.transform))
                {
                    var pose = outcome.pose;
                    handler.SetHumanPose(ref pose);
                }
                Assert.AreEqual(bind, Lowest(), 0.01f, "The crouch's lowest bone rests where the bind pose's does.");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void Pose_ArgumentsThatCantWork_AreInvalidUsage_AndWriteNothing()
        {
            Assert.Throws<AnimUsageException>(() => PoseCommands.Execute(new PoseCommands.PoseArgs { output = $"{Folder}/A.anim", from = "x.anim", fromScene = "Hero" }), "--from and --from-scene");
            Assert.Throws<AnimUsageException>(() => PoseCommands.Execute(new PoseCommands.PoseArgs { output = $"{Folder}/A.anim", muscles = "Spine Front-Back=0.1" }), "neutral pose without --model");
            Assert.Throws<AnimUsageException>(() => PoseCommands.Execute(new PoseCommands.PoseArgs { output = "Temp/A.anim", model = "x" }), "--output outside Assets/");
            Assert.Throws<AnimUsageException>(() => PoseCommands.Execute(new PoseCommands.PoseArgs { output = $"{Folder}/A.anim", time = 1 }), "--time without --from");
            Assert.Throws<AnimNotFoundException>(() => PoseCommands.Execute(new PoseCommands.PoseArgs { output = $"{Folder}/A.anim", model = $"{Folder}/Nothing.fbx" }));
            Assert.IsFalse(File.Exists(FileUtil.GetPhysicalPath($"{Folder}/A.anim")));
        }

        [Test]
        public void Pose_List_GivesEveryMuscleWithItsClipProperty_AndWritesNothing()
        {
            var outcome = PoseCommands.Execute(new PoseCommands.PoseArgs { list = true });
            Assert.AreEqual(HumanTrait.MuscleCount, outcome.records.Count);
            Assert.IsNull(outcome.result);
        }

        [Test]
        public void Pose_Preview_RendersAPng()
        {
            string rig = MakeHumanoid();
            string png = Path.Combine(Path.GetTempPath(), $"cliext-pose-{Guid.NewGuid():N}.png");
            try
            {
                PoseCommands.Execute(new PoseCommands.PoseArgs { output = $"{Folder}/Preview.anim", model = rig, muscles = "Left Arm Down-Up=-1", preview = png });
                Assert.IsTrue(File.Exists(png));
                var tex = new Texture2D(2, 2);
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(png)));
                Assert.AreEqual(768, tex.width);
                UnityEngine.Object.DestroyImmediate(tex);
            }
            finally { if (File.Exists(png)) File.Delete(png); }
        }
    }
}
