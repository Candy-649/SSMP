using SSMP.Networking;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Fsm;

/// <summary>
/// Moves the character of another player smoothly between the positions their game sends: on from the last one at the
/// speed that came with it, until a position without a speed says that it stopped or none has come for too long, with
/// how far the next position puts it from there smoothed away rather than jumped, over a time that follows the round
/// trip.
/// </summary>
internal class PredictiveInterpolation : MonoBehaviour {
    #region Settings

    /// <summary>
    /// Squared distance threshold for valid prediction vs teleport.
    /// </summary>
    [Header("Prediction Limits")] [SerializeField]
    private float snapThresholdSq = 16.0f;

    /// <summary>
    /// Minimum squared speed to consider moving.
    /// </summary>
    [SerializeField] private float minPredictionSpeedSq = 0.001f;

    /// <summary>
    /// Maximum allowed speed for prediction to prevent explosions on lag spikes.
    /// </summary>
    [SerializeField] private float maxProjectedSpeed = 50.0f;

    [Header("RTT Adaptation")] [SerializeField]
    private bool enableRttAdaptation = true;

    [SerializeField] private float rttSmoothingSpeed = 3.0f; // How fast to transition between RTT tiers

    #endregion

    #region Going On By Itself

    /// <summary>
    /// How long a character goes on at full speed after its last position while nothing says that it stopped, in
    /// seconds.
    ///
    /// Positions come about sixty times a second, and a connection that drops some goes quiet for a tenth of a second
    /// or a quarter. Most things go on the way they were going for that long, and so the character does.
    /// </summary>
    private const float CoastFullSpeedTime = 0.25f;

    /// <summary>
    /// By when, after its last position, a character that is still told nothing has slowed to a stop, in seconds. From
    /// <see cref="CoastFullSpeedTime"/> to this its speed falls off evenly, so it doesn't stop dead.
    /// </summary>
    private const float CoastStopTime = 0.4f;

    /// <summary>
    /// The farthest a character goes on from its last position, in units. What turns out wrong of where it went is
    /// smoothed away when the next position comes, and much more than this would be a slide that anyone sees.
    /// </summary>
    private const float CoastMaxDistance = BigMoveDistance;

    /// <summary>
    /// After how long going on from a position a character looks out for walls, in seconds. As far as this it goes on
    /// as it always did, which positions sixty times a second seldom let it get far in; past it, it goes on by itself.
    /// </summary>
    private const float WallCheckAfter = 0.05f;

    /// <summary>
    /// How far short of a wall a character that goes on by itself stops, in units: where a character is placed is near
    /// the middle of its body, which reaches out about this far.
    /// </summary>
    private const float WallLookAhead = 0.3f;

    /// <summary>
    /// The layer of the ground and the walls (8).
    /// </summary>
    private const int TerrainMask = 1 << 8;

    /// <summary>
    /// A wall closer than this, in units, is one the character is inside of, and is no reason to stop.
    /// </summary>
    private const float InsideTerrain = 0.001f;

    #endregion

    #region RTT Tier Definitions

    // RTT thresholds (in milliseconds)
    private static readonly float[] RttThresholds = [20f, 50f, 100f, 180f];

    // Visual correction time per tier: LAN, Excellent, Good, Fair, Poor
    // Higher values = smoother but more latent visual corrections. No longer than a tenth of a second: the speed
    // comes with the position now, so what is left to correct is a frame's worth where the speed changes and what
    // uneven arrival adds, and a longer time only draws the character behind where it is.
    private static readonly float[] CorrectionTimes = [0.05f, 0.06f, 0.08f, 0.10f, 0.10f];

    #endregion

    #region State Variables

    // The last authoritative position received from the server (used for velocity calculation)
    private Vector3 _lastServerPosition;

    // Where the object is reckoned to be now: its last position, and as far on from there as it went by itself
    private Vector3 _logicalPosition;

    // How fast and which way its last position came with, which it goes on at
    private Vector3 _velocity;

    /// <summary>
    /// How fast and which way the object is seen to move, as its last position said, and slowing with it as it slows
    /// to a stop by itself.
    /// </summary>
    public Vector3 Velocity => _velocity * SpeedAfter(_reckoned);

