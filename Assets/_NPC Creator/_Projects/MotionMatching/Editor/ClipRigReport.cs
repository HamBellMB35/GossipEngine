using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// A read-only look at how every model file behind a Motion Database is rigged. It changes nothing: it only reports the
    /// rig type, where the avatar comes from and the Root Transform rotation setting, grouped so the odd ones out stand apart.
    /// </summary>
    public static class ClipRigReport
    {
        private const string ReportMenu = "Tools/Motion Matching/Report Clip Rig Settings";

        [MenuItem(ReportMenu)]
        private static void Report()
        {
            // First we take the database that is selected in the Project window.
            MotionDatabase database = Selection.activeObject as MotionDatabase;
            if (database == null)
            {
                EditorUtility.DisplayDialog("Motion Matching", "Select a Motion Database in the Project window first.", "OK");
                return;
            }

            // Now we walk its clips and remember which model file each one lives in, so every file is only read once.
            Dictionary<string, List<string>> clipsByFile = new Dictionary<string, List<string>>();
            foreach (MotionDatabase.ClipEntry entry in database.Clips)
            {
                if (entry.Clip == null) continue;
                string path = AssetDatabase.GetAssetPath(entry.Clip);
                if (!clipsByFile.ContainsKey(path)) clipsByFile[path] = new List<string>();
                clipsByFile[path].Add(entry.Clip.name);
            }

            // Then for each file we read its rig settings and write them down as one short line, and group files that share the same line.
            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>();
            foreach (KeyValuePair<string, List<string>> file in clipsByFile)
            {
                ModelImporter importer = AssetImporter.GetAtPath(file.Key) as ModelImporter;
                string signature;
                if (importer == null)
                {
                    signature = "not a model file (standalone clip)";
                }
                else
                {
                    string avatarSource = importer.avatarSetup == ModelImporterAvatarSetup.CopyFromOther
                        ? (importer.sourceAvatar != null ? importer.sourceAvatar.name : "NONE")
                        : "itself";

                    // We read the Root Transform flags from the first clip, or from Unity's default clip when the file has no list of its own.
                    ModelImporterClipAnimation[] animations = importer.clipAnimations;
                    if (animations == null || animations.Length == 0) animations = importer.defaultClipAnimations;
                    string rotation = "?";
                    string positionXZ = "?";
                    if (animations != null && animations.Length > 0)
                    {
                        rotation = animations[0].keepOriginalOrientation ? "Original" : "Body Orientation";
                        positionXZ = animations[0].keepOriginalPositionXZ ? "Original" : "Center Of Mass";
                    }

                    signature = $"{importer.animationType}, avatar {importer.avatarSetup} (source: {avatarSource}), rotation {rotation}, position XZ {positionXZ}";
                }

                if (!groups.ContainsKey(signature)) groups[signature] = new List<string>();
                groups[signature].Add(string.Join(", ", file.Value));
            }

            // Finally we print one block per group, so a clip that differs from the rest is easy to spot.
            StringBuilder log = new StringBuilder();
            log.AppendLine($"<color=cyan>[ClipRigReport]</color> '{database.name}': {clipsByFile.Count} model file(s), {groups.Count} distinct rig setup(s).");
            foreach (KeyValuePair<string, List<string>> group in groups)
            {
                log.AppendLine();
                log.AppendLine($"{group.Key}  ->  {group.Value.Count} file(s)");
                foreach (string names in group.Value) log.AppendLine($"    {names}");
            }
            Debug.Log(log.ToString());
        }
    }
}
