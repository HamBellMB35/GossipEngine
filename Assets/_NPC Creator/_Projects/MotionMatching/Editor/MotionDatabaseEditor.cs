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
        // What is typed into the search box. It is kept here so it survives repaints.
        private string _search = "";

        // The tags the Apply button puts on every match.
        private string _bulkTags = "";

        public override void OnInspectorGUI()
        {
            // If the asset was destroyed while the Inspector was redrawing, there's nothing to draw, so we stop.
            if (target == null) return;

            MotionDatabase db = (MotionDatabase)target;

            // The finder comes first: a search box that filters the clips by name or tag and lets us edit the matches right there.
            DrawClipFinder(db);

            // Now the normal fields come next, and the huge baked arrays stay hidden. While a search is running,
            // the long clip list is left out, because the matches above stand in for it.
            serializedObject.Update();
            if (string.IsNullOrWhiteSpace(_search)) DrawPropertiesExcluding(serializedObject, "m_Script");
            else DrawPropertiesExcluding(serializedObject, "m_Script", "_clips");
            serializedObject.ApplyModifiedProperties();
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

            // This one tidies the list: when two entries carry the same clip name, the first stays and the later copies go.
            if (GUILayout.Button("Remove Duplicate Clips (same name)"))
            {
                RemoveDuplicateClips(db);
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
        /// This is the clip finder. Every word typed into the box has to appear in a clip's name or tags,
        /// and each match gets its own little row where Loop and Tags can be changed, the clip can be
        /// found in the Project window, or the entry can be removed from the database.
        /// </summary>
        private void DrawClipFinder(MotionDatabase db)
        {
            serializedObject.Update();
            SerializedProperty clips = serializedObject.FindProperty("_clips");

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Find Clip", EditorStyles.boldLabel);

            // The box itself comes first, with a Clear button beside it.
            EditorGUILayout.BeginHorizontal();
            _search = EditorGUILayout.TextField(_search);
            if (GUILayout.Button("Clear", GUILayout.Width(50)))
            {
                _search = "";
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            // With nothing typed we just explain what the box does and let the full list show below.
            if (string.IsNullOrWhiteSpace(_search))
            {
                EditorGUILayout.LabelField($"{clips.arraySize} clips in the database. Type part of a name or a tag to filter them.", EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndVertical();
                return;
            }

            // The typed words are split up, and a clip has to contain all of them.
            string[] terms = _search.ToLowerInvariant().Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);

            // If the database is built, we count each clip's poses once, so every row can show how much motion it holds.
            int[] poseCounts = new int[clips.arraySize];
            if (db.IsBuilt)
            {
                MotionDatabase.PoseInfo[] poses = db.Poses;
                for (int p = 0; p < poses.Length; p++)
                    if (poses[p].ClipIndex < poseCounts.Length) poseCounts[poses[p].ClipIndex]++;
            }

            int matches = 0;
            int shown = 0;
            int removeIndex = -1;
            List<int> matchedIndices = new List<int>();
            const int maxShown = 60;

            for (int i = 0; i < clips.arraySize; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                SerializedProperty loopProperty = entry.FindPropertyRelative("Loop");
                SerializedProperty tagsProperty = entry.FindPropertyRelative("Tags");

                // We look for every typed word in the clip's name and its tags together.
                string clipName = clip != null ? clip.name : "(missing clip)";
                string haystack = (clipName + " " + tagsProperty.stringValue).ToLowerInvariant();
                bool isMatch = true;
                foreach (string term in terms)
                {
                    if (!haystack.Contains(term)) { isMatch = false; break; }
                }
                if (!isMatch) continue;

                matches++;
                matchedIndices.Add(i);
                if (shown >= maxShown) continue;
                shown++;

                // Each match gets a name line and a line of controls underneath.
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField(clipName, EditorStyles.boldLabel);

                EditorGUILayout.BeginHorizontal();
                string size = db.IsBuilt ? $"#{i}  {poseCounts[i]} poses ({poseCounts[i] / Mathf.Max(1f, db.SampleRate):F1}s)" : $"#{i}";
                EditorGUILayout.LabelField(size, GUILayout.Width(150));
                loopProperty.boolValue = EditorGUILayout.ToggleLeft("Loop", loopProperty.boolValue, GUILayout.Width(52));
                EditorGUILayout.LabelField("Tags", GUILayout.Width(32));
                tagsProperty.stringValue = EditorGUILayout.TextField(tagsProperty.stringValue);

                // Find shows the clip in the Project window, and X takes the entry out of the database.
                using (new EditorGUI.DisabledScope(clip == null))
                {
                    if (GUILayout.Button("Find", GUILayout.Width(40))) EditorGUIUtility.PingObject(clip);
                }
                if (GUILayout.Button("X", GUILayout.Width(24))) removeIndex = i;
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
            }

            // A short summary says how many matched, and whether the list was cut off.
            string summary = $"{matches} of {clips.arraySize} clips match.";
            if (matches > shown) summary += $" Showing the first {shown}, so type more to narrow it down.";
            EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);

            // For a bulk change, the box and button put the same tags on every match, including the ones that aren't shown.
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Set tags on all matches", GUILayout.Width(150));
            _bulkTags = EditorGUILayout.TextField(_bulkTags);
            bool applyBulk = GUILayout.Button("Apply", GUILayout.Width(60));
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();

            if (applyBulk && matches > 0 && EditorUtility.DisplayDialog("Motion Database",
                    $"Set the tags of {matches} clip(s) to '{_bulkTags.Trim()}'? An empty box clears their tags.", "Apply", "Cancel"))
            {
                foreach (int index in matchedIndices)
                    clips.GetArrayElementAtIndex(index).FindPropertyRelative("Tags").stringValue = _bulkTags.Trim();
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(db);
                GUIUtility.ExitGUI();
            }

            // Removing comes last, after all the rows are drawn, because it changes the list the loop was walking through.
            if (removeIndex >= 0)
            {
                AnimationClip doomed = clips.GetArrayElementAtIndex(removeIndex).FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                string doomedName = doomed != null ? doomed.name : "this entry";
                if (EditorUtility.DisplayDialog("Motion Database", $"Remove '{doomedName}' from the database? The animation file stays untouched. Build the database again afterwards.", "Remove", "Cancel"))
                {
                    clips.DeleteArrayElementAtIndex(removeIndex);
                    serializedObject.ApplyModifiedProperties();
                    EditorUtility.SetDirty(db);
                    GUIUtility.ExitGUI();
                }
            }
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>
        /// Now we walk the clip list from the top and remember each clip name the first time it shows up.
        /// Any later entry with a name we've already seen is a duplicate, so it gets deleted, and the
        /// first copy keeps its Loop and Tags settings. The database has to be built again afterwards.
        /// </summary>
        private static void RemoveDuplicateClips(MotionDatabase db)
        {
            SerializedObject so = new SerializedObject(db);
            SerializedProperty list = so.FindProperty("_clips");

            // First we find the duplicates without touching the list yet.
            HashSet<string> seen = new HashSet<string>();
            List<int> doomed = new List<int>();
            List<string> doomedNames = new List<string>();
            for (int i = 0; i < list.arraySize; i++)
            {
                AnimationClip clip = list.GetArrayElementAtIndex(i).FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                string clipName = clip != null ? clip.name : "(missing clip)";
                if (seen.Add(clipName)) continue;
                doomed.Add(i);
                doomedNames.Add($"#{i} {clipName}");
            }

            if (doomed.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Database", "No duplicate clip names found.", "OK");
                return;
            }

            // The dialog names the first few victims, so nothing disappears without being seen.
            string preview = string.Join("\n", doomedNames.GetRange(0, Mathf.Min(12, doomedNames.Count)));
            if (doomedNames.Count > 12) preview += $"\n...and {doomedNames.Count - 12} more";
            if (!EditorUtility.DisplayDialog("Motion Database",
                    $"Remove {doomed.Count} duplicate entr{(doomed.Count == 1 ? "y" : "ies")}? The first copy of each name stays. The animation files stay untouched. Build the database again afterwards.\n\n{preview}", "Remove", "Cancel"))
                return;

            // Now we delete from the bottom up, so the indices we collected stay valid while the list shrinks.
            for (int d = doomed.Count - 1; d >= 0; d--) list.DeleteArrayElementAtIndex(doomed[d]);

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(db);
            Debug.Log($"<color=lime>[MotionDatabase]</color> Removed {doomed.Count} duplicate clip(s): {string.Join(", ", doomedNames)}. Build the database again now.");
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

            // A clip whose name has a twin ending in _Root is the in-place copy of it, and only the twin really moves the character, so the copy is left out.
            HashSet<string> foundNames = new HashSet<string>();
            foreach (AnimationClip clip in found) foundNames.Add(clip.name);
            int skippedInPlace = found.RemoveAll(clip => foundNames.Contains(clip.name + "_Root"));

            // If nothing usable was selected, we say so and stop.
            if (found.Count == 0)
            {
                Debug.LogWarning("<color=yellow>[MotionDatabase]</color> No animation clips found. Select FBX files, clips or a folder in the Project window first.");
                return;
            }

            // We work through the serialized list so Unity records the change properly (undo, saving, dirty marking).
            SerializedObject so = new SerializedObject(db);
            SerializedProperty list = so.FindProperty("_clips");

            // The names of the clips already in the list are remembered, so a clip never goes in twice, even when it comes from a second copy of the same file.
            HashSet<string> existing = new HashSet<string>();
            for (int i = 0; i < list.arraySize; i++)
            {
                AnimationClip current = list.GetArrayElementAtIndex(i).FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (current != null) existing.Add(current.name);
            }

            // Now each new clip gets its own slot, and Loop starts as whatever the clip's own import setting says.
            int added = 0;
            foreach (AnimationClip clip in found)
            {
                if (!existing.Add(clip.name)) continue;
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
            Debug.Log($"<color=lime>[MotionDatabase]</color> Added {added} clip(s), skipped {found.Count - added} already in the list, left out {skippedInPlace} in-place copy(ies) that have a _Root twin.");
        }
    }
}