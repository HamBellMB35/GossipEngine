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

        [Header("Shoulder")]
        [SerializeField] private ShoulderSide _side = ShoulderSide.Right;

        [Tooltip("The key that swaps the shoulder.")]
        [SerializeField] private Key _switchKey = Key.Q;

        [Tooltip("Seconds the camera takes to slide to the other shoulder.")]
        [Min(0.01f)][SerializeField] private float _switchTime = 0.25f;

        private Transform _target;
        private CinemachineThirdPersonFollow _follow;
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

            // The target is a child of the character, at head height, and its rotation is set every frame from the mouse.
            GameObject targetObject = new GameObject("ShoulderCameraTarget");
            _target = targetObject.transform;
            _target.SetParent(transform, false);
            _target.localPosition = new Vector3(0f, _pivotHeight, 0f);

            // The Cinemachine camera lives on its own object, so the character's movement doesn't drag it around.
            GameObject cameraObject = new GameObject("PlayerShoulderCamera (Cinemachine)");
            CinemachineCamera virtualCamera = cameraObject.AddComponent<CinemachineCamera>();
            virtualCamera.Follow = _target;
            LensSettings lens = virtualCamera.Lens;
            lens.FieldOfView = _fieldOfView;
            virtualCamera.Lens = lens;

            _follow = cameraObject.AddComponent<CinemachineThirdPersonFollow>();
            _follow.ShoulderOffset = _shoulderOffset;
            _follow.VerticalArmLength = _armLength;
            _follow.CameraDistance = _distance;
            _follow.Damping = _damping;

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
            // The camera object sits outside the character, so it has to be cleaned up here.
            if (_follow != null) Destroy(_follow.gameObject);
        }

        private void Update()
        {
            if (_target == null) return;

            // The target looks where the camera should look: the aim plus any orbit swing, tilted by the pitch.
            _target.rotation = Quaternion.Euler(_intent.CameraPitch, _intent.CameraYaw, 0f);

            // The shoulder key swaps the side, and the camera slides there instead of jumping.
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard[_switchKey].wasPressedThisFrame)
                _side = _side == ShoulderSide.Right ? ShoulderSide.Left : ShoulderSide.Right;

            float wanted = _side == ShoulderSide.Right ? 1f : 0f;
            _sideValue = Mathf.SmoothDamp(_sideValue, wanted, ref _sideVelocity, _switchTime);
            _follow.CameraSide = _sideValue;
        }

        /// <summary>Puts the camera on the given shoulder.</summary>
        public void SetShoulder(ShoulderSide side)
        {
            _side = side;
        }
    }
}
