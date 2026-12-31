using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Contains multiplayer-aware player detection patches for enemy AI and PlayMaker actions.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// AlertRange line-of-sight mode value that uses the alert range object's own transform as the sight origin.
    /// </summary>
    private const int AlertRangeLineOfSightSelf = 1;

    /// <summary>
    /// AlertRange line-of-sight mode value that uses the alert range object's parent or initial parent as the sight origin.
    /// </summary>
    private const int AlertRangeLineOfSightParent = 2;

    /// <summary>
    /// Unity layer mask used for terrain obstruction checks during enemy line-of-sight tests.
    /// </summary>
    private const int TerrainLayerMask = 256;

    /// <summary>
    /// Reflected private field storing the AlertRange line-of-sight mode.
    /// </summary>
    private static readonly FieldInfo? AlertRangeLineOfSightField =
        typeof(AlertRange).GetField("lineOfSight", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing the original parent transform used by AlertRange line-of-sight checks.
    /// </summary>
    private static readonly FieldInfo? AlertRangeInitialParentField =
        typeof(AlertRange).GetField("initialParent", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing the alert ranges tracked by a LineOfSightDetector.
    /// </summary>
    private static readonly FieldInfo? LineOfSightDetectorAlertRangesField =
        typeof(LineOfSightDetector).GetField("alertRanges", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing whether a LineOfSightDetector can currently see the hero.
    /// </summary>
    private static readonly FieldInfo? LineOfSightDetectorCanSeeHeroField =
        typeof(LineOfSightDetector).GetField("canSeeHero", InstanceNonPublicFlags);

    /// <summary>
    /// The creature whose state machine asks a range through CheckAlertRange right now, or null. A range of the world
    /// that a creature asks about is asked about the player it goes after (see AnswerWhetherAPlayerIsInAlertRange).
    /// </summary>
    private static GameObject? _askingCreature;

    /// <summary>
    /// The state in which that creature only lies in wait there for a player to come into the range (see
    /// <see cref="LiesInWait"/>), or null.
    /// </summary>
    private static HutongGames.PlayMaker.FsmState? _askingInWait;

    /// <summary>
    /// Whether that creature asks the range for the first time in its state, or found nobody there as it asked last.
    /// </summary>
    private static bool _askingAnew;

    /// <summary>
    /// Alert range name fragments that identify ranges which may validate an existing approved target,
    /// but must not acquire or switch to a new target.
    /// </summary>
    private static readonly string[] NonAcquiringAlertRangeNameParts = [
        "Chomp",
        "Unalert",
        "Hit"
    ];

    /// <summary>
    /// Cache mapping AlertRange instances to their non-acquiring status to avoid native string name allocations.
    /// </summary>
    private static readonly ConditionalWeakTable<AlertRange, BoxedBool> NonAcquiringAlertRanges = [];

    /// <summary>
    /// What was worked out about one alert range, and the parent it hung under when that was worked out.
    /// </summary>
    private sealed class EnemyAlertRangeNote {
        /// <summary>
        /// The parent the range hung under at the time.
        /// </summary>
        public Transform? Parent;

        /// <summary>
        /// Whether something that could be fought was above it then.
        /// </summary>
        public bool BelongsToAnEnemy;

        /// <summary>
        /// When the creature last asked it whether a player was in it (see IsNoticedBy).
        /// </summary>
        public float AskedAt = float.NegativeInfinity;

        /// <summary>
        /// Whether it is about the player of this game alone (see IsAboutTheLocalPlayer), or null while that is not
        /// worked out yet.
        /// </summary>
        public bool? AboutTheLocalPlayer;

        /// <summary>
        /// When that is next worked out, while a state machine there has not started yet.
        /// </summary>
        public float LocalPlayerRetryAt = float.NegativeInfinity;

        /// <summary>
        /// Whether it is in a thing that each player has to themselves (see PersonalPlaces.IsThingPart), or null while
        /// that is not worked out yet.
        /// </summary>
        public bool? InPersonalThing;
    }

    /// <summary>
    /// Which alert ranges hang off something that can be fought, kept so the walk up the parents happens once per
    /// parent rather than every frame.
    /// </summary>
    private static readonly ConditionalWeakTable<AlertRange, EnemyAlertRangeNote> EnemyAlertRanges = [];

    /// <summary>
    /// Cache mapping AlertRange instances to their CachedCollider to avoid frame-by-frame GetComponent allocations.
    /// Uses ConditionalWeakTable to prevent memory leaks from keeping alive AlertRange instances that should be GC'ed.
    /// </summary>
    private static readonly ConditionalWeakTable<Component, CachedCollider> RangeColliderCache = [];

    /// <summary>
    /// Cache mapping player GameObjects to their CachedPlayerInfo to avoid frame-by-frame native calls.
    /// Uses ConditionalWeakTable to prevent memory leaks from keeping alive player GameObjects.
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, CachedPlayerInfo> PlayerInfoCache = [];

    /// <summary>
    /// Registers detection-specific hooks.
    /// </summary>
    private void RegisterDetectionHooks() {
        _hooks.Add(typeof(GetHero), "OnEnter", OnGetHeroOnEnter);
        _hooks.Add(typeof(AlertRange), "IsHeroInRange", OnAlertRangeIsHeroInRange);
        _hooks.Add(typeof(AlertRange), "GetUnalertTime", OnAlertRangeGetUnalertTime);
        _hooks.Add(typeof(LineOfSightDetector), "Update", OnLineOfSightDetectorUpdate);
        _hooks.Add(typeof(CheckAlertRange), "Apply", OnCheckAlertRangeApply);
    }

    /// <summary>
    /// Overrides the PlayMaker <see cref="GetHero"/> action to resolve the enemy-approved tracked player when possible.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The action instance being executed.</param>
    private static void OnGetHeroOnEnter(Action<GetHero> orig, GetHero self) {
        if (self.storeResult == null) {
            orig(self);
            return;
        }

        var requester = self.Fsm?.GameObject;
        if (requester != null && requester.GetComponentInParent<HealthManager>() != null) {
            // Whom it goes after, by the one rule for every creature, as it asks where the player is (see LookAsItAims)
            LookAsItAims(self.Fsm?.FsmComponent);
            var approvedTarget = GetFsmActionTarget(requester);
            if (approvedTarget == null) {
                orig(self);
                return;
            }

            self.storeResult.Value = approvedTarget;
            self.Finish();
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Replaces the hero-only alert-range check with tracked-player evaluation scoped to this alert range.
    /// </summary>
    /// <param name="orig">The game's own check, which sees the player of this game alone.</param>
    /// <param name="self">The alert range being queried.</param>
    /// <returns>True when the relevant tracked player is inside this alert range and visible; otherwise false.</returns>
    private static bool OnAlertRangeIsHeroInRange(Func<AlertRange, bool> orig, AlertRange self) {
        // A range about the player of this game alone answers as in a game with one player, also while a hit or touch
        // of the partner is replayed: what its state machine does next, it does to this game's player
        if (IsAboutTheLocalPlayer(self)) {
            return orig(self);
        }

        // A creature that reads of the player what is known of every player asks its ranges about the player it reads
        // (see ReadPlayerOf), which is somebody near it
        if (HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm is { } reading && ReadPlayerOf(reading) is { } read) {
            return IsValidTargetForAlertRange(self, read);
        }

        // So does a range that a state machine asks which each game runs by itself for its own player, of a creature
        // that every game runs by itself (see Entity.OwnCreatures.RunsInEachGame): the pale stag of the lilies keeps
        // the nail off itself while the player stands under it, high up, and the conductor of the ward keeps blows
        // from above off its head while the player stands over it. Asked about the player that the creature goes
        // after, the stag kept off the nail of a player beside it while the other stood under it
        if (HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm?.FsmComponent is { } asker &&
            Entity.OwnCreatures.RunsInEachGame(asker)) {
            return orig(self);
        }

        // A thing that sends creatures at the players in its ranges asks about the player whom this game sends at (see
        // AnswerForSender)
        if (GetEnemyTargetOwner(self.gameObject) is { } thing && SenderOf(thing) is { } sender &&
            LocalPlayerObject() is { } local) {
            return AnswerForSender(sender, self, local);
        }

        // A hit or touch of the partner that is being replayed goes by what the range said in their game when they
        // struck
        if (Save.CoopHits.TryGetReplayedInRange(self, out var replayed)) {
            return replayed;
        }

        // A piece of the world that looks at a strike of this game's player asks about that player alone, as in a game
        // with one player. A vine that is cut from one side only calls a strike off while somebody stands in the room
        // behind it, and the partner standing anywhere in that room called off every strike of the player in front of
        // it, who could cut it only once the partner came up to it (the user, 10-30). What the range says here goes to
        // the partner with the strike, and their replay goes by it. The end of a passage of dropping boxes keeps to the
        // way that it is set for (see TryAnswerBoxPassageEnd), whoever asks.
        if (Save.Blow.IsLocalPlayers && !BelongsToAnEnemy(self) && !IsBoxPassageEnd(self)) {
            return orig(self);
        }

        var answer = AnswerWhetherAPlayerIsInAlertRange(self);

        // Said out loud when the answer is no while somebody is plainly standing there and can be seen, because
        // that is the whole of this going wrong and it leaves nothing else behind: whatever asked simply carries on
        // as though the room were empty. One line every few seconds is enough to catch it, and working out whether
        // to write one costs as much as answering the question, so it is only worked out that often.
        // A range at an end of a passage of dropping boxes says nobody is there, while a player waits in it, whenever
        // its order is set for the other side (see IsBoxPassageEnd)
        if (!answer && self != null && Time.unscaledTime >= _nextBlindRangeLogTime && !IsBoxPassageEnd(self)) {
            var inside = GetNearestPlayerInsideAlertRange(self);
            if (inside != null && HasLineOfSightToAlertRangeTarget(self, inside)) {
                _nextBlindRangeLogTime = Time.unscaledTime + BlindRangeLogInterval;

                var owner = GetEnemyTargetOwner(self.gameObject);
                var approved = owner == null ? null : GetApprovedEnemyTarget(owner);
                SSMP.Logging.Logger.Info(
                    $"'{self.name}' under '{(self.transform.parent == null ? "nothing" : self.transform.parent.name)}' " +
                    $"said nobody was there while {inside.name} stood in it and could be seen: belongs to an enemy " +
                    $"{BelongsToAnEnemy(self)}, may pick a target {CanAcquireMultiplayerTarget(self)}, owner " +
                    $"'{(owner == null ? "none" : owner.name)}', already going after " +
                    $"'{(approved == null ? "nobody" : approved.name)}'"
                );
            }
        }

        return answer;
    }

    /// <summary>
    /// Has a range of a piece of the world, or of a person in it, say how long none of the players has been in it, as
    /// it says whether one of them is. The game counts that for its own player: the mushroom that comes out of the
    /// ground at a song would go back in here while the partner stands beside it.
    /// </summary>
    private static float OnAlertRangeGetUnalertTime(Func<AlertRange, float> orig, AlertRange self) {
        if (!BelongsToAnEnemy(self) && self.IsHeroInRange()) {
            self.unalertTimer = 0f;
        }

        return orig(self);
    }

    /// <summary>
    /// How long to leave between lines about a range that says nobody is there while somebody is.
    /// </summary>
    private const float BlindRangeLogInterval = 3f;

    /// <summary>
    /// When the next line about a range that says nobody is there may be written.
    /// </summary>
    private static float _nextBlindRangeLogTime;

    /// <summary>
    /// Notes the creature whose state machine asks a range through CheckAlertRange while it asks.
    /// </summary>
    /// <param name="orig">The game's own check.</param>
    /// <param name="self">The action that asks.</param>
    /// <param name="first">Whether it is the first time in its state.</param>
    private static void OnCheckAlertRangeApply(Action<CheckAlertRange, bool> orig, CheckAlertRange self, bool first) {
        var owner = self.Fsm?.GameObject is { } asker ? GetEnemyTargetOwner(asker) : null;
        var before = (_askingCreature, _askingInWait, _askingAnew);
        _askingCreature = owner != null && owner.GetComponent<HealthManager>() != null ? owner : null;
        _askingInWait = LiesInWait(self) ? self.State : null;
        _askingAnew = first || !self.isCurrentlyInRange;
        try {
            orig(self, first);
        } finally {
            (_askingCreature, _askingInWait, _askingAnew) = before;
        }
    }

    /// <summary>
    /// Whether a state machine does nothing in its state but wait for a player to come into the range that it asks
    /// there: that is the one way out of the state.
    /// </summary>
    /// <param name="ask">The action that asks.</param>
    private static bool LiesInWait(CheckAlertRange ask) {
        return ask.everyFrame && ask.State?.Transitions is [{ } way] && way.EventName == ask.InRangeEvent?.Name;
    }

    /// <summary>
    /// Works out whether the player an alert range is about is inside it.
    /// </summary>
    /// <param name="self">The alert range being queried.</param>
    /// <returns>True when the relevant tracked player is inside this alert range and visible; otherwise false.</returns>
    private static bool AnswerWhetherAPlayerIsInAlertRange(AlertRange self) {
        // A thing put out to go after a player by itself asks about the player it goes after alone once it chases them,
        // as a creature does (Save.CoopHits.Chasers, D107); before that its ranges are those of a piece of the world
        if (Save.ThrownThings.TryGetMark(self.gameObject, out var thrown) && thrown.Chasing) {
            return IsValidTargetForAlertRange(self, thrown.Target);
        }

        // A range with nothing that can be fought above it is not asking which of two players something should chase.
        // It is a piece of the world - a barrel holding a trapped creature, a gate, a platform - asking whether anybody
        // is standing there, and either player is an answer to that. Sent down the path below it was told "nobody"
        // instead, every time and on both machines, because nothing ever approves a target for something that is not an
        // enemy. That is silent: the swing lands, the state machine asks whether anyone is near enough to be worth
        // opening for, hears no, and slides back to where it started leaving no mark. A range at an end of a passage of
        // dropping boxes goes by the side that its order is set for (see TryAnswerBoxPassageEnd). A range of the world
        // that a creature asks about is asked about the player it goes after, as its own ranges are (see KeptTarget). A
        // boss asks such a range whether the player it goes after hides from it above or beside its arena, and while
        // the partner stood anywhere up there it went to look for a hiding player and charged through the arena from
        // wall to wall, past the player who fought it on the floor (the user, 11-15). One by which a creature lies in
        // wait is asked about whoever stands in it (see AnswerInWait)
        if (!BelongsToAnEnemy(self)) {
            if (_askingCreature is { } creature) {
                if (_askingInWait is { } wait && MayTurnNow(creature)) {
                    return AnswerInWait(creature, self, wait, _askingAnew);
                }

                if ((KeptTarget(creature) ?? GetApprovedEnemyTarget(creature)) is { } target) {
                    return IsValidTargetForAlertRange(self, target);
                }
            }

            return TryAnswerBoxPassageEnd(self, out var bySide) ? bySide : IsAnyPlayerInsideAlertRange(self);
        }

        if (EnemyAlertRanges.TryGetValue(self, out var note)) {
            note.AskedAt = Time.unscaledTime;
        }

        var owner = GetEnemyTargetOwner(self.gameObject);
        if (owner == null) {
            return false;
        }

        var approvedTarget = GetApprovedEnemyTarget(owner);
        var turns = TurnsOf(owner);

        if (!CanAcquireMultiplayerTarget(self)) {
            var inside = IsValidTargetForAlertRange(self, StrikerFelt() ?? approvedTarget);
            NoteRangeAnswer(turns, inside);
            return inside;
        }

        // The one rule for every creature, whatever asks (see KeptTarget): while it keeps going after a player, each of
        // its ranges asks about them alone, with the other player standing nearer or not, and it turns from them by its
        // roll, once it no longer keeps them, or once its hold is over and the range finds the other player inside
        // while the one it keeps stands outside it (see MayTurnToOneInside)
        if (KeptTarget(owner) is { } kept) {
            var keptInside = IsValidTargetForAlertRange(self, kept);
            if (!keptInside && MayTurnToOneInside(owner)) {
                var inside = GetNearestPlayerInsideAlertRange(self, kept);
                if (inside != null && HasLineOfSightToAlertRangeTarget(self, inside)) {
                    TurnToOneInside(owner, kept, inside, self.name);
                    NoteRangeAnswer(TurnsOf(owner), true);
                    return true;
                }
            }

            NoteRangeAnswer(TurnsOf(owner), keptInside);
            return keptInside;
        }

        var approvedTargetIsValid = IsValidTargetForAlertRange(self, approvedTarget);
        NoteRangeAnswer(TurnsOf(owner), approvedTargetIsValid);

        // Nobody it keeps going after: the nearest player this range sees
        var candidateTarget = GetNearestPlayerInsideAlertRange(self);
        if (candidateTarget != null && HasLineOfSightToAlertRangeTarget(self, candidateTarget)) {
            ApproveEnemyTarget(owner, candidateTarget);
            return true;
        }

        return approvedTargetIsValid;
    }

    /// <summary>
    /// The player whose strike took the state machine that runs now out of a state in which it waits to be struck (see
    /// HitMachines.ListensForHits): this game's player, or the figure of the one whose strike is replayed here. Null
    /// where it comes from any other state.
    ///
    /// A range that looks at such a strike is asked about the player who struck, as in a game of one, and not about
    /// whom the creature goes after. The boss who sleeps in the snow on the peak gets up once she was struck five times
    /// with the player near her, and goes after nobody as she sleeps: her range said that nobody was there, and no
    /// strike counted. They did only in the game of a player who came into the room after the other, where she went
    /// after that other, as told, and while that one stood by her (a player's comment of 12-14: "the hits don't
    /// register", until one stays next to her while the other leaves and comes back).
    /// </summary>
    private static GameObject? StrikerFelt() {
        if (HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm?.PreviousActiveState is not { } before ||
            !Save.HitMachines.ListensForHits(before)) {
            return null;
        }

        return Save.Blow.Now is { Told: not null } replayed
            ? Save.ThrownThings.FigureOf?.Invoke(Save.ThrownThings.ThrowersPlayer, replayed.Player)
            : LocalPlayerObject();
    }

    /// <summary>
    /// Whether an alert range hangs off something that can be fought, rather than off a piece of the world.
    ///
    /// Written down the first time, because this is asked of every alert range every frame and walking up the
    /// parents to find out costs more than the answer is worth. Nothing that is scenery today becomes an enemy.
    /// </summary>
    /// <param name="alertRange">The alert range to place.</param>
    /// <returns>
    /// <see langword="true"/> when something with health is above it; otherwise <see langword="false"/>.
    /// </returns>
    private static bool BelongsToAnEnemy(AlertRange alertRange) {
        if (alertRange == null) {
            return false;
        }

        // Worked out again whenever the range has been moved, because a good many enemies hand their ranges to
        // something else as they start up - a range that follows the enemy around is no use for guarding a spot -
        // and an answer from before the move would otherwise stand for the rest of the room.
        var parent = alertRange.transform.parent;
        if (EnemyAlertRanges.TryGetValue(alertRange, out var note) && note.Parent == parent) {
            return note.BelongsToAnEnemy;
        }

        // Counting the ones that are switched off too, so that an enemy which happens to be away at the moment the
        // question is first asked is not written down as scenery for the rest of the room.
        var belongs = alertRange.GetComponentInParent<HealthManager>(true) != null;

        if (note == null) {
            EnemyAlertRanges.Add(
                alertRange, new EnemyAlertRangeNote { Parent = parent, BelongsToAnEnemy = belongs }
            );
        } else {
            note.Parent = parent;
            note.BelongsToAnEnemy = belongs;
            note.AboutTheLocalPlayer = null;
        }

        return belongs;
    }

    /// <summary>
    /// Whether either player is standing inside an alert range and can be seen from it.
    /// </summary>
    /// <param name="alertRange">The alert range to test.</param>
    /// <returns>
    /// <see langword="true"/> when one of the players is there; otherwise <see langword="false"/>.
    /// </returns>
    private static bool IsAnyPlayerInsideAlertRange(AlertRange alertRange) {
        if (alertRange == null) {
            return false;
        }

        var player = GetNearestPlayerInsideAlertRange(alertRange);

        return player != null && HasLineOfSightToAlertRangeTarget(alertRange, player);
    }

    /// <summary>
    /// Determines whether a previously approved target is still valid for a specific alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to validate against.</param>
    /// <param name="target">The approved target to validate.</param>
    /// <returns>
    /// <see langword="true"/> when the target is inside the alert range and visible; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool IsValidTargetForAlertRange(AlertRange alertRange, GameObject? target) {
        return target != null &&
               IsPlayerInsideAlertRange(alertRange, target) &&
               HasLineOfSightToAlertRangeTarget(alertRange, target);
    }

    /// <summary>
    /// Recomputes line-of-sight against the enemy-approved tracked player instead of the local hero singleton.
    /// </summary>
    /// <param name="self">The detector being updated.</param>
    private static void OnLineOfSightDetectorUpdate(LineOfSightDetector self) {
        var target = GetNearestVisiblePlayer(self);
        var canSeeHero = false;

        if (target != null) {
            var origin = (Vector2) self.transform.position;
            var targetPosition = (Vector2) GetTargetAimPosition(target);
            var direction = targetPosition - origin;

            canSeeHero = direction.sqrMagnitude > 0f &&
                         !Helper.Raycast2D(origin, direction.normalized, direction.magnitude, TerrainLayerMask);

            Debug.DrawLine(origin, targetPosition, canSeeHero ? Color.green : Color.yellow);
        }

        LineOfSightDetectorCanSeeHeroField?.SetValue(self, canSeeHero);
    }

    /// <summary>
    /// Resolves the transform used as the line-of-sight origin for an alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to inspect.</param>
    /// <returns>The transform to use for line-of-sight checks, or null if none applies.</returns>
    private static Transform? GetAlertRangeLineOfSightOrigin(AlertRange alertRange) {
        var lineOfSight = (int?) AlertRangeLineOfSightField?.GetValue(alertRange) ?? 0;
        return lineOfSight switch {
            AlertRangeLineOfSightSelf => alertRange.transform,
            AlertRangeLineOfSightParent => alertRange.transform.parent
                ? alertRange.transform.parent
                : AlertRangeInitialParentField?.GetValue(alertRange) as Transform,
            _ => null
        };
    }

    /// <summary>
    /// Finds or acquires the visible tracked player for a line-of-sight detector.
    /// </summary>
    /// <param name="detector">The detector requesting a target.</param>
    /// <returns>The approved or newly acquired target if visible; otherwise null.</returns>
    private static GameObject? GetNearestVisiblePlayer(LineOfSightDetector detector) {
        var approvedTarget = GetApprovedEnemyTarget(detector.gameObject);

        if (LineOfSightDetectorAlertRangesField?.GetValue(detector) is not AlertRange[] alertRanges ||
            alertRanges.Length == 0) {
            return approvedTarget;
        }

        // What its sight finds is what its ranges would (see IsFighting), and the ranges it looks through are ones it
        // notices players with (see NoteSightAsked)
        var owner = GetEnemyTargetOwner(detector.gameObject);
        var turns = TurnsOf(owner);
        NoteRangeAnswer(turns, false);
        NoteSightAsked(alertRanges);

        // The one rule for every creature (see KeptTarget): its sight looks for the player it keeps going after alone,
        // and loses sight of them without turning to the other player. It turned at once before, and back again as soon
        // as the first came back into sight, several times a second while both stood at the edge of what it sees (the
        // user, 10-23)
        if (owner != null && KeptTarget(owner) is { } kept) {
            foreach (var alertRange in alertRanges) {
                if (alertRange != null && IsValidTargetForAlertRange(alertRange, kept)) {
                    NoteRangeAnswer(TurnsOf(owner), true);
                    return kept;
                }
            }

            return null;
        }

        // Nobody it keeps going after: the nearest player its ranges see
        GameObject? candidateTarget = null;
        var candidateDistance = float.PositiveInfinity;

        foreach (var alertRange in alertRanges) {
            if (alertRange == null || !CanAcquireMultiplayerTarget(alertRange)) {
                continue;
            }

            var target = GetNearestPlayerInsideAlertRange(alertRange);
            if (target == null || !HasLineOfSightToAlertRangeTarget(alertRange, target)) {
                continue;
            }

            var distance = ((Vector2) detector.transform.position - (Vector2) target.transform.position)
                .sqrMagnitude;
            if (distance >= candidateDistance) {
                continue;
            }

            candidateDistance = distance;
            candidateTarget = target;
        }

        if (candidateTarget != null && owner != null) {
            ApproveEnemyTarget(owner, candidateTarget);
        }

        return candidateTarget;
    }

    /// <summary>
    /// Notes that a creature's sight asked the ranges it looks through, as a range is noted when the creature asks it
    /// itself: they are ranges it notices players with (see AwarenessRangesOf), and a player it goes after who is in
    /// none of them is not noticed (see IsNoticedBy). Asked by nothing else, they counted for nothing, and a flyer kept
    /// going after a player who had flown out of its sight while the other one stood in it.
    /// </summary>
    /// <param name="alertRanges">The ranges.</param>
    private static void NoteSightAsked(AlertRange[] alertRanges) {
        var now = Time.unscaledTime;
        foreach (var alertRange in alertRanges) {
            if (alertRange != null && BelongsToAnEnemy(alertRange) &&
                EnemyAlertRanges.TryGetValue(alertRange, out var note)) {
                note.AskedAt = now;
            }
        }
    }

    /// <summary>
    /// Finds the nearest tracked player that is physically inside the supplied alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to test.</param>
    /// <param name="except">A player to leave out, if any.</param>
    /// <returns>The nearest valid player inside the alert range, or <see langword="null"/>.</returns>
    private static GameObject? GetNearestPlayerInsideAlertRange(AlertRange alertRange, GameObject? except = null) {
        GameObject? bestPlayer = null;
        var bestDistance = float.PositiveInfinity;

        var players = PlayerTargetRegistry.GetTrackedPlayers();
        foreach (var player in players) {
            if (player == null || player == except) {
                continue;
            }

            if (!IsPlayerInsideAlertRange(alertRange, player)) {
                continue;
            }

            var distance = ((Vector2) alertRange.transform.position - (Vector2) player.transform.position).sqrMagnitude;
            if (distance >= bestDistance) {
                continue;
            }

            bestDistance = distance;
            bestPlayer = player;
        }

        return bestPlayer;
    }

    /// <summary>
    /// Determines whether a tracked player should be considered inside the supplied alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to test against.</param>
    /// <param name="player">The tracked player object to test.</param>
    /// <returns>
    /// <see langword="true"/> when the player is already tracked by the vanilla alert range or their body (see
    /// <see cref="PlayerTargetRegistry.GetPlayerColliders"/>) overlaps one of the switched-on colliders of the alert
    /// range; otherwise <see langword="false"/>.
    /// </returns>
    private static bool IsPlayerInsideAlertRange(AlertRange alertRange, GameObject player) {
        return player != null && player.activeInHierarchy && alertRange.InsideGameObjects.Contains(player) ||
               IsPlayerInside(alertRange, player);
    }

    /// <summary>
    /// Whether a player, this game's or another, stands in a range of the room: whether their body touches a shape of
    /// it that is switched on, as the game hears its own player in it, or, with their body off, whether their place is
    /// in one. Another player is where they were last heard to be, as for the mechanisms of the room (see
    /// <see cref="FigureBody"/>). The one answer for every range, whatever asks it: the alert ranges, the zones of NPCs,
    /// the ranges of flocks and larvae, of the timers that strike by a player and of the walls of an escape. Each had
    /// a way of its own, and what was found wrong of one stayed in the others: the zones went by the boxes around the
    /// shapes alone, which the alert ranges no longer do since 11-15, and the timers asked the game who of this game's
    /// players is in it, which counts the bodies of the others too since 12-21, so that the lightning struck by a
    /// player who stood outside of its range while the partner stood in it.
    /// </summary>
    /// <param name="range">The range, by any component of its object.</param>
    /// <param name="player">The player.</param>
    private static bool IsPlayerInside(Component range, GameObject? player) {
        if (player == null || !player.activeInHierarchy) {
            return false;
        }

        // Every collider of the range, as the game hears its own player in any of them that is switched on. A range can
        // keep a shape that is switched off beside the one it reaches with: the attack range of the bombers keeps a
        // switched-off polygon ahead of its box, and the first collider alone was that polygon, so a bomber that went
        // after the partner never had them in reach and never threw (the user, 10-24)
        if (!RangeColliderCache.TryGetValue(range, out var cached)) {
            cached = new CachedCollider(range.GetComponents<Collider2D>());
            RangeColliderCache.Add(range, cached);
        }

        var rangeColliders = cached.Colliders;
        if (rangeColliders.Length == 0) {
            return false;
        }

        var currentFrame = Time.frameCount;

        // Cache the bounds of the range's colliders per frame
        if (cached.FrameCount != currentFrame) {
            cached.FrameCount = currentFrame;
            for (var i = 0; i < rangeColliders.Length; i++) {
                var collider = rangeColliders[i];
                cached.Bounds[i] = collider != null && collider.isActiveAndEnabled ? collider.bounds : default;
            }
        }

        // Retrieve or create cached player info
        if (!PlayerInfoCache.TryGetValue(player, out var playerInfo)) {
            playerInfo = new CachedPlayerInfo();
            PlayerInfoCache.Add(player, playerInfo);
        }

        // Cache player bounds and position per frame
        if (playerInfo.FrameCount != currentFrame) {
            playerInfo.FrameCount = currentFrame;
            playerInfo.Position = PlayerTargetRegistry.GetPlayerPlace(player);

            var colliders = PlayerTargetRegistry.GetPlayerColliders(player);
            playerInfo.Colliders = colliders;
            if (playerInfo.ColliderBounds.Length != colliders.Length) {
                playerInfo.ColliderBounds = new Bounds[colliders.Length];
            }

            for (int i = 0; i < colliders.Length; i++) {
                var col = colliders[i];
                if (col != null && col.enabled) {
                    playerInfo.ColliderBounds[i] = col.bounds;
                } else {
                    playerInfo.ColliderBounds[i] = default;
                }
            }
        }

        for (var i = 0; i < rangeColliders.Length; i++) {
            var collider = rangeColliders[i];
            if (collider != null && collider.isActiveAndEnabled &&
                IsPlayerInsideCollider(collider, cached.Bounds[i], playerInfo)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a player overlaps one switched-on collider of a range.
    /// </summary>
    /// <param name="rangeCollider">The collider of the range.</param>
    /// <param name="rangeBounds">Its bounds, as they were cached this frame.</param>
    /// <param name="playerInfo">The player's colliders and position, as they were cached this frame.</param>
    private static bool IsPlayerInsideCollider(
        Collider2D rangeCollider,
        Bounds rangeBounds,
        CachedPlayerInfo playerInfo
    ) {
        // The boxes around the two first, and then the shapes themselves, as the game's own trigger meets them. A range
        // can be a slanted polygon whose box takes in far more than the range does: the hiding place that a boss of a
        // town keeps watch on runs round its arena, above and beside the floor, and its box is the whole arena. Taken
        // by the box, both players were always hiding from it, so it never stopped by them and charged from wall to
        // wall (the user, 11-15)
        for (var i = 0; i < playerInfo.ColliderBounds.Length; i++) {
            var playerBounds = playerInfo.ColliderBounds[i];
            if (playerBounds.extents is { x: 0f, y: 0f }) {
                continue;
            }

            // 2D box intersection check (ignores Z)
            if (rangeBounds.min.x <= playerBounds.max.x && rangeBounds.max.x >= playerBounds.min.x &&
                rangeBounds.min.y <= playerBounds.max.y && rangeBounds.max.y >= playerBounds.min.y &&
                rangeCollider.Distance(playerInfo.Colliders[i]).isOverlapped) {
                return true;
            }
        }

        // Fallback check (only if player position is inside the bounds of the range in 2D)
        var playerPos = playerInfo.Position;
        if (playerPos.x >= rangeBounds.min.x && playerPos.x <= rangeBounds.max.x &&
            playerPos.y >= rangeBounds.min.y && playerPos.y <= rangeBounds.max.y) {
            return rangeCollider.OverlapPoint(playerPos);
        }

        return false;
    }

    /// <summary>
    /// Gets the best available target position for sight checks.
    /// </summary>
    /// <param name="target">The target object to inspect.</param>
    /// <returns>The center of the target collider when available; otherwise the target transform position.</returns>
    private static Vector3 GetTargetAimPosition(GameObject target) {
        var collider = target.GetComponentInChildren<Collider2D>();
        return collider != null ? collider.bounds.center : target.transform.position;
    }

    /// <summary>
    /// Determines whether an alert range is allowed to acquire and approve a new multiplayer target.
    /// </summary>
    /// <param name="alertRange">The alert range to inspect.</param>
    /// <returns>
    /// <see langword="true"/> when the range belongs to an enemy detection setup and may acquire a target;
    /// otherwise <see langword="false"/>.
    /// </returns>
    private static bool CanAcquireMultiplayerTarget(AlertRange alertRange) {
        if (alertRange == null || !alertRange.isActiveAndEnabled) {
            return false;
        }

        // Something with health, or a creature that every game runs by itself and that has none of its own, like the
        // two that hide in the grass of the clover woods: each lies above another one, out of whose reach it goes as it
        // lies down, and wakes that one as a player comes near. No range of theirs found anybody, and neither they nor
        // the ones that they wake ever came out (the user's logs of 12-31)
        if (alertRange.GetComponentInParent<HealthManager>() == null &&
            (Entity.OwnCreatures.Owning(alertRange.gameObject) is not { } creature ||
             creature.TryGetComponent<HealthManager>(out _))) {
            return false;
        }

        if (NonAcquiringAlertRanges.TryGetValue(alertRange, out var boxed)) {
            return !boxed.Value;
        }

        var isNonAcquiring = IsNonAcquiringAlertRangeName(alertRange.name);

        NonAcquiringAlertRanges.Add(alertRange, new BoxedBool { Value = isNonAcquiring });

        return !isNonAcquiring;
    }

    /// <summary>
    /// Determines whether an alert range name belongs to a range that should only validate an existing target,
    /// not acquire a new one.
    /// </summary>
    /// <param name="rangeName">The alert range object name.</param>
    /// <returns>
    /// <see langword="true"/> when the range should not acquire a new multiplayer target; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool IsNonAcquiringAlertRangeName(string rangeName) {
        foreach (var blockedNamePart in NonAcquiringAlertRangeNameParts) {
            if (rangeName.Contains(blockedNamePart, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the alert range has line of sight to a target when line-of-sight checks are enabled.
    /// </summary>
    /// <param name="alertRange">The alert range performing the check.</param>
    /// <param name="target">The target to check visibility against.</param>
    /// <returns>
    /// <see langword="true"/> when line of sight is not required or the target is visible; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool HasLineOfSightToAlertRangeTarget(AlertRange alertRange, GameObject target) {
        if (!alertRange.ChecksLineOfSight) {
            return true;
        }

        var origin = GetAlertRangeLineOfSightOrigin(alertRange);
        if (origin == null) {
            return false;
        }

        var targetPosition = GetTargetAimPosition(target);
        return !Helper.LineCast2DHit(origin.position, targetPosition, TerrainLayerMask, out _);
    }
}

/// <summary>
/// A wrapper class for boolean values to allow storing them in a ConditionalWeakTable.
/// </summary>
internal class BoxedBool {
    /// <summary>
    /// The wrapped boolean value.
    /// </summary>
    public bool Value;
}

/// <summary>
/// A wrapper class for the Collider2D references of a range to allow caching them in a ConditionalWeakTable.
/// </summary>
internal class CachedCollider(Collider2D[] colliders) {
    /// <summary>
    /// Every collider on the range's object, switched on or not; empty if none is attached.
    /// </summary>
    public readonly Collider2D[] Colliders = colliders;

    /// <summary>
    /// The frame number when the bounds were last updated.
    /// </summary>
    public int FrameCount = -1;

    /// <summary>
    /// The cached bounds of each collider, by its place in <see cref="Colliders"/>; empty bounds for one that was
    /// switched off.
    /// </summary>
    public readonly Bounds[] Bounds = new Bounds[colliders.Length];
}

/// <summary>
/// A cache container for player bounds and position to avoid native property access calls within a frame.
/// </summary>
internal class CachedPlayerInfo {
    /// <summary>
    /// The frame number when the player info was last cached.
    /// </summary>
    public int FrameCount = -1;

    /// <summary>
    /// The player's colliders, as PlayerTargetRegistry.GetPlayerColliders gives them.
    /// </summary>
    public Collider2D[] Colliders = [];

    /// <summary>
    /// The cached bounds of the player's colliders, by their place in <see cref="Colliders"/>.
    /// </summary>
    public Bounds[] ColliderBounds = [];

    /// <summary>
    /// The cached place of the player, as PlayerTargetRegistry.GetPlayerPlace gives it.
    /// </summary>
    public Vector2 Position;
}