    private float _timeSinceLastPacket;

    /// <summary>
    /// How long the object has gone on from its last position, in seconds.
    /// </summary>
    private float _reckoned;

    /// <summary>
    /// How far the object has gone on from its last position, in units.
    /// </summary>
    private float _reckonedDistance;

    /// <summary>
    /// When the positions of the object came, for whether it stopped without that being said.
    /// </summary>
    private PositionFlow _flow;

    /// <summary>
    /// Whether the object went on by itself through a quiet stretch since its last position, for the log.
    /// </summary>
    private bool _coasted;

    // Visual Offsets
    private Vector3 _visualOffset;
    private Vector3 _visualOffsetVelocity;

    private Transform _cachedTransform = null!;

    /// <summary>
    /// What watches how the character moves here (see Game.Client.MoveWatch), or null until it comes into the room.
    /// </summary>
    internal Game.Client.MoveWatch.FigureMoves? Moves;

    /// <summary>
    /// Whether the object was put straight where its positions have it since the last frame, for <see cref="Moves"/>.
    /// </summary>
    private bool _putStraight;
    private bool _predictionDisabled;
    private bool _isInitialized;
    private bool _hasNewServerData;

    // RTT-Adaptive values (smoothly interpolated)
    private float _adaptedCorrectionTime;
    private float _currentRtt;

    #endregion

    private void Awake() {
        // One-time: runs once when this object is first created for the pool
        EnsureTransformCached();
    }

    private void OnDisable() {
        // Container recycled to pool — discard old player's init state so
        // OnEnable takes the fresh-spawn path instead of snapping to stale data
        _isInitialized = false;
        _hasNewServerData = false;
        Moves = null;
    }

    private void OnEnable() {
        // Fresh spawn from pool — seed all state to match the position SpawnPlayer
        // set on the transform before activating, with clean defaults for prediction
        EnsureTransformCached();
        _lastServerPosition = _cachedTransform.position;
        _logicalPosition = _cachedTransform.position;
        _velocity = Vector3.zero;
        _visualOffset = Vector3.zero;
        _visualOffsetVelocity = Vector3.zero;
        _flow = default;
        TookPosition();

        // Initialize the adaptive value from the "Good" tier so the first few frames
        // after spawn match the tier system instead of arbitrary magic numbers.
        // AdaptToRTT will smoothly converge from here once real RTT data flows in.
        _adaptedCorrectionTime = CorrectionTimes[2];
        _currentRtt = RttThresholds[1];
    }

    /// <summary>
    /// Manually update interpolation. Call this from a centralized update loop.
    /// </summary>
    /// <param name="dt">The delta time for this frame.</param>
    public void ManualUpdate(float dt) {
        if (_predictionDisabled) return;

        // Skip integration until the first authoritative packet arrives. Without
        // this guard, a freshly-recycled container would run extrapolation
        // against its seed position before the server has confirmed anything.
        if (!_hasNewServerData) return;

        _timeSinceLastPacket += dt;
        TellWhatQuietStretchesDid();

        // 1. Going on from the last position. Its game says that it stopped with a position that has no speed, so
        // this only ends by itself when none of those came although the connection carried other things all the while
        if (_velocity.x != 0f || _velocity.y != 0f || _velocity.z != 0f) {
            var flowing = LinkWatch.Flowing;
            if (_flow.Stopped(LinkWatch.Now, LinkWatch.ReturnedAt, flowing)) {
                // Where it got to: what it did meanwhile is in positions still to come
                _velocity = Vector3.zero;
            } else {
                GoOn(dt, flowing);
            }
        }

        // 2. Smooth Visual Offsets - Padé Approximation for performance
        if (_visualOffset.x != 0f || _visualOffset.y != 0f || _visualOffset.z != 0f) {
            var omega = 2f / _adaptedCorrectionTime;
            var x = omega * dt;
            var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);

            _visualOffset.x = (_visualOffset.x + _visualOffsetVelocity.x * dt) * exp;
            _visualOffset.y = (_visualOffset.y + _visualOffsetVelocity.y * dt) * exp;
            _visualOffset.z = (_visualOffset.z + _visualOffsetVelocity.z * dt) * exp;

            _visualOffsetVelocity.x = (_visualOffsetVelocity.x - omega * _visualOffset.x) * exp;
            _visualOffsetVelocity.y = (_visualOffsetVelocity.y - omega * _visualOffset.y) * exp;
            _visualOffsetVelocity.z = (_visualOffsetVelocity.z - omega * _visualOffset.z) * exp;
        }

