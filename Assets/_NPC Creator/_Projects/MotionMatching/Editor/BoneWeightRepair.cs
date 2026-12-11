using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// Some character meshes are skinned differently on the left and the right. On this character the right boot hangs on the foot bone,
    /// while part of the left boot hangs on a twist bone higher up the shin. A twist bone only follows the shin, so when the ankle bends,
    /// that part of the left boot stays behind and the foot looks broken. This window reports where the two sides differ, and it can move
    /// the weights of one bone onto another, on a copy of the mesh, so the original model file stays untouched.
    /// </summary>
    public class BoneWeightRepairWindow : EditorWindow
    {
        private const string MenuPath = "Tools/Motion Matching/Repair Skin Weights";
        private const string OutputFolder = "Assets/_NPC Creator/_Projects/MotionMatching/RepairedMeshes";

        [SerializeField] private string _fromBone = "calf_twist_01_l";
        [SerializeField] private string _toBone = "foot_l";
        [SerializeField] private string _meshNameContains = "shoes";

        [MenuItem(MenuPath)]
        private static void Open()
        {
            GetWindow<BoneWeightRepairWindow>("Repair Skin Weights").minSize = new Vector2(420f, 230f);
        }

        private void OnGUI()
        {
            // First we explain what the window does, and show which prefab is selected.
            EditorGUILayout.HelpBox("Select the character prefab in the Project window (for example SK_NYX_03 Variant). Report lists the bones whose left and right weights differ. Repair moves the weights of one bone onto another in the meshes whose name contains the text below.", MessageType.Info);
            GameObject root = Selection.activeObject as GameObject;
            EditorGUILayout.LabelField("Selected prefab", root != null ? root.name : "(nothing selected)");

            // Then come the three settings, already filled in for the left boot.
            _fromBone = EditorGUILayout.TextField("Take weights from bone", _fromBone);
            _toBone = EditorGUILayout.TextField("Give them to bone", _toBone);
            _meshNameContains = EditorGUILayout.TextField("Only meshes named", _meshNameContains);

            EditorGUILayout.Space();
            if (GUILayout.Button("Report Left / Right Differences")) Report();
            if (GUILayout.Button("Repair")) Repair();
        }

        // We only accept a real prefab asset, because a model file's meshes can't be changed and a scene copy would lose the change.
        private static GameObject GetSelectedPrefab()
        {
            GameObject root = Selection.activeObject as GameObject;
            if (root == null || !EditorUtility.IsPersistent(root) || PrefabUtility.GetPrefabAssetType(root) == PrefabAssetType.NotAPrefab || PrefabUtility.GetPrefabAssetType(root) == PrefabAssetType.Model)
            {
                EditorUtility.DisplayDialog("Repair Skin Weights", "Select the character PREFAB in the Project window (not the model file, and not the copy in the scene).", "OK");
                return null;
            }
            return root;
        }

        // For every skinned mesh we add up the weight each bone carries, then list the left and right pairs that don't match.
        private void Report()
        {
            GameObject root = GetSelectedPrefab();
            if (root == null) return;

            StringBuilder log = new StringBuilder();
            foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null) continue;
                Dictionary<string, float> sums = SumWeights(renderer);

                StringBuilder lines = new StringBuilder();
                foreach (KeyValuePair<string, float> entry in sums)
                {
                    if (!entry.Key.EndsWith("_l")) continue;
                    string partner = entry.Key.Substring(0, entry.Key.Length - 2) + "_r";
                    sums.TryGetValue(partner, out float other);
                    float bigger = Mathf.Max(entry.Value, other);
                    if (Mathf.Abs(entry.Value - other) > Mathf.Max(1f, bigger * 0.05f))
                        lines.AppendLine($"    {entry.Key} {entry.Value:F1}   vs   {partner} {other:F1}");
                }
                // Bones that only exist on the right side count too.
                foreach (KeyValuePair<string, float> entry in sums)
                {
                    if (!entry.Key.EndsWith("_r")) continue;
                    string partner = entry.Key.Substring(0, entry.Key.Length - 2) + "_l";
                    if (!sums.ContainsKey(partner) && entry.Value > 1f) lines.AppendLine($"    {partner} 0.0   vs   {entry.Key} {entry.Value:F1}");
                }
                if (lines.Length > 0) log.AppendLine($"{renderer.name} (mesh {renderer.sharedMesh.name}):\n{lines}");
            }
            Debug.Log("<color=cyan>[BoneWeightRepair]</color> Bones whose left and right weights differ (read only):\n" + (log.Length > 0 ? log.ToString() : "none found"));
        }

        // Now the repair itself: we copy each matching mesh, move the weights on the copy, save it, and point the prefab at it.
        private void Repair()
        {
            GameObject selected = GetSelectedPrefab();
            if (selected == null) return;
            string prefabPath = AssetDatabase.GetAssetPath(selected);
            EnsureFolder(OutputFolder);

            GameObject contents = PrefabUtility.LoadPrefabContents(prefabPath);
            int meshesFixed = 0, verticesMoved = 0;
            try
            {
                foreach (SkinnedMeshRenderer renderer in contents.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (renderer.sharedMesh == null) continue;
                    if (!renderer.name.ToLowerInvariant().Contains(_meshNameContains.ToLowerInvariant())
                        && !renderer.sharedMesh.name.ToLowerInvariant().Contains(_meshNameContains.ToLowerInvariant())) continue;

                    // We find where the two bones sit in this renderer's bone list, and skip the mesh if either one is missing.
                    int from = IndexOfBone(renderer, _fromBone), to = IndexOfBone(renderer, _toBone);
                    if (from < 0 || to < 0) { Debug.Log($"<color=yellow>[BoneWeightRepair]</color> Skipped {renderer.name}: it doesn't use both '{_fromBone}' and '{_toBone}'."); continue; }

                    // Then the copy gets its weights moved.
                    Mesh copy = Instantiate(renderer.sharedMesh);
                    copy.name = renderer.sharedMesh.name.Replace("_RepairedWeights", "") + "_RepairedWeights";
                    BoneWeight[] weights = copy.boneWeights;
                    int moved = MoveWeight(weights, from, to);
                    if (moved == 0) { DestroyImmediate(copy); Debug.Log($"<color=cyan>[BoneWeightRepair]</color> {renderer.name}: nothing weighted to '{_fromBone}', so nothing to move."); continue; }
                    copy.boneWeights = weights;

                    // The copy is saved as an asset, and the prefab's renderer now uses it.
                    string path = AssetDatabase.GenerateUniqueAssetPath($"{OutputFolder}/{copy.name}.asset");
                    AssetDatabase.CreateAsset(copy, path);
                    renderer.sharedMesh = copy;
                    meshesFixed++; verticesMoved += moved;
                    Debug.Log($"<color=cyan>[BoneWeightRepair]</color> {renderer.name}: moved the weights of {moved} vertices from '{_fromBone}' to '{_toBone}'. Saved {path}");
                }
                if (meshesFixed > 0) PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }

            AssetDatabase.SaveAssets();
            Debug.Log($"<color=lime>[BoneWeightRepair]</color> Repaired {meshesFixed} mesh(es), {verticesMoved} vertices in total. Prefab: {prefabPath}");
        }

        // Every vertex holds up to four bone slots. Wherever a slot points at the old bone, it now points at the new one, and if the vertex
        // already uses the new bone, the two weights are added together.
        private static int MoveWeight(BoneWeight[] weights, int from, int to)
        {
            int changed = 0;
            for (int v = 0; v < weights.Length; v++)
            {
                BoneWeight w = weights[v];
                int[] index = { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                float[] weight = { w.weight0, w.weight1, w.weight2, w.weight3 };
                bool touched = false;

                for (int slot = 0; slot < 4; slot++)
                {
                    if (weight[slot] <= 0f || index[slot] != from) continue;
                    int home = -1;
                    for (int other = 0; other < 4; other++)
                        if (other != slot && weight[other] > 0f && index[other] == to) { home = other; break; }

                    if (home >= 0) { weight[home] += weight[slot]; weight[slot] = 0f; index[slot] = 0; }
                    else index[slot] = to;
                    touched = true;
                }
                if (!touched) continue;

                w.boneIndex0 = index[0]; w.boneIndex1 = index[1]; w.boneIndex2 = index[2]; w.boneIndex3 = index[3];
                w.weight0 = weight[0]; w.weight1 = weight[1]; w.weight2 = weight[2]; w.weight3 = weight[3];
                weights[v] = w;
                changed++;
            }
            return changed;
        }

        // We add up the weight each bone carries across all the vertices of a mesh.
        private static Dictionary<string, float> SumWeights(SkinnedMeshRenderer renderer)
        {
            Dictionary<string, float> sums = new Dictionary<string, float>();
            Transform[] bones = renderer.bones;
            foreach (BoneWeight w in renderer.sharedMesh.boneWeights)
            {
                Add(sums, bones, w.boneIndex0, w.weight0); Add(sums, bones, w.boneIndex1, w.weight1);
                Add(sums, bones, w.boneIndex2, w.weight2); Add(sums, bones, w.boneIndex3, w.weight3);
            }
            return sums;
        }

        private static void Add(Dictionary<string, float> sums, Transform[] bones, int index, float weight)
        {
            if (weight <= 0f || index < 0 || index >= bones.Length || bones[index] == null) return;
            string name = bones[index].name;
            sums[name] = (sums.TryGetValue(name, out float total) ? total : 0f) + weight;
        }

        private static int IndexOfBone(SkinnedMeshRenderer renderer, string boneName)
        {
            Transform[] bones = renderer.bones;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name == boneName) return i;
            return -1;
        }

        // The output folder is created one level at a time, because Unity can't create a nested path in one go.
        private static void EnsureFolder(string path)
        {
            string[] parts = path.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }
    }
}
