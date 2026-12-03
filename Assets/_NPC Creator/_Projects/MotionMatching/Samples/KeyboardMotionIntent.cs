using UnityEngine;
using UnityEngine.InputSystem;

namespace TownsPeople.MotionMatching.Samples
{
    /// <summary>
    /// A sample intent provider that reads the keyboard: W, A, S and D choose a world direction,
    /// and holding Left Shift asks for the faster speed. It's only here so the motion matching
    /// player can be tried out, and it needs the new Input System package.
    /// </summary>
    public class KeyboardMotionIntent : MonoBehaviour, IMotionIntentProvider
    {
        [Tooltip("Ground speed (m/s) when a direction key is held.")]
        [SerializeField] private float _walkSpeed = 2.1f;

        [Tooltip("Ground speed (m/s) when a direction key and Left Shift are held.")]
        [SerializeField] private float _jogSpeed = 3.4f;

        /// <summary>The direction the keys ask for right now, or zero when no key is held.</summary>
        public Vector3 DesiredDirection { get; private set; }

        /// <summary>The speed the keys ask for right now.</summary>
        public float DesiredSpeed { get; private set; }

        private void Update()
        {
            // Without a keyboard there's nothing to read, so we want to stand still.
            DesiredDirection = Vector3.zero;
            DesiredSpeed = 0f;
            if (Keyboard.current == null) return;

            // Each key adds its world direction, so two keys together make a diagonal.
            Vector3 wish = Vector3.zero;
            if (Keyboard.current.wKey.isPressed) wish += Vector3.forward;
            if (Keyboard.current.sKey.isPressed) wish += Vector3.back;
            if (Keyboard.current.aKey.isPressed) wish += Vector3.left;
            if (Keyboard.current.dKey.isPressed) wish += Vector3.right;
            if (wish.sqrMagnitude < 0.01f) return;

            // Now we turn the keys into a direction and pick the walk or the jog speed.
            DesiredDirection = wish.normalized;
            DesiredSpeed = Keyboard.current.leftShiftKey.isPressed ? _jogSpeed : _walkSpeed;
        }
    }
}
