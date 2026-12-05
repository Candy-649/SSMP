using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Needolin co-op patches. Needolin range checks count every performing player, an enemy or NPC that reacts to a song
/// faces the player it reacts to until its song ends, songs started by a remote player last as long as that player's
/// Musician Charm allows, and the clockwork hatchlings of the local player sing to the song of any player near them.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// How long, in seconds, the performer that set off a needolin check stays the enemy's target if no song starts.
    /// This covers the state change between the check sending its event and the next state facing the target. Checks
    /// that keep finding a performer while the enemy waits to sing keep the target for longer.
    /// </summary>
    private const float PendingSongTargetSeconds = 1f;

    /// <summary>
    /// Reflected private field with the remaining sing duration of <see cref="EnemySingControl"/>.
    /// </summary>
    private static readonly FieldInfo? EnemySingControlSingDurationField =
        typeof(EnemySingControl).GetField("singDuration", InstanceNonPublicFlags | InstancePublicFlags);

    /// <summary>
    /// Reflected private field that <see cref="NeedolinTextOwner"/> sets while the local player performs.
    /// </summary>
    private static readonly FieldInfo? NeedolinTextOwnerIsPlayingField =
        typeof(NeedolinTextOwner).GetField("isPlaying", InstanceNonPublicFlags | InstancePublicFlags);

    /// <summary>
    /// The state that a <see cref="ClockworkHatchling"/> goes into as it starts to sing, in its Update right before it
    /// plays the sing clip of its kind.
    /// </summary>
    private const int HatchlingSingState = 9;

    /// <summary>
    /// The private field of a <see cref="ClockworkHatchling"/> that says that a song is being played, which the game
    /// sets as the local player starts and stops performing: read and set without boxing, as it is every frame while
    /// another player plays.
    /// </summary>
    private static readonly (Func<ClockworkHatchling, bool> Get, Action<ClockworkHatchling, bool> Set)
        HatchlingHearsSong = CompileHatchlingHearsSong();

    /// <summary>
    /// Reflected private field with the affected state that a <see cref="HeroPerformanceSingReaction"/> read last.
    /// </summary>
    private static readonly FieldInfo? SingReactionAffectedStateField =
        typeof(HeroPerformanceSingReaction).GetField("affectedState", InstanceNonPublicFlags | InstancePublicFlags);

    /// <summary>
    /// Reflected private field that is set while a <see cref="HeroPerformanceSingReaction"/> should sing.
    /// </summary>
    private static readonly FieldInfo? SingReactionIsInsideField =
        typeof(HeroPerformanceSingReaction).GetField("isInside", InstanceNonPublicFlags | InstancePublicFlags);

    /// <summary>
    /// Reflected private field with the <see cref="LookAnimNPC"/> that turns a <see cref="HeroPerformanceSingReaction"/>
    /// NPC.
    /// </summary>
    private static readonly FieldInfo? SingReactionLookAnimNpcField =
        typeof(HeroPerformanceSingReaction).GetField("lookAnimNPC", InstanceNonPublicFlags | InstancePublicFlags);

    /// <summary>
    /// Reflected private field that makes a <see cref="HeroPerformanceSingReaction"/> ignore the needolin range.
    /// </summary>
    private static readonly FieldInfo? SingReactionIgnoreRangeField = typeof(HeroPerformanceSingReaction).GetField(
        "ignoreNeedolinRange",
        InstanceNonPublicFlags | InstancePublicFlags
    );

    /// <summary>
    /// The performer that each singing enemy faces until its song ends, per enemy owner instance ID.
    /// </summary>
    private static readonly Dictionary<int, SongTarget> SongTargets = new();

    /// <summary>
    /// The performer that set off a needolin check that just sent a reaction event, per enemy owner instance ID.
    /// </summary>
    private static readonly Dictionary<int, SongTarget> PendingSongTargets = new();

    /// <summary>
    /// Whether a transform checked by needolin checks belongs to an enemy, per transform instance ID.
    /// </summary>
    private static readonly Dictionary<int, bool> NeedolinEnemyTargets = new();

    /// <summary>
    /// The name of the state machines of fights that time how long a player has played without a break, which the
    /// controller of the fight reads as it chooses a move: past a second, its creatures sing along instead.
    /// </summary>
    internal const string FightSongTimer = "needolin_capture_timer";

    /// <summary>
    /// Whether a needolin check that ignores range hears every player's song, per check (see
    /// <see cref="CountsEveryPerformer"/>).
    /// </summary>
    private static readonly Dictionary<CheckHeroPerformanceRegionBase, bool> CheckCountsEveryPerformer = new();

    /// <summary>
    /// The checks of NPCs that were written down as hearing every player's song or this game's player's alone, so that
    /// each is written once.
    /// </summary>
    private static readonly HashSet<string> NeedolinChecksNoted = [];

    /// <summary>
    /// The needolin check whose action runs now, while it asks how the songs being played affect its target; or null.
    /// </summary>
    private static CheckHeroPerformanceRegionBase? _askingCheck;

    /// <summary>
    /// The needolin check whose look turned to the noise that it heard, as no song reached its target, the songs that
    /// reach a creature which shows its black threads or can't sing yet not counted, as the check has it; null once
    /// another check looks (see <see cref="ILNoteHeardNoise"/>, <see cref="NoteNoiseReaction"/>).
    /// </summary>
    private static CheckHeroPerformanceRegionBase? _heardNoiseOf;

    /// <summary>
    /// The state machines whose needolin check sent an event this frame as it heard a noise, which no song reached,
    /// with the event (see <see cref="ReactsToANoise"/>).
    /// </summary>
    private static readonly HashSet<(HutongGames.PlayMaker.Fsm Fsm, string Event)> NoiseReactions = [];

    /// <summary>
    /// The frame of the events in <see cref="NoiseReactions"/>.
    /// </summary>
    private static int _noiseReactionsFrame = -1;

    /// <summary>
    /// Whether a <see cref="HeroPerformanceSingReaction"/> runs now, while it asks how the songs being played affect it.
    /// </summary>
    private static bool _singReactionAsks;

    /// <summary>
    /// Look target overrides that turn NPCs towards the remote performer they react to, per owner instance ID: the
    /// enemy owner of an FSM song, or the <see cref="HeroPerformanceSingReaction"/> component.
    /// </summary>
    private static readonly Dictionary<int, LookTargetOverride> LookTargetOverrides = new();

    /// <summary>
    /// The <see cref="LookAnimNPC"/> of each enemy owner that ran a needolin check, or null if it has none, per owner
    /// instance ID.
    /// </summary>
    private static readonly Dictionary<int, LookAnimNPC?> LookAnimNpcs = new();

    /// <summary>
    /// <see cref="HeroPerformanceSingReaction"/> components that react to a performer, per instance ID.
    /// </summary>
    private static readonly Dictionary<int, HeroPerformanceSingReaction> ActiveSingReactions = new();

    /// <summary>
    /// Reused list of instance IDs to remove from a dictionary after iterating it.
    /// </summary>
    private static readonly List<int> NeedolinIdsToRemove = new();

    /// <summary>
    /// Hook for counting remote performers in <see cref="HeroPerformanceRegion.GetAffectedState"/>.
    /// </summary>
    private Hook? _getAffectedStateHook;

    /// <summary>
    /// Hook for counting remote performers in <see cref="HeroPerformanceRegion.GetAffectedStateWithRadius"/>.
    /// </summary>
    private Hook? _getAffectedStateWithRadiusHook;

    /// <summary>
    /// Hook for counting remote performers in <see cref="HeroPerformanceRegion.IsPlayingInRange"/>.
    /// </summary>
    private Hook? _isPlayingInRangeHook;

    /// <summary>
    /// Hook for knowing which needolin check asks how the songs being played affect its target.
    /// </summary>
    private Hook? _checkPerformanceRegionDoActionHook;

    /// <summary>
    /// IL hook for knowing which needolin check turns its look to the noise that it heard (see
    /// <see cref="ILNoteHeardNoise"/>).
    /// </summary>
    private ILHook? _checkPerformanceRegionNoiseHook;

    /// <summary>
    /// Hook for remembering which performer set off a <see cref="CheckHeroPerformanceRegion"/> reaction.
    /// </summary>
    private Hook? _checkPerformanceRegionSendEventsHook;

    /// <summary>
    /// Hook for remembering which performer set off a <see cref="CheckHeroPerformanceRegionV2"/> reaction.
    /// </summary>
    private Hook? _checkPerformanceRegionV2SendEventsHook;

    /// <summary>
    /// Hook for locking a singing enemy onto its performer and setting the sing duration for that performer.
    /// </summary>
    private Hook? _enemySingControlEnterHook;

    /// <summary>
    /// Hook for releasing a singing enemy from its performer when the song ends.
    /// </summary>
    private Hook? _enemySingControlExitHook;

    /// <summary>
    /// Hook for having a creature that every game runs by itself wait as long as the dice of its song say, as what
    /// a <see cref="CheckHeroPerformanceRegion"/> of its hears changes.
    /// </summary>
    private Hook? _checkPerformanceRegionDelayHook;

    /// <summary>
    /// The same for a <see cref="CheckHeroPerformanceRegionV2"/>.
    /// </summary>
    private Hook? _checkPerformanceRegionV2DelayHook;

    /// <summary>
    /// Hook for having a creature that every game runs by itself rest after a song as long as the dice of that song
    /// say.
    /// </summary>
    private Hook? _singCooldownHook;

    /// <summary>
    /// Hook for showing needolin texts while only remote players perform.
    /// </summary>
    private Hook? _needolinTextOwnerUpdateHook;

    /// <summary>
    /// Hook for turning NPCs with a <see cref="HeroPerformanceSingReaction"/> towards a remote performer.
    /// </summary>
    private Hook? _singReactionUpdateHook;

    /// <summary>
    /// Hook for letting the clockwork hatchlings of the local player sing to the song of another player.
    /// </summary>
    private Hook? _clockworkHatchlingUpdateHook;

    /// <summary>
    /// Hook for letting NPCs pick the side of their sing animation from their performer when they start singing.
    /// </summary>
    private Hook? _checkPassedTargetEnterHook;

    /// <summary>
    /// Hook for letting NPCs pick the side of their sing animation from their performer while they sing.
    /// </summary>
    private Hook? _checkPassedTargetUpdateHook;

    /// <summary>
    /// Registers the needolin co-op hooks.
    /// </summary>
    private void RegisterNeedolinHooks() {
        _getAffectedStateHook = TryCreateHook(
            typeof(HeroPerformanceRegion), "GetAffectedState", OnGetAffectedState, StaticNonPublicPublicFlags
        );
        _getAffectedStateWithRadiusHook = TryCreateHook(
            typeof(HeroPerformanceRegion),
            "GetAffectedStateWithRadius",
            OnGetAffectedStateWithRadius,
            StaticNonPublicPublicFlags
        );
        _isPlayingInRangeHook = TryCreateHook(
            typeof(HeroPerformanceRegion), "IsPlayingInRange", OnIsPlayingInRange, StaticNonPublicPublicFlags
        );

        _checkPerformanceRegionDoActionHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegionBase), "DoAction", OnCheckHeroPerformanceRegionDoAction
        );
        _checkPerformanceRegionNoiseHook = TryCreateILHook(
            typeof(CheckHeroPerformanceRegionBase), "DoAction", ILNoteHeardNoise
        );
        _checkPerformanceRegionSendEventsHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegion), "SendEvents", OnCheckHeroPerformanceRegionSendEvents
        );
        _checkPerformanceRegionV2SendEventsHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegionV2), "SendEvents", OnCheckHeroPerformanceRegionV2SendEvents
        );

        _enemySingControlEnterHook = TryCreateHook(typeof(EnemySingControl), "OnEnter", OnEnemySingControlEnter);
        _enemySingControlExitHook = TryCreateHook(typeof(EnemySingControl), "OnExit", OnEnemySingControlExit);
        _checkPerformanceRegionDelayHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegion), "get_NewDelay", OnCheckHeroPerformanceRegionNewDelay
        );
        _checkPerformanceRegionV2DelayHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegionV2), "get_NewDelay", OnCheckHeroPerformanceRegionV2NewDelay
        );
        _singCooldownHook = TryCreateHook(typeof(EnemySingDuration), "StartSingCooldown", OnStartSingCooldown);

        _needolinTextOwnerUpdateHook = TryCreateHook(typeof(NeedolinTextOwner), "Update", OnNeedolinTextOwnerUpdate);
        _clockworkHatchlingUpdateHook = TryCreateHook(
            typeof(ClockworkHatchling), "Update", OnClockworkHatchlingUpdate
        );

        _singReactionUpdateHook = TryCreateHook(
            typeof(HeroPerformanceSingReaction), "OnUpdate", OnHeroPerformanceSingReactionUpdate
        );
        _checkPassedTargetEnterHook = TryCreateHook(typeof(CheckPassedTarget), "OnEnter", OnCheckPassedTargetEnter);
        _checkPassedTargetUpdateHook = TryCreateHook(typeof(CheckPassedTarget), "OnUpdate", OnCheckPassedTargetUpdate);

        RegisterNeedolinListenerHooks();

        MonoBehaviourUtil.Instance.OnUpdateEvent += OnNeedolinUpdate;
    }

    /// <summary>
    /// Disposes the needolin co-op hooks.
    /// </summary>
    private void DisposeNeedolinHooks() {
        _getAffectedStateHook?.Dispose();
        _getAffectedStateHook = null;

        _getAffectedStateWithRadiusHook?.Dispose();
        _getAffectedStateWithRadiusHook = null;

        _isPlayingInRangeHook?.Dispose();
        _isPlayingInRangeHook = null;

        _checkPerformanceRegionDoActionHook?.Dispose();
        _checkPerformanceRegionDoActionHook = null;

        _checkPerformanceRegionNoiseHook?.Dispose();
        _checkPerformanceRegionNoiseHook = null;

        _checkPerformanceRegionSendEventsHook?.Dispose();
        _checkPerformanceRegionSendEventsHook = null;

        _checkPerformanceRegionV2SendEventsHook?.Dispose();
        _checkPerformanceRegionV2SendEventsHook = null;

        _enemySingControlEnterHook?.Dispose();
        _enemySingControlEnterHook = null;

        _enemySingControlExitHook?.Dispose();
        _enemySingControlExitHook = null;

        _checkPerformanceRegionDelayHook?.Dispose();
        _checkPerformanceRegionDelayHook = null;

        _checkPerformanceRegionV2DelayHook?.Dispose();
        _checkPerformanceRegionV2DelayHook = null;

        _singCooldownHook?.Dispose();
        _singCooldownHook = null;

        _needolinTextOwnerUpdateHook?.Dispose();
        _needolinTextOwnerUpdateHook = null;

        _clockworkHatchlingUpdateHook?.Dispose();
        _clockworkHatchlingUpdateHook = null;

        _singReactionUpdateHook?.Dispose();
        _singReactionUpdateHook = null;

        _checkPassedTargetEnterHook?.Dispose();
        _checkPassedTargetEnterHook = null;

        _checkPassedTargetUpdateHook?.Dispose();
        _checkPassedTargetUpdateHook = null;

        DisposeNeedolinListenerHooks();

        if (MonoBehaviourUtil.Instance != null) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= OnNeedolinUpdate;
        }

        ClearNeedolinTargets();
    }

    /// <summary>
    /// Clears the remote performers, song targets and cached needolin target lookups, for example when the scene
    /// changes. Remote players that are performing in the new scene are added again from their animation.
    /// </summary>
    private static void ClearNeedolinTargets() {
        NeedolinCoop.ClearRemotePerformers();
        SongTargets.Clear();
        PendingSongTargets.Clear();
        NeedolinEnemyTargets.Clear();
        CheckCountsEveryPerformer.Clear();

        NeedolinIdsToRemove.Clear();
        NeedolinIdsToRemove.AddRange(LookTargetOverrides.Keys);
        foreach (var ownerId in NeedolinIdsToRemove) {
            RestoreLookTargetOverride(ownerId);
        }

        LookAnimNpcs.Clear();
        ActiveSingReactions.Clear();

        ClearNeedolinListeners();
    }

    /// <summary>
    /// Runs the per-frame needolin co-op upkeep.
    /// </summary>
    private static void OnNeedolinUpdate() {
        NeedolinCoop.UpdateLocalPerformer();
        UpdateLookTargetOverrides();
        UpdateNeedolinListeners();
    }

    /// <summary>
    /// Gets the target that target-consuming FSM actions of an enemy should use: the performer the enemy sings or
    /// just reacted to, or otherwise its approved multiplayer target.
    /// </summary>
    /// <param name="requester">The enemy object or one of its child/component objects.</param>
    /// <returns>The target, or <see langword="null"/> when there is none.</returns>
    private static GameObject? GetFsmActionTarget(GameObject? requester) {
        if (requester == null) {
            return null;
        }

        var owner = GetEnemyTargetOwner(requester);

        // A move at one player aims at them alone until it is through, whatever song or sign comes (see HoldForMove)
        if (owner != null && HeldForMove(owner) is { } held) {
            return held;
        }

        var target = owner != null && TryGetSongTarget(owner.GetInstanceID(), out var songTarget)
            ? songTarget
            : GetApprovedEnemyTarget(requester);

        // What hears a sign of the local player in the same breath - the harpoon they throw, their taunt - hears it of
        // them, whichever player the creature goes after otherwise: one that leaps out of the harpoon's way measures
        // how far the one who threw it is, and turns from them. Only in place of a player: what looks at no player here
        // is left looking where it does.
        if (target != null && Entity.PlayerSigns.IsGivingOne && PlayerTargetRegistry.IsHeroLikeObject(target) &&
            HeroController.SilentInstance is { } hero && hero != null) {
            return hero.gameObject;
        }

        return target;
    }

    /// <summary>
    /// Gets the performer that an enemy is singing to, or that it reacted to within the last moment.
    /// </summary>
    /// <param name="ownerId">The instance ID of the enemy owner.</param>
    /// <param name="target">The performer's player object, if found.</param>
    /// <returns>true if the enemy has a song target; otherwise false.</returns>
    private static bool TryGetSongTarget(int ownerId, out GameObject? target) {
        if (SongTargets.TryGetValue(ownerId, out var song)) {
            if (song.Performer != null && song.Performer.activeInHierarchy) {
                target = song.Performer;
                return true;
            }

            SongTargets.Remove(ownerId);
        }

        if (PendingSongTargets.TryGetValue(ownerId, out var pending)) {
            if (IsPendingSongTargetValid(pending)) {
                target = pending.Performer;
                return true;
            }

            PendingSongTargets.Remove(ownerId);
        }

        target = null;
        return false;
    }

    /// <summary>
    /// Checks whether a pending song target is recent enough and its performer is still in the scene.
    /// </summary>
    private static bool IsPendingSongTargetValid(SongTarget pending) {
        return pending.Performer != null && pending.Performer.activeInHierarchy &&
               Time.time - pending.FoundTime <= PendingSongTargetSeconds;
    }

    /// <summary>
    /// Whether remote performers count for a needolin check on the given target. A check within a range counts
    /// whoever plays in it. Of the checks that hear a song anywhere in the room, every player's counts for an enemy,
    /// which finds its players by alert ranges that are answered for either player, for a creature or NPC that sings
    /// along by a <see cref="HeroPerformanceSingReaction"/>, for an NPC's check that sends nothing personal, and for
    /// the timer of a fight (see <see cref="CountsEveryPerformer"/>): an NPC who sings along to the song of the player
    /// of the game sings along to the other player's too (USER 10-23: "貌似是不会响应另一个人弹琴了。在远野这个椅子旁边的
    /// 织姬"). Any other such check hears the player of the game alone: they usually run after the object's own trigger
    /// zone found that player, as for thread memories, and lead into a scene of the player's own.
    /// </summary>
    /// <param name="target">The transform being checked.</param>
    /// <param name="ignoreRange">Whether the check ignores range.</param>
    /// <param name="check">The FSM action that checks, or null.</param>
    /// <param name="singReaction">Whether a <see cref="HeroPerformanceSingReaction"/> checks.</param>
    /// <returns>true if remote performers count; otherwise false.</returns>
    private static bool CountsRemotePerformers(
        Transform target,
        bool ignoreRange,
        CheckHeroPerformanceRegionBase? check,
        bool singReaction
    ) {
        // A thing that each player has to themselves hears the song of the player of its game alone, as it sees them
        // alone: the partner's song held this game's crystal creature singing, where it burst at nobody (review of
        // 0.4.129)
        if (PersonalPlaces.IsThingPart(target.gameObject)) {
            return false;
        }

        if (!ignoreRange) {
            return true;
        }

        var id = target.GetInstanceID();
        if (!NeedolinEnemyTargets.TryGetValue(id, out var isEnemy)) {
            isEnemy = target.GetComponentInParent<HealthManager>(true) != null;
            NeedolinEnemyTargets[id] = isEnemy;
        }

        return isEnemy || singReaction || check != null && CountsEveryPerformer(check);
    }

    /// <summary>
    /// Whether a needolin check that ignores range hears every player's song: it is an NPC's, it does not ask in the
    /// same state about a zone that the player of the game alone counts in, and the events it sends lead to nothing
    /// personal to that player (as for the zones of NPCs, <see cref="LeadsToSomethingPersonal"/>); a check that sends
    /// only an event for nobody playing, which keeps a state going while somebody plays, by its state. And so does the
    /// timer of a fight whose creatures sing to a song (see <see cref="FightSongTimer"/>), as creatures sing to any
    /// player's: each game timed its own player alone, and the creatures sang in the game of the one who played and
    /// fought on in the other.
    /// </summary>
    private static bool CountsEveryPerformer(CheckHeroPerformanceRegionBase check) {
        if (CheckCountsEveryPerformer.TryGetValue(check, out var known)) {
            return known;
        }

        var counts = false;
        if (check.Fsm is { } fsm && check.State is { } state && (fsm.Name == FightSongTimer || IsNpc(fsm.GameObject))) {
            counts = fsm.Name == FightSongTimer ||
                     !AsksAboutALocalZone(state) && !SendsSomethingPersonal(fsm, state, check);
            NoteNeedolinCheck(fsm, state, counts);
        }

        CheckCountsEveryPerformer[check] = counts;
        return counts;
    }

    /// <summary>
    /// Whether a state asks how many players are in a zone that the player of the game alone counts in.
    /// </summary>
    private static bool AsksAboutALocalZone(FsmState state) {
        foreach (var action in state.Actions) {
            if (action is CheckTrackTriggerCount { Enabled: true } count && count.track != null &&
                !CountsEveryPlayer(count)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the events that a needolin check sends when somebody plays lead to something personal to the player of
    /// the game; for a check that sends only the event for nobody playing, whether its state does.
    /// </summary>
    private static bool SendsSomethingPersonal(
        HutongGames.PlayMaker.Fsm fsm,
        FsmState state,
        CheckHeroPerformanceRegionBase check
    ) {
        FsmEvent? inner, outer;
        switch (check) {
            case CheckHeroPerformanceRegion first:
                inner = first.ActiveInner;
                outer = first.ActiveOuter;
                break;
            case CheckHeroPerformanceRegionV2 second:
                inner = second.ActiveInner;
                outer = second.ActiveOuter;
                break;
            default:
                return true;
        }

        if (!IsEventSet(inner) && !IsEventSet(outer)) {
            return IsPersonal(fsm, state, NpcZoneReachStates);
        }

        return IsEventSet(inner) && LeadsToSomethingPersonal(fsm, state, inner!.Name) ||
               IsEventSet(outer) && LeadsToSomethingPersonal(fsm, state, outer!.Name);
    }

    /// <summary>
    /// Writes down once whether a check of an NPC hears every player's song or the player of the game's alone.
    /// </summary>
    private static void NoteNeedolinCheck(HutongGames.PlayMaker.Fsm fsm, FsmState state, bool counts) {
        var owner = fsm.GameObject;
        var ownerName = owner != null ? owner.name : "?";
        var key = $"{(owner != null ? owner.scene.name : "")}/{ownerName}/{fsm.Name}/{state.Name}";
        if (NeedolinChecksNoted.Add(key)) {
            Logger.Info(
                $"[Needolin] The song check of '{ownerName}' ('{fsm.Name}', '{state.Name}') " +
                (counts ? "hears every player" : "hears the player of this game alone")
            );
        }
    }

    /// <summary>
    /// Notes which needolin check asks how the songs being played affect its target, for
    /// <see cref="OnGetAffectedState"/>, and that it did not turn to a noise yet in this look (see
    /// <see cref="_heardNoiseOf"/>).
    /// </summary>
    private static void OnCheckHeroPerformanceRegionDoAction(
        Action<CheckHeroPerformanceRegionBase, bool> orig,
        CheckHeroPerformanceRegionBase self,
        bool isDelayed
    ) {
        var asking = _askingCheck;
        _askingCheck = self;
        _heardNoiseOf = null;
        try {
            orig(self, isDelayed);
        } finally {
            _askingCheck = asking;
        }
    }

    /// <summary>
    /// Adds remote performers to <see cref="HeroPerformanceRegion.GetAffectedState"/>.
    /// </summary>
    private static HeroPerformanceRegion.AffectedState OnGetAffectedState(
        Func<Transform, bool, HeroPerformanceRegion.AffectedState> orig,
        Transform target,
        bool ignoreRange
    ) {
        // A creature that reads of the player what is known of every player hears the song of the player it reads
        // alone (see ReadPlayerOf)
        if (_askingCheck?.Fsm is { } reading && ReadPlayerOf(reading) is { } read) {
            return read.GetComponent<HeroController>() != null
                ? orig(target, ignoreRange)
                : NeedolinCoop.EvaluateOne(target, ignoreRange, read);
        }

        var state = orig(target, ignoreRange);
        if (!NeedolinCoop.HasRemotePerformers || target == null ||
            !CountsRemotePerformers(target, ignoreRange, _askingCheck, _singReactionAsks)) {
            return state;
        }

        var remoteState = NeedolinCoop.Evaluate(target, ignoreRange, 0f, false, true, out _);
        return NeedolinCoop.GetStronger(state, remoteState);
    }

    /// <summary>
    /// Adds remote performers to <see cref="HeroPerformanceRegion.GetAffectedStateWithRadius"/>.
    /// </summary>
    private static HeroPerformanceRegion.AffectedState OnGetAffectedStateWithRadius(
        Func<Transform, float, HeroPerformanceRegion.AffectedState> orig,
        Transform target,
        float radius
    ) {
        var state = orig(target, radius);
        if (!NeedolinCoop.HasRemotePerformers || target == null) {
            return state;
        }

        var remoteState = NeedolinCoop.Evaluate(target, false, radius, false, true, out _);
        return NeedolinCoop.GetStronger(state, remoteState);
    }

    /// <summary>
    /// IL hook on the look of a needolin check (CheckHeroPerformanceRegionBase.DoAction): where it turns a look in which
    /// no song reached its target - after the songs that reach a creature which shows its black threads, or one that
    /// can't sing yet, were set to none - into a reaction to the noise it heard (affectedState None while
    /// respondingToNoise, set to ActiveOuter), it notes the check (see <see cref="_heardNoiseOf"/>; review of the
    /// split: the songs as they came, before the check set them to none, took a noise for a song).
    /// </summary>
    private static void ILNoteHeardNoise(ILContext il) {
        try {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(
                    MoveType.After,
                    i => i.MatchLdfld<CheckHeroPerformanceRegionBase>("respondingToNoise"),
                    i => i.MatchBrfalse(out _),
                    i => i.MatchLdarg(0),
                    i => i.MatchLdcI4((int) HeroPerformanceRegion.AffectedState.ActiveOuter),
                    i => i.MatchStfld<CheckHeroPerformanceRegionBase>("affectedState")
                )) {
                Logger.Warn(
                    "CheckHeroPerformanceRegionBase#DoAction no longer turns to a noise where it was looked for, so " +
                    "a creature that hears one waits for the scene host's step"
                );
                return;
            }

            // Reached only by the turn to the noise: what jumps past it goes to the instruction after
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Action<CheckHeroPerformanceRegionBase>>(check => _heardNoiseOf = check);
        } catch (Exception e) {
            Logger.Error($"Could not hook where a needolin check turns to a noise:\n{e}");
        }
    }

    /// <summary>
    /// Notes an event that a needolin check sends as it heard a noise: the reaction from afar of a check whose look of
    /// this frame turned to the noise, as no song reached its target (see <see cref="_heardNoiseOf"/>).
    /// A noise is made at the same place in every game, by the copies that show what the player who made it did or by
    /// the word of their game (see CoopHits.Noises), and every game hears it by the screen of any player (see
    /// OnNoiseCreated), so each game takes the way on that it sends by itself (see <see cref="ReactsToANoise"/>; USER
    /// 12-05 "拆吧"). The way that a song sends is the scene host's still, as it goes by where the players who play
    /// are and who began last.
    /// </summary>
    private static void NoteNoiseReaction(
        CheckHeroPerformanceRegionBase check,
        HeroPerformanceRegion.AffectedState state,
        FsmEvent? activeOuter
    ) {
        if (state != HeroPerformanceRegion.AffectedState.ActiveOuter || _heardNoiseOf != check ||
            !IsEventSet(activeOuter)) {
            return;
        }

        if (_noiseReactionsFrame != Time.frameCount) {
            NoiseReactions.Clear();
            _noiseReactionsFrame = Time.frameCount;
        }

        NoiseReactions.Add((check.Fsm, activeOuter!.Name));
    }

    /// <summary>
    /// Whether a state machine goes on by an event that its needolin check sent this frame as it heard a noise (see
    /// <see cref="NoteNoiseReaction"/>), which is so for the one step that the event takes: a step that the same
    /// event takes later in the frame, by anything else, is not the noise's (review of the split).
    /// </summary>
    internal static bool ReactsToANoise(HutongGames.PlayMaker.Fsm fsm, string eventName) {
        return _noiseReactionsFrame == Time.frameCount && NoiseReactions.Remove((fsm, eventName));
    }

    /// <summary>
    /// Adds remote performers to <see cref="HeroPerformanceRegion.IsPlayingInRange"/>.
    /// </summary>
    private static bool OnIsPlayingInRange(Func<Vector2, float, bool> orig, Vector2 position, float range) {
        return orig(position, range) || NeedolinCoop.IsRemotePerformerInRange(position, range);
    }

    /// <summary>
    /// Remembers the performer that set off a reaction event of a <see cref="CheckHeroPerformanceRegion"/>, or the
    /// noise (see <see cref="NoteNoiseReaction"/>).
    /// </summary>
    private static void OnCheckHeroPerformanceRegionSendEvents(
        Action<CheckHeroPerformanceRegion, HeroPerformanceRegion.AffectedState> orig,
        CheckHeroPerformanceRegion self,
        HeroPerformanceRegion.AffectedState state
    ) {
        if (SendsReactionEvent(state, self.ActiveInner, self.ActiveOuter)) {
            RememberPendingSongTarget(self, self.Target, self.IgnoreNeedolinRange.Value, 0f);
            NoteNoiseReaction(self, state, self.ActiveOuter);
        } else if (state != HeroPerformanceRegion.AffectedState.None) {
            RefreshPendingSongTarget(self.Fsm);
        }

        orig(self, state);
    }

    /// <summary>
    /// Remembers the performer that set off a reaction event of a <see cref="CheckHeroPerformanceRegionV2"/>, or the
    /// noise (see <see cref="NoteNoiseReaction"/>).
    /// </summary>
    private static void OnCheckHeroPerformanceRegionV2SendEvents(
        Action<CheckHeroPerformanceRegionV2, HeroPerformanceRegion.AffectedState> orig,
        CheckHeroPerformanceRegionV2 self,
        HeroPerformanceRegion.AffectedState state
    ) {
        if (SendsReactionEvent(state, self.ActiveInner, self.ActiveOuter)) {
            RememberPendingSongTarget(self, self.Target, self.IgnoreNeedolinRange.Value, self.Radius.Value);
            NoteNoiseReaction(self, state, self.ActiveOuter);
        } else if (state != HeroPerformanceRegion.AffectedState.None) {
            RefreshPendingSongTarget(self.Fsm);
        }

        orig(self, state);
    }

    /// <summary>
    /// The creature that every game runs by itself (see OwnCreatures) that a state machine is of, or null. It hears
    /// the song of every player in every game, and each number of a song of its comes from the dice of that song
    /// (see SharedDice.RollForSong): a song that began in one game and not in the other, or was cut off there as soon
    /// as it began, was its own dice in each game (USER 11-14 "有几次进唱歌状态刚进唱歌状态就出来了").
    /// </summary>
    private static GameObject? OwnCreatureOf(HutongGames.PlayMaker.Fsm? fsm) {
        return Entity.OwnCreatures.Count > 0 && fsm?.FsmComponent is { } machine && machine != null &&
               Entity.OwnCreatures.Has(machine.gameObject)
            ? machine.gameObject
            : null;
    }

    /// <summary>
    /// Has a creature that every game runs by itself wait as long as the dice of its song say, as what it hears
    /// changes, which begins a song if it has none going (see SharedDice.RollForSong).
    /// </summary>
    private static float OnCheckHeroPerformanceRegionNewDelay(
        Func<CheckHeroPerformanceRegion, float> orig,
        CheckHeroPerformanceRegion self
    ) {
        return OwnCreatureOf(self.Fsm) is { } creature ? RollSongWait(creature, () => orig(self)) : orig(self);
    }

    /// <summary>
    /// The same for a <see cref="CheckHeroPerformanceRegionV2"/>.
    /// </summary>
    private static float OnCheckHeroPerformanceRegionV2NewDelay(
        Func<CheckHeroPerformanceRegionV2, float> orig,
        CheckHeroPerformanceRegionV2 self
    ) {
        return OwnCreatureOf(self.Fsm) is { } creature ? RollSongWait(creature, () => orig(self)) : orig(self);
    }

    /// <summary>
    /// Rolls how long a creature that every game runs by itself waits, from the dice of its song.
    /// </summary>
    private static float RollSongWait(GameObject creature, Func<float> roll) {
        var wait = 0f;
        Save.SharedDice.RollForSong(creature, Save.SharedDice.SongDice.Wait, () => wait = roll());
        Logger.Info(
            $"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' waits {wait:F2} s at song " +
            $"{Save.SharedDice.SongOf(creature)}, for what it hears"
        );
        return wait;
    }

    /// <summary>
    /// Has a creature that every game runs by itself rest after a song as long as the dice of that song say (see
    /// SharedDice.RollForSong).
    /// </summary>
    private static void OnStartSingCooldown(Action<EnemySingDuration> orig, EnemySingDuration self) {
        var creature = self.gameObject;
        if (Entity.OwnCreatures.Count == 0 || !Entity.OwnCreatures.Has(creature)) {
            orig(self);
            return;
        }

        Save.SharedDice.RollForSong(creature, Save.SharedDice.SongDice.Rest, () => orig(self));
        Logger.Info(
            $"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' rests after song " +
            $"{Save.SharedDice.SongOf(creature)}"
        );
    }

    /// <summary>
    /// Checks whether a needolin check sends an event for the given state. The check sends both events for the inner
    /// range and only the outer event for the outer range.
    /// </summary>
    private static bool SendsReactionEvent(
        HeroPerformanceRegion.AffectedState state,
        FsmEvent? activeInner,
        FsmEvent? activeOuter
    ) {
        return state switch {
            HeroPerformanceRegion.AffectedState.ActiveInner => IsEventSet(activeInner) || IsEventSet(activeOuter),
            HeroPerformanceRegion.AffectedState.ActiveOuter => IsEventSet(activeOuter),
            _ => false
        };
    }

    /// <summary>
    /// Checks whether an FSM event field of an action refers to an event.
    /// </summary>
    private static bool IsEventSet(FsmEvent? fsmEvent) {
        return fsmEvent != null && !string.IsNullOrEmpty(fsmEvent.Name);
    }

    /// <summary>
    /// Stores the performer that affects a needolin check's target the most as the pending song target of the enemy,
    /// unless the enemy is already singing to someone. An NPC that reacts to a remote performer turns towards them.
    /// </summary>
    /// <param name="check">The check.</param>
    /// <param name="targetOwner">The check's target.</param>
    /// <param name="ignoreRange">Whether the check ignores range.</param>
    /// <param name="radius">The radius of the check's target, or 0.</param>
    private static void RememberPendingSongTarget(
        CheckHeroPerformanceRegionBase check,
        FsmOwnerDefault targetOwner,
        bool ignoreRange,
        float radius
    ) {
        var fsm = check.Fsm;
        var requester = fsm?.GameObject;
        var target = fsm?.GetOwnerDefaultTarget(targetOwner);
        if (requester == null || target == null) {
            return;
        }

        var owner = GetEnemyTargetOwner(requester);
        if (owner == null) {
            return;
        }

        // An enemy keeps singing to the same player until its song ends
        var ownerId = owner.GetInstanceID();
        if (SongTargets.ContainsKey(ownerId)) {
            return;
        }

        var targetTransform = target.transform;
        NeedolinCoop.Evaluate(
            targetTransform,
            ignoreRange,
            ignoreRange ? 0f : radius,
            true,
            CountsRemotePerformers(targetTransform, ignoreRange, check, false),
            out var performer
        );
        if (performer == null) {
            return;
        }

        PendingSongTargets[ownerId] = new SongTarget {
            Performer = performer.Object,
            IsLocal = performer.IsLocal,
            HasMusicianCharm = performer.HasMusicianCharm,
            FoundTime = Time.time
        };

        if (performer.IsLocal) {
            RestoreLookTargetOverride(ownerId);
        } else {
            SetLookTargetOverride(ownerId, GetLookAnimNpc(owner), performer.Object.transform, false);
        }
    }

    /// <summary>
    /// Keeps the pending song target of an enemy while its checks still find a performer without sending a reaction
    /// event, as they do in the states where an enemy waits before it starts singing.
    /// </summary>
    /// <param name="fsm">The FSM of the check.</param>
    private static void RefreshPendingSongTarget(HutongGames.PlayMaker.Fsm? fsm) {
        var requester = fsm?.GameObject;
        if (requester == null || PendingSongTargets.Count == 0) {
            return;
        }

        var owner = GetEnemyTargetOwner(requester);
        if (owner != null && PendingSongTargets.TryGetValue(owner.GetInstanceID(), out var pending) &&
            IsPendingSongTargetValid(pending)) {
            pending.FoundTime = Time.time;
        }
    }

    /// <summary>
    /// Locks a singing enemy onto the performer it reacted to, and sets the sing duration from that performer's
    /// Musician Charm when they are a remote player. A creature that every game runs by itself sings as long as the
    /// dice of its song say, with the Musician Charm of whom it sings to (see SharedDice.RollForSong).
    /// </summary>
    private static void OnEnemySingControlEnter(Action<EnemySingControl> orig, EnemySingControl self) {
        orig(self);

        // EnemySingControl picks its duration from the local player's Musician Charm, see its OnEnter
        var localCharm = NeedolinCoop.IsLocalMusicianCharmEquipped();
        var charm = localCharm;
        var enemy = self.Fsm?.GetOwnerDefaultTarget(self.enemyGameObject);
        var owner = enemy == null ? null : GetEnemyTargetOwner(enemy);
        if (owner != null && PendingSongTargets.TryGetValue(owner.GetInstanceID(), out var pending)) {
            PendingSongTargets.Remove(owner.GetInstanceID());
            if (IsPendingSongTargetValid(pending)) {
                SongTargets[owner.GetInstanceID()] = pending;
                charm = pending.HasMusicianCharm;
            }
        }

        if (OwnCreatureOf(self.Fsm) is { } creature) {
            Save.SharedDice.RollForSong(creature, Save.SharedDice.SongDice.Length, () => SetSingDuration(self, charm));
            Logger.Info(
                $"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' sings song " +
                $"{Save.SharedDice.SongOf(creature)} for {EnemySingControlSingDurationField?.GetValue(self):0.00} s"
            );
        } else if (charm != localCharm) {
            SetSingDuration(self, charm);
        }
    }

    /// <summary>
    /// Rolls how long a singing enemy sings, the way <see cref="EnemySingControl"/> does, for whether whom it sings
    /// to wears the Musician Charm.
    /// </summary>
    private static void SetSingDuration(EnemySingControl control, bool musicianCharm) {
        var duration = musicianCharm ? UnityEngine.Random.Range(6.5f, 8f) : UnityEngine.Random.Range(4f, 6.75f);
        EnemySingControlSingDurationField?.SetValue(control, duration);
    }

    /// <summary>
    /// Releases a singing enemy from its performer once its song ends.
    /// </summary>
    private static void OnEnemySingControlExit(Action<EnemySingControl> orig, EnemySingControl self) {
        orig(self);

        var enemy = self.Fsm?.GetOwnerDefaultTarget(self.enemyGameObject);
        var owner = enemy == null ? null : GetEnemyTargetOwner(enemy);
        if (owner != null) {
            SongTargets.Remove(owner.GetInstanceID());
        }
    }

    /// <summary>
    /// Lets <see cref="NeedolinTextOwner"/> show its text while a remote player performs in range. It only checks its
    /// range while its playing flag is set, which the game sets when the local player starts performing.
    /// </summary>
    private static void OnNeedolinTextOwnerUpdate(Action<NeedolinTextOwner> orig, NeedolinTextOwner self) {
        if (NeedolinTextOwnerIsPlayingField == null || !NeedolinCoop.HasRemotePerformers ||
            NeedolinTextOwnerIsPlayingField.GetValue(self) is true) {
            orig(self);
            return;
        }

        NeedolinTextOwnerIsPlayingField.SetValue(self, true);
        try {
            orig(self);
        } finally {
            NeedolinTextOwnerIsPlayingField.SetValue(self, false);
        }
    }

    /// <summary>
    /// Lets a clockwork hatchling of the local player sing to the song of another player as it does to its owner's,
    /// while it is in the inner range of a player who plays (USER 11-06 "想离得近的话我朋友弹琴我的齿轮蜂也能唱歌"). It
    /// looks at the range only while its flag of a song being played is set, which the game sets as the local player
    /// starts performing, so the song of another player alone never reached it, though the range counts every player
    /// (<see cref="OnGetAffectedState"/>). The copies of another player's hatchlings do nothing by themselves and show
    /// the clip that their thrower's game sends (FlierCopies), the song too.
    /// </summary>
    private static void OnClockworkHatchlingUpdate(Action<ClockworkHatchling> orig, ClockworkHatchling self) {
        if (!NeedolinCoop.HasRemotePerformers || HatchlingHearsSong.Get(self)) {
            orig(self);
            return;
        }

        var before = (int) self.CurrentState;
        HatchlingHearsSong.Set(self, true);
        orig(self);
        HatchlingHearsSong.Set(self, false);

        if (before != HatchlingSingState && (int) self.CurrentState == HatchlingSingState) {
            var position = self.transform.position;
            Logger.Info(
                $"[Needolin] A clockwork hatchling of the local player at ({position.x:0.0}, {position.y:0.0}) sings " +
                "to the song of another player near it"
            );
        }
    }

    /// <summary>
    /// Compiles the reading and setting of the field of a <see cref="ClockworkHatchling"/> that says that a song is
    /// being played.
    /// </summary>
    private static (Func<ClockworkHatchling, bool>, Action<ClockworkHatchling, bool>) CompileHatchlingHearsSong() {
        var field = typeof(ClockworkHatchling).GetField("needolinPlaying", InstanceNonPublicFlags | InstancePublicFlags)!;
        var self = Expression.Parameter(typeof(ClockworkHatchling), "self");
        var value = Expression.Parameter(typeof(bool), "value");
        return (
            Expression.Lambda<Func<ClockworkHatchling, bool>>(Expression.Field(self, field), self).Compile(),
            Expression.Lambda<Action<ClockworkHatchling, bool>>(
                Expression.Assign(Expression.Field(self, field), value), self, value
            ).Compile()
        );
    }

    /// <summary>
    /// Turns an NPC with a <see cref="HeroPerformanceSingReaction"/> towards the remote performer that it reacts to.
    /// It picks its performer when it first notices a song, keeps facing them until it stops reacting, and sings to the
    /// side it faces when its song starts.
    /// </summary>
    private static void OnHeroPerformanceSingReactionUpdate(
        Action<HeroPerformanceSingReaction> orig,
        HeroPerformanceSingReaction self
    ) {
        var asks = _singReactionAsks;
        _singReactionAsks = true;
        try {
            orig(self);
        } finally {
            _singReactionAsks = asks;
        }

        var isAffected = SingReactionAffectedStateField?.GetValue(self) is HeroPerformanceRegion.AffectedState state &&
                         state != HeroPerformanceRegion.AffectedState.None;
        var isReacting = isAffected || SingReactionIsInsideField?.GetValue(self) is true;

        var id = self.GetInstanceID();
        if (isReacting == ActiveSingReactions.ContainsKey(id)) {
            return;
        }

        if (!isReacting) {
            ActiveSingReactions.Remove(id);
            RestoreLookTargetOverride(id);
            return;
        }

        ActiveSingReactions[id] = self;

        var ignoreRange = SingReactionIgnoreRangeField?.GetValue(self) is true;
        var target = self.transform;
        NeedolinCoop.Evaluate(
            target,
            ignoreRange,
            0f,
            true,
            CountsRemotePerformers(target, ignoreRange, null, true),
            out var performer
        );
        if (performer is { IsLocal: false }) {
            SetLookTargetOverride(
                id,
                SingReactionLookAnimNpcField?.GetValue(self) as LookAnimNPC,
                performer.Object.transform,
                true
            );
        }
    }

    /// <summary>
    /// Lets <see cref="CheckPassedTarget"/> check against the performer an NPC sings to when it starts.
    /// </summary>
    private static void OnCheckPassedTargetEnter(Action<CheckPassedTarget> orig, CheckPassedTarget self) {
        RunWithSongTarget(orig, self);
    }

    /// <summary>
    /// Lets <see cref="CheckPassedTarget"/> check against the performer an NPC sings to every frame.
    /// </summary>
    private static void OnCheckPassedTargetUpdate(Action<CheckPassedTarget> orig, CheckPassedTarget self) {
        RunWithSongTarget(orig, self);
    }

    /// <summary>
    /// Runs a <see cref="CheckPassedTarget"/> method with its hero target swapped for the remote performer that its
    /// NPC sings to or just reacted to. NPCs use it to pick which side their sing animation faces. The target is only
    /// swapped for the call, so the FSM's hero variable stays untouched for the NPC's other states.
    /// </summary>
    private static void RunWithSongTarget(Action<CheckPassedTarget> orig, CheckPassedTarget self) {
        var hero = HeroController.instance;
        var requester = self.Fsm?.GameObject;
        var originalTarget = self.Target;
        if (hero == null || requester == null || originalTarget == null || originalTarget.Value != hero.gameObject ||
            SongTargets.Count == 0 && PendingSongTargets.Count == 0) {
            orig(self);
            return;
        }

        var owner = GetEnemyTargetOwner(requester);
        if (owner == null || !TryGetSongTarget(owner.GetInstanceID(), out var songTarget) || songTarget == null ||
            songTarget == hero.gameObject) {
            orig(self);
            return;
        }

        self.Target = new FsmGameObject { Value = songTarget };
        try {
            orig(self);
        } finally {
            self.Target = originalTarget;
        }
    }

    /// <summary>
    /// Gets the <see cref="LookAnimNPC"/> that turns an NPC, found on the owner, a parent or a child.
    /// </summary>
    /// <param name="owner">The enemy owner of the NPC's FSM.</param>
    /// <returns>The component, or null if the NPC has none.</returns>
    private static LookAnimNPC? GetLookAnimNpc(GameObject owner) {
        var ownerId = owner.GetInstanceID();
        if (LookAnimNpcs.TryGetValue(ownerId, out var look)) {
            return look;
        }

        look = owner.GetComponentInParent<LookAnimNPC>();
        if (look == null) {
            look = owner.GetComponentInChildren<LookAnimNPC>();
        }

        LookAnimNpcs[ownerId] = look;
        return look;
    }

    /// <summary>
    /// Turns an NPC towards a remote performer by overriding its look target, remembering the override it had before.
    /// </summary>
    /// <param name="ownerId">The instance ID that owns the override.</param>
    /// <param name="look">The component that turns the NPC.</param>
    /// <param name="target">The performer to face.</param>
    /// <param name="isSingReaction">Whether the owner is a <see cref="HeroPerformanceSingReaction"/>.</param>
    private static void SetLookTargetOverride(int ownerId, LookAnimNPC? look, Transform target, bool isSingReaction) {
        if (look == null) {
            return;
        }

        if (!LookTargetOverrides.TryGetValue(ownerId, out var lookOverride)) {
            lookOverride = new LookTargetOverride {
                Look = look,
                Previous = look.TargetOverride,
                IsSingReaction = isSingReaction
            };
            LookTargetOverrides[ownerId] = lookOverride;
        }

        lookOverride.Target = target;
        look.TargetOverride = target;
    }

    /// <summary>
    /// Gives an NPC back the look target override it had before it reacted to a remote performer.
    /// </summary>
    /// <param name="ownerId">The instance ID that owns the override.</param>
    private static void RestoreLookTargetOverride(int ownerId) {
        if (!LookTargetOverrides.TryGetValue(ownerId, out var lookOverride)) {
            return;
        }

        LookTargetOverrides.Remove(ownerId);
        if (lookOverride.Look != null && lookOverride.Look.TargetOverride == lookOverride.Target) {
            lookOverride.Look.TargetOverride = lookOverride.Previous;
        }
    }

    /// <summary>
    /// Turns NPCs back once they no longer react to their remote performer: their song ended, their reaction was
    /// cancelled or disabled, or the performer left.
    /// </summary>
    private static void UpdateLookTargetOverrides() {
        if (ActiveSingReactions.Count > 0) {
            NeedolinIdsToRemove.Clear();
            foreach (var pair in ActiveSingReactions) {
                if (pair.Value == null || !pair.Value.isActiveAndEnabled) {
                    NeedolinIdsToRemove.Add(pair.Key);
                }
            }

            foreach (var id in NeedolinIdsToRemove) {
                ActiveSingReactions.Remove(id);
                RestoreLookTargetOverride(id);
            }
        }

        if (LookTargetOverrides.Count == 0) {
            return;
        }

        NeedolinIdsToRemove.Clear();
        foreach (var pair in LookTargetOverrides) {
            if (!IsLookTargetOverrideActive(pair.Key, pair.Value)) {
                NeedolinIdsToRemove.Add(pair.Key);
            }
        }

        foreach (var id in NeedolinIdsToRemove) {
            RestoreLookTargetOverride(id);
        }
    }

    /// <summary>
    /// Checks whether an NPC should still face the remote performer of a look target override.
    /// </summary>
    private static bool IsLookTargetOverrideActive(int ownerId, LookTargetOverride lookOverride) {
        if (lookOverride.Look == null || lookOverride.Target == null ||
            !lookOverride.Target.gameObject.activeInHierarchy) {
            return false;
        }

        if (lookOverride.IsSingReaction) {
            return ActiveSingReactions.ContainsKey(ownerId);
        }

        return SongTargets.ContainsKey(ownerId) ||
               PendingSongTargets.TryGetValue(ownerId, out var pending) && IsPendingSongTargetValid(pending);
    }

    /// <summary>
    /// A performer that an enemy faces because of their song.
    /// </summary>
    private sealed class SongTarget {
        /// <summary>
        /// The player object of the performer.
        /// </summary>
        public GameObject Performer = null!;

        /// <summary>
        /// Whether the performer is the local player.
        /// </summary>
        public bool IsLocal;

        /// <summary>
        /// Whether the performer has the Musician Charm equipped.
        /// </summary>
        public bool HasMusicianCharm;

        /// <summary>
        /// The time at which the performer was found.
        /// </summary>
        public float FoundTime;
    }

    /// <summary>
    /// A look target override that turns an NPC towards a remote performer.
    /// </summary>
    private sealed class LookTargetOverride {
        /// <summary>
        /// The component that turns the NPC.
        /// </summary>
        public LookAnimNPC Look = null!;

        /// <summary>
        /// The override the NPC had before, given back when it stops reacting.
        /// </summary>
        public Transform? Previous;

        /// <summary>
        /// The performer the NPC faces.
        /// </summary>
        public Transform Target = null!;

        /// <summary>
        /// Whether the override belongs to a <see cref="HeroPerformanceSingReaction"/> instead of an FSM song.
        /// </summary>
        public bool IsSingReaction;
    }
}
