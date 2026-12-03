using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This works out where the character is about to go. We give it the current heading and
    /// speed plus the heading and speed we want, and it simulates a short stretch of the future:
    /// the heading turns gradually toward the wanted one, the speed eases toward the wanted one,
    /// and at every trajectory time we note where the character ends up and which way it faces.
    /// The notes go straight into the trajectory part of a feature vector, in character space.
    /// </summary>
    public static class MotionTrajectoryPredictor
    {
        // We simulate in tiny steps of 0.02 seconds, which is smooth enough for a path this short.
        private const float StepSeconds = 0.02f;

        /// <summary>
        /// Here we fill the trajectory section of 'destination' (a full-length feature vector).
        /// Only the trajectory numbers get written, and the body features stay as they were.
        /// </summary>
        public static void Predict(
            Vector3 currentForward, float currentSpeed,
            Vector3 desiredDirection, float desiredSpeed,
            float acceleration, float turnTime,
            float[] trajectoryTimes, float[] destination)
        {
            int pointCount = trajectoryTimes.Length;
            if (pointCount == 0) return;

            // First we flatten both headings onto the ground, because only left, right, forward and back matter here.
            currentForward.y = 0f;
            desiredDirection.y = 0f;
            currentForward = currentForward.sqrMagnitude < 1e-6f ? Vector3.forward : currentForward.normalized;

            // If nobody asked for a direction, we keep facing the way we face now, and the wanted speed is zero.
            if (desiredDirection.sqrMagnitude < 1e-6f)
            {
                desiredDirection = currentForward;
                desiredSpeed = 0f;
            }
            else
            {
                desiredDirection.Normalize();
            }

            // The character frame is the current facing, so we keep its inverse ready to turn world vectors into character space.
            Quaternion inverseYaw = Quaternion.Inverse(Quaternion.LookRotation(currentForward, Vector3.up));

            // How far we have to turn in total, and in which direction. SignedAngle also handles a full 180 without any guessing.
            float totalAngle = Vector3.SignedAngle(currentForward, desiredDirection, Vector3.up);

            // Now we walk forward in time, starting from where the character stands, at its current speed.
            Vector3 position = Vector3.zero;
            float speed = currentSpeed;
            float elapsed = 0f;
            int nextPoint = 0;
            float lastTime = trajectoryTimes[pointCount - 1];

            while (nextPoint < pointCount && elapsed < lastTime + StepSeconds)
            {
                elapsed += StepSeconds;

                // The heading turns a bit more each step, reaching the wanted heading after turnTime seconds.
                float turnFraction = turnTime <= 0f ? 1f : Mathf.Clamp01(elapsed / turnTime);
                Vector3 heading = Quaternion.AngleAxis(totalAngle * turnFraction, Vector3.up) * currentForward;

                // The speed eases toward the wanted speed, limited by how fast the character can accelerate.
                speed = Mathf.MoveTowards(speed, desiredSpeed, acceleration * StepSeconds);

                // We move one step along the current heading.
                position += heading * (speed * StepSeconds);

                // Every time we pass one of the trajectory times, we write down where we are and which way we face.
                while (nextPoint < pointCount && elapsed >= trajectoryTimes[nextPoint] - StepSeconds * 0.5f)
                {
                    Vector3 localPosition = inverseYaw * position;
                    Vector3 localHeading = inverseYaw * heading;

                    int posIndex = MotionFeatureLayout.TrajectoryPositionStart + nextPoint * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                    destination[posIndex] = localPosition.x;
                    destination[posIndex + 1] = localPosition.z;

                    int dirIndex = MotionFeatureLayout.TrajectoryDirectionsStart(pointCount) + nextPoint * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                    destination[dirIndex] = localHeading.x;
                    destination[dirIndex + 1] = localHeading.z;

                    nextPoint++;
                }
            }
        }

        /// <summary>
        /// This is the prediction for a character that faces one way and moves another, like a player strafing with the mouse
        /// aiming. The facing stays exactly as it is, because the body is turned separately, and the path runs along the
        /// wished move direction at a speed that eases toward the wished speed. Like Predict, it only writes the trajectory numbers.
        /// </summary>
        public static void PredictStrafing(
            Vector3 currentForward, float currentSpeed,
            Vector3 moveDirection, float desiredSpeed,
            float acceleration,
            float[] trajectoryTimes, float[] destination)
        {
            int pointCount = trajectoryTimes.Length;
            if (pointCount == 0) return;

            // Both vectors are flattened onto the ground, and with no move direction we simply stand still.
            currentForward.y = 0f;
            moveDirection.y = 0f;
            currentForward = currentForward.sqrMagnitude < 1e-6f ? Vector3.forward : currentForward.normalized;
            if (moveDirection.sqrMagnitude < 1e-6f)
            {
                moveDirection = currentForward;
                desiredSpeed = 0f;
            }
            else
            {
                moveDirection.Normalize();
            }

            // Everything is written in character space, so the facing always comes out as straight ahead.
            Quaternion inverseYaw = Quaternion.Inverse(Quaternion.LookRotation(currentForward, Vector3.up));
            Vector3 localHeading = inverseYaw * currentForward;

            Vector3 position = Vector3.zero;
            float speed = currentSpeed;
            float elapsed = 0f;
            int nextPoint = 0;
            float lastTime = trajectoryTimes[pointCount - 1];

            while (nextPoint < pointCount && elapsed < lastTime + StepSeconds)
            {
                elapsed += StepSeconds;
                speed = Mathf.MoveTowards(speed, desiredSpeed, acceleration * StepSeconds);
                position += moveDirection * (speed * StepSeconds);

                while (nextPoint < pointCount && elapsed >= trajectoryTimes[nextPoint] - StepSeconds * 0.5f)
                {
                    Vector3 localPosition = inverseYaw * position;

                    int posIndex = MotionFeatureLayout.TrajectoryPositionStart + nextPoint * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                    destination[posIndex] = localPosition.x;
                    destination[posIndex + 1] = localPosition.z;

                    int dirIndex = MotionFeatureLayout.TrajectoryDirectionsStart(pointCount) + nextPoint * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                    destination[dirIndex] = localHeading.x;
                    destination[dirIndex + 1] = localHeading.z;

                    nextPoint++;
                }
            }
        }
    }
}