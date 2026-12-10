using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;

namespace FTEffects.Editor
{
    /// Edit-mode preview: builds the same controller the NDMF build makes (in memory), drives it with slider values
    /// through a PlayableGraph and samples it with AnimationMode, which reverts every touched property on stop.
    /// When the avatar merges a VRCFT face tracking animator, its layers are put in front of the effect layers in one
    /// combined controller (as Modular Avatar merges them), so the face itself moves too.
    [InitializeOnLoad]
    internal static class FTEffectsPreview
    {
        public const string ProxyPrefix = "OSCm/Proxy/";

        private static FTEffectsComponent _target;
        private static FTBuildResult _build;
        private static PlayableGraph _graph;
        private static AnimatorControllerPlayable _playable;
        private static AnimationModeDriver _driver;
        private static double _lastTick;
        private static float _time;
        private static Animator _detachedAnimator;
        private static Avatar _detachedAvatar;

        // Face tracking (VRCFT) controller running under the effects.
        private static AnimatorController _ftController;
        private static bool _ftActive;
        private static AnimatorController _combined;
        private static int _layerOffset;
        private static readonly Dictionary<string, AnimatorControllerParameterType> FtParamTypes = new Dictionary<string, AnimatorControllerParameterType>();
        private static readonly Dictionary<string, float> FtDefaults = new Dictionary<string, float>();
        private static List<string> _ftInputs = new List<string>();
        // Parameters the face tracking controller animates itself (e.g. smoothed outputs); never set from here.
        private static readonly HashSet<string> FtAnimated = new HashSet<string>();

        /// Slider values by parameter name. Kept across preview sessions.
        public static readonly Dictionary<string, float> Values = new Dictionary<string, float>();

        /// Run the avatar's face tracking animator in the preview, if one is found.
        public static bool IncludeFaceTracking
        {
            get => EditorPrefs.GetBool("FTEffects.Preview.IncludeFaceTracking", true);
            set
            {
                if (value == IncludeFaceTracking) return;
                EditorPrefs.SetBool("FTEffects.Preview.IncludeFaceTracking", value);
                Rebuild();
            }
        }

        static FTEffectsPreview()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.playModeStateChanged += s =>
            {
                if (s == PlayModeStateChange.ExitingEditMode) Stop();
            };
            EditorApplication.quitting += Stop;
            // Never save the scene with the Avatar detached.
            EditorSceneManager.sceneSaving += (_, __) => RestoreHumanoid(keepRecord: true);
            EditorSceneManager.sceneSaved += _ => ReapplyHumanoidSuppression();
        }

        public static bool IsActive => _target != null;
        public static bool IsActiveFor(FTEffectsComponent comp) => _target != null && _target == comp;
        public static FTBuildResult CurrentBuild => _build;

        /// Name of the face tracking controller running in the preview, or null.
        public static string FaceTrackingControllerName => _ftActive && _ftController != null ? _ftController.name : null;
        public static AnimatorController FaceTrackingController => _ftActive ? _ftController : null;
        public static IReadOnlyList<string> FaceTrackingInputList => _ftActive ? _ftInputs : new List<string>();

        public static float GetValue(FTEffectsComponent comp, string param)
        {
            if (Values.TryGetValue(param, out var v)) return v;
            return DefaultValue(comp, param);
        }

        public static void SetValue(string param, float value) => Values[param] = value;

        public static float DefaultValue(FTEffectsComponent comp, string param)
        {
            if (param == FTEffectsBuilder.OneParameter || param == comp.masterParameter ||
                param == comp.lipActiveParameter || param == comp.eyeActiveParameter) return 1f;
            // Start where the face tracking setup starts its raw value (e.g. eyelids half open).
            var raw = param.StartsWith(ProxyPrefix) ? param.Substring(ProxyPrefix.Length) : param;
            if (FtDefaults.TryGetValue(raw, out var d)) return d;
            return 0f;
        }

        public static Transform FindAvatarRoot(FTEffectsComponent comp)
        {
            var desc = comp.GetComponentInParent<VRCAvatarDescriptor>(true);
            return desc != null ? desc.transform : null;
        }

