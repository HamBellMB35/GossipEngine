using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// Points the model files behind a Motion Database at the pack's own avatar, one file at a time, which is the same thing the
    /// Rig tab does when you pick Copy From Other Avatar and press Apply. If a file fails to come back as a Humanoid clip, that
    /// file goes straight back to how it was, and the meta files are backed up outside the Assets folder before anything starts.
    /// </summary>
    public static class ClipAvatarSwap
    {
        private const string SwapMenu = "Tools/Motion Matching/Switch Clips To Pack Avatar (Safe)";

        [MenuItem(SwapMenu)]
        private static void Swap()
        {
            // First we take the database that is selected in the Project window.
            MotionDatabase database = Selection.activeObject as MotionDatabase;
            if (database == null)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Select a Motion Database in the Project window first.", "OK");
                return;
            }

            // Then we look inside SkeletonSettings.fbx for the pack's Humanoid avatar.
            Avatar packAvatar = null;
            foreach (string guid in AssetDatabase.FindAssets("SkeletonSettings"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith("SkeletonSettings.fbx")) continue;
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path)) if (asset is Avatar found && found.isHuman) packAvatar = found;
            }
            if (packAvatar == null)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Couldn't find a Humanoid avatar inside SkeletonSettings.fbx.", "OK");
                return;
            }

            // Now we collect every model file behind the database that doesn't already use that avatar, each one only once.
            List<string> paths = new List<string>();
            foreach (MotionDatabase.ClipEntry entry in database.Clips)
            {
                if (entry.Clip == null) continue;
                string path = AssetDatabase.GetAssetPath(entry.Clip);
                ModelImporter importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer == null || paths.Contains(path)) continue;
                if (importer.animationType == ModelImporterAnimationType.Human && importer.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && importer.sourceAvatar == packAvatar) continue;
                paths.Add(path);
            }
            if (paths.Count == 0)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Every clip already uses the pack's avatar.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Motion Matching", $"{paths.Count} model file(s) will be switched to Copy From Other Avatar using '{packAvatar.name}'. Their meta files are backed up first. Continue?", "Do it", "Cancel"))
                return;

            // Before touching anything we copy each meta file into a backup folder that sits next to Assets, not inside it.
            string backupFolder = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "MotionMatchingBackups", "AvatarSwap");
            Directory.CreateDirectory(backupFolder);
            foreach (string path in paths) File.Copy(path + ".meta", Path.Combine(backupFolder, Path.GetFileName(path) + ".meta"), true);

            // Now each file is switched and re-imported on its own, and we check the clip came back as Humanoid motion before moving on.
            List<string> switched = new List<string>();
            List<string> reverted = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                EditorUtility.DisplayProgressBar("Switching clips to the pack avatar", path, (float)i / paths.Count);

                ModelImporter importer = AssetImporter.GetAtPath(path) as ModelImporter;
                ModelImporterAvatarSetup previousSetup = importer.avatarSetup;
                Avatar previousSource = importer.sourceAvatar;

                importer.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                importer.sourceAvatar = packAvatar;
                importer.SaveAndReimport();

                bool humanMotion = false;
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    AnimationClip clip = asset as AnimationClip;
                    if (clip != null && !clip.name.StartsWith("__preview__") && clip.isHumanMotion) humanMotion = true;
                }

                // If the clip didn't come back as Humanoid motion, this file goes straight back to how it was.
                if (humanMotion) { switched.Add(Path.GetFileNameWithoutExtension(path)); continue; }
                importer = AssetImporter.GetAtPath(path) as ModelImporter;
                importer.avatarSetup = previousSetup;
                importer.sourceAvatar = previousSource;
                importer.SaveAndReimport();
                reverted.Add(Path.GetFileNameWithoutExtension(path));
            }
            EditorUtility.ClearProgressBar();
            AssetDatabase.SaveAssets();

            // Finally we say what happened. The clips stay in the same files, so the database still points at them.
            if (reverted.Count > 0)
                Debug.LogWarning($"<color=yellow>[ClipAvatarSwap]</color> {reverted.Count} file(s) failed and were put back: {string.Join(", ", reverted)}. Check the Console above for the rig error.");
            Debug.Log($"<color=lime>[ClipAvatarSwap]</color> Switched {switched.Count} of {paths.Count} file(s) to '{packAvatar.name}'. Meta backups are in {backupFolder}. Now click Build Database.");
        }
    }
}
