using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AnimatorAsCode.V1;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FTEffects.Editor
{
    public sealed class FTBuildResult
    {
        public AnimatorController Controller;
        /// Layer index in Controller for each Stateful effect.
        public readonly Dictionary<FTEffect, int> StatefulLayers = new Dictionary<FTEffect, int>();
        public readonly List<string> Warnings = new List<string>();
    }

    /// Generates the FX animator controller from an FTEffectsComponent. Shared by the NDMF build and the editor preview,
    /// so the preview runs exactly what will be uploaded.
    public static class FTEffectsBuilder
    {
        public const string OneParameter = "FTFX/One";
        private const float RequirementThreshold = 0.5f;

        /// <param name="provider">Asset container provider. Null keeps every generated asset in memory (preview).</param>
        public static FTBuildResult Build(FTEffectsComponent comp, Transform avatarRoot, IAacAssetContainerProvider provider)
        {
            var result = new FTBuildResult();
            var aac = AacV1.Create(new AacConfiguration
            {
                SystemName = "FTFX_" + Sanitize(comp.name),
                AnimatorRoot = avatarRoot,
                DefaultValueRoot = avatarRoot,
                AssetKey = "FTFX",
                AssetContainer = null,
                ContainerMode = provider == null ? AacConfiguration.Container.Never : AacConfiguration.Container.Everything,
                AssetContainerProvider = provider,
                DefaultsProvider = new AacDefaultsProvider(writeDefaults: true)
            });

            var ctrl = aac.NewAnimatorController("FT Effects");
            result.Controller = ctrl.AnimatorController;

            var effects = comp.effects.Where(e => e != null && e.enabled).ToList();

            // ---- Gate + Blend effects: additive layers.
            // Each effect's clips use its rest pose as additive reference pose, so an effect only adds its difference
            // from rest. Effects that touch the same property go into different layers: additive layers stack
            // properly (rotations included), while children of one Direct blend tree would be averaged.
            var directEffects = effects.Where(e => e.mode != FTEffectMode.Stateful).ToList();
            var groups = GroupWithoutOverlap(directEffects);

            if (groups.Count > 0)
            {
                // Additive layers add onto whatever the stream holds. When nothing else writes a property in a frame
                // (Write Defaults off avatars, or the editor preview) that's last frame's value, and the effect would
                // stack up every frame. So an override layer writes the rest pose of every affected property first.
                // It also keeps the first layer of the controller an override layer, which Unity requires.
                var allClips = directEffects.SelectMany(EffectClips).Distinct().ToArray();
                var baseRest = MakeRestClip(aac, allClips, avatarRoot, "Rest base", result);
                ctrl.NewLayer("Rest base").NewState("Rest").WithAnimation(baseRest).WithWriteDefaultsSetTo(true);
            }
            for (var g = 0; g < groups.Count; g++)
            {
                var layer = ctrl.NewLayer($"Effects {g}").WithBlendingMode(AnimatorLayerBlendingMode.Additive);
                var one = layer.FloatParameter(OneParameter);
                layer.OverrideValue(one, 1f);

                var root = aac.NewBlendTree().Direct();
                var any = false;
                foreach (var effect in groups[g])
                {
                    var clips = EffectClips(effect);
                    if (clips.Length == 0)
                    {
                        result.Warnings.Add($"'{effect.name}': no clips, skipped.");
                        continue;
                    }

                    var rest = MakeRestClip(aac, clips, avatarRoot, effect.name + " rest", result);
                    Motion motion = effect.mode == FTEffectMode.Gate
                        ? BuildGate(aac, layer, effect, rest, result)
                        : BuildBlend(aac, layer, effect, rest, result);
                    if (motion == null) continue;

                    // Requirements: master -> eye -> lip, outermost first. 0 = rest (no change), 1 = effect.
                    foreach (var req in RequirementParameters(comp, effect).Reverse())
                    {
                        var wrapper = aac.NewBlendTree().Simple1D(layer.FloatParameter(req));
                        wrapper.WithAnimation(rest, 0f).WithAnimation(motion, 1f);
                        wrapper.BlendTree.name = $"{effect.name} [{req}]";
                        motion = wrapper.BlendTree;
                    }

                    root.WithAnimation(motion, one);
                    any = true;
                }

                if (any) layer.NewState("FT Effects").WithAnimation(root).WithWriteDefaultsSetTo(true);
            }

            // ---- One layer per Stateful effect
            for (var i = 0; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (effect.mode != FTEffectMode.Stateful) continue;
                if (effect.onClip == null)
                {
                    result.Warnings.Add($"'{effect.name}': no On clip, skipped.");
                    continue;
                }

                var layer = ctrl.NewLayer($"{i}_{Sanitize(effect.name)}");
                var one = layer.FloatParameter(OneParameter);
                layer.OverrideValue(one, 1f);

                var offClip = effect.offClipOverride != null
                    ? effect.offClipOverride
                    : MakeRestClip(aac, new[] { effect.onClip }, avatarRoot, effect.name + " off", result);

                var off = layer.NewState("Off").WithAnimation(offClip).WithWriteDefaultsSetTo(true);
                var on = layer.NewState("On").WithAnimation(effect.onClip).WithWriteDefaultsSetTo(true);

                // Enter: all requirements + all conditions.
                var enterConds = new List<IAacFlCondition>();
                foreach (var req in RequirementParameters(comp, effect))
                    enterConds.Add(layer.FloatParameter(req).IsGreaterThan(RequirementThreshold));
                foreach (var c in effect.conditions.Where(c => !string.IsNullOrEmpty(c.parameter)))
                {
                    var p = layer.FloatParameter(c.parameter);
                    enterConds.Add(c.comparison == FTComparison.Above ? p.IsGreaterThan(c.threshold) : p.IsLessThan(c.threshold));
                }
                if (enterConds.Count == 0) enterConds.Add(one.IsGreaterThan(0.5f));

                var enter = off.TransitionsTo(on).WithTransitionDurationSeconds(effect.fadeIn).When(enterConds[0]);
                for (var k = 1; k < enterConds.Count; k++) enter.And(enterConds[k]);

                // Exit: any single requirement or condition failing (with hysteresis), each as its own OR transition.
                foreach (var req in RequirementParameters(comp, effect))
                    on.TransitionsTo(off).WithTransitionDurationSeconds(effect.fadeOut)
                        .When(layer.FloatParameter(req).IsLessThan(RequirementThreshold));
                foreach (var c in effect.conditions.Where(c => !string.IsNullOrEmpty(c.parameter)))
                {
                    var p = layer.FloatParameter(c.parameter);
                    var exit = c.comparison == FTComparison.Above
                        ? p.IsLessThan(c.threshold - effect.hysteresis)
                        : p.IsGreaterThan(c.threshold + effect.hysteresis);
                    on.TransitionsTo(off).WithTransitionDurationSeconds(effect.fadeOut).When(exit);
                }

                result.StatefulLayers[effect] = result.Controller.layers.Length - 1;
            }

            // The master toggle defaults to ON in the animator. If nothing on the avatar declares the parameter
            // (e.g. no menu item), effects then simply stay enabled instead of being stuck off.
            if (!string.IsNullOrEmpty(comp.masterParameter))
            {
                var ps = result.Controller.parameters;
                foreach (var p in ps)
                    if (p.name == comp.masterParameter && p.type == AnimatorControllerParameterType.Float)
                        p.defaultFloat = 1f;
                result.Controller.parameters = ps;
            }

            return result;
        }

        /// Parameters gating an effect, outermost first.
        public static IEnumerable<string> RequirementParameters(FTEffectsComponent comp, FTEffect effect)
        {
            if (!string.IsNullOrEmpty(comp.masterParameter)) yield return comp.masterParameter;
            if (effect.requiresEyeTracking && !string.IsNullOrEmpty(comp.eyeActiveParameter)) yield return comp.eyeActiveParameter;
            if (effect.requiresLipTracking && !string.IsNullOrEmpty(comp.lipActiveParameter)) yield return comp.lipActiveParameter;
        }

        private static AnimationClip[] EffectClips(FTEffect e) =>
            (e.mode == FTEffectMode.Blend ? e.points.Select(p => p.clip) : new[] { e.onClip, e.offClipOverride })
            .Where(c => c != null).Distinct().ToArray();

        /// Property keys an effect animates. Transform properties are keyed per bone, since euler and quaternion
        /// curves of one bone all drive the same rotation.
        private static HashSet<string> PropertyKeys(FTEffect e)
        {
            var keys = new HashSet<string>();
            foreach (var c in EffectClips(e))
            foreach (var b in AnimationUtility.GetCurveBindings(c).Concat(AnimationUtility.GetObjectReferenceCurveBindings(c)))
                keys.Add(b.type == typeof(Transform) ? $"{b.path}|Transform" : $"{b.path}|{b.type.Name}|{b.propertyName}");
            return keys;
        }

        /// Greedy grouping: each effect joins the first group it doesn't share any property with.
        private static List<List<FTEffect>> GroupWithoutOverlap(List<FTEffect> effects)
        {
            var groups = new List<(List<FTEffect> effects, HashSet<string> keys)>();
            foreach (var e in effects)
            {
                var keys = PropertyKeys(e);
                var group = groups.FirstOrDefault(g => !g.keys.Overlaps(keys));
                if (group.effects == null)
                {
                    group = (new List<FTEffect>(), new HashSet<string>());
                    groups.Add(group);
                }
                group.effects.Add(e);
                group.keys.UnionWith(keys);
            }
            return groups.Select(g => g.effects).ToList();
        }

        /// A copy of the clip that is additive relative to the effect's rest pose.
        private static AnimationClip Additive(AacFlBase aac, AnimationClip src, AnimationClip rest)
        {
            var copy = aac.CopyClip(src).Clip;
            copy.name = src.name + " (additive)";
            var settings = AnimationUtility.GetAnimationClipSettings(copy);
            settings.hasAdditiveReferencePose = true;
            settings.additiveReferencePoseClip = rest;
            settings.additiveReferencePoseTime = 0f;
            AnimationUtility.SetAnimationClipSettings(copy, settings);
            return copy;
        }

        private static Motion BuildGate(AacFlBase aac, AacFlLayer layer, FTEffect effect, AnimationClip rest, FTBuildResult result)
        {
            if (effect.onClip == null)
            {
                result.Warnings.Add($"'{effect.name}': no On clip, skipped.");
                return null;
            }

            Motion on = Additive(aac, effect.onClip, rest);
            Motion off = effect.offClipOverride != null ? Additive(aac, effect.offClipOverride, rest) : rest;

            // Build from the inside out: the last condition wraps the On clip, the first is outermost.
            var inner = on;
            for (var i = effect.conditions.Count - 1; i >= 0; i--)
            {
                var c = effect.conditions[i];
                if (string.IsNullOrEmpty(c.parameter)) continue;
                var s = Mathf.Max(c.softness, 0.0001f);
                var tree = aac.NewBlendTree().Simple1D(layer.FloatParameter(c.parameter));
                if (c.comparison == FTComparison.Above)
                    tree.WithAnimation(off, c.threshold - s).WithAnimation(inner, c.threshold);
                else
                    tree.WithAnimation(inner, c.threshold).WithAnimation(off, c.threshold + s);
                tree.BlendTree.name = $"{effect.name} gate {c.parameter} {(c.comparison == FTComparison.Above ? ">=" : "<=")} {c.threshold}";
                inner = tree.BlendTree;
            }

            return inner;
        }

        private static Motion BuildBlend(AacFlBase aac, AacFlLayer layer, FTEffect effect, AnimationClip rest, FTBuildResult result)
        {
            if (string.IsNullOrEmpty(effect.blendParameter) || effect.points.Count == 0)
            {
                result.Warnings.Add($"'{effect.name}': Blend needs a parameter and at least one point, skipped.");
                return null;
            }

            var tree = aac.NewBlendTree().Simple1D(layer.FloatParameter(effect.blendParameter));
            foreach (var p in effect.points.OrderBy(p => p.threshold))
                tree.WithAnimation(p.clip != null ? (Motion)Additive(aac, p.clip, rest) : rest, p.threshold);
            tree.BlendTree.name = $"{effect.name} blend {effect.blendParameter}";
            return tree.BlendTree;
        }

        /// A one-frame clip holding the avatar's current values for every property the given clips animate.
        public static AnimationClip MakeRestClip(AacFlBase aac, IEnumerable<AnimationClip> clips, Transform avatarRoot, string name, FTBuildResult result)
        {
            var rest = aac.NewClip(name).Clip;
            rest.name = name;
            var root = avatarRoot.gameObject;
            var seen = new HashSet<EditorCurveBinding>();

            foreach (var clip in clips.Where(c => c != null))
            {
                foreach (var b in AnimationUtility.GetCurveBindings(clip))
                {
                    if (!seen.Add(b)) continue;
                    if (TryGetRestValue(root, b, out var v))
                        AnimationUtility.SetEditorCurve(rest, b, AnimationCurve.Constant(0, 1 / 60f, v));
                    else
                        result?.Warnings.Add($"'{name}': couldn't read rest value of {b.path}/{b.propertyName}; it is left out of the off clip.");
                }

                foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                {
                    if (!seen.Add(b)) continue;
                    if (AnimationUtility.GetObjectReferenceValue(root, b, out var obj))
                        AnimationUtility.SetObjectReferenceCurve(rest, b, new[] { new ObjectReferenceKeyframe { time = 0, value = obj } });
                }
            }

            return rest;
        }

        private static bool TryGetRestValue(GameObject root, EditorCurveBinding b, out float value)
        {
            if (AnimationUtility.GetFloatValue(root, b, out value)) return true;

            // Transform euler bindings aren't always readable through GetFloatValue.
            if (b.type == typeof(Transform))
            {
                var t = string.IsNullOrEmpty(b.path) ? root.transform : root.transform.Find(b.path);
                if (t == null) return false;
                var axis = b.propertyName.Length > 0 ? b.propertyName[b.propertyName.Length - 1] : ' ';
                Vector3 v;
                if (b.propertyName.StartsWith("localEulerAngles") || b.propertyName.StartsWith("m_LocalEulerAngles"))
                    v = TransformUtils.GetInspectorRotation(t);
                else if (b.propertyName.StartsWith("m_LocalPosition")) v = t.localPosition;
                else if (b.propertyName.StartsWith("m_LocalScale")) v = t.localScale;
                else if (b.propertyName.StartsWith("m_LocalRotation"))
                {
                    var q = t.localRotation;
                    value = axis == 'x' ? q.x : axis == 'y' ? q.y : axis == 'z' ? q.z : q.w;
                    return true;
                }
                else return false;

                value = axis == 'x' ? v.x : axis == 'y' ? v.y : v.z;
                return true;
            }

            return false;
        }

        private static string Sanitize(string s) => Regex.Replace(s ?? "", @"[^A-Za-z0-9_\- ]", "_");
    }
}