        /// The face tracking controller: the component's override, else the first FX Merge Animator on the avatar
        /// whose controller uses VRCFT (FT/v2/*) parameters. Works with any VRCFT template.
        public static AnimatorController FindFaceTrackingController(FTEffectsComponent comp, Transform avatarRoot)
        {
            if (comp.previewFaceTrackingController is AnimatorController manual) return manual;
            if (avatarRoot == null) return null;
            return avatarRoot.GetComponentsInChildren<ModularAvatarMergeAnimator>(true)
                .Where(m => m.enabled && m.layerType == VRCAvatarDescriptor.AnimLayerType.FX)
                .Select(m => m.animator as AnimatorController)
                .FirstOrDefault(ac => ac != null && ac.parameters.Any(p => p.name.StartsWith("FT/v2/")));
        }

        private static readonly System.Text.RegularExpressions.Regex SyncBit =
            new System.Text.RegularExpressions.Regex(@"(\d|Negative)$");

        /// Slider keys for every face tracking input of a controller: float FT/v2/* parameters (binary sync bits
        /// skipped), using the smoothed OSCm/Proxy/* name when the template provides one.
        public static List<string> FaceTrackingInputs(AnimatorController ft)
        {
            if (ft == null) return new List<string>();
            var names = new HashSet<string>(ft.parameters.Select(p => p.name));
            return ft.parameters
                .Where(p => p.type == AnimatorControllerParameterType.Float && p.name.StartsWith("FT/v2/") && !SyncBit.IsMatch(p.name))
                .Select(p => names.Contains(ProxyPrefix + p.name) ? ProxyPrefix + p.name : p.name)
                .Distinct()
                .ToList();
        }

        /// Returns an error message, or null on success.
        public static string Start(FTEffectsComponent comp)
        {
            Stop();

            var root = FindAvatarRoot(comp);
            if (root == null) return "The component must be inside an avatar (VRC Avatar Descriptor).";
            var animator = root.GetComponent<Animator>();
            if (animator == null) return "The avatar root has no Animator component.";

            _target = comp;
            _driver = ScriptableObject.CreateInstance<AnimationModeDriver>();
            _driver.name = "FT Effects Preview";

            if (!BuildController(root))
            {
                Stop();
                return "Failed to build the preview controller. See the console.";
            }

            SuppressHumanoid(animator);
            AnimationMode.StartAnimationMode(_driver);
            CreateGraph(animator);
            _lastTick = EditorApplication.timeSinceStartup;
            _time = 0;
            EditorApplication.update += Tick;
            return null;
        }

        /// Rebuild after the effect configuration changed. Animation mode is stopped while building
        /// so that auto-generated off clips read the avatar's real resting values.
        public static void Rebuild()
        {
            if (_target == null) return;
            var comp = _target;
            var root = FindAvatarRoot(comp);
            var animator = root != null ? root.GetComponent<Animator>() : null;
            if (animator == null)
            {
                Stop();
                return;
            }

            DestroyGraph();
            if (AnimationMode.InAnimationMode(_driver)) AnimationMode.StopAnimationMode(_driver);
            if (!BuildController(root))
            {
                Stop();
                return;
            }

            SuppressHumanoid(animator);
            AnimationMode.StartAnimationMode(_driver);
            CreateGraph(animator);
        }

        public static void Stop()
        {
            EditorApplication.update -= Tick;
            DestroyGraph();
            if (_driver != null && AnimationMode.InAnimationMode(_driver)) AnimationMode.StopAnimationMode(_driver);
            RestoreHumanoid(keepRecord: false);
            if (_driver != null) Object.DestroyImmediate(_driver);
            _driver = null;
            _target = null;
            SceneView.RepaintAll();
        }

        /// For Stateful effects: whether the layer is in the On state, and whether it's mid-transition.
        public static bool TryGetStatefulState(FTEffect effect, out bool on, out bool transitioning)
        {
            on = false;
            transitioning = false;
            if (_build == null || !_graph.IsValid() || !_build.StatefulLayers.TryGetValue(effect, out var layer)) return false;
            on = _playable.GetCurrentAnimatorStateInfo(layer + _layerOffset).IsName("On");
            transitioning = _playable.IsInTransition(layer + _layerOffset);
            return true;
        }

        private static bool BuildController(Transform root)
        {
            try
            {
                _build = FTEffectsBuilder.Build(_target, root, null);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                return false;
            }

            return true;
        }

