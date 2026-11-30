using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This is the map of what goes inside one feature vector. The builder follows this map when
    /// it bakes clips into poses, and the runtime follows the same map when it describes what the
    /// NPC wants right now. Because both read this one class, they can never disagree.
    ///
    /// Everything here lives in character space: we take a position or velocity, measure it from
    /// the character's root, and turn it by the character's yaw only. That way a pose looks the
    /// same wherever the character stands in the world.
    ///
    /// The vector is laid out in this order:
    ///   [0..5]    Foot positions       (left xyz, then right xyz)
    ///   [6..11]   Foot velocities      (left xyz, then right xyz)
    ///   [12..14]  Hips velocity        (xyz)
    ///   [15..]    Trajectory positions (x and z for each future point)
    ///   [..]      Trajectory directions (x and z for each future point)
    /// </summary>
    public static class MotionFeatureLayout
    {
        // Here we number the five feature groups. Each group gets its own normalization and weight later on.
        public const int GroupFootPosition = 0;
        public const int GroupFootVelocity = 1;
        public const int GroupHipsVelocity = 2;
        public const int GroupTrajectoryPosition = 3;
        public const int GroupTrajectoryDirection = 4;
        public const int GroupCount = 5;

        // These are the sections whose size never changes: two feet times xyz is six floats, hips velocity is three.
        public const int FootPositionCount = 6;
        public const int FootVelocityCount = 6;
        public const int HipsVelocityCount = 3;

        // Each trajectory point only needs x and z, because we only care about the ground plane here.
        public const int FloatsPerTrajectoryPoint = 2;

        // Now we stack the fixed sections one after another, so each start index is the previous start plus the previous size.
        public const int FootPositionStart = 0;
        public const int FootVelocityStart = FootPositionStart + FootPositionCount;
        public const int HipsVelocityStart = FootVelocityStart + FootVelocityCount;
        public const int TrajectoryPositionStart = HipsVelocityStart + HipsVelocityCount;

        /// <summary>
        /// Here we find where the trajectory directions begin: right after all the trajectory
        /// positions, so we skip pointCount points of two floats each.
        /// </summary>
        public static int TrajectoryDirectionsStart(int pointCount)
        {
            return TrajectoryPositionStart + pointCount * FloatsPerTrajectoryPoint;
        }

        /// <summary>
        /// We add up every section to get the total length of one vector: the directions start
        /// somewhere, and then pointCount more points of two floats follow.
        /// </summary>
        public static int Dimension(int pointCount)
        {
            return TrajectoryDirectionsStart(pointCount) + pointCount * FloatsPerTrajectoryPoint;
        }

        /// <summary>
        /// Now we take an index inside the vector and work out which group it belongs to, by
        /// checking which section's range it falls inside.
        /// </summary>
        public static int GroupOf(int dimensionIndex, int pointCount)
        {
            // Anything before the foot velocities is a foot position.
            if (dimensionIndex < FootVelocityStart) return GroupFootPosition;
            // Anything before the hips velocity is a foot velocity.
            if (dimensionIndex < HipsVelocityStart) return GroupFootVelocity;
            // Anything before the trajectory positions is the hips velocity.
            if (dimensionIndex < TrajectoryPositionStart) return GroupHipsVelocity;
            // Anything before the directions is a trajectory position.
            if (dimensionIndex < TrajectoryDirectionsStart(pointCount)) return GroupTrajectoryPosition;
            // Whatever is left over is a trajectory direction.
            return GroupTrajectoryDirection;
        }

        /// <summary>
        /// Here we take a world-space vector and turn it into character space. We keep only the
        /// yaw of the root, because pitch and roll don't matter for walking, and then we rotate
        /// the vector backwards by that yaw.
        /// </summary>
        public static Vector3 ToCharacterSpace(Vector3 worldVector, Quaternion rootRotation)
        {
            // We throw away pitch and roll and keep only the turn around the vertical axis.
            Quaternion yawOnly = Quaternion.Euler(0f, rootRotation.eulerAngles.y, 0f);
            // Then we undo that turn, so the vector ends up relative to where the character faces.
            return Quaternion.Inverse(yawOnly) * worldVector;
        }
    }
}