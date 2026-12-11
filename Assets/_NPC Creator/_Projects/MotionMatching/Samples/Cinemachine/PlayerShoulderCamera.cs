using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TownsPeople.MotionMatching.Samples
{
    /// <summary>Which shoulder the camera looks over.</summary>
    public enum ShoulderSide { Left, Right }

    /// <summary>
    /// An over-the-shoulder camera built on Cinemachine. When the game starts it makes a camera target above the character and a
    /// Cinemachine camera with a Third Person Follow behind it, and it adds a Cinemachine Brain to the main camera when there isn't
    /// one. The target is turned by the PlayerMotionIntent, so the camera follows the mouse and the orbit key. A key switches the
    /// camera between the left and the right shoulder, with a smooth slide.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public class PlayerShoulderCamera : MonoBehaviour
    {
        [Tooltip("The PlayerMotionIntent that holds the mouse and orbit state. If left empty we look for one on this object.")]
        [SerializeField] private PlayerMotionIntent _intent;

        [Header("Placement")]
        [Tooltip("How high above the character's feet the camera target sits.")]
        [SerializeField] private float _pivotHeight = 1.5f;

        [Tooltip("Where the shoulder is, in the target's own space. X is how far out to the side, Y is up or down.")]
        [SerializeField] private Vector3 _shoulderOffset = new Vector3(0.5f, -0.15f, 0f);

        [Tooltip("How far above the shoulder the camera hand sits.")]
        [SerializeField] private float _armLength = 0.35f;

        [Tooltip("How far behind the character the camera is.")]
        [SerializeField] private float _distance = 2.4f;

        [Tooltip("How softly the camera follows the character, in seconds on each axis. Smaller is stiffer.")]
        [SerializeField] private Vector3 _damping = new Vector3(0.05f, 0.1f, 0.1f);

        [SerializeField] private float _fieldOfView = 55f;

        [Header("Original Settings")]
        [Tooltip("Ticked: the camera ignores the values above and uses the original ones (pivot 1.5, shoulder 0.5 / -0.15, arm 0.35, distance 2.4, damping 0.05 / 0.1 / 0.1, field of view 55). Unticked: it uses your values above. Your values stay untouched either way.")]
        [SerializeField] private bool _useOriginalSettings = false;

        // The values the camera shipped with, kept in code so they can always be brought back.
        private const float OriginalPivotHeight = 1.5f;
        private static readonly Vector3 OriginalShoulderOffset = new Vector3(0.5f, -0.15f, 0f);
        private const float OriginalArmLength = 0.35f;
        private const float OriginalDistance = 2.4f;
        private static readonly Vector3 OriginalDamping = new Vector3(0.05f, 0.1f, 0.1f);
        private const float OriginalFieldOfView = 55f;

        [Header("Shoulder")]
        [SerializeField] private ShoulderSide _side = ShoulderSide.Right;

        [Tooltip("The key that swaps the shoulder.")]
        [SerializeField] private Key _switchKey = Key.Q;

        [Tooltip("Seconds the camera takes to slide to the other shoulder.")]
        [Min(0.01f)][SerializeField] private float _switchTime = 0.25f;

        private Transform _target;
        private float _pivotNow; // The height above the character's feet the target sits at, from whichever settings are in use.
        private CinemachineThirdPersonFollow _follow;
        private CinemachineCamera _virtualCamera;
        private float _sideValue;
        private float _sideVelocity;

        private void Start()
        {
            if (_intent == null) _intent = GetComponent<PlayerMotionIntent>();
            if (_intent == null)
            {
                Debug.LogError("<color=red>[PlayerShoulderCamera]</color> Needs a PlayerMotionIntent on this object or assigned in the Inspector.");
                enabled = false;
                return;
            }

            // The target is its own object, not a child of the character. A child would be turned along with the character every time the
            // animation nudges the body's rotation and the player puts it back, and the camera would flicker between the two. Each frame we
            // place it at head height above the character and aim it from the mouse, in LateUpdate.
            GameObject targetObject = new GameObject("ShoulderCameraTarget");
            _target = targetObject.transform;
            _target.position = transform.position + Vector3.up * _pivotHeight;

            // The Cinemachine camera lives on its own object, so the character's movement doesn't drag it around.
            GameObject cameraObject = new GameObject("PlayerShoulderCamera (Cinemachine)");
            _virtualCamera = cameraObject.AddComponent<CinemachineCamera>();
            _virtualCamera.Follow = _target;

            _follow = cameraObject.AddComponent<CinemachineThirdPersonFollow>();
            ApplySettings();

            _sideValue = _side == ShoulderSide.Right ? 1f : 0f;
            _follow.CameraSide = _sideValue;

            // A Cinemachine Brain on the main camera is what makes it obey the Cinemachine camera, so we add one if it is missing.
            Camera mainCamera = Camera.main;
            if (mainCamera != null && mainCamera.GetComponent<CinemachineBrain>() == null)
                mainCamera.gameObject.AddComponent<CinemachineBrain>();
            else if (mainCamera == null)
                Debug.LogWarning("<color=yellow>[PlayerShoulderCamera]</color> No camera tagged MainCamera was found, so add a Cinemachine Brain to your camera yourself.");
        }

        private void OnDestroy()
        {
            // The camera object and its target sit outside the character, so they have to be cleaned up here.
            if (_follow != null) Destroy(_follow.gameObject);
            if (_target != null) Destroy(_target.gameObject);
        }

        /// <summary>
        /// Here we take either the original values or the ones from the Inspector and hand them to the camera, so a change made while
        /// playing shows up at once. The shoulder side is handled separately in Update.
        /// </summary>
        private void ApplySettings()
        {
            bool original = _useOriginalSettings;
            float pivotHeight = original ? OriginalPivotHeight : _pivotHeight;
            Vector3 shoulderOffset = original ? OriginalShoulderOffset : _shoulderOffset;
            float armLength = original ? OriginalArmLength : _armLength;
            float distance = original ? OriginalDistance : _distance;
            Vector3 damping = original ? OriginalDamping : _damping;
            float fieldOfView = original ? OriginalFieldOfView : _fieldOfView;

            _pivotNow = pivotHeight;
            _follow.ShoulderOffset = shoulderOffset;
            _follow.VerticalArmLength = armLength;
            _follow.CameraDistance = distance;
            _follow.Damping = damping;

            LensSettings lens = _virtualCamera.Lens;
            lens.FieldOfView = fieldOfView;
            _virtualCamera.Lens = lens;
        }

        private void Update()
        {
            if (_target == null) return;

            // The settings are handed over every frame, so changing a value in the Inspector while playing takes effect straight away.
            ApplySettings();

            // The shoulder key swaps the side, and the camera slides there instead of jumping.
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard[_switchKey].wasPressedThisFrame)
                _side = _side == ShoulderSide.Right ? ShoulderSide.Left : ShoulderSide.Right;

            float wanted = _side == ShoulderSide.Right ? 1f : 0f;
            _sideValue = Mathf.SmoothDamp(_sideValue, wanted, ref _sideVelocity, _switchTime);
            _follow.CameraSide = _sideValue;
        }

        /// <summary>
        /// Here the target is placed after the character has moved and been turned for this frame: at head height above it, looking where the
        /// camera should look, which is the aim plus any orbit swing, tilted by the pitch.
        /// </summary>
        private void LateUpdate()
        {
            if (_target == null) return;
            _target.SetPositionAndRotation(transform.position + Vector3.up * _pivotNow, Quaternion.Euler(_intent.CameraPitch, _intent.CameraYaw, 0f));
        }

        /// <summary>Puts the camera on the given shoulder.</summary>
        public void SetShoulder(ShoulderSide side)
        {
            _side = side;
        }
    }
}
