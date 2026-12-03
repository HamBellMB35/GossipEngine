using UnityEngine;
using UnityEngine.InputSystem;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// A test harness for the search, with no animation playing yet. It steers an invisible
    /// character with the keyboard, asks the matcher every so often which pose fits the wanted
    /// movement, and shows the answer on screen and in the Console. If the search is sensible,
    /// standing still picks the idle, holding a key picks the walk, adding Shift picks the jog,
    /// and changing direction picks one of the turn clips.
    /// </summary>
    public class MotionMatchingSearchTester : MonoBehaviour
    {
        [Header("Database")]
        [Tooltip("The built Motion Database the search looks through.")]
        [SerializeField] private MotionDatabase _database;

        [Header("Movement Wishes")]
        [Tooltip("Ground speed (m/s) when a direction key is held. The speed check log shows what your walk clip actually travels.")]
        [SerializeField] private float _walkSpeed = 2.1f;

        [Tooltip("Ground speed (m/s) when a direction key and Left Shift are held.")]
        [SerializeField] private float _jogSpeed = 3.4f;

        [Tooltip("How fast the character speeds up or slows down, in m/s per second.")]
        [SerializeField] private float _acceleration = 6f;

        [Tooltip("How quickly the heading is expected to swing around to a new direction, in seconds.")]
        [SerializeField] private float _turnTime = 0.5f;

        [Tooltip("How fast the invisible character actually turns, in degrees per second.")]
        [SerializeField] private float _turnRate = 240f;

        [Header("Search")]
        [Tooltip("How often the search runs, in seconds.")]
        [SerializeField] private float _searchInterval = 0.1f;

        [Tooltip("Below 1 gives a preference for carrying on with the current pose. Lower means stickier, and 1 means no preference at all.")]
        [Range(0.1f, 1f)][SerializeField] private float _continuityFactor = 0.7f;

        [Tooltip("After the matched clip changes, we won't switch to another clip again for this many seconds. Raise it if clips still flicker, lower it if the character feels slow to react. 0 turns the cooldown off.")]
        [SerializeField] private float _minClipSwitchInterval = 0.3f;

        private float _lastClipSwitchTime = -10f; // When the last clip change happened.

        [Header("Clip Style")]
        [Tooltip("The style tags this character has switched on, for example Sneak. Untagged clips are always available, and a tagged clip is only available while one of its tags is listed here. Leave empty for a normal walker. Takes effect when Play starts.")]
        [SerializeField] private string[] _activeTags = new string[0];

        [Header("Logging")]
        [Tooltip("On: the Console only prints when the matched CLIP changes (for example Idle to Walk). Off: it prints every single jump, which can be hundreds of lines.")]
        [SerializeField] private bool _logClipChangesOnly = true;

        private int _jumpCount;          // How many times the search has jumped, inside a clip or between clips.
        private MotionMatcher _matcher;
        private float[] _gizmoRaw;           // A second buffer only for drawing, refreshed every frame so the spheres stay smooth.
        private Vector3 _lastDesiredDirection;   // The wanted direction from the latest frame, kept for the gizmo prediction.
        private float _lastDesiredSpeed;         // The wanted speed from the latest frame, kept for the gizmo prediction.
        private float[] _desiredRaw;     // The predicted trajectory, written into a full-length vector.
        private int _clip = -1;          // The clip we're "playing".
        private float _time;             // How far into that clip we are.
        private float _searchTimer;
        private float _lastCost;
        private Vector3 _heading;        // The invisible character's facing direction.
        private float _speed;            // The invisible character's current speed.
        private string _status = "";

        private void Start()
        {
            // We need a built database, otherwise there's nothing to search, so we switch ourselves off with a clear message.
            if (_database == null || !_database.IsBuilt)
            {
                Debug.LogError("<color=red>[MotionMatchingSearchTester]</color> Assign a BUILT Motion Database first.");
                enabled = false;
                return;
            }

            // The matcher and the trajectory buffer get made once, up front, and we tell the matcher which style tags this character has switched on.
            _matcher = new MotionMatcher(_database);
            _matcher.SetActiveTags(_activeTags);
            _desiredRaw = new float[_database.Dimension];

            // We start facing wherever this object faces, standing still, on the first pose of the first clip.
            _heading = transform.forward;
            _heading.y = 0f;
            _heading = _heading.sqrMagnitude < 1e-6f ? Vector3.forward : _heading.normalized;
            _clip = 0;
            _time = 0f;

            // Before the first frame we run one quiet search for standing still, so we begin on a fitting idle pose instead of whatever clip happens to be first in the list. That also keeps the Console free of a startup line.
            MotionTrajectoryPredictor.Predict(_heading, 0f, _heading, 0f, _acceleration, _turnTime, _database.TrajectoryTimes, _desiredRaw);
            _matcher.BuildQuery(0, _desiredRaw);
            int startPose = _matcher.FindBest(0, 1f, out _lastCost);
            if (startPose >= 0)
            {
                _clip = _database.Poses[startPose].ClipIndex;
                _time = _database.Poses[startPose].Time;
            }
        }

        private void Update()
        {
            if (Keyboard.current == null) return;

            // If the database changed size while we were running, we rebuild the matcher and the buffer so they match it again.
            if (_desiredRaw.Length != _database.Dimension)
            {
                _matcher = new MotionMatcher(_database);
                _matcher.SetActiveTags(_activeTags);
                _desiredRaw = new float[_database.Dimension];
                _clip = 0;
                _time = 0f;
            }

            // First we read the keys: W, A, S and D set a world direction, and Left Shift asks for the jog speed.
            Vector3 wish = Vector3.zero;
            if (Keyboard.current.wKey.isPressed) wish += Vector3.forward;
            if (Keyboard.current.sKey.isPressed) wish += Vector3.back;
            if (Keyboard.current.aKey.isPressed) wish += Vector3.left;
            if (Keyboard.current.dKey.isPressed) wish += Vector3.right;
            bool hasWish = wish.sqrMagnitude > 0.01f;
            Vector3 desiredDirection = hasWish ? wish.normalized : _heading;
            float desiredSpeed = !hasWish ? 0f : (Keyboard.current.leftShiftKey.isPressed ? _jogSpeed : _walkSpeed);

            // We remember this frame's wish, so the gizmo can predict from fresh numbers instead of the 0.1 second old ones.
            _lastDesiredDirection = desiredDirection;
            _lastDesiredSpeed = desiredSpeed;

            // Now the invisible character follows the wish: it turns toward the wanted direction and eases its speed.
            if (hasWish)
                _heading = Vector3.RotateTowards(_heading, desiredDirection, _turnRate * Mathf.Deg2Rad * Time.deltaTime, 0f).normalized;
            _speed = Mathf.MoveTowards(_speed, desiredSpeed, _acceleration * Time.deltaTime);
            transform.position += _heading * (_speed * Time.deltaTime);
            transform.rotation = Quaternion.LookRotation(_heading, Vector3.up);

            // The "playing" clip moves forward in time, and if a one-shot just ended we force a new search right now.
            bool clipStillPlaying = _matcher.AdvanceClock(_clip, ref _time, Time.deltaTime);
            _searchTimer += Time.deltaTime;
            if (_searchTimer < _searchInterval && clipStillPlaying) return;
            _searchTimer = 0f;

            // Time to search: first we predict where we're headed, then we build the query from that.
            MotionTrajectoryPredictor.Predict(_heading, _speed, desiredDirection, desiredSpeed,
                _acceleration, _turnTime, _database.TrajectoryTimes, _desiredRaw);

            int currentPose = _matcher.PoseIndexAt(_clip, _time);
            if (currentPose < 0) currentPose = 0;
            _matcher.BuildQuery(currentPose, _desiredRaw);

            // The search runs, and when the clip is over we don't give the current pose any preference.
            int best = _matcher.FindBest(currentPose, clipStillPlaying ? _continuityFactor : 1f, out _lastCost);
            if (best < 0) return;

            // If the best pose is just the one we're already on (or the very next one), we keep playing and don't jump.
            MotionDatabase.PoseInfo bestInfo = _database.Poses[best];
            bool sameSpot = bestInfo.ClipIndex == _clip && Mathf.Abs(bestInfo.Time - _time) < 2f / _database.SampleRate;
            if (sameSpot && clipStillPlaying) return;

            // To stop clips from flickering back and forth, we refuse to change to a DIFFERENT clip again within a short cooldown, unless the current clip has ended.
            bool wouldChangeClip = bestInfo.ClipIndex != _clip;
            if (wouldChangeClip && clipStillPlaying && Time.time - _lastClipSwitchTime < _minClipSwitchInterval) return;

            // Otherwise we jump to the new clip and time, and we count the jump so the on-screen panel can show how busy the search is.
            string oldName = _database.Clips[_clip].Clip != null ? _database.Clips[_clip].Clip.name : "?";
            int oldClip = _clip;
            _clip = bestInfo.ClipIndex;
            _time = bestInfo.Time;
            _jumpCount++;

            // We note the moment a different clip took over, so the cooldown above knows when it started.
            if (_clip != oldClip) _lastClipSwitchTime = Time.time;

            // Now we only talk to the Console when the CLIP changed, because jumps inside the same clip happen all the time and would bury everything else.
            if (_logClipChangesOnly && _clip == oldClip) return;
            string newName = _database.Clips[_clip].Clip != null ? _database.Clips[_clip].Clip.name : "?";
            Debug.Log($"<color=lime>[MotionMatchingSearchTester]</color> {oldName} -> {newName} @ {_time:F2}s (cost {_lastCost:F2}, speed {_speed:F1}/{desiredSpeed:F1})");
        }

        private void OnGUI()
        {
            if (_database == null || _clip < 0 || !_database.IsBuilt) return;
            string clipName = _database.Clips[_clip].Clip != null ? _database.Clips[_clip].Clip.name : "?";
            _status = $"Matched clip: {clipName}\nTime: {_time:F2}s   Cost: {_lastCost:F2}\nSpeed: {_speed:F2} m/s   Jumps: {_jumpCount}\nKeys: WASD move, Left Shift jog";
            GUI.Label(new Rect(10f, 10f, 520f, 90f), _status);
        }

        private void OnDrawGizmos()
        {
            // We draw the predicted future path as small spheres, so we can see what the search is being asked for.
            if (_desiredRaw == null || _database == null || !_database.IsBuilt) return;
            // If the database was rebuilt with a different size since we made our buffer, the old buffer no longer fits, so we skip drawing instead of reading past its end.
            if (_desiredRaw.Length != _database.Dimension || _heading.sqrMagnitude < 1e-6f) return;
            // Here we predict again, right now, from where the character stands this very frame. The search only refreshes its own prediction every 0.1 seconds, and drawing that stale copy next to a moving character is what made the spheres shake.
            if (_gizmoRaw == null || _gizmoRaw.Length != _database.Dimension) _gizmoRaw = new float[_database.Dimension];
            MotionTrajectoryPredictor.Predict(_heading, _speed, _lastDesiredDirection, _lastDesiredSpeed,
                _acceleration, _turnTime, _database.TrajectoryTimes, _gizmoRaw);

            Quaternion yaw = Quaternion.LookRotation(_heading, Vector3.up);
            int points = _database.PointCount;
            Gizmos.color = Color.cyan;
            for (int i = 0; i < points; i++)
            {
                int posIndex = MotionFeatureLayout.TrajectoryPositionStart + i * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                Vector3 local = new Vector3(_gizmoRaw[posIndex], 0f, _gizmoRaw[posIndex + 1]);
                Gizmos.DrawSphere(transform.position + yaw * local, 0.08f);
            }
        }
    }
}
