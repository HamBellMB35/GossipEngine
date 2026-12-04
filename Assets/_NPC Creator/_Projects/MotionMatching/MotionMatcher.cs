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
        private bool[] _clipAllowed;         // Whether each clip is allowed right now, by the active tags.
        private float _oneShotTailSeconds;   // How much of the end of every one-shot clip is kept out of the search.
        private readonly bool[] _clipLoops;  // Whether each clip loops, so it can hold a state like standing or walking.
        private readonly bool[] _clipIsIdle; // Whether each clip is a looping clip where the character just stands.
        private int _preferredIdleClip = -1; // The one idle clip allowed to play, or -1 when any idle may be picked.

        /// <summary>The database this matcher searches.</summary>
        public MotionDatabase Database => _database;

        /// <summary>
        /// While this is on, only poses from looping clips can be chosen. A one-shot clip can't hold a state,
        /// so when the character is leaving one (it's running out, or no longer allowed) the next stop has to be a loop.
        /// </summary>
        public bool LoopingOnly { get; set; }

        /// <summary>
        /// While this is on, poses from idle clips can't be chosen. The player turns it on when the character stands still but wants to move,
        /// so the search has to pick a moving clip, instead of deciding that a slow step is not worth leaving the idle for.
        /// </summary>
        public bool ExcludeIdle { get; set; }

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

            // We also note which clips loop, because the search sometimes has to land on a loop and nothing else.
            _clipLoops = new bool[clipCount];
            for (int i = 0; i < clipCount; i++) _clipLoops[i] = database.Clips[i].Loop;

            // A looping clip where the hips hardly move along the ground is an idle, and we spot those by averaging the hips speed over each clip's poses.
            _clipIsIdle = new bool[clipCount];
            float[] rawFeatures = database.RawFeatures;
            for (int i = 0; i < clipCount; i++)
            {
                if (!_clipLoops[i] || _clipFirstPose[i] < 0) continue;
                float speedSum = 0f;
                for (int p = _clipFirstPose[i]; p < _clipFirstPose[i] + _clipPoseCount[i]; p++)
                {
                    int hips = p * _dimension + MotionFeatureLayout.HipsVelocityStart;
                    speedSum += Mathf.Sqrt(rawFeatures[hips] * rawFeatures[hips] + rawFeatures[hips + 2] * rawFeatures[hips + 2]);
                }
                _clipIsIdle[i] = speedSum / _clipPoseCount[i] < 0.2f;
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

            // We keep the answer, because the tail setting below needs it again later.
            _clipAllowed = clipAllowed;
            RefreshPoseAllowed();
        }

        /// <summary>
        /// We keep the last stretch of every one-shot clip out of the search. Landing there would mean
        /// the clip runs out almost at once, and the search would hop from one clip's tail to the next
        /// again and again, which shows up as jitter while standing still.
        /// </summary>
        public void SetOneShotTail(float seconds)
        {
            _oneShotTailSeconds = Mathf.Max(0f, seconds);
            RefreshPoseAllowed();
        }

        /// <summary>Whether this clip is a looping clip where the character just stands, which is what counts as an idle.</summary>
        public bool IsIdleClip(int clipIndex)
        {
            return clipIndex >= 0 && clipIndex < _clipIsIdle.Length && _clipIsIdle[clipIndex];
        }

        /// <summary>The idle clip the character was told to stand in, or -1 when any idle may be picked.</summary>
        public int PreferredIdleClip => _preferredIdleClip;

        /// <summary>
        /// We pick a pose that stands for "just standing here": the first pose of the chosen idle, or else of the first idle in the
        /// list. The very first search borrows its body features from this pose, so the character never begins inside a turn clip.
        /// </summary>
        public int StandingPose()
        {
            int clip = _preferredIdleClip;
            if (clip < 0)
            {
                for (int i = 0; i < _clipIsIdle.Length; i++)
                    if (_clipIsIdle[i] && _clipAllowed[i]) { clip = i; break; }
            }
            return clip >= 0 ? _clipFirstPose[clip] : 0;
        }

        /// <summary>Whether a clip carries the given tag, ignoring upper and lower case.</summary>
        public bool ClipHasTag(int clipIndex, string tag)
        {
            if (clipIndex < 0 || clipIndex >= _clipTags.Length || _clipTags[clipIndex] == null) return false;
            foreach (string own in _clipTags[clipIndex])
                if (string.Equals(own, tag, System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// We choose the one idle the character is allowed to stand in. Every other idle is left out of the search,
        /// so whenever the character comes to rest it settles into this one. Passing -1 lets any idle be picked again.
        /// </summary>
        public void SetPreferredIdle(int clipIndex)
        {
            _preferredIdleClip = clipIndex;
            RefreshPoseAllowed();
        }

        // Every pose is allowed when its clip is allowed, unless it sits in the tail of a one-shot clip or belongs to an idle we aren't using.
        private void RefreshPoseAllowed()
        {
            MotionDatabase.PoseInfo[] poses = _database.Poses;
            for (int p = 0; p < poses.Length; p++)
            {
                int clip = poses[p].ClipIndex;
                bool allowed = _clipAllowed[clip];
                if (allowed && _preferredIdleClip >= 0 && _clipIsIdle[clip] && clip != _preferredIdleClip) allowed = false;
                if (allowed && !_database.Clips[clip].Loop)
                {
                    float clipSeconds = _clipPoseCount[clip] / _database.SampleRate;
                    if (poses[p].Time > clipSeconds - _oneShotTailSeconds) allowed = false;
                }
                _poseAllowed[p] = allowed;
            }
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

        /// <summary>Whether the search may currently choose this pose, which is false for a clip hidden by the tags or a one-shot clip's tail.</summary>
        public bool IsPoseAllowed(int poseIndex)
        {
            return poseIndex >= 0 && poseIndex < _poseAllowed.Length && _poseAllowed[poseIndex];
        }

        /// <summary>
        /// We measure how far one pose is from the query we built last, with the very same sum
        /// the search uses. The player compares this with the best cost, to see whether jumping
        /// would actually gain anything.
        /// </summary>
        public float CostOf(int poseIndex)
        {
            float[] search = _database.SearchFeatures;
            int offset = poseIndex * _dimension;
            float cost = 0f;
            for (int d = 0; d < _dimension; d++)
            {
                float diff = search[offset + d] - _normalizedQuery[d];
                cost += diff * diff;
            }
            return cost;
        }

        /// <summary>
        /// We scan every pose and keep the one with the smallest squared distance to the query.
        /// The pose we're already playing gets its cost multiplied by continuityFactor (below 1),
        /// which gives a gentle preference for carrying on instead of jumping around.
        /// </summary>
        public int FindBest(int currentPoseIndex, float continuityFactor, out float bestCost)
        {
            float[] search = _database.SearchFeatures;
            MotionDatabase.PoseInfo[] poses = _database.Poses;
            int poseCount = _database.PoseCount;
            int bestIndex = -1;
            bestCost = float.MaxValue;

            for (int p = 0; p < poseCount; p++)
            {
                // Poses from clips whose style isn't active right now are skipped completely.
                if (!_poseAllowed[p]) continue;

                // When we have to land on a loop, poses from one-shot clips are skipped as well.
                if (LoopingOnly && !_clipLoops[poses[p].ClipIndex]) continue;

                // And when the character has to get moving, the standing-still idles are skipped too.
                if (ExcludeIdle && _clipIsIdle[poses[p].ClipIndex]) continue;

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