using UnityEngine;
using UnityEngine.InputSystem;

namespace TownsPeople.MotionMatching.Samples
{
    /// <summary>How the orbit key behaves: press once to switch it on and again to switch it off, or hold it down.</summary>
    public enum OrbitKeyMode { Toggle, Hold }

    /// <summary>How the camera comes back behind the character after an orbit.</summary>
    public enum OrbitReturnMode { ShortestWay, BackTheWayItCame }

    /// <summary>
    /// A sample player controller for the motion matching player. The mouse aims: it turns the character, and W, A, S and D
    /// move relative to where the character faces, so A and D strafe and S backs up. The character never turns to face the
    /// camera. Holding or toggling the orbit key frees the camera to swing around the character without turning it, and when
    /// the key lets go the camera eases back behind the character at a speed and with a feel you can set here.
    /// It needs the new Input System package.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class PlayerMotionIntent : MonoBehaviour, IMotionIntentProvider, IMotionFacingProvider
    {
        [Header("Walk Speeds (m/s)")]
        [Tooltip("Speed when walking forward. About 2.1 for the CLazy walk.")]
        [SerializeField] private float _walkForward = 2.1f;

        [Tooltip("Speed when strafing left or right. About 1.65 for the male_move walk clips.")]
        [SerializeField] private float _walkSideways = 1.65f;

        [Tooltip("Speed when walking backward.")]
        [SerializeField] private float _walkBackward = 1.65f;

        [Header("Run Speeds (m/s), while the run key is held")]
        [SerializeField] private float _runForward = 3.4f;
        [SerializeField] private float _runSideways = 4.9f;
        [SerializeField] private float _runBackward = 4.9f;

        [Header("Mouse")]
        [Tooltip("Degrees of turn for every pixel the mouse moves.")]
        [SerializeField] private float _mouseSensitivity = 0.1f;

        [SerializeField] private bool _invertVertical;

        [Tooltip("The lowest the camera can look, in degrees. Negative looks up.")]
        [SerializeField] private float _minPitch = -35f;

        [Tooltip("The highest the camera can look down, in degrees.")]
        [SerializeField] private float _maxPitch = 70f;

        [Tooltip("Hide and lock the cursor while playing. Escape lets it go, and a click takes it back.")]
        [SerializeField] private bool _lockCursor = true;

        [Header("Keys")]
        [SerializeField] private Key _runKey = Key.LeftShift;

        [Tooltip("The key that lets the camera swing around the character.")]
        [SerializeField] private Key _orbitKey = Key.Tab;

        [SerializeField] private OrbitKeyMode _orbitKeyMode = OrbitKeyMode.Toggle;

        [Header("Orbit")]
        [Tooltip("How fast the camera swings around while orbiting. 1 matches the normal mouse speed.")]
        [SerializeField] private float _orbitSpeed = 1f;

        [Tooltip("Seconds the camera takes to come back behind the character. 0 snaps back.")]
        [Min(0f)][SerializeField] private float _returnTime = 0.6f;

        [Tooltip("Seconds to wait after letting go before the camera starts coming back.")]
        [Min(0f)][SerializeField] private float _returnDelay = 0f;

        [Tooltip("The feel of the way back: the left of the curve is the start, the right is the end, and the height is how much of the trip is done.")]
        [SerializeField] private AnimationCurve _returnCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Tooltip("ShortestWay always takes the short side. BackTheWayItCame unwinds the swing exactly as it was made.")]
        [SerializeField] private OrbitReturnMode _returnMode = OrbitReturnMode.ShortestWay;

        [Tooltip("On: the mouse can't turn the character while the camera is coming back. Off: it can.")]
        [SerializeField] private bool _blockTurningWhileReturning = true;

        // The direction the character is aimed in, the extra swing of the camera, and how far up or down it looks.
        private float _aimYaw;
        private float _orbitOffset;
        private float _pitch = 10f;

        private bool _orbiting;
        private bool _returning;
        private float _returnFrom;
        private float _returnTimer;

        /// <summary>The world direction the keys ask for right now, or zero when no key is held.</summary>
        public Vector3 DesiredDirection { get; private set; }

        /// <summary>The speed the keys ask for right now.</summary>
        public float DesiredSpeed { get; private set; }

        /// <summary>The mouse always aims, so there is always a facing to keep.</summary>
        public bool HasFacing => true;

        /// <summary>The direction the mouse has aimed the character in.</summary>
        public Vector3 DesiredFacing => Quaternion.Euler(0f, _aimYaw, 0f) * Vector3.forward;

        /// <summary>The compass angle the character is aimed in.</summary>
        public float AimYaw => _aimYaw;

        /// <summary>The compass angle the camera looks along: the aim plus any orbit swing.</summary>
        public float CameraYaw => _aimYaw + _orbitOffset;

        /// <summary>How far down the camera looks, in degrees.</summary>
        public float CameraPitch => _pitch;

        /// <summary>True while the camera is free to swing around the character.</summary>
        public bool IsOrbiting => _orbiting;

        /// <summary>True while the camera is easing back behind the character.</summary>
        public bool IsReturning => _returning;

        private void Awake()
        {
            // The aim starts as the way the character already faces, so nothing swings when the game begins.
            _aimYaw = transform.eulerAngles.y;
        }

        private void Start()
        {
            if (_lockCursor) SetCursorLocked(true);
        }

        private void OnDisable()
        {
            if (_lockCursor) SetCursorLocked(false);
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;

            HandleCursor(keyboard, mouse);
            HandleOrbitKey(keyboard);

            // The mouse only counts while the cursor is captured, so clicking around the editor doesn't spin the character.
            Vector2 look = Vector2.zero;
            if (mouse != null && (!_lockCursor || Cursor.lockState == CursorLockMode.Locked))
                look = mouse.delta.ReadValue() * _mouseSensitivity;

            ApplyLook(look, Time.deltaTime);
            ReadMovement(keyboard);
        }

        // Escape lets the cursor go, and a click takes it back.
        private void HandleCursor(Keyboard keyboard, Mouse mouse)
        {
            if (!_lockCursor) return;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) SetCursorLocked(false);
            else if (mouse != null && Cursor.lockState != CursorLockMode.Locked && mouse.leftButton.wasPressedThisFrame) SetCursorLocked(true);
        }

        private static void SetCursorLocked(bool locked)
        {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        // The orbit key either flips the orbit on and off, or holds it on while it's down.
        private void HandleOrbitKey(Keyboard keyboard)
        {
            if (keyboard == null) return;
            var control = keyboard[_orbitKey];

            if (_orbitKeyMode == OrbitKeyMode.Toggle)
            {
                if (control.wasPressedThisFrame) SetOrbit(!_orbiting);
            }
            else
            {
                if (control.wasPressedThisFrame) SetOrbit(true);
                else if (control.wasReleasedThisFrame) SetOrbit(false);
            }
        }

        // Switching the orbit on frees the camera. Switching it off starts the trip back behind the character.
        private void SetOrbit(bool on)
        {
            if (on == _orbiting) return;
            _orbiting = on;
            if (on)
            {
                _returning = false;
                return;
            }

            // The way back starts from wherever the swing ended, either the short way round or exactly as it was made.
            _returnFrom = _returnMode == OrbitReturnMode.ShortestWay ? Mathf.DeltaAngle(0f, _orbitOffset) : _orbitOffset;
            _orbitOffset = _returnFrom;
            _returnTimer = -_returnDelay;
            _returning = Mathf.Abs(_returnFrom) > 0.01f;
        }

        // Here the mouse movement turns the character or swings the camera, and a return in progress moves the camera back.
        private void ApplyLook(Vector2 look, float dt)
        {
            if (_orbiting)
                _orbitOffset += look.x * _orbitSpeed;
            else if (!_returning || !_blockTurningWhileReturning)
                _aimYaw += look.x;

            // Looking up and down always works, in orbit or not.
            _pitch = Mathf.Clamp(_pitch - look.y * (_invertVertical ? -1f : 1f), _minPitch, _maxPitch);

            if (!_returning) return;
            _returnTimer += dt;
            if (_returnTimer < 0f) return;

            float t = _returnTime <= 0f ? 1f : Mathf.Clamp01(_returnTimer / _returnTime);
            _orbitOffset = _returnFrom * (1f - _returnCurve.Evaluate(t));
            if (t >= 1f)
            {
                _orbitOffset = 0f;
                _returning = false;
            }
        }

        // The keys make a direction relative to where the character is aimed, and the speed depends on whether that's forward, sideways or backward.
        private void ReadMovement(Keyboard keyboard)
        {
            DesiredDirection = Vector3.zero;
            DesiredSpeed = 0f;
            if (keyboard == null) return;

            Vector2 input = new Vector2(
                (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f),
                (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
            if (input.sqrMagnitude < 0.01f) return;

            Vector2 dir = input.normalized;
            DesiredDirection = Quaternion.Euler(0f, _aimYaw, 0f) * new Vector3(dir.x, 0f, dir.y);

            // Forward, backward and sideways each count by how much of the direction points that way.
            bool run = keyboard[_runKey].isPressed;
            float forward = Mathf.Max(dir.y, 0f);
            float backward = Mathf.Max(-dir.y, 0f);
            float sideways = Mathf.Abs(dir.x);
            float total = forward + backward + sideways;
            DesiredSpeed = (forward * (run ? _runForward : _walkForward)
                          + backward * (run ? _runBackward : _walkBackward)
                          + sideways * (run ? _runSideways : _walkSideways)) / total;
        }
    }
}
