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
        private const string LoopMenu = "Tools/Motion Matching/Set Loops And Strafe Tags From Names";
        private const string RigMenu = "Tools/Motion Matching/Convert Generic Clips To Humanoid";
        private const string RestoreRootMenu = "Tools/Motion Matching/Restore Pack Root Settings";
        private const string PackAvatarMenu = "Tools/Motion Matching/Use Pack Avatar On Clips";
        private const string TwistMenu = "Tools/Motion Matching/Hide Twisting Stop Clips";
        private const string DirectionMenu = "Tools/Motion Matching/Report Clip Directions And Speeds";
        private const string ProbeMenu = "Tools/Motion Matching/Probe Clips That Read As In Place";
        private const string LegTwistMenu = "Tools/Motion Matching/Flatten Leg Twist In Clips";
        private const string LegMirrorMenu = "Tools/Motion Matching/Copy One Leg Onto The Other Leg In Clips";
        private const string LegRestoreMenu = "Tools/Motion Matching/Restore Clips From Before Leg Copy";
        private const string TwistRestoreMenu = "Tools/Motion Matching/Restore Clips From Before Twist Fix (Original)";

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
            public AnimationClip StandaloneClip; // Set when the clip is a file of its own (.anim) and not part of a model file.
            public bool FromDefault; // True when the model file has no clip list of its own, so Unity's default import is in use.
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

        /// <summary>
        /// Some earlier fixes switched the Root Transform Rotation and Position (XZ) of the clips to Original, and on the pack's clips that
        /// made the legs look wrong. Here we go through every model file behind the database and put those two settings back to the
        /// default, Body Orientation and Center Of Mass, which is how the pack's own clips are set up. Nothing else in the clips changes.
        /// </summary>
        [MenuItem(RestoreRootMenu)]
        private static void RestorePackRootSettings()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we collect each model file behind the database once.
            HashSet<string> paths = new HashSet<string>();
            foreach (MotionDatabase.ClipEntry entry in database.Clips)
                if (entry.Clip != null) paths.Add(AssetDatabase.GetAssetPath(entry.Clip));

            // Then we look at each file's clip settings and count how many still have an Original setting switched on.
            List<ModelImporter> toChange = new List<ModelImporter>();
            foreach (string path in paths)
            {
                ModelImporter importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer == null) continue;
                ModelImporterClipAnimation[] animations = importer.clipAnimations;
                if (animations == null) continue;
                foreach (ModelImporterClipAnimation animation in animations)
                    if (animation.keepOriginalOrientation || animation.keepOriginalPositionXZ) { toChange.Add(importer); break; }
            }
            if (toChange.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", $"Nothing to restore in '{database.name}': no clip has Rotation or Position (XZ) set to Original.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching", $"This sets Root Transform Rotation to Body Orientation and Position (XZ) to Center Of Mass on {toChange.Count} model file(s). Continue?", "Restore", "Cancel"))
                return;

            // Now each file gets its two settings switched back, and is re-imported once.
            foreach (ModelImporter importer in toChange)
            {
                ModelImporterClipAnimation[] animations = importer.clipAnimations;
                for (int i = 0; i < animations.Length; i++)
                {
                    animations[i].keepOriginalOrientation = false;
                    animations[i].keepOriginalPositionXZ = false;
                }
                importer.clipAnimations = animations;
                importer.SaveAndReimport();
            }
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Put the pack's root settings back on {toChange.Count} model file(s). Now click Build Database.");
        }

        /// <summary>
        /// The pack's own clips are set to Copy From Other Avatar, using the avatar inside SkeletonSettings.fbx. Converting the clips to
        /// Humanoid gave each one an avatar of its own that Unity worked out by itself, and those can map bones differently, which makes the
        /// legs look wrong. Here we point every model file behind the database back at the pack's avatar, and then link the database to the
        /// re-imported clips by name.
        /// </summary>
        [MenuItem(PackAvatarMenu)]
        private static void UsePackAvatar()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we find the pack's avatar inside SkeletonSettings.fbx.
            Avatar packAvatar = null;
            foreach (string guid in AssetDatabase.FindAssets("SkeletonSettings"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith("SkeletonSettings.fbx")) continue;
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path)) if (asset is Avatar found && found.isHuman) packAvatar = found;
            }
            if (packAvatar == null)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Couldn't find a Humanoid avatar inside SkeletonSettings.fbx. Check that the file is set to Humanoid.", "OK");
                return;
            }

            // Then we collect every model file behind the database whose avatar is not already the pack's, and remember which entries use it.
            Dictionary<string, ModelImporter> files = new Dictionary<string, ModelImporter>();
            List<(int Index, string Path, string Name)> entries = new List<(int Index, string Path, string Name)>();
            for (int i = 0; i < database.Clips.Count; i++)
            {
                AnimationClip clip = database.Clips[i].Clip;
                if (clip == null) continue;
                string path = AssetDatabase.GetAssetPath(clip);
                ModelImporter importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer == null) continue;
                if (importer.animationType == ModelImporterAnimationType.Human && importer.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && importer.sourceAvatar == packAvatar) continue;
                files[path] = importer;
                entries.Add((i, path, clip.name));
            }
            if (files.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Every clip already uses the pack's avatar.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching", $"{files.Count} model file(s) behind '{database.name}' will be set to Humanoid, Copy From Other Avatar, using the pack's avatar. Continue?", "Do it", "Cancel"))
                return;

            // Now each file is pointed at the pack's avatar and re-imported once.
            foreach (KeyValuePair<string, ModelImporter> file in files)
            {
                file.Value.animationType = ModelImporterAnimationType.Human;
                file.Value.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                file.Value.sourceAvatar = packAvatar;
                file.Value.SaveAndReimport();
            }

            // Finally every entry is pointed at its re-imported clip, matched by name, and a file with only one clip counts as the match.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            int relinked = 0;
            foreach (var item in entries)
            {
                AnimationClip match = null;
                List<AnimationClip> candidates = new List<AnimationClip>();
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(item.Path))
                {
                    AnimationClip found = asset as AnimationClip;
                    if (found == null || found.name.StartsWith("__preview__")) continue;
                    candidates.Add(found);
                    if (found.name == item.Name) match = found;
                }
                if (match == null && candidates.Count == 1) match = candidates[0];
                if (match == null) continue;
                clips.GetArrayElementAtIndex(item.Index).FindPropertyRelative("Clip").objectReferenceValue = match;
                relinked++;
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();

            if (relinked < entries.Count)
                Debug.LogWarning($"<color=yellow>[MotionClipAudit]</color> Re-linked {relinked} of {entries.Count} clips. Any empty Clip slot needs its clip dragged back in.");
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Pointed {files.Count} model file(s) at the pack's avatar and re-linked {relinked} clip(s). Now click Build Database.");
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
                EditorUtility.DisplayDialog("Motion Matching", $"Nothing to fix in '{database.name}': no clip has an import setting that blocks its motion.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching",
                    $"This changes import settings on the model files behind {fixes} clip problem(s) in '{database.name}'. " +
                    "Afterwards rebuild the database. Continue?", "Fix them", "Cancel"))
                return;

            // Now we go through every clip and switch off what blocks it, remembering which model files we touched.
            HashSet<ModelImporter> touched = new HashSet<ModelImporter>();
            List<(int Index, string Path, string Name)> relink = new List<(int Index, string Path, string Name)>();
            int standaloneFixed = 0;
            foreach (ClipReport report in reports)
            {
                // A clip that is a file of its own gets its Loop Time set straight on the clip.
                if (report.StandaloneClip != null)
                {
                    bool wantLoop = database.Clips[report.Index].Loop;
                    AnimationClipSettings clipSettings = AnimationUtility.GetAnimationClipSettings(report.StandaloneClip);
                    if (clipSettings.loopTime != wantLoop)
                    {
                        clipSettings.loopTime = wantLoop;
                        AnimationUtility.SetAnimationClipSettings(report.StandaloneClip, clipSettings);
                        EditorUtility.SetDirty(report.StandaloneClip);
                        standaloneFixed++;
                    }
                    continue;
                }
                if (report.Importer == null || report.AnimationIndex < 0) continue;
                ModelImporterClipAnimation settings = report.Animations[report.AnimationIndex];
                MotionDatabase.ClipEntry entry = database.Clips[report.Index];

                bool changed = false;
                if ((report.Travels || report.NameSuggestsTravel) && settings.lockRootPositionXZ) { settings.lockRootPositionXZ = false; changed = true; }
                if (report.NameSuggestsTurn && settings.lockRootRotation) { settings.lockRootRotation = false; changed = true; }
                if (settings.loopTime != entry.Loop) { settings.loopTime = entry.Loop; changed = true; }

                // Only a clip that really changed gets its settings written back to the model file.
                if (!changed) continue;
                // A file on Unity's default import has no clip list yet. Writing one gives the clip a new internal ID, so we keep its name
                // and remember where it lived, and afterwards we point the database back at the re-imported clip.
                if (report.FromDefault)
                {
                    settings.name = entry.Clip.name;
                    relink.Add((report.Index, AssetDatabase.GetAssetPath(entry.Clip), entry.Clip.name));
                }
                report.Animations[report.AnimationIndex] = settings;
                report.Importer.clipAnimations = report.Animations;
                touched.Add(report.Importer);
            }

            // Then each touched model file gets re-imported once, so the new settings take effect.
            foreach (ModelImporter importer in touched) importer.SaveAndReimport();
            if (standaloneFixed > 0) AssetDatabase.SaveAssets();

            // Finally the clips that moved to a new internal ID get found again by name, and the database entries are pointed at them.
            int relinked = 0;
            if (relink.Count > 0)
            {
                SerializedObject serialized = new SerializedObject(database);
                SerializedProperty clips = serialized.FindProperty("_clips");
                foreach (var item in relink)
                {
                    foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(item.Path))
                    {
                        AnimationClip found = asset as AnimationClip;
                        if (found == null || found.name != item.Name || found.name.StartsWith("__preview__")) continue;
                        clips.GetArrayElementAtIndex(item.Index).FindPropertyRelative("Clip").objectReferenceValue = found;
                        relinked++;
                        break;
                    }
                }
                serialized.ApplyModifiedProperties();
                AssetDatabase.SaveAssets();
                if (relinked < relink.Count)
                    Debug.LogWarning($"<color=yellow>[MotionClipAudit]</color> Re-linked {relinked} of {relink.Count} clips. Any empty Clip slot in the database needs its clip dragged back in.");
            }
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Fixed settings on {touched.Count} model file(s), set Loop Time on {standaloneFixed} clip file(s), re-linked {relinked} clip(s). Run Check to confirm.");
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

        /// <summary>
        /// Walks, runs, jogs, sprints, strafes, backward steps and idles have to loop, and strafes and backward steps need the Strafe tag
        /// so they are used in player mode. Here we read each clip's name and set those two things for the obvious cases. Clips whose name says
        /// start, stop, end, turn, arc or jump are left alone, and so are tags that are already filled in. Afterwards run Fix Clip Import Settings
        /// and then Build.
        /// </summary>
        [MenuItem(LoopMenu)]
        private static void SetLoopsAndStrafeTags()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            StringBuilder log = new StringBuilder();
            int loopsSet = 0, tagsSet = 0;
            for (int i = 0; i < clips.arraySize; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (clip == null) continue;

                string lower = clip.name.ToLowerInvariant();
                bool oneShotWord = lower.Contains("start") || lower.Contains("stop") || lower.Contains("end") || lower.Contains("turn") || lower.Contains("arc") || lower.Contains("jump");
                if (oneShotWord) continue;

                // Clips that keep going get Loop on.
                bool loopWord = lower.Contains("idle") || lower.Contains("walk") || lower.Contains("run") || lower.Contains("jog") || lower.Contains("sprint")
                                || lower.Contains("strafe") || lower.Contains("backward");
                SerializedProperty loop = entry.FindPropertyRelative("Loop");
                if (loopWord && !loop.boolValue)
                {
                    loop.boolValue = true;
                    loopsSet++;
                    log.AppendLine($"  Loop on: {clip.name}");
                }

                // Sideways and backward clips get the Strafe tag, unless they already have a tag of their own.
                SerializedProperty tags = entry.FindPropertyRelative("Tags");
                if ((lower.Contains("strafe") || lower.Contains("backward")) && string.IsNullOrWhiteSpace(tags.stringValue))
                {
                    tags.stringValue = "Strafe";
                    tagsSet++;
                    log.AppendLine($"  Strafe tag: {clip.name}");
                }
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Turned Loop on for {loopsSet} clip(s) and added the Strafe tag to {tagsSet}. Now run Fix Clip Import Settings, then Build.\n{log}");
        }

        /// <summary>
        /// Every clip in the database has to come from a Humanoid rig, because the character is a Humanoid. A model file imported as
        /// Generic animates bones by name, and none of those names exist on our character, so the clip does nothing. Here we switch those
        /// files to Humanoid (Create From This Model), re-import them, and point the database entries back at the re-imported clips.
        /// </summary>
        [MenuItem(RigMenu)]
        private static void ConvertGenericToHumanoid()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we collect every model file behind the database whose rig is not Humanoid, and remember which entries use it.
            Dictionary<string, ModelImporter> files = new Dictionary<string, ModelImporter>();
            List<(int Index, string Path, string Name)> entries = new List<(int Index, string Path, string Name)>();
            for (int i = 0; i < database.Clips.Count; i++)
            {
                AnimationClip clip = database.Clips[i].Clip;
                if (clip == null) continue;
                string path = AssetDatabase.GetAssetPath(clip);
                ModelImporter importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer == null || importer.animationType == ModelImporterAnimationType.Human) continue;
                files[path] = importer;
                entries.Add((i, path, clip.name));
            }
            if (files.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Every clip already comes from a Humanoid model file.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching",
                    $"{files.Count} model file(s) behind '{database.name}' are not Humanoid. They will be switched to Humanoid (Create From This Model) and re-imported. Continue?",
                    "Convert them", "Cancel"))
                return;

            // Then each file becomes Humanoid with its own avatar, and gets re-imported once.
            foreach (KeyValuePair<string, ModelImporter> file in files)
            {
                file.Value.animationType = ModelImporterAnimationType.Human;
                file.Value.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                file.Value.SaveAndReimport();
            }

            // Finally every entry gets pointed at its re-imported clip. We match by name, and a file with only one clip counts as the match.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            int relinked = 0;
            foreach (var item in entries)
            {
                AnimationClip match = null;
                List<AnimationClip> candidates = new List<AnimationClip>();
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(item.Path))
                {
                    AnimationClip found = asset as AnimationClip;
                    if (found == null || found.name.StartsWith("__preview__")) continue;
                    candidates.Add(found);
                    if (found.name == item.Name) match = found;
                }
                if (match == null && candidates.Count == 1) match = candidates[0];
                if (match == null) continue;

                clips.GetArrayElementAtIndex(item.Index).FindPropertyRelative("Clip").objectReferenceValue = match;
                relinked++;
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();

            if (relinked < entries.Count)
                Debug.LogWarning($"<color=yellow>[MotionClipAudit]</color> Re-linked {relinked} of {entries.Count} clips. Any empty Clip slot needs its clip dragged back in.");
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Converted {files.Count} model file(s) to Humanoid and re-linked {relinked} clip(s). Rebuild the database now.");
        }

        /// <summary>
        /// Stop and end clips are meant to bring a moving character to rest, but some of them turn the body on the way: the ones named
        /// front-left, back-right and so on pivot toward a side. Here we measure, from the baked data, how far each stop clip turns the
        /// body in 0.6 seconds and which way it travels, and any that turn or drift more than 25 degrees get the Skip tag.
        /// Clearing the tag brings a clip back. No rebuild is needed.
        /// </summary>
        [MenuItem(TwistMenu)]
        private static void HideTwistingStopClips()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we look at every pose of every clip: the facing 0.6 seconds ahead tells how much the body will have turned, and the hips velocity tells where it goes.
            int clipCount = database.Clips.Count;
            int pointCount = database.TrajectoryTimes.Length;
            int lastDirection = MotionFeatureLayout.TrajectoryDirectionsStart(pointCount) + (pointCount - 1) * MotionFeatureLayout.FloatsPerTrajectoryPoint;
            float[] maxTurn = new float[clipCount];
            float[] sumX = new float[clipCount];
            float[] sumZ = new float[clipCount];
            int[] count = new int[clipCount];
            float[] raw = database.RawFeatures;
            int dimension = database.Dimension;
            MotionDatabase.PoseInfo[] poses = database.Poses;
            for (int p = 0; p < poses.Length; p++)
            {
                int clip = poses[p].ClipIndex;
                float turn = Mathf.Abs(Mathf.Atan2(raw[p * dimension + lastDirection], raw[p * dimension + lastDirection + 1]) * Mathf.Rad2Deg);
                if (turn > maxTurn[clip]) maxTurn[clip] = turn;
                sumX[clip] += raw[p * dimension + MotionFeatureLayout.HipsVelocityStart];
                sumZ[clip] += raw[p * dimension + MotionFeatureLayout.HipsVelocityStart + 2];
                count[clip]++;
            }

            // Then every stop clip that turns or drifts too much gets hidden, and the ones that stay are listed too, so the choice is easy to check.
            SerializedObject serialized = new SerializedObject(database);
            SerializedProperty clips = serialized.FindProperty("_clips");
            StringBuilder hidden = new StringBuilder();
            StringBuilder kept = new StringBuilder();
            int hiddenCount = 0;
            for (int i = 0; i < clips.arraySize && i < clipCount; i++)
            {
                SerializedProperty entry = clips.GetArrayElementAtIndex(i);
                SerializedProperty tags = entry.FindPropertyRelative("Tags");
                AnimationClip clip = entry.FindPropertyRelative("Clip").objectReferenceValue as AnimationClip;
                if (clip == null || count[i] == 0) continue;

                string lower = clip.name.ToLowerInvariant();
                if (!lower.Contains("stop") && !lower.Contains("jogend")) continue;

                float heading = Mathf.Atan2(sumX[i], sumZ[i]) * Mathf.Rad2Deg;
                string numbers = $"turns up to {maxTurn[i]:F0} deg, travels {heading:F0} deg";
                if (maxTurn[i] < 25f && Mathf.Abs(heading) < 25f) { kept.AppendLine($"  {clip.name} ({numbers})"); continue; }

                tags.stringValue = "Skip";
                hidden.AppendLine($"  {clip.name} ({numbers})");
                hiddenCount++;
            }
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[MotionClipAudit]</color> Hid {hiddenCount} stop clip(s) that turn or drift to a side.\n{hidden}\nKept:\n{kept}");
        }

        /// <summary>
        /// A read-only report: for every clip that travels, the way it really moves in its own frame (0 is forward, 90 is right,
        /// 180 is backward) and how fast, grouped by direction. It changes nothing in the project.
        /// </summary>
        [MenuItem(DirectionMenu)]
        private static void ReportDirections()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;

            // First we add up every pose's hips velocity per clip, the same way the hide tool does.
            int clipCount = database.Clips.Count;
            float[] sumX = new float[clipCount];
            float[] sumZ = new float[clipCount];
            float[] sumSpeed = new float[clipCount];
            int[] count = new int[clipCount];
            float[] raw = database.RawFeatures;
            int dimension = database.Dimension;
            MotionDatabase.PoseInfo[] poses = database.Poses;
            for (int p = 0; p < poses.Length; p++)
            {
                int clip = poses[p].ClipIndex;
                float x = raw[p * dimension + MotionFeatureLayout.HipsVelocityStart];
                float z = raw[p * dimension + MotionFeatureLayout.HipsVelocityStart + 2];
                sumX[clip] += x;
                sumZ[clip] += z;
                sumSpeed[clip] += Mathf.Sqrt(x * x + z * z);
                count[clip]++;
            }

            // Then every travelling clip lands in one of four groups by its average heading.
            string[] groupNames = { "FORWARD (within 30 deg of straight ahead)", "RIGHT (60 to 120 deg)", "LEFT (-60 to -120 deg)", "BACKWARD (over 150 deg)", "IN BETWEEN (diagonals and odd headings)" };
            List<string>[] groups = { new List<string>(), new List<string>(), new List<string>(), new List<string>(), new List<string>() };
            for (int i = 0; i < clipCount; i++)
            {
                MotionDatabase.ClipEntry entry = database.Clips[i];
                if (entry.Clip == null || count[i] == 0) continue;

                float speed = sumSpeed[i] / count[i];
                if (speed < TravelSpeed) continue;

                float angle = Mathf.Atan2(sumX[i], sumZ[i]) * Mathf.Rad2Deg;
                float abs = Mathf.Abs(angle);
                int group = abs <= 30f ? 0 : (abs >= 150f ? 3 : (abs >= 60f && abs <= 120f ? (angle > 0f ? 1 : 2) : 4));
                groups[group].Add($"  {speed:F2} m/s  {angle,5:F0} deg   {entry.Clip.name}   [{(string.IsNullOrEmpty(entry.Tags) ? "no tags" : entry.Tags)}]");
            }

            StringBuilder report = new StringBuilder();
            for (int g = 0; g < groups.Length; g++)
            {
                groups[g].Sort();
                report.AppendLine($"{groupNames[g]}: {groups[g].Count}");
                foreach (string line in groups[g]) report.AppendLine(line);
                report.AppendLine();
            }
            Debug.Log($"<color=cyan>[MotionClipAudit]</color> Directions and speeds of travelling clips (read only).\n\n{report}");
        }

        /// <summary>
        /// For every clip the audit flags as "stays in place", this poses the source model through the clip and reports
        /// where the travel actually is: in the hips, in the root transform, or in the clip's root-motion curves.
        /// </summary>
        [MenuItem(ProbeMenu)]
        private static void Probe()
        {
            MotionDatabase database = FindDatabase();
            if (database == null) return;
            if (database.SourceModel == null) { Debug.LogWarning("<color=yellow>[MotionClipAudit]</color> The database has no Source Model."); return; }

            // First we gather the clips the audit says travel by name but measure as standing still.
            List<ClipReport> reports = BuildReports(database).FindAll(r => !r.Travels && !r.Name.ToLowerInvariant().Contains("idle") && database.Clips[r.Index].Clip.length > 0.4f);
            if (reports.Count == 0) { Debug.Log("<color=cyan>[MotionClipAudit]</color> Nothing to probe, no clip reads as in place."); return; }

            // Then we pose a copy of the source model through each of them and read where the movement went.
            GameObject instance = Object.Instantiate(database.SourceModel);
            StringBuilder log = new StringBuilder();
            try
            {
                Animator animator = instance.GetComponentInChildren<Animator>();
                Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
                if (hips == null) { Debug.LogWarning("<color=yellow>[MotionClipAudit]</color> The Source Model has no humanoid hips."); return; }
                log.AppendLine($"Source model: {database.SourceModel.name}, avatar: {animator.avatar.name}");

                int shown = 0;
                foreach (ClipReport report in reports)
                {
                    if (shown++ >= 12) break;
                    AnimationClip clip = database.Clips[report.Index].Clip;

                    clip.SampleAnimation(instance, 0f);
                    Vector3 hipsStart = hips.position, rootStart = instance.transform.position;
                    clip.SampleAnimation(instance, clip.length);
                    Vector3 hipsEnd = hips.position, rootEnd = instance.transform.position;
                    Vector3 hipsMove = hipsEnd - hipsStart; hipsMove.y = 0f;
                    Vector3 rootMove = rootEnd - rootStart; rootMove.y = 0f;

                    // The root-motion curves of a humanoid clip are stored under these names, so we read their range directly.
                    string curveInfo = "";
                    int bindingCount = 0;
                    foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        bindingCount++;
                        if (binding.propertyName != "RootT.x" && binding.propertyName != "RootT.z") continue;
                        AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                        if (curve == null || curve.length == 0) continue;
                        curveInfo += $" {binding.propertyName} {curve[0].value:F2} to {curve[curve.length - 1].value:F2};";
                    }

                    log.AppendLine($"{report.Name} [{AssetDatabase.GetAssetPath(clip)}, database speed {report.AverageSpeed:F2}, loop {database.Clips[report.Index].Loop}]: length {clip.length:F2}s, humanMotion {clip.isHumanMotion}, averageSpeed {clip.averageSpeed.magnitude:F2}, apparentSpeed {clip.apparentSpeed:F2}, hips moved {hipsMove.magnitude:F2} m, model root moved {rootMove.magnitude:F2} m, curves {bindingCount},{(curveInfo.Length > 0 ? curveInfo : " no RootT curves")}");
                }
            }
            finally { Object.DestroyImmediate(instance); }

            Debug.Log($"<color=cyan>[MotionClipAudit]</color> Probe of clips that read as in place:\n{log}");
        }

        /// <summary>
        /// Some clips carry a wild twist in the thigh and shin of one leg, which shows up as a wobbling knee and foot that is worst around the
        /// loop point. Here we take the twist curves of both legs and flatten them to zero. It works on the .anim clips you have selected,
        /// and when none is selected, on the standalone .anim clips of the database. A copy of each clip is kept next to it first.
        /// </summary>
        [MenuItem(LegTwistMenu)]
        public static void FlattenLegTwist()
        {
            // First we collect the clips we are allowed to edit: only standalone .anim files, because a clip inside a model file is read-only.
            List<AnimationClip> clips = new List<AnimationClip>();
            foreach (Object selected in Selection.objects)
                if (selected is AnimationClip chosen && AssetDatabase.GetAssetPath(chosen).EndsWith(".anim")) clips.Add(chosen);

            if (clips.Count == 0)
            {
                MotionDatabase database = FindDatabase();
                if (database == null) return;
                foreach (MotionDatabase.ClipEntry entry in database.Clips)
                    if (entry.Clip != null && AssetDatabase.GetAssetPath(entry.Clip).EndsWith(".anim") && !clips.Contains(entry.Clip)) clips.Add(entry.Clip);
            }

            if (clips.Count == 0)
            {
                EditorUtility.DisplayDialog("Flatten Leg Twist", "No standalone .anim clips were found. Select a .anim clip in the Project window, or select the database that uses some.", "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog("Flatten Leg Twist", $"This sets the thigh and shin twist of both legs to zero in {clips.Count} clip(s). A copy of each clip is saved next to it first. Go ahead?", "Flatten", "Cancel"))
                return;

            // Now we go clip by clip, keep a copy of the original, and flatten every leg twist curve, noting how big the twist was on each side.
            StringBuilder log = new StringBuilder();
            foreach (AnimationClip clip in clips)
            {
                string path = AssetDatabase.GetAssetPath(clip);
                string backupPath = path.Substring(0, path.Length - ".anim".Length) + " (before twist fix).anim";
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(backupPath) == null) AssetDatabase.CopyAsset(path, backupPath);

                float leftRange = 0f, rightRange = 0f;
                int flattened = 0;
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
                {
                    if (!binding.propertyName.Contains("Leg Twist In-Out")) continue;

                    AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                    if (curve == null || curve.length == 0) continue;

                    float low = float.MaxValue, high = float.MinValue;
                    Keyframe[] flat = new Keyframe[curve.length];
                    for (int k = 0; k < curve.length; k++)
                    {
                        low = Mathf.Min(low, curve[k].value);
                        high = Mathf.Max(high, curve[k].value);
                        flat[k] = new Keyframe(curve[k].time, 0f, 0f, 0f);
                    }

                    if (binding.propertyName.StartsWith("Left")) leftRange = Mathf.Max(leftRange, high - low);
                    else rightRange = Mathf.Max(rightRange, high - low);

                    AnimationUtility.SetEditorCurve(clip, binding, new AnimationCurve(flat));
                    flattened++;
                }

                EditorUtility.SetDirty(clip);
                log.AppendLine($"{clip.name}: flattened {flattened} twist curves (twist swing before: left {leftRange:F2}, right {rightRange:F2}). Original kept as '{backupPath}'.");
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"<color=cyan>[MotionClipAudit]</color> Leg twist flattened. Build the database again so the baked data matches the new clips.\n{log}");
        }

        /// <summary>
        /// In a steady walk one leg does what the other leg did half a stride earlier. Some clips have a leg that doesn't, with a
        /// knee and foot that swing out of step. Here we ask which leg is the good one, take its forward-back swing, knee bend, foot up-down
        /// and toes curves, and give them to the other leg, shifted by half the clip length. A copy of each clip is kept next to it first.
        /// </summary>
        [MenuItem(LegMirrorMenu)]
        public static void CopyRightLegOntoLeft()
        {
            // First we collect the clips we are allowed to edit, the same way the twist tool does.
            List<AnimationClip> clips = new List<AnimationClip>();
            foreach (Object selected in Selection.objects)
                if (selected is AnimationClip chosen && AssetDatabase.GetAssetPath(chosen).EndsWith(".anim")) clips.Add(chosen);

            if (clips.Count == 0)
            {
                MotionDatabase database = FindDatabase();
                if (database == null) return;
                foreach (MotionDatabase.ClipEntry entry in database.Clips)
                    if (entry.Clip != null && AssetDatabase.GetAssetPath(entry.Clip).EndsWith(".anim") && !clips.Contains(entry.Clip)) clips.Add(entry.Clip);
            }

            if (clips.Count == 0)
            {
                EditorUtility.DisplayDialog("Copy Right Leg Onto Left", "No standalone .anim clips were found. Select a .anim clip in the Project window, or select the database that uses some.", "OK");
                return;
            }

            // Now we ask which leg should be the model. The answer decides which side we read from and which side we write to.
            int choice = EditorUtility.DisplayDialogComplex("Copy One Leg Onto The Other",
                $"Which leg looks right? Its swing, knee, foot and toes are copied onto the other leg in {clips.Count} clip(s), so this only suits looping walks and runs. A copy of each clip is saved next to it first. If you already ran this once, use 'Restore Clips From Before Leg Copy' first.",
                "Right leg is good", "Left leg is good", "Cancel");
            if (choice == 2) return;
            string goodSide = choice == 0 ? "Right " : "Left ";
            string badSide = choice == 0 ? "Left " : "Right ";

            // The four muscles below move the leg forward and back, so the right leg's value can be used as it is, without flipping its sign.
            string[] muscles = { "Upper Leg Front-Back", "Lower Leg Stretch", "Foot Up-Down", "Toes Up-Down" };
            StringBuilder log = new StringBuilder();

            foreach (AnimationClip clip in clips)
            {
                string path = AssetDatabase.GetAssetPath(clip);
                string backupPath = path.Substring(0, path.Length - ".anim".Length) + " (before leg copy).anim";
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(backupPath) == null) AssetDatabase.CopyAsset(path, backupPath);

                // Now we sample the right leg at every frame of the clip, half a clip length ahead, and write that into the left leg's curve.
                float length = clip.length;
                int frames = Mathf.Max(2, Mathf.RoundToInt(length * 30f));
                int copied = 0;

                foreach (string muscle in muscles)
                {
                    EditorCurveBinding rightBinding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), goodSide + muscle);
                    EditorCurveBinding leftBinding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), badSide + muscle);
                    AnimationCurve right = AnimationUtility.GetEditorCurve(clip, rightBinding);
                    if (right == null || right.length < 2) continue;

                    // The right leg curve is read as a loop, so a time past the end wraps around to the start.
                    float Sample(float time) => right.Evaluate(Mathf.Repeat(time, length));

                    Keyframe[] keys = new Keyframe[frames + 1];
                    float step = length / frames;
                    float h = step * 0.5f;
                    for (int i = 0; i <= frames; i++)
                    {
                        float t = i * step;
                        float ahead = t + length * 0.5f;
                        float slope = (Sample(ahead + h) - Sample(ahead - h)) / (2f * h);
                        keys[i] = new Keyframe(t, Sample(ahead), slope, slope);
                    }

                    // The last key has to land exactly on the first one, so the loop closes without a hitch.
                    keys[frames].value = keys[0].value;
                    keys[frames].inTangent = keys[0].outTangent;

                    AnimationUtility.SetEditorCurve(clip, leftBinding, new AnimationCurve(keys));
                    copied++;
                }

                EditorUtility.SetDirty(clip);
                log.AppendLine($"{clip.name}: rebuilt {copied} {badSide.Trim().ToLower()} leg curves from the {goodSide.Trim().ToLower()} leg. Original kept as '{backupPath}'.");
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"<color=cyan>[MotionClipAudit]</color> One leg rebuilt from the other. Build the database again so the baked data matches the new clips.\n{log}");
        }

        /// <summary>
        /// This puts every clip back to how it was before the leg copy. We load the saved copy and pour its data into the clip,
        /// which keeps the clip's identity, so the database still finds it.
        /// </summary>
        [MenuItem(LegRestoreMenu)]
        public static void RestoreBeforeLegCopy() => RestoreFromCopy(" (before leg copy).anim");

        /// <summary>The same restore, but all the way back to the original clip, from before the twist was flattened.</summary>
        [MenuItem(TwistRestoreMenu)]
        public static void RestoreBeforeTwistFix() => RestoreFromCopy(" (before twist fix).anim");

        private static void RestoreFromCopy(string suffix)
        {
            List<AnimationClip> clips = new List<AnimationClip>();
            foreach (Object selected in Selection.objects)
                if (selected is AnimationClip chosen && AssetDatabase.GetAssetPath(chosen).EndsWith(".anim")) clips.Add(chosen);

            if (clips.Count == 0)
            {
                MotionDatabase database = FindDatabase();
                if (database == null) return;
                foreach (MotionDatabase.ClipEntry entry in database.Clips)
                    if (entry.Clip != null && AssetDatabase.GetAssetPath(entry.Clip).EndsWith(".anim") && !clips.Contains(entry.Clip)) clips.Add(entry.Clip);
            }

            StringBuilder log = new StringBuilder();
            foreach (AnimationClip clip in clips)
            {
                string path = AssetDatabase.GetAssetPath(clip);
                string backupPath = path.Substring(0, path.Length - ".anim".Length) + suffix;
                AnimationClip backup = AssetDatabase.LoadAssetAtPath<AnimationClip>(backupPath);
                if (backup == null) continue;

                string keepName = clip.name;
                EditorUtility.CopySerialized(backup, clip);
                clip.name = keepName;
                EditorUtility.SetDirty(clip);
                log.AppendLine($"{keepName}: restored from '{backupPath}'.");
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"<color=cyan>[MotionClipAudit]</color> Restore finished. Build the database again.\n{(log.Length > 0 ? log.ToString() : "No clip had a saved copy with that name next to it.")}");
        }

        // The audit needs a database to look at: the selected one, or else the first one in the project.
        private static MotionDatabase FindDatabase()
        {
            // First we use the database that is selected in the Project window.
            MotionDatabase database = Selection.activeObject as MotionDatabase;

            // If a character is selected instead, we use the database its Motion Matching Player points at.
            if (database == null && Selection.activeGameObject != null)
            {
                MotionMatchingPlayer player = Selection.activeGameObject.GetComponentInParent<MotionMatchingPlayer>();
                if (player != null) database = new SerializedObject(player).FindProperty("_database").objectReferenceValue as MotionDatabase;
            }

            // Only when neither is selected do we fall back on the first database in the project, and we say so in the Console.
            if (database == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:MotionDatabase");
                if (guids.Length > 0)
                    database = AssetDatabase.LoadAssetAtPath<MotionDatabase>(AssetDatabase.GUIDToAssetPath(guids[0]));
                if (database != null) Debug.Log($"<color=cyan>[MotionClipAudit]</color> Nothing selected, so using the first database in the project: '{database.name}'. Select the one you want in the Project window to use another.");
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
                report.NameSuggestsTravel = (lower.Contains("walk") || lower.Contains("jog") || lower.Contains("run") || lower.Contains("sprint")
                                             || lower.Contains("strafe") || lower.Contains("backward"))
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

                    // A plain Mixamo import has one default clip named after the take ("mixamo.com"), not after the clip, so a single entry counts as the match.
                    report.FromDefault = report.Importer.clipAnimations == null || report.Importer.clipAnimations.Length == 0;
                    if (report.AnimationIndex < 0 && report.Animations.Length == 1) report.AnimationIndex = 0;
                }

                // A clip from a Generic rig can't drive a Humanoid model at all, so we say so first.
                if (report.Importer != null && report.Importer.animationType != ModelImporterAnimationType.Human)
                    report.Problems.Add("WARN: this model file is imported as " + report.Importer.animationType + ", not Humanoid, so it can't move the character. Run Convert Generic Clips To Humanoid");

                // And now we compare what the data says with what the import says, and note every mismatch.
                if (report.Importer == null)
                {
                    // A clip that is a file of its own has no import settings, but it has its own Loop Time, and it has to be a Humanoid clip to move our character.
                    report.StandaloneClip = entry.Clip;
                    if (!entry.Clip.isHumanMotion)
                        report.Problems.Add("WARN: this clip is not a Humanoid clip, so it can't move the character. Use a clip that comes from a Humanoid model file");
                    if (AnimationUtility.GetAnimationClipSettings(entry.Clip).loopTime != entry.Loop)
                        report.Problems.Add($"FIX: Loop Time on the clip is {!entry.Loop} but the database says Loop is {entry.Loop}");
                }
                else if (report.AnimationIndex < 0)
                    report.Problems.Add("INFO: couldn't match the clip to a settings entry in its model file");
                else
                {
                    ModelImporterClipAnimation s = report.Animations[report.AnimationIndex];

                    // A clip on Unity's default import can be fixed too: the Fix menu writes its settings under the same name and then re-links the database to it.
                    string fixWord = "FIX";
                    if ((report.Travels || report.NameSuggestsTravel) && s.lockRootPositionXZ)
                        report.Problems.Add(fixWord + ": Root Transform Position (XZ) is baked into the pose, so the body travels but the character doesn't, and it snaps back every loop");
                    if (report.NameSuggestsTurn && s.lockRootRotation)
                        report.Problems.Add(fixWord + ": Root Transform Rotation is baked into the pose, so the body turns but the character doesn't");
                    if (s.loopTime != entry.Loop)
                        report.Problems.Add($"{fixWord}: Loop Time is {s.loopTime} but the database says Loop is {entry.Loop}");
                }
                if (!report.Travels && report.NameSuggestsTravel)
                {
                    // The root settings are shown too, because they say whether the travel was lost in the import or never in the file.
                    string rootInfo = "";
                    if (report.Importer != null && report.AnimationIndex >= 0)
                    {
                        ModelImporterClipAnimation r = report.Animations[report.AnimationIndex];
                        rootInfo = $" [Bake XZ: {(r.lockRootPositionXZ ? "ON" : "off")}, Bake rotation: {(r.lockRootRotation ? "ON" : "off")}, Bake Y: {(r.lockRootHeightY ? "ON" : "off")}, default import: {(report.FromDefault ? "yes" : "no")}]";
                    }
                    report.Problems.Add("WARN: the name says it travels but the clip stays in place (an in-place clip, or Mixamo's In Place was ticked). It will be matched as standing still" + rootInfo);
                }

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
