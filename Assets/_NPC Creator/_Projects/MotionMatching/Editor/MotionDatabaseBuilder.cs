using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TownsPeople.MotionMatching.EditorTools
{
    /// <summary>
    /// This is the baker, and it lives in an Editor folder. It takes every clip in a
    /// MotionDatabase, poses a Humanoid model through each frame, and turns every frame into one
    /// feature vector following the map in MotionFeatureLayout.
    ///
    /// For each frame we treat the hips, flattened onto the ground, as the character's root, and
    /// we work out which way the character faces from the root transform the clip itself drives, which is how the clip's author defined
    /// facing, so a strafing clip reads as moving sideways even when its pelvis and shoulders turn toward the travel direction. If a clip
    /// leaves the root pointing nowhere useful we fall back to the two upper-leg bones. That works whether
    /// a clip keeps its motion in the hips or in root motion, so both Mixamo "In Place" and
    /// "With Skin" downloads behave.
    /// </summary>
    public static class MotionDatabaseBuilder
    {
        /// <summary>A frozen picture of the body at one moment, in world space.</summary>
        private struct Snapshot
        {
            public Vector3 Hips;
            public Vector3 LeftFoot;
            public Vector3 RightFoot;
            public Vector3 Forward; // Flat and normalized: the way the character faces.
        }

        /// <summary>The model and the bones we need, bundled together so we can pass them around easily.</summary>
        private class SampleContext
        {
            public GameObject Instance;
            public Transform Hips, LeftFoot, RightFoot, LeftUpperLeg, RightUpperLeg;
        }

        /// <summary>Bakes the whole database from scratch, and it's fine to run it again whenever clips change.</summary>
        public static void Build(MotionDatabase db)
        {
            // Before anything else we make sure there's a model and at least one clip, because there's nothing to sample without them.
            if (db.SourceModel == null) { Debug.LogError("<color=red>[MotionDatabaseBuilder]</color> Assign a Source Model first."); return; }
            if (db.Clips.Count == 0) { Debug.LogError("<color=red>[MotionDatabaseBuilder]</color> Add at least one clip first."); return; }

            // We work out how long one vector is and how much time passes between two sampled frames.
            int pointCount = db.TrajectoryTimes.Length;
            int dimension = MotionFeatureLayout.Dimension(pointCount);
            float dt = 1f / db.SampleRate;

            // Now we make a hidden temporary copy of the model, so the scene stays untouched while we pose it.
            GameObject instance = Object.Instantiate(db.SourceModel);
            instance.hideFlags = HideFlags.HideAndDontSave;
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

            try
            {
                // We look up the bones we need, and if the model isn't a proper Humanoid we stop here.
                SampleContext ctx = CreateContext(instance);
                if (ctx == null) return;

                // These two lists collect every baked number and every pose's origin as we go.
                List<float> raw = new List<float>();
                List<MotionDatabase.PoseInfo> poses = new List<MotionDatabase.PoseInfo>();

                // Now we walk through the clips one by one.
                for (int c = 0; c < db.Clips.Count; c++)
                {
                    MotionDatabase.ClipEntry entry = db.Clips[c];
                    // An empty slot gets skipped.
                    if (entry.Clip == null) continue;

                    // We stop one frame before the end: for loops the last frame equals frame zero, and for one-shots it leaves room to look one frame ahead.
                    float length = entry.Clip.length;
                    float lastTime = length - dt;

                    // For looping clips we measure how far one full cycle travels, so later samples can keep moving forward.
                    Vector3 cycleOffset = entry.Loop ? ComputeCycleOffset(ctx, entry.Clip) : Vector3.zero;

                    // Here we start two counters, so we can work out the clip's average ground speed once its frames are done.
                    float speedSum = 0f;
                    int speedFrames = 0;

                    // Now we step through the clip frame by frame.
                    for (float t = 0f; t <= lastTime + 1e-5f; t += dt)
                    {
                        EditorUtility.DisplayProgressBar("Building Motion Database", entry.Clip.name, (float)c / db.Clips.Count);

                        // We sample the body now and one frame later, so we can measure velocities.
                        Snapshot now = SampleLooped(ctx, entry, t, cycleOffset);
                        Snapshot next = SampleLooped(ctx, entry, t + dt, cycleOffset);

                        // The character frame for this moment is the ground-flattened hips plus the way it faces.
                        Vector3 root = new Vector3(now.Hips.x, 0f, now.Hips.z);
                        Quaternion inverseYaw = Quaternion.Inverse(Quaternion.LookRotation(now.Forward, Vector3.up));

                        // A fresh vector gets filled in, section by section.
                        float[] feature = new float[dimension];

                        // First come the foot positions, measured from the root and turned into character space.
                        WriteVector3(feature, MotionFeatureLayout.FootPositionStart, inverseYaw * (now.LeftFoot - root));
                        WriteVector3(feature, MotionFeatureLayout.FootPositionStart + 3, inverseYaw * (now.RightFoot - root));

                        // Then the foot velocities: how far each foot moves in one frame, divided by the frame time.
                        WriteVector3(feature, MotionFeatureLayout.FootVelocityStart, inverseYaw * ((next.LeftFoot - now.LeftFoot) / dt));
                        WriteVector3(feature, MotionFeatureLayout.FootVelocityStart + 3, inverseYaw * ((next.RightFoot - now.RightFoot) / dt));

                        // Then the hips velocity, the same way.
                        WriteVector3(feature, MotionFeatureLayout.HipsVelocityStart, inverseYaw * ((next.Hips - now.Hips) / dt));

                        // While we have the hips movement in hand, we flatten it onto the ground and add its speed to the clip's running total.
                        Vector3 hipsStep = next.Hips - now.Hips;
                        hipsStep.y = 0f;
                        speedSum += hipsStep.magnitude / dt;
                        speedFrames++;

                        // Last comes the trajectory: for each future moment we record where the hips will be and which way they will face.
                        int directionsStart = MotionFeatureLayout.TrajectoryDirectionsStart(pointCount);
                        for (int i = 0; i < pointCount; i++)
                        {
                            // We jump ahead in the clip by this point's time.
                            Snapshot future = SampleLooped(ctx, entry, t + db.TrajectoryTimes[i], cycleOffset);
                            Vector3 localPos = inverseYaw * (future.Hips - root);
                            Vector3 localDir = inverseYaw * future.Forward;

                            // The position goes into the position section, keeping only x and z.
                            int posIndex = MotionFeatureLayout.TrajectoryPositionStart + i * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                            feature[posIndex] = localPos.x;
                            feature[posIndex + 1] = localPos.z;

                            // The facing direction goes into the direction section, again keeping only x and z.
                            int dirIndex = directionsStart + i * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                            feature[dirIndex] = localDir.x;
                            feature[dirIndex + 1] = localDir.z;
                        }

                        // The finished vector joins the pile, and we note which clip and time it came from.
                        raw.AddRange(feature);
                        poses.Add(new MotionDatabase.PoseInfo { ClipIndex = c, Time = t });
                    }

                    // Now that this clip's frames are done, we divide the total by the frame count to get its average ground speed.
                    float averageSpeed = speedFrames > 0 ? speedSum / speedFrames : 0f;
                    // For loops we also print how far one full cycle travels and how far the first frame sits from the last, so a loop that measured no travel stands out.
                    string cycleText = entry.Loop ? $", one cycle travels {cycleOffset.magnitude:F2} m over {length:F2} s" : "";
                    Debug.Log($"<color=cyan>[MotionDatabaseBuilder]</color> '{entry.Clip.name}': {speedFrames} poses, average ground speed {averageSpeed:F2} m/s{cycleText}.");

                    // A clip that barely moves is fine for an idle, but for a walk or run it means the travel wasn't captured, so we warn.
                    if (averageSpeed < 0.05f && length > 0.5f)
                    {
                        Debug.LogWarning($"<color=yellow>[MotionDatabaseBuilder]</color> '{entry.Clip.name}' looks stationary. That's right for an idle, but for a walk or run it means the clip is In Place or its root motion wasn't picked up.");
                    }
                }

                // If nothing got sampled, there's nothing to save, so we report it and stop.
                if (poses.Count == 0) { Debug.LogError("<color=red>[MotionDatabaseBuilder]</color> No poses were sampled. Check your clips."); return; }

                // Now we hand everything to the database and save it to disk.
                db.SetBuiltData(raw.ToArray(), poses.ToArray(), dimension, pointCount);
                EditorUtility.SetDirty(db);
                AssetDatabase.SaveAssets();

                Debug.Log($"<color=lime>[MotionDatabaseBuilder]</color> Built '{db.name}': {poses.Count} poses, {dimension} floats each, {pointCount} trajectory points.");
            }
            finally
            {
                // Whatever happened, we clear the progress bar and destroy the temporary model.
                EditorUtility.ClearProgressBar();
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>
        /// We look for the Humanoid bones the sampler needs. If the model isn't a usable Humanoid,
        /// we log why and return null.
        /// </summary>
        private static SampleContext CreateContext(GameObject instance)
        {
            // First we find the Animator and check that its Avatar is Humanoid.
            Animator animator = instance.GetComponentInChildren<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            {
                Debug.LogError("<color=red>[MotionDatabaseBuilder]</color> Source Model needs an Animator with a HUMANOID Avatar (set Rig > Animation Type = Humanoid on the model).");
                return null;
            }

            // Then we ask the Avatar for the five bones we care about.
            SampleContext ctx = new SampleContext
            {
                Instance = animator.gameObject,
                Hips = animator.GetBoneTransform(HumanBodyBones.Hips),
                LeftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot),
                RightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot),
                LeftUpperLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
                RightUpperLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg)
            };

            // If any of them is missing, we can't measure the pose, so we stop.
            if (ctx.Hips == null || ctx.LeftFoot == null || ctx.RightFoot == null || ctx.LeftUpperLeg == null || ctx.RightUpperLeg == null)
            {
                Debug.LogError("<color=red>[MotionDatabaseBuilder]</color> The Humanoid Avatar is missing hips/feet/upper-leg bones.");
                return null;
            }
            return ctx;
        }

        /// <summary>We pose the model at this moment of the clip, and then read the body back as a snapshot.</summary>
        private static Snapshot SampleRaw(SampleContext ctx, AnimationClip clip, float time)
        {
            // Unity does the posing for us here.
            clip.SampleAnimation(ctx.Instance, time);

            // First we ask the root transform which way it points, flattened onto the ground, because that is the facing the clip was authored with.
            Vector3 forward = ctx.Instance.transform.forward;
            forward.y = 0f;

            // If the root points straight up or down, we fall back to the line between the upper legs: the right side runs from the left leg to the right one.
            if (forward.sqrMagnitude < 1e-4f)
            {
                Vector3 right = ctx.RightUpperLeg.position - ctx.LeftUpperLeg.position;
                right.y = 0f;
                // Crossing right with up gives forward in Unity's left-handed system, and we fall back to world forward if the legs overlap.
                forward = Vector3.Cross(right, Vector3.up);
            }
            forward = forward.sqrMagnitude < 1e-6f ? Vector3.forward : forward.normalized;

            // Then we pack the positions we need into the snapshot.
            return new Snapshot
            {
                Hips = ctx.Hips.position,
                LeftFoot = ctx.LeftFoot.position,
                RightFoot = ctx.RightFoot.position,
                Forward = forward
            };
        }

        /// <summary>
        /// This samples at any time we like. A looping clip wraps around and adds the distance of
        /// each completed cycle, so the path keeps going forward instead of snapping back. A
        /// one-shot clip just clamps at its two ends.
        /// </summary>
        private static Snapshot SampleLooped(SampleContext ctx, MotionDatabase.ClipEntry entry, float time, Vector3 cycleOffset)
        {
            float length = entry.Clip.length;
            // One-shots are the easy case: we clamp the time into the clip and sample directly.
            if (!entry.Loop) return SampleRaw(ctx, entry.Clip, Mathf.Clamp(time, 0f, length));

            // For loops we count how many full cycles have passed, and keep the leftover time inside the clip.
            int cycles = Mathf.FloorToInt(time / length);
            float local = time - cycles * length;
            Snapshot snap = SampleRaw(ctx, entry.Clip, local);

            // Then we push the body forward by one cycle's travel for every completed cycle.
            Vector3 shift = cycleOffset * cycles;
            snap.Hips += shift;
            snap.LeftFoot += shift;
            snap.RightFoot += shift;
            return snap;
        }

        /// <summary>We measure how far the hips travel over one full cycle of the clip, along the ground only.</summary>
        private static Vector3 ComputeCycleOffset(SampleContext ctx, AnimationClip clip)
        {
            // We take the hips at the very start and at the very end, and subtract. Sampling a looping clip exactly at its end wraps straight
            // back to its start, which would measure no travel at all, so we sample a hair before the end and then add the small step we left out.
            const float hair = 0.001f;
            Vector3 start = SampleRaw(ctx, clip, 0f).Hips;
            Vector3 end = SampleRaw(ctx, clip, clip.length - hair).Hips;
            Vector3 beforeEnd = SampleRaw(ctx, clip, clip.length - 2f * hair).Hips;
            end += end - beforeEnd;
            Vector3 offset = end - start;
            // The up and down bob must not pile up from cycle to cycle, so we zero it.
            offset.y = 0f;
            return offset;
        }

        /// <summary>We write a Vector3 into three consecutive slots of the array.</summary>
        private static void WriteVector3(float[] array, int index, Vector3 value)
        {
            array[index] = value.x;
            array[index + 1] = value.y;
            array[index + 2] = value.z;
        }
    }
}