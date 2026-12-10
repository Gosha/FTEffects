using System;
using System.Collections.Generic;
using UnityEngine;

namespace FTEffects
{
    public enum FTEffectMode
    {
        /// All conditions must pass; the On clip ramps in via soft gates. Lives in the shared Direct blend tree layer.
        Gate,
        /// A 1D blend driven directly by a parameter. Lives in the shared Direct blend tree layer.
        Blend,
        /// Own layer with On/Off states, fade times and hysteresis.
        Stateful
    }

    public enum FTComparison
    {
        /// Fully active when value >= threshold, ramping in from (threshold - softness).
        Above,
        /// Fully active when value <= threshold, ramping out until (threshold + softness).
        Below
    }

    [Serializable]
    public class FTCondition
    {
        public string parameter = "OSCm/Proxy/FT/v2/JawOpen";
        public FTComparison comparison = FTComparison.Above;
        public float threshold = 0.5f;
        [Tooltip("Gate mode: width of the ramp from off to fully on. Small values act as a hard switch.")]
        [Min(0.0001f)] public float softness = 0.01f;
    }

    [Serializable]
    public class FTBlendPoint
    {
        public float threshold;
        [Tooltip("Leave empty for the rest pose (no animation).")]
        public AnimationClip clip;
    }

    [Serializable]
    public class FTEffect
    {
        public string name = "New effect";
        public bool enabled = true;
        public FTEffectMode mode = FTEffectMode.Gate;
        public bool requiresLipTracking = true;
        public bool requiresEyeTracking = false;

        // Gate / Stateful
        public AnimationClip onClip;
        [Tooltip("Optional. When empty, an off clip is generated from the avatar's resting values.")]
        public AnimationClip offClipOverride;
        public List<FTCondition> conditions = new List<FTCondition>();

        // Blend
        public string blendParameter = "OSCm/Proxy/FT/v2/JawOpen";
        public List<FTBlendPoint> points = new List<FTBlendPoint>();

        // Stateful
        [Min(0)] public float fadeIn = 0.5f;
        [Min(0)] public float fadeOut = 0.5f;
        [Tooltip("Exit thresholds are shifted by this amount towards the 'off' side, so the effect doesn't flicker at the edge.")]
        [Min(0)] public float hysteresis = 0.1f;

        // Editor-only UI state
        public bool foldout = true;
    }

    /// Generates an FX layer for face-tracking-driven effects at build time (NDMF + Animator As Code + Modular Avatar).
    [DisallowMultipleComponent]
    [AddComponentMenu("FT Effects/FT Effects")]
    public class FTEffectsComponent : MonoBehaviour
#if VRC_SDK_VRCSDK3
        , VRC.SDKBase.IEditorOnly
#endif
    {
        [Tooltip("Master toggle parameter (float/bool, 1 = on). Leave empty for no master toggle.")]
        public string masterParameter = "FTEffects";
        public string lipActiveParameter = "LipTrackingActive";
        public string eyeActiveParameter = "EyeTrackingActive";

        public List<FTEffect> effects = new List<FTEffect>();

        [Tooltip("Editor preview only. The face tracking animator to run under the effects. Leave empty to detect it " +
                 "automatically (an FX Merge Animator using FT/v2/* parameters).")]
        public RuntimeAnimatorController previewFaceTrackingController;
    }
}