        /// A humanoid Animator always writes a full body pose; with no muscle curves that's the curled "muscle zero"
        /// pose. Detach the Avatar while previewing so the Animator behaves as generic, and put it back on stop
        /// (and around scene saves). Not routed through AnimationMode, which would restore it on every sample.
        private static void SuppressHumanoid(Animator animator)
        {
            if (_detachedAnimator == animator && animator.avatar == null) return;
            if (animator.avatar == null) return;
            _detachedAnimator = animator;
            _detachedAvatar = animator.avatar;
            animator.avatar = null;
        }

        private static void RestoreHumanoid(bool keepRecord)
        {
            if (_detachedAnimator == null) return;
            if (_detachedAnimator.avatar == null) _detachedAnimator.avatar = _detachedAvatar;
            if (keepRecord) return;
            _detachedAnimator = null;
            _detachedAvatar = null;
        }

        private static void ReapplyHumanoidSuppression()
        {
            if (_target == null || _detachedAnimator == null) return;
            _detachedAnimator.avatar = null;
            if (_graph.IsValid())
            {
                DestroyGraphOnly();
                CreateGraph(_detachedAnimator);
            }
        }

        private static void CreateGraph(Animator animator)
        {
            FtParamTypes.Clear();
            FtDefaults.Clear();
            FtAnimated.Clear();
            _ftInputs = new List<string>();
            _ftController = IncludeFaceTracking ? FindFaceTrackingController(_target, animator.transform) : null;
            _ftActive = _ftController != null;
            _layerOffset = 0;

            var controller = _build.Controller;
            if (_ftActive)
            {
                foreach (var p in _ftController.parameters)
                {
                    FtParamTypes[p.name] = p.type;
                    FtDefaults[p.name] = p.type == AnimatorControllerParameterType.Float ? p.defaultFloat
                        : p.type == AnimatorControllerParameterType.Int ? p.defaultInt
                        : p.defaultBool ? 1f : 0f;
                }

                // Defaults declared by MA Parameters (e.g. eyelids half open, smoothing amount) override the controller's.
                foreach (var mp in animator.GetComponentsInChildren<ModularAvatarParameters>(true))
                foreach (var p in mp.parameters)
                    if (p.HasDefaultValue && !p.isPrefix && FtParamTypes.ContainsKey(p.nameOrPrefix))
                        FtDefaults[p.nameOrPrefix] = p.defaultValue;

                foreach (var clip in _ftController.animationClips.Distinct())
                foreach (var b in AnimationUtility.GetCurveBindings(clip))
                    if (b.type == typeof(Animator) && b.path == "") FtAnimated.Add(b.propertyName);

                _ftInputs = FaceTrackingInputs(_ftController);
                _combined = Combine(_ftController, _build.Controller);
                _layerOffset = _ftController.layers.Length;
                controller = _combined;
            }

            AddEyeLookLayer(controller, animator.transform);

            _graph = PlayableGraph.Create("FT Effects Preview");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(_graph, "FT Effects", animator);
            _playable = AnimatorControllerPlayable.Create(_graph, controller);
            output.SetSourcePlayable(_playable);

            foreach (var kv in FtDefaults) SetParam(_playable, kv.Key, kv.Value);
        }

        /// An in-memory controller with the face tracking layers first and the effect layers after, sharing their
        /// state machines (nothing is copied into or changed in the assets).
        private static AnimatorController Combine(AnimatorController ft, AnimatorController fx)
        {
            var combined = new AnimatorController { name = "FT Effects Preview (with face tracking)", hideFlags = HideFlags.HideAndDontSave };
            var seen = new HashSet<string>();
            var parameters = ft.parameters.Concat(fx.parameters).Where(p => seen.Add(p.name)).ToList();
            // Templates may use parameters they don't declare (MA adds them at build time); declare them as floats.
            var used = new HashSet<string>();
            foreach (var l in ft.layers) CollectUsedParameters(l.stateMachine, used);
            parameters.AddRange(used.Where(seen.Add).Select(n => new AnimatorControllerParameter
                { name = n, type = AnimatorControllerParameterType.Float }));
            combined.parameters = parameters.ToArray();
            var layers = ft.layers.ToList();
            var offset = layers.Count;
            foreach (var l in fx.layers)
            {
                if (l.syncedLayerIndex >= 0) l.syncedLayerIndex += offset;
                layers.Add(l);
            }

            combined.layers = layers.ToArray();
            return combined;
        }

        // ------------------------------------------------------------------ Eye look
        // VRChat rotates the eye bones itself from eye tracking (no animator does it), using the descriptor's eye look
        // poses. The preview emulates that with an extra layer, driven by the smoothed values when the template has them.

