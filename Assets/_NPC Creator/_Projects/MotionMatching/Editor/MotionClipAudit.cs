using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// Two menu items that look at how the clips in a Motion Database are imported. The check lists every clip with
    /// the speed it really travels at and the import settings that decide whether the character follows that
    /// motion, and the fix switches off the settings that stop it from doing so.
    /// </summary>
    public static class MotionClipAudit
    {
        private const string CheckMenu = "Tools/Motion Matching/Check Clip Import Settings";
        private const string FixMenu = "Tools/Motion Matching/Fix Clip Import Settings";
        private const string RemoveMenu = "Tools/Motion Matching/Remove In-Place Locomotion Clips";
        private const string TagMenu = "Tools/Motion Matching/Tag Strafe And Sneak Clips";
        private const string TurnTagMenu = "Tools/Motion Matching/Tag Turn And Stop Clips";
        private const string HideMenu = "Tools/Motion Matching/Hide Misleading Direction Clips";

        // Below this ground speed (m/s) we call a clip "standing in place", above it we call it "travelling".
        private const float TravelSpeed = 0.3f;

        private class ClipReport
        {
            public int Index;
            public string Name;
            public float AverageSpeed;
            public bool Travels;
            public bool NameSuggestsTravel;
            public bool NameSuggestsTurn;
            public ModelImporter Importer;
            public int AnimationIndex = -1;
            public ModelImporterClipAnimation[] Animations;
            public List<string> Problems = new List<string>();
        }

        [MenuItem(CheckMenu)]
        private static void Check()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            List<ClipReport> reports = BuildReports(database);
            LogReports(database, reports);
        }

        [MenuItem(FixMenu)]
        private static void Fix()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            List<ClipReport> reports = BuildReports(database);

            // First we count what is about to change, and let the person back out before any import setting is touched.
            int fixes = 0;
            foreach (ClipReport report in reports) fixes += report.Problems.FindAll(IsFixable).Count;
            if (fixes == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Nothing to fix: no clip has an import setting that blocks its motion.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching",
                    $"This changes import settings on the model files behind {fixes} clip problem(s) in '{database.name}'. " +
                    "Afterwards rebuild the database. Continue?", "Fix them", "Cancel"))
                return;

            // Now we go through every clip and switch off what blocks it, remembering which model files we touched.
            HashSet<ModelImporter> touched = new HashSet<ModelImporter>();
            foreach (ClipReport report in reports)
            {
                if (report.Importer == null || report.AnimationIndex < 0) continue;
                ModelImporterClipAnimation settings = report.Animations[report.AnimationIndex];
                MotionDatabase.ClipEntry entry = database.Clips[report.Index];

                bool changed = false;
                if (report.Travels && settings.lockRootPositionXZ) { settings.lockRootPositionXZ = false; changed = true; }
                if (report.NameSuggestsTurn && settings.lockRootRotation) { settings.lockRootRotation = false; changed = true; }
                if (settings.loopTime != entry.Loop) { settings.loopTime = entry.Loop; changed = true; }

                // Only a clip that really changed gets its settings written back to the model file.
                if (!changed) continue;
                report.Animations[report.AnimationIndex] = settings;
                report.Importer.clipAnimations = report.Animations;
                touched.Add(report.Importer);
            }

            // Finally each touched model file gets re-imported once, so the new settings take effect.
            foreach (ModelImporter importer in touched) importer.SaveAndReimport();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Fixed settings on {touched.Count} model file(s). Rebuild the database now.");
        }

        [MenuItem(RemoveMenu)]
        private static void RemoveInPlaceClips()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // We collect every clip whose name says it should travel but whose data says it stays put.
            List<ClipReport> reports = BuildReports(database);
            List<ClipReport> doomed = reports.FindAll(r => r.Problems.Exists(p => p.StartsWith("WARN")));
            if (doomed.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "No in-place locomotion clips found.", "OK");
                return;
            }

            StringBuilder names = new StringBuilder();
            foreach (ClipReport report in doomed) names.AppendLine("  " + report.Name);
            if (!EditorUtility.DisplayDialog("Motion Matching",
                    $"Remove these {doomed.Count} clip(s) from '{database.name}'? The model files stay untouched.\n\n{names}\nRebuild the database afterwards.",
                    "Remove them", "Cancel"))
                return;

            // Now we delete the entries from the back of the list to the front, so the indices we still need don't shift.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            doomed.Sort((a, b) => b.Index.CompareTo(a.Index));
            foreach (ClipReport report in doomed) clips.DeleteArrayElementAtIndex(report.Index);
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(database);
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Removed {doomed.Count} in-place clip(s). Rebuild the database now, because its baked data still points at the old clip order.");
        }

        [MenuItem(TagMenu)]
        private static void TagStrafeAndSneak()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // We go through every entry and look only at the ones that have no tag yet, so tags you set by hand stay as they are.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            int strafe = 0;
            int sneak = 0;
            for (int i = 0; i < clips.arraySize; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                SerializedProperty tags = entry.FindPropertyRelative("Tags");
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (clip == null || !string.IsNullOrWhiteSpace(tags.stringValue)) continue;

                // A sneak clip gets the Sneak tag, and any other male_move clip that goes sideways or backwards gets the Strafe tag.
                string lower = clip.name.ToLowerInvariant();
                if (!lower.StartsWith("male_move_")) continue;
                if (lower.Contains("sneak")) { tags.stringValue = "Sneak"; sneak++; }
                else if (lower.Contains("left") || lower.Contains("right") || lower.Contains("back")) { tags.stringValue = "Strafe"; strafe++; }
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Tagged {strafe} clip(s) as Strafe and {sneak} as Sneak. They now play only when that tag is active on the player, and no rebuild is needed.");
        }

        [MenuItem(TurnTagMenu)]
        private static void TagTurnClips()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // Every untagged clip whose name says it turns, arcs, or starts or stops at an angle gets the Turn tag, and any other stop gets the Stop tag.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            int tagged = 0;
            int stops = 0;
            for (int i = 0; i < clips.arraySize; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                SerializedProperty tags = entry.FindPropertyRelative("Tags");
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (clip == null || !string.IsNullOrWhiteSpace(tags.stringValue)) continue;

                string lower = clip.name.ToLowerInvariant();
                bool turns = lower.Contains("turn") || lower.Contains("arc")
                             || lower.Contains("_l45") || lower.Contains("_r45")
                             || lower.Contains("_l90") || lower.Contains("_r90")
                             || lower.Contains("_l180") || lower.Contains("_r180");
                if (turns)
                {
                    tags.stringValue = "Turn";
                    tagged++;
                }
                else if (lower.Contains("stop") || lower.Contains("jogend"))
                {
                    tags.stringValue = "Stop";
                    stops++;
                }
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Tagged {tagged} clip(s) as Turn and {stops} as Stop. The player only offers them while a turn or a stop is wanted, and no rebuild is needed.");
        }

        [MenuItem(HideMenu)]
        private static void HideMisleadingDirectionClips()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we add up the hips velocity of every clip's poses, which tells us which way each clip really travels in its own frame.
            int clipCount = database.Clips.Count;
            float[] sumX = new float[clipCount];
            float[] sumZ = new float[clipCount];
            int[] count = new int[clipCount];
            float[] raw = database.RawFeatures;
            int dimension = database.Dimension;
            MotionDatabase.PoseInfo[] poses = database.Poses;
            for (int p = 0; p < poses.Length; p++)
            {
                int clip = poses[p].ClipIndex;
                sumX[clip] += raw[p * dimension + MotionFeatureLayout.HipsVelocityStart];
                sumZ[clip] += raw[p * dimension + MotionFeatureLayout.HipsVelocityStart + 2];
                count[clip]++;
            }

            // Now we look for pack clips whose name says front-left or front-right but whose data says straight ahead. They look angled
            // on screen, yet the search sees them as a plain forward run or walk, so they get picked for straight movement. They get the Skip tag,
            // which is never active, so the search leaves them alone. Clearing the tag brings a clip back.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            StringBuilder hidden = new StringBuilder();
            int hiddenCount = 0;
            for (int i = 0; i < clips.arraySize && i < clipCount; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                SerializedProperty tags = entry.FindPropertyRelative("Tags");
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (clip == null || count[i] == 0) continue;

                string lower = clip.name.ToLowerInvariant();
                if (!lower.StartsWith("male_move_") && !lower.StartsWith("female_move_")) continue;
                if (!lower.Contains("front_left") && !lower.Contains("front_right")) continue;
                if (tags.stringValue.Trim().Equals("Skip", System.StringComparison.OrdinalIgnoreCase)) continue;

                float speed = Mathf.Sqrt(sumX[i] * sumX[i] + sumZ[i] * sumZ[i]) / count[i];
                float angle = Mathf.Atan2(sumX[i], sumZ[i]) * Mathf.Rad2Deg;
                if (speed < TravelSpeed || Mathf.Abs(angle) >= 15f) continue;

                tags.stringValue = "Skip";
                hidden.AppendLine($"  {clip.name} (travels {angle:F0} deg)");
                hiddenCount++;
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Hid {hiddenCount} clip(s) that say diagonal but travel straight ahead. No rebuild is needed.\n{hidden}");
        }

        // The audit needs a database to look at: the selected one, or else the first one in the project.
        private static MotionDatabase FindDatabase()
        {
            MotionDatabase database = Selection.activeObject as MotionDatabase;
            if (database == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:MotionDatabase");
                if (guids.Length > 0)
                    database = AssetDatabase.LoadAssetAtPath<MotionDatabase>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            if (database == null) Debug.LogWarning("<color=yellow>[MotionClipAudit]</color> No Motion Database found. Select one in the Project window first.");
            else if (!database.IsBuilt) { Debug.LogWarning("<color=yellow>[MotionClipAudit]</color> Build the database first, because the speeds come from the baked data."); return null; }
            return database;
        }

        // Here we work out, for every clip, how fast it travels in the baked data and what its import settings say.
        private static List<ClipReport> BuildReports(MotionDatabase database)
        {
            int clipCount = database.Clips.Count;
            float[] speedSum = new float[clipCount];
            int[] poseCount = new int[clipCount];

            // We walk through every baked pose and add its ground speed to its clip's total.
            float[] raw = database.RawFeatures;
            for (int p = 0; p < database.PoseCount; p++)
            {
                int clipIndex = database.Poses[p].ClipIndex;
                int offset = p * database.Dimension + MotionFeatureLayout.HipsVelocityStart;
                speedSum[clipIndex] += new Vector2(raw[offset], raw[offset + 2]).magnitude;
                poseCount[clipIndex]++;
            }

            List<ClipReport> reports = new List<ClipReport>();
            for (int i = 0; i < clipCount; i++)
            {
                MotionDatabase.ClipEntry entry = database.Clips[i];
                if (entry.Clip == null) continue;

                ClipReport report = new ClipReport { Index = i, Name = entry.Clip.name };
                report.AverageSpeed = poseCount[i] > 0 ? speedSum[i] / poseCount[i] : 0f;
                report.Travels = report.AverageSpeed > TravelSpeed;

                string lower = report.Name.ToLowerInvariant();
                report.NameSuggestsTurn = lower.Contains("turn") || lower.Contains("arc")
                                          || lower.Contains("_l45") || lower.Contains("_r45")
                                          || lower.Contains("_l90") || lower.Contains("_r90")
                                          || lower.Contains("_l180") || lower.Contains("_r180");
                report.NameSuggestsTravel = (lower.Contains("walk") || lower.Contains("jog") || lower.Contains("run") || lower.Contains("sprint"))
                                            && !lower.Contains("stop") && !lower.Contains("start");

                // Next we find the model file the clip comes from and the settings entry that belongs to it.
                string path = AssetDatabase.GetAssetPath(entry.Clip);
                report.Importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (report.Importer != null)
                {
                    report.Animations = report.Importer.clipAnimations;
                    if (report.Animations == null || report.Animations.Length == 0) report.Animations = report.Importer.defaultClipAnimations;
                    for (int a = 0; a < report.Animations.Length; a++)
                        if (report.Animations[a].name == entry.Clip.name) { report.AnimationIndex = a; break; }
                }

                // And now we compare what the data says with what the import says, and note every mismatch.
                if (report.Importer == null)
                    report.Problems.Add("INFO: not from a model file, so its import settings can't be checked here");
                else if (report.AnimationIndex < 0)
                    report.Problems.Add("INFO: couldn't match the clip to a settings entry in its model file");
                else
                {
                    ModelImporterClipAnimation s = report.Animations[report.AnimationIndex];
                    if (report.Travels && s.lockRootPositionXZ)
                        report.Problems.Add("FIX: Root Transform Position (XZ) is baked into the pose, so the body travels but the character doesn't, and it snaps back every loop");
                    if (report.NameSuggestsTurn && s.lockRootRotation)
                        report.Problems.Add("FIX: Root Transform Rotation is baked into the pose, so the body turns but the character doesn't");
                    if (s.loopTime != entry.Loop)
                        report.Problems.Add($"FIX: Loop Time is {s.loopTime} but the database says Loop is {entry.Loop}");
                }
                if (!report.Travels && report.NameSuggestsTravel)
                    report.Problems.Add("WARN: the name says it travels but the clip stays in place (an in-place clip, or Mixamo's In Place was ticked). It will be matched as standing still");

                reports.Add(report);
            }
            return reports;
        }

        private static bool IsFixable(string problem) => problem.StartsWith("FIX");

        // The report goes to the Console as one block, clips with problems first.
        private static void LogReports(MotionDatabase database, List<ClipReport> reports)
        {
            StringBuilder problems = new StringBuilder();
            StringBuilder clean = new StringBuilder();
            int problemClips = 0;

            foreach (ClipReport report in reports)
            {
                string head = $"{report.Name}   speed {report.AverageSpeed:F2} m/s";
                bool real = report.Problems.Exists(p => !p.StartsWith("INFO"));
                if (real)
                {
                    problemClips++;
                    problems.AppendLine(head);
                    foreach (string problem in report.Problems) problems.AppendLine("      " + problem);
                }
                else clean.AppendLine(head);
            }

            Debug.Log($"<color=cyan>[MotionClipAudit]</color> '{database.name}': {reports.Count} clips, {problemClips} with problems.\n\n" +
                      (problemClips > 0 ? "CLIPS WITH PROBLEMS\n" + problems + "\n" : "No problems found.\n\n") +
                      "CLIPS THAT LOOK FINE\n" + clean);
        }
    }
}
