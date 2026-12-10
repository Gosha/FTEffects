using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FTEffects.Editor
{
    [CustomEditor(typeof(FTEffectsComponent))]
    public class FTEffectsEditor : UnityEditor.Editor
    {
        private const string SmoothedPrefix = "OSCm/Proxy/FT/v2/";
        private const string RawPrefix = "FT/v2/";

        /// Parameters the VRCFT templates provide a smoothed OSCm/Proxy version of.
        private static readonly string[] KnownParameters =
        {
            "EyeLeftX", "EyeRightX", "EyeY", "EyeLidLeft", "EyeLidRight", "EyeSquintLeft", "EyeSquintRight",
            "BrowExpressionLeft", "BrowExpressionRight",
            "JawOpen", "JawX", "JawForward", "MouthClosed", "MouthX", "MouthPress",
            "MouthUpperUpLeft", "MouthUpperUpRight", "MouthLowerDown", "MouthRaiserUpper", "MouthRaiserLower",
            "MouthStretchLeft", "MouthStretchRight", "SmileFrownLeft", "SmileFrownRight",
            "NoseSneer", "CheekPuffLeft", "LipPucker", "LipFunnel", "LipSuckUpper", "LipSuckLower", "TongueOut",
        };

        private static readonly string[] BipolarHints =
            { "SmileFrown", "SmileSad", "Brow", "CheekPuffSuck", "MouthX", "JawX", "TongueX", "TongueY" };

        private FTEffectsComponent Comp => (FTEffectsComponent)target;

        private void OnEnable() => Undo.undoRedoPerformed += OnUndoRedo;

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            // Stop when the inspector goes away (deselect), so a build/upload never captures the preview pose.
            if (FTEffectsPreview.IsActiveFor(Comp)) FTEffectsPreview.Stop();
        }

        private void OnUndoRedo()
        {
            if (FTEffectsPreview.IsActiveFor(Comp)) FTEffectsPreview.Rebuild();
            Repaint();
        }

        public override bool RequiresConstantRepaint() => FTEffectsPreview.IsActiveFor(Comp);

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var avatarRoot = FTEffectsPreview.FindAvatarRoot(Comp);
            if (avatarRoot == null)
                EditorGUILayout.HelpBox("Place this on a GameObject inside an avatar (under a VRC Avatar Descriptor).", MessageType.Warning);

            DrawPreviewPanel(avatarRoot != null);

            EditorGUI.BeginChangeCheck();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Parameters", EditorStyles.boldLabel);
            ParameterField(serializedObject.FindProperty(nameof(FTEffectsComponent.masterParameter)), "Master toggle");
            ParameterField(serializedObject.FindProperty(nameof(FTEffectsComponent.lipActiveParameter)), "Lip tracking active");
            ParameterField(serializedObject.FindProperty(nameof(FTEffectsComponent.eyeActiveParameter)), "Eye tracking active");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Effects", EditorStyles.boldLabel);
            var effects = serializedObject.FindProperty(nameof(FTEffectsComponent.effects));
            var structural = false;
            for (var i = 0; i < effects.arraySize && !structural; i++)
                structural = DrawEffect(effects, i);
            if (structural)
            {
                serializedObject.ApplyModifiedProperties();
                if (FTEffectsPreview.IsActiveFor(Comp)) FTEffectsPreview.Rebuild();
                GUIUtility.ExitGUI();
            }

            if (GUILayout.Button("+ Add effect"))
            {
                effects.arraySize++;
                var e = effects.GetArrayElementAtIndex(effects.arraySize - 1);
                ResetEffect(e);
            }

            var changed = EditorGUI.EndChangeCheck();
            serializedObject.ApplyModifiedProperties();
            if (changed && FTEffectsPreview.IsActiveFor(Comp)) FTEffectsPreview.Rebuild();

            DrawWarnings();
        }

        // ------------------------------------------------------------------ Preview

        private void DrawPreviewPanel(bool canPreview)
        {
            var comp = Comp;
            var active = FTEffectsPreview.IsActiveFor(comp);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUI.DisabledScope(!canPreview || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    var newActive = GUILayout.Toggle(active, active ? "■ Stop preview" : "▶ Preview", "Button", GUILayout.Height(24));
                    if (newActive != active)
                    {
                        if (newActive)
                        {
                            var err = FTEffectsPreview.Start(comp);
                            if (err != null) Debug.LogWarning($"[FT Effects] {err}", comp);
                        }
                        else FTEffectsPreview.Stop();
                        active = FTEffectsPreview.IsActiveFor(comp);
                    }
                }

                if (!active) return;

                EditorGUILayout.HelpBox("Preview is on. Stop it before uploading or baking (deselecting this object also stops it).", MessageType.None);

                using (new EditorGUILayout.HorizontalScope())
                {
                    ToggleParam(comp.masterParameter, "Master");
                    ToggleParam(comp.lipActiveParameter, "Lip");
                    ToggleParam(comp.eyeActiveParameter, "Eye");
                }

                EditorGUILayout.Space(2);
                foreach (var p in AllEffectParameters(comp)) ParamSlider(p);

                DrawFaceTrackingPreview(comp);

                if (GUILayout.Button("Reset sliders"))
                {
                    FTEffectsPreview.Values.Clear();
                    Triggers.Clear();
                }
            }
        }

        private static bool _ftFoldout;

        private void DrawFaceTrackingPreview(FTEffectsComponent comp)
        {
            EditorGUILayout.Space(4);
            FTEffectsPreview.IncludeFaceTracking = EditorGUILayout.ToggleLeft(
                new GUIContent("Run face tracking animator",
                    "Also run the avatar's VRCFT animator so the face blendshapes move, and feed the effects its smoothed values."),
                FTEffectsPreview.IncludeFaceTracking);
            if (!FTEffectsPreview.IncludeFaceTracking) return;

            EditorGUI.BeginChangeCheck();
            var prop = serializedObject.FindProperty(nameof(FTEffectsComponent.previewFaceTrackingController));
            EditorGUILayout.PropertyField(prop, new GUIContent("Controller (auto if empty)", prop.tooltip));
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                FTEffectsPreview.Rebuild();
                GUIUtility.ExitGUI();
            }

            var ft = FTEffectsPreview.FaceTrackingController;
            if (ft == null)
            {
                EditorGUILayout.HelpBox("No face tracking animator found: no FX Merge Animator on the avatar uses FT/v2/* parameters. " +
                                        "Assign one above to preview it.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField($"Running: {ft.name}", EditorStyles.miniLabel);
            _ftFoldout = EditorGUILayout.Foldout(_ftFoldout, "All face tracking inputs", true);
            if (!_ftFoldout) return;
            using (new EditorGUI.IndentLevelScope())
                foreach (var p in FTEffectsPreview.FaceTrackingInputList) ParamSlider(p);
        }

        private void ToggleParam(string param, string label)
        {
            if (string.IsNullOrEmpty(param)) return;
            var v = FTEffectsPreview.GetValue(Comp, param) > 0.5f;
            var nv = GUILayout.Toggle(v, label, "Button");
            if (nv != v) FTEffectsPreview.SetValue(param, nv ? 1f : 0f);
        }

        private void ParamSlider(string param)
        {
            var (min, max) = RangeFor(param);
            var v = FTEffectsPreview.GetValue(Comp, param);
            var nv = EditorGUILayout.Slider(new GUIContent(ShortName(param), param), v, min, max);
            if (!Mathf.Approximately(nv, v)) FTEffectsPreview.SetValue(param, nv);
        }

        private static IEnumerable<string> AllEffectParameters(FTEffectsComponent comp) =>
            comp.effects.Where(e => e != null && e.enabled).SelectMany(EffectParameters).Distinct();

        private static IEnumerable<string> EffectParameters(FTEffect e)
        {
            if (e.mode == FTEffectMode.Blend)
            {
                if (!string.IsNullOrEmpty(e.blendParameter)) yield return e.blendParameter;
                yield break;
            }

            foreach (var c in e.conditions)
                if (!string.IsNullOrEmpty(c.parameter)) yield return c.parameter;
        }

        private void DrawEffectPreview(FTEffect e)
        {
            if (e == null || !FTEffectsPreview.IsActiveFor(Comp)) return;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                // These sliders sit inside the config change-check in OnInspectorGUI. Moving them must not
                // count as a config edit, or the preview would rebuild (and snap back to rest) every frame.
                var changedBefore = GUI.changed;
                if (e.mode != FTEffectMode.Blend && e.conditions.Count > 0) TriggerSlider(e);
                foreach (var p in EffectParameters(e).Distinct()) ParamSlider(p);
                GUI.changed = changedBefore;

                string readout;
                switch (e.mode)
                {
                    case FTEffectMode.Gate:
                        readout = $"Weight: {GateWeight(e):0.00}";
                        break;
                    case FTEffectMode.Stateful:
                        readout = FTEffectsPreview.TryGetStatefulState(e, out var on, out var tr)
                            ? (tr ? "Transitioning…" : on ? "ON" : "off")
                            : "(not built)";
                        break;
                    default:
                        readout = $"Requirements weight: {RequirementWeight(e):0.00}";
                        break;
                }

                EditorGUILayout.LabelField(readout, EditorStyles.miniBoldLabel);
            }
        }

        private static readonly Dictionary<FTEffect, float> Triggers = new Dictionary<FTEffect, float>();

        /// One slider that moves every condition parameter of an effect from neutral (0) to just past its threshold.
        private void TriggerSlider(FTEffect e)
        {
            Triggers.TryGetValue(e, out var t);
            var nt = EditorGUILayout.Slider(
                new GUIContent("Trigger", "Moves all of this effect's condition parameters from neutral (0) to just past their thresholds."),
                t, 0f, 1f);
            if (Mathf.Approximately(nt, t)) return;

            Triggers[e] = nt;
            foreach (var c in e.conditions.Where(c => !string.IsNullOrEmpty(c.parameter)))
            {
                var (min, max) = RangeFor(c.parameter);
                var target = Mathf.Clamp(c.comparison == FTComparison.Above ? c.threshold + 0.05f : c.threshold - 0.05f, min, max);
                FTEffectsPreview.SetValue(c.parameter, Mathf.Lerp(0f, target, nt));
            }
        }

        private float RequirementWeight(FTEffect e) =>
            FTEffectsBuilder.RequirementParameters(Comp, e)
                .Aggregate(1f, (acc, p) => acc * Mathf.Clamp01(FTEffectsPreview.GetValue(Comp, p)));

        /// Mirrors the gate math in FTEffectsBuilder.BuildGate.
        private float GateWeight(FTEffect e)
        {
            var w = RequirementWeight(e);
            foreach (var c in e.conditions.Where(c => !string.IsNullOrEmpty(c.parameter)))
            {
                var v = FTEffectsPreview.GetValue(Comp, c.parameter);
                var s = Mathf.Max(c.softness, 0.0001f);
                w *= c.comparison == FTComparison.Above
                    ? Mathf.Clamp01((v - (c.threshold - s)) / s)
                    : Mathf.Clamp01((c.threshold + s - v) / s);
            }

            return w;
        }

        // ------------------------------------------------------------------ Effects

        /// Returns true if the array was structurally changed (caller should stop iterating).
        private bool DrawEffect(SerializedProperty effects, int index)
        {
            var e = effects.GetArrayElementAtIndex(index);
            var effect = index < Comp.effects.Count ? Comp.effects[index] : null;
            var foldout = e.FindPropertyRelative(nameof(FTEffect.foldout));
            var enabled = e.FindPropertyRelative(nameof(FTEffect.enabled));
            var name = e.FindPropertyRelative(nameof(FTEffect.name));
            var mode = e.FindPropertyRelative(nameof(FTEffect.mode));

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    enabled.boolValue = EditorGUILayout.Toggle(enabled.boolValue, GUILayout.Width(16));
                    foldout.boolValue = EditorGUILayout.Foldout(foldout.boolValue,
                        $"{name.stringValue}  ({(FTEffectMode)mode.enumValueIndex})", true, EditorStyles.foldoutHeader);

                    using (new EditorGUI.DisabledScope(index == 0))
                        if (GUILayout.Button("▲", EditorStyles.miniButtonLeft, GUILayout.Width(22)))
                        {
                            effects.MoveArrayElement(index, index - 1);
                            return true;
                        }

                    using (new EditorGUI.DisabledScope(index == effects.arraySize - 1))
                        if (GUILayout.Button("▼", EditorStyles.miniButtonMid, GUILayout.Width(22)))
                        {
                            effects.MoveArrayElement(index, index + 1);
                            return true;
                        }

                    if (GUILayout.Button("✕", EditorStyles.miniButtonRight, GUILayout.Width(22)))
                    {
                        effects.DeleteArrayElementAtIndex(index);
                        return true;
                    }
                }

                if (!foldout.boolValue)
                {
                    DrawEffectPreview(effect);
                    return false;
                }

                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(name);
                EditorGUILayout.PropertyField(mode);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PrefixLabel("Requires");
                    var lip = e.FindPropertyRelative(nameof(FTEffect.requiresLipTracking));
                    var eye = e.FindPropertyRelative(nameof(FTEffect.requiresEyeTracking));
                    var oldIndent = EditorGUI.indentLevel;
                    EditorGUI.indentLevel = 0;
                    lip.boolValue = GUILayout.Toggle(lip.boolValue, "Lip tracking", "Button");
                    eye.boolValue = GUILayout.Toggle(eye.boolValue, "Eye tracking", "Button");
                    EditorGUI.indentLevel = oldIndent;
                }

                var m = (FTEffectMode)mode.enumValueIndex;
                if (m == FTEffectMode.Blend)
                {
                    ParameterField(e.FindPropertyRelative(nameof(FTEffect.blendParameter)), "Blend parameter");
                    DrawPoints(e.FindPropertyRelative(nameof(FTEffect.points)));
                }
                else
                {
                    EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(FTEffect.onClip)), new GUIContent("On clip"));
                    EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(FTEffect.offClipOverride)), new GUIContent("Off clip (optional)"));
                    DrawConditions(e.FindPropertyRelative(nameof(FTEffect.conditions)), m == FTEffectMode.Gate);

                    if (m == FTEffectMode.Stateful)
                    {
                        EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(FTEffect.fadeIn)), new GUIContent("Fade in (s)"));
                        EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(FTEffect.fadeOut)), new GUIContent("Fade out (s)"));
                        EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(FTEffect.hysteresis)));
                    }
                }

                EditorGUI.indentLevel--;
                DrawEffectPreview(effect);
            }

            return false;
        }

        private void DrawConditions(SerializedProperty conditions, bool showSoftness)
        {
            EditorGUILayout.LabelField("Conditions (all must pass)", EditorStyles.miniBoldLabel);
            var removeAt = -1;
            for (var i = 0; i < conditions.arraySize; i++)
            {
                var c = conditions.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.HorizontalScope())
                {
                    var oldIndent = EditorGUI.indentLevel;
                    GUILayout.Space(oldIndent * 15);
                    EditorGUI.indentLevel = 0;

                    ParameterInline(c.FindPropertyRelative(nameof(FTCondition.parameter)));
                    EditorGUILayout.PropertyField(c.FindPropertyRelative(nameof(FTCondition.comparison)), GUIContent.none, GUILayout.Width(60));
                    EditorGUILayout.PropertyField(c.FindPropertyRelative(nameof(FTCondition.threshold)), GUIContent.none, GUILayout.Width(50));
                    if (showSoftness)
                    {
                        GUILayout.Label(new GUIContent("±", "Softness: ramp width"), GUILayout.Width(12));
                        EditorGUILayout.PropertyField(c.FindPropertyRelative(nameof(FTCondition.softness)), GUIContent.none, GUILayout.Width(44));
                    }

                    var remove = GUILayout.Button("✕", EditorStyles.miniButton, GUILayout.Width(22));
                    EditorGUI.indentLevel = oldIndent;
                    if (remove) removeAt = i;
                }
            }

            if (removeAt >= 0) conditions.DeleteArrayElementAtIndex(removeAt);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUI.indentLevel * 15);
                if (GUILayout.Button("+ Condition", EditorStyles.miniButton))
                {
                    conditions.arraySize++;
                    var c = conditions.GetArrayElementAtIndex(conditions.arraySize - 1);
                    if (conditions.arraySize == 1)
                    {
                        c.FindPropertyRelative(nameof(FTCondition.parameter)).stringValue = "OSCm/Proxy/FT/v2/JawOpen";
                        c.FindPropertyRelative(nameof(FTCondition.comparison)).enumValueIndex = (int)FTComparison.Above;
                        c.FindPropertyRelative(nameof(FTCondition.threshold)).floatValue = 0.5f;
                        c.FindPropertyRelative(nameof(FTCondition.softness)).floatValue = 0.01f;
                    }
                }
            }
        }

        private void DrawPoints(SerializedProperty points)
        {
            EditorGUILayout.LabelField("Points (threshold → clip, empty = rest)", EditorStyles.miniBoldLabel);
            var removeAt = -1;
            for (var i = 0; i < points.arraySize; i++)
            {
                var p = points.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.HorizontalScope())
                {
                    var oldIndent = EditorGUI.indentLevel;
                    GUILayout.Space(oldIndent * 15);
                    EditorGUI.indentLevel = 0;
                    EditorGUILayout.PropertyField(p.FindPropertyRelative(nameof(FTBlendPoint.threshold)), GUIContent.none, GUILayout.Width(50));
                    EditorGUILayout.PropertyField(p.FindPropertyRelative(nameof(FTBlendPoint.clip)), GUIContent.none);
                    var remove = GUILayout.Button("✕", EditorStyles.miniButton, GUILayout.Width(22));
                    EditorGUI.indentLevel = oldIndent;
                    if (remove) removeAt = i;
                }
            }

            if (removeAt >= 0) points.DeleteArrayElementAtIndex(removeAt);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUI.indentLevel * 15);
                if (GUILayout.Button("+ Point", EditorStyles.miniButton)) points.arraySize++;
            }
        }

        private static void ResetEffect(SerializedProperty e)
        {
            e.FindPropertyRelative(nameof(FTEffect.name)).stringValue = "New effect";
            e.FindPropertyRelative(nameof(FTEffect.enabled)).boolValue = true;
            e.FindPropertyRelative(nameof(FTEffect.mode)).enumValueIndex = (int)FTEffectMode.Gate;
            e.FindPropertyRelative(nameof(FTEffect.requiresLipTracking)).boolValue = true;
            e.FindPropertyRelative(nameof(FTEffect.requiresEyeTracking)).boolValue = false;
            e.FindPropertyRelative(nameof(FTEffect.onClip)).objectReferenceValue = null;
            e.FindPropertyRelative(nameof(FTEffect.offClipOverride)).objectReferenceValue = null;
            e.FindPropertyRelative(nameof(FTEffect.conditions)).arraySize = 0;
            e.FindPropertyRelative(nameof(FTEffect.points)).arraySize = 0;
            e.FindPropertyRelative(nameof(FTEffect.blendParameter)).stringValue = "OSCm/Proxy/FT/v2/JawOpen";
            e.FindPropertyRelative(nameof(FTEffect.fadeIn)).floatValue = 0.5f;
            e.FindPropertyRelative(nameof(FTEffect.fadeOut)).floatValue = 0.5f;
            e.FindPropertyRelative(nameof(FTEffect.hysteresis)).floatValue = 0.1f;
            e.FindPropertyRelative(nameof(FTEffect.foldout)).boolValue = true;
        }

        // ------------------------------------------------------------------ Warnings

        private void DrawWarnings()
        {
            var comp = Comp;
            var issues = new List<string>();
            foreach (var e in comp.effects.Where(e => e != null && e.enabled))
            {
                if (e.mode != FTEffectMode.Blend && e.onClip == null) issues.Add($"'{e.name}' has no On clip.");
                if (e.mode == FTEffectMode.Blend && (string.IsNullOrEmpty(e.blendParameter) || e.points.Count == 0))
                    issues.Add($"'{e.name}' needs a blend parameter and at least one point.");
                if (e.conditions.Any(c => string.IsNullOrEmpty(c.parameter)) && e.mode != FTEffectMode.Blend)
                    issues.Add($"'{e.name}' has a condition with no parameter (ignored).");
                foreach (var p in EffectParameters(e).Where(p => p.StartsWith(RawPrefix)).Distinct())
                    issues.Add($"'{e.name}' uses raw '{p}'. Raw FT values are unsmoothed and most aren't synced to other players; " +
                               $"use '{SmoothedPrefix}{p.Substring(RawPrefix.Length)}' instead.");
            }

            if (issues.Count > 0) EditorGUILayout.HelpBox(string.Join("\n", issues), MessageType.Warning);

            var build = FTEffectsPreview.IsActiveFor(comp) ? FTEffectsPreview.CurrentBuild : null;
            if (build != null && build.Warnings.Count > 0)
                EditorGUILayout.HelpBox(string.Join("\n", build.Warnings), MessageType.Warning);
        }

        // ------------------------------------------------------------------ Parameter fields

        private static void ParameterField(SerializedProperty prop, string label)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(prop, new GUIContent(label));
                ParameterMenuButton(prop);
            }
        }

        private static void ParameterInline(SerializedProperty prop)
        {
            EditorGUILayout.PropertyField(prop, GUIContent.none, GUILayout.MinWidth(80));
            ParameterMenuButton(prop);
        }

        private static void ParameterMenuButton(SerializedProperty prop)
        {
            if (!GUILayout.Button("▾", EditorStyles.miniButton, GUILayout.Width(20))) return;

            var path = prop.propertyPath;
            var so = prop.serializedObject;
            var menu = new GenericMenu();
            foreach (var (prefix, group) in new[] { (SmoothedPrefix, ""), (RawPrefix, "Raw (unsmoothed, often not synced)/") })
            foreach (var p in KnownParameters)
            {
                var full = prefix + p;
                menu.AddItem(new GUIContent(group + p), prop.stringValue == full, () =>
                {
                    so.Update();
                    so.FindProperty(path).stringValue = full;
                    so.ApplyModifiedProperties();
                    var comp = so.targetObject as FTEffectsComponent;
                    if (comp != null && FTEffectsPreview.IsActiveFor(comp)) FTEffectsPreview.Rebuild();
                });
            }

            menu.ShowAsContext();
        }

        private static (float min, float max) RangeFor(string param)
        {
            var shortName = ShortName(param);
            if (BipolarHints.Any(h => shortName.Contains(h)) || shortName.EndsWith("X") || shortName.EndsWith("Y"))
                return (-1f, 1f);
            return (0f, 1f);
        }

        private static string ShortName(string param)
        {
            var i = param.LastIndexOf('/');
            return i >= 0 ? param.Substring(i + 1) : param;
        }
    }
}