        private const string EyeLayerName = "FT Effects Preview: eye look";
        private const string EyePrefix = "FTFX/Preview/";
        private static readonly string[] EyeInputs = { "FT/v2/EyeLeftX", "FT/v2/EyeRightX", "FT/v2/EyeY" };
        // Eye parameters the preview sets each tick: layer parameter name → raw input name.
        private static readonly Dictionary<string, string> EyeDriven = new Dictionary<string, string>();

        private static string EyeParam(string raw)
        {
            if (_ftActive && FtAnimated.Contains(ProxyPrefix + raw)) return ProxyPrefix + raw;
            EyeDriven[EyePrefix + raw] = raw;
            return EyePrefix + raw;
        }

        private static void AddEyeLookLayer(AnimatorController controller, Transform root)
        {
            EyeDriven.Clear();
            var existing = controller.layers.ToList().FindIndex(l => l.name == EyeLayerName);
            if (existing >= 0) controller.RemoveLayer(existing);

            var desc = root.GetComponent<VRCAvatarDescriptor>();
            if (desc == null || !desc.enableEyeLook) return;
            var eyes = desc.customEyeLookSettings;
            if (eyes.leftEye == null && eyes.rightEye == null) return;

            var lx = EyeParam(EyeInputs[0]);
            var rx = EyeParam(EyeInputs[1]);
            var y = EyeParam(EyeInputs[2]);
            const string one = EyePrefix + "One";
            foreach (var name in new[] { lx, rx, y, one })
                if (controller.parameters.All(p => p.name != name))
                    controller.AddParameter(new AnimatorControllerParameter
                        { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = name == one ? 1f : 0f });

            var root2D = new BlendTree { name = "Eye look", blendType = BlendTreeType.Direct, hideFlags = HideFlags.HideAndDontSave };
            var children = new List<ChildMotion>();
            void AddEye(Transform bone, bool left, string xParam)
            {
                if (bone == null) return;
                var path = AnimationUtility.CalculateTransformPath(bone, root);
                Quaternion Pose(VRCAvatarDescriptor.CustomEyeLookSettings.EyeRotations r) => left || r.linked ? r.left : r.right;
                var tree = new BlendTree
                {
                    name = left ? "Left eye" : "Right eye", blendType = BlendTreeType.FreeformCartesian2D,
                    blendParameter = xParam, blendParameterY = y, hideFlags = HideFlags.HideAndDontSave
                };
                tree.AddChild(RotationClip(path, Pose(eyes.eyesLookingStraight)), Vector2.zero);
                tree.AddChild(RotationClip(path, Pose(eyes.eyesLookingLeft)), new Vector2(-1, 0));
                tree.AddChild(RotationClip(path, Pose(eyes.eyesLookingRight)), new Vector2(1, 0));
                tree.AddChild(RotationClip(path, Pose(eyes.eyesLookingUp)), new Vector2(0, 1));
                tree.AddChild(RotationClip(path, Pose(eyes.eyesLookingDown)), new Vector2(0, -1));
                children.Add(new ChildMotion { motion = tree, directBlendParameter = one, timeScale = 1 });
            }

            AddEye(eyes.leftEye, true, lx);
            AddEye(eyes.rightEye, false, rx);
            root2D.children = children.ToArray();

            var sm = new AnimatorStateMachine { name = EyeLayerName, hideFlags = HideFlags.HideAndDontSave };
            var state = sm.AddState("Eye look");
            state.motion = root2D;
            state.writeDefaultValues = true;
            controller.AddLayer(new AnimatorControllerLayer
            {
                name = EyeLayerName, stateMachine = sm, defaultWeight = 1f, blendingMode = AnimatorLayerBlendingMode.Override
            });
        }

