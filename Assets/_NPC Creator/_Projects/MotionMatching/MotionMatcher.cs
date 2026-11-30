using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This is the search. It knows which poses belong to which clip, it can follow a playing
    /// clip forward in time, it can build a query out of "what the body looks like now" plus
    /// "where we want to go", and it scans every pose in the database to find the closest one.
    /// For now the scan is brute force, which is perfectly fine for a few thousand poses.
    /// </summary>
    public class MotionMatcher
    {
        private readonly MotionDatabase _database;
        private readonly int _dimension;
        private readonly int[] _clipFirstPose; // The index of each clip's first pose, or -1 if the clip has none.
        private readonly int[] _clipPoseCount; // How many poses each clip has.
        private readonly float[] _rawQuery;
        private readonly float[] _normalizedQuery;
        private readonly string[][] _clipTags; // The parsed tags of each clip, or null when the clip has none.
        private readonly bool[] _poseAllowed;  // Whether each pose may currently be chosen, depending on the active tags.

        /// <summary>The database this matcher searches.</summary>
        public MotionDatabase Database => _database;

        public MotionMatcher(MotionDatabase database)
        {
            _database = database;
            _dimension = database.Dimension;

            // We prepare the lookup tables, with every clip marked as "no poses yet".
            int clipCount = database.Clips.Count;
            _clipFirstPose = new int[clipCount];
            _clipPoseCount = new int[clipCount];
            for (int i = 0; i < clipCount; i++) _clipFirstPose[i] = -1;

            // Now we walk through every pose once, noting where each clip starts and how long it runs.
            MotionDatabase.PoseInfo[] poses = database.Poses;
            for (int p = 0; p < poses.Length; p++)
            {
                int clip = poses[p].ClipIndex;
                if (_clipFirstPose[clip] < 0) _clipFirstPose[clip] = p;
                _clipPoseCount[clip]++;
            }

            // Now we read each clip's tags once: an empty tag box means the clip is always allowed, otherwise we keep the trimmed tag names.
            _clipTags = new string[clipCount][];
            for (int i = 0; i < clipCount; i++)
            {
                string rawTags = database.Clips[i].Tags;
                if (string.IsNullOrWhiteSpace(rawTags)) continue;
                string[] parts = rawTags.Split(',');
                for (int j = 0; j < parts.Length; j++) parts[j] = parts[j].Trim();
                _clipTags[i] = parts;
            }

            // At the start no tag is active, so only the untagged clips are allowed.
            _poseAllowed = new bool[database.PoseCount];
            SetActiveTags(null);

            // The two query buffers are made once and reused, so searching never creates garbage.
            _rawQuery = new float[_dimension];
            _normalizedQuery = new float[_dimension];
        }

        /// <summary>
        /// We decide which tags are active right now. A clip with no tags is always allowed, and
        /// a tagged clip is allowed only when at least one of its tags is in this list (upper or
        /// lower case doesn't matter). Passing null means no tag is active.
        /// </summary>
        public void SetActiveTags(string[] activeTags)
        {
            // First we work out, clip by clip, whether it's allowed.
            bool[] clipAllowed = new bool[_clipTags.Length];
            for (int c = 0; c < _clipTags.Length; c++)
            {
                string[] tags = _clipTags[c];

                // No tags means the clip is shared by everyone.
                if (tags == null) { clipAllowed[c] = true; continue; }

                // Otherwise one matching active tag is enough.
                if (activeTags == null) continue;
                for (int t = 0; t < tags.Length && !clipAllowed[c]; t++)
                {
                    for (int a = 0; a < activeTags.Length; a++)
                    {
                        if (string.Equals(tags[t], activeTags[a], System.StringComparison.OrdinalIgnoreCase))
                        {
                            clipAllowed[c] = true;
                            break;
                        }
                    }
                }
            }

            // Then every pose simply copies the answer of the clip it belongs to.
            MotionDatabase.PoseInfo[] poses = _database.Poses;
            for (int p = 0; p < poses.Length; p++) _poseAllowed[p] = clipAllowed[poses[p].ClipIndex];
        }

        /// <summary>We turn "this clip at this time" into the index of the matching baked pose, or -1 if the clip has none.</summary>
        public int PoseIndexAt(int clipIndex, float time)
        {
            if (clipIndex < 0 || clipIndex >= _clipFirstPose.Length || _clipFirstPose[clipIndex] < 0) return -1;
            // Poses sit one sample apart, so the time times the sample rate gives the offset inside the clip.
            int offset = Mathf.Clamp(Mathf.RoundToInt(time * _database.SampleRate), 0, _clipPoseCount[clipIndex] - 1);
            return _clipFirstPose[clipIndex] + offset;
        }

        /// <summary>
        /// We move the playing clip's clock forward. A looping clip wraps back to its start, and
        /// a one-shot clip stops at its last pose and returns false, which tells the caller it has
        /// ended and a new pose must be chosen.
        /// </summary>
        public bool AdvanceClock(int clipIndex, ref float time, float deltaTime)
        {
            time += deltaTime;
            float clipSeconds = _clipPoseCount[clipIndex] / _database.SampleRate;

            // Still inside the clip, so nothing special happens.
            if (time < clipSeconds) return true;

            // A loop just wraps around.
            if (_database.Clips[clipIndex].Loop)
            {
                time -= clipSeconds;
                return true;
            }

            // A one-shot has run out, so we park at its end and report it.
            time = clipSeconds - 1f / _database.SampleRate;
            return false;
        }

        /// <summary>
        /// We build the query: the first part copies the body features (feet and hips) of the pose
        /// we're playing right now, which keeps the search honest about where the body is, and the
        /// trajectory part comes from where we want to go. Then we normalize it like the database.
        /// </summary>
        public void BuildQuery(int currentPoseIndex, float[] desiredTrajectoryRaw)
        {
            float[] raw = _database.RawFeatures;
            int offset = currentPoseIndex * _dimension;

            // Body features come from the current pose.
            for (int d = 0; d < MotionFeatureLayout.TrajectoryPositionStart; d++)
                _rawQuery[d] = raw[offset + d];

            // Trajectory features come from the prediction.
            for (int d = MotionFeatureLayout.TrajectoryPositionStart; d < _dimension; d++)
                _rawQuery[d] = desiredTrajectoryRaw[d];

            // Finally we put the whole thing into the database's normalized space.
            _database.NormalizeQuery(_rawQuery, _normalizedQuery);
        }

        /// <summary>
        /// We scan every pose and keep the one with the smallest squared distance to the query.
        /// The pose we're already playing gets its cost multiplied by continuityFactor (below 1),
        /// which gives a gentle preference for carrying on instead of jumping around.
        /// </summary>
        public int FindBest(int currentPoseIndex, float continuityFactor, out float bestCost)
        {
            float[] search = _database.SearchFeatures;
            int poseCount = _database.PoseCount;
            int bestIndex = -1;
            bestCost = float.MaxValue;

            for (int p = 0; p < poseCount; p++)
            {
                // Poses from clips whose style isn't active right now are skipped completely.
                if (!_poseAllowed[p]) continue;

                // The current pose is allowed a bit more slack, so we shrink the best cost it has to beat the others by.
                float limit = (p == currentPoseIndex) ? bestCost / Mathf.Max(0.01f, continuityFactor) : bestCost;
                int offset = p * _dimension;
                float cost = 0f;

                // We add up squared differences, and give up early once this pose is already worse than the best so far.
                for (int d = 0; d < _dimension; d++)
                {
                    float diff = search[offset + d] - _normalizedQuery[d];
                    cost += diff * diff;
                    if (cost >= limit) break;
                }
                if (cost >= limit) continue;

                // The current pose's cost is scaled down here, so it can win by a small margin.
                if (p == currentPoseIndex) cost *= continuityFactor;

                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestIndex = p;
                }
            }
            return bestIndex;
        }
    }
}