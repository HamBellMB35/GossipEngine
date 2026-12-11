using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace TownsPeople.MotionMatching
{
    /// <summary>
    /// This plays the search's answers on a real character. We keep a small Playables graph with
    /// a mixer that holds up to four clips at once. Every time the search picks a new pose, we
    /// start that clip at the matching time and fade it in while the old clip fades out. The
    /// animation itself moves the character through root motion, so what we steer is the
    /// wish (a direction and a speed), and the clips decide how the body actually travels.
    ///
    /// The character needs a Humanoid Animator. Don't put a NavMeshAgent or a CharacterController
    /// on the same object yet, because they would fight the root motion.
    ///
    /// The player never reads input itself. It asks an IMotionIntentProvider for the wanted
    /// direction and speed, so any source can drive it.
    /// </summary>
    [DefaultExecutionOrder(-20)]
    public class MotionMatchingPlayer : MonoBehaviour
    {
        // How many clips can sit in the mixer at the same time: the current one, the ones fading out, and one spare.
        private const int SlotCount = 4;

        // Clips with this tag (turns, arcs, angled starts and stops) are only offered to the search while a turn is wanted.
        private const string TurnTag = "Turn";

        // Clips with this tag (stops, like a jog coming to a halt) are only offered to the search while the character wants to stand still.
        private const string StopTag = "Stop";

        // Clips with this tag (sideways and backward steps) are offered only while the character faces one way and moves another.
        private const string StrafeTag = "Strafe";

        // A clip carrying this tag is a turn on the spot. The matcher never picks it, because the tag is never switched on for the search;
        // the player plays it itself when the character is standing still and the aim has swung far enough away from the body.
        private const string TurnInPlaceTag = "TurnInPlace";

        [Header("References")]
        [Tooltip("The built Motion Database the search looks through.")]
        [SerializeField] private MotionDatabase _database;

        [Tooltip("The character's Animator, which needs a Humanoid Avatar. If left empty we look for one on this object or its children.")]
        [SerializeField] private Animator _animator;

        [Header("Intent")]
        [Tooltip("Whatever supplies the wanted direction and speed. Drag in any component that implements IMotionIntentProvider, for example KeyboardMotionIntent from the Samples. If left empty we look for one on this object.")]
        [SerializeField] private MonoBehaviour _intentSource;

        [Header("Movement Expectations")]
        [Tooltip("How fast the character is expected to speed up or slow down, in m/s per second.")]
        [SerializeField] private float _acceleration = 6f;

        [Tooltip("How quickly the heading is expected to swing around to a new direction, in seconds.")]
        [SerializeField] private float _turnTime = 0.5f;

        [Tooltip("While walking or jogging, a gap smaller than Turn Clip Angle between the way the character faces and the way it wants to go is closed gently, at most this many degrees per second and slower as the gap shrinks. Bigger gaps are left to the turn clips. 0 switches it off.")]
        [Min(0f)][SerializeField] private float _turnAssistSpeed = 90f;

        [Header("Search")]
        [Tooltip("How often the search runs, in seconds.")]
        [SerializeField] private float _searchInterval = 0.1f;

        [Tooltip("Below 1 gives a preference for carrying on with the current pose. 1 means no preference at all.")]
        [Range(0.1f, 1f)][SerializeField] private float _continuityFactor = 1f;

        [Tooltip("A jump has to beat the pose we are playing by at least this much cost, otherwise we keep playing. It stops hopping between nearly identical poses, which looks like jitter. Raise it if it still hops, lower it if the character reacts too slowly.")]
        [Min(0f)][SerializeField] private float _switchMargin = 0.15f;

        [Tooltip("After the clip changes, we won't switch to another clip for this many seconds, unless a one-shot clip is about to end.")]
        [SerializeField] private float _minClipSwitchInterval = 0.3f;

        [Tooltip("The search ignores a jump to another moment of the clip that is already playing, unless that moment is at least this many seconds away. Short clips like a walk or a strafe loop around on their own, and hopping back and forth inside them shows up as stutter. 0 allows every jump.")]
        [Min(0f)][SerializeField] private float _sameClipJumpWindow = 1f;

        [Header("Leg solving")]
        [Tooltip("The animation system can run its own foot solver on top of the clips, bending the knees to keep the feet planted. It can be turned on and off while playing, so the knee pops in the Jitter lines can be compared.")]
        [SerializeField] private bool _stabilizeFeet = false;

        [Tooltip("Whether every playing clip also applies the animation system's foot IK. Can be switched while playing.")]
        [SerializeField] private bool _clipFootIK = false;

        [Header("Jitter probe")]
        [Tooltip("While a movement key is held, prints one line every two seconds with measured numbers about frame times, root movement and pose jumps, so flicker can be told apart by its cause.")]
        [SerializeField] private bool _logJitter = true;

        [Header("Blending")]
        [Tooltip("Eases the crossfade in and out instead of fading in a straight line. A straight fade makes the legs pop at the start and the end of every transition.")]
        [SerializeField] private bool _easeBlend = true;
        [Tooltip("How long (seconds) the crossfade between two clips takes. Shorter is snappier, longer is smoother.")]
        [SerializeField] private float _blendTime = 0.2f;

        [Tooltip("The longest crossfade, used when the new pose is a poor match for the one we are leaving. A clean switch uses Blend Time, and the fade stretches toward this the worse the match is.")]
        [Min(0f)][SerializeField] private float _maxBlendTime = 0.4f;

        [Tooltip("The match cost at which the crossfade starts to stretch, and the cost at which it reaches Max Blend Time. The Console line of every switch shows its cost.")]
        [SerializeField] private Vector2 _blendCostRange = new Vector2(1f, 5f);

        [Header("Clip Style")]
        [Tooltip("The style tags this character has switched on, for example Sneak. Untagged clips are always available, and a tagged clip is only available while one of its tags is listed here.")]
        [SerializeField] private string[] _activeTags = new string[0];

        [Tooltip("Clips tagged Turn (turns, arcs, angled starts and stops) are only offered to the search when the wished direction is at least this many degrees away from the facing, or while one of them is already playing. That keeps them out of straight walking and straight stops. 0 leaves them always available.")]
        [Range(0f, 90f)][SerializeField] private float _turnClipAngle = 35f;

        [Header("Facing (Player Mode)")]
        [Tooltip("Optional. Anything that says which way the character should FACE, separately from where it moves, for example PlayerMotionIntent with the mouse. With one, the body turns to that facing and moves sideways and backward with the Strafe clips. Empty means the character faces the way it walks, which is what NPCs do.")]
        [SerializeField] private MonoBehaviour _facingSource;

        [Tooltip("How fast the body turns to the wanted facing, in degrees per second.")]
        [Min(0f)][SerializeField] private float _facingTurnSpeed = 540f;

        [Tooltip("On: while standing still, a big enough swing of the aim plays a turn-on-the-spot clip (a clip tagged TurnInPlace in the database) and lets the clip turn the body, instead of swivelling it with the feet planted. Off: the body always swivels.")]
        [SerializeField] private bool _turnInPlace = true;

        [Tooltip("How many degrees the aim has to be away from the body, while standing still, before a turn clip plays. Smaller gaps are closed by the smooth swivel.")]
        [Range(20f, 120f)][SerializeField] private float _turnInPlaceAngle = 50f;

        [Tooltip("While standing still and Turn In Place is on, the body only swivels at this many degrees per second, so the aim can swing out to the Turn In Place Angle and a turn clip gets to play. 0 means no swivel at all while standing: only the clips turn the body. Walking always uses Facing Turn Speed.")]
        [Min(0f)][SerializeField] private float _standingSwivelSpeed = 0f;

        [Tooltip("How long, in seconds, the crossfade from a turn clip back into the idle takes. Longer hides a step or a pose jump at the end of the turn.")]
        [Min(0f)][SerializeField] private float _turnExitBlend = 0.35f;

        [Tooltip("The speed, in degrees per second, the body turns at when it sets off from standing, which closes whatever angle a turn clip left behind. It rises to Facing Turn Speed as the character gets up to walking pace, so a fast mouse swing while walking is still followed closely.")]
        [Min(0f)][SerializeField] private float _startMoveTurnSpeed = 120f;

        [Tooltip("How far through a turn clip it has to be, from 0 to 1, before a movement key is allowed to cut it short. Pressing W or S earlier than that makes the character finish the pivot first, so the body has already turned most of the way and there is little left to swivel.")]
        [Range(0f, 1f)][SerializeField] private float _turnCommitFraction = 0.6f;

        [Header("Idle")]
        [Tooltip("The idle the character stands in. It begins in this one, and whenever it comes to rest it settles back into it. The other standing-still loops are left out of the search. Empty means any idle may be picked.")]
        [SerializeField] private AnimationClip _idleClip;

        [Header("Ground")]
        [Tooltip("On: after the animation has moved the character, we put it back on the ground below it every frame. Clips can drift the height up or down a little, and over time that sinks the character into the floor. Switch it off if the character has a CharacterController or its own ground handling.")]
        [SerializeField] private bool _keepOnGround = true;
        [Tooltip("How far above the character's feet we start looking downward for the ground, in metres.")]
        [Min(0.1f)][SerializeField] private float _groundProbeHeight = 1f;

        [Header("Debug")]
        [Tooltip("Draws the cyan spheres that show the path the character is predicted to follow.")]
        [SerializeField] private bool _showPathGizmos = true;

        [Tooltip("Shows the text panel in the top left corner of the Game view.")]
        [SerializeField] private bool _showPanel = true;

        [Tooltip("On: the Console only prints when the playing CLIP changes. Off: it prints every jump.")]
        [SerializeField] private bool _logClipChangesOnly = true;

        // ---- Mixer slots: one entry per slot, all arrays the same length ----
        private PlayableGraph _graph;
        private AnimationMixerPlayable _mixer;
        private readonly AnimationClipPlayable[] _slotPlayable = new AnimationClipPlayable[SlotCount];
        private readonly bool[] _slotActive = new bool[SlotCount];
        private readonly float[] _slotWeight = new float[SlotCount];

        // The length of the crossfade that is running right now, chosen from the cost of the switch that started it.
        private float _activeBlendTime;
        private int _current = -1; // The slot that holds the clip we are heading for.
        private int _clip = -1;    // The database clip index of that slot.

        // ---- On-screen panel look ----
        private GUIStyle _panelStyle;
        private Texture2D _panelBackground;

        // ---- Intent ----
        private IMotionIntentProvider _intent;

        // ---- Search state ----
        private MotionMatcher _matcher;
        private float[] _desiredRaw;
        private float[] _gizmoRaw;
        private float _searchTimer;
        private float _lastClipSwitchTime = -10f;
        private float _lastGroundY; // The last ground height we found, kept for the moments when no ground is in reach.
        private static readonly RaycastHit[] GroundHits = new RaycastHit[8];
        private float _lastCost;
        private int _jumpCount;
        private Vector3 _lastPosition;
        private float _measuredSpeed;
        private float _commandedSpeed; // The speed we are working up to, ramped by our acceleration, whatever the animation currently does.
        private Vector3 _lastDesiredDirection;
        private float _lastDesiredSpeed;
        private bool _turnTagActive; // Whether the Turn tag is switched on at this moment.
        private bool _stopTagActive; // Whether the Stop tag is switched on at this moment.
        private bool _strafeTagActive; // Whether the Strafe tag is switched on at this moment.
        private IMotionFacingProvider _facing;
        private bool _lockBodyYaw; // True while the player owns the body's turning, so no clip can twist it.
        private Quaternion _lockedYaw;
        private bool _facingModeNow; // True while a facing source is giving us a facing to keep.

        // The turn-on-the-spot clips found in the database: the clip index and how far it turns, negative for left and positive for right.
        private readonly List<KeyValuePair<int, float>> _turnClips = new List<KeyValuePair<int, float>>();
        private bool _turningInPlace; // True while one of those clips is playing and in charge of the body's rotation.
        private float _swingGap;      // The gap between the aim and the body, counted the way the mouse swung: 280 degrees to the right stays 280, it doesn't flip to 80 to the left.
        private float _lastAimYaw;    // Where the aim pointed on the last frame, so we can add up how far it swung.
        private float _lastBodyYaw;   // Where the body pointed on the last frame, so a turn clip's rotation can be taken off the gap.
        private bool _swingReady;     // False until the first frame has given us something to compare with.
        private bool _settlingTurn;   // True while the body is closing the angle it set off with at the slow pace, until that angle is gone.
        private float _turnUnlockUntil; // Until this moment the body is left to the fading turn clip, so its last bit of rotation isn't cut off.
        private float _turnStartTime; // When the turn clip that is playing began, so a stuck turn can be cut short.
        private float _turnAimError;   // The last gap between the aim and the body that the turn check measured, for the panel.
        private bool _turnStanding;    // Whether the last check counted the character as standing in an idle, for the panel.

        private void Reset()
        {
            // When the component is first added we look for the Animator ourselves, so nobody has to drag it in.
            _animator = GetComponentInChildren<Animator>();
        }

        private void Start()
        {
            // We need a built database and a Humanoid Animator, otherwise there's nothing to play, so we switch ourselves off with a clear message.
            if (_database == null || !_database.IsBuilt)
            {
                Debug.LogError("<color=red>[MotionMatchingPlayer]</color> Assign a BUILT Motion Database first.");
                enabled = false;
                return;
            }
            if (_animator == null) _animator = GetComponentInChildren<Animator>();
            if (_animator == null || _animator.avatar == null || !_animator.avatar.isHuman)
            {
                Debug.LogError("<color=red>[MotionMatchingPlayer]</color> The character needs an Animator with a HUMANOID Avatar.");
                enabled = false;
                return;
            }

            // We find whatever supplies the movement wishes: the one dragged in, or any provider on this object.
            if (_intent == null) _intent = _intentSource as IMotionIntentProvider;
            if (_intent == null) _intent = GetComponent<IMotionIntentProvider>();
            // The facing source is optional: the one dragged in, or any provider on this object. Without one we are in NPC mode.
            if (_facing == null) _facing = _facingSource as IMotionFacingProvider;
            if (_facing == null) _facing = GetComponent<IMotionFacingProvider>();
            if (_intent == null)
                Debug.LogWarning("<color=yellow>[MotionMatchingPlayer]</color> No intent provider found, so the character will just stand still. Add one (for example KeyboardMotionIntent) or call SetIntentProvider.");

            // The animation moves the character, so root motion has to be on.
            _animator.applyRootMotion = true;
            _lastGroundY = transform.position.y;

            // A looping clip only repeats on its own when its Loop Time import setting is on, so we warn about any mismatch right away.
            for (int i = 0; i < _database.Clips.Count; i++)
            {
                MotionDatabase.ClipEntry entry = _database.Clips[i];
                if (entry.Clip != null && entry.Loop && !entry.Clip.isLooping)
                    Debug.LogWarning($"<color=yellow>[MotionMatchingPlayer]</color> '{entry.Clip.name}' has Loop on in the database, but its Loop Time import setting is off, so it will stop at its end instead of repeating.");
            }

            // Now we build the Playables graph: a mixer that feeds the character's Animator.
            _graph = PlayableGraph.Create("MotionMatchingPlayer");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            _mixer = AnimationMixerPlayable.Create(_graph, SlotCount);
            AnimationPlayableOutput output = AnimationPlayableOutput.Create(_graph, "MotionMatching", _animator);
            output.SetSourcePlayable(_mixer);
            _graph.Play();

            // The matcher and the trajectory buffers get made once, up front.
            _matcher = new MotionMatcher(_database);
            _turnTagActive = _turnClipAngle <= 0f;
            _stopTagActive = true;
            ApplyTags();
            CollectTurnClips();

            // If an idle was chosen, the matcher is told before the first search, so the character begins standing in it.
            ApplyPreferredIdle();

            // The last stretch of every one-shot clip stays out of the search, so a jump never lands where the clip is about to run out.
            _matcher.SetOneShotTail(_blendTime + 0.25f);
            _desiredRaw = new float[_database.Dimension];
            _lastPosition = transform.position;

            // Before the first frame we run one quiet search for standing still, so we begin on a fitting idle.
            // The body features come from a standing pose and only loops are allowed, so we can't begin inside a one-shot like a turn.
            Vector3 heading = FlatForward();
            MotionTrajectoryPredictor.Predict(heading, 0f, heading, 0f, _acceleration, _turnTime, _database.TrajectoryTimes, _desiredRaw);
            int standing = _matcher.StandingPose();
            _matcher.BuildQuery(standing, _desiredRaw);
            _matcher.LoopingOnly = true;
            int startPose = _matcher.FindBest(standing, 1f, out _lastCost);
            _matcher.LoopingOnly = false;

            // A chosen idle always wins, and otherwise we take whatever the quiet search found.
            if (_matcher.PreferredIdleClip >= 0)
                BlendTo(_matcher.PreferredIdleClip, 0f, true);
            else if (startPose >= 0)
                BlendTo(_database.Poses[startPose].ClipIndex, _database.Poses[startPose].Time, true);
            else
                BlendTo(0, 0f, true);
        }

        private void OnDestroy()
        {
            // The graph is native memory, so we always destroy it ourselves.
            if (_graph.IsValid()) _graph.Destroy();
            if (_panelBackground != null) Destroy(_panelBackground);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || _current < 0) return;
            if (_logJitter) SampleScreen();

            // Here we hand the leg solver settings to the animation system every frame, so a change in the Inspector takes effect at once.
            _animator.stabilizeFeet = _stabilizeFeet;
            for (int s = 0; s < SlotCount; s++)
                if (_slotActive[s]) _slotPlayable[s].SetApplyFootIK(_clipFootIK);

            // First we measure how fast the character is really moving, smoothed a little so a single frame can't jolt it.
            Vector3 step = transform.position - _lastPosition;
            step.y = 0f;
            _measuredSpeed = Mathf.Lerp(_measuredSpeed, step.magnitude / dt, 1f - Mathf.Exp(-12f * dt));
            _lastPosition = transform.position;

            // Then the crossfade moves along by one frame.
            UpdateBlendWeights(dt);

            // Next we read what the player wants, and remember it so the gizmo can predict from fresh numbers.
            ReadWish(out Vector3 desiredDirection, out float desiredSpeed);
            _lastDesiredDirection = desiredDirection;
            _lastDesiredSpeed = desiredSpeed;

            // Now we ramp our commanded speed toward the wished speed. The prediction uses this ramp instead of the measured
            // speed, because a standing character measures zero and would never ask for anything but standing.
            _commandedSpeed = Mathf.MoveTowards(_commandedSpeed, desiredSpeed, _acceleration * dt);

            // With a facing source (player mode) the body is turned to that facing right here, and the clips only have to move it.
            _facingModeNow = _facing != null && _facing.HasFacing;
            if (_facingModeNow)
            {
                UpdateTurnInPlace();
                if (!_turningInPlace)
                {
                    // A standing character with turn clips to use lets the aim swing out first, so the clip does the turning and the swivel stays slow.
                    bool holdBody = _turnInPlace && _turnClips.Count > 0 && _turnStanding && _lastDesiredSpeed <= 0.05f;
                    float swivelSpeed = _facingTurnSpeed;
                    if (holdBody)
                    {
                        swivelSpeed = _standingSwivelSpeed;
                        _settlingTurn = false;
                    }
                    else if (_turnInPlace && _turnClips.Count > 0)
                    {
                        // Setting off with an angle left over, the body closes it at the slow pace and keeps that pace until the angle is gone,
                        // so the turn stays as unhurried as the steps and doesn't speed up as the walk gets going.
                        Vector3 aim = _facing.DesiredFacing;
                        aim.y = 0f;
                        float gapNow = aim.sqrMagnitude > 1e-4f ? Mathf.Abs(Vector3.SignedAngle(FlatForward(), aim.normalized, Vector3.up)) : 0f;
                        if (!_settlingTurn && _lastDesiredSpeed > 0.05f && _measuredSpeed < 0.6f && gapNow > 8f) _settlingTurn = true;
                        if (_settlingTurn && (gapNow < 8f || _lastDesiredSpeed <= 0.05f)) _settlingTurn = false;

                        swivelSpeed = _settlingTurn
                            ? _startMoveTurnSpeed
                            : Mathf.Lerp(_startMoveTurnSpeed, _facingTurnSpeed, Mathf.InverseLerp(0.3f, 1.5f, _measuredSpeed));
                    }
                    if (Time.time >= _turnUnlockUntil) TurnBodyToFacing(dt, swivelSpeed);
                }
            }

            // We also remember where the body should end up facing this frame, because the animation will try to turn it a little later on.
            // A movement key takes the body back straight away, so nothing but the swivel turns it once we are walking.
            if (_lastDesiredSpeed > 0.05f) _turnUnlockUntil = 0f;
            _lockBodyYaw = _facingModeNow && !_turningInPlace && Time.time >= _turnUnlockUntil;
            _lockedYaw = transform.rotation;

            // While a turn clip is playing it owns the body and the search waits, so nothing can cut the turn short.
            if (_turningInPlace) return;

            // Now we decide whether the turn, stop and strafe clips may be considered this frame.
            UpdateTurnGate(desiredDirection, desiredSpeed);

            // Next comes the gentle steering. It only works while a looping clip like a walk or a jog is playing and the character is really moving,
            // so a turn clip's own rotation is never doubled up. A small gap between the facing and the wish is closed a little each frame,
            // faster when the gap is bigger and fading out as it closes. The search then sees a straight path, because the steering covers the gap.
            // A gap of the turn clip angle or more isn't touched here, since the turn clips are there for that.
            Vector3 searchDirection = desiredDirection;
            float moving = Mathf.Clamp01((_measuredSpeed - 0.3f) / 0.5f);
            if (!_facingModeNow && _turnAssistSpeed > 0f && desiredSpeed > 0f && moving > 0f && _database.Clips[_clip].Loop)
            {
                Vector3 facingNow = FlatForward();
                float error = Vector3.SignedAngle(facingNow, desiredDirection, Vector3.up);
                float steerLimit = _turnClipAngle > 0f ? _turnClipAngle : 60f;

                if (Mathf.Abs(error) < steerLimit)
                {
                    float rate = Mathf.Min(_turnAssistSpeed, Mathf.Abs(error) * 4f);
                    float steerStep = Mathf.Min(rate * moving * dt, Mathf.Abs(error));
                    transform.rotation = Quaternion.AngleAxis(Mathf.Sign(error) * steerStep, Vector3.up) * transform.rotation;
                    searchDirection = facingNow;
                }
            }

            // Now we check where we are inside the playing clip, and whether a one-shot is about to run out.
            MotionDatabase.ClipEntry entry = _database.Clips[_clip];
            float clipLength = entry.Clip.length;
            float time = CurrentLocalTime();
            bool oneShotEnding = !entry.Loop && time >= clipLength - _blendTime - 0.02f;

            // The search only runs every so often, unless a one-shot is ending and we need a new clip right now.
            _searchTimer += dt;
            if (_searchTimer < _searchInterval && !oneShotEnding) return;
            _searchTimer = 0f;

            // Time to search: we predict where we're headed, build the query from that, and look for the best pose.
            if (_facingModeNow)
                MotionTrajectoryPredictor.PredictStrafing(FlatForward(), _commandedSpeed, desiredDirection, desiredSpeed,
                    _acceleration, _database.TrajectoryTimes, _desiredRaw);
            else
                MotionTrajectoryPredictor.Predict(FlatForward(), _commandedSpeed, searchDirection, desiredSpeed,
                    _acceleration, _turnTime, _database.TrajectoryTimes, _desiredRaw);
            int currentPose = _matcher.PoseIndexAt(_clip, time);
            if (currentPose < 0) currentPose = 0;
            _matcher.BuildQuery(currentPose, _desiredRaw);

            // If we're leaving a one-shot clip (it's running out, or we're already inside its tail), the next stop has to be a loop,
            // otherwise the search just hops from one stop clip's last frames to another's.
            bool leavingOneShot = oneShotEnding || !_matcher.IsPoseAllowed(currentPose);

            // While something wants to move, the standing-still idles are left out of the search. Otherwise a slow step can look so much like
            // standing still that the search keeps falling back into the idle and then climbing out of it again, which shows up as twitching.
            bool holdingMove = desiredSpeed > 0.05f;

            // And if the character is standing in an idle right now, the usual hold-on-to-the-current-pose rules are set aside as well,
            // because otherwise a slow first step would never beat the idle.
            bool startingToMove = holdingMove && _measuredSpeed < 0.3f && _matcher.IsIdleClip(_clip);
            _matcher.LoopingOnly = leavingOneShot;
            _matcher.ExcludeIdle = holdingMove;
            int best = _matcher.FindBest(currentPose, (oneShotEnding || startingToMove) ? 1f : _continuityFactor, out _lastCost);
            _matcher.LoopingOnly = false;
            _matcher.ExcludeIdle = false;
            if (best < 0) return;

            // A jump has to be worth it: if the pose we're playing is nearly as good as the best one, we simply keep playing.
            // A one-shot that is ending, or a pose that is no longer allowed, always gets replaced.
            if (!oneShotEnding && !startingToMove && _matcher.IsPoseAllowed(currentPose) && _matcher.CostOf(currentPose) - _lastCost < _switchMargin) return;

            // If the best pose is just where we already are, we keep playing, unless the clip is about to end.
            MotionDatabase.PoseInfo bestInfo = _database.Poses[best];
            bool sameSpot = bestInfo.ClipIndex == _clip && Mathf.Abs(bestInfo.Time - time) < 2f / _database.SampleRate;
            if (sameSpot && !oneShotEnding) return;

            // A jump to another moment of the clip we are already playing has to be a real one. A walk or a strafe loops by itself, and a hop of a
            // few tenths of a second back or forward inside it is just a stutter, so those are ignored.
            if (bestInfo.ClipIndex == _clip && !oneShotEnding)
            {
                float gap = Mathf.Abs(bestInfo.Time - time);
                if (entry.Loop) gap = Mathf.Min(gap, clipLength - gap);
                if (gap < _sameClipJumpWindow) return;
            }

            // To stop clips from flickering, we refuse to change to a DIFFERENT clip again within a short cooldown.
            bool changesClip = bestInfo.ClipIndex != _clip;
            if (changesClip && !oneShotEnding && !startingToMove && Time.time - _lastClipSwitchTime < _minClipSwitchInterval) return;

            // Otherwise we crossfade to the new clip and time. A poor match gets a longer fade, so the poses have time to meet in the middle.
            float matchBadness = Mathf.InverseLerp(_blendCostRange.x, Mathf.Max(_blendCostRange.y, _blendCostRange.x + 0.01f), _lastCost);
            _activeBlendTime = Mathf.Lerp(_blendTime, Mathf.Max(_blendTime, _maxBlendTime), matchBadness);
            string oldName = entry.Clip.name;

            // Leaving a turn clip gets a longer crossfade, and the body stays in the turn clip's hands until that fade is over, so the end of its rotation isn't cut off.
            if (_matcher.ClipHasTag(_clip, TurnInPlaceTag))
            {
                _activeBlendTime = Mathf.Max(_activeBlendTime, _turnExitBlend);

                // The body is only left to the fading turn clip when we are staying put. Walking off, the walk clips would add their own turning
                // while it is unlocked, and the lock and the swivel would then pull the body back in one go.
                if (desiredSpeed <= 0.05f) _turnUnlockUntil = Time.time + _activeBlendTime + 0.05f;
            }
            BlendTo(bestInfo.ClipIndex, bestInfo.Time, false);
            _jumpCount++;
            if (changesClip) _lastClipSwitchTime = Time.time;

            // We only talk to the Console when the CLIP changed, because jumps inside the same clip happen all the time.
            if (_logClipChangesOnly && !changesClip) return;
            string newName = _database.Clips[_clip].Clip.name;
            Vector3 logFacing = FlatForward();
            float logFacingYaw = Mathf.Atan2(logFacing.x, logFacing.z) * Mathf.Rad2Deg;
            float logWishYaw = Mathf.Atan2(desiredDirection.x, desiredDirection.z) * Mathf.Rad2Deg;
            Debug.Log($"<color=lime>[MotionMatchingPlayer]</color> {oldName} -> {newName} @ {bestInfo.Time:F2}s (cost {_lastCost:F2}, blend {_activeBlendTime:F2}s, speed {_measuredSpeed:F1}/{desiredSpeed:F1}, facing {logFacingYaw:F0} wish {logWishYaw:F0})");
        }

        /// <summary>
        /// In player mode we want the facing to come from the mouse alone. Stop and start clips have a turn built into their root
        /// motion, and the animation applies it after Update, so here we take the facing we set in Update and put it back. The legs
        /// still play their steps, but the body no longer swings to one side on the way into the idle.
        /// </summary>
        private void LateUpdate()
        {
            if (_lockBodyYaw) transform.rotation = _lockedYaw;
            if (_keepOnGround) KeepOnGround();
            if (_logJitter) SampleJitter();
        }

        // Numbers collected over the current two-second window of movement.
        private int _jitFrames;
        private float _jitTime, _jitDtMax, _jitStepSum, _jitStepSqSum, _jitStepMax, _jitHipsSum, _jitHipsMax, _jitYawMax;
        private int _jitJumpsAtStart;
        private Vector3 _jitLastPos, _jitLastHips;
        private float _jitLastYaw;
        private bool _jitHaveLast;

        // What the player actually sees: the hips as seen from the camera, measured at the start of a frame when everything has settled.
        private Camera _jitCamera;
        private Vector2 _scrLastPos, _scrLastDelta;
        private bool _scrHaveLast, _scrHaveDelta;
        private int _scrFrames, _scrFlipsX, _scrFlipsY;
        private float _scrMaxPx, _scrSumPx, _jitYMax;
        private float _jitLastY;

        // The joints we watch for pops: every bone that is big enough to show a jump when it flips.
        private static readonly HumanBodyBones[] WatchedBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm
        };
        private Quaternion[] _boneLast;
        private float _bonePopMax;
        private int _bonePopFrames, _boneFrames;
        private HumanBodyBones _bonePopName;

        /// <summary>
        /// Here we follow the hips on the screen itself. Smooth movement keeps going the same way from frame to frame, while jitter keeps
        /// reversing, so we count how often the hips change direction on the screen. That count is what separates a shaking camera or a
        /// flickering pose from honest movement.
        /// </summary>
        private void SampleScreen()
        {
            if (_lastDesiredSpeed <= 0.05f) { _scrHaveLast = false; _scrHaveDelta = false; return; }
            if (_jitCamera == null) _jitCamera = Camera.main;
            Transform hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
            if (_jitCamera == null || hips == null) return;

            Vector3 view = _jitCamera.WorldToViewportPoint(hips.position);
            Vector2 px = new Vector2(view.x * Screen.width, view.y * Screen.height);

            if (_scrHaveLast)
            {
                Vector2 delta = px - _scrLastPos;
                _scrFrames++;
                float length = delta.magnitude;
                _scrSumPx += length; _scrMaxPx = Mathf.Max(_scrMaxPx, length);
                if (_scrHaveDelta)
                {
                    if (delta.x * _scrLastDelta.x < 0f && Mathf.Abs(delta.x) > 0.05f && Mathf.Abs(_scrLastDelta.x) > 0.05f) _scrFlipsX++;
                    if (delta.y * _scrLastDelta.y < 0f && Mathf.Abs(delta.y) > 0.05f && Mathf.Abs(_scrLastDelta.y) > 0.05f) _scrFlipsY++;
                }
                _scrLastDelta = delta; _scrHaveDelta = true;
            }
            _scrLastPos = px; _scrHaveLast = true;
        }

        /// <summary>
        /// Every frame that a key is held we note how far the root moved, how far the hips moved relative to the root, how much the body turned
        /// and how long the frame took. Every two seconds those numbers go to the Console in one line, and then the window starts over.
        /// </summary>
        private void SampleJitter()
        {
            if (_lastDesiredSpeed <= 0.05f) { _jitHaveLast = false; _jitFrames = 0; return; }
            Transform hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null) return;

            Vector3 pos = transform.position;
            float yStep = _jitHaveLast ? Mathf.Abs(pos.y - _jitLastY) : 0f;
            _jitLastY = pos.y;
            _jitYMax = Mathf.Max(_jitYMax, yStep);
            Vector3 hipsLocal = transform.InverseTransformPoint(hips.position);

            // Now we look at every watched joint and see how far it turned since the last frame. At hundreds of frames a second even a fast
            // swing is a fraction of a degree per frame, so a jump of a few degrees at once is a pop.
            if (_boneLast == null) _boneLast = new Quaternion[WatchedBones.Length];
            if (_jitHaveLast)
            {
                float worstThisFrame = 0f;
                for (int b = 0; b < WatchedBones.Length; b++)
                {
                    Transform bone = _animator.GetBoneTransform(WatchedBones[b]);
                    if (bone == null) continue;
                    float turned = Quaternion.Angle(_boneLast[b], bone.localRotation);
                    if (turned > worstThisFrame) worstThisFrame = turned;
                    if (turned > _bonePopMax) { _bonePopMax = turned; _bonePopName = WatchedBones[b]; }
                }
                _boneFrames++;
                if (worstThisFrame > 3f) _bonePopFrames++;
            }
            for (int b = 0; b < WatchedBones.Length; b++)
            {
                Transform bone = _animator.GetBoneTransform(WatchedBones[b]);
                if (bone != null) _boneLast[b] = bone.localRotation;
            }
            float yaw = transform.eulerAngles.y;

            if (_jitHaveLast)
            {
                Vector3 flat = pos - _jitLastPos; flat.y = 0f;
                float step = flat.magnitude;
                float hipsMove = (hipsLocal - _jitLastHips).magnitude;
                float yawMove = Mathf.Abs(Mathf.DeltaAngle(yaw, _jitLastYaw));
                float dt = Time.unscaledDeltaTime;

                if (_jitFrames == 0) _jitJumpsAtStart = _jumpCount;
                _jitFrames++; _jitTime += dt; _jitDtMax = Mathf.Max(_jitDtMax, dt);
                _jitStepSum += step; _jitStepSqSum += step * step; _jitStepMax = Mathf.Max(_jitStepMax, step);
                _jitHipsSum += hipsMove; _jitHipsMax = Mathf.Max(_jitHipsMax, hipsMove);
                _jitYawMax = Mathf.Max(_jitYawMax, yawMove);

                if (_jitTime >= 2f)
                {
                    float meanStep = _jitStepSum / _jitFrames;
                    float variance = Mathf.Max(0f, _jitStepSqSum / _jitFrames - meanStep * meanStep);
                    float spread = meanStep > 1e-5f ? Mathf.Sqrt(variance) / meanStep : 0f;
                    Debug.Log($"<color=orange>[Jitter]</color> {CurrentClipName()}  fps {_jitFrames / _jitTime:F0}  slowest frame {_jitDtMax * 1000f:F0} ms  " +
                              $"root step mean {meanStep * 1000f:F1} mm max {_jitStepMax * 1000f:F1} mm spread {spread:F2}  " +
                              $"hips move mean {_jitHipsSum / _jitFrames * 1000f:F1} mm max {_jitHipsMax * 1000f:F1} mm  " +
                              $"body turn max {_jitYawMax:F2} deg  height step max {_jitYMax * 1000f:F1} mm  LEGS stabilize {(_stabilizeFeet ? "ON" : "off")} footIK {(_clipFootIK ? "ON" : "off")}  JOINT POPS: worst {_bonePopMax:F1} deg ({_bonePopName}), frames over 3 deg {_bonePopFrames}/{_boneFrames}  jumps {_jumpCount - _jitJumpsAtStart}  " +
                              $"ON SCREEN: hips move mean {(_scrFrames > 0 ? _scrSumPx / _scrFrames : 0f):F2} px max {_scrMaxPx:F1} px, reversals x {(_scrFrames > 0 ? 100f * _scrFlipsX / _scrFrames : 0f):F0}% y {(_scrFrames > 0 ? 100f * _scrFlipsY / _scrFrames : 0f):F0}%");
                    _bonePopMax = 0f; _bonePopFrames = 0; _boneFrames = 0;
                    _scrFrames = 0; _scrFlipsX = 0; _scrFlipsY = 0; _scrMaxPx = 0f; _scrSumPx = 0f; _jitYMax = 0f;
                    _jitFrames = 0; _jitTime = 0f; _jitDtMax = 0f; _jitStepSum = 0f; _jitStepSqSum = 0f; _jitStepMax = 0f;
                    _jitHipsSum = 0f; _jitHipsMax = 0f; _jitYawMax = 0f;
                }
            }

            _jitLastPos = pos; _jitLastHips = hipsLocal; _jitLastYaw = yaw; _jitHaveLast = true;
        }

        private string CurrentClipName() => _clip >= 0 && _clip < _database.Clips.Count ? _database.Clips[_clip].Clip.name : "?";

        /// <summary>
        /// Root motion can nudge the height a little with every clip and crossfade, and those nudges pile up until the character sinks into the floor.
        /// So after the animation has moved us, we look straight down from just above the character, skip anything that belongs to the character itself,
        /// and set the height to the ground we find. With no ground in reach we simply hold the last height we knew.
        /// </summary>
        private void KeepOnGround()
        {
            Vector3 position = transform.position;
            Vector3 origin = position + Vector3.up * _groundProbeHeight;
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, GroundHits, _groundProbeHeight + 3f, ~0, QueryTriggerInteraction.Ignore);

            // Several things can be hit on the way down, so we keep the nearest one that isn't part of this character.
            float nearest = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = GroundHits[i];
                if (hit.transform.IsChildOf(transform)) continue;
                if (hit.distance >= nearest) continue;
                nearest = hit.distance;
                _lastGroundY = hit.point.y;
            }

            position.y = _lastGroundY;
            transform.position = position;
        }

        /// <summary>
        /// Here we decide which of the gated tags are on. Turn is on while the wished direction is far enough from the way we face, which is
        /// when a turn clip is really wanted, and a one-shot turn clip that is already playing keeps it on until the clip is nearly done,
        /// so the turn isn't cut off halfway. Stop is on while the character wants to stand still. Strafe is on while a facing source
        /// holds the facing, because then sideways and backward steps are exactly what is needed. In player mode the body is turned in code,
        /// so the turn clips stay off.
        /// </summary>
        private void UpdateTurnGate(Vector3 desiredDirection, float desiredSpeed)
        {
            bool facingMode = _facingModeNow;
            bool wantTurn = !facingMode && _turnClipAngle <= 0f;
            bool wantStop = _turnClipAngle <= 0f || desiredSpeed <= 0.01f;
            bool wantStrafe = facingMode;
            if (!facingMode && !wantTurn)
            {
                float error = Mathf.Abs(Vector3.SignedAngle(FlatForward(), desiredDirection, Vector3.up));
                wantTurn = desiredSpeed > 0f && error >= _turnClipAngle;

                // If a turn one-shot is playing and still has time left, we let it finish.
                MotionDatabase.ClipEntry playing = _database.Clips[_clip];
                if (!wantTurn && !playing.Loop && _matcher.ClipHasTag(_clip, TurnTag))
                    wantTurn = playing.Clip.length - CurrentLocalTime() > _blendTime + 0.05f;
            }

            if (wantTurn == _turnTagActive && wantStop == _stopTagActive && wantStrafe == _strafeTagActive) return;
            _turnTagActive = wantTurn;
            _stopTagActive = wantStop;
            _strafeTagActive = wantStrafe;
            ApplyTags();
        }

        /// <summary>We hand the matcher the tags the character chose, plus Turn, Stop and Strafe when their gates are open.</summary>
        private void ApplyTags()
        {
            int own = _activeTags == null ? 0 : _activeTags.Length;
            string[] tags = new string[own + (_turnTagActive ? 1 : 0) + (_stopTagActive ? 1 : 0) + (_strafeTagActive ? 1 : 0)];
            if (own > 0) System.Array.Copy(_activeTags, tags, own);
            int next = own;
            if (_turnTagActive) tags[next++] = TurnTag;
            if (_stopTagActive) tags[next++] = StopTag;
            if (_strafeTagActive) tags[next++] = StrafeTag;
            _matcher.SetActiveTags(tags);
        }

        /// <summary>
        /// Here we go through the database once and note every clip tagged TurnInPlace. The side comes from the name (Lt or Rt, Left or Right)
        /// and the size of the turn from the number in it, so A_IdleLt_90_Turn is a 90 degree turn to the left.
        /// </summary>
        private void CollectTurnClips()
        {
            _turnClips.Clear();
            for (int i = 0; i < _database.Clips.Count; i++)
            {
                AnimationClip clip = _database.Clips[i].Clip;
                if (clip == null || !_matcher.ClipHasTag(i, TurnInPlaceTag)) continue;

                float side = 0f;
                if (Regex.IsMatch(clip.name, "Lt|Left")) side = -1f;
                else if (Regex.IsMatch(clip.name, "Rt|Right")) side = 1f;
                Match number = Regex.Match(clip.name, "\\d+");
                if (side == 0f || !number.Success) continue;

                _turnClips.Add(new KeyValuePair<int, float>(i, side * float.Parse(number.Value)));
            }
        }

        /// <summary>
        /// Here we add up how far the aim swung and how far the body turned since the last frame, so the gap between them keeps its direction
        /// even past 180 degrees. Whenever the plain short-way angle disagrees with it by anything other than whole turns, we pull it back in line.
        /// </summary>
        private void UpdateSwingGap()
        {
            Vector3 wanted = _facing.DesiredFacing;
            wanted.y = 0f;
            if (wanted.sqrMagnitude < 1e-4f) return;

            float aimYaw = Mathf.Atan2(wanted.x, wanted.z) * Mathf.Rad2Deg;
            float bodyYaw = transform.eulerAngles.y;
            float shortWay = Vector3.SignedAngle(FlatForward(), wanted.normalized, Vector3.up);

            if (!_swingReady)
            {
                _swingGap = shortWay;
                _swingReady = true;
            }
            else
            {
                _swingGap += Mathf.DeltaAngle(_lastAimYaw, aimYaw) - Mathf.DeltaAngle(_lastBodyYaw, bodyYaw);
                _swingGap = shortWay + 360f * Mathf.Round((_swingGap - shortWay) / 360f);
            }
            _lastAimYaw = aimYaw;
            _lastBodyYaw = bodyYaw;
        }

        /// <summary>
        /// Now we decide whether the character should step round on the spot. While one of those clips plays we leave it alone until it is
        /// nearly done, or until the player asks to move. When nothing is playing, we look at how far the aim is from the body, and if the
        /// character is standing in an idle and the gap is big enough, we play the turn clip that comes closest to that gap.
        /// </summary>
        private void UpdateTurnInPlace()
        {
            if (!_turnInPlace || _turnClips.Count == 0)
            {
                _turningInPlace = false;
                return;
            }

            // Every frame we keep the swing gap up to date, even while a turn clip is playing, so it is right when the turn ends.
            UpdateSwingGap();

            // A turn that is running ends near its last moments, and the normal search then takes over and settles into the idle.
            if (_turningInPlace)
            {
                // The turn also ends if it has run for longer than its clip, in case the clock never reaches the end.
                float clipLength = _database.Clips[_clip].Clip.length;
                float clipTime = CurrentLocalTime();
                bool nearlyDone = clipTime >= clipLength - _blendTime - 0.02f || Time.time - _turnStartTime > clipLength + 0.5f;

                // A movement key only cuts the turn short once the clip is far enough along, so the body has mostly turned by then.
                bool wantsToMove = _lastDesiredSpeed > 0.05f && clipTime >= clipLength * _turnCommitFraction;
                if (!nearlyDone && !wantsToMove) return;
                _turningInPlace = false;
                _searchTimer = _searchInterval;
                Debug.Log($"<color=lime>[MotionMatchingPlayer]</color> turn on the spot finished after {Time.time - _turnStartTime:F2}s, body is {Vector3.SignedAngle(FlatForward(), _facing.DesiredFacing, Vector3.up):F0} deg from the aim");
                return;
            }

            // Otherwise we only turn on the spot while standing in an idle with no key held.
            _turnStanding = _lastDesiredSpeed <= 0.05f && _measuredSpeed < 0.3f && _matcher.IsIdleClip(_clip);

            // The gap counts the way the mouse swung, so a swing past 180 degrees to the right turns right and not the short way round to the left.
            float error = _swingGap;
            _turnAimError = error;
            if (!_turnStanding || Mathf.Abs(error) < _turnInPlaceAngle) return;

            // We take the turn clip whose angle is closest to the gap, on the right side.
            int best = -1;
            float bestDifference = float.MaxValue;
            foreach (KeyValuePair<int, float> turn in _turnClips)
            {
                if (Mathf.Sign(turn.Value) != Mathf.Sign(error)) continue;
                float difference = Mathf.Abs(turn.Value - error);
                if (difference < bestDifference) { bestDifference = difference; best = turn.Key; }
            }
            if (best < 0) return;

            _activeBlendTime = _blendTime;
            string oldName = _database.Clips[_clip].Clip.name;
            BlendTo(best, 0f, false);
            _turningInPlace = true;
            _turnStartTime = Time.time;
            _lastClipSwitchTime = Time.time;
            _jumpCount++;
            Debug.Log($"<color=lime>[MotionMatchingPlayer]</color> {oldName} -> {_database.Clips[best].Clip.name} (turn on the spot, aim is {error:F0} deg off the body)");
        }

        /// <summary>
        /// Now we turn the body toward the facing the source asks for, at a limited speed. The clips' own rotation is tiny for
        /// walking and strafing, so this is what really aims the character, the same way a third-person shooter does it.
        /// </summary>
        private void TurnBodyToFacing(float dt, float speed)
        {
            if (speed <= 0f) return;
            Vector3 wanted = _facing.DesiredFacing;
            wanted.y = 0f;
            if (wanted.sqrMagnitude < 1e-4f) return;
            Quaternion target = Quaternion.LookRotation(wanted.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, target, speed * dt);
        }

        /// <summary>Other code can hand us its own facing source while the game runs. Passing null goes back to NPC mode.</summary>
        public void SetFacingProvider(IMotionFacingProvider provider)
        {
            _facing = provider;
        }

        /// <summary>
        /// Other code can change the idle while the game runs, for example a tired character or a drunk one.
        /// Passing null lets any idle be picked again, and the new idle takes over the next time we search.
        /// </summary>
        public void SetPreferredIdle(AnimationClip clip)
        {
            _idleClip = clip;
            if (_matcher != null) ApplyPreferredIdle();
        }

        /// <summary>We find the chosen idle in the database and hand its index to the matcher, with a warning when it can't work.</summary>
        private void ApplyPreferredIdle()
        {
            int index = -1;
            if (_idleClip != null)
            {
                // First we look the clip up in the database list.
                for (int i = 0; i < _database.Clips.Count; i++)
                {
                    if (_database.Clips[i].Clip == _idleClip) { index = i; break; }
                }

                // A clip that isn't in the database, or isn't a standing-still loop, can't be used, so we say so and carry on without a preference.
                if (index < 0)
                    Debug.LogWarning($"<color=yellow>[MotionMatchingPlayer]</color> The idle '{_idleClip.name}' is not in the Motion Database, so any idle may be picked.");
                else if (!_matcher.IsIdleClip(index))
                {
                    Debug.LogWarning($"<color=yellow>[MotionMatchingPlayer]</color> '{_idleClip.name}' is not a looping clip where the character stands still, so any idle may be picked. Check its Loop box in the database.");
                    index = -1;
                }
            }
            _matcher.SetPreferredIdle(index);
        }

        /// <summary>Other code (an AI brain, a NavMesh driver) can hand us its own intent provider while the game runs.</summary>
        public void SetIntentProvider(IMotionIntentProvider provider)
        {
            _intent = provider;
        }

        /// <summary>
        /// We ask the intent provider what it wants. With no provider, or with a zero direction or
        /// speed, we want to stand still and keep facing the way we face now.
        /// </summary>
        private void ReadWish(out Vector3 desiredDirection, out float desiredSpeed)
        {
            desiredDirection = FlatForward();
            desiredSpeed = 0f;
            if (_intent == null) return;

            // The provider's direction is flattened onto the ground, and a tiny one counts as "no direction".
            Vector3 wanted = _intent.DesiredDirection;
            wanted.y = 0f;
            if (wanted.sqrMagnitude < 0.0001f || _intent.DesiredSpeed <= 0f) return;

            desiredDirection = wanted.normalized;
            desiredSpeed = _intent.DesiredSpeed;
        }

        /// <summary>The way the character faces right now, flattened onto the ground.</summary>
        private Vector3 FlatForward()
        {
            Vector3 forward = transform.forward;
            forward.y = 0f;
            return forward.sqrMagnitude < 1e-6f ? Vector3.forward : forward.normalized;
        }

        /// <summary>We read how far into the current clip the playable has got, wrapping loops and clamping one-shots.</summary>
        private float CurrentLocalTime()
        {
            if (_current < 0 || !_slotActive[_current]) return 0f;
            float time = (float)_slotPlayable[_current].GetTime();
            MotionDatabase.ClipEntry entry = _database.Clips[_clip];
            float length = entry.Clip.length;
            return entry.Loop ? Mathf.Repeat(time, length) : Mathf.Min(time, length);
        }

        /// <summary>
        /// We start a clip at the given time in a free slot and make it the one we're heading for.
        /// Its weight starts at zero and grows in UpdateBlendWeights, while every older clip fades
        /// out. With instant set, the clip takes over completely at once (used for the very first clip).
        /// </summary>
        private void BlendTo(int clipIndex, float startTime, bool instant)
        {
            AnimationClip clip = _database.Clips[clipIndex].Clip;
            if (clip == null) return;

            // We find a free slot, make the clip's playable, plug it into the mixer at that slot, and set its start time.
            int slot = AcquireSlot();
            AnimationClipPlayable playable = AnimationClipPlayable.Create(_graph, clip);
            playable.SetTime(startTime);
            _graph.Connect(playable, 0, _mixer, slot);

            _slotPlayable[slot] = playable;
            _slotActive[slot] = true;
            _slotWeight[slot] = instant ? 1f : 0f;
            _mixer.SetInputWeight(slot, _slotWeight[slot]);

            // The very first clip has nothing to fade from, so every other slot is already empty.
            _current = slot;
            _clip = clipIndex;
        }

        /// <summary>We hand out an empty slot, and if all of them are busy we free the one fading out the most.</summary>
        private int AcquireSlot()
        {
            for (int i = 0; i < SlotCount; i++)
                if (!_slotActive[i]) return i;

            // Everything is busy, so we drop the quietest slot that isn't the current one.
            int victim = -1;
            float lowest = float.MaxValue;
            for (int i = 0; i < SlotCount; i++)
            {
                if (i == _current) continue;
                if (_slotWeight[i] < lowest) { lowest = _slotWeight[i]; victim = i; }
            }
            ReleaseSlot(victim);
            return victim;
        }

        /// <summary>We unplug a slot's clip from the mixer and destroy its playable.</summary>
        private void ReleaseSlot(int slot)
        {
            _graph.Disconnect(_mixer, slot);
            _slotPlayable[slot].Destroy();
            _slotActive[slot] = false;
            _slotWeight[slot] = 0f;
        }

        /// <summary>
        /// Here the crossfade moves one frame forward. Every older clip loses weight, the clip we're
        /// heading for gets whatever is left so the total always stays at one, and a slot that has
        /// faded all the way out is released.
        /// </summary>
        private void UpdateBlendWeights(float dt)
        {
            float length = _activeBlendTime > 0f ? _activeBlendTime : _blendTime;
            float fade = length <= 0f ? 1f : dt / length;
            float othersTotal = 0f;

            for (int i = 0; i < SlotCount; i++)
            {
                if (!_slotActive[i] || i == _current) continue;

                _slotWeight[i] = Mathf.Max(0f, _slotWeight[i] - fade);
                if (_slotWeight[i] <= 0.001f)
                {
                    ReleaseSlot(i);
                    continue;
                }
                // The old clip keeps a plain countdown in _slotWeight, and only the weight we hand to the mixer is eased.
                float shown = _easeBlend ? _slotWeight[i] * _slotWeight[i] * (3f - 2f * _slotWeight[i]) : _slotWeight[i];
                othersTotal += shown;
                _mixer.SetInputWeight(i, shown);
            }

            // The current clip takes up whatever weight the older clips have left.
            if (_current >= 0 && _slotActive[_current])
            {
                _slotWeight[_current] = Mathf.Clamp01(1f - othersTotal);
                _mixer.SetInputWeight(_current, _slotWeight[_current]);
            }
        }

        private void OnGUI()
        {
            if (!_showPanel || _database == null || _current < 0) return;

            // Now we gather everything worth knowing about this frame, so a misbehaving character can be diagnosed from one panel.
            string clipName = _database.Clips[_clip].Clip != null ? _database.Clips[_clip].Clip.name : "?";
            string intentName = _intent != null ? _intent.GetType().Name : "NONE (nobody supplies a wish)";
            string controllerName = _animator.runtimeAnimatorController != null ? _animator.runtimeAnimatorController.name : "none";
            float animatorSpeed = Time.deltaTime > 0f ? _animator.deltaPosition.magnitude / Time.deltaTime : 0f;

            // The facing and the wish are turned into compass angles (0 is world forward, positive is to the right), so a mismatch is easy to read.
            Vector3 facing = FlatForward();
            float facingYaw = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
            float wishYaw = Mathf.Atan2(_lastDesiredDirection.x, _lastDesiredDirection.z) * Mathf.Rad2Deg;
            float yawError = Mathf.DeltaAngle(facingYaw, wishYaw);

            // Then we list which mixer slots are in use and how much each one counts.
            string slots = "";
            for (int i = 0; i < SlotCount; i++)
                if (_slotActive[i]) slots += $"[{i}{(i == _current ? "*" : "")}:{_slotWeight[i]:F2}] ";

            string status =
                $"Playing: {clipName}\n" +
                $"Time: {CurrentLocalTime():F2}s   Cost: {_lastCost:F2}   Jumps: {_jumpCount}\n" +
                $"Wish: dir {_lastDesiredDirection.x:F2},{_lastDesiredDirection.z:F2}   speed {_lastDesiredSpeed:F2}\n" +
                $"Commanded: {_commandedSpeed:F2}   Measured: {_measuredSpeed:F2}   Animator delta: {animatorSpeed:F2} m/s\n" +
                $"Facing: {facingYaw:F0} deg   Wish: {wishYaw:F0} deg   Off by: {yawError:F0} deg\n" +
                $"Turn on the spot: {(_turnInPlace ? "on" : "off")}, {_turnClips.Count} clip(s), playing {(_turningInPlace ? "YES" : "no")}, standing {(_turnStanding ? "yes" : "no")}, aim gap {_turnAimError:F0} deg\n" +
                $"Gates: Turn {(_turnTagActive ? "ON" : "off")}   Stop {(_stopTagActive ? "ON" : "off")}   Strafe {(_strafeTagActive ? "ON" : "off")}\n" +
                $"Intent: {intentName}\n" +
                $"Root motion: {_animator.applyRootMotion}   Controller: {controllerName}\n" +
                $"Position: {transform.position.x:F2}, {transform.position.y:F2}, {transform.position.z:F2}\n" +
                $"Slots: {slots}";

            // Now we make the panel's look once: black text at a bigger size, on a soft white backing so it reads against any scene.
            if (_panelStyle == null)
            {
                _panelBackground = new Texture2D(1, 1);
                _panelBackground.SetPixel(0, 0, new Color(1f, 1f, 1f, 0.75f));
                _panelBackground.Apply();

                _panelStyle = new GUIStyle(GUI.skin.label);
                _panelStyle.fontSize = 20;
                _panelStyle.normal.textColor = Color.black;
                _panelStyle.padding = new RectOffset(10, 10, 8, 8);
            }

            // Then we draw the backing first and the text on top of it.
            Rect panel = new Rect(10f, 10f, 860f, 360f);
            GUI.DrawTexture(panel, _panelBackground);
            GUI.Label(panel, status, _panelStyle);
        }

        private void OnDrawGizmos()
        {
            // We draw the predicted future path as small spheres, predicted fresh every frame so they stay smooth.
            if (!_showPathGizmos) return;
            if (_desiredRaw == null || _database == null || !_database.IsBuilt || _database.Dimension != _desiredRaw.Length) return;
            if (_gizmoRaw == null || _gizmoRaw.Length != _database.Dimension) _gizmoRaw = new float[_database.Dimension];
            Vector3 heading = FlatForward();
            if (_facingModeNow)
                MotionTrajectoryPredictor.PredictStrafing(heading, _commandedSpeed, _lastDesiredDirection, _lastDesiredSpeed,
                    _acceleration, _database.TrajectoryTimes, _gizmoRaw);
            else
                MotionTrajectoryPredictor.Predict(heading, _commandedSpeed, _lastDesiredDirection, _lastDesiredSpeed,
                    _acceleration, _turnTime, _database.TrajectoryTimes, _gizmoRaw);

            Quaternion yaw = Quaternion.LookRotation(heading, Vector3.up);
            Gizmos.color = Color.cyan;
            for (int i = 0; i < _database.PointCount; i++)
            {
                int posIndex = MotionFeatureLayout.TrajectoryPositionStart + i * MotionFeatureLayout.FloatsPerTrajectoryPoint;
                Vector3 local = new Vector3(_gizmoRaw[posIndex], 0f, _gizmoRaw[posIndex + 1]);
                Gizmos.DrawSphere(transform.position + yaw * local, 0.08f);
            }
        }
    }
}
