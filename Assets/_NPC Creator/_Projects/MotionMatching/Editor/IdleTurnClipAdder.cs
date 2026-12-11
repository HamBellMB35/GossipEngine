using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// Finds the standing turn clips in the project (names like A_IdleLt_90_Turn and A_IdleRt_180_Turn) and adds them to the selected
    /// Motion Database as one-shot clips tagged TurnInPlace. The player plays those itself when the aim swings away from a standing
    /// character, and the search never picks them, so nothing else about the database changes.
    /// </summary>
    public static class IdleTurnClipAdder
    {
        private const string AddMenu = "Tools/Motion Matching/Add Idle Turn Clips";
        private const string TurnTag = "TurnInPlace";

        [MenuItem(AddMenu)]
        private static void Add()
        {
            // First we take the database that is selected in the Project window.
            MotionDatabase database = Selection.activeObject as MotionDatabase;
            if (database == null)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Select a Motion Database in the Project window first.", "OK");
                return;
            }

            // Then we look through every model file named like a standing turn, leaving out the crouch and prone ones.
            Regex pattern = new Regex(@"^A_Idle(Lt|Rt)_\d+_Turn$");
            List<AnimationClip> found = new List<AnimationClip>();
            foreach (string guid in AssetDatabase.FindAssets("_Turn"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) continue;
                string fileName = System.IO.Path.GetFileNameWithoutExtension(path);
                if (!pattern.IsMatch(fileName)) continue;

                // The clip inside the file carries the file's name, and if it doesn't we take the first real clip we find.
                AnimationClip pick = null;
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    AnimationClip clip = asset as AnimationClip;
                    if (clip == null || clip.name.StartsWith("__preview__")) continue;
                    if (pick == null || clip.name == fileName) pick = clip;
                }
                if (pick != null) found.Add(pick);
            }
            if (found.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Couldn't find any clips named like A_IdleLt_90_Turn in the project.", "OK");
                return;
            }

            // Next we skip the ones the database already holds, and add the rest at the end of its list.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            HashSet<AnimationClip> present = new HashSet<AnimationClip>();
            for (int i = 0; i < clips.arraySize; i++)
                present.Add(clips.GetArrayElementAtIndex(i).FindPropertyRelative("Clip").objectReferenceValue as AnimationClip);

            int added = 0;
            foreach (AnimationClip clip in found)
            {
                if (present.Contains(clip)) continue;
                clips.InsertArrayElementAtIndex(clips.arraySize);
                SerializedProperty entry = clips.GetArrayElementAtIndex(clips.arraySize - 1);
                entry.FindPropertyRelative("Clip").objectReferenceValue = clip;
                entry.FindPropertyRelative("Loop").boolValue = false;
                entry.FindPropertyRelative("Tags").stringValue = TurnTag;
                added++;
            }
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(database);
            AssetDatabase.SaveAssets();

            Debug.Log($"<color=lime>[IdleTurnClipAdder]</color> Found {found.Count} standing turn clip(s), added {added} to '{database.name}' (tag {TurnTag}, Loop off). Now run Switch Clips To Pack Avatar (Safe), then Build Database.");
        }
    }
}
