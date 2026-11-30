using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// This is the custom Inspector for the MotionDatabase, and it lives in an Editor folder. It
    /// adds the Build and Recompute Weights buttons, plus a small box showing how the bake went.
    /// We write UnityEditor.CustomEditor and UnityEditor.Editor in full, because the
    /// TownsPeople.CustomEditor namespace would otherwise grab those names.
    /// </summary>
    [UnityEditor.CustomEditor(typeof(MotionDatabase))]
    public class MotionDatabaseEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            // If the asset was destroyed while the Inspector was redrawing, there's nothing to draw, so we stop.
            if (target == null) return;

            // We start with the normal fields, and the huge baked arrays stay hidden.
            DrawDefaultInspector();

            MotionDatabase db = (MotionDatabase)target;
            EditorGUILayout.Space();

            // Now we check whether the bake worked: if the database has poses, we show how many and how much motion that adds up to.
            if (db.IsBuilt)
            {
                // The pose count divided by the sample rate gives the seconds of motion.
                float seconds = db.PoseCount / Mathf.Max(1f, db.SampleRate);
                EditorGUILayout.HelpBox(
                    $"Built: {db.PoseCount} poses (~{seconds:F1}s of motion)\n" +
                    $"{db.Dimension} floats per pose, {db.PointCount} trajectory points",
                    MessageType.Info);
            }
            else
            {
                // Nothing has been baked yet, so we show a warning and wait for the Build button.
                EditorGUILayout.HelpBox("Not built yet. Assign a Humanoid Source Model and clips, then press Build.", MessageType.Warning);
            }

            // This button fills the Clips list in one go: whatever FBX files, clips or folders are selected in the Project window get added.
            if (GUILayout.Button("Add Clips From Selection (FBX files, clips or folders)"))
            {
                AddClipsFromSelection(db);
            }

            // The big button runs the full bake, sampling every clip again from scratch.
            if (GUILayout.Button("Build Database", GUILayout.Height(28)))
            {
                MotionDatabaseBuilder.Build(db);
            }

            // The second button is the cheap path: it only redoes the weights and normalization, so it's greyed out until something is built.
            using (new EditorGUI.DisabledScope(!db.IsBuilt))
            {
                if (GUILayout.Button("Recompute Weights (no re-sampling)"))
                {
                    // We recalculate, mark the asset as changed so Unity saves it, and log that it finished.
                    db.RecomputeSearchFeatures();
                    EditorUtility.SetDirty(db);
                    Debug.Log("<color=lime>[MotionDatabase]</color> Weights recomputed.");
                }
            }
        }

        /// <summary>
        /// Now we collect every animation clip inside the current Project selection and add the
        /// new ones to the database's Clips list. A selected folder is searched deeply, an FBX
        /// contributes all the clips inside it, and a clip that's already in the list is skipped.
        /// </summary>
        private static void AddClipsFromSelection(MotionDatabase db)
        {
            // First we gather the selection, going deep into any selected folders.
            UnityEngine.Object[] selected = Selection.GetFiltered(typeof(UnityEngine.Object), SelectionMode.DeepAssets);
            List<AnimationClip> found = new List<AnimationClip>();
            HashSet<string> visitedPaths = new HashSet<string>();

            foreach (UnityEngine.Object obj in selected)
            {
                // A clip that was selected directly gets added as it is.
                if (obj is AnimationClip directClip)
                {
                    if (!directClip.name.StartsWith("__preview__") && !found.Contains(directClip)) found.Add(directClip);
                    continue;
                }

                // Anything else must be a file: we open it once and take every clip inside it, skipping the hidden preview clips Unity makes.
                string path = AssetDatabase.GetAssetPath(obj);
                if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path) || !visitedPaths.Add(path)) continue;
                foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (asset is AnimationClip clip && !clip.name.StartsWith("__preview__") && !found.Contains(clip)) found.Add(clip);
                }
            }

            // If nothing usable was selected, we say so and stop.
            if (found.Count == 0)
            {
                Debug.LogWarning("<color=yellow>[MotionDatabase]</color> No animation clips found. Select FBX files, clips or a folder in the Project window first.");
                return;
            }

            // We work through the serialized list so Unity records the change properly (undo, saving, dirty marking).
            SerializedObject so = new SerializedObject(db);
            SerializedProperty list = so.FindProperty("_clips");

            // The clips already in the list are remembered, so we don't add any of them twice.
            HashSet<AnimationClip> existing = new HashSet<AnimationClip>();
            for (int i = 0; i < list.arraySize; i++)
            {
                AnimationClip current = list.GetArrayElementAtIndex(i).FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (current != null) existing.Add(current);
            }

            // Now each new clip gets its own slot, and Loop starts as whatever the clip's own import setting says.
            int added = 0;
            foreach (AnimationClip clip in found)
            {
                if (existing.Contains(clip)) continue;
                list.arraySize++;
                SerializedProperty element = list.GetArrayElementAtIndex(list.arraySize - 1);
                element.FindPropertyRelative("Clip").objectReferenceValue = clip;
                element.FindPropertyRelative("Loop").boolValue = clip.isLooping;
                // Every freshly added clip starts untagged (available to everyone), and a sneak or injured clip can be tagged afterwards.
                element.FindPropertyRelative("Tags").stringValue = "";
                added++;
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(db);
            Debug.Log($"<color=lime>[MotionDatabase]</color> Added {added} clip(s), skipped {found.Count - added} already in the list.");
        }
    }
}