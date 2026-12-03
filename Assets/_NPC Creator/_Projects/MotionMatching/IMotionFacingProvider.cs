using UnityEngine;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This is how anything tells the motion matching player which way the body should FACE, separately from
    /// where it moves. A mouse-aimed player uses it, and so could a guard keeping its eyes on a target while
    /// it backs away. When a provider is present and has a facing, the character turns to that facing and
    /// moves sideways or backward with the Strafe clips. Without one, the character faces the way it walks.
    /// </summary>
    public interface IMotionFacingProvider
    {
        /// <summary>Whether there is a facing to keep right now. False hands control back to "face the way you walk".</summary>
        bool HasFacing { get; }

        /// <summary>The world-space direction the body should face. Only the ground plane is looked at.</summary>
        Vector3 DesiredFacing { get; }
    }
}