        private static AnimationClip RotationClip(string path, Quaternion q)
        {
            var clip = new AnimationClip { hideFlags = HideFlags.HideAndDontSave };
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.x", AnimationCurve.Constant(0, 1, q.x));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.y", AnimationCurve.Constant(0, 1, q.y));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.z", AnimationCurve.Constant(0, 1, q.z));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.w", AnimationCurve.Constant(0, 1, q.w));
            return clip;
        }

        private static float SliderValue(string raw) =>
            Values.ContainsKey(ProxyPrefix + raw) ? GetValue(_target, ProxyPrefix + raw) : GetValue(_target, raw);

        private static void CollectUsedParameters(AnimatorStateMachine sm, HashSet<string> used)
        {
            if (sm == null) return;
            foreach (var t in sm.anyStateTransitions.Concat<AnimatorTransitionBase>(sm.entryTransitions))
            foreach (var c in t.conditions) used.Add(c.parameter);
            foreach (var cs in sm.states)
            {
                var st = cs.state;
                foreach (var t in st.transitions)
                foreach (var c in t.conditions) used.Add(c.parameter);
                if (st.speedParameterActive) used.Add(st.speedParameter);
                if (st.timeParameterActive) used.Add(st.timeParameter);
                if (st.mirrorParameterActive) used.Add(st.mirrorParameter);
                if (st.cycleOffsetParameterActive) used.Add(st.cycleOffsetParameter);
                CollectUsedParameters(st.motion as BlendTree, used);
            }

            foreach (var child in sm.stateMachines) CollectUsedParameters(child.stateMachine, used);
            used.Remove("");
            used.Remove(null);
        }

        private static void CollectUsedParameters(BlendTree tree, HashSet<string> used)
        {
            if (tree == null) return;
            if (tree.blendType == BlendTreeType.Direct)
            {
                foreach (var c in tree.children) used.Add(c.directBlendParameter);
            }
            else
            {
                used.Add(tree.blendParameter);
                if (tree.blendType != BlendTreeType.Simple1D) used.Add(tree.blendParameterY);
            }

            foreach (var c in tree.children) CollectUsedParameters(c.motion as BlendTree, used);
        }

        private static void SetParam(AnimatorControllerPlayable playable, string name, float value)
        {
            if (FtAnimated.Contains(name) || !FtParamTypes.TryGetValue(name, out var type)) return;
            switch (type)
            {
                case AnimatorControllerParameterType.Float: playable.SetFloat(name, value); break;
                case AnimatorControllerParameterType.Int: playable.SetInteger(name, Mathf.RoundToInt(value)); break;
                case AnimatorControllerParameterType.Bool: playable.SetBool(name, value > 0.5f); break;
            }
        }

        private static void DestroyGraphOnly()
        {
            if (_graph.IsValid()) _graph.Destroy();
            if (_combined != null) Object.DestroyImmediate(_combined);
            _combined = null;
            _ftActive = false;
        }

        private static void DestroyGraph()
        {
            DestroyGraphOnly();
            if (_build?.Controller != null) Object.DestroyImmediate(_build.Controller);
            _build = null;
        }

        private static void Tick()
        {
            if (_target == null || !_graph.IsValid() || _driver == null)
            {
                Stop();
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            var dt = Mathf.Clamp((float)(now - _lastTick), 0f, 0.1f);
            _lastTick = now;
            _time += dt;

            var ft = _ftActive;
            if (ft)
            {
                // Act like VRCFT on the local client: write the raw inputs and let the template do the rest
                // (e.g. OSCmooth smoothing into OSCm/Proxy/*). A slider for OSCm/Proxy/X also drives raw X.
                SetParam(_playable, "IsLocal", 1f);
                SetParam(_playable, _target.lipActiveParameter, GetValue(_target, _target.lipActiveParameter));
                SetParam(_playable, _target.eyeActiveParameter, GetValue(_target, _target.eyeActiveParameter));
                foreach (var key in _ftInputs.Concat(Values.Keys).Distinct())
                {
                    // A slider on the smoothed OSCm/Proxy/X name drives raw X; the template smooths it back.
                    var v = GetValue(_target, key);
                    SetParam(_playable, key, v);
                    if (key.StartsWith(ProxyPrefix)) SetParam(_playable, key.Substring(ProxyPrefix.Length), v);
                }
            }

            // The effects read the slider values directly. A template's smoothed outputs (animated parameters) don't
            // read back from a preview playable, and this keeps the effects independent of the template.
            foreach (var p in _build.Controller.parameters.Where(p => p.type == AnimatorControllerParameterType.Float))
                if ((!ft || !FtParamTypes.ContainsKey(p.name)) && !p.name.StartsWith(EyePrefix))
                    _playable.SetFloat(p.name, GetValue(_target, p.name));

            foreach (var kv in EyeDriven) _playable.SetFloat(kv.Key, SliderValue(kv.Value));

            AnimationMode.BeginSampling();
            AnimationMode.SamplePlayableGraph(_graph, 0, _time);
            AnimationMode.EndSampling();

            SceneView.RepaintAll();
        }
    }
}