        // 3. Apply Final State - direct position set
        var applied = new Vector3(
            _logicalPosition.x + _visualOffset.x,
            _logicalPosition.y + _visualOffset.y,
            _logicalPosition.z + _visualOffset.z
        );

        // As far as its own speed takes it in this frame is no jump, however long the frame was
        SayItMovedALongWay(
            "what it was predicted to be doing", _cachedTransform.position, applied, Velocity.magnitude * dt
        );

        _cachedTransform.position = applied;
        Moves?.Frame(applied, _lastServerPosition, _logicalPosition - _lastServerPosition, _visualOffset, _putStraight);
        _putStraight = false;
    }

    /// <summary>
    /// Takes the object on from where it is reckoned to be by one frame, the way its positions showed it going: at
    /// full speed at first, then slowing to a stop (<see cref="CoastFullSpeedTime"/>, <see cref="CoastStopTime"/>),
    /// no further than <see cref="CoastMaxDistance"/> from its last position, and not on into a wall.
    /// </summary>
    /// <param name="dt">The length of the frame.</param>
    /// <param name="flowing">Whether the connection carries what the other games send, for the log.</param>
    private void GoOn(float dt, bool flowing) {
        var from = _reckoned;
        var to = from + dt;
        _reckoned = to;

        var step = _velocity * (GoneOnAfter(to) - GoneOnAfter(from));
        var length = step.magnitude;
        var stoppedBy = to >= CoastStopTime ? StopCause.Time : StopCause.None;

        // No further than the limit in all
        var left = CoastMaxDistance - _reckonedDistance;
        if (length >= left) {
            step = left > 0f && length > 0f ? step * (left / length) : Vector3.zero;
            length = Mathf.Max(left, 0f);
            stoppedBy = StopCause.Distance;
        }

        // And not into a wall, once it goes on by itself
        if (to > WallCheckAfter) {
            var flatLength = Mathf.Sqrt(step.x * step.x + step.y * step.y);
            if (flatLength > 0f) {
                var direction = new Vector2(step.x / flatLength, step.y / flatLength);
                if (Helper.Raycast2DHit(
                        new Vector2(_logicalPosition.x, _logicalPosition.y), direction, flatLength + WallLookAhead,
                        TerrainMask, out var hit
                    ) && hit.distance > InsideTerrain) {
                    var free = Mathf.Max(0f, hit.distance - WallLookAhead);
                    if (free < flatLength) {
                        var kept = free / flatLength;
                        step *= kept;
                        length *= kept;
                        stoppedBy = StopCause.Wall;
                    }
                }
            }
        }

        _logicalPosition += step;
        _reckonedDistance += length;

        // For the log: on further than positions every 17 ms would have let it go, while the connection was quiet
        if (!_coasted && to > CoastCountsAfter && !flowing) {
            _coasted = true;
            _quietCoasts++;
        }

        if (_coasted) {
            _quietLongestCoast = Mathf.Max(_quietLongestCoast, to);
            _quietFarthestCoast = Mathf.Max(_quietFarthestCoast, _reckonedDistance);
        }

        if (stoppedBy == StopCause.None) {
            return;
        }

        _velocity = Vector3.zero;
        if (!_coasted) {
            return;
        }

        switch (stoppedBy) {
            case StopCause.Time:
                _quietStoppedByTime++;
                break;
            case StopCause.Distance:
                _quietStoppedByDistance++;
                break;
            case StopCause.Wall:
                _quietStoppedByWall++;
                break;
        }
    }

    /// <summary>
    /// How far, in seconds at full speed, an object has gone on after the given time from its last position: all of
    /// it at first, then less and less until it stands.
    /// </summary>
    /// <param name="time">The time since its last position, in seconds.</param>
    private static float GoneOnAfter(float time) {
        const float slowing = CoastStopTime - CoastFullSpeedTime;
        if (time <= CoastFullSpeedTime) {
            return time;
        }

        if (time >= CoastStopTime) {
            return CoastFullSpeedTime + slowing * 0.5f;
        }

        var slowed = time - CoastFullSpeedTime;
        return CoastFullSpeedTime + slowed - slowed * slowed / (2f * slowing);
    }

    /// <summary>
    /// How much of its speed an object that goes on by itself still has after the given time from its last position.
    /// </summary>
    /// <param name="time">The time since its last position, in seconds.</param>
    private static float SpeedAfter(float time) {
        if (time <= CoastFullSpeedTime) {
            return 1f;
        }

        return time >= CoastStopTime ? 0f : (CoastStopTime - time) / (CoastStopTime - CoastFullSpeedTime);
    }

    /// <summary>
    /// Starts the reckoning of how far the object goes on afresh, from a position that was just taken.
    /// </summary>
    private void TookPosition() {
        _flow.Took(LinkWatch.Now, _velocity.x != 0f || _velocity.y != 0f || _velocity.z != 0f);
        _reckoned = 0f;
        _reckonedDistance = 0f;
        _timeSinceLastPacket = 0f;
        _coasted = false;
    }

    /// <summary>
    /// Takes the next position that came.
    /// </summary>
    /// <param name="newPos">The position.</param>
    /// <param name="velocity">
    /// How fast the object was going there in its own game, in units a second, or zero where it stands. It goes on at
    /// this as it is: a speed worked out here from two positions and the time between their arrivals came out too slow
    /// or too fast with every packet that was held up, lost or sent ahead of its time.
    /// </param>
    public void SetNewPosition(Vector3 newPos, Vector3 velocity) {
        EnsureTransformCached();

        _hasNewServerData = true;

        // 1. Initialization Safety
        if (!_isInitialized || _predictionDisabled) {
            _isInitialized = true;
            ForceSnap(newPos);
            return;
        }

        // 2. Snap / Teleport Check
        // Compare against logical position to detect large prediction errors
        var snaps = (newPos - _logicalPosition).sqrMagnitude > snapThresholdSq;
        NoteWhereItCameTo(newPos, snaps);
        if (snaps) {
            ForceSnap(newPos);
            return;
        }

        // 3. Visual Offset Calculation (Continuity Logic)
        // Maintain visual continuity: VisualPos = LogicalPos + Offset.
        // NewOffset = OldVisualPos - NewLogicalPos (which will be newPos)
        // This ensures the object doesn't visually jump when logical position updates.
        _visualOffset = _cachedTransform.position - newPos;

        // FIX: Dampen velocity slightly on new packet to reduce oscillation from SmoothDamp
        _visualOffsetVelocity *= 0.9f;

        // 4. Velocity. One without a speed is the object standing there: it stops at once, and what it went on past
        // the position is smoothed away with the rest
        var speedSq = velocity.sqrMagnitude;
        if (speedSq < minPredictionSpeedSq) {
            velocity = Vector3.zero;
        } else if (speedSq > maxProjectedSpeed * maxProjectedSpeed) {
            // Clamp velocity to prevent physics explosions on lag spikes
            velocity *= maxProjectedSpeed / Mathf.Sqrt(speedSq);
        }

        _velocity = velocity;

        // 5. Commit State
        _lastServerPosition = newPos;
        // Snap logical position to authoritative state
        _logicalPosition = newPos;
        TookPosition();
    }

    /// <summary>
    /// How far something may be moved in one go before it is worth writing down, in units.
    ///
    /// About the width of a player. Below that nobody can see a jump at all; above it, it is the thing being
    /// reported as an enemy appearing somewhere it is not.
    /// </summary>
    private const float BigMoveDistance = 1.5f;

    /// <summary>
    /// The shortest time between two lines about the same object, in seconds, so that one thing moving badly for a
    /// second cannot fill the log.
    /// </summary>
    private const float BigMoveLogInterval = 0.5f;

    /// <summary>
    /// When this object may next say that it was moved a long way.
    /// </summary>
    private float _nextBigMoveLogTime;

    /// <summary>
    /// Writes down that this object was moved further in one go than anyone could miss, and what did it.
    ///
    /// Here because nothing else can see it. A character that appears on the wrong side of a creature for three frames
    /// and is back before anyone can look leaves no trace at all: the only wrong thing about it was where it was
    /// standing, which nothing writes down. This does.
    /// </summary>
    /// <param name="what">What moved it.</param>
    /// <param name="from">Where it was.</param>
    /// <param name="to">Where it was put.</param>
    /// <param name="explained">How much of the way its own speed accounts for.</param>
    private void SayItMovedALongWay(string what, Vector3 from, Vector3 to, float explained = 0f) {
        var distance = (to - from).magnitude;
        if (distance - explained < BigMoveDistance || Time.unscaledTime < _nextBigMoveLogTime) {
            return;
        }

        _nextBigMoveLogTime = Time.unscaledTime + BigMoveLogInterval;

        Logger.Info(
            $"{name} was moved {distance:0.00} by {what}, from ({from.x:0.00}, {from.y:0.00}) to " +
            $"({to.x:0.00}, {to.y:0.00}); it was going ({_velocity.x:0.0}, {_velocity.y:0.0}) and the last position " +
            $"of it arrived {_timeSinceLastPacket * 1000f:0} ms ago"
        );
    }

    /// <summary>
    /// Forces the position to the given position.
    /// </summary>
    /// <param name="position">Vector3 containing the position to snap to.</param>
    private void ForceSnap(Vector3 position) {
        EnsureTransformCached();

        SayItMovedALongWay("being put straight there", _cachedTransform.position, position);

        _lastServerPosition = position;
        _logicalPosition = position;

        _velocity = Vector3.zero;
        _visualOffset = Vector3.zero;
        _visualOffsetVelocity = Vector3.zero;

        TookPosition();

        _cachedTransform.position = position;
        _putStraight = true;
    }

    /// <summary>
    /// Sets whether prediction should be enabled.
    /// </summary>
    /// <param name="shouldEnable">True if prediction should be enabled, otherwise false.</param>
    public void SetPredictionEnabled(bool shouldEnable) {
        EnsureTransformCached();
        _predictionDisabled = !shouldEnable;
        if (_predictionDisabled) {
            ForceSnap(_cachedTransform.position);
        }
    }

    /// <summary>
    /// Helper to prevent NullRef if called before Awake.
    /// </summary>
    private void EnsureTransformCached() {
        if (_cachedTransform == null) _cachedTransform = transform;
    }

    /// <summary>
    /// Adapts the time over which what a new position corrects is smoothed away to the measured RTT: longer for a
    /// longer round trip, whose positions come less evenly.
    /// Call this whenever you measure/update the client's RTT.
    /// </summary>
    /// <param name="rttMs">Round-trip time in milliseconds</param>
    public void AdaptToRTT(float rttMs) {
        if (!enableRttAdaptation) return;

        // Smooth the RTT transition to prevent jarring changes
        _currentRtt = Mathf.Lerp(_currentRtt, rttMs, Time.deltaTime * rttSmoothingSpeed);

        // Smoothly transition toward the value for the current RTT
        var targetCorrectionTime = InterpolateValueForRtt(_currentRtt, CorrectionTimes);
        _adaptedCorrectionTime = Mathf.Lerp(
            _adaptedCorrectionTime, targetCorrectionTime, Time.deltaTime * rttSmoothingSpeed
        );
    }

    /// <summary>
    /// Interpolates a value from the tier arrays based on RTT.
    /// </summary>
    private static float InterpolateValueForRtt(float rtt, float[] tierValues) {
        // Below minimum threshold - use LAN tier
        if (rtt <= RttThresholds[0]) {
            return tierValues[0];
        }

        // Find which tier range we're in and interpolate
        for (var i = 0; i < RttThresholds.Length; i++) {
            if (rtt <= RttThresholds[i]) {
                var prevThreshold = (i == 0) ? 0f : RttThresholds[i - 1];
                var t = Mathf.InverseLerp(prevThreshold, RttThresholds[i], rtt);
                return Mathf.Lerp(tierValues[i], tierValues[i + 1], t);
            }
        }

        // Above maximum threshold - use Poor tier
        return tierValues[^1];
    }

    #region What Quiet Stretches Did, For The Log

    /// <summary>
    /// Why an object that went on by itself stopped.
    /// </summary>
    private enum StopCause {
        None,
        Time,
        Distance,
        Wall
    }

    /// <summary>
    /// After how long going on from its last position an object counts as having gone on by itself through a quiet
    /// stretch, for the log, in seconds: past what positions every 17 ms leave to the smoothing.
    /// </summary>
    private const float CoastCountsAfter = 0.06f;

    /// <summary>
    /// How long after the connection came back from going quiet what the copies did is written down, in seconds: by
    /// then the positions that came after it have corrected them.
    /// </summary>
    private const double TellAfter = 0.5;

    private static int _quietCoasts;
    private static float _quietLongestCoast;
    private static float _quietFarthestCoast;
    private static int _quietStoppedByTime;
    private static int _quietStoppedByDistance;
    private static int _quietStoppedByWall;
    private static float _quietLargestCorrection;
    private static int _quietSnaps;

    /// <summary>
    /// The quiet stretches through which nothing went on by itself, since the last line.
    /// </summary>
    private static int _quietStretchesUntold;

    /// <summary>
    /// The <see cref="LinkWatch.Returns"/> that the log has been told about.
    /// </summary>
    private static int _toldReturns;

    /// <summary>
    /// The frame in which <see cref="TellWhatQuietStretchesDid"/> last looked, so it looks once a frame.
    /// </summary>
    private static int _toldFrame = -1;

    /// <summary>
    /// Notes how far from where it went on to by itself the object's next position put it.
    /// </summary>
    /// <param name="newPos">The position.</param>
    /// <param name="snapped">Whether the object is put straight there.</param>
    private void NoteWhereItCameTo(Vector3 newPos, bool snapped) {
        if (!_coasted) {
            return;
        }

        _coasted = false;
        _quietLargestCorrection = Mathf.Max(_quietLargestCorrection, (_cachedTransform.position - newPos).magnitude);
        if (snapped) {
            _quietSnaps++;
        }
    }

    /// <summary>
    /// Writes one line on the quiet stretches since the last line, once the connection has been back for a moment:
    /// how long they were, how many times a copy went on by itself through them, for how long and how far, what
    /// stopped it, and how far off that was by the positions that came after.
    /// </summary>
    private static void TellWhatQuietStretchesDid() {
        var frame = Time.frameCount;
        if (frame == _toldFrame) {
            return;
        }

        _toldFrame = frame;
        if (LinkWatch.Returns == _toldReturns || LinkWatch.SecondsSinceReturn < TellAfter) {
            return;
        }

        _toldReturns = LinkWatch.Returns;
        LinkWatch.TakeQuietStretches(out var stretches, out var longestMs);
        if (_quietCoasts == 0) {
            _quietStretchesUntold += stretches;
            return;
        }

        var before = _quietStretchesUntold > 0
            ? $"; before these, {_quietStretchesUntold} quiet stretch(es) through which nothing went on by itself"
            : "";
        Logger.Info(
            $"[Smoothing] {stretches} quiet stretch(es) in what comes from " +
            $"{(LinkWatch.Hosting ? "the other players" : "the server")}, the longest {longestMs} ms: a copy went " +
            $"on by itself {_quietCoasts} time(s), for up to {_quietLongestCoast:0.00} s and " +
            $"{_quietFarthestCoast:0.00} units; stopped by the time limit {_quietStoppedByTime}, by the distance " +
            $"limit {_quietStoppedByDistance}, by a wall {_quietStoppedByWall}; the largest correction after was " +
            $"{_quietLargestCorrection:0.00} units, {_quietSnaps} put straight there{before}"
        );

        _quietCoasts = 0;
        _quietLongestCoast = 0f;
        _quietFarthestCoast = 0f;
        _quietStoppedByTime = 0;
        _quietStoppedByDistance = 0;
        _quietStoppedByWall = 0;
        _quietLargestCorrection = 0f;
        _quietSnaps = 0;
        _quietStretchesUntold = 0;
    }

    #endregion
}
