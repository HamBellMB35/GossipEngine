using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// Some clips, like many generated or in-place ones, play the legs but never move the body forward, so the character stands still.
    /// This window gives such a clip a steady forward travel at the speed you choose, by adding a ramp to the clip's forward root curve.
    /// It works on standalone .anim clips (duplicate the clip out of the model file with Ctrl+D first), and keeps a copy of each one.
    /// </summary>
    public class InPlaceClipMotion : EditorWindow
    {
        private const string MenuPath = "Tools/Motion Matching/Add Forward Motion To In-Place Clips";

        // How far the clip's forward root curve rises for one meter of travel. A moving Mixamo walk measures about 0.93, so we start there.
        private float _unitsPerMeter = 0.93f;
        private float _speed = 1.4f;

        [MenuItem(MenuPath)]
        public static void Open()
        {
            GetWindow<InPlaceClipMotion>("In-Place Clip Motion").Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox("Select one or more standalone .anim clips in the Project window, set the speed they should travel at, and click Apply. " +
                                    "Use it on clips that read 0.00 m/s in the Check report. Clips inside a model file must first be copied out with Ctrl+D.", MessageType.Info);

            _speed = EditorGUILayout.FloatField(new GUIContent("Forward speed (m/s)", "How fast the clip should carry the character. Walks are about 1.2 to 1.6, runs about 3.5 to 5."), _speed);
            _unitsPerMeter = EditorGUILayout.FloatField(new GUIContent("Root units per meter", "Leave this at 0.93 unless the speed the Check report shows afterwards is off. Raise it to make the clip travel less, lower it to make it travel more."), _unitsPerMeter);

            // Now we list the clips we would touch, so the choice is visible before anything changes.
            List<AnimationClip> clips = SelectedClips();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Selected .anim clips: {clips.Count}", EditorStyles.boldLabel);
            foreach (AnimationClip clip in clips) EditorGUILayout.LabelField("  " + clip.name);

            using (new EditorGUI.DisabledScope(clips.Count == 0 || _speed <= 0f || _unitsPerMeter <= 0f))
            {
                if (GUILayout.Button("Apply forward motion to selected clips")) Apply(clips);
            }
        }

        private static List<AnimationClip> SelectedClips()
        {
            List<AnimationClip> clips = new List<AnimationClip>();
            foreach (Object selected in Selection.objects)
                if (selected is AnimationClip clip && AssetDatabase.GetAssetPath(clip).EndsWith(".anim")) clips.Add(clip);
            return clips;
        }

        private void Apply(List<AnimationClip> clips)
        {
            StringBuilder log = new StringBuilder();
            float slope = _speed * _unitsPerMeter;

            foreach (AnimationClip clip in clips)
            {
                // The forward travel of a humanoid clip lives in the curve called RootT.z, so that is the one we look for.
                EditorCurveBinding binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.z");
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (!clip.isHumanMotion || curve == null || curve.length < 2)
                {
                    log.AppendLine($"{clip.name}: skipped, it has no forward root curve. It needs to be a Humanoid clip.");
                    continue;
                }

                // A clip that already travels is left alone, so the ramp can't be added twice.
                float length = clip.length;
                float alreadyTravels = curve.Evaluate(length) - curve.Evaluate(0f);
                if (Mathf.Abs(alreadyTravels) > 0.05f)
                {
                    log.AppendLine($"{clip.name}: skipped, it already travels forward ({alreadyTravels / _unitsPerMeter:F2} m over the clip). Restore the copy first if you want to redo it.");
                    continue;
                }

                // We keep a copy of the clip before touching it.
                string path = AssetDatabase.GetAssetPath(clip);
                string backupPath = path.Substring(0, path.Length - ".anim".Length) + " (before forward motion).anim";
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(backupPath) == null) AssetDatabase.CopyAsset(path, backupPath);

                // Now we write a new curve: the old value at every frame plus a straight ramp that rises by the slope each second.
                int frames = Mathf.Max(2, Mathf.RoundToInt(length * 30f));
                float step = length / frames;
                float h = step * 0.5f;
                Keyframe[] keys = new Keyframe[frames + 1];
                for (int i = 0; i <= frames; i++)
                {
                    float t = i * step;
                    float value = curve.Evaluate(t) + slope * t;
                    float oldSlope = (curve.Evaluate(Mathf.Min(t + h, length)) - curve.Evaluate(Mathf.Max(t - h, 0f))) / (Mathf.Min(t + h, length) - Mathf.Max(t - h, 0f));
                    float tangent = oldSlope + slope;
                    keys[i] = new Keyframe(t, value, tangent, tangent);
                }

                AnimationUtility.SetEditorCurve(clip, binding, new AnimationCurve(keys));
                EditorUtility.SetDirty(clip);
                log.AppendLine($"{clip.name}: now travels forward at about {_speed:F2} m/s ({slope:F2} root units per second). Original kept as '{backupPath}'.");
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"<color=cyan>[InPlaceClipMotion]</color> Done. Build the database, then run Check Clip Import Settings to read the speed the system measures. If it differs from what you wanted, change 'Root units per meter' and restore the copy to try again.\n{log}");
        }
    }
}
