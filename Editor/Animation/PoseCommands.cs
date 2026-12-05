using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Pipeline.Commands;
using UnityCLIExtensions.Project;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityCLIExtensions.Animation
{
    /// <summary>
    /// <c>cliext.anim pose</c>: writes a humanoid pose clip (an .anim holding every muscle and the root, RootT/RootQ)
    /// from muscle values, starting from the neutral pose, a clip at a time, or a character in the open scenes; and
    /// renders a preview of it. Humanoid clips store muscles, not bone rotations, so an agent had written its own
    /// HumanPoseHandler snippet for this.
    /// </summary>
    internal static class PoseCommands
    {
        private const string Group = "cliext.anim";

        [CliGroupCommand(Group, "Write a humanoid pose clip (.anim with every muscle curve and the root, RootT/RootQ) from muscle values: --muscles \"Spine Front-Back=0.4;Left Arm Down-Up=-0.6\" " +
                                "(names as the avatar's Muscles tab shows them; values -1 to 1; for Front-Back and Nod Down-Up, negative bends forward and down). Muscles not given come from the base pose: the neutral pose (every muscle 0) of --model, " +
                                "--from a clip at --time (an .anim or Model.fbx@Clip), or --from-scene a humanoid character in the open scenes as it stands now. " +
                                "--ground (default: on for the neutral pose) moves the root so the body's lowest point (its mesh, or bones without one) rests where the bind pose's does. " +
                                "--preview pose.png renders the pose on --model (or the scene character's prefab). --list true lists every muscle (with the base pose's value when there is one) and writes nothing. " +
                                "Refuses an existing --output unless --overwrite true (the clip keeps its GUID).",
            Name = "pose", Tags = new[] { "cliext", "animation" }, Effect = CommandEffect.Destructive)]
        internal static ExitCode Pose(
            CommandContext cmd,
            [CliArg("output", "The .anim to write, under Assets/ (leave it out with --list true)")] string output = "",
            [CliArg("model", "A humanoid model or prefab: the avatar for the neutral pose and --ground, and the body for --preview (optional with --from-scene)")] string model = "",
            [CliArg("muscles", "Muscle=value;... (-1 to 1), applied on top of the base pose")] string muscles = "",
            [CliArg("from", "Base pose from a humanoid clip: an .anim, or Model.fbx@Clip (not with --from-scene)")] string from = "",
            [CliArg("time", "Seconds into --from (default 0)")] double time = 0,
            [CliArg("from-scene", "Base pose from a humanoid character in the open scenes, by name or hierarchy path (not with --from)")] string fromScene = "",
            [CliArg("ground", "auto, true or false: move the root so the body's lowest point rests where the bind pose's does (auto: on for the neutral pose, off with --from or --from-scene)")] string ground = "auto",
            [CliArg("length", "Clip length in seconds (default one frame: a pose)")] double length = 0,
            [CliArg("frame-rate", "The clip's frame rate")] double frameRate = 30,
            [CliArg("loop", "Loop time on, so a state holding the pose doesn't end")] bool loop = true,
            [CliArg("overwrite", "Replace an existing --output clip's curves")] bool overwrite = false,
            [CliArg("preview", "A .png path to render the pose to (a front three-quarter view)")] string preview = "",
            [CliArg("list", "List the muscles and write nothing")] bool list = false)
        {
            var args = new PoseArgs
            {
                output = output, model = model, muscles = muscles, from = from, time = time, fromScene = fromScene, ground = ground,
                length = length, frameRate = frameRate, loop = loop, overwrite = overwrite, preview = preview, list = list
            };
            try
            {
                var outcome = Execute(args);
                if (outcome.records != null)
                {
                    foreach (var r in outcome.records) cmd.Result.WriteRecord(r);
                    cmd.Log.Info(outcome.info);
                    return ExitCode.Success;
                }
                if (outcome.refused != null) { cmd.Fail(outcome.refused); return ExitCode.Failed; }
                cmd.Result.Write(outcome.result);
                return ExitCode.Success;
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is IOException) { cmd.Fail(AnimationErrors.Message(e)); return AnimationErrors.Exit(e); }
        }

        internal sealed class PoseArgs
        {
            public string output = "", model = "", muscles = "", from = "", fromScene = "", ground = "auto", preview = "";
            public double time, length, frameRate = 30;
            public bool loop = true, overwrite, list;
        }

        internal sealed class PoseOutcome
        {
            /// <summary>The written clip's summary.</summary>
            public object result;
            /// <summary>--list: one record per muscle, and the line to log.</summary>
            public List<object> records;
            public string info;
            /// <summary>Nothing written, and why (an existing --output without --overwrite).</summary>
            public string refused;
            /// <summary>The root written, and the muscles given by index, for tests.</summary>
            public HumanPose pose;
            public string path;
        }

        /// <summary>The command's work, without its context: throws AnimUsageException / AnimNotFoundException for bad arguments.</summary>
        internal static PoseOutcome Execute(PoseArgs a)
        {
            string output = a.output, model = a.model, muscles = a.muscles, from = a.from, fromScene = a.fromScene, ground = a.ground, preview = a.preview;
            double time = a.time, length = a.length, frameRate = a.frameRate;
            bool loop = a.loop, overwrite = a.overwrite, list = a.list;
            GameObject body = null;
            Scene? previewScene = null;
            HumanPoseHandler bodyHandler = null;
            AnimationClip work = null;
            try
            {
                // Arguments first, before anything is loaded.
                if (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(fromScene))
                    throw new AnimUsageException($"Pass --from (a clip) or --from-scene (a character in the open scenes), not both: got --from '{from.Trim()}' and --from-scene '{fromScene.Trim()}'.");
                if (string.IsNullOrWhiteSpace(from) && time != 0) throw new AnimUsageException("--time is a time in --from: pass --from with it.");
                if (time < 0) throw new AnimUsageException($"--time must be 0 or more, not {ValueText.Format(time)}.");
                if (length < 0) throw new AnimUsageException($"--length must be 0 or more, not {ValueText.Format(length)}.");
                if (frameRate <= 0 || frameRate > 1000) throw new AnimUsageException($"--frame-rate must be above 0 (and at most 1000), not {ValueText.Format(frameRate)}.");
                bool? groundSet = ParseGround(ground);
                var given = ParseMuscles(muscles);
                string outPath = list ? null : OutputPath(output);
                string previewPath = string.IsNullOrWhiteSpace(preview) ? null : PreviewPath(preview);
                if (list && previewPath != null) throw new AnimUsageException("--list writes nothing: leave out --preview, or --list.");
                bool neutral = string.IsNullOrWhiteSpace(from) && string.IsNullOrWhiteSpace(fromScene);
                bool doGround = groundSet ?? neutral;

                // The body: a hidden copy of the model, for the neutral pose's root, grounding and the preview.
                Animator sceneAnimator = string.IsNullOrWhiteSpace(fromScene) ? null : SceneCharacter(fromScene);
                GameObject source = !string.IsNullOrWhiteSpace(model) ? ModelAt(model)
                                  : sceneAnimator != null ? PrefabOf(sceneAnimator.gameObject) : null;
                bool needBody = !list && (neutral || doGround || previewPath != null);
                if (needBody && source == null)
                {
                    string why = neutral ? "the neutral pose needs its avatar" : doGround ? "--ground needs its bind pose" : "--preview needs a body to render";
                    throw new AnimUsageException(sceneAnimator != null
                        ? $"'{sceneAnimator.name}' isn't a prefab instance, and {why}: pass --model, the character's model or prefab."
                        : $"Pass --model (a humanoid model or prefab): {why}.");
                }
                HumanPose bind = default;
                float bindLowest = 0, bindFloor = 0;
                if (source != null)
                {
                    previewScene = EditorSceneManager.NewPreviewScene();
                    // Straight into the preview scene: the open scenes never hold it, so they aren't marked changed.
                    body = PrefabUtility.InstantiatePrefab(source, previewScene.Value) as GameObject;
                    if (body == null)
                    {
                        // Not a prefab asset's root (an object inside one): a plain copy, moved into the preview scene.
                        body = (GameObject)Object.Instantiate(source);
                        SceneManager.MoveGameObjectToScene(body, previewScene.Value);
                    }
                    body.hideFlags = HideFlags.HideAndDontSave;
                    body.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    var bodyAnimator = HumanAnimator(body, model, source);
                    bodyHandler = new HumanPoseHandler(bodyAnimator.avatar, bodyAnimator.transform);
                    bodyHandler.GetHumanPose(ref bind);
                    bindLowest = LowestBone(bodyAnimator);
                    bindFloor = BodyBounds(body, bodyAnimator).min.y;
                }

                // The base pose.
                HumanPose pose = default;
                pose.muscles = new float[HumanTrait.MuscleCount];
                string baseName;
                if (!string.IsNullOrWhiteSpace(from))
                {
                    var clip = ClipCommands.ClipAt(from);
                    if (!clip.humanMotion) throw new AnimUsageException($"--from '{from}' is a generic clip: it animates transforms, not muscles. Give a humanoid clip (cliext.anim clip shows 'humanoid').");
                    if (time > clip.length + 1e-4) throw new AnimUsageException($"--time {ValueText.Format(time)} is past the end of '{clip.name}' ({ValueText.Format(clip.length)} s).");
                    SampleClip(clip, (float)time, ref pose);
                    baseName = $"{AssetDatabase.GetAssetPath(clip)}{(AssetDatabase.IsSubAsset(clip) ? "@" + clip.name : "")} at {ValueText.Format(time)} s";
                }
                else if (sceneAnimator != null)
                {
                    if (bodyHandler != null)
                    {
                        // The character's bones copied onto the hidden body, which stands at the origin: the pose
                        // doesn't take in where the character stands or faces in the scene.
                        var bodyRoot = body.GetComponentInChildren<Animator>(true).transform;
                        foreach (var t in sceneAnimator.GetComponentsInChildren<Transform>(true))
                        {
                            if (t == sceneAnimator.transform) continue;
                            var twin = bodyRoot.Find(AnimationUtility.CalculateTransformPath(t, sceneAnimator.transform));
                            if (twin == null) continue;
                            twin.localPosition = t.localPosition; twin.localRotation = t.localRotation; twin.localScale = t.localScale;
                        }
                        bodyHandler.GetHumanPose(ref pose);
                    }
                    else
                    {
                        using (var handler = new HumanPoseHandler(sceneAnimator.avatar, sceneAnimator.transform)) handler.GetHumanPose(ref pose);
                    }
                    baseName = $"scene character {ProjectSettingsCommands.PathOf(sceneAnimator.transform)}";
                }
                else if (bodyHandler != null)
                {
                    pose.bodyPosition = bind.bodyPosition;
                    pose.bodyRotation = bind.bodyRotation;
                    baseName = "neutral (every muscle 0)";
                }
                else
                {
                    pose.bodyPosition = Vector3.up;
                    pose.bodyRotation = Quaternion.identity;
                    baseName = "neutral (every muscle 0)";
                }

                if (list)
                {
                    var records = new List<object>();
                    for (int i = 0; i < HumanTrait.MuscleCount; i++)
                        records.Add(new { muscle = HumanTrait.MuscleName[i], clipProperty = ClipProperty(i), value = Round(pose.muscles[i]), bone = HumanTrait.BoneName[HumanTrait.BoneFromMuscle(i)] });
                    return new PoseOutcome { records = records, pose = pose, info = $"{HumanTrait.MuscleCount} muscles; values from the base pose: {baseName}. Use the names (or the clip property names) in --muscles." };
                }

                foreach (var kv in given) pose.muscles[kv.Key] = kv.Value;

                // Ground: move the body up or down so its lowest point rests at the bind pose's. The body
                // position's units aren't the transforms' (they are scaled by the avatar's human scale), so the
                // correction is solved from two measurements.
                float groundShift = 0;
                if (doGround && bodyHandler != null)
                {
                    var anim = body.GetComponentInChildren<Animator>(true);
                    bool hasMesh = body.GetComponentsInChildren<Renderer>(true).Any(r => r is SkinnedMeshRenderer || r is MeshRenderer);
                    float Miss(float shift)
                    {
                        var p = pose;
                        p.bodyPosition += Vector3.up * shift;
                        bodyHandler.SetHumanPose(ref p);
                        // The mesh when the body has one (a folded knee rests on its skin, not its bone), else the bones.
                        return hasMesh ? BodyBounds(body, anim).min.y - bindFloor : LowestBone(anim) - bindLowest;
                    }
                    float m0 = Miss(0);
                    if (Mathf.Abs(m0) > 1e-4f)
                    {
                        float s1 = -m0, m1 = Miss(s1);
                        float slope = (m1 - m0) / s1;
                        groundShift = Mathf.Abs(slope) > 1e-4f ? -m0 / slope : s1;
                    }
                    pose.bodyPosition += Vector3.up * groundShift;
                }

                // The clip: every muscle and the root, constant, from 0 to its length.
                float end = Mathf.Max((float)length, 1f / (float)frameRate);
                work = new AnimationClip { frameRate = (float)frameRate, name = Path.GetFileNameWithoutExtension(outPath) };
                void Curve(string property, float value)
                {
                    var c = new AnimationCurve(new Keyframe(0, value), new Keyframe(end, value));
                    for (int k = 0; k < c.length; k++)
                    {
                        AnimationUtility.SetKeyLeftTangentMode(c, k, AnimationUtility.TangentMode.Constant);
                        AnimationUtility.SetKeyRightTangentMode(c, k, AnimationUtility.TangentMode.Constant);
                    }
                    AnimationUtility.SetEditorCurve(work, EditorCurveBinding.FloatCurve("", typeof(Animator), property), c);
                }
                Curve("RootT.x", pose.bodyPosition.x); Curve("RootT.y", pose.bodyPosition.y); Curve("RootT.z", pose.bodyPosition.z);
                var q = pose.bodyRotation.normalized;
                Curve("RootQ.x", q.x); Curve("RootQ.y", q.y); Curve("RootQ.z", q.z); Curve("RootQ.w", q.w);
                for (int i = 0; i < HumanTrait.MuscleCount; i++) Curve(ClipProperty(i), pose.muscles[i]);
                var settings = AnimationUtility.GetAnimationClipSettings(work);
                settings.loopTime = loop;
                AnimationUtility.SetAnimationClipSettings(work, settings);

                // Write: a new asset, or the existing clip's contents replaced (its GUID and references stay).
                var existing = AssetDatabase.LoadMainAssetAtPath(outPath);
                bool replaced = false;
                if (existing != null)
                {
                    if (!(existing is AnimationClip old)) throw new AnimUsageException($"'{outPath}' is {AnimationErrors.A(existing.GetType().Name)}, not an AnimationClip.");
                    if (!overwrite) return new PoseOutcome { refused = $"'{outPath}' already exists. Pass --overwrite true to replace its curves (it keeps its GUID), or choose another --output.", path = outPath };
                    Undo.RecordObject(old, "cliext.anim pose");
                    EditorUtility.CopySerialized(work, old);
                    old.name = Path.GetFileNameWithoutExtension(outPath);
                    EditorUtility.SetDirty(old);
                    AssetDatabase.SaveAssetIfDirty(old);
                    replaced = true;
                }
                else
                {
                    string dir = Path.GetDirectoryName(outPath)?.Replace('\\', '/');
                    if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir)) ProjectFolders.Ensure(dir);
                    AssetDatabase.CreateAsset(work, outPath);
                    work = null;
                }

                string rendered = null;
                if (previewPath != null)
                {
                    bodyHandler.SetHumanPose(ref pose);
                    rendered = RenderPreview(body, previewScene.Value, previewPath, bindFloor);
                }

                var summary = (new
                {
                    path = outPath,
                    created = !replaced,
                    replaced,
                    basePose = baseName,
                    length = end,
                    frameRate,
                    loop,
                    muscles = given.ToDictionary(kv => HumanTrait.MuscleName[kv.Key], kv => kv.Value),
                    root = new { position = new[] { Round(pose.bodyPosition.x), Round(pose.bodyPosition.y), Round(pose.bodyPosition.z) }, rotation = new[] { Round(q.x), Round(q.y), Round(q.z), Round(q.w) } },
                    grounded = doGround && bodyHandler != null,
                    groundShift = doGround && bodyHandler != null ? Round(groundShift) : (float?)null,
                    preview = rendered
                });
                return new PoseOutcome { result = summary, pose = pose, path = outPath };
            }
            finally
            {
                bodyHandler?.Dispose();
                if (work != null) Object.DestroyImmediate(work);
                if (body != null) Object.DestroyImmediate(body);
                if (previewScene.HasValue) EditorSceneManager.ClosePreviewScene(previewScene.Value);
            }
        }

        private static float Round(float v) => (float)Math.Round(v, 4);

        // ---------------------------------------------------------------------------------------------------------
        // Muscle names

        private static readonly Regex s_Finger = new Regex(@"^(Left|Right) (Thumb|Index|Middle|Ring|Little) (.+)$");

        /// <summary>
        /// The property a humanoid clip stores muscle <paramref name="i"/> under: its name, except fingers, which clips
        /// write as "LeftHand.Thumb.1 Stretched" for the muscle "Left Thumb 1 Stretched".
        /// </summary>
        internal static string ClipProperty(int i)
        {
            string name = HumanTrait.MuscleName[i];
            var m = s_Finger.Match(name);
            return m.Success ? $"{m.Groups[1].Value}Hand.{m.Groups[2].Value}.{m.Groups[3].Value}" : name;
        }

        private static string Key(string name) => Regex.Replace(name ?? "", @"[\s\-_.]", "").ToLowerInvariant();

        private static Dictionary<string, int> s_ByKey;

        /// <summary>The muscle a name gives: the muscle's name or its clip property, ignoring case, spaces, '-', '_' and '.'; -1 when none.</summary>
        internal static int MuscleIndex(string name)
        {
            if (s_ByKey == null)
            {
                var d = new Dictionary<string, int>();
                for (int i = 0; i < HumanTrait.MuscleCount; i++) { d[Key(HumanTrait.MuscleName[i])] = i; d[Key(ClipProperty(i))] = i; }
                s_ByKey = d;
            }
            return s_ByKey.TryGetValue(Key(name), out int index) ? index : -1;
        }

        /// <summary>"Muscle=value;..." to muscle index and value; invalid usage for an unknown name ("Did you mean"), a bad number or one outside -1..1.</summary>
        internal static Dictionary<int, float> ParseMuscles(string text)
        {
            var result = new Dictionary<int, float>();
            foreach (string raw in (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string pair = raw.Trim();
                if (pair.Length == 0) continue;
                int eq = pair.LastIndexOf('=');
                if (eq <= 0) throw new AnimUsageException($"--muscles '{pair}' isn't Muscle=value: write it as \"Spine Front-Back=0.4\".");
                string name = pair.Substring(0, eq).Trim();
                int index = MuscleIndex(name);
                if (index < 0)
                    throw new AnimUsageException($"No muscle '{name}'." + AnimationErrors.Hint(name, HumanTrait.MuscleName, "Muscles", "cliext.anim pose --list true"));
                float value;
                try { value = (float)ValueText.Parse(pair.Substring(eq + 1).Trim(), typeof(float)); }
                catch (ArgumentException) { throw new AnimUsageException($"--muscles {name}: '{pair.Substring(eq + 1).Trim()}' isn't a number: give one from -1 to 1."); }
                if (float.IsNaN(value) || value < -1 || value > 1)
                    throw new AnimUsageException($"--muscles {HumanTrait.MuscleName[index]}={ValueText.Format(value)} is outside -1 to 1 (the muscle's limits in the avatar).");
                if (result.ContainsKey(index)) throw new AnimUsageException($"--muscles gives {HumanTrait.MuscleName[index]} twice.");
                result[index] = value;
            }
            return result;
        }

        private static bool? ParseGround(string ground)
        {
            string g = (ground ?? "auto").Trim().ToLowerInvariant();
            if (g == "" || g == "auto") return null;
            if (g == "true" || g == "on" || g == "yes") return true;
            if (g == "false" || g == "off" || g == "no") return false;
            throw new AnimUsageException($"--ground '{ground}': use auto, true or false.");
        }

        // ---------------------------------------------------------------------------------------------------------
        // Paths, models and the base pose

        private static string OutputPath(string output)
        {
            string p = AnimationErrors.AssetPath(output);
            if (p.Length == 0) throw new AnimUsageException("Pass --output, the .anim to write, such as Assets/Animation/Poses/Cower.anim (or --list true to only list the muscles).");
            if (!p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) throw new AnimUsageException($"--output '{output}' isn't under Assets/: give a project path such as Assets/Animation/Poses/Cower.anim.");
            string ext = Path.GetExtension(p);
            if (ext.Length == 0) p += ".anim";
            else if (!ext.Equals(".anim", StringComparison.OrdinalIgnoreCase)) throw new AnimUsageException($"--output '{output}' isn't an .anim path.");
            return p;
        }

        private static string PreviewPath(string preview)
        {
            string p = preview.Trim();
            if (!p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new AnimUsageException($"--preview '{preview}' isn't a .png path.");
            return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(CliExtPaths.ProjectRoot, p));
        }

        private static GameObject ModelAt(string model)
        {
            string p = AnimationErrors.AssetPath(model);
            var go = p.Length > 0 ? AssetDatabase.LoadAssetAtPath<GameObject>(p) : null;
            if (go != null) return go;
            var main = p.Length > 0 ? AssetDatabase.LoadMainAssetAtPath(p) : null;
            if (main == null) throw new AnimNotFoundException($"No model or prefab at '{model}'. Import the character's model (.fbx, ...) into Assets/ first, or pass an existing model's path or GUID.");
            throw new AnimUsageException($"--model '{model}' is {AnimationErrors.A(main.GetType().Name)}, not a model or prefab.");
        }

        /// <summary>The humanoid Animator on the body (its avatar, or the model file's own humanoid avatar when it has none).</summary>
        private static Animator HumanAnimator(GameObject body, string given, GameObject source)
        {
            var animator = body.GetComponentInChildren<Animator>(true);
            string path = AssetDatabase.GetAssetPath(source);
            var avatar = animator != null && animator.avatar != null ? animator.avatar : AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            string name = string.IsNullOrWhiteSpace(given) ? path : given.Trim();
            if (avatar == null) throw new AnimUsageException($"'{name}' has no avatar: set its rig to Humanoid (cliext.import batch --set animationType=Human) and reimport.");
            if (!avatar.isValid) throw new AnimUsageException($"'{name}''s avatar isn't valid: check the rig's bone mapping (Rig tab, Configure).");
            if (!avatar.isHuman) throw new AnimUsageException($"'{name}' has a generic avatar: a pose clip needs a humanoid one (rig animationType=Human).");
            if (animator == null) animator = body.AddComponent<Animator>();
            if (animator.avatar == null) animator.avatar = avatar;
            return animator;
        }

        private static Animator SceneCharacter(string name)
        {
            var go = ProjectSettingsCommands.FindSceneObject(name, "--from-scene");
            var animator = go.GetComponentInChildren<Animator>(true);
            if (animator == null || animator.avatar == null) throw new AnimUsageException($"--from-scene '{name}' has no Animator with an avatar.");
            if (!animator.avatar.isValid || !animator.avatar.isHuman) throw new AnimUsageException($"--from-scene '{name}''s avatar isn't a valid humanoid one.");
            return animator;
        }

        private static GameObject PrefabOf(GameObject sceneObject)
        {
            var src = PrefabUtility.GetCorrespondingObjectFromOriginalSource(sceneObject);
            return src != null ? src : null;
        }

        /// <summary>Reads every muscle and the root from a humanoid clip at <paramref name="time"/> (a muscle it doesn't animate is 0).</summary>
        private static void SampleClip(AnimationClip clip, float time, ref HumanPose pose)
        {
            var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator) && b.path == "").ToDictionary(b => b.propertyName, b => b);
            float Read(string property, float fallback) => bindings.TryGetValue(property, out var b) ? AnimationUtility.GetEditorCurve(clip, b).Evaluate(time) : fallback;
            for (int i = 0; i < HumanTrait.MuscleCount; i++) pose.muscles[i] = Read(ClipProperty(i), 0);
            pose.bodyPosition = new Vector3(Read("RootT.x", 0), Read("RootT.y", 1), Read("RootT.z", 0));
            var q = new Quaternion(Read("RootQ.x", 0), Read("RootQ.y", 0), Read("RootQ.z", 0), Read("RootQ.w", 1));
            pose.bodyRotation = q.x == 0 && q.y == 0 && q.z == 0 && q.w == 0 ? Quaternion.identity : q.normalized;
        }

        /// <summary>The lowest world height of the body's human bones.</summary>
        private static float LowestBone(Animator animator)
        {
            float low = float.MaxValue;
            foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (b == HumanBodyBones.LastBone) continue;
                var t = animator.GetBoneTransform(b);
                if (t != null) low = Mathf.Min(low, t.position.y);
            }
            return low == float.MaxValue ? 0 : low;
        }

        /// <summary>
        /// The body as drawn: each skinned mesh baked in its current pose, other renderers' bounds, and the human bones
        /// (a big head mesh can sit well above the Head bone).
        /// </summary>
        private static readonly List<Vector3> s_Vertices = new List<Vector3>();

        private static Bounds BodyBounds(GameObject body, Animator animator)
        {
            var bounds = new Bounds(animator.GetBoneTransform(HumanBodyBones.Hips).position, Vector3.zero);
            foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (b == HumanBodyBones.LastBone) continue;
                var t = animator.GetBoneTransform(b);
                if (t != null) bounds.Encapsulate(t.position);
            }
            var baked = new Mesh();
            try
            {
                foreach (var r in body.GetComponentsInChildren<Renderer>(true))
                {
                    if (r is SkinnedMeshRenderer smr)
                    {
                        if (smr.sharedMesh == null) continue;
                        // Every baked vertex in world space: the baked mesh's bounds can be stale (they didn't follow the pose).
                        smr.BakeMesh(baked, true);
                        baked.GetVertices(s_Vertices);
                        var toWorld = smr.transform.localToWorldMatrix;
                        foreach (var v in s_Vertices) bounds.Encapsulate(toWorld.MultiplyPoint3x4(v));
                    }
                    else if (r is MeshRenderer) bounds.Encapsulate(r.bounds);
                }
            }
            finally { Object.DestroyImmediate(baked); }
            return bounds;
        }

        // ---------------------------------------------------------------------------------------------------------
        // Preview

        /// <summary>Renders the posed body in its preview scene from the front three-quarter view to a 768x768 PNG. Returns the path.</summary>
        private static string RenderPreview(GameObject body, Scene scene, string path, float floor)
        {
            var animator = body.GetComponentInChildren<Animator>(true);
            var bounds = BodyBounds(body, animator);
            bounds.Encapsulate(new Vector3(bounds.center.x, floor, bounds.center.z));
            bounds.Expand(bounds.size.magnitude * 0.12f + 0.05f);

            var lightGo = new GameObject("cliext pose light") { hideFlags = HideFlags.HideAndDontSave };
            var camGo = new GameObject("cliext pose camera") { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture rt = null;
            Texture2D tex = null;
            GameObject floorGo = null;
            try
            {
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.2f;
                lightGo.transform.rotation = Quaternion.Euler(40, 150, 0);

                // A floor where the bind pose stands, so a floating or sunk pose shows.
                floorGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
                floorGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(floorGo, scene);
                Object.DestroyImmediate(floorGo.GetComponent<Collider>());
                floorGo.transform.position = new Vector3(bounds.center.x, floor, bounds.center.z);
                floorGo.transform.localScale = Vector3.one * Mathf.Max(0.2f, bounds.size.magnitude * 0.3f);

                var cam = camGo.AddComponent<Camera>();
                cam.scene = scene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.22f, 0.23f, 0.26f, 1);
                cam.fieldOfView = 30;
                cam.nearClipPlane = 0.01f;
                var forward = body.transform.forward;
                var dir = Quaternion.AngleAxis(-30, Vector3.up) * forward + Vector3.up * 0.25f;
                float distance = bounds.extents.magnitude / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                camGo.transform.position = bounds.center + dir.normalized * distance;
                camGo.transform.LookAt(bounds.center);
                cam.farClipPlane = distance * 4;

                const int size = 768;
                rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                var request = new RenderPipeline.StandardRequest { destination = rt };
                if (GraphicsSettings.currentRenderPipeline != null && RenderPipeline.SupportsRenderRequest(cam, request))
                    RenderPipeline.SubmitRenderRequest(cam, request);
                else
                    cam.Render();
                var active = RenderTexture.active;
                RenderTexture.active = rt;
                tex = new Texture2D(size, size, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
                RenderTexture.active = active;
                cam.targetTexture = null;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, tex.EncodeToPNG());
                return path;
            }
            finally
            {
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tex != null) Object.DestroyImmediate(tex);
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(lightGo);
                if (floorGo != null) Object.DestroyImmediate(floorGo);
            }
        }
    }
}
