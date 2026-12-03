using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This is how anything tells the motion matching player where it wants the character to go.
    /// The player asks this interface for a direction and a speed, and it doesn't care who
    /// answers: a keyboard sample, a NavMeshAgent, an AI brain, or a script of your own. Keeping
    /// the player behind this one small interface is what lets it work on its own and also
    /// inside other systems, like TownsPeople.
    /// </summary>
    public interface IMotionIntentProvider
    {
        /// <summary>
        /// The world-space direction the character wants to move in. We only look at the ground
        /// plane, and a zero vector means "no direction wanted".
        /// </summary>
        Vector3 DesiredDirection { get; }

        /// <summary>The ground speed, in metres per second, the character wants to travel at. Zero means "stand still".</summary>
        float DesiredSpeed { get; }
    }
}
