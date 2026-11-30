using System;
using System.Collections.Generic;
using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This asset is the motion library. It holds the list of clips we want to learn from, the
    /// sampling settings, and, once the builder has run, one feature vector for every frame it
    /// sampled. At runtime the search looks through those vectors to find the best matching pose.
    ///
    /// Normalizing works in two steps. First we subtract each dimension's mean. Then each group
    /// shares one standard deviation, so the numbers inside a group keep their proportions. After
    /// that we multiply by the group weight, divided by the square root of how many numbers the
    /// group has, so a group doesn't win just because it has more numbers.
    /// </summary>
    [CreateAssetMenu(fileName = "NewMotionDatabase", menuName = "TownsPeople Creator/Motion Matching/Motion Database")]
    public class MotionDatabase : ScriptableObject
    {
        /// <summary>One source clip, plus whether it repeats.</summary>
        [Serializable]
        public class ClipEntry
        {
            [Tooltip("A Humanoid AnimationClip, for example a Mixamo clip imported with Rig set to Humanoid.")]
            public AnimationClip Clip;

            [Tooltip("On for cycles like walk, run and idle, so the predicted path wraps around the clip end. Off for one-shots.")]
            public bool Loop = true;


            [Tooltip("Optional style tags, separated by commas, for example Sneak. A clip with no tags can always be chosen. A tagged clip can only be chosen while one of its tags is active on the character.")]
            public string Tags = "";
        }

        /// <summary>Remembers which clip and which moment a baked pose came from.</summary>
        [Serializable]
        public struct PoseInfo
        {
            public int ClipIndex; // The index into the Clips list.
            public float Time;    // How many seconds into that clip the pose sits.
        }

        /// <summary>
        /// How much each feature group matters during the search. Every group has its own named
        /// slot, so we never have to remember which array position means what. After changing
        /// these we press Recompute Weights, and no re-sampling is needed.
        /// </summary>
        [Serializable]
        public class FeatureWeights
        {
            [Tooltip("How much the positions of the feet matter.")]
            public float FootPosition = 0.5f;

            [Tooltip("How much the speed of the feet matters.")]
            public float FootVelocity = 0.5f;

            [Tooltip("How much the speed of the hips matters.")]
            public float HipsVelocity = 0.5f;

            [Tooltip("How much the predicted future positions matter. Higher makes the character follow the wanted path more eagerly.")]
            public float TrajectoryPosition = 3f;

            [Tooltip("How much the predicted future facing directions matter.")]
            public float TrajectoryDirection = 2f;

            /// <summary>Here we hand out the weight that belongs to a group id from MotionFeatureLayout.</summary>
            public float Get(int group)
            {
                switch (group)
                {
                    case MotionFeatureLayout.GroupFootPosition: return FootPosition;
                    case MotionFeatureLayout.GroupFootVelocity: return FootVelocity;
                    case MotionFeatureLayout.GroupHipsVelocity: return HipsVelocity;
                    case MotionFeatureLayout.GroupTrajectoryPosition: return TrajectoryPosition;
                    case MotionFeatureLayout.GroupTrajectoryDirection: return TrajectoryDirection;
                    default: return 1f; // An unknown group gets a neutral weight.
                }
            }
        }

        [Header("Source")]
        [Tooltip("A Humanoid model with an Animator and a Humanoid Avatar. We only use it in the editor, as a skeleton to pose while sampling.")]
        [SerializeField] private GameObject _sourceModel;

        [Tooltip("The clips we bake into the database.")]
        [SerializeField] private List<ClipEntry> _clips = new List<ClipEntry>();

        [Header("Sampling")]
        [Tooltip("How many poses we bake per second of clip. 30 is plenty, and higher means a bigger database and a slower search.")]
        [SerializeField] private float _sampleRate = 30f;

        [Tooltip("The future moments, in seconds, where we predict the trajectory. This list also decides how many trajectory points there are.")]
        [SerializeField] private float[] _trajectoryTimes = { 0.2f, 0.4f, 0.6f };

        [Header("Feature Weights")]
        [SerializeField] private FeatureWeights _featureWeights = new FeatureWeights();

        // Everything below is baked data. We hide it, because these arrays are huge and would freeze the Inspector.
        [HideInInspector][SerializeField] private float[] _rawFeatures;    // The raw numbers, one pose after another.
        [HideInInspector][SerializeField] private float[] _searchFeatures; // The normalized and weighted copy the search actually uses.
        [HideInInspector][SerializeField] private float[] _mean;           // The mean of every dimension.
        [HideInInspector][SerializeField] private float[] _dimScale;       // The multiplier for every dimension: weight / sqrt(group size) / group std.
        [HideInInspector][SerializeField] private PoseInfo[] _poses;       // Which clip and time each pose came from.
        [HideInInspector][SerializeField] private int _builtDimension;     // How many floats one pose has.
        [HideInInspector][SerializeField] private int _builtPointCount;    // How many trajectory points the data was built with.

        // These are the read-only doors into the data, so other scripts can look but not change.
        public GameObject SourceModel => _sourceModel;
        public IReadOnlyList<ClipEntry> Clips => _clips;
        public float SampleRate => _sampleRate;
        public float[] TrajectoryTimes => _trajectoryTimes;
        public int PoseCount => _poses == null ? 0 : _poses.Length;
        public int Dimension => _builtDimension;
        public int PointCount => _builtPointCount;
        public float[] SearchFeatures => _searchFeatures;
        // The runtime search also needs the raw numbers, because it copies the current pose's body features straight from them.
        public float[] RawFeatures => _rawFeatures;
        public PoseInfo[] Poses => _poses;

        // We call the database built only when it has poses and the search array has exactly the size we expect.
        public bool IsBuilt => PoseCount > 0 && _searchFeatures != null && _searchFeatures.Length == PoseCount * _builtDimension;

        private void OnValidate()
        {
            // A sample rate below 1 makes no sense, so we clamp it up.
            if (_sampleRate < 1f) _sampleRate = 1f;
        }

        /// <summary>
        /// The builder hands us its finished numbers here. We store them, and then immediately
        /// derive the normalized copy the search will use.
        /// </summary>
        public void SetBuiltData(float[] rawFeatures, PoseInfo[] poses, int dimension, int pointCount)
        {
            _rawFeatures = rawFeatures;
            _poses = poses;
            _builtDimension = dimension;
            _builtPointCount = pointCount;
            RecomputeSearchFeatures();
        }

        /// <summary>
        /// Here we rebuild the mean, the standard deviations, the scales and the searchable
        /// array from the raw numbers and the current group weights. Nothing gets re-sampled.
        /// </summary>
        public void RecomputeSearchFeatures()
        {
            int dim = _builtDimension;
            int count = PoseCount;
            // Without any baked data there's nothing to normalize, so we stop here.
            if (dim <= 0 || count <= 0 || _rawFeatures == null) return;

            int groups = MotionFeatureLayout.GroupCount;

            // First we take the mean of every dimension: add up all poses, then divide by how many there are.
            _mean = new float[dim];
            for (int p = 0; p < count; p++)
                for (int d = 0; d < dim; d++)
                    _mean[d] += _rawFeatures[p * dim + d];
            for (int d = 0; d < dim; d++) _mean[d] /= count;

            // Next we count how many dimensions each group has, so we know how to share the spread fairly.
            float[] groupVariance = new float[groups];
            int[] groupDims = new int[groups];
            for (int d = 0; d < dim; d++) groupDims[MotionFeatureLayout.GroupOf(d, _builtPointCount)]++;

            // Then we add up the squared distance from the mean, group by group, which gives us the variance.
            for (int p = 0; p < count; p++)
            {
                for (int d = 0; d < dim; d++)
                {
                    float diff = _rawFeatures[p * dim + d] - _mean[d];
                    groupVariance[MotionFeatureLayout.GroupOf(d, _builtPointCount)] += diff * diff;
                }
            }

            // Now we build one multiplier per dimension: its group weight, divided by sqrt(group size), divided by the group's std.
            _dimScale = new float[dim];
            for (int d = 0; d < dim; d++)
            {
                int g = MotionFeatureLayout.GroupOf(d, _builtPointCount);
                float std = Mathf.Sqrt(groupVariance[g] / Mathf.Max(1, count * groupDims[g]));
                // A group that never changes would give a std of zero, so we floor it to avoid dividing by zero.
                std = Mathf.Max(std, 1e-4f);
                float weight = _featureWeights != null ? _featureWeights.Get(g) : 1f;
                _dimScale[d] = weight / Mathf.Sqrt(Mathf.Max(1, groupDims[g])) / std;
            }

            // Finally we apply it: subtract the mean, multiply by the scale, and store the result as the searchable copy.
            _searchFeatures = new float[count * dim];
            for (int p = 0; p < count; p++)
                for (int d = 0; d < dim; d++)
                    _searchFeatures[p * dim + d] = (_rawFeatures[p * dim + d] - _mean[d]) * _dimScale[d];
        }

        /// <summary>
        /// At runtime we describe what the NPC wants in raw numbers, and here we put that query
        /// into the same normalized space as the database, so the two can be compared fairly.
        /// </summary>
        public void NormalizeQuery(float[] rawQuery, float[] destination)
        {
            for (int d = 0; d < _builtDimension; d++)
                destination[d] = (rawQuery[d] - _mean[d]) * _dimScale[d];
        }
    }
}