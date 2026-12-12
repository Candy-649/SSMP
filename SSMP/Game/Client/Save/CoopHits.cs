using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using GlobalEnums;
using HutongGames.PlayMaker;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Animation.Effects;
using SSMP.Animation.Effects.Tools;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using SSMP.Game.Client.Entity;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;
using SendTrigger2DEvent = HutongGames.PlayMaker.Actions.SendTrigger2DEvent;
using SendTrigger2DEventByName = HutongGames.PlayMaker.Actions.SendTrigger2DEventByName;
using Trigger2dEventLayer = HutongGames.PlayMaker.Actions.Trigger2dEventLayer;
using Trigger2dEventLayerIfBool = HutongGames.PlayMaker.Actions.Trigger2dEventLayerIfBool;
using Trigger2dEventLayerNoTriggers = HutongGames.PlayMaker.Actions.Trigger2dEventLayerNoTriggers;
using Trigger2dEventToParent = HutongGames.PlayMaker.Actions.Trigger2dEventToParent;

/// <summary>
/// Replays hits between the players of a two-player save. When the local player hits an object of the room, such as a
/// wall that breaks, a lever or a rock that explodes, the game of the partner replays the hit on its own copy of that
/// object, so that both worlds change in the same way. Many objects notice an attack by its touch rather than by its
/// hit, and a touch that such an object answered is replayed the same way. The copies of the partner's attacks in the
/// local game only show the attacks and leave those objects alone, so that nothing is hit twice and nothing is missed.
/// A replayed hit gives the local player nothing: no knockback, no bounce, no silk and no hit pause. What the object
/// drops is dropped in both games, so each player gets their own.
/// Knockback of enemies is local first as well: a hit of the local player knocks back an enemy at once, also when the
/// scene host controls the enemy, and the game of the scene host applies the same knockback when the hit arrives.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Binding flags for the instance methods that are hooked.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// The kinds of objects of the room that are there for the player who hits them: they fling that player off them,
    /// heal or pay them, or ring or spark against their weapon, where their own game has them. A hit on one is not
    /// sent, and the copy of the partner's attack leaves the one here alone, so each player has their own, and nothing
    /// of the partner's strikes on theirs shows here: how a strike on a pod or a balloon looked was shown in the other
    /// game from 0.4.96 to 0.4.137, a pod or a flower that bounced there while the one here stayed as it was (USER
    /// 10-30, "直接去掉样子同步，在任何地方都不要留样子同步但是各用各的了"). The bells of a music box are shared all the
    /// same (see CoopSave.PodSequences). Every other object of the room takes the partner's hits as replays of them
    /// (see <see cref="IsRoomObject"/>). The pods and the balloons, with the things of <see cref="PersonalPlaces"/>, are
    /// what was made each player's own so that playing together is not too hard, which a switch may share again later
    /// (USER 10-30, "我计划后面加个按键可以一键打开这些为了不要太难而改成各用各的物品的同步").
    /// </summary>
    private static readonly Type[] PersonalTypes = [
        typeof(BounceBalloon),
        typeof(BouncePod),
        typeof(CurrencyObjectBase),
        typeof(HealthFlyer),
        typeof(LifebloodPustule),
        typeof(ScuttlerControl),
        typeof(SpikeSlashReaction),
        typeof(TinkEffect)
    ];

    /// <summary>
    /// The kinds of objects whose hits were replayed before those of every other object of the room were. They were
    /// replayed also when the room spawned them as it loaded, which rooms do with some of them, and the other game
    /// finds a spawned one by its place and name like any other. So these count as objects of the room when spawned
    /// too (see <see cref="IsRoomObject"/>).
    /// </summary>
    private static readonly Type[] ReplayedWhenSpawnedTypes = [
        typeof(ActivatorPlatform),
        typeof(Breakable),
        typeof(BreakableHolder),
        typeof(BreakablePole),
        typeof(BreakablePoleSimple),
        typeof(ChainAttackForce),
        typeof(Grass),
        typeof(HealthCocoon),
        typeof(HitResponse),
        typeof(HitRigidbody2D),
        typeof(Lever),
        typeof(Lever_tk2d),
        typeof(RosaryCache),
        typeof(SuspendedPlatformCut)
    ];

    /// <summary>
    /// The types of objects that only take a hit while something is inside a range of theirs, such as the player. The
    /// hit of the partner passed that check in their game, so a replayed hit skips it.
    /// </summary>
    private static readonly Type[] RangeCheckedTypes = [
        typeof(Breakable),
        typeof(Lever),
        typeof(Lever_tk2d),
        typeof(SuspendedPlatformCut)
    ];

    /// <summary>
    /// The types of objects that take no other hit for a moment after one, with the field that their hit method reads to
    /// tell: when the last hit came, or when that moment ends. A replayed hit counted in the partner's game, so it goes
    /// past that moment here (see <see cref="LetReplaysPastHitPause"/>).
    /// </summary>
    private static readonly (Type Type, string Field)[] HitPauseFields = [
        (typeof(HitResponse), "lastHitTime"),
        (typeof(Breakable), "hitCooldownEndTime")
    ];

    /// <summary>
    /// The components through which the state machines of an object hear of something touching it: coming into it,
    /// staying in it or leaving it. Unity tells each of them, and each passes it on to the state machines of its object
    /// and to the actions elsewhere that listen to it. Many objects of the room notice an attack this way rather than
    /// by its hit, and then only where the attack touched them. The scripts of the projectiles that burst as a player's
    /// hit box goes into them hear of it the same way (see <see cref="FliesOn"/>).
    /// </summary>
    private static readonly Type[] TouchReceiverTypes = [
        typeof(PlayMakerTriggerEnter2D),
        typeof(PlayMakerTriggerStay2D),
        typeof(PlayMakerTriggerExit2D),
        typeof(CustomPlayMakerTriggerStay2D),
        typeof(PlayMakerUnity2DProxy),
        typeof(EnemyBullet),
        typeof(FireballProjectile)
    ];

    /// <summary>
    /// What Unity calls on <see cref="PlayMakerUnity2DProxy"/> for something coming into its object, staying in it and
    /// leaving it. The proxy passes each on to the actions of the object that listen for touches by layer or tag, so a
    /// touch sent through it says which of the three it was, after the name of the proxy and a dot.
    /// </summary>
    private const string ProxyEnter = "OnTriggerEnter2D";

    private const string ProxyStay = "OnTriggerStay2D";

    private const string ProxyExit = "OnTriggerExit2D";

    /// <summary>
    /// Whether objects of a type are there for the player who hits them, for the types that were looked up.
    /// </summary>
    private static readonly Dictionary<Type, bool> IsPersonalByType = new();

    /// <summary>
    /// The state machine that a tink tells of being struck, if it tells one (see <see cref="HitRoomTink"/>).
    /// </summary>
    private static readonly FieldInfo? TinkFsmField = typeof(TinkEffect).GetField("fsm", InstanceFlags);

    /// <summary>
    /// Whether objects of a type count as objects of the room when spawned, for the types that were looked up.
    /// </summary>
    private static readonly Dictionary<Type, bool> IsReplayedWhenSpawnedByType = new();

    /// <summary>
    /// While a hit or touch of the partner is replayed, what each range of the object had inside it in the partner's
    /// game when they struck.
    /// </summary>
    private static readonly Dictionary<TrackTriggerObjects, RangeState> ReplayedRanges = new();

    /// <summary>
    /// How many hits and touches <see cref="Traffic"/> keeps.
    /// </summary>
    private const int TrafficCapacity = 400;

    /// <summary>
    /// The hits and touches on objects of the room that went between the games lately, oldest first, with when, the
    /// scene and path of the object and what happened. <see cref="CoopStateCheck"/> shows them with a difference of the
    /// object that they were for.
    /// </summary>
    private static readonly Queue<(float Time, string Scene, string Path, string Text)> Traffic = new();

    /// <summary>
    /// The longest time that the entity is carried on for when it takes a strike or touch of the partner from where
    /// their copy was, in seconds, so that a stalled network cannot throw it across the room.
    /// </summary>
    private const float MaxStrikeCatchUp = 0.5f;

    /// <summary>
    /// The net client for sending hits.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The data of the other players, by ID.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// The game patcher, which keeps replayed hits from knocking back the local player.
    /// </summary>
    private readonly GamePatcher _gamePatcher;

    /// <summary>
    /// The entity manager, which knows the enemies that the scene host controls.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// Gets the IDs of the members that the two-player save was checked with, none outside a checked save.
    /// </summary>
    private readonly Func<IReadOnlyCollection<ushort>> _getMembers;

    /// <summary>
    /// The hooks that are registered while connected to a server.
    /// </summary>
    private readonly List<IDisposable> _hooks = [];

    /// <summary>
    /// The object that replayed hits come from, which is moved to where the attack of the partner was.
    /// </summary>
    private GameObject? _hitSource;

    /// <summary>
    /// The object that replayed hits come from when the attack of the partner moved with a body, like a thrown tool.
    /// </summary>
    private Rigidbody2D? _movingHitSource;

    /// <summary>
    /// The object that replayed touches come from, which takes the name, place and kind of the partner's attack.
    /// </summary>
    private Collider2D? _touchSource;

    /// <summary>
    /// Whether a hit or touch of the partner is being replayed.
    /// </summary>
    private static bool _isReplaying;

    /// <summary>
    /// Whether a hit or touch of another member's player is being played here as it came (see
    /// CoopSave.OnOwnCreatureStep).
    /// </summary>
    public static bool IsReplayingPartnersStrike => _isReplaying;

    /// <summary>
    /// The ID of the player whose hit or touch is being played here as it came, while
    /// <see cref="IsReplayingPartnersStrike"/>.
    /// </summary>
    public static ushort ReplayedStriker { get; private set; }

    /// <summary>
    /// The number of the strike in the game of the player who struck whose hit or touch is being played here as it
    /// came, while <see cref="IsReplayingPartnersStrike"/> (see <see cref="CoopHitUpdate.Strike"/>).
    /// </summary>
    public static uint ReplayedStrikeNumber { get; private set; }

    /// <summary>
    /// Whether this game takes, at the word of another game, a step of a creature that a blow of another player set off
    /// there, or a strike back at such a blow: it plays as the creature's own, but for the moment that the game stands
    /// still for, which is the feel of the blow, played by the game of the player who struck. The knight's parry of
    /// the user's blow stood Luminary's game still too, who was not striking it (Luminary's log of 11-19,
    /// 20:39:42.224; USER "我朋友背对着boss的刀光但是弹刀到了").
    /// </summary>
    public static bool TakesAnothersBlow { get; set; }

    /// <summary>
    /// What this game does once it is through with replaying a blow or touch of another player on an object of the
    /// room, whatever it set off here, with the object, that player and the number of the strike in their game (see
    /// CoopSave.TookOthersBlow). Not for a block that the scene host's game tells of (see RelayBlock), which comes as
    /// that game's, with the number that the blow has in the game of the player who struck.
    /// </summary>
    public static Action<GameObject, ushort, uint>? ReplayedStrike { get; set; }

    /// <summary>
    /// What this game does as a creature that every game runs by itself gives way to a blow of another player that
    /// extracts from it, with their character here, that player and the number of the blow in their game (see
    /// CoopSave.TakeOthersExtract).
    /// </summary>
    public static Action<HealthManager, GameObject, ushort, uint>? TakesOthersExtract { get; set; }

    /// <summary>
    /// Whether a creature that every game runs by itself, which an object is or is a part of, plays a move through here
    /// before steps of the scene host's that came meanwhile (see CoopSave.KeepsForAfterMove): a replay of a blow, a
    /// touch or a tink of another player on it waits until it has taken them, as they came before it there (see
    /// <see cref="HoldReplay"/>; review of 06e0bad: a blow of the scene host's player set it off on a way of its own
    /// here in the move before, and the steps from before the blow there played over that way after it).
    /// </summary>
    public static Func<GameObject, bool>? WaitsForAMove { get; set; }

    /// <summary>
    /// Whether the blow of another player that is played here now found its creature with no health left, as its state
    /// machines play its death here already, which the blow does not begin anew (see CoopSave.OnOwnCreatureStep).
    /// </summary>
    public static bool ReplayFoundNoHealth { get; private set; }

    /// <summary>
    /// Whether a creature that every game runs by itself died here already of a blow of another player, by their ID and
    /// its number in their game, as their game told (see CoopSave.DiedOfBlow).
    /// </summary>
    public static Func<HealthManager, ushort, uint, bool>? DiedOfBlow { get; set; }

    /// <summary>
    /// Whether the hit being replayed did not count on the thing that breaks in the partner's game, so it doesn't count
    /// here either (see <see cref="CoopHitUpdate.Uncounted"/>).
    /// </summary>
    private bool _replayUncounted;

    /// <summary>
    /// How long a replay of the partner's hit or touch waits at most for a thing that counts hits to wait for hits again,
    /// in seconds (see <see cref="HoldReplay"/>). The walls and the vines are back within a few tenths of a second after
    /// a hit; one that is not by then won't be, and the replay is made all the same.
    /// </summary>
    private const float HeldReplayTime = 1f;

    /// <summary>
    /// The replays of the partner's hits and touches that wait for a thing that counts hits to wait for hits again, in
    /// the order that they came, with the object and when each came (see <see cref="HoldReplay"/>).
    /// </summary>
    private readonly List<(CoopHitUpdate Update, GameObject Target, float Since)> _heldReplays = [];

    /// <summary>
    /// The replays that waited, taken out of <see cref="_heldReplays"/> to be gone through while those that still wait
    /// go back into it (see <see cref="ReleaseHeldReplays"/>).
    /// </summary>
    private readonly List<(CoopHitUpdate Update, GameObject Target, float Since)> _releasingReplays = [];

    /// <summary>
    /// The test for a state that waits for hits, kept so that it is not made anew each time it is handed on.
    /// </summary>
    private static readonly Func<FsmState, bool> ListensForHitsTest = HitMachines.ListensForHits;

    /// <summary>
    /// How deep the hits and touches of the local player's attacks on objects of the room that are being made go (see
    /// <see cref="IsMakingLocalStrike"/>).
    /// </summary>
    private static int _localStrikeDepth;

    /// <summary>
    /// Whether a hit or touch of the local player's attack on an object of the room is being made, or what goes to the
    /// partner with it is being written. A piece of the world that asks then whether a player is near asks about the
    /// player who struck, as in a game with one player (see GamePatcher.OnAlertRangeIsHeroInRange), and the partner's
    /// replay goes by what it said there.
    /// </summary>
    public static bool IsMakingLocalStrike => _localStrikeDepth > 0;

    /// <summary>
    /// The number of the strike of the local player that is being made, while <see cref="IsMakingLocalStrike"/>: each
    /// has its own, which goes with what it sends the others (see <see cref="CoopHitUpdate.Strike"/>). One made within
    /// another has its own too, and the other's is the number again once it is through.
    /// </summary>
    public static uint LocalStrikeNumber { get; private set; }

    /// <summary>
    /// The number of the last strike of the local player that was made (see <see cref="LocalStrikeNumber"/>).
    /// </summary>
    private static uint _lastLocalStrike;

    /// <summary>
    /// Marks a hit or touch of the local player's attack as being made while it lasts (see
    /// <see cref="IsMakingLocalStrike"/>), under a number of its own (see <see cref="LocalStrikeNumber"/>).
    /// </summary>
    private readonly struct LocalStrike : IDisposable {
        /// <summary>
        /// Whether this one marks anything: only a strike of the local player does.
        /// </summary>
        private readonly bool _marks;

        /// <summary>
        /// The number of the strike that this one is made within, or 0 for none.
        /// </summary>
        private readonly uint _within;

        public LocalStrike(bool marks) {
            _marks = marks;
            _within = LocalStrikeNumber;
            if (marks) {
                _localStrikeDepth++;
                LocalStrikeNumber = ++_lastLocalStrike;
            }
        }

        public void Dispose() {
            if (_marks) {
                _localStrikeDepth--;
                LocalStrikeNumber = _within;
            }
        }
    }

    /// <summary>
    /// Whose hit is being processed, for the knockback that it causes.
    /// </summary>
    private HitContext _hitContext;

    /// <summary>
    /// Whether sending a hit threw, which is only logged once.
    /// </summary>
    private bool _sendFailed;

    /// <summary>
    /// Whether looking at what a pull holds threw, which is only logged once.
    /// </summary>
    private bool _pullFailed;

    /// <summary>
    /// The copies that a pull of the local player's own holds on this step of physics, with where each stood before
    /// it, kept to tell which ones it moved (see <see cref="OnPullEnemies"/>).
    /// </summary>
    private readonly List<(Entity.Entity entity, Transform transform, Vector3 position)> _pulledCopies = [];

    /// <summary>
    /// The knockbacks of the local player's hits on copies of creatures that the scene host runs that are still going,
    /// with the entity, whose copy is drawn by its positions while it waits for the scene host to have the knockback
    /// too, the knockback carried on top (see <see cref="OnRecoilStep"/>).
    /// </summary>
    private readonly Dictionary<Recoil, Entity.Entity> _carriedHere = new();

    /// <summary>
    /// The state that each state machine was in before it first changed state during a hit or touch of the local
    /// player's attack, which tells whether the object answered it (see <see cref="AnswersAttack"/>).
    /// </summary>
    private readonly Dictionary<Fsm, FsmState?> _statesBefore = new();

    /// <summary>
    /// The counts of each state machine in <see cref="_statesBefore"/>, its numbers as they were when it first changed
    /// state, for writing down what the hit or touch counted (see <see cref="DescribeMoves"/>).
    /// </summary>
    private readonly Dictionary<Fsm, int[]> _countsBefore = new();

    /// <summary>
    /// The state machines that the last hit or touch made through <see cref="AnswersAttack"/> moved on to another state,
    /// with the state each was in before and its counts then (see <see cref="DescribeMoves"/>).
    /// </summary>
    private readonly List<(Fsm Fsm, FsmState? From, int[]? Counts)> _lastMoves = [];

    /// <summary>
    /// Whether a hit or touch of the local player's attack is being made, while the states are written down.
    /// </summary>
    private bool _watchingStates;

    /// <summary>
    /// The entity whose copy the local player's hit is landing on, while the hit is made (see <see cref="HitCopy"/>).
    /// </summary>
    private Entity.Entity? _copyBeingHit;

    /// <summary>
    /// What the parts of <see cref="_copyBeingHit"/> told its state machines during the hit: the index of each state
    /// machine and the event, in the order they were told.
    /// </summary>
    private List<(byte FsmIndex, string EventName)> _toldCopy = [];

    /// <summary>
    /// The state machine of the room that a tink of the local player's hit tells of it, while the hit is made (see
    /// <see cref="HitRoomTink"/>).
    /// </summary>
    private PlayMakerFSM? _toldByTink;

    /// <summary>
    /// What the tink told <see cref="_toldByTink"/> during the hit and it answered: each event, with the dice as it was
    /// told.
    /// </summary>
    private readonly List<(string EventName, int[] Dice)> _toldRoom = [];

    /// <summary>
    /// What listens for the direction a tink or a hit response was struck in (see <see cref="OnSendHitInDirection"/>).
    /// </summary>
    private static readonly FieldInfo? HitInDirectionField =
        typeof(HitResponseBase).GetField("HitInDirection", InstanceFlags);

    /// <summary>
    /// Whether the hit being made is one of the local player's on an object of the room that is there for the player
    /// who strikes it, such as a tink (see <see cref="HitAsLocal"/>).
    /// </summary>
    private bool _localPersonalHit;

    /// <summary>
    /// Whether a hit of the partner in a direction is being played here (see <see cref="ReplayHitInDirection"/>).
    /// </summary>
    private bool _replayingDirection;

    /// <summary>
    /// The stand-in for what the partner struck a tink with, and the object it sits under (see
    /// <see cref="ReplayHitInDirection"/>).
    /// </summary>
    private GameObject? _directionSource, _directionSourceRoot;

    /// <summary>
    /// Whether an FSM of a boss room hears no sign of a player in a state, because not every player is in the room yet
    /// (BossRoomCoop.ShutsOutSign).
    /// </summary>
    public Func<Fsm, string?, bool>? ShutsOutSign { get; set; }

    /// <summary>
    /// Event raised when a player's attack reaches a creature in this room: one of the local player's, or one of
    /// another player's as this game hears of it - a copy of their attack that reaches the creature here, or what their
    /// hit on a creature that both games keep looked like. With the creature and what struck the hit, if this game
    /// knows, for the outline of the player's own hero in a fight (FightOutline), which goes on while a creature that
    /// was hit is alive.
    /// </summary>
    public event Action<HealthManager, GameObject?>? CreatureHitEvent;

    public CoopHits(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        GamePatcher gamePatcher,
        EntityManager entityManager,
        Func<IReadOnlyCollection<ushort>> getMembers
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _gamePatcher = gamePatcher;
        _entityManager = entityManager;
        _getMembers = getMembers;
        Entity.Entity.FigureOf = FigureOf;
    }

    /// <summary>
    /// Whether the two-player save was checked with anyone, which is what has the local player's hits on shared
    /// things go to the others rather than stay in this game.
    /// </summary>
    private bool HasMembers => _getMembers().Count > 0;

    /// <summary>
    /// The checked members who are in this room, by ID: the games that the local player's hits go to.
    /// </summary>
    private List<ushort> GetRoomMembers() {
        var members = new List<ushort>();
        foreach (var id in _getMembers()) {
            if (_playerData.TryGetValue(id, out var member) && member.IsInLocalScene) {
                members.Add(id);
            }
        }

        members.Sort();
        return members;
    }

    /// <summary>
    /// Whether any checked member is in this room to be sent a hit.
    /// </summary>
    private bool IsAnyMemberInRoom() {
        foreach (var id in _getMembers()) {
            if (_playerData.TryGetValue(id, out var member) && member.IsInLocalScene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Sends a hit to every checked member in this room: the first of them gets the update itself and every other one
    /// a copy of its own, since an update is queued as it is and goes to the one player it names. A hit that only the
    /// scene host takes, like a knockback, goes to all of them too, because nothing here knows which of them is the
    /// scene host; the others leave it be (<see cref="ApplyKnockback"/>).
    /// </summary>
    /// <param name="update">The update.</param>
    /// <param name="except">A member who is not sent it, like the player whose hit it is.</param>
    /// <returns>Whether anyone was there to send it to.</returns>
    private bool SendToRoomMembers(CoopHitUpdate update, ushort? except = null) {
        var members = GetRoomMembers();
        if (except is { } id) {
            members.Remove(id);
        }

        if (members.Count == 0) {
            return false;
        }

        update.TargetId = members[0];
        _netClient.UpdateManager.SetCoopHitUpdate(update);
        for (var i = 1; i < members.Count; i++) {
            var copy = update.Copy();
            copy.TargetId = members[i];
            _netClient.UpdateManager.SetCoopHitUpdate(copy);
        }

        return true;
    }

    /// <summary>
    /// Registers the hooks that send, filter and replay hits.
    /// </summary>
    public void RegisterHooks() {
        Entity.Component.HealthManagerComponent.OwnTagPut += OnOwnTagPut;
        Entity.Entity.CopyTouchedLocalPlayer += OnCopyTouchedLocalPlayer;
        Entity.Entity.CopyToldByLocalTalk += OnCopyToldByLocalTalk;
        Entity.Entity.CopyWokenByLocalPlayer += OnCopyWokenByLocalPlayer;
        Entity.Entity.CopyHeardOwnSign += OnCopyHeardOwnSign;
        Entity.Entity.TalkLedTo += OnTalkLedTo;
        Entity.Entity.CatchWentOn += OnCatchWentOn;
        Entity.Entity.CopyPartStruck += OnCopyPartStruck;
        Entity.Entity.LedCatchStruckFree += OnLedCatchStruckFree;

        AddILHook(
            typeof(DamageEnemies).GetMethod("ProcessDamageBuffer", InstanceFlags),
            DamageEnemiesOnProcessDamageBuffer
        );
        AddHook(
            typeof(HarpoonHook).GetMethod(nameof(HarpoonHook.HookEnd), InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HarpoonHook>, HarpoonHook>(OnHookEnd)
        );

        foreach (var type in RangeCheckedTypes) {
            AddILHook(
                type.GetMethod(
                    nameof(IHitResponder.Hit), InstanceFlags | BindingFlags.DeclaredOnly, null, [typeof(HitInstance)], null
                ),
                SkipRangeCheckWhileReplaying
            );
        }

        foreach (var (type, field) in HitPauseFields) {
            AddILHook(
                type.GetMethod(
                    nameof(IHitResponder.Hit), InstanceFlags | BindingFlags.DeclaredOnly, null, [typeof(HitInstance)], null
                ),
                il => LetReplaysPastHitPause(il, type, field)
            );
        }

        AddHook(
            typeof(HeroController).GetMethod(
                nameof(HeroController.AddSilk),
                InstanceFlags,
                null,
                [typeof(int), typeof(bool), typeof(SilkSpool.SilkAddSource), typeof(bool)],
                null
            ),
            new Action<Action<HeroController, int, bool, SilkSpool.SilkAddSource, bool>, HeroController, int, bool,
                SilkSpool.SilkAddSource, bool>(OnAddSilk)
        );
        AddHook(
            typeof(global::GameManager).GetMethod(
                nameof(global::GameManager.FreezeMoment),
                InstanceFlags,
                null,
                [typeof(FreezeMomentTypes), typeof(Action)],
                null
            ),
            new Action<Action<global::GameManager, FreezeMomentTypes, Action?>, global::GameManager, FreezeMomentTypes,
                Action?>(OnFreezeMoment)
        );
        AddHook(
            typeof(Recoil).GetMethod(
                nameof(Recoil.RecoilByDirection), InstanceFlags, null, [typeof(int), typeof(float)], null
            ),
            new Action<Action<Recoil, int, float>, Recoil, int, float>(OnRecoilByDirection)
        );
        AddHook(
            typeof(Recoil).GetMethod("UpdatePhysics", InstanceFlags, null, [typeof(float)], null),
            new Action<Action<Recoil, float>, Recoil, float>(OnRecoilStep)
        );
        AddHook(
            typeof(RecoilEnemiesToRadius).GetMethod("FixedUpdate", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<RecoilEnemiesToRadius>, RecoilEnemiesToRadius>(OnPullEnemies)
        );
        AddHook(
            typeof(TrackTriggerObjects).GetMethod("get_InsideCount", InstanceFlags),
            new Func<Func<TrackTriggerObjects, int>, TrackTriggerObjects, int>(OnInsideCount)
        );
        AddHook(
            typeof(ThreadSpinner).GetMethod("AddSilkDelayed", InstanceFlags),
            new Func<Func<ThreadSpinner, IEnumerator>, ThreadSpinner, IEnumerator>(OnThreadSpinnerAddSilkDelayed)
        );
        AddHook(
            typeof(Fsm).GetMethod("SwitchState", InstanceFlags, null, [typeof(FsmState)], null),
            new Action<Action<Fsm, FsmState>, Fsm, FsmState>(OnSwitchState)
        );
        AddHook(
            typeof(PlayMakerFSM).GetMethod(nameof(PlayMakerFSM.SendEvent), InstanceFlags, null, [typeof(string)], null),
            new Action<Action<PlayMakerFSM, string>, PlayMakerFSM, string>(OnFsmSendEvent)
        );

        // The dice that go with what the local player sets off and come with what the partner did
        foreach (var (method, detour) in SharedDice.GetHooks()) {
            AddHook(method, detour);
        }

        AddHook(
            GetTouchMethod(typeof(PlayMakerTriggerEnter2D), "OnTriggerEnter2D"),
            new Action<Action<PlayMakerTriggerEnter2D, Collider2D>, PlayMakerTriggerEnter2D, Collider2D>(OnTouchEnter)
        );
        AddHook(
            GetTouchMethod(typeof(PlayMakerTriggerStay2D), "OnTriggerStay2D"),
            new Action<Action<PlayMakerTriggerStay2D, Collider2D>, PlayMakerTriggerStay2D, Collider2D>(OnTouchStay)
        );
        AddHook(
            GetTouchMethod(typeof(PlayMakerTriggerExit2D), "OnTriggerExit2D"),
            new Action<Action<PlayMakerTriggerExit2D, Collider2D>, PlayMakerTriggerExit2D, Collider2D>(OnTouchExit)
        );
        AddHook(
            GetTouchMethod(typeof(CustomPlayMakerTriggerStay2D), "OnTriggerStay2D"),
            new Action<Action<CustomPlayMakerTriggerStay2D, Collider2D>, CustomPlayMakerTriggerStay2D, Collider2D>(
                OnCustomTouchStay
            )
        );
        AddHook(
            GetTouchMethod(typeof(PlayMakerUnity2DProxy), ProxyEnter),
            new Action<Action<PlayMakerUnity2DProxy, Collider2D>, PlayMakerUnity2DProxy, Collider2D>(OnProxyTouchEnter)
        );
        AddHook(
            GetTouchMethod(typeof(PlayMakerUnity2DProxy), ProxyStay),
            new Action<Action<PlayMakerUnity2DProxy, Collider2D>, PlayMakerUnity2DProxy, Collider2D>(OnProxyTouchStay)
        );
        AddHook(
            GetTouchMethod(typeof(PlayMakerUnity2DProxy), ProxyExit),
            new Action<Action<PlayMakerUnity2DProxy, Collider2D>, PlayMakerUnity2DProxy, Collider2D>(OnProxyTouchExit)
        );
        AddHook(
            typeof(HeroController).GetMethod(
                nameof(HeroController.NailHitEnemy),
                InstanceFlags,
                null,
                [typeof(HealthManager), typeof(HitInstance)],
                null
            ),
            new Action<Action<HeroController, HealthManager, HitInstance>, HeroController, HealthManager, HitInstance>(
                OnNailHitEnemy
            )
        );
        AddHook(
            typeof(DamageEnemies).GetMethod(
                "DoDamage", InstanceFlags, null, [typeof(GameObject), typeof(bool)], null
            ),
            new Func<Func<DamageEnemies, GameObject, bool, bool>, DamageEnemies, GameObject, bool, bool>(OnDoDamage)
        );

        // Hooked by the game patcher, before the tink's own rewritten method that calls it (GamePatcher)
        GamePatcher.HitInDirectionDetour = OnSendHitInDirection;

        RegisterThrownHooks();
        RegisterSignalHooks();
        RegisterLossHooks();
        RegisterOwnTagHooks();
        RegisterBreakHooks();
        RegisterLagHitHooks();
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += WatchKnocks;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += ReleaseHeldReplays;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += UpdateChasers;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += UpdateEarlyThingStrikes;
    }

    /// <summary>
    /// Disposes the hooks and the objects that replayed hits come from.
    /// </summary>
    public void DeregisterHooks() {
        Entity.Component.HealthManagerComponent.OwnTagPut -= OnOwnTagPut;
        Entity.Entity.CopyTouchedLocalPlayer -= OnCopyTouchedLocalPlayer;
        Entity.Entity.CopyToldByLocalTalk -= OnCopyToldByLocalTalk;
        Entity.Entity.CopyWokenByLocalPlayer -= OnCopyWokenByLocalPlayer;
        Entity.Entity.CopyHeardOwnSign -= OnCopyHeardOwnSign;
        GamePatcher.HitInDirectionDetour = null;
        Entity.Entity.TalkLedTo -= OnTalkLedTo;
        Entity.Entity.CatchWentOn -= OnCatchWentOn;
        Entity.Entity.CopyPartStruck -= OnCopyPartStruck;
        Entity.Entity.LedCatchStruckFree -= OnLedCatchStruckFree;

        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
        _carriedHere.Clear();
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= WatchKnocks;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= ReleaseHeldReplays;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= UpdateChasers;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= UpdateEarlyThingStrikes;
        _heldReplays.Clear();
        _earlyChases.Clear();
        _earlyThingStrikes.Clear();
        _heldChasers.Clear();
        _releasingReplays.Clear();
        _knockWatches.Clear();
        DeregisterThrownHooks();
        DeregisterBreakHooks();
        _isReplaying = false;
        _hitContext = HitContext.None;
        ReplayedRanges.Clear();

        if (_hitSource != null) {
            Object.Destroy(_hitSource);
        }

        if (_movingHitSource != null) {
            Object.Destroy(_movingHitSource.gameObject);
        }

        if (_touchSource != null) {
            Object.Destroy(_touchSource.gameObject);
        }

        if (_directionSourceRoot != null) {
            Object.Destroy(_directionSourceRoot);
        }

        _hitSource = null;
        _movingHitSource = null;
        _touchSource = null;
        _directionSource = null;
        _directionSourceRoot = null;
    }

    /// <summary>
    /// Replays a hit or touch of the partner on the local copy of the object that they hit or touched, or applies the
    /// knockback of their hit on an enemy.
    /// </summary>
    public void OnCoopHitUpdate(CoopHitUpdate update) {
        if (!_getMembers().Contains(update.PlayerId) || !_playerData.TryGetValue(update.PlayerId, out var member) ||
            !member.IsInLocalScene) {
            return;
        }

        if (update.Kind == CoopHitKind.EnemyKnockback) {
            ApplyKnockback(update);
            return;
        }

        if (update.Kind == CoopHitKind.EnemyHitEffect) {
            ApplyHitEffect(update);
            return;
        }

        if (update.Kind == CoopHitKind.EnemyBlockEffect) {
            ApplyBlockEffect(update);
            return;
        }

        // A strike on a thing that a creature here has not thrown yet, as this game is a moment behind, waits for it
        if (WaitsForItsThing(update)) {
            return;
        }

        if (update.Kind == CoopHitKind.EnemyTag) {
            ApplyTag(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectTouch) {
            ReplayTouch(update);
            return;
        }

        if (update.Kind is CoopHitKind.EntityTouch or CoopHitKind.EntitySetOff) {
            ApplyEntityTouch(update);
            return;
        }

        if (update.Kind == CoopHitKind.EntityInput) {
            ApplyEntityInput(update);
            return;
        }

        if (update.Kind == CoopHitKind.EntityTalkEnd) {
            ApplyEntityTalkEnd(update);
            return;
        }

        if (update.Kind == CoopHitKind.EntityCatchState) {
            ApplyEntityCatchState(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectEvents) {
            ReplayObjectEvents(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectDirection) {
            ReplayHitInDirection(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectHurtPlayer) {
            ReplayHurt(update);
            return;
        }

        if (update.Kind == CoopHitKind.ThrownChase) {
            ApplyThrownChase(update);
            return;
        }

        if (update.Kind == CoopHitKind.EntityStruckFree) {
            ApplyStruckFree(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectSignWalk) {
            WalkSignHere(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectBreak) {
            BreakAsTold(update);
            return;
        }

        if (update.Kind == CoopHitKind.ThrownCatch) {
            ShowThrownCatch(update);
            return;
        }

        ReplayHit(update);
    }

    /// <summary>
    /// Replays a hit of the partner's attack on the local copy of the object of the room that it hit, through the same
    /// part that took it in their game.
    /// </summary>
    /// <param name="update">The hit.</param>
    /// <param name="waited">For a replay that waited for its thing to wait for hits again, how long it waited, in
    /// seconds; null for one that has just come (see <see cref="HoldReplay"/>).</param>
    private void ReplayHit(CoopHitUpdate update, float? waited = null) {
        var type = typeof(IHitResponder).Assembly.GetType(update.Responder);
        if (type == null || !typeof(IHitResponder).IsAssignableFrom(type)) {
            NotReplayed(update, "hit", "that kind of object is unknown here");
            return;
        }

        if (IsPersonal(type)) {
            return;
        }

        var target = FindPlace(update);
        if (target == null) {
            // What a summon lost there before it is made here it loses here too
            if (update.Took != 0 && OwnCreatures.IsSummonPlace(update.Path)) {
                OwnLosses.OweToSummon(update.Path, update.Took, update.Sets);
            }

            NotReplayed(update, "hit", "the object is not here");
            return;
        }

        var components = target.GetComponents(type);
        if (update.Index >= components.Length) {
            NotReplayed(update, "hit", $"the object has only {components.Length} parts of that kind here");
            return;
        }

        var component = components[update.Index];
        if (component is not IHitResponder responder) {
            return;
        }

        // One that is not out here yet loses what it lost there all the same
        if (component is Behaviour { isActiveAndEnabled: false }) {
            if (component is HealthManager notOut && OwnCreatures.OwningHealth(notOut) != null) {
                OwnLosses.TakeOff(notOut, update.Took, update.Sets);
            }

            NotReplayed(update, "hit", "the object is switched off here");
            return;
        }

        if (!IsRoomObject(component)) {
            NotReplayed(update, "hit", "the object is not a part of the room here");
            return;
        }

        // The blow that a creature died of there, whose death came before it and is played here
        if (component is HealthManager dead && !update.FromSceneHost &&
            DiedOfBlow?.Invoke(dead, update.PlayerId, update.Strike) == true) {
            NotReplayed(update, "hit", "the creature died of it there, and as told here");
            ReplayedStrike?.Invoke(component.gameObject, update.PlayerId, update.Strike);
            return;
        }

        if (waited == null && HoldReplay(update, target)) {
            return;
        }

        if (!TryReadHit(update.Hit, out var hit, out var source)) {
            Logger.Warn($"Could not read a hit of the partner on {update.Path}");
            return;
        }

        var sourceObject = GetHitSource(source);
        hit.Source = sourceObject;
        PutThrownWhereItWas(target, update);

        // A blow on a creature that every game runs by itself goes here as it went in the game of the player who
        // struck, which says whether the creature blocked it there or kept the nail off itself there, and is not judged
        // again by what the creature does here as it comes (USER 11-17 "这一刀有没有让怪物掉血本来就要让房主知道的吧", "不
        // 需要重放啊", "就让客机说有没有被挡住"). One that it took there it takes here as the wound that it was (see
        // TakeAsWound), and one that it kept off so there it takes nothing of here either (see TakeAsImmune). One
        // that it blocked there takes no health anywhere, and is the scene host's game's to tell (USER 11-17 "我觉得应该
        // 是房主跟其他人说boss的这一招格挡挡到了"): that game blocks it as the game does and tells the others (see
        // RelayBlock), who block it so too as they are told (see TakeAsBlock), and leave be the word of the player who
        // struck
        if (component is HealthManager guard && update.Blocked && !update.FromSceneHost &&
            OwnCreatures.FollowsSceneHost(guard.gameObject)) {
            NotReplayed(update, "hit", "the creature blocked it there, which the scene host's game tells");
            return;
        }

        // A blow of the partner on a creature that every game runs by itself counts for this player's journal too, as a
        // blow of the player does (see OwnCreatures.AwardJournalKill)
        if (component is HealthManager ownHealth && OwnCreatures.OwningHealth(ownHealth) != null) {
            OwnCreatures.AwardJournalKill(ownHealth);
        }

        var response = default(IHitResponder.HitResponse);
        bool answered;
        _isReplaying = true;
        ReplayedStriker = update.PlayerId;
        ReplayedStrikeNumber = update.Strike;
        _replayUncounted = update.Uncounted;
        try {
            // An object that takes a hit only while the player is near goes by where the partner stood in their game
            SetReplayedRanges(target, source.Ranges);
            var striker = _playerData.TryGetValue(update.PlayerId, out var partner) ? partner.PlayerObject : null;
            using var loss = new Loss(component as HealthManager, update);
            Func<IHitResponder.HitResponse> strike = component is not HealthManager creature
                ? () => responder.Hit(hit)
                : update.Blocked
                    ? () => TakeAsBlock(creature, hit)
                    : update.ExtraDamage
                        ? () => TakeAsExtraDamage(creature, hit, update.Tag)
                        : update.Immune
                            ? () => TakeAsImmune(creature)
                            : HitCounters.Extracts(creature, hit) && OwnCreatures.Has(creature.gameObject)
                                ? () => TakeAsExtract(creature, striker, update.PlayerId, update.Strike)
                                : () => TakeAsWound(creature, hit);
            answered = AnswersAttack(() => _gamePatcher.RunAsRemoteHit(
                () => SharedDice.Throw(
                    source.Dice, () => response = HitRoomObject(strike, component, striker, source.Beside)
                )
            ), source.HitName);
        } catch (Exception e) {
            Logger.Warn($"Could not replay a hit of the partner on {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, $"got a hit on {update.Responder}, whose replay failed");
            return;
        } finally {
            _isReplaying = false;
            _replayUncounted = false;
            ReplayedRanges.Clear();

            if (_movingHitSource != null) {
                _movingHitSource.linearVelocity = Vector2.zero;
            }
        }

        NoteReplayed(
            update, "hit", response.response != IHitResponder.Response.None || answered, DescribeMoves(component),
            waited
        );

        // The scene host's game tells the others of a block of another member's player that it took (see above). One
        // that it told of names no blow of the scene host's player: the number is the striker's (review of 1655e30: a
        // third game counted the scene host's word of no health at once, by the number of a block of a partner's blow)
        if (update.Blocked && !update.FromSceneHost && OwnCreatures.RunsHere(component.gameObject)) {
            RelayBlock(update);
        }

        if (!update.FromSceneHost) {
            ReplayedStrike?.Invoke(component.gameObject, update.PlayerId, update.Strike);
        }
    }

    /// <summary>
    /// Tells the members in the room but the player who struck that a creature that every game runs by itself blocked a
    /// blow of that player's, as the scene host's game, which took the block from them (see ReplayHit): each of them
    /// blocks it as the game does (see TakeAsBlock).
    /// </summary>
    private void RelayBlock(CoopHitUpdate update) {
        var told = update.Copy();
        told.FromSceneHost = true;
        if (SendToRoomMembers(told, update.PlayerId)) {
            NoteTraffic(
                update.Scene, update.Path, $"told the others that the creature blocked a hit on {update.Responder}"
            );
        }
    }

    /// <summary>
    /// Keeps a replay of the partner's hit or touch on a thing that counts hits for later, while the thing does not wait
    /// for hits but comes back to it by itself, as it does while it plays the last hit that it took. The hit counted in
    /// the partner's game, so it counts here too, once the thing waits for hits again: two hits that came a moment apart
    /// there arrive together here after a lost packet, or the partner's hit comes right after one of this player's own,
    /// and a vine took the first and turned the second away in one game only. It opened in one game and stood in the
    /// other (USER 10-29, "两边没有同时破墙，我都进去了，她还在外面打门"). The same as <see cref="LetReplaysPastHitPause"/>
    /// does for the game's own breakable things. A replay that comes while others for the same thing wait, waits behind
    /// them, and so does one on a creature that plays a move through here (see <see cref="WaitsForAMove"/>).
    /// </summary>
    /// <returns>Whether the replay waits.</returns>
    private bool HoldReplay(CoopHitUpdate update, GameObject target) {
        if (!IsHeld(target) && !IsBetweenHits(target) && WaitsForAMove?.Invoke(target) != true) {
            return false;
        }

        _heldReplays.Add((update, target, Time.unscaledTime));
        return true;
    }

    /// <summary>
    /// Whether a replay for an object waits (see <see cref="HoldReplay"/>).
    /// </summary>
    private bool IsHeld(GameObject target) {
        foreach (var held in _heldReplays) {
            if (held.Target == target) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state machine of an object that counts hits does not wait for one right now, but comes back to waiting
    /// by itself, as it does while it plays the last hit that it took.
    /// </summary>
    private static bool IsBetweenHits(GameObject target) {
        foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
            if (fsm != null && fsm.isActiveAndEnabled && fsm.Fsm is { Started: true, ActiveState: { } state } &&
                !HitMachines.ListensForHits(state) && HitMachines.CountsHits(fsm) &&
                HitMachines.FindOnWay(fsm, state, ListensForHitsTest) != null) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Makes the replays that waited, in the order that they came, each once its thing waits for hits again or once it
    /// waited long enough (see <see cref="HoldReplay"/>). One whose object is gone is not made: its room went away
    /// while it waited.
    /// </summary>
    private void ReleaseHeldReplays() {
        if (_heldReplays.Count == 0) {
            return;
        }

        _releasingReplays.AddRange(_heldReplays);
        _heldReplays.Clear();
        var now = Time.unscaledTime;
        try {
            foreach (var held in _releasingReplays) {
                var update = held.Update;
                var what = update.Kind switch {
                    CoopHitKind.ObjectTouch => "touch",
                    CoopHitKind.ObjectEvents => "events",
                    _ => "hit"
                };
                if (held.Target == null) {
                    NoteTraffic(
                        update.Scene, update.Path,
                        $"got a {what} through {update.Responder}, not replayed: the object went away while it waited"
                    );
                    continue;
                }

                // Behind another for the same thing that still waits, or the thing is still between hits, which events
                // do not wait for, or its creature still plays a move through here
                var waited = now - held.Since;
                var waits = IsHeld(held.Target) || WaitsForAMove?.Invoke(held.Target) == true ||
                            (update.Kind != CoopHitKind.ObjectEvents && IsBetweenHits(held.Target));
                if (waited < HeldReplayTime && waits) {
                    _heldReplays.Add(held);
                    continue;
                }

                if (update.Kind == CoopHitKind.ObjectTouch) {
                    ReplayTouch(update, waited);
                } else if (update.Kind == CoopHitKind.ObjectEvents) {
                    ReplayObjectEvents(update, waited);
                } else {
                    ReplayHit(update, waited);
                }
            }
        } finally {
            _releasingReplays.Clear();
        }
    }

    /// <summary>
    /// Creates an IL hook, logging an error instead of throwing if the method does not exist or can't be hooked.
    /// </summary>
    private void AddILHook(MethodInfo? method, ILContext.Manipulator manipulator) {
        if (method == null) {
            Logger.Error($"Could not find the method for {manipulator.Method.Name}; hook was not registered");
            return;
        }

        try {
            _hooks.Add(new ILHook(method, manipulator));
        } catch (Exception e) {
            Logger.Error($"Could not hook {method.DeclaringType?.Name}#{method.Name}:\n{e}");
        }
    }

    /// <summary>
    /// Creates a hook, logging an error instead of throwing if the method does not exist or can't be hooked.
    /// </summary>
    private void AddHook(MethodInfo? method, Delegate detour) {
        if (method == null) {
            Logger.Error($"Could not find the method for {detour.Method.Name}; hook was not registered");
            return;
        }

        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {method.DeclaringType?.Name}#{method.Name}:\n{e}");
        }
    }

    /// <summary>
    /// IL hook that lets <see cref="OnDamagerHit"/> make each hit of an attack on the objects it touched.
    /// </summary>
    private void DamageEnemiesOnProcessDamageBuffer(ILContext il) {
        try {
            var c = new ILCursor(il);

            c.GotoNext(
                MoveType.Before,
                i => i.MatchCallvirt(typeof(IHitResponder), nameof(IHitResponder.Hit))
            );

            // Replace the call of IHitResponder.Hit with a call that also gets the attack
            c.Remove();
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<IHitResponder, HitInstance, DamageEnemies, IHitResponder.HitResponse>>(OnDamagerHit);
        } catch (Exception e) {
            Logger.Error($"Could not change DamageEnemies#ProcessDamageBuffer IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook for the hit method of an object that only takes hits in a range, which lets replayed hits skip the check
    /// of that range.
    /// </summary>
    private void SkipRangeCheckWhileReplaying(ILContext il) {
        try {
            var c = new ILCursor(il);
            var found = false;

            while (c.TryGotoNext(
                       MoveType.Before,
                       i => i.MatchCallvirt(typeof(TrackTriggerObjects), "get_IsInside")
                   )) {
                c.Remove();
                c.EmitDelegate<Func<TrackTriggerObjects, bool>>(trigger => _isReplaying || trigger.IsInside);
                found = true;
            }

            if (!found) {
                Logger.Warn($"Could not find the range check in {il.Method.DeclaringType.Name}#{il.Method.Name}");
            }
        } catch (Exception e) {
            Logger.Error($"Could not change the range check of {il.Method.DeclaringType.Name}#{il.Method.Name}:\n{e}");
        }
    }

    /// <summary>
    /// IL hook for the hit method of an object that takes no other hit for a moment after one (see
    /// <see cref="HitPauseFields"/>), which lets a replayed hit through that moment. The hit counted in the partner's
    /// game, so it counts here too: two hits that came a moment apart there can arrive closer together here, or in one
    /// frame after a slow one, and the second was turned away (USER 10-26: a lamp struck twice by one throw of the
    /// needle). A replayed hit still starts that moment here, so a hit of the local player right after it is turned
    /// away, and is then not sent either.
    /// </summary>
    private void LetReplaysPastHitPause(ILContext il, Type type, string field) {
        try {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(MoveType.After, i => i.MatchLdfld(type, field))) {
                Logger.Warn($"Could not find the moment after a hit in {type.Name}#{il.Method.Name}");
                return;
            }

            // When the last hit came, or when the moment after it ends, as long ago as can be for a replayed hit. A
            // thing that breaks and didn't count the hit in the partner's game is still in that moment for it here
            if (type == typeof(Breakable)) {
                c.EmitDelegate<Func<double, double>>(time => !_isReplaying ? time
                    : _replayUncounted ? double.PositiveInfinity : double.NegativeInfinity);
            } else {
                c.EmitDelegate<Func<double, double>>(time => _isReplaying ? double.NegativeInfinity : time);
            }
        } catch (Exception e) {
            Logger.Error($"Could not change the moment after a hit in {type.Name}#{il.Method.Name}:\n{e}");
        }
    }

    /// <summary>
    /// Hook for <see cref="HeroController.AddSilk(int, bool, SilkSpool.SilkAddSource, bool)"/>, which keeps a replayed
    /// hit, or the copy of a swing of the partner, from giving the local player silk.
    /// </summary>
    private void OnAddSilk(
        Action<HeroController, int, bool, SilkSpool.SilkAddSource, bool> orig,
        HeroController self,
        int amount,
        bool heroEffect,
        SilkSpool.SilkAddSource source,
        bool forceCanBindEffect
    ) {
        // The second of these is what a silk barrier is paid out of. The copy of the partner's swing is a real swing
        // here, and the things it is allowed to touch take its hit for real: that is how the barrier the two of them
        // are cutting through comes down for both of them, which is what it is for. What it must not do is pay. The
        // silk is handed out by the barrier itself, a piece at a time as it is cut, so one player cutting paid both
        // of them - and it cannot be taken out of the barrier, since the barrier here is the same one the player
        // whose swing it really is will cut through themselves.
        if (_isReplaying || _hitContext == HitContext.Remote) {
            return;
        }

        orig(self, amount, heroEffect, source, forceCanBindEffect);
    }

    /// <summary>
    /// Hook for the number of things inside a range of an object, which gives the ranges of an object whose hit or
    /// touch is being replayed the number they had in the game of the partner who struck. An object that takes a hit
    /// only while the player is near counts the player of its own game, and here that is the player who did not strike.
    /// </summary>
    private int OnInsideCount(Func<TrackTriggerObjects, int> orig, TrackTriggerObjects self) {
        return _isReplaying && ReplayedRanges.TryGetValue(self, out var range) ? range.Inside : orig(self);
    }

    /// <summary>
    /// While a hit or touch of the partner is replayed, what an alert range of the object said in their game when they
    /// struck: whether a player was near. What such a range says here goes by who stands where in this game. Asked by
    /// the answer that <see cref="GamePatcher"/> gives for alert ranges.
    /// </summary>
    /// <param name="alertRange">The alert range.</param>
    /// <param name="inRange">What it said in the partner's game.</param>
    /// <returns>Whether the range is one of the object whose hit or touch is being replayed.</returns>
    public static bool TryGetReplayedInRange(AlertRange alertRange, out bool inRange) {
        var replayed = ReplayedRanges.TryGetValue(alertRange, out var range);
        inRange = range.InRange;
        return replayed;
    }

    /// <summary>
    /// Hook for the routine that pays the silk of a spool a moment after it was hit, which keeps a replayed hit of the
    /// partner from paying the local player. The routine pays when the replay is over and <see cref="OnAddSilk"/> can
    /// no longer tell whose hit it was, so it is not started for one at all.
    /// </summary>
    private IEnumerator OnThreadSpinnerAddSilkDelayed(Func<ThreadSpinner, IEnumerator> orig, ThreadSpinner self) {
        return _isReplaying || _hitContext == HitContext.Remote ? Array.Empty<object>().GetEnumerator() : orig(self);
    }

    /// <summary>
    /// Hook for <see cref="HeroController.NailHitEnemy"/>, which keeps a replayed hit, or the copy of a swing of the
    /// partner, from paying the local player for landing it.
    ///
    /// This is what the health of an enemy calls on the player who hit it, and everything it hands out it hands to
    /// <see cref="HeroController.instance"/> - healing on a hit, the time a crest's own state is kept alive for, the
    /// effect that goes with it. In a game with one player that is the only player there is.
    ///
    /// Enemies that both games keep a copy of never reach it from a copy of the partner's swing, because such a copy
    /// is turned away before it touches them at all. Enemies that are not kept in step are a different matter: each
    /// game runs its own, and the copy of the swing is exactly what makes the one here take the same hit as the one
    /// over there. That is wanted. What is not wanted is that it pays for it twice - once over there to the player
    /// who really swung, and once here to the player who did not.
    /// </summary>
    private void OnNailHitEnemy(
        Action<HeroController, HealthManager, HitInstance> orig,
        HeroController self,
        HealthManager target,
        HitInstance hit
    ) {
        if (_isReplaying || _hitContext == HitContext.Remote) {
            return;
        }

        orig(self, target, hit);
    }

    /// <summary>
    /// Has a copy of the partner's attack strike without the crest of this game's player. The game works out what the
    /// crest does to a strike of the hero from the one hero it knows, this game's own (DamageEnemies.DoDamage): the
    /// critical hits of the wanderer's crest, the rage of the beast's, the combo of the hunter's and the strength a
    /// taunt leaves - and a copy of the partner's swing is a strike of the hero to it. So the partner's swings landed
    /// this player's critical hits here, with their flash and their sound, where the partner had none, and used up a
    /// critical hit or the strength of a taunt that this player had waiting (USER 10-29: "我朋友用猎手纹章，在我这里打出了
    /// 漫游者纹章的暴击效果，音效和特效。但是我朋友那边就没有"). While the copy works out its strike they are taken off this
    /// player and put back right after: nothing else runs in between, as the strike is only kept for later then. What
    /// the partner's own crest did to their strike is shown from their game (<see cref="ShowCrestLooks"/>).
    /// </summary>
    private static bool OnDoDamage(
        Func<DamageEnemies, GameObject, bool, bool> orig,
        DamageEnemies self,
        GameObject target,
        bool isFirstHit
    ) {
        var hero = HeroController.instance;
        if (hero == null) {
            return orig(self, target, isFirstHit);
        }

        if (!RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            // An attack works out whether it is the hero's as it starts, which the game does the frame after it first
            // came out: a blow of the hero's own before that was no player's, and took no health where this game isn't
            // the scene host's (the friend's first dash of the harpoon that evening, log of 12-01 20:14:53.447)
            if (!self.started && self.transform.IsChildOf(hero.transform)) {
                self.sourceIsHero = true;
            }

            return orig(self, target, isFirstHit);
        }

        var wanderer = hero.WandererState;
        var warrior = hero.warriorState;
        var hunter = hero.hunterUpgState;
        var taunt = hero.silkTauntEffectTimeLeft;
        try {
            var noCritical = wanderer;
            noCritical.QueuedNextHitCritical = false;
            noCritical.CriticalHitsLocked = true;
            hero.WandererState = noCritical;
            hero.warriorState.IsInRageMode = false;
            hero.hunterUpgState.CurrentMeterHits = 0;
            hero.silkTauntEffectTimeLeft = 0f;

            return orig(self, target, isFirstHit);
        } finally {
            hero.WandererState = wanderer;
            hero.warriorState = warrior;
            hero.hunterUpgState = hunter;
            hero.silkTauntEffectTimeLeft = taunt;
        }
    }

    /// <summary>
    /// Shows what the crest of the player who struck gave a hit of theirs that the game shows only as the enemy takes
    /// the hit (HealthManager.TakeDamage), and so never in the other game, where the enemy takes no hit: the flash of a
    /// critical hit, which carries its sound, and the flash of a combo of the hunter's crest, placed and turned as the
    /// game places them. The rage of the beast's crest shows with the rest of the hit already (ReceiveHitEffect). The
    /// short freeze of a critical hit is the feel of the game of the player who struck, and the larger combo flash of
    /// the upgraded crest's full meter goes by a meter that only their game knows (USER 10-29: "那我触发暴击，她那边能
    /// 看到吗").
    /// </summary>
    /// <param name="healthManager">The enemy that was hit.</param>
    /// <param name="hit">The hit, with its source placed here.</param>
    private static void ShowCrestLooks(HealthManager healthManager, HitInstance hit) {
        var enemy = healthManager.transform;
        var at = enemy.TransformPoint(healthManager.effectOrigin);

        var critical = hit.CriticalHit ? GlobalSettings.Gameplay.WandererCritEffect : null;
        if (critical != null) {
            global::Extensions.SetRotation2D(
                critical.Spawn(at).transform,
                hit.GetOverriddenDirection(enemy, default)
            );
        }

        var combo = hit.HunterCombo ? GlobalSettings.Gameplay.HunterComboDamageEffect : null;
        if (combo != null) {
            var flash = combo.Spawn(at).transform;
            var direction = DirectionUtils.GetCardinalDirection(hit.GetActualDirection(enemy, default));
            global::Extensions.SetRotation2D(flash, direction switch { 0 => 0f, 2 => 180f, _ => 90f });
            flash.localScale = combo.transform.localScale;
        }
    }

    /// <summary>
    /// Hook for <see cref="global::GameManager.FreezeMoment(FreezeMomentTypes, Action)"/>, which keeps a replayed hit,
    /// and what another player's blow set off (see <see cref="TakesAnothersBlow"/>), from pausing the game of the local
    /// player for a moment.
    /// </summary>
    private void OnFreezeMoment(
        Action<global::GameManager, FreezeMomentTypes, Action?> orig,
        global::GameManager self,
        FreezeMomentTypes type,
        Action? onFinish
    ) {
        if (_isReplaying || TakesAnothersBlow) {
            onFinish?.Invoke();
            return;
        }

        orig(self, type, onFinish);
    }

    /// <summary>
    /// Makes a hit of an attack on an object (<see cref="MakeDamagerHit"/>), and tells of a player's attack that
    /// reached a creature (<see cref="CreatureHitEvent"/>).
    /// </summary>
    /// <param name="responder">The object that is hit.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="damager">The attack that hits the object.</param>
    /// <returns>How the object responded to the hit.</returns>
    private IHitResponder.HitResponse OnDamagerHit(IHitResponder responder, HitInstance hit, DamageEnemies damager) {
        var isRemote = RemoteAttackComponent.IsRemoteAttack(damager.gameObject);
        var creature = responder is Component struck &&
                       (hit.IsHeroDamage || LocalToolComponent.IsLocalTool(hit.Source) || isRemote) &&
                       struck.TryGetComponent<HealthManager>(out var health)
            ? health
            : null;

        var response = MakeDamagerHit(responder, hit, damager);

        // Whatever took the hit, a block too. A copy of another player's attack counts as it reaches the creature,
        // although a creature that both games keep turns it away: their game works out what their hit did, and sends
        // along what it looked like (ApplyHitEffect, ApplyBlockEffect) only for the hero's own damage, which the hit
        // of a tool is not always
        if (creature != null && (isRemote || response.response != IHitResponder.Response.None)) {
            CreatureHitEvent?.Invoke(creature, hit.Source);
        }

        return response;
    }

    /// <summary>
    /// Lets the hit that a hook held back go the way of every hit of an attack (<see cref="OnDamagerHit"/>). While the
    /// needle of the harpoon is hooked into a thing that takes hits, the thing keeps the last hit that came instead of
    /// taking it, and takes it as the hook ends, straight and through no attack. So the hit stayed in the game of the
    /// player who hooked it: a crust tree struck by the harpoon grew its spikes in that game alone (her log 15:11:16,
    /// the needle and the dash on 'coral_crust_tree (8)' held and not sent, and the spikes up in her game only). A hit
    /// of the partner replayed here while the local player hooks the same thing comes from no attack, and the game
    /// takes it as before.
    /// </summary>
    private void OnHookEnd(Action<HarpoonHook> orig, HarpoonHook self) {
        if (!self.TryGetComponent<HitResponse>(out var responder) || responder.hookQueuedHit.Source == null ||
            !responder.hookQueuedHit.Source.TryGetComponent<DamageEnemies>(out var damager)) {
            orig(self);
            return;
        }

        // A held hit lands at full strength at least, as the game lands it
        var held = responder.hookQueuedHit;
        responder.hookQueuedHit = default;
        orig(self);
        held.MagnitudeMultiplier = Mathf.Max(held.MagnitudeMultiplier, 1f);
        OnDamagerHit(responder, held, damager);
    }

    /// <summary>
    /// Makes a hit of an attack on an object. In a checked two-player save, hits of the local player on shared objects
    /// go to the partner, and copies of remote attacks don't hit those objects, because their players send their hits.
    /// </summary>
    /// <param name="responder">The object that is hit.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="damager">The attack that hits the object.</param>
    /// <returns>How the object responded to the hit.</returns>
    private IHitResponder.HitResponse MakeDamagerHit(IHitResponder responder, HitInstance hit, DamageEnemies damager) {
        // A thrown tool is set off by the attacks of the player who threw it only, in the game and here: the copies
        // of the partner's attacks leave this player's tools alone, and this player's attacks leave the partner's.
        // That holds in any game with other players, not only in a two-player save.
        if (responder is Component struck && ToolCopies.IsForeignToolHit(struck.gameObject, damager.gameObject)) {
            return IHitResponder.Response.None;
        }

        if (!HasMembers) {
            return responder.Hit(hit);
        }

        var isRemote = RemoteAttackComponent.IsRemoteAttack(damager.gameObject);

        // A cocoon that a death leaves behind belongs to the player who died and to their save alone: breaking one
        // hands that player back the money it holds and clears what their save keeps of it. Both games spawn one
        // under the same name, so a hit that the partner sends over is found here as this game's own cocoon, and a
        // copy of their attack swung beside it reaches it just as well. Neither may touch it. Hits of this game's own
        // player still land, and stay here.
        if (IsHeroCocoon(responder)) {
            return isRemote ? IHitResponder.Response.None : responder.Hit(hit);
        }

        // An object of the room takes only the hits that really reached it: those of this game's player, and those of
        // the partner as replays of their hits, which arrive through OnCoopHitUpdate. The copy of the partner's attack
        // only shows the attack. It is drawn where this game has the partner, a little off from where they are, so it
        // missed what they hit at the edge of their reach - and an object that counts a hit only while the player is
        // near counted this game's player, who may be anywhere. The copy of a thrown pin or of claws that strikes a
        // tink is turned away by the flight that the thrower's game sends once theirs was (see ToolCopies).
        if (responder is Component component && IsRoomObject(component)) {
            if (isRemote) {
                return IHitResponder.Response.None;
            }

            // In a place that each player has to themselves, the local player's hits stay in this game
            if (PersonalPlaces.Contains(component.gameObject)) {
                return responder.Hit(hit);
            }

            // The local player's own hit: one that the game counts as the hero's, or one of the needle that a throw
            // left in the room, which the game doesn't (USER 10-26: a lamp that the needle struck broke in the game of
            // the player who threw it only). A creature that every game runs by itself also counts what the local
            // player threw or set with a tool, as any creature does (see OwnCreatures).
            var own = hit.IsHeroDamage || HeroHarpoon.IsLocalNeedlePart(damager.transform) ||
                      (component is HealthManager ownHealth
                          ? OwnCreatures.OwningHealth(ownHealth) != null
                          : OwnCreatures.Has(component.gameObject)) &&
                      LocalToolComponent.IsLocalTool(hit.Source);

            // A tink that tells a state machine of the room of being struck is no longer the hitter's alone: the bell
            // that it knocks away fell on in the other game
            if (component is TinkEffect tink && own &&
                TinkFsmField?.GetValue(tink) is PlayMakerFSM told && told != null) {
                return HitRoomTink(tink, told, hit);
            }

            if (IsPersonal(component.GetType())) {
                return own ? HitAsLocal(responder, hit) : responder.Hit(hit);
            }

            // The update is made before the hit, since a hit can break the object and move its parts. An object that
            // lets the attack go on through it says it was not hit, and it still answered when one of its state
            // machines moved on to another state. A thing that a creature threw goes after the player who struck it.
            // While both are made, a piece of the world asks about this player alone (see IsMakingLocalStrike).
            using var strike = new LocalStrike(own);
            using var loss = new Loss(own ? responder as HealthManager : null);
            var update = own ? CreateUpdate(component, hit) : null;
            GameObject? before = null;
            var turned = update != null ? TurnThrownToLocalPlayer(component.gameObject, out before) : null;
            var response = default(IHitResponder.HitResponse);
            int[] dice = [];
            var hitName = update != null ? NextHitName() : null;
            var seeds = update != null ? new NamedSeeds() : null;

            // Something that breaks, struck itself or through a part that passes its hits on to it, answers a hit in
            // the moment after another one without counting it. Only one that counted here goes, or one that moved a
            // state machine on, which says that the thing didn't count it, and the partner's game doesn't either (see
            // LetReplaysPastHitPause). A lantern that swings on every hit sent both hits of one slash, and the other
            // game counted both and broke it a hit early (USER 11-13, "我打碎了一个，她那边没碎")
            var breakable = responder as Breakable ?? (responder as HitResponse)?.passHitToBreakable ??
                (responder as HitRigidbody2D)?.passHitToBreakable;
            var wasBroken = breakable != null && breakable.isBroken;
            var hitsLeft = breakable != null ? breakable.hitsLeft : 0;
            var hero = own ? HeroController.SilentInstance : null;
            var striker = hero != null ? hero.gameObject : null;
            var nailGuarded = responder is HealthManager guarded && NailGuarded(guarded, hit);
            var answered = AnswersAttack(
                () => dice = SharedDice.Record(
                    () => response = HitRoomObject(() => responder.Hit(hit), component, striker)
                ),
                hitName, seeds
            ) || response.response != IHitResponder.Response.None &&
                (breakable == null || wasBroken || breakable.isBroken || breakable.hitsLeft != hitsLeft);
            if (update != null && answered && _netClient.IsConnected) {
                update.Uncounted = breakable != null && breakable.isBroken == wasBroken &&
                    breakable.hitsLeft == hitsLeft;
                update.Blocked = responder is HealthManager &&
                                 response.response == IHitResponder.Response.Invincible;
                update.Immune = !update.Blocked && nailGuarded;
                update.FromSceneHost = update.Blocked && OwnCreatures.RunsHere(component.gameObject);
                loss.WriteTo(update);
                update.Hit = AppendRolls(update.Hit, dice, hitName ?? "", seeds);
                update.Strike = LocalStrikeNumber;
                SendToRoomMembers(update);
                NoteTraffic(
                    update.Scene, update.Path,
                    $"sent a hit on {update.Responder} {DescribeStriker(damager)}" +
                    $"{(update.Uncounted ? ", which its breakable did not count" : "")} ({DescribeMoves(component)})"
                );
            } else if (update != null && !answered) {
                NoteTraffic(
                    update.Scene, update.Path,
                    $"hit its {update.Responder} {DescribeStriker(damager)}, which did not answer: not sent " +
                    $"({DescribeMoves(component)})"
                );
                TurnThrownBack(turned, before);
            }

            return response;
        }

        // An enemy that both games keep a copy of. A copy of the partner's attack doesn't touch it at all: their game
        // works out what their own hit did and sends the result, so a copy of their swing finding its own targets
        // here would be a second hit that never happened. What a copy used to do was take the whole hit and put the
        // health back afterwards, which left behind everything a hit does apart from health - the event it sends to
        // the enemy's own state machine, and the rounding that the co-op damage split carries to the next hit.
        Entity.Entity? enemyEntity = null;
        HealthManager? enemyHealth = null;
        var struckCopy = false;
        var isEnemyEntity = responder is Component enemyComponent &&
                            enemyComponent.TryGetComponent<HealthManager>(out enemyHealth) &&
                            TryGetEntity(enemyComponent.gameObject, out enemyEntity, out struckCopy);
        var enemyId = enemyEntity?.Id ?? 0;

        if (isEnemyEntity && isRemote) {
            return IHitResponder.Response.None;
        }

        // Nor one that each player has to themselves, like a fly to bounce off: the partner's is in their game, and
        // nothing of what they do to it shows here
        if (isRemote && responder is Component personal && PersonalPlaces.Contains(personal.gameObject)) {
            return IHitResponder.Response.None;
        }

        SayWhatWasHit(responder, hit, isRemote, isEnemyEntity);

        // A part of the copy of something that the scene host runs, like a falling bell, a creature's shield or a flea
        // of a festival game that both players play with the same fleas. What it has for health goes by the hits of
        // enemies instead
        var copied = !isRemote && hit.IsHeroDamage && responder is Component part and not HealthManager
            ? FindCopyHolding(part.gameObject)
            : null;

        // A copy that goes on behind the scene host's creature takes in all that it is behind with first, so that the
        // blow lands on the creature where it is over there now, which is where the scene host plays it
        // (Entity.CatchUpWithWhatCameSince)
        if (!isRemote && (hit.IsHeroDamage || LocalToolComponent.IsLocalTool(hit.Source))) {
            (struckCopy ? enemyEntity : copied)?.CatchUpWithWhatCameSince("the local player strikes it");
        }

        // Where the enemy stood as the hit landed, which is what the direction of a hit that spreads out from its
        // source is worked out against
        var enemyPosition = isEnemyEntity && responder is Component hitComponent
            ? hitComponent.transform.position
            : (Vector3?) null;

        // Anything else, like an enemy, takes the hit as usual, and the hook of Recoil knows whose hit it is. A
        // creature that this game runs answers a wound of this game's player at them, as it answers one of the
        // partner's (see PlaySetOff)
        var lastContext = _hitContext;
        _hitContext = isRemote ? HitContext.Remote : hit.IsHeroDamage ? HitContext.Local : HitContext.None;
        try {
            IHitResponder.HitResponse response;
            if (copied == null && enemyHealth != null && enemyEntity != null && !struckCopy &&
                _entityManager.IsSceneHost && (hit.IsHeroDamage || LocalToolComponent.IsLocalTool(hit.Source))) {
                response = HitAnsweredHere(responder, hit, enemyHealth.gameObject);
            } else {
                response = copied != null ? HitCopy(copied, responder, hit) : responder.Hit(hit);
            }

            // Nothing of this hit happens in the partner's game any more, so what it looked like is sent to them. A hit
            // that the enemy blocked showed only the spark of the block here, and that is what goes, not a wound.
            if (isEnemyEntity && hit.IsHeroDamage && response.response != IHitResponder.Response.None) {
                SendHitEffect(enemyId, hit, response.response == IHitResponder.Response.Invincible, enemyPosition);
            }

            // What a wound makes the creature do - turn, flinch, strike back - the copy does at once, and the creature
            // in the scene host's game the same, for a blow of this game's player, of their attacks or their tools.
            // The game tells a creature nothing of a blow that it is immune to, and only that it was extracted from of
            // one that extracts (HealthManager.TakeDamage), and the scene host's game tells it of a blow that leaves it
            // no health along with its death (HealthManagerComponent.ApplyHp)
            if (enemyEntity != null && enemyHealth != null &&
                response.response == IHitResponder.Response.DamageEnemy &&
                (hit.IsHeroDamage || LocalToolComponent.IsLocalTool(hit.Source)) &&
                !enemyHealth.IsImmuneTo(hit, false) && !HitCounters.Extracts(enemyHealth, hit) &&
                !Entity.Component.HealthManagerComponent.DiesOfOwnBlow(enemyHealth)) {
                SetOffByWound(enemyEntity);
            }

            return response;
        } finally {
            _hitContext = lastContext;
        }
    }

    /// <summary>
    /// Makes a hit of this game's player on a creature that this game runs, which answers the wound at them (see
    /// GamePatcher.AnswerWound).
    /// </summary>
    /// <param name="responder">The creature's part that is hit.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="creature">The creature.</param>
    /// <returns>How the creature responded to the hit.</returns>
    private static IHitResponder.HitResponse HitAnsweredHere(
        IHitResponder responder,
        HitInstance hit,
        GameObject creature
    ) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return responder.Hit(hit);
        }

        var response = default(IHitResponder.HitResponse);
        GamePatcher.AnswerWound(creature, hero.gameObject, () => response = responder.Hit(hit));
        return response;
    }

    /// <summary>
    /// A blow of a player on an object of the room. A creature that every game runs by itself answers it at whoever
    /// struck in the scene host's game, as a creature that this game runs answers a wound (GamePatcher.AnswerWound),
    /// and the others go after whom it goes after there, but in the game of the player who struck, where what the blow
    /// sets off plays at once (see CoopSave.OwnCreatures): it answers them there too. The dancer that the user stunned
    /// as it went after Luminary looked at her figure in its stun in the user's game, and at the user in hers (the
    /// user's log of 11-29, 21:26:03.593; USER "被打晕的时候顺带发来打晕boss的那个人那时候的位置，然后根据这个位置晕或者死掉或者被
    /// 吓到").
    ///
    /// As another player's blow comes, what it looks at that player for as it answers, its turn to them above all,
    /// looks on the side of it that they were on in their game (see OwnCreatures.OnTheSideTold): the creatures of two
    /// games stand a little apart, up to a needle's reach, and the player's figure comes a moment later here, so that
    /// they can stand on its other side here, and it fell the other way (USER 12-01 "但是11-20号那次不一致不是因为boss没有正确的朝着玩家命中它时
    /// 候的方向倒吗").
    /// </summary>
    /// <param name="strike">The blow on what it struck.</param>
    /// <param name="struck">The object of the room.</param>
    /// <param name="striker">Who struck: this game's player, the figure of another, or null.</param>
    /// <param name="beside">For a blow of another player on a creature that every game runs by itself, where they stood
    /// from it in their game, else null.</param>
    private static IHitResponder.HitResponse HitRoomObject(
        Func<IHitResponder.HitResponse> strike,
        Component struck,
        GameObject? striker,
        Vector2? beside = null
    ) {
        if (beside is { } told && striker != null && OwnCreatures.Owning(struck.gameObject) is { } creature) {
            OwnCreatures.SeeTargetThere(
                creature,
                OwnCreatures.OnTheSideTold(creature.transform.position, striker.transform.position, told)
            );
            try {
                return HitRoomObject(strike, struck, striker);
            } finally {
                OwnCreatures.SeeTargetHere();
            }
        }

        if (striker == null || !OwnCreatures.RunsHere(struck.gameObject) &&
            !(OwnCreatures.FollowsSceneHost(struck.gameObject) && HeroController.SilentInstance is { } hero &&
              striker == hero.gameObject)) {
            return strike();
        }

        var response = default(IHitResponder.HitResponse);
        GamePatcher.AnswerWound(struck.gameObject, striker, () => response = strike());
        return response;
    }

    /// <summary>
    /// Has a creature that every game runs by itself take a blow of another player as the wound that it was in their
    /// game, which says that the creature did not block it there (see CoopHitUpdate.Blocked): the game's own wound,
    /// without the check of the creature's guard here, which the scene host's game raises a moment before the others
    /// do: a blow that wounded in theirs glanced off it here, and the health of the two games went apart. Nor of its
    /// guard against the nail here, which a state machine that each game runs by itself for its own player raises by
    /// where that player stands, like the guard of the keeper of the roaches against blows from below (see
    /// CoopHitUpdate.Immune): it kept off the blows of the other player standing over it as this game's stood below it.
    /// It takes off the creature what it took there (see CoopHits.Losses). One that died here already takes none, as the
    /// game has it (HealthManager.Hit).
    /// </summary>
    private static IHitResponder.HitResponse TakeAsWound(HealthManager creature, HitInstance hit) {
        if (creature.isDead) {
            return IHitResponder.Response.None;
        }

        // One that kills nothing took no more there than it could (see TakeBlowsLoss)
        hit.NonLethal &= !GoesAlike(creature);
        var guarded = creature.immuneToNailAttacks;
        if (guarded) {
            creature.SetImmuneToNailAttacks(false);
        }

        ReplayFoundNoHealth = creature.hp <= 0;
        try {
            creature.TakeDamage(hit);
        } finally {
            ReplayFoundNoHealth = false;
            if (guarded) {
                creature.SetImmuneToNailAttacks(true);
            }
        }

        return IHitResponder.Response.DamageEnemy;
    }

    /// <summary>
    /// Has a creature that every game runs by itself take nothing of a blow of another player that it kept off itself
    /// in their game by its guard against the nail (see CoopHitUpdate.Immune), as the game has a creature take nothing
    /// of a blow that it is guarded against (HealthManager.TakeDamage), whatever its guard here against the nail of
    /// this game's player is. One that died here already takes none, as the game has it (HealthManager.Hit).
    /// </summary>
    private static IHitResponder.HitResponse TakeAsImmune(HealthManager creature) {
        return creature.isDead ? IHitResponder.Response.None : IHitResponder.Response.DamageEnemy;
    }

    /// <summary>
    /// Whether a creature keeps a blow of the nail off itself as it comes by its guard against the nail
    /// (HealthManager.IsImmuneTo), which a state machine that each game runs by itself for its own player can raise by
    /// where that player stands, like the guard of the keeper of the roaches against blows from below (see
    /// CoopHitUpdate.Immune). It is read before the blow, which can raise or drop the guard as it goes. The creature's
    /// other guards, against explosions, acid and the like, are the same in every game, which keeps such a blow off
    /// as the game does (review of 1471a50).
    /// </summary>
    private static bool NailGuarded(HealthManager creature, HitInstance hit) {
        return hit.AttackType == AttackTypes.Nail && creature.immuneToNailAttacks;
    }

    /// <summary>
    /// Has a creature that every game runs by itself give way to a blow of another player that extracts from it, as it
    /// did in their game, drawn to their character here, which their game plays to its end and tells (see
    /// CoopSave.OwnExtracts). The game's own way with such a blow would draw it to this game's player, and set this
    /// game's hero to extracting it if it was in the middle of an extraction of its own. One that died here already,
    /// or a blow of a player whose character is not here, does nothing.
    /// </summary>
    private static IHitResponder.HitResponse TakeAsExtract(
        HealthManager creature,
        GameObject? striker,
        ushort player,
        uint strike
    ) {
        if (creature.isDead || striker == null) {
            return IHitResponder.Response.None;
        }

        TakesOthersExtract?.Invoke(creature, striker, player, strike);
        return IHitResponder.Response.DamageEnemy;
    }

    /// <summary>
    /// Has a creature that every game runs by itself take damage without a hit that the game dealt by itself after a
    /// blow of another player, as it took it in their game (see CoopHits.LagHits), or a tick of what they left on it
    /// (see CoopHits.OwnTags). One that died here already takes none.
    /// </summary>
    private static IHitResponder.HitResponse TakeAsExtraDamage(HealthManager creature, HitInstance hit, string tag) {
        if (creature.isDead) {
            return IHitResponder.Response.None;
        }

        ReplayFoundNoHealth = creature.hp <= 0;
        try {
            if (tag.Length == 0 || !PlayTick(creature, tag)) {
                creature.ApplyExtraDamage(hit);
            }
        } finally {
            ReplayFoundNoHealth = false;
        }

        return IHitResponder.Response.DamageEnemy;
    }

    /// <summary>
    /// Has a creature that every game runs by itself block a blow of another player as it blocked it in their game: the
    /// game's own block, without the check of its guard here (see CoopHitUpdate.Blocked). The scene host's game takes
    /// it from the game of the player who struck, and every other game from the scene host's (see RelayBlock). The
    /// state machines hear of it as they do of a block; what they do at it, like the turn of the knight's bow into the
    /// fight, is the scene host's, and comes to the others with its steps as well. A strike back that the block took
    /// the creature into in the game of the player who struck the scene host's game was told of before, and plays
    /// already (see CoopSave.OwnStrikeBacks). One that died here already blocks none, as the game has it
    /// (HealthManager.Hit).
    /// </summary>
    private static IHitResponder.HitResponse TakeAsBlock(HealthManager creature, HitInstance hit) {
        if (creature.isDead) {
            return IHitResponder.Response.None;
        }

        creature.Invincible(hit);
        return IHitResponder.Response.Invincible;
    }

    /// <summary>
    /// Hook for the component that tells the state machines of an object of something coming into it (see
    /// <see cref="TouchReceiverTypes"/>). The local player's attack touching an object of the room goes to
    /// <see cref="OnLocalAttackTouch"/>, and the copy of the partner's attack touches nothing there. The local
    /// player's body touching a thing that a creature threw goes to <see cref="OnLocalTouchOfThrown"/>.
    /// </summary>
    private void OnTouchEnter(
        Action<PlayMakerTriggerEnter2D, Collider2D> orig,
        PlayMakerTriggerEnter2D self,
        Collider2D other
    ) {
        if (ThrownThings.Count > 0 && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else if (!IsPlayerAttackOnRoomObject(self, other, out var isLocal)) {
            orig(self, other);
        } else if (isLocal) {
            OnLocalAttackTouch(self, other, TouchCall(orig, self, other));
        }
    }

    /// <summary>
    /// Hook for the component that tells the state machines of an object of something staying in it, like
    /// <see cref="OnTouchEnter"/>.
    /// </summary>
    private void OnTouchStay(
        Action<PlayMakerTriggerStay2D, Collider2D> orig,
        PlayMakerTriggerStay2D self,
        Collider2D other
    ) {
        if (ThrownThings.Count > 0 && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else if (!IsPlayerAttackOnRoomObject(self, other, out var isLocal)) {
            orig(self, other);
        } else if (isLocal) {
            OnLocalAttackTouch(self, other, TouchCall(orig, self, other));
        }
    }

    /// <summary>
    /// Hook for the component that tells the state machines of an object of something leaving it, like
    /// <see cref="OnTouchEnter"/>.
    /// </summary>
    private void OnTouchExit(
        Action<PlayMakerTriggerExit2D, Collider2D> orig,
        PlayMakerTriggerExit2D self,
        Collider2D other
    ) {
        if (ThrownThings.Count > 0 && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else if (!IsPlayerAttackOnRoomObject(self, other, out var isLocal)) {
            orig(self, other);
        } else if (isLocal) {
            OnLocalAttackTouch(self, other, TouchCall(orig, self, other));
        }
    }

    /// <summary>
    /// Hook for the game's own component that tells actions of something staying in an object, like
    /// <see cref="OnTouchEnter"/>.
    /// </summary>
    private void OnCustomTouchStay(
        Action<CustomPlayMakerTriggerStay2D, Collider2D> orig,
        CustomPlayMakerTriggerStay2D self,
        Collider2D other
    ) {
        if (ThrownThings.Count > 0 && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else if (!IsPlayerAttackOnRoomObject(self, other, out var isLocal)) {
            orig(self, other);
        } else if (isLocal) {
            OnLocalAttackTouch(self, other, TouchCall(orig, self, other));
        }
    }

    /// <summary>
    /// Hooks for the component through which actions that listen for touches by layer or tag hear of something coming
    /// into their object, staying in it and leaving it, like <see cref="OnTouchEnter"/>.
    /// </summary>
    private void OnProxyTouchEnter(
        Action<PlayMakerUnity2DProxy, Collider2D> orig,
        PlayMakerUnity2DProxy self,
        Collider2D other
    ) {
        OnProxyTouch(orig, self, other, ProxyEnter);
    }

    private void OnProxyTouchStay(
        Action<PlayMakerUnity2DProxy, Collider2D> orig,
        PlayMakerUnity2DProxy self,
        Collider2D other
    ) {
        OnProxyTouch(orig, self, other, ProxyStay);
    }

    private void OnProxyTouchExit(
        Action<PlayMakerUnity2DProxy, Collider2D> orig,
        PlayMakerUnity2DProxy self,
        Collider2D other
    ) {
        OnProxyTouch(orig, self, other, ProxyExit);
    }

    /// <summary>
    /// A touch through <see cref="PlayMakerUnity2DProxy"/>, which goes like the others (see <see cref="OnTouchEnter"/>)
    /// on a thing that a creature threw, and on an object of the room that listens through it for an attack: a lever, a
    /// handle or a door that a strike opens, a snowflake or a chain that a needle breaks, a chest that a strike opens.
    /// The local player's strike on such an object was never sent, and in each game the copy of the partner's swing set
    /// it off by itself, wherever that copy happened to reach. An object that listens through it for whatever comes in,
    /// like a place that rains on whoever stands in it, is about whoever is there, and is left as it was (see
    /// <see cref="ListensForAttack"/>).
    /// </summary>
    private void OnProxyTouch(
        Action<PlayMakerUnity2DProxy, Collider2D> orig,
        PlayMakerUnity2DProxy self,
        Collider2D other,
        string callback
    ) {
        // Every object with the proxy is told of everything that stays in it, every frame, so the cheap checks come
        // first, also those that a game without a partner stops at, and whether the object is one of the room last
        if (ThrownThings.Count > 0 && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other), callback);
        } else if (other.gameObject.layer != (int) PhysLayers.HERO_ATTACK || _isReplaying || !HasMembers ||
                   !ThrownThings.TryGetMark(self.gameObject, out _) && !ListensForAttack(self, other, callback) ||
                   !IsPlayerAttackOnRoomObject(self, other, out var isLocal)) {
            orig(self, other);
        } else if (isLocal) {
            OnLocalAttackTouch(self, other, TouchCall(orig, self, other), callback);
        }
    }

    /// <summary>
    /// Whether one of the actions that listen through a proxy for the kind of touch that it is told of waits for an
    /// attack, and takes this one: one that singles attacks out by their tag, like a lever waiting for a nail, or by
    /// the layer of attacks. One that takes whatever comes in, with neither, is about who or what is there.
    /// </summary>
    /// <param name="proxy">The proxy.</param>
    /// <param name="attack">The attack touching its object.</param>
    /// <param name="callback">Which of the touches it is told of.</param>
    private static bool ListensForAttack(PlayMakerUnity2DProxy proxy, Collider2D attack, string callback) {
        Delegate? listeners = callback switch {
            ProxyStay => proxy.OnTriggerStay2dDelegates,
            ProxyExit => proxy.OnTriggerExit2dDelegates,
            _ => proxy.OnTriggerEnter2dDelegates
        };
        if (listeners == null) {
            return false;
        }

        // A proxy's list is made anew whenever an action begins or stops listening, so each is taken apart once
        foreach (var listener in ListenerLists.GetValue(listeners, list => list.GetInvocationList())) {
            if (listener.Target is FsmStateAction action && WaitsForAttack(action, attack)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The listeners in each list of a proxy, by the list.
    /// </summary>
    private static readonly ConditionalWeakTable<Delegate, Delegate[]> ListenerLists = new();

    /// <summary>
    /// Whether an action that listens through a proxy takes the given attack, as its own check does: what comes in has
    /// its tag and its layer, each where it gives one (Trigger2dEventLayer and its kind). And whether it singles the
    /// attack out as one doing so, by a tag that only attacks have or by the layer of attacks.
    /// </summary>
    private static bool WaitsForAttack(FsmStateAction action, Collider2D attack) {
        FsmString tag;
        FsmInt layer;
        switch (action) {
            case Trigger2dEventLayer listener:
                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            case Trigger2dEventLayerIfBool listener:
                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            case Trigger2dEventLayerNoTriggers listener:
                // It takes nothing that is a trigger itself, which attacks are
                if (attack.isTrigger) {
                    return false;
                }

                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            case Trigger2dEventToParent listener:
                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            case SendTrigger2DEvent listener:
                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            case SendTrigger2DEventByName listener:
                (tag, layer) = (listener.collideTag, listener.collideLayer);
                break;
            default:
                return false;
        }

        var byTag = tag is { IsNone: false } && !string.IsNullOrEmpty(tag.Value);
        var byLayer = layer is { IsNone: false };

        // "Untagged" is the tag of whatever has none, attacks or not
        var singlesOut = byTag && tag!.Value != "Untagged" ||
                         byLayer && layer!.Value == (int) PhysLayers.HERO_ATTACK;
        return singlesOut && (!byLayer || attack.gameObject.layer == layer!.Value) &&
               (!byTag || attack.gameObject.tag == tag!.Value);
    }

    /// <summary>
    /// A touch told to the component as it would be, as an action. Made apart from the hooks of touches, whose
    /// parameters a lambda in them made into a closure on every touch of the game.
    /// </summary>
    private static Action TouchCall<T>(Action<T, Collider2D> orig, T self, Collider2D other) {
        return () => orig(self, other);
    }

    /// <summary>
    /// Gets the method through which Unity tells a component of a touch.
    /// </summary>
    private static MethodInfo? GetTouchMethod(Type type, string name) {
        return type.GetMethod(name, InstanceFlags, null, [typeof(Collider2D)], null);
    }

    /// <summary>
    /// Whether something touching an object is an attack of one of the players and the object one of the room, in a
    /// checked two-player save, and if so whether the attack is the local player's. Every touch in the game comes
    /// through here, so the cheap checks come first. A replayed touch goes straight through.
    /// </summary>
    /// <param name="receiver">The component that tells the object of the touch.</param>
    /// <param name="other">What touches the object.</param>
    /// <param name="isLocal">Whether it is an attack of the local player rather than a copy of the partner's.</param>
    private bool IsPlayerAttackOnRoomObject(Component receiver, Collider2D other, out bool isLocal) {
        isLocal = false;
        if (_isReplaying || other.gameObject.layer != (int) PhysLayers.HERO_ATTACK || !HasMembers) {
            return false;
        }

        // In a place that each player has to themselves, the local player's touches stay in this game
        var isRemote = RemoteAttackComponent.IsRemoteAttack(other.gameObject);
        isLocal = !isRemote && IsLocalAttack(other);
        return (isRemote || isLocal && !PersonalPlaces.Contains(receiver.gameObject)) && IsRoomObject(receiver);
    }

    /// <summary>
    /// Handles the local player's attack touching an object of the room. A touch that the object answered goes to the
    /// partner, whose game replays it.
    /// </summary>
    /// <param name="receiver">The component that tells the object of the touch.</param>
    /// <param name="attack">The attack.</param>
    /// <param name="touch">Tells the object of the touch.</param>
    /// <param name="callback">For a receiver that hears more than one kind of touch, which it was.</param>
    private void OnLocalAttackTouch(Component receiver, Collider2D attack, Action touch, string? callback = null) {
        // The update is made before the touch, since a touch can break the object and move its parts. A thing that a
        // creature threw goes after the player who touched it. While both are made, a piece of the world asks about
        // this player alone (see IsMakingLocalStrike).
        using var strike = new LocalStrike(true);
        var update = HasMembers ? CreateTouchUpdate(receiver, attack, callback: callback) : null;
        GameObject? before = null;
        var turned = update != null ? TurnThrownToLocalPlayer(receiver.gameObject, out before) : null;
        int[] dice = [];
        var hitName = update != null ? NextHitName() : null;
        var seeds = update != null ? new NamedSeeds() : null;
        if (!AnswersAttack(() => dice = SharedDice.Record(touch), hitName, seeds)) {
            TurnThrownBack(turned, before);
        } else if (update != null && _netClient.IsConnected) {
            update.Hit = AppendRolls(update.Hit, dice, hitName ?? "", seeds);
            update.Strike = LocalStrikeNumber;
            SendToRoomMembers(update);
            NoteTraffic(
                update.Scene, update.Path,
                $"sent a touch through {update.Responder} {DescribeStriker(attack)} ({DescribeMoves(receiver)})"
            );
        }
    }

    /// <summary>
    /// Whether an attack is the local player's own: a part of their character, a thing of a tool they threw or set, the
    /// needle that a throw of theirs left in the room, or an attack that a skill of theirs left in the world. The game
    /// knows the last by the attack itself, which says that the player is its source, and that is also what makes a hit
    /// of it the player's (see <see cref="HitInstance.IsHeroDamage"/>).
    /// </summary>
    internal static bool IsLocalAttack(Collider2D attack) {
        var hero = HeroController.SilentInstance;
        if (hero != null && attack.transform.IsChildOf(hero.transform) ||
            LocalToolComponent.IsLocalTool(attack.gameObject) || HeroHarpoon.IsLocalNeedlePart(attack.transform)) {
            return true;
        }

        var damager = attack.GetComponentInParent<DamageEnemies>();
        return damager != null && (damager.isHeroDamage || damager.sourceIsHero);
    }

    /// <summary>
    /// Hook for a state machine changing state, which writes down the state it was in the first time it changes
    /// during a hit or touch of the local player's attack (see <see cref="AnswersAttack"/>).
    /// </summary>
    private void OnSwitchState(Action<Fsm, FsmState> orig, Fsm self, FsmState toState) {
        if (_watchingStates && !_statesBefore.ContainsKey(self)) {
            _statesBefore[self] = self.ActiveState;
            _countsBefore[self] = ReadCounts(self);
        }

        // A step of the way that the partner's sign took it there, or that the local player's sign takes it, which
        // goes to the others (see WalkSignHere and WalkOwnSign)
        var step = StepSignWalk(self, toState);
        var way = NoteSignStep(self, toState);
        orig(self, toState);
        UnnoteSignStep(way, toState);
        UnstepSignWalk(step, self, toState);
    }

    /// <summary>
    /// Makes a hit or touch on an object of the room, and says whether the object answered it: whether a state machine
    /// that changed state on it ended up in another state than before. An object that looks at an attack and turns it
    /// down goes straight back to where it was, like a rock struck from too far off or a wall struck from its wrong
    /// side. Such an attack of the local player is not sent: replayed, it would be looked at again, and a check that
    /// goes by something of the partner's game, like where their player stands, could let it through. A replay of the
    /// partner's that is not answered is written down (see <see cref="NoteReplayed"/>).
    /// </summary>
    /// <param name="attack">Makes the hit or touch.</param>
    /// <param name="hitName">The name of a hit or touch that goes between the games, which what it set going rolls
    /// under from then on (see <see cref="RollByHitName"/>), or null for none.</param>
    /// <param name="seeds">For a hit or touch of the local player's that goes to the others: where the seeds rolled
    /// here for what it set going go, to go with it. Null for a replay, whose seeds came with it.</param>
    private bool AnswersAttack(Action attack, string? hitName = null, NamedSeeds? seeds = null) {
        _statesBefore.Clear();
        _countsBefore.Clear();
        _lastMoves.Clear();
        _watchingStates = true;
        try {
            attack();
        } finally {
            _watchingStates = false;
        }

        var answered = false;
        foreach (var pair in _statesBefore) {
            var counts = _countsBefore.TryGetValue(pair.Key, out var before) ? before : null;
            if (pair.Key.ActiveState == pair.Value) {
                // Back where it was, which turns the attack down. Written down all the same if it counted on the way.
                if (counts != null && CountsChanged(pair.Key, counts)) {
                    _lastMoves.Add((pair.Key, pair.Value, counts));
                }

                continue;
            }

            answered = true;
            _lastMoves.Add((pair.Key, pair.Value, counts));
            if (hitName != null && pair.Key.FsmComponent is { } machine && machine != null && IsRoomObject(machine)) {
                RollByHitName(machine.gameObject, hitName, seeds);
            }
        }

        _statesBefore.Clear();
        _countsBefore.Clear();
        return answered;
    }

    /// <summary>
    /// Whether any of the numbers of a state machine differ from the given ones (see <see cref="ReadCounts"/>).
    /// </summary>
    private static bool CountsChanged(Fsm fsm, int[] counts) {
        var variables = fsm.Variables.IntVariables;
        for (var i = 0; i < counts.Length && i < variables.Length; i++) {
            if (variables[i].Value != counts[i]) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Which attack of the local player struck and where it was, and where the player stood, for the notes of what went
    /// between the games. A hit that a thing took from far off shows by these (USER 10-30: a wall counted a hit while
    /// both players fought on another part of its room, 80 away; a thrown tool of the partner's had flown that far).
    /// </summary>
    private static string DescribeStriker(Component attack) {
        var hero = HeroController.SilentInstance;
        return $"by '{attack.name}' at {FormatPlace(attack.transform.position)}" +
               (hero != null ? $", this player at {FormatPlace(hero.transform.position)}" : "");
    }

    /// <summary>
    /// A place in a room as text, to a tenth.
    /// </summary>
    private static string FormatPlace(Vector3 position) {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return $"({position.x.ToString("0.0", culture)}, {position.y.ToString("0.0", culture)})";
    }

    /// <summary>
    /// The numbers that a state machine keeps, in the order of its variables.
    /// </summary>
    private static int[] ReadCounts(Fsm fsm) {
        var variables = fsm.Variables.IntVariables;
        if (variables.Length == 0) {
            return [];
        }

        var counts = new int[variables.Length];
        for (var i = 0; i < variables.Length; i++) {
            counts[i] = variables[i].Value;
        }

        return counts;
    }

    /// <summary>
    /// What the last hit or touch made through <see cref="AnswersAttack"/> did, for the notes of what went between the
    /// games: each state machine that it moved on, or whose numbers it changed, from which state to which, with the
    /// numbers that it changed, like "breakable_wall_v2 Idle -> Hit, Hits 4 -> 3". For one that did neither, the states
    /// that the state machines of the object stayed in. A wall that the two games count apart shows by these which hit
    /// counted in one game only.
    /// </summary>
    /// <param name="target">The object that was hit or touched.</param>
    private string DescribeMoves(Component target) {
        var text = new System.Text.StringBuilder();
        foreach (var (fsm, from, counts) in _lastMoves) {
            text.Append(text.Length > 0 ? "; " : "").Append(fsm.Name).Append(' ').Append(from?.Name ?? "(none)")
                .Append(" -> ").Append(fsm.ActiveStateName);
            var variables = fsm.Variables.IntVariables;
            for (var i = 0; counts != null && i < counts.Length && i < variables.Length; i++) {
                if (variables[i].Value != counts[i]) {
                    text.Append(", ").Append(variables[i].Name).Append(' ').Append(counts[i]).Append(" -> ")
                        .Append(variables[i].Value);
                }
            }
        }

        if (text.Length > 0 || target == null) {
            return text.ToString();
        }

        foreach (var machine in target.GetComponents<PlayMakerFSM>()) {
            text.Append(text.Length > 0 ? ", " : "no state machine moved: ").Append(machine.FsmName).Append(" in '")
                .Append(machine.ActiveStateName).Append('\'');
        }

        return text.Length > 0 ? text.ToString() : "no state machine moved";
    }

    /// <summary>
    /// What the names start with that the state machines of the room roll under after a hit or touch of a player's
    /// (see <see cref="RollByHitName"/>), in any game.
    /// </summary>
    private const string HitNameStart = "hit.";

    /// <summary>
    /// What the names of the hits and touches of this game's player start with, so that the names of two games never
    /// meet.
    /// </summary>
    private static readonly string HitNamePrefix = HitNameStart + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>
    /// The number of the last name that a hit or touch of this game's player was given.
    /// </summary>
    private static int _lastHitName;

    /// <summary>
    /// The name of the next hit or touch of this game's player that goes between the games.
    /// </summary>
    private static string NextHitName() {
        return $"{HitNamePrefix}.{++_lastHitName}";
    }

    /// <summary>
    /// Has an object of the room whose state machine a hit or touch of a player took to another state roll under a
    /// name made from the hit's from then on: in the game of the player who struck, and in the partner's as it replays
    /// the hit. The dice of the moment only cover what rolls as the hit lands. What the object rolled later, after a
    /// wait, and what the parts it told rolled (see ToldParts.PassOn), each game rolled by itself: a crystal broken by
    /// a strike grew back after a pause of its own in each, and the spikes that a wire cut by a strike told to come up
    /// paused by their own dice (review of the hazards, 10-13). One that rolls under a name for something else, like
    /// the round of a machine that the scene host paces or a trap that went off, keeps that one; one that an earlier
    /// hit named takes the new name.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="hitName">The name of the hit or touch.</param>
    /// <param name="seeds">For a hit or touch of the local player's: where the seeds rolled here for the object go,
    /// to go with it (see SharedDice.RollByName). Null for a replay.</param>
    private static void RollByHitName(GameObject gameObject, string hitName, NamedSeeds? seeds) {
        if (ThrownThings.Count > 0 && ThrownThings.IsThrown(gameObject) ||
            SharedDice.NameOf(gameObject) is { } name && !name.StartsWith(HitNameStart, StringComparison.Ordinal)) {
            return;
        }

        SharedDice.RollByName(gameObject, hitName + HitPathStart + ScenePath.Get(gameObject.transform), seeds);
    }

    /// <summary>
    /// What stands between the name of a hit or touch and the path of an object it named.
    /// </summary>
    private const char HitPathStart = '|';

    /// <summary>
    /// Adds to the end of what an update of a hit or touch on an object of the room carries what it rolled: the dice
    /// of the moment, the name that what it set going rolls under from then on, and the seeds rolled for each thing it
    /// named.
    /// </summary>
    private static byte[] AppendRolls(byte[] data, int[] dice, string hitName, NamedSeeds? seeds) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(data);
        SharedDice.Write(writer, dice);
        writer.Write(hitName);
        if (hitName.Length > 0) {
            (seeds ?? NamedSeeds.None).Write(writer, hitName + HitPathStart);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Reads the name that what a hit or touch set going rolls under, after its dice, or null if there is none, and has
    /// the seeds that came with it wait for their names here.
    /// </summary>
    private static string? ReadHitName(BinaryReader reader) {
        var stream = reader.BaseStream;
        if (stream.Length - stream.Position == 0 || reader.ReadString() is not { Length: > 0 } name) {
            return null;
        }

        NamedSeeds.Read(reader, name + HitPathStart);
        return name;
    }

    /// <summary>
    /// When each thing that is neither an enemy nor one of the replayed kinds may next say that it was hit, by its
    /// name, so that swinging at grass cannot fill the log.
    /// </summary>
    private static readonly Dictionary<string, float> NextHitLogTime = new();

    /// <summary>
    /// The shortest time between two lines about hitting the same thing, in seconds.
    /// </summary>
    private const float HitLogInterval = 1f;

    /// <summary>
    /// Writes down a hit on something that is neither an enemy both games keep nor one of the kinds whose hits are
    /// carried over - which is everything else in a room that answers a nail.
    ///
    /// For the things that can be hit alone and cannot be hit together. Such an object is not turned away anywhere
    /// here and the hit is handed straight to it, so if it never reacts, either the hit never reached this at all -
    /// and the swing is being stopped somewhere before it - or it reached it and the object refused it for a reason
    /// of its own. Those are very different faults and nothing currently tells them apart.
    /// </summary>
    /// <param name="responder">What is being hit.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="isRemote">Whether this is a copy of the partner's swing.</param>
    /// <param name="isEnemyEntity">Whether it is an enemy both games keep a copy of.</param>
    private static void SayWhatWasHit(IHitResponder responder, HitInstance hit, bool isRemote, bool isEnemyEntity) {
        if (isEnemyEntity || responder is not Component component) {
            return;
        }

        var name = component.gameObject.name;
        if (NextHitLogTime.TryGetValue(name, out var next) && Time.unscaledTime < next) {
            return;
        }

        NextHitLogTime[name] = Time.unscaledTime + HitLogInterval;

        Logger.Info(
            $"A hit reached '{name}' ({component.GetType().Name}) for {hit.DamageDealt} damage, " +
            $"{(isRemote ? "from a copy of the partner's swing" : "from this player")}"
        );
    }

    /// <summary>
    /// Hook for <see cref="Recoil.RecoilByDirection"/>, which makes the knockback of enemies local first in a checked
    /// two-player save. A hit of the local player knocks back an enemy at once, also a copy of an enemy that the scene
    /// host controls, and the knockback goes to the partner, whose game applies it if it is the scene host. Copies of
    /// attacks of the partner don't knock back enemies, since the partner's game sends its knockback.
    /// </summary>
    private void OnRecoilByDirection(Action<Recoil, int, float> orig, Recoil self, int direction, float magnitude) {
        // Read before the knockback, because what it reads afterwards is the whole of how this tells whether the
        // knockback happened at all
        var recoilBefore = self.recoilTimeRemaining;

        Entity.Entity? entity = null;
        var isClientCopy = false;
        if (_hitContext == HitContext.None || !TryGetEntity(self.gameObject, out entity, out isClientCopy) ||
            !HasMembers) {
            orig(self, direction, magnitude);

            // A hit of the local player's on a creature with nobody to tell, which is the game's own knockback
            if (_hitContext == HitContext.Local && entity != null && KnockbackStarted(self, recoilBefore)) {
                WatchKnock(self, entity, isClientCopy, direction, magnitude, "this player's hit");
            }

            // Anything else that knocks back a creature this game runs as the scene host, a scene client's hit
            // (ApplyKnockback) among them, stops a knockback of a scene client's that still goes on it
            if (_hitContext == HitContext.None && HasMembers && KnockbackStarted(self, recoilBefore) &&
                TryGetEntity(self.gameObject, out var knocked, out _)) {
                knocked.KnockbackStartedHere();
            }

            return;
        }

        if (_hitContext == HitContext.Remote) {
            return;
        }

        orig(self, direction, magnitude);

        if (KnockbackStarted(self, recoilBefore)) {
            WatchKnock(self, entity, isClientCopy, direction, magnitude, "this player's hit");
        }

        // This player's own hit on a creature this game runs as the scene host stops a knockback of a scene client's
        // that still goes on it
        if (!isClientCopy) {
            if (KnockbackStarted(self, recoilBefore)) {
                entity.KnockbackStartedHere();
            }

            return;
        }

        // The number goes on the knockback and comes back on the positions of the scene host, which is the whole of
        // how the enemy stops being pulled back to where it was hit: until that number comes back, every position
        // from over there was measured before the hit had arrived, and after it they all have the hit in them.
        //
        // Only taken when the knockback really did move the enemy here. The method above has six ways of doing
        // nothing at all - the enemy already recoiling harder, one that holds it still where it stands, and each of
        // the four directions being blocked, which is what a downward knockback into the ground is - and there is
        // nothing to protect from the scene host's positions when nothing happened. Waiting anyway would be worse
        // than the fault this is here to fix: the local knockback has not moved the enemy, the interpolation is held
        // off while a number is outstanding, and the enemy would stand perfectly still for a whole round trip.
        //
        // The clock it runs on is what says so, rather than whether it is recoiling. Asking whether it is recoiling
        // cannot tell a knockback that just landed from one still running from the swing before it, and in the
        // middle of a combo that is the usual state - so every refused hit of a combo opened a wait of its own for
        // a knockback that never happened. The clock is only ever wound back up by a knockback that was taken, and
        // nothing winds it down between here and there.
        var id = KnockbackStarted(self, recoilBefore) ? entity.BeginKnockbackAnticipation() : (byte) 0;

        // Sent whatever happened here, since the scene host may be able to knock the enemy back when this game
        // could not. A number of zero is one that nothing is waiting on, and the scene host answers it with nothing.
        if (!SendKnockback(entity.Id, direction, magnitude, id) && id != 0) {
            entity.EndAnticipation();
            return;
        }

        // Each step of it is carried on top of where the copy's positions put it (OnRecoilStep)
        if (id != 0) {
            foreach (var gone in _carriedHere.Keys.Where(other => other == null).ToList()) {
                _carriedHere.Remove(gone);
            }

            _carriedHere[self] = entity;
        }
    }

    /// <summary>
    /// Hook for the step of <see cref="Recoil"/>, which carries the enemy along on each step of physics while it is
    /// knocked back: for the [Knock] lines (WatchKnock), and for a knockback of the local player's hit on a copy, which
    /// is carried on top of where the copy's positions put it while the scene host takes it in.
    /// </summary>
    private void OnRecoilStep(Action<Recoil, float> orig, Recoil self, float deltaTime) {
        var watch = _knockWatches.Count > 0 && _knockWatches.TryGetValue(self, out var watched) ? watched : null;
        var carrier = _carriedHere.Count > 0 && _carriedHere.TryGetValue(self, out var carrying) ? carrying : null;
        if (watch == null && carrier == null) {
            orig(self, deltaTime);
            return;
        }

        var before = PositionOf(self);
        orig(self, deltaTime);
        var moved = PositionOf(self) - before;

        // How far a knockback that is watched moves the creature at each of its steps (WatchKnock)
        if (watch != null && moved != Vector2.zero) {
            watch.Pushed += moved;
            watch.Steps++;
        }

        // Left on the copy alone, the step was drawn over in the next frame (Entity.CarryKnockedHere). The object is
        // moved by the step along with its body: the interpolation set the object where it drew it, which puts the body
        // back there at the start of the next step of physics, and until the interpolation drew it again, the object
        // stood short of a step that was carried already (PredictiveInterpolation.DrawnFromItsPositions)
        if (carrier == null) {
            return;
        }

        if (moved != Vector2.zero) {
            if (!carrier.CarryKnockedHere(moved)) {
                _carriedHere.Remove(self);
                return;
            }

            if (self.body != null) {
                self.transform.position += (Vector3) moved;
            }
        }

        // Played out: what the scene host said meanwhile is taken now (Entity.KnockedHereOver)
        if (!self.IsRecoiling) {
            _carriedHere.Remove(self);
            carrier.KnockedHereOver();
        }
    }

    /// <summary>
    /// Where a knockback moves its creature: its body if it has one, and the object if not.
    /// </summary>
    /// <param name="recoil">The knockback.</param>
    private static Vector2 PositionOf(Recoil recoil) {
        return recoil.body != null ? recoil.body.position : recoil.transform.position;
    }

    /// <summary>
    /// The layer of the ground, which is all that a knockback stops at (Recoil.UpdatePhysics).
    /// </summary>
    private const int TerrainMask = 1 << 8;

    /// <summary>
    /// Where a knockback that has just started takes its creature: as far as it goes in its time, or as far as the
    /// ground lets it, checked as the game checks each step of it (Recoil.UpdatePhysics), with nothing for what the
    /// creature does by itself meanwhile, which the positions show. Where it holds the creature still, where it is.
    /// </summary>
    /// <param name="recoil">The knockback.</param>
    private static Vector2 WhereItLands(Recoil recoil) {
        var at = (Vector2) recoil.transform.position;
        if (!recoil.GetIsRecoiling()) {
            return at;
        }

        // A step of the length the speed goes in one step of physics, and steps for as long as any time is left on its
        // clock, counted down as the game counts it: worked out by division, it came a step short where the time was a
        // whole number of steps, as what the game takes off at each step leaves a little over
        var step = Time.fixedDeltaTime;
        var steps = 0;
        for (var left = recoil.recoilTimeRemaining; left > 0f; left -= step) {
            steps++;
        }

        recoil.recoilSweep.Check(recoil.recoilSpeed * step * steps, TerrainMask, out var clear);
        return at + recoil.recoilSweep.Direction * clear;
    }

    /// <summary>
    /// Hook for the step of physics of <see cref="RecoilEnemiesToRadius"/>, which moves the enemies in its reach to a
    /// ring around it, pushing out those inside and drawing in those just outside, like the storm of a silk skill does
    /// around the player. With a partner, a pull of the local player's own (<see cref="IsLocalPull"/>) is local first,
    /// like knockback: it moves the copies of enemies on show here at once, and a copy it moved leaves the scene host's
    /// positions alone until shortly after (<see cref="Entity.Entity.NotePulledHere"/>). A copy that it can't move,
    /// because the enemy doesn't take knockback or something is in the way, goes on following the scene host. The
    /// scene host's game moves the enemies themselves with its copy of the same skill or thing. Every other pull - the
    /// copy of the partner's skill, the machines of a room - leaves the copies to the scene host's positions, which
    /// have it in already and in step with what pulls; copies of the partner's tools pull only in the scene host's
    /// game (<see cref="ToolCopies.PrepareCopy"/>).
    ///
    /// An enemy that is gone while it is held, destroyed without ever leaving the reach, is let go of first. The game's
    /// own step stops at the first one that is gone, so every enemy after it went unmoved for as long as the pull
    /// lasted, every step throwing.
    /// </summary>
    private void OnPullEnemies(Action<RecoilEnemiesToRadius> orig, RecoilEnemiesToRadius self) {
        _pulledCopies.Clear();
        try {
            var enemies = self.enemies;
            var ownPull = enemies.Count > 0 && HasMembers && IsLocalPull(self);
            for (var i = enemies.Count - 1; i >= 0; i--) {
                var enemy = enemies[i];
                if (enemy.Obj == null || enemy.Transform == null || enemy.Collider == null || enemy.Recoil == null) {
                    enemies.RemoveAt(i);
                    continue;
                }

                if (ownPull && TryGetEntity(enemy.Obj, out var entity, out var isClientCopy) && isClientCopy) {
                    _pulledCopies.Add((entity, enemy.Transform, enemy.Transform.position));
                }
            }
        } catch (Exception e) {
            if (!_pullFailed) {
                _pullFailed = true;
                Logger.Error($"Could not look at what a pull holds:\n{e}");
            }
        }

        orig(self);

        foreach (var (entity, transform, position) in _pulledCopies) {
            if (transform != null && transform.position != position) {
                entity.NotePulledHere();
            }
        }

        _pulledCopies.Clear();
    }

    /// <summary>
    /// Whether a pull on enemies is the local player's own: a part of their character, like the storm of a silk skill
    /// or a crest's bind, or of a thing of their tools, like a shard they threw or a snare they set.
    /// </summary>
    private static bool IsLocalPull(RecoilEnemiesToRadius pull) {
        var hero = HeroController.SilentInstance;
        return hero != null && pull.transform.IsChildOf(hero.transform) ||
               LocalToolComponent.IsLocalTool(pull.gameObject);
    }

    /// <summary>
    /// Finds the entity whose host or client object is the given object.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="found">The entity.</param>
    /// <param name="isClientCopy">Whether the object is the client object, which the scene host controls.</param>
    /// <returns>Whether the object belongs to an entity.</returns>
    private bool TryGetEntity(
        GameObject gameObject,
        [NotNullWhen(true)] out Entity.Entity? found,
        out bool isClientCopy
    ) {
        found = null;
        isClientCopy = false;

        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Object.Client == gameObject) {
                found = entity;
                isClientCopy = true;
                return true;
            }

            if (entity.Object.Host == gameObject) {
                found = entity;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the entity with the given ID.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <returns>The entity, or null if no entity in the scene has that ID.</returns>
    private Entity.Entity? FindEntity(ushort entityId) {
        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Id == entityId) {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// Sends the knockback of a hit of the local player on an enemy that the scene host controls to the members in the
    /// room, whose scene host applies it.
    /// </summary>
    /// <param name="entityId">The ID of the entity that was knocked back.</param>
    /// <param name="direction">The way it was knocked.</param>
    /// <param name="magnitude">How hard it was knocked.</param>
    /// <param name="id">The number to send it under, which comes back stamped on the positions that have it.</param>
    /// <returns>Whether it was sent, which is whether there is anyone there to make it happen.</returns>
    private bool SendKnockback(ushort entityId, int direction, float magnitude, byte id) {
        if (!_netClient.IsConnected || !IsAnyMemberInRoom()) {
            return false;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(direction);
        writer.Write(magnitude);
        writer.Write(id);
        writer.Write(Entity.Entity.RequestTag);
        writer.Flush();

        return SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EnemyKnockback,
            EntityId = entityId,
            Hit = stream.ToArray()
        });
    }

    /// <summary>
    /// Applies the knockback of a hit of the partner on an enemy, if the local game is the scene host and so controls
    /// the enemy.
    /// </summary>
    private void ApplyKnockback(CoopHitUpdate update) {
        int direction;
        float magnitude;
        byte id;
        ushort tag;
        try {
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            direction = reader.ReadInt32();
            magnitude = reader.ReadSingle();
            id = reader.ReadByte();
            tag = reader.ReadUInt16();
        } catch (IOException) {
            Logger.Warn($"Could not read the knockback of a hit of the partner on entity {update.EntityId}");
            return;
        }

        if (!_entityManager.IsSceneHost || FindEntity(update.EntityId) is not { } entity) {
            return;
        }

        // Every way out from here notes the number, the ways that do nothing most of all. The game that sent this
        // is holding the positions of that enemy back until this number comes back to it, and a knockback nobody
        // applied is the one case where it would wait for something that is never coming - so it is sent back with
        // the next position, which is where the enemy really is and always was.
        var enemy = entity.Object.Host;
        if (enemy == null || !enemy.activeInHierarchy || !enemy.TryGetComponent<Recoil>(out var recoil) ||
            enemy.TryGetComponent<HealthManager>(out var healthManager) && healthManager.GetIsDead()) {
            entity.NoteAnticipation(tag, id);
            return;
        }

        var recoilBefore = recoil.recoilTimeRemaining;
        recoil.RecoilByDirection(direction, magnitude);
        // What is left on the knockback's clock is how much longer this game goes on carrying the enemy along, and
        // the player waiting on this is told nothing until then. They have already watched their own copy go the
        // whole way; a position from the first moment of the same knockback would only pull it back to the start.
        // Where it lands they are told at once, beside every position until it is over, and their copy goes there
        // (Entity.TakeWhileKnockedBack); only for one that started, as their game takes a number only for one that
        // started there
        Vector2? landsAt = KnockbackStarted(recoil, recoilBefore) ? WhereItLands(recoil) : null;
        if (landsAt is { } landing) {
            WatchKnock(recoil, entity, false, direction, magnitude, "the partner's hit");
            if (id != 0) {
                var watch = _knockWatches[recoil];
                watch.ToldAlong = Vector2.Dot(landing - watch.From, watch.Axis);
            }
        }

        entity.NoteAnticipation(tag, id, recoil.recoilTimeRemaining, landsAt);
    }

    /// <summary>
    /// Finds the entity whose copy on show in this game is the given object or holds it as a part.
    /// </summary>
    /// <param name="part">The object.</param>
    /// <returns>The entity, or null if the object is no part of a copy.</returns>
    private Entity.Entity? FindCopyHolding(GameObject part) {
        for (var transform = part.transform; transform != null; transform = transform.parent) {
            if (TryGetEntity(transform.gameObject, out var entity, out var isClientCopy)) {
                return isClientCopy ? entity : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Makes a hit of the local player on a part of the copy of something that the scene host runs, and sends the
    /// scene host what the hit made the part tell the copy's state machines. The copy runs none of them, and a tink
    /// tells them without a word to anyone else: a player whose game showed the copy struck a bell falling at them and
    /// it fell on, while the same hit in the scene host's game knocked it away. The spark and the recoil of the hit
    /// are this game's own and happen here as usual; the copy moves as the scene host's game then moves the thing.
    /// </summary>
    /// <param name="copied">The entity whose copy is hit.</param>
    /// <param name="responder">The part that is hit.</param>
    /// <param name="hit">The hit.</param>
    /// <returns>How the part responded to the hit.</returns>
    private IHitResponder.HitResponse HitCopy(Entity.Entity copied, IHitResponder responder, HitInstance hit) {
        var (lastCopy, lastTold) = (_copyBeingHit, _toldCopy);
        List<(byte FsmIndex, string EventName)> told = [];
        (_copyBeingHit, _toldCopy) = (copied, told);

        IHitResponder.HitResponse response;
        try {
            response = responder.Hit(hit);
        } finally {
            (_copyBeingHit, _toldCopy) = (lastCopy, lastTold);
        }

        foreach (var (fsmIndex, eventName) in told) {
            PlayOrSend(copied, fsmIndex, eventName, "struck");
        }

        return response;
    }

    /// <summary>
    /// Hook for <see cref="PlayMakerFSM.SendEvent(string)"/>. While the local player's hit lands on a copy (see
    /// <see cref="HitCopy"/>), an event for one of the copy's own state machines is written down to go to the scene
    /// host rather than told: the copy's state machines stay where the scene host says they are. While a tink of the
    /// local player's hit tells a state machine of the room (see <see cref="HitRoomTink"/>), what it tells is told and
    /// written down with what it rolled, to go to the partner.
    /// </summary>
    private void OnFsmSendEvent(Action<PlayMakerFSM, string> orig, PlayMakerFSM self, string eventName) {
        if (_copyBeingHit is { } copied) {
            var fsmIndex = copied.ClientFsms.IndexOf(self);
            if (fsmIndex >= 0) {
                _toldCopy.Add(((byte) fsmIndex, eventName));
                return;
            }
        }

        // Told here as usual, and written down with the dice it rolled, for the partner's game to be told the same with
        // the same dice. An event that leads nowhere from where the state machine is does nothing. What the state
        // machine tells itself on the way is not the tink's: over there it follows from this again by itself.
        if (ReferenceEquals(self, _toldByTink) && Answers(self, eventName)) {
            var told = _toldByTink;
            _toldByTink = null;
            try {
                _toldRoom.Add((eventName, SharedDice.Record(SendEventCall(orig, self, eventName))));
            } finally {
                _toldByTink = told;
            }

            return;
        }

        orig(self, eventName);
    }

    /// <summary>
    /// An event told to a state machine as an action. Made apart from <see cref="OnFsmSendEvent"/>, whose parameters a
    /// lambda in it made into a closure on every event told to a state machine of the game.
    /// </summary>
    private static Action SendEventCall(Action<PlayMakerFSM, string> orig, PlayMakerFSM self, string eventName) {
        return () => orig(self, eventName);
    }

    /// <summary>
    /// Whether an event leads a state machine anywhere from the state it is in.
    /// </summary>
    private static bool Answers(PlayMakerFSM fsm, string eventName) {
        var state = fsm.Fsm.ActiveState;
        return state != null && Array.Exists(state.Transitions, transition => transition.EventName == eventName) ||
               Array.Exists(fsm.FsmGlobalTransitions, transition => transition.EventName == eventName);
    }

    /// <summary>
    /// Makes a hit of the local player on a tink of the room that tells a state machine of being struck, and sends
    /// the partner what it told the state machine. A tink was left to the player who struck it, since most only spark
    /// and fling that player off, but some move the world: a bell that a player struck upwards flew off in their game
    /// and fell on in the other. The partner's game tells its state machine the same, with the dice this game had as it
    /// told it, so that the bell flies off at the same angle there (see <see cref="SharedDice"/>). The spark and the
    /// recoil stay here.
    /// </summary>
    /// <param name="tink">The tink that is struck.</param>
    /// <param name="told">The state machine that it tells.</param>
    /// <param name="hit">The hit.</param>
    /// <returns>How the tink responded to the hit.</returns>
    private IHitResponder.HitResponse HitRoomTink(
        TinkEffect tink,
        PlayMakerFSM told,
        HitInstance hit
    ) {
        // A thing that a creature threw goes after the player who struck it, and goes by its name and where it was as
        // they struck: what the tink tells it can put it back into the pool, which takes its name off it. The tink is
        // a strike of this game's player, to what it tells too (see IsMakingLocalStrike)
        using var strike = new LocalStrike(true);
        var turned = TurnThrownToLocalPlayer(tink.gameObject, out var before);
        var thrownPath = turned != null ? ThrownThings.PathOf(told.gameObject) : null;

        _toldByTink = told;
        _toldRoom.Clear();

        IHitResponder.HitResponse response;
        try {
            response = HitAsLocal(tink, hit);
        } finally {
            _toldByTink = null;
        }

        try {
            if (_toldRoom.Count == 0) {
                TurnThrownBack(turned, before);
            } else if (CreateEventsUpdate(told, _toldRoom, thrownPath) is { } update && _netClient.IsConnected) {
                update.Strike = LocalStrikeNumber;
                SendToRoomMembers(update);
                NoteTraffic(
                    update.Scene, update.Path, $"sent {_toldRoom.Count} event(s) of a tink to {update.Responder}"
                );
            }
        } finally {
            _toldRoom.Clear();
        }

        return response;
    }

    /// <summary>
    /// Makes a hit of the local player on an object of the room that is there for the player who strikes it, marked as
    /// theirs for what the object tells the world of the direction it was struck in (see
    /// <see cref="OnSendHitInDirection"/>).
    /// </summary>
    /// <param name="responder">The object.</param>
    /// <param name="hit">The hit.</param>
    /// <returns>How the object responded to the hit.</returns>
    private IHitResponder.HitResponse HitAsLocal(IHitResponder responder, HitInstance hit) {
        var last = _localPersonalHit;
        _localPersonalHit = true;
        try {
            return responder.Hit(hit);
        } finally {
            _localPersonalHit = last;
        }
    }

    /// <summary>
    /// Sends the partner the direction in which the local player struck a tink of the room, for what moves by it to
    /// move the same way in their game (see <see cref="ReplayHitInDirection"/>). A tink is the striker's alone - its
    /// spark and the fling of the player off it - but some things in the world listen for the direction it was struck
    /// in and move by it: a platform struck along its rails slid off in one game and stood still in the other (USER
    /// 10-10, "有个打一下会随着轨道滑动过去的方块没有同步"). Only what listens is played there, with the dice this game had,
    /// not the spark or the fling. A hit response is left be: the partner's game replays the whole hit on it, which
    /// tells what listens there by itself.
    /// </summary>
    private void OnSendHitInDirection(
        Action<HitResponseBase, GameObject, HitInstance.HitDirection> orig,
        HitResponseBase self,
        GameObject source,
        HitInstance.HitDirection direction
    ) {
        CoopHitUpdate? update = null;
        try {
            if (!_replayingDirection && HitInDirectionField?.GetValue(self) != null &&
                (_localPersonalHit || IsLocalHeroPart(source)) && HasMembers) {
                update = CreateDirectionUpdate(self, source, direction);
            }
        } catch (Exception e) {
            if (!_sendFailed) {
                _sendFailed = true;
                Logger.Error($"Could not send a hit of the local player in a direction:\n{e}");
            }
        }

        if (update == null) {
            orig(self, source, direction);
            return;
        }

        var dice = SharedDice.Record(HitCall(orig, self, source, direction));
        if (_netClient.IsConnected) {
            update.Hit = SharedDice.Append(update.Hit, dice);
            SendToRoomMembers(update);
            NoteTraffic(update.Scene, update.Path, $"sent a hit {direction} on {update.Responder}");
        }
    }

    /// <summary>
    /// A hit sent on in a direction as it would be, as an action. Made apart from <see cref="OnSendHitInDirection"/>,
    /// whose parameters a lambda in it made into a closure on every hit sent on in a direction.
    /// </summary>
    private static Action HitCall(
        Action<HitResponseBase, GameObject, HitInstance.HitDirection> orig,
        HitResponseBase self,
        GameObject source,
        HitInstance.HitDirection direction
    ) {
        return () => orig(self, source, direction);
    }

    /// <summary>
    /// Whether an object is a part of the local player, such as the slash of their needle. Not by the topmost object
    /// above both: a player riding a lift sits under the lift, and so does what is in the room on it.
    /// </summary>
    private static bool IsLocalHeroPart(GameObject? gameObject) {
        var hero = HeroController.instance;
        return gameObject != null && hero != null && gameObject.transform.IsChildOf(hero.transform);
    }

    /// <summary>
    /// Creates the update that sends the partner a hit of the local player in a direction on a tink of the room.
    /// </summary>
    /// <returns>The update, or null if no member is in the scene or the tink is not one to send.</returns>
    private CoopHitUpdate? CreateDirectionUpdate(
        HitResponseBase tink,
        GameObject? source,
        HitInstance.HitDirection direction
    ) {
        if (!IsAnyMemberInRoom()) {
            return null;
        }

        var target = tink.gameObject;
        var type = tink.GetType();
        if (!IsPersonal(type) || !IsRoomObject(tink) || PersonalPlaces.Contains(target) ||
            !TryGetPlace(target, out var scene, out var path)) {
            return null;
        }

        var index = Array.IndexOf(target.GetComponents(type), tink);
        if (index is < 0 or > byte.MaxValue) {
            return null;
        }

        // Where it was struck from, and where what struck it sat under: a platform goes by the one, and by the other
        // when the one gives no way it can go
        var sourcePosition = source != null ? source.transform.position : target.transform.position;
        var rootPosition = source != null ? source.transform.root.position : sourcePosition;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) direction);
        writer.Write(sourcePosition.x);
        writer.Write(sourcePosition.y);
        writer.Write(sourcePosition.z);
        writer.Write(rootPosition.x);
        writer.Write(rootPosition.y);
        writer.Write(rootPosition.z);
        writer.Flush();

        return new CoopHitUpdate {
            Kind = CoopHitKind.ObjectDirection,
            Scene = scene,
            Path = path,
            Responder = type.FullName ?? type.Name,
            Index = (byte) index,
            Hit = stream.ToArray()
        };
    }

    /// <summary>
    /// Tells what listens for the direction a tink of the room was struck in that the partner struck it so in their
    /// game, from where they struck it, with the dice their game had (see <see cref="OnSendHitInDirection"/>).
    /// </summary>
    private void ReplayHitInDirection(CoopHitUpdate update) {
        var type = typeof(HitResponseBase).Assembly.GetType(update.Responder);
        if (type == null || !typeof(HitResponseBase).IsAssignableFrom(type)) {
            NotReplayed(update, "direction", "that kind of object is unknown here");
            return;
        }

        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "direction", "the object is not here");
            return;
        }

        var components = target.GetComponents(type);
        if (update.Index >= components.Length || components[update.Index] is not HitResponseBase tink) {
            NotReplayed(update, "direction", $"the object has only {components.Length} parts of that kind here");
            return;
        }

        if (!tink.isActiveAndEnabled || !IsRoomObject(tink)) {
            NotReplayed(update, "direction", "the object is switched off or not a part of the room here");
            return;
        }

        HitInstance.HitDirection direction;
        Vector3 sourcePosition, rootPosition;
        int[]? dice;
        try {
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            direction = (HitInstance.HitDirection) reader.ReadByte();
            sourcePosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            rootPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            dice = SharedDice.Read(reader);
        } catch (Exception e) {
            Logger.Warn($"Could not read a hit of the partner in a direction on {update.Path}: {e.Message}");
            return;
        }

        // A stand-in where what struck it was, under one where that sat
        if (_directionSourceRoot == null || _directionSource == null) {
            if (_directionSourceRoot != null) {
                Object.Destroy(_directionSourceRoot);
            }

            _directionSourceRoot = new GameObject("Coop Direction Hit Source Root");
            Object.DontDestroyOnLoad(_directionSourceRoot);
            _directionSource = CreateHitSource("Coop Direction Hit Source");
            _directionSource.transform.SetParent(_directionSourceRoot.transform, false);
        }

        _directionSourceRoot.transform.position = rootPosition;
        _directionSource.transform.position = sourcePosition;
        PutThrownWhereItWas(target, update);

        _replayingDirection = true;
        try {
            var source = _directionSource;
            SharedDice.Throw(dice, () => tink.SendHitInDirection(source, direction));
        } catch (Exception e) {
            Logger.Warn($"Could not replay a hit of the partner in a direction on {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, $"got a hit {direction} on {update.Responder}, whose replay failed");
            return;
        } finally {
            _replayingDirection = false;
        }

        NoteReplayed(update, "direction", true);
    }

    /// <summary>
    /// Creates the update that sends the events that a state machine of the room was told here to the partner.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="events">The events, each with the dice as it was told.</param>
    /// <param name="thrownPath">For a state machine of a thing that a creature threw, its path as it was before it
    /// was told them (see <see cref="ThrownThings.PathOf(GameObject)"/>), which they can take away.</param>
    /// <returns>The update, or null if no member is in the scene or the object can't be found by others.</returns>
    private CoopHitUpdate? CreateEventsUpdate(
        PlayMakerFSM fsm,
        List<(string EventName, int[] Dice)> events,
        string? thrownPath = null
    ) {
        if (!IsAnyMemberInRoom()) {
            return null;
        }

        var target = fsm.gameObject;
        string scene, path;
        if (thrownPath != null) {
            scene = SceneManager.GetActiveScene().name;
            path = thrownPath;
        } else if (!IsRoomObject(fsm) || !TryGetPlace(target, out scene, out path)) {
            return null;
        }

        var sameName = Array.FindAll(target.GetComponents<PlayMakerFSM>(), other => other.FsmName == fsm.FsmName);
        var index = Array.IndexOf(sameName, fsm);
        if (index is < 0 or > byte.MaxValue) {
            return null;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) events.Count);
        foreach (var (eventName, dice) in events) {
            writer.Write(eventName);
            SharedDice.Write(writer, dice);
        }

        writer.Flush();

        return new CoopHitUpdate {
            Kind = CoopHitKind.ObjectEvents,
            Scene = scene,
            Path = path,
            Responder = fsm.FsmName,
            Index = (byte) index,
            Hit = stream.ToArray()
        };
    }

    /// <summary>
    /// Tells a state machine of the room the events that it was told in the partner's game, each with the dice their
    /// game had as it was told: by a tink of the partner's attack, or by the director of a game of the festival. Ones
    /// for a creature that plays a move through here wait until it is through (see <see cref="WaitsForAMove"/>).
    /// </summary>
    /// <param name="update">The events.</param>
    /// <param name="waited">For ones that waited, how long, in seconds; null for ones that have just come.</param>
    private void ReplayObjectEvents(CoopHitUpdate update, float? waited = null) {
        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "events", "the object is not here");
            return;
        }

        var fsms = Array.FindAll(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == update.Responder);
        if (update.Index >= fsms.Length) {
            NotReplayed(update, "events", $"the object has only {fsms.Length} state machines of that name here");
            return;
        }

        var told = fsms[update.Index];
        if (!told.isActiveAndEnabled || !IsRoomObject(told)) {
            NotReplayed(update, "events", "the state machine is switched off or not a part of the room here");
            return;
        }

        if (waited == null && WaitsForAMove?.Invoke(target) == true) {
            _heldReplays.Add((update, target, Time.unscaledTime));
            return;
        }

        List<(string EventName, int[] Dice)> events = [];
        try {
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            var count = reader.ReadByte();
            for (var i = 0; i < count; i++) {
                var eventName = reader.ReadString();
                events.Add((eventName, SharedDice.Read(reader) ?? []));
            }
        } catch (IOException) {
            Logger.Warn($"Could not read the events the partner's game told {update.Path}");
            return;
        }

        PutThrownWhereItWas(target, update);

        var answered = false;
        _isReplaying = true;
        ReplayedStriker = update.PlayerId;
        ReplayedStrikeNumber = update.Strike;
        try {
            _gamePatcher.RunAsRemoteHit(() => {
                foreach (var (eventName, dice) in events) {
                    answered |= Answers(told, eventName);
                    SharedDice.Throw(dice, () => told.SendEvent(eventName));
                }
            });
        } catch (Exception e) {
            Logger.Warn($"Could not replay the events the partner's game told {update.Path}:\n{e}");
            return;
        } finally {
            _isReplaying = false;
        }

        NoteReplayed(update, "events", answered);
        ReplayedStrike?.Invoke(target, update.PlayerId, update.Strike);
    }

    /// <summary>
    /// Says that the copy of an entity touched the local player (see <see cref="Entity.Entity.ListenForTouches"/>), or
    /// that one of its parts caught them or a thing of theirs (see <see cref="Entity.Entity.CatchEvents"/>).
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event that the FSM sends itself for a touch, or that the part told it.</param>
    /// <param name="caught">For a catch, what the part set on the FSM along with the event; null for a touch.</param>
    /// <param name="grabbedThePlayer">Whether the part that told it grabbed the player themselves.</param>
    private void OnCopyTouchedLocalPlayer(
        Entity.Entity copied,
        byte fsmIndex,
        string eventName,
        Entity.ToldValues? caught,
        bool grabbedThePlayer
    ) {
        PlayOrSend(
            copied, fsmIndex, eventName,
            caught == null ? "touched" : grabbedThePlayer ? "was caught by" : "had something caught by", caught,
            grabbedThePlayer
        );
    }

    /// <summary>
    /// Says that a talk of the local player with the copy of an entity told the creature to go on from it, as the knight
    /// asked to spar is told to start (see Entity.HandOver). The creature runs in the scene host's game, so that is where
    /// it goes.
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event.</param>
    private void OnCopyToldByLocalTalk(Entity.Entity copied, byte fsmIndex, string eventName) {
        PlayOrSend(copied, fsmIndex, eventName, "ended a talk that hands them over to");
    }

    /// <summary>
    /// Says that the local player came into a range of the copy of an entity that wakes the creature (see
    /// Entity.CheckWokenByLocalPlayer): the copy wakes here at once, and the creature in the scene host's game wakes the
    /// same way, going after the local player.
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event that the range sends.</param>
    private void OnCopyWokenByLocalPlayer(Entity.Entity copied, byte fsmIndex, string eventName) {
        PlayOrSend(copied, fsmIndex, eventName, "came near", setOff: true);
    }

    /// <summary>
    /// Plays at once what a wound of the local player makes the copy of an entity do, in each FSM of it that goes
    /// somewhere on it (see Entity.FindWoundReactions), and sends the scene host the same, where the creature answers
    /// it at the local player as the copy does (see PlaySetOff). One that takes the creature into a choice of what it
    /// does next is only sent (see <see cref="PlayOrSend"/>).
    /// </summary>
    /// <param name="struck">The entity.</param>
    private void SetOffByWound(Entity.Entity struck) {
        var reactions = struck.FindWoundReactions();
        if (reactions.Count == 0) {
            return;
        }

        // Struck by this game's player, so it is this game's player that the copy goes after
        if (HeroController.instance != null && struck.Object.Client != null) {
            GamePatcher.SetTargetOf(struck.Object.Client, HeroController.instance.gameObject);
        }

        foreach (var (fsmIndex, eventName) in reactions) {
            PlayOrSend(struck, fsmIndex, eventName, "wounded", setOff: true);
        }
    }

    /// <summary>
    /// Says that a sign of the local player reached the copy of an entity, whose own FSM listens for it or whose FSM
    /// that each game runs by itself and that listens for it told the creature what to make of it (see
    /// Entity.CopyHeardOwnSign): the copy plays it here at once, and the creature in the scene host's game the same
    /// way. A creature that can be hurt goes after the local player there, as one that the player set off; one that
    /// cannot, like an ally that fights beside them, keeps to what it goes after, which may be the creature it fights
    /// rather than a player. The boss of a room that not every player is in yet hears nothing of it (see
    /// <see cref="ShutsOutSign"/>), which is asked of the room's own creature in the state the scene host says.
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event: the sign itself, or what the listening FSM told the creature.</param>
    /// <param name="sign">The sign of the local player that it heard.</param>
    private void OnCopyHeardOwnSign(Entity.Entity copied, byte fsmIndex, string eventName, string sign) {
        if (fsmIndex < copied.HostFsms.Count && copied.HostFsms[fsmIndex] is { } roomFsm && roomFsm != null &&
            fsmIndex < copied.ClientFsms.Count && copied.ClientFsms[fsmIndex] is { } copyFsm && copyFsm != null &&
            ShutsOutSign?.Invoke(roomFsm.Fsm, Entity.Action.EntityFsmActions.HostStateOf(copyFsm.Fsm)) == true) {
            Logger.Info(
                $"The local player's sign '{sign}' does not reach the copy of entity {copied.Id}: not every player " +
                "is in its boss room yet"
            );
            return;
        }

        var canBeHurt = copied.Object.Client != null && copied.Object.Client.GetComponent<HealthManager>() != null;
        PlayOrSend(copied, fsmIndex, eventName, $"gave the sign '{sign}' to", setOff: true, goAfter: canBeHurt);
    }

    /// <summary>
    /// Plays at once what the local player's strike or touch told an FSM of the copy of an entity, where the entity
    /// says so (see <see cref="Entity.Entity.PlayHere"/>), and sends the scene host all that it needs to play the same;
    /// otherwise sends it only the event, and the copy shows what the scene host's game then does. A catch of the local
    /// player is played here even while nobody is there to be sent it, as it waits for no answer: what catches a player
    /// is their own game's to say. Anything else needs someone to send it to: played here alone, the copy would go off
    /// by itself and wait for an answer that never comes. Anything but a catch that takes the creature into a choice
    /// of what it does next is only sent: the creature chooses in the scene host's game, with its dice, if it still
    /// leads anywhere there, and takes no notice of it otherwise (Entity.LeadsIntoAChoice; USER 11-12
    /// "客机就不应该挑招啊", "挑招也不能让客机来啊").
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event.</param>
    /// <param name="what">What the local player did to the copy, for the log.</param>
    /// <param name="caught">For a catch, what the part that caught set on the FSM along with the event; null for a
    /// strike or a touch.</param>
    /// <param name="grabbedThePlayer">Whether the part that told it grabbed the player themselves.</param>
    /// <param name="setOff">Whether the local player set the creature off themselves - woke it by coming near, told it
    /// something with a state machine of their own, like the harpoon that hooks it (see <see cref="TellCopy"/>), or
    /// gave a sign of their own that it heard (see <see cref="OnCopyHeardOwnSign"/>) - which plays here whatever the
    /// creature, and has the creature go after them in the scene host's game.</param>
    /// <param name="goAfter">Whether the creature goes after them in the scene host's game, where that is not what
    /// <paramref name="setOff"/> says.</param>
    private void PlayOrSend(
        Entity.Entity copied,
        byte fsmIndex,
        string eventName,
        string what,
        Entity.ToldValues? caught = null,
        bool grabbedThePlayer = false,
        bool setOff = false,
        bool? goAfter = null
    ) {
        if (!CanSendEntityTouch()) {
            // A catch is played here all the same, and nothing of it sent: between the scene host leaving the room and
            // this game taking the creature over, a player was let go of as soon as they were caught
            if (caught != null && copied.PlayHere(fsmIndex, eventName, caught, setOff) is { } alone) {
                Logger.Info(
                    $"The local player {what} the copy of entity {copied.Id}, which took '{eventName}' here at once and " +
                    $"went to '{alone.State}', with nobody in the room to be sent it"
                );
                return;
            }

            // The copy could not take it, so nothing would ever let go of a player that the part started it on already
            if (grabbedThePlayer && !Entity.Entity.AnyLeadsACatch()) {
                Entity.Action.EntityFsmActions.LetGoOfTheHeldLocalPlayer(
                    $"the copy of entity {copied.Id} could not take the catch, with nobody in the room to be sent it"
                );
            }

            return;
        }

        var chooses = caught == null && copied.LeadsIntoAChoice(fsmIndex, eventName);
        if (chooses) {
            Logger.Info(
                $"'{eventName}' takes the copy of entity {copied.Id} into a choice of what it does next, which the " +
                "scene host's game makes, so it is not played here"
            );
        }

        var wentAfter = goAfter ?? setOff;
        if (!chooses && copied.PlayHere(fsmIndex, eventName, caught, setOff) is { } input) {
            Logger.Info(
                $"The local player {what} the copy of entity {copied.Id}, which took '{eventName}' here at once and " +
                $"went to '{input.State}', and the scene host is sent it with where the copy was"
            );
            SendEntityInput(copied.Id, fsmIndex, eventName, input, wentAfter);
            return;
        }

        // What a creature does with a player that one of its parts grabbed or caught is up to that player's game
        // (PlayHere), and nothing is sent of one that the copy could not take here: sent on its own, the scene host
        // would hold nobody and wait on their struggles for good, or play a combo on a player nobody caught. A player
        // that the part already held is let go, unless a copy plays a catch of them already, as nothing else ends a
        // hold
        if (grabbedThePlayer) {
            Logger.Info(
                $"The local player {what} the copy of entity {copied.Id}, which could not take '{eventName}' here, so " +
                "nothing comes of it"
            );
            if (!Entity.Entity.AnyLeadsACatch()) {
                Entity.Action.EntityFsmActions.LetGoOfTheHeldLocalPlayer(
                    $"the copy of entity {copied.Id} could not take the catch"
                );
            }

            return;
        }

        if (caught != null) {
            Logger.Info(
                $"The local player {what} the copy of entity {copied.Id}, which could not take '{eventName}' here, so " +
                "nothing comes of it"
            );
            return;
        }

        Logger.Info($"The local player {what} the copy of entity {copied.Id}, so the scene host is sent '{eventName}'");

        // One that the local player set off goes after them over there all the same
        SendToRoomMembers(new CoopHitUpdate {
            Kind = wentAfter ? CoopHitKind.EntitySetOff : CoopHitKind.EntityTouch,
            EntityId = copied.Id,
            Index = fsmIndex,
            Responder = eventName,
            Hit = []
        });
    }

    /// <summary>
    /// Sends the scene host a strike or touch of the local player on the copy of an entity that the copy's FSM played
    /// at once (see <see cref="Entity.Entity.PlayHere"/>), with where the copy was and how it moved, the dice the FSM
    /// rolled and this game's round trip to the server.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity that the event is for.</param>
    /// <param name="eventName">The event.</param>
    /// <param name="input">What the copy's FSM played.</param>
    /// <param name="setOff">Whether the local player set the creature off themselves, so that it goes after
    /// them.</param>
    private void SendEntityInput(
        ushort entityId,
        byte fsmIndex,
        string eventName,
        Entity.InputStart input,
        bool setOff = false
    ) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(input.State);
        writer.Write(input.From);
        writer.Write(input.FromStep);
        writer.Write(input.Position.x);
        writer.Write(input.Position.y);
        writer.Write(input.Anticipation);
        writer.Write((ushort) Mathf.Clamp(_netClient.UpdateManager.AverageRtt, 0, ushort.MaxValue));
        writer.Write(input.Motion.HasValue);
        if (input.Motion is { } motion) {
            writer.Write(motion.Velocity.x);
            writer.Write(motion.Velocity.y);
            writer.Write(motion.Angle);
            writer.Write(motion.Spin);
        }

        SharedDice.Write(writer, input.Dice);

        // Whether it was a catch, and what the part that caught set on the FSM along with it, and for one that this
        // game leads the way it went here
        writer.Write(input.Caught != null);
        if (input.Caught != null) {
            input.Caught.Write(writer);
            var path = input.Path ?? [];
            writer.Write((byte) path.Length);
            foreach (var state in path) {
                writer.Write(state);
            }
        }

        // Whether the local player set the creature off themselves, by coming near or with the harpoon
        writer.Write(setOff);

        // The tag that the scene host's answer goes under
        writer.Write(Entity.Entity.RequestTag);

        writer.Flush();

        SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EntityInput,
            EntityId = entityId,
            Index = fsmIndex,
            Responder = eventName,
            Hit = stream.ToArray()
        });
    }

    /// <summary>
    /// Takes a strike or touch of the partner on their copy of an entity that their game played at once, if this game
    /// is the scene host and so runs it (see <see cref="Entity.Entity.TakeInput"/>).
    /// </summary>
    /// <param name="update">The update of the partner's strike or touch.</param>
    private void ApplyEntityInput(CoopHitUpdate update) {
        if (!_entityManager.IsSceneHost || FindEntity(update.EntityId) is not { } entity) {
            return;
        }

        Entity.InputStart input;
        int partnerRtt;
        bool setOff;
        try {
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            var state = reader.ReadString();
            var from = reader.ReadString();
            var fromStep = reader.ReadUInt16();
            var position = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            var anticipation = reader.ReadByte();
            partnerRtt = reader.ReadUInt16();
            Entity.InputStart.BodyMotion? motion = reader.ReadBoolean()
                ? new Entity.InputStart.BodyMotion(
                    new Vector2(reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle(), reader.ReadSingle()
                )
                : null;
            var dice = SharedDice.Read(reader) ?? [];
            var caught = reader.BaseStream.Position < reader.BaseStream.Length && reader.ReadBoolean()
                ? Entity.ToldValues.Read(reader)
                : null;
            string[]? path = null;
            if (caught != null && reader.BaseStream.Position < reader.BaseStream.Length) {
                path = new string[reader.ReadByte()];
                for (var i = 0; i < path.Length; i++) {
                    path[i] = reader.ReadString();
                }

                if (path.Length == 0) {
                    path = null;
                }
            }

            setOff = reader.ReadBoolean();
            var tag = reader.ReadUInt16();
            input = new Entity.InputStart(
                state, from, fromStep, position, motion, dice, anticipation, caught, path, tag
            );
        } catch (IOException e) {
            Logger.Warn($"Could not read what the partner did to the copy of entity {update.EntityId}: {e.Message}");
            return;
        }

        // What it checks of the player who did it is checked of the partner (SharedDice.JudgeFor)
        var elapsed = Mathf.Min((partnerRtt + _netClient.UpdateManager.AverageRtt) / 1000f, MaxStrikeCatchUp);
        var hostFsm = update.Index < entity.HostFsms.Count ? entity.HostFsms[update.Index] : null;
        var sameWay = false;
        void Take() => SharedDice.JudgeFor(hostFsm != null ? hostFsm.Fsm : null, CrestOf(update.PlayerId), () =>
            sameWay = entity.TakeInput(
                update.Index, update.Responder, input, elapsed, update.PlayerId, FigureOf(update.PlayerId)
            )
        );

        if (setOff) {
            PlaySetOff(entity, update, hostFsm, Take);
        } else {
            Take();
        }

        // Their copy may have played a strike from before this creature caught a player: it frees the one it holds
        if (!sameWay && entity.StrikeFrees(update.Index, update.Responder, $"Player {update.PlayerId}")) {
            return;
        }

        Logger.Info(
            sameWay
                ? $"The partner played '{update.Responder}' on the copy of entity {update.EntityId}, so it is played " +
                  $"here from where their copy was with their dice, and went to '{input.State}' too, " +
                  $"{elapsed:0.00} s on"
                : $"The partner played '{update.Responder}' on the copy of entity {update.EntityId}, which went to " +
                  $"'{input.State}' there, but not here"
        );
    }

    /// <summary>
    /// Has a creature that the partner set off - woke by coming near, hooked with the harpoon or heard a sign of
    /// theirs - go after the partner, as it would have gone after the one player there is who set it off. Only when it
    /// takes the event: one that is up already keeps whom it chose, and the boss of a room that not every player is in
    /// yet never hears the sign (see <see cref="ShutsOutSign"/>). A wound is answered instead (see PlaySetOff).
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="update">The update, from the partner, with the index of the FSM and the event.</param>
    private void GoAfterSetter(Entity.Entity entity, CoopHitUpdate update) {
        if (update.Index < entity.HostFsms.Count && entity.HostFsms[update.Index] is { } fsm && fsm != null &&
            fsm.Fsm?.ActiveState is { } state &&
            Entity.Action.EntityFsmActions.FindTransition(fsm.Fsm, state, update.Responder) != null &&
            _playerData.TryGetValue(update.PlayerId, out var setter) && setter.PlayerObject != null &&
            entity.Object.Host != null && (!Entity.Entity.PlayerSigns.Contains(update.Responder) ||
                                           ShutsOutSign?.Invoke(fsm.Fsm, state.Name) != true)) {
            GamePatcher.SetTargetOf(entity.Object.Host, setter.PlayerObject);
        }
    }

    /// <summary>
    /// Sends the scene host a state that the copy of an entity went to in a catch that this game leads, or would go
    /// out of it to (see <see cref="Entity.Entity.CatchWentOn"/>).
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM.</param>
    /// <param name="catchNumber">The number that the catch went under.</param>
    /// <param name="step">The number of the step.</param>
    /// <param name="stateName">The state.</param>
    private void OnCatchWentOn(Entity.Entity copied, byte fsmIndex, byte catchNumber, byte step, string stateName) {
        if (!CanSendEntityTouch()) {
            return;
        }

        SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EntityCatchState,
            EntityId = copied.Id,
            Index = fsmIndex,
            Responder = stateName,
            Hit = [catchNumber, step]
        });
    }

    /// <summary>
    /// Plays what the local player's strike on a part of the copy of an entity told the copy's FSM, as a strike of
    /// theirs is played (see <see cref="PlayOrSend"/>), or sends it to the scene host, whose game frees with it the
    /// player whom the creature holds (see <see cref="ApplyEntityTouch"/>).
    /// </summary>
    /// <param name="struck">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM.</param>
    /// <param name="eventName">The event that the part told the FSM.</param>
    private void OnCopyPartStruck(Entity.Entity struck, byte fsmIndex, string eventName) {
        PlayOrSend(struck, fsmIndex, eventName, "struck a part of", setOff: true);
    }

    /// <summary>
    /// Tells the game of the player whose catch an entity here follows that a strike freed them of it (see
    /// <see cref="Entity.Entity.LedCatchStruckFree"/>).
    /// </summary>
    /// <param name="struck">The entity.</param>
    /// <param name="leaderId">The ID of the player whose game leads the catch.</param>
    /// <param name="fsmIndex">The index of the FSM.</param>
    /// <param name="freeing">The event that lets them go.</param>
    private void OnLedCatchStruckFree(Entity.Entity struck, ushort leaderId, byte fsmIndex, string freeing) {
        if (!CanSendEntityTouch()) {
            return;
        }

        _netClient.UpdateManager.SetCoopHitUpdate(new CoopHitUpdate {
            TargetId = leaderId,
            Kind = CoopHitKind.EntityStruckFree,
            EntityId = struck.Id,
            Index = fsmIndex,
            Responder = freeing,
            Hit = []
        });
    }

    /// <summary>
    /// Lets the local player go from a catch of an entity that this game leads, which a strike of another player freed
    /// them of in the scene host's game (see <see cref="Entity.Entity.FreeFromTheCatch"/>).
    /// </summary>
    /// <param name="update">The update, with the index of the FSM and the event that lets them go.</param>
    private void ApplyStruckFree(CoopHitUpdate update) {
        if (FindEntity(update.EntityId) is { } entity) {
            entity.FreeFromTheCatch(update.Index, update.Responder);
        } else {
            Logger.Info(
                $"[Catches] Player {update.PlayerId} struck entity {update.EntityId} free of the local player, which " +
                "is gone here"
            );
        }
    }

    /// <summary>
    /// Sends the scene host where a talk of the local player with the copy of an entity took its FSM (see
    /// <see cref="Entity.Entity.TalkLedTo"/>).
    /// </summary>
    /// <param name="copied">The entity.</param>
    /// <param name="fsmIndex">The index of the FSM.</param>
    /// <param name="fromState">The state the talk started in.</param>
    /// <param name="toState">The state the talk led to.</param>
    private void OnTalkLedTo(Entity.Entity copied, byte fsmIndex, string fromState, string toState) {
        if (!CanSendEntityTouch()) {
            return;
        }

        SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EntityTalkEnd,
            EntityId = copied.Id,
            Index = fsmIndex,
            Path = fromState,
            Responder = toState
        });
    }

    /// <summary>
    /// Takes where a talk of the partner with their copy of an entity took its FSM, if this game is the scene host and
    /// so runs it (see <see cref="Entity.Entity.TakeTalkEnd"/>).
    /// </summary>
    /// <param name="update">The update.</param>
    private void ApplyEntityTalkEnd(CoopHitUpdate update) {
        if (!_entityManager.IsSceneHost || FindEntity(update.EntityId) is not { } entity) {
            return;
        }

        entity.TakeTalkEnd(update.Index, update.Path, update.Responder, FigureOf(update.PlayerId));
    }

    /// <summary>
    /// Takes a state that the partner's copy of an entity went to in a catch that their game leads, if this game is
    /// the scene host and so runs it (see <see cref="Entity.Entity.TakeCatchState"/>).
    /// </summary>
    /// <param name="update">The update.</param>
    private void ApplyEntityCatchState(CoopHitUpdate update) {
        if (!_entityManager.IsSceneHost || FindEntity(update.EntityId) is not { } entity || update.Hit.Length < 2) {
            return;
        }

        entity.TakeCatchState(update.PlayerId, update.Index, update.Hit[0], update.Hit[1], update.Responder);
    }

    /// <summary>
    /// The figure of a player in this room that creatures go after, or null if they have none here: what a catch that
    /// their game leads puts at the player it caught goes to it (see <see cref="Entity.Entity.PlayForPartner"/>).
    /// </summary>
    /// <param name="playerId">The ID of the player.</param>
    private GameObject? FigureOf(ushort playerId) {
        return _playerData.TryGetValue(playerId, out var player) && player.PlayerObject is { } figure &&
               PlayerTargetRegistry.GetTrackedPlayers().Contains(figure)
            ? figure
            : null;
    }

    /// <summary>
    /// Whether a member is there to be sent a touch or strike of the copy of an entity: connected and in this room.
    /// </summary>
    private bool CanSendEntityTouch() {
        return _netClient.IsConnected && IsAnyMemberInRoom();
    }

    /// <summary>
    /// Sends an entity the event that the partner's copy of it was touched or struck with, or set off by, if this game
    /// is the scene host and so runs it (see <see cref="Entity.Entity.PlayForPartner"/>). An FSM that has already
    /// moved on from where the event leads anywhere takes no notice of it, unless it holds a player there whom a
    /// strike with it frees (see <see cref="Entity.Entity.StrikeFrees"/>). A catch never comes this way: the caught
    /// player's game plays it, and sends it with what it played (see <see cref="PlayOrSend"/>).
    /// </summary>
    /// <param name="update">The update of the partner's touch.</param>
    private void ApplyEntityTouch(CoopHitUpdate update) {
        // The FSM is gone along with its creature once that died here, which a touch sent just before can reach after
        if (!_entityManager.IsSceneHost || FindEntity(update.EntityId) is not { } entity ||
            update.Index >= entity.HostFsms.Count || entity.HostFsms[update.Index] is not { } fsm || fsm == null ||
            fsm.Fsm == null) {
            return;
        }

        if (fsm.Fsm.ActiveState is not { } state ||
            Entity.Action.EntityFsmActions.FindTransition(fsm.Fsm, state, update.Responder) == null) {
            if (entity.StrikeFrees(update.Index, update.Responder, $"Player {update.PlayerId}")) {
                return;
            }

            Logger.Info(
                $"The partner touched or struck the copy of entity {update.EntityId} with '{update.Responder}', " +
                $"which leads nowhere from its '{fsm.ActiveStateName}' here, so it takes no notice of it"
            );
            return;
        }

        Logger.Info(
            $"The partner touched or struck the copy of entity {update.EntityId} in its '{state.Name}', so it is " +
            $"sent '{update.Responder}' here too"
        );

        void Play() {
            SharedDice.JudgeFor(fsm.Fsm, CrestOf(update.PlayerId), () => entity.PlayForPartner(
                fsm, false, () => fsm.SendEvent(update.Responder)
            ));
        }

        if (update.Kind == CoopHitKind.EntitySetOff) {
            PlaySetOff(entity, update, fsm, Play);
        } else {
            Play();
        }
    }

    /// <summary>
    /// Plays what the partner set off on a creature here, which goes after the partner as it takes it (see
    /// <see cref="GoAfterSetter"/>), so that what it measures of a player as it does is the partner. A sign of theirs
    /// that comes to nothing - the FSM that hears it is back where it heard it, like a creature that lets a player in
    /// one crest bind in peace - leaves it going after whom it went after before, as a sign of this game's player that
    /// comes to nothing does (Entity.GoAfterOwnSign). A wound of theirs the creature answers at them, as it answers one
    /// of this game's player (GamePatcher.AnswerWound): their copy of it answered it at them at once.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="update">The update, from the partner, with the index of the FSM and the event.</param>
    /// <param name="fsm">The FSM of the creature that takes it, or null.</param>
    /// <param name="play">What plays it.</param>
    private void PlaySetOff(Entity.Entity entity, CoopHitUpdate update, PlayMakerFSM? fsm, Action play) {
        var creature = entity.Object.Host;
        if (Entity.Entity.IsWoundEvent(update.Responder)) {
            if (creature != null && _playerData.TryGetValue(update.PlayerId, out var striker) &&
                striker.PlayerObject != null) {
                GamePatcher.AnswerWound(creature, striker.PlayerObject, play);
            } else {
                play();
            }

            return;
        }

        var isSign = Entity.Entity.PlayerSigns.Contains(update.Responder);
        var heardIn = fsm != null ? fsm.Fsm?.ActiveState : null;
        var hold = isSign && creature != null ? GamePatcher.TargetHoldOf(creature) : null;
        GoAfterSetter(entity, update);
        play();

        if (!isSign || creature == null || heardIn == null || fsm == null || fsm.Fsm?.ActiveState != heardIn) {
            return;
        }

        GamePatcher.GiveBackTarget(creature, hold);
        Logger.Info(
            $"The partner's '{update.Responder}' came to nothing on entity {update.EntityId}, which goes after whom " +
            "it went after before"
        );
    }

    /// <summary>
    /// The game's name for the crest that a player of another game wears, which every game is told, or null if it is
    /// not known: what a creature checks of the player who set it off is checked of them (see SharedDice.JudgeFor).
    /// </summary>
    /// <param name="playerId">The ID of the player.</param>
    private string? CrestOf(ushort playerId) {
        if (!_playerData.TryGetValue(playerId, out var player)) {
            return null;
        }

        try {
            return SSMP.Internals.CrestTypeExt.ToInternal(player.CrestType);
        } catch (InvalidOperationException) {
            return null;
        }
    }

    /// <summary>
    /// Sends what a hit of the local player on an enemy looked like to the members in the room, whose copies of the
    /// attack no longer hit that enemy themselves.
    /// </summary>
    /// <param name="entityId">The ID of the entity that was hit.</param>
    /// <param name="hit">The hit, which decides which effect is played.</param>
    /// <param name="blocked">Whether the enemy blocked the hit rather than took it.</param>
    /// <param name="enemyPosition">Where the enemy stood as the hit landed.</param>
    private void SendHitEffect(ushort entityId, HitInstance hit, bool blocked, Vector3? enemyPosition) {
        if (!_netClient.IsConnected || !IsAnyMemberInRoom()) {
            return;
        }

        SendToRoomMembers(new CoopHitUpdate {
            Kind = blocked ? CoopHitKind.EnemyBlockEffect : CoopHitKind.EnemyHitEffect,
            EntityId = entityId,
            Hit = WriteHit(hit, hit.CircleDirection ? enemyPosition : null)
        });
    }

    /// <summary>
    /// Plays what a hit of the partner on an enemy looked like, without the hit itself. The enemy's own health comes
    /// from whichever game controls it, so all that is left to do here is show that it was hit - and, in the game that
    /// runs the enemy, to count it (<see cref="HitCounters"/>).
    /// </summary>
    /// <param name="update">The update of the partner's hit.</param>
    private void ApplyHitEffect(CoopHitUpdate update) {
        if (FindHitEnemy(update.EntityId) is not { } healthManager) {
            return;
        }

        CreatureHitEvent?.Invoke(healthManager, null);

        if (!TryReadHit(update.Hit, out var hit, out var source)) {
            Logger.Warn($"Could not read the hit effect of the partner on entity {update.EntityId}");
            return;
        }

        var type = FindEntity(update.EntityId)!.Type;

        // A hit that the enemy is immune to does nothing to it but tell it of a blocked explosion, and one that
        // extracts from it only tells it so (HealthManager.TakeDamage): neither shows anything. The partner's game
        // sends them all the same, as the enemy takes them
        if (healthManager.IsImmuneTo(hit, _entityManager.IsSceneHost)) {
            return;
        }

        if (HitCounters.Extracts(healthManager, hit)) {
            if (_entityManager.IsSceneHost) {
                HitCounters.Extract(healthManager, type);
            }

            return;
        }

        if (_entityManager.IsSceneHost) {
            HitCounters.Count(healthManager, hit, type);
        }

        // A state machine that each game runs by itself to show the enemy being hit, like the shaking and the sparks of
        // a nest, hears of the partner's hit the way it heard of the local player's as that landed (see
        // EntityRegistryEntry.EachGameFsms). One that pays the player who struck hears of their own hits only
        // (EntityRegistryEntry.HitterGameFsms)
        foreach (var eventName in HitCounters.EventsOf(healthManager, hit)) {
            foreach (var fsm in healthManager.GetComponents<PlayMakerFSM>()) {
                if (EntityRegistry.IsEachGameFsm(type, fsm.FsmName)) {
                    fsm.SendEvent(eventName);
                }
            }
        }

        PlaceAroundEnemy(ref source, healthManager.transform);
        hit.Source = GetHitSource(source);

        // Shown as the enemy takes the hit, whether it has an effect of its own or not (HealthManager.TakeDamage)
        ShowCrestLooks(healthManager, hit);

        // The game leaves this one without an effect itself
        var receiver = healthManager.hitEffectReceiver;
        if (receiver == null || hit.AttackType == AttackTypes.RuinsWater) {
            return;
        }

        receiver.ReceiveHitEffect(hit);
    }

    /// <summary>
    /// Plays what a hit of the partner looked like that an enemy blocked: the spark where it struck and the clink,
    /// placed the way the enemy's own blocked hit places them. In the game that runs the enemy, its state machines
    /// hear of it too (<see cref="HitCounters.Block"/>): some block, bounce off or strike back at a blocked hit, which
    /// they did for the hits of the scene host's player alone. The knockback of the player who struck and the shake of
    /// their screen belong to their game.
    /// </summary>
    /// <param name="update">The update of the partner's hit.</param>
    private void ApplyBlockEffect(CoopHitUpdate update) {
        if (FindHitEnemy(update.EntityId) is not { } healthManager) {
            return;
        }

        CreatureHitEvent?.Invoke(healthManager, null);

        if (!TryReadHit(update.Hit, out var hit, out var source)) {
            Logger.Warn($"Could not read the blocked hit of the partner on entity {update.EntityId}");
            return;
        }

        PlaceAroundEnemy(ref source, healthManager.transform);
        hit.Source = GetHitSource(source);
        var enemy = healthManager.transform;
        var direction = DirectionUtils.GetCardinalDirection(hit.GetActualDirection(enemy, default));

        var clinks = Clinks(healthManager);
        if (_entityManager.IsSceneHost && FindEntity(update.EntityId) is { } entity) {
            HitCounters.Block(healthManager, hit, entity.Type, direction, clinks);
        }

        if (clinks) {
            ShowBlock(healthManager, hit.Source.transform.position, direction);
        }
    }

    /// <summary>
    /// Whether a creature clinks at a blow that it blocks now: the game plays one block at a time for it, and none at
    /// all for one that never clinks.
    /// </summary>
    private static bool Clinks(HealthManager healthManager) {
        return healthManager.tinkTimer <= 0f && healthManager.GetComponent<DontClinkGates>() == null;
    }

    /// <summary>
    /// Shows a blow that a creature blocked as the game shows one: the spark where it struck and the clink, one block
    /// at a time.
    /// </summary>
    /// <param name="healthManager">The creature.</param>
    /// <param name="from">Where the blow came from.</param>
    /// <param name="direction">The way it came, as one of the four.</param>
    private static void ShowBlock(HealthManager healthManager, Vector3 from, int direction) {
        healthManager.tinkTimer = 0.1f;
        if (healthManager.PreventInvincibleEffect || healthManager.blockHitPrefab == null) {
            return;
        }

        GetBlockEffectPlace(healthManager, from, direction, out var position, out var angle);

        var spark = healthManager.blockHitPrefab.Spawn();
        spark.transform.position = position;
        spark.transform.eulerAngles = new Vector3(0f, 0f, angle);

        if (!healthManager.hasAlternateInvincibleSound) {
            healthManager.regularInvincibleAudio.SpawnAndPlayOneShot(
                healthManager.audioPlayerPrefab, healthManager.transform.position
            );
        } else if (healthManager.alternateInvincibleSound != null &&
                   healthManager.TryGetComponent<AudioSource>(out var audioSource)) {
            audioSource.PlayOneShot(healthManager.alternateInvincibleSound);
        }
    }

    /// <summary>
    /// Where the spark of a blocked hit goes and which way it faces, as the game works it out: on the side of the
    /// enemy's box that the hit came from, level with where it came from.
    /// </summary>
    private static void GetBlockEffectPlace(
        HealthManager healthManager,
        Vector3 source,
        int direction,
        out Vector2 position,
        out float angle
    ) {
        var enemy = healthManager.transform.position;
        position = enemy;
        angle = 0f;

        var box = healthManager.boxCollider != null
            ? healthManager.boxCollider
            : healthManager.GetComponent<BoxCollider2D>();
        if (box == null) {
            return;
        }

        var left = enemy.x + box.offset.x - box.size.x * 0.5f;
        var right = enemy.x + box.offset.x + box.size.x * 0.5f;
        var bottom = enemy.y + box.offset.y - box.size.y * 0.5f;
        var top = enemy.y + box.offset.y + box.size.y * 0.5f;
        switch (direction) {
            case 0:
                position = new Vector2(left, source.y);
                break;
            case 1:
                position = new Vector2(source.x, Mathf.Max(source.y, bottom));
                angle = 90f;
                break;
            case 2:
                position = new Vector2(right, source.y);
                angle = 180f;
                break;
            case 3:
                position = new Vector2(Mathf.Clamp(source.x, left, right), Mathf.Min(source.y, top));
                angle = 270f;
                break;
        }
    }

    /// <summary>
    /// The tags of damage of the game by their name, as found (see <see cref="FindTag"/>), with null for a name that
    /// names none.
    /// </summary>
    private static readonly Dictionary<string, DamageTag?> TagsByName = new();

    /// <summary>
    /// When a tag of damage that the local player put on an enemy went to the members last, by the entity of the
    /// enemy and the name of the tag (see <see cref="OnOwnTagPut"/>).
    /// </summary>
    private static readonly Dictionary<(ushort Entity, string Tag), float> TagsSentAt = new();

    /// <summary>
    /// How often a tag that is on an enemy already goes to the members as it is put on again, at most, in seconds.
    /// </summary>
    private const float TagAgainInterval = 0.5f;

    /// <summary>
    /// Sends a tag of damage that the local player put on an enemy, or put on again, to the members in the room, whose
    /// games show it on their own of the enemy (see <see cref="ApplyTag"/>). The game puts it on only in the game of
    /// the player whose tool or needle it came from, and the poison of the partner's tools never showed on the other
    /// screen (USER 11-01: "她用带毒的工具，实际上我这边似乎连毒的效果都看不到，就是怪物被毒的效果"). A tag that
    /// is on already, put on again - as the imbued needle does with every strike - goes at most every
    /// <see cref="TagAgainInterval"/>: it only makes the stack there last as long again.
    /// </summary>
    private void OnOwnTagPut(HealthManager healthManager, DamageTag tag, int hitAmountOverride, bool isNewStack) {
        if (!_netClient.IsConnected || healthManager == null || tag == null || !IsAnyMemberInRoom() ||
            !TryGetEntity(healthManager.gameObject, out var entity, out _)) {
            return;
        }

        var ticks = hitAmountOverride > 0 ? $"{hitAmountOverride} ticks" : "all its ticks";
        var key = (entity.Id, tag.name);
        var now = Time.unscaledTime;
        if (!isNewStack && TagsSentAt.TryGetValue(key, out var sentAt) && now - sentAt < TagAgainInterval) {
            Logger.Info(
                $"[Tags] This player put '{tag.name}' on entity {entity.Id} ('{healthManager.name}') again, {ticks}; " +
                $"not sent, as it went {now - sentAt:0.00} s ago"
            );
            return;
        }

        if (TagsSentAt.Count > 256) {
            TagsSentAt.Clear();
        }

        TagsSentAt[key] = now;
        SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EnemyTag,
            EntityId = entity.Id,
            Responder = tag.name,
            Hit = BitConverter.GetBytes(hitAmountOverride)
        });
        Logger.Info(
            $"[Tags] This player put '{tag.name}' on entity {entity.Id} ('{healthManager.name}')" +
            $"{(isNewStack ? "" : " again")}, {ticks}; sent to the members in the room"
        );
    }

    /// <summary>
    /// Shows a tag of damage that the partner put on an enemy on the enemy here, with ticks that take no health, as the
    /// partner's game counts them (see HealthManagerComponent.ShowTag).
    /// </summary>
    /// <param name="update">The update of the partner's tag.</param>
    private void ApplyTag(CoopHitUpdate update) {
        if (update.Path.Length > 0) {
            ShowTagPut(update);
            return;
        }

        if (FindHitEnemy(update.EntityId) is not { } healthManager || FindTag(update.Responder) is not { } tag) {
            return;
        }

        var hitAmountOverride = update.Hit.Length >= 4 ? BitConverter.ToInt32(update.Hit, 0) : 0;
        var shown = Entity.Component.HealthManagerComponent.ShowTag(healthManager, tag, hitAmountOverride, out var whyNot);
        Logger.Info(
            $"[Tags] The partner put '{tag.name}' on entity {update.EntityId} ('{healthManager.name}'): " +
            (shown ? "shown here, its ticks taking no health" : $"not shown, as {whyNot}")
        );
    }

    /// <summary>
    /// A tag of damage of the game by its name, or null if there is none of that name.
    /// </summary>
    private static DamageTag? FindTag(string name) {
        // A name known to name none names none still; a tag that was unloaded since is looked for again
        if (TagsByName.TryGetValue(name, out var known)) {
            if (known is null) {
                return null;
            }

            if (known != null) {
                return known;
            }
        }

        foreach (var found in Resources.FindObjectsOfTypeAll<DamageTag>()) {
            if (found != null) {
                TagsByName[found.name] = found;
            }
        }

        if (TagsByName.TryGetValue(name, out var tag) && tag != null) {
            return tag;
        }

        TagsByName[name] = null;
        Logger.Warn($"[Tags] There is no tag of damage '{name}' in this game to show");
        return null;
    }

    /// <summary>
    /// The health of the enemy that a hit effect of the partner is about, or null when it is gone or dead here.
    /// </summary>
    /// <param name="entityId">The ID of the entity of the enemy.</param>
    private HealthManager? FindHitEnemy(ushort entityId) {
        GameObject? enemy = null;
        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Id == entityId) {
                // The scene host watches its own object, and everyone else the copy that follows it
                enemy = _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;
                break;
            }
        }

        if (enemy == null || !enemy.activeInHierarchy ||
            !enemy.TryGetComponent<HealthManager>(out var healthManager) || healthManager.GetIsDead()) {
            return null;
        }

        return healthManager;
    }

    /// <summary>
    /// Creates the update that sends a hit of the local player to the members in the room.
    /// </summary>
    /// <returns>The update, or null if no member is in the scene or the object can't be found by others.</returns>
    private CoopHitUpdate? CreateUpdate(Component component, HitInstance hit) {
        if (!IsAnyMemberInRoom()) {
            return null;
        }

        var target = component.gameObject;
        if (!TryGetPlace(target, out var scene, out var path)) {
            return null;
        }

        var type = component.GetType();
        var index = Array.IndexOf(target.GetComponents(type), component);
        if (index is < 0 or > byte.MaxValue || type.FullName == null) {
            return null;
        }

        return new CoopHitUpdate {
            Scene = scene,
            Path = path,
            Responder = type.FullName,
            Index = (byte) index,
            Hit = WriteHit(hit, null, component)
        };
    }

    /// <summary>
    /// Creates the update that sends a touch of the local player's attack on an object of the room to the members in
    /// the room, or of their body on a thing that a creature threw.
    /// </summary>
    /// <param name="receiver">The component that tells the object of the touch.</param>
    /// <param name="attack">What touches it.</param>
    /// <param name="thrownPath">For a thing that a creature threw, its path as it was before the touch (see
    /// <see cref="ThrownThings.PathOf(GameObject)"/>), which the touch can take away.</param>
    /// <param name="callback">For a receiver that hears more than one kind of touch, which it was.</param>
    /// <returns>The update, or null if no member is in the scene or the object can't be found by others.</returns>
    private CoopHitUpdate? CreateTouchUpdate(
        Component receiver,
        Collider2D attack,
        string? thrownPath = null,
        string? callback = null
    ) {
        if (!IsAnyMemberInRoom()) {
            return null;
        }

        var target = receiver.gameObject;
        var type = receiver.GetType();
        var index = Array.IndexOf(target.GetComponents(type), receiver);
        string scene, path;
        if (thrownPath != null) {
            scene = SceneManager.GetActiveScene().name;
            path = thrownPath;
        } else if (!TryGetPlace(target, out scene, out path)) {
            return null;
        }

        if (index is < 0 or > byte.MaxValue || type.FullName == null) {
            return null;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var position = attack.transform.position;
        writer.Write(position.x);
        writer.Write(position.y);
        writer.Write(position.z);
        writer.Write(attack.name);
        writer.Write(attack.tag);
        writer.Write(attack.gameObject.layer);
        WriteRanges(writer, target);
        writer.Flush();

        return new CoopHitUpdate {
            Kind = CoopHitKind.ObjectTouch,
            Scene = scene,
            Path = path,
            Responder = callback == null ? type.FullName : $"{type.FullName}.{callback}",
            Index = (byte) index,
            Hit = stream.ToArray()
        };
    }

    /// <summary>
    /// Replays a touch of the partner's attack on the local copy of the object of the room that it touched, through
    /// the same component that told the object of it in their game.
    /// </summary>
    /// <param name="update">The touch.</param>
    /// <param name="waited">For a replay that waited for its thing to wait for hits again, how long it waited, in
    /// seconds; null for one that has just come (see <see cref="HoldReplay"/>).</param>
    private void ReplayTouch(CoopHitUpdate update, float? waited = null) {
        var typeName = update.Responder;
        string? callback = null;
        var proxyName = typeof(PlayMakerUnity2DProxy).FullName + ".";
        if (typeName.StartsWith(proxyName, StringComparison.Ordinal)) {
            callback = typeName.Substring(proxyName.Length);
            typeName = typeof(PlayMakerUnity2DProxy).FullName;
        }

        var type = Array.Find(TouchReceiverTypes, touchType => touchType.FullName == typeName);
        if (type == null) {
            NotReplayed(update, "touch", "that kind of receiver is unknown here");
            return;
        }

        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "touch", "the object is not here");
            return;
        }

        if (!target.activeInHierarchy) {
            NotReplayed(update, "touch", "the object is switched off here");
            return;
        }

        var receivers = target.GetComponents(type);
        if (update.Index >= receivers.Length) {
            NotReplayed(update, "touch", $"the object has only {receivers.Length} receivers of that kind here");
            return;
        }

        var receiver = receivers[update.Index];
        if (!IsRoomObject(receiver)) {
            NotReplayed(update, "touch", "the object is not a part of the room here");
            return;
        }

        // An attack coming into the thing strikes it; one staying in it or going out of it does not
        var strikes = receiver is PlayMakerTriggerEnter2D ||
                      receiver is PlayMakerUnity2DProxy && callback != ProxyStay && callback != ProxyExit;
        if (waited == null && strikes && HoldReplay(update, target)) {
            return;
        }

        if (!TryReadTouch(update.Hit, out var touch)) {
            Logger.Warn($"Could not read a touch of the partner on {update.Path}");
            return;
        }

        var attack = GetTouchSource(touch);
        PutThrownWhereItWas(target, update);

        var flew = FliesOn(receiver);
        bool answered;
        _isReplaying = true;
        ReplayedStriker = update.PlayerId;
        ReplayedStrikeNumber = update.Strike;
        try {
            SetReplayedRanges(target, touch.Ranges);
            answered = AnswersAttack(() => _gamePatcher.RunAsRemoteHit(
                () => SharedDice.Throw(touch.Dice, () => TellOfTouch(receiver, attack, callback))
            ), touch.HitName) || flew && !FliesOn(receiver);
        } catch (Exception e) {
            Logger.Warn($"Could not replay a touch of the partner on {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, $"got a touch through {update.Responder}, whose replay failed");
            return;
        } finally {
            _isReplaying = false;
            ReplayedRanges.Clear();
        }

        NoteReplayed(update, "touch", answered, DescribeMoves(receiver), waited);
        ReplayedStrike?.Invoke(target, update.PlayerId, update.Strike);
    }

    /// <summary>
    /// Notes a hit or touch of the partner that was replayed, and whether the object answered it here. The partner's
    /// game sends only what was answered there, so one that is not answered here means that the object here is not
    /// where it is there, or that a check of it came out another way. Both players cutting the same grass does it all
    /// the time; <see cref="CoopStateCheck"/> shows it with a difference that lasts.
    /// </summary>
    /// <param name="update">The hit or touch.</param>
    /// <param name="what">What kind of thing it is, as a word.</param>
    /// <param name="answered">Whether the object answered it here.</param>
    /// <param name="moves">What it did to the state machines here (see <see cref="DescribeMoves"/>), or null.</param>
    /// <param name="waited">For a replay that waited for its thing to wait for hits again, how long it waited, in
    /// seconds (see <see cref="HoldReplay"/>), or null.</param>
    private static void NoteReplayed(
        CoopHitUpdate update,
        string what,
        bool answered,
        string? moves = null,
        float? waited = null
    ) {
        var did = string.IsNullOrEmpty(moves) ? "" : $" ({moves})";
        var uncounted = update.Uncounted ? ", which its breakable did not count there, nor here" : "";
        var late = waited is { } time
            ? $" after waiting {time.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} s for " +
              "the object to take hits again"
            : "";
        NoteTraffic(
            update.Scene,
            update.Path,
            answered
                ? $"got a {what} through {update.Responder}{uncounted}, replayed{late}{did}"
                : $"got a {what} through {update.Responder}{uncounted}, replayed{late}, but the object did not " +
                  $"answer it here{did}"
        );
    }

    /// <summary>
    /// Notes a hit or touch of the partner that could not be replayed.
    /// </summary>
    private static void NotReplayed(CoopHitUpdate update, string what, string reason) {
        NoteTraffic(update.Scene, update.Path, $"got a {what} through {update.Responder}, not replayed: {reason}");
    }

    /// <summary>
    /// Notes a hit or touch on an object of the room that went between the games, and writes it into the log: every
    /// strike on a thing of the room, what it struck and what it did there, in the game that struck and in the game
    /// that replayed it. These were written before only once the two games had come out apart for long enough, and a
    /// door that one game counted one strike fewer on, while the saves of both already had it broken, left nothing in
    /// the log of either (USER 10-30, "日志还是回到每刀劈在什么上面都记比较好").
    /// </summary>
    private static void NoteTraffic(string scene, string path, string text) {
        if (Traffic.Count >= TrafficCapacity) {
            Traffic.Dequeue();
        }

        Traffic.Enqueue((Time.unscaledTime, scene, path, text));
        Logger.Info($"[Strikes] {scene} '{path}': {text}");
    }

    /// <summary>
    /// The hits and touches that went between the games since the given time for an object, one of its parents or one
    /// of its children, as text with how long ago each was, oldest first.
    /// </summary>
    /// <param name="scene">The scene of the object.</param>
    /// <param name="path">The path of the object in its scene.</param>
    /// <param name="since">The unscaled time to go back to.</param>
    internal static List<string> GetTraffic(string scene, string path, float since) {
        var lines = new List<string>();
        var now = Time.unscaledTime;
        foreach (var (time, trafficScene, trafficPath, text) in Traffic) {
            if (time < since || trafficScene != scene || !IsSameOrRelated(path, trafficPath)) {
                continue;
            }

            var ago = (now - time).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            lines.Add(trafficPath == path ? $"{ago} s ago: {text}" : $"{ago} s ago: {text} (on {trafficPath})");
        }

        return lines;
    }

    /// <summary>
    /// Whether two paths are of the same object, or one is of a parent of the other.
    /// </summary>
    private static bool IsSameOrRelated(string path, string other) {
        return path == other || other.StartsWith(path + "/", StringComparison.Ordinal) ||
               path.StartsWith(other + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Tells a component that hears of touches of an attack touching its object, as Unity does.
    /// </summary>
    /// <param name="receiver">The component.</param>
    /// <param name="attack">What touches its object.</param>
    /// <param name="callback">For a receiver that hears more than one kind of touch, which it was.</param>
    private static void TellOfTouch(Component receiver, Collider2D attack, string? callback) {
        switch (receiver) {
            case PlayMakerUnity2DProxy proxy when callback == ProxyStay:
                proxy.OnTriggerStay2D(attack);
                break;
            case PlayMakerUnity2DProxy proxy when callback == ProxyExit:
                proxy.OnTriggerExit2D(attack);
                break;
            case PlayMakerUnity2DProxy proxy:
                proxy.OnTriggerEnter2D(attack);
                break;
            case PlayMakerTriggerEnter2D enter:
                enter.OnTriggerEnter2D(attack);
                break;
            case PlayMakerTriggerStay2D stay:
                stay.OnTriggerStay2D(attack);
                break;
            case PlayMakerTriggerExit2D exit:
                exit.OnTriggerExit2D(attack);
                break;
            case CustomPlayMakerTriggerStay2D customStay:
                customStay.OnTriggerStay2D(attack);
                break;
            case EnemyBullet bullet:
                bullet.OnTriggerEnter2D(attack);
                break;
            case FireballProjectile rock:
                rock.OnTriggerEnter2D(attack);
                break;
        }
    }

    /// <summary>
    /// Gets the object that replayed touches come from and gives it the name, place and kind of the partner's attack,
    /// which is what the actions that listen for a touch look at.
    /// </summary>
    private Collider2D GetTouchSource(TouchSourceState state) {
        if (_touchSource == null) {
            // Switched off, since it only stands for the partner's attack and must not touch anything itself
            _touchSource = CreateHitSource("Coop Touch Source").AddComponent<BoxCollider2D>();
            _touchSource.isTrigger = true;
            _touchSource.enabled = false;
        }

        var source = _touchSource.gameObject;
        source.name = state.Name;
        source.transform.position = state.Position;
        source.layer = state.Layer is >= 0 and < 32 ? state.Layer : (int) PhysLayers.HERO_ATTACK;

        try {
            source.tag = state.Tag;
        } catch (UnityException) {
            source.tag = "Untagged";
        }

        return _touchSource;
    }

    /// <summary>
    /// Reads a touch that <see cref="CreateTouchUpdate"/> wrote.
    /// </summary>
    /// <returns>Whether the touch could be read.</returns>
    private static bool TryReadTouch(byte[] data, out TouchSourceState touch) {
        touch = default;

        try {
            using var reader = new BinaryReader(new MemoryStream(data));
            touch.Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            touch.Name = reader.ReadString();
            touch.Tag = reader.ReadString();
            touch.Layer = reader.ReadInt32();
            touch.Ranges = ReadRanges(reader);

            // What the touch rolled in the game of the player who struck, after the touch, and the name that what it
            // set going rolls under from then on
            touch.Dice = SharedDice.Read(reader);
            touch.HitName = ReadHitName(reader);
            return true;
        } catch (IOException) {
            return false;
        }
    }

    /// <summary>
    /// Gets the object that replayed hits come from and gives it the state of the object that the hit came from.
    /// </summary>
    private GameObject GetHitSource(HitSourceState state) {
        GameObject source;
        if (state.HasBody) {
            if (_movingHitSource == null) {
                var moving = CreateHitSource("Coop Moving Hit Source");
                _movingHitSource = moving.AddComponent<Rigidbody2D>();
                _movingHitSource.bodyType = RigidbodyType2D.Kinematic;
            }

            source = _movingHitSource.gameObject;
            _movingHitSource.linearVelocity = state.Velocity;
        } else {
            if (_hitSource == null) {
                _hitSource = CreateHitSource("Coop Hit Source");
            }

            source = _hitSource;
        }

        source.transform.position = state.Position;
        source.layer = state.Layer is >= 0 and < 32 ? state.Layer : (int) PhysLayers.HERO_ATTACK;

        try {
            source.tag = state.Tag;
        } catch (UnityException) {
            source.tag = "Untagged";
        }

        return source;
    }

    /// <summary>
    /// Creates an object that replayed hits come from, marked as a remote attack.
    /// </summary>
    private static GameObject CreateHitSource(string name) {
        var source = new GameObject(name);
        source.AddComponent<RemoteAttackComponent>();
        Object.DontDestroyOnLoad(source);
        return source;
    }

    /// <summary>
    /// The name of the cocoon that a death leaves behind, taken once from the prefab that the game spawns it from,
    /// or null while it has not been found yet.
    /// </summary>
    private static string? _heroCocoonName;

    /// <summary>
    /// Whether the object that was hit is a cocoon left behind by a death. The name comes from the prefab the game
    /// spawns rather than a name written out here, so it holds in every language the game runs in.
    /// </summary>
    /// <param name="responder">The object that is hit.</param>
    /// <returns>true if the object is a cocoon left behind by a death; otherwise false.</returns>
    private static bool IsHeroCocoon(IHitResponder responder) {
        if (responder is not Component component) {
            return false;
        }

        if (_heroCocoonName == null) {
            var gameManager = global::GameManager.instance;
            var sceneManager = gameManager == null ? null : gameManager.GetSceneManager();
            var prefab = sceneManager == null
                ? null
                : sceneManager.GetComponent<CustomSceneManager>()?.heroCorpsePrefab;
            if (prefab == null) {
                return false;
            }

            _heroCocoonName = prefab.name;
        }

        return component.gameObject.name.StartsWith(_heroCocoonName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether an object is a part of the room itself, which both games have in the same place: in a scene rather than
    /// kept across scenes, placed there rather than spawned, and neither a creature nor a part of one, since enemy
    /// sync takes care of creatures. A creature that every game runs by itself is one, with its parts, and takes hits
    /// as the room's objects do (see OwnCreatures); so is a part of one with health of its own, like the chomper under
    /// the lily pad of the clover woods, which took the blows of each player in their own game alone (to 12-01). The
    /// kinds that were replayed before the others count when spawned too (see
    /// <see cref="ReplayedWhenSpawnedTypes"/>), and so does a thing that a creature threw, which both games know by
    /// its name (see <see cref="ThrownThings"/>).
    /// </summary>
    internal static bool IsRoomObject(Component component) {
        // A thing that a creature threw, which every game knows by its name rather than by a place in the room, and so
        // a creature that a creature that every game runs by itself made, its summon (see OwnCreatures.TakeSummon)
        var isThrown = ThrownThings.Count > 0 && ThrownThings.IsThrown(component.gameObject) ||
                       OwnCreatures.IsOfSummon(component.gameObject);
        var scene = component.gameObject.scene;
        if (!isThrown && (!scene.IsValid() || scene.name == "DontDestroyOnLoad") ||
            component.GetComponentInParent<HealthManager>(true) is { } creature &&
            OwnCreatures.OwningHealth(creature) == null) {
            return false;
        }

        var countsWhenSpawned = isThrown || IsOfType(
            component.GetType(), ReplayedWhenSpawnedTypes, IsReplayedWhenSpawnedByType
        );
        for (var current = component.transform; current != null; current = current.parent) {
            if (!countsWhenSpawned && current.name.Contains("(Clone)") ||
                EntityProcessor.IsRegistered(current.gameObject)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether objects of the given type are there for the player who hits them (see <see cref="PersonalTypes"/>).
    /// </summary>
    internal static bool IsPersonal(Type type) {
        return IsOfType(type, PersonalTypes, IsPersonalByType);
    }

    /// <summary>
    /// Whether a type is one of the given types or derives from one, remembered per type.
    /// </summary>
    private static bool IsOfType(Type type, Type[] types, Dictionary<Type, bool> known) {
        if (!known.TryGetValue(type, out var isOfType)) {
            isOfType = Array.Exists(types, candidate => candidate.IsAssignableFrom(type));
            known[type] = isOfType;
        }

        return isOfType;
    }

    /// <summary>
    /// Writes what the ranges of an object have inside them, in the order <see cref="GetRanges"/> finds them: how many
    /// of what each counts, and for an alert range whether it says that a player is near. An object that takes a hit
    /// only while the player is near goes by these. A range of a creature under the object is left out: asking it
    /// whether a player is near picks whom the creature goes after, and the creature is kept in step by its own sync.
    /// </summary>
    private static void WriteRanges(BinaryWriter writer, GameObject? target) {
        var ranges = target != null ? GetRanges(target) : [];
        var count = Mathf.Min(ranges.Count, byte.MaxValue);
        writer.Write((byte) count);
        for (var i = 0; i < count; i++) {
            var isCreatures = IsCreatureRange(ranges[i]);
            writer.Write((byte) (isCreatures ? 0 : Mathf.Min(ranges[i].InsideCount, byte.MaxValue)));
            writer.Write(!isCreatures && ranges[i] is AlertRange alertRange && alertRange.IsHeroInRange());
        }
    }

    /// <summary>
    /// Reads what <see cref="WriteRanges"/> wrote.
    /// </summary>
    private static RangeState[] ReadRanges(BinaryReader reader) {
        var ranges = new RangeState[reader.ReadByte()];
        for (var i = 0; i < ranges.Length; i++) {
            ranges[i].Inside = reader.ReadByte();
            ranges[i].InRange = reader.ReadBoolean();
        }

        return ranges;
    }

    /// <summary>
    /// Gives the ranges of an object whose hit or touch is replayed what they had inside them in the partner's game,
    /// until the replay is over. What the object checks later, after waiting a moment, goes by this game.
    /// </summary>
    private static void SetReplayedRanges(GameObject target, RangeState[] states) {
        var ranges = GetRanges(target);
        for (var i = 0; i < ranges.Count && i < states.Length; i++) {
            if (!IsCreatureRange(ranges[i])) {
                ReplayedRanges[ranges[i]] = states[i];
            }
        }
    }

    /// <summary>
    /// The ranges an object goes by, in an order both games find alike: those under it, then those its state machines
    /// keep hold of elsewhere in the room. The big flower of a wish counts a hit only while the player stands in a
    /// range beside it, under its parent rather than under the flower, and the partner's three hits all counted for
    /// nothing in a game where that range went by its own player, who stood somewhere else.
    /// </summary>
    private static List<TrackTriggerObjects> GetRanges(GameObject target) {
        var ranges = new List<TrackTriggerObjects>(target.GetComponentsInChildren<TrackTriggerObjects>(true));
        foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
            foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
                if (variable.Value != null && variable.Value.TryGetComponent<TrackTriggerObjects>(out var range) &&
                    !ranges.Contains(range)) {
                    ranges.Add(range);
                }
            }
        }

        return ranges;
    }

    /// <summary>
    /// Whether a range belongs to a creature: whether something with health is above it.
    /// </summary>
    private static bool IsCreatureRange(TrackTriggerObjects range) {
        return range.GetComponentInParent<HealthManager>(true) != null;
    }

    /// <summary>
    /// Gets the body that the game takes the direction of a hit from when the hit goes the way its source moves: the
    /// body of the source or else of its parent.
    /// </summary>
    private static Rigidbody2D? GetSourceBody(GameObject? source) {
        if (source == null) {
            return null;
        }

        var body = source.GetComponent<Rigidbody2D>();
        if (body == null && source.transform.parent != null) {
            body = source.transform.parent.GetComponent<Rigidbody2D>();
        }

        return body;
    }

    /// <summary>
    /// Writes a hit to bytes, with the state of the object that it came from, with the ranges of the object of the room
    /// that it struck, and, for a creature that every game runs by itself, where this game's player is from it. A hit
    /// that spreads out from its source goes on such a creature as a hit the way that it goes here, which the game
    /// works out from where the two are (HitInstance.GetActualDirection): a creature a little off from here, with the
    /// source almost in it, was knocked the other way there, further off.
    /// </summary>
    /// <param name="hit">The hit.</param>
    /// <param name="enemyPosition">For a hit that goes the way from its source to the enemy, where the enemy stood.
    /// </param>
    /// <param name="struck">For a hit on an object of the room, what it struck.</param>
    private static byte[] WriteHit(HitInstance hit, Vector3? enemyPosition = null, Component? struck = null) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        var creature = struck != null ? OwnCreatures.Owning(struck.gameObject) : null;
        if (hit.CircleDirection && creature != null && struck is HealthManager) {
            hit.Direction = hit.GetActualDirection(struck.transform, HitInstance.TargetType.Regular);
            hit.CorpseDirection = hit.Direction;
            hit.CircleDirection = false;
            hit.MoveDirection = false;
        }

        var source = hit.Source;
        var position = source != null ? source.transform.position : Vector3.zero;
        writer.Write(position.x);
        writer.Write(position.y);
        writer.Write(position.z);
        writer.Write(source != null ? source.tag : "Untagged");
        writer.Write(source != null ? source.layer : (int) PhysLayers.HERO_ATTACK);

        var body = hit.MoveDirection ? GetSourceBody(source) : null;
        writer.Write(body != null);
        writer.Write(body != null ? body.linearVelocity.x : 0f);
        writer.Write(body != null ? body.linearVelocity.y : 0f);

        writer.Write(hit.IsFirstHit);
        writer.Write((int) hit.AttackType);
        writer.Write((int) hit.NailElement);
        writer.Write(hit.IsUsingNeedleDamageMult);
        writer.Write(hit.RepresentingTool != null ? hit.RepresentingTool.name : "");
        writer.Write(hit.PoisonDamageTicks);
        writer.Write(hit.ZapDamageTicks);
        writer.Write(hit.DamageScalingLevel);
        writer.Write((int) hit.ToolDamageFlags);
        writer.Write(hit.CircleDirection);
        writer.Write(hit.DamageDealt);
        writer.Write(hit.StunDamage);
        writer.Write(hit.CanWeakHit);
        writer.Write(hit.Direction);
        writer.Write(hit.UseCorpseDirection);
        writer.Write(hit.CorpseDirection);
        writer.Write(hit.CanTriggerBouncePod);
        writer.Write(hit.UseBouncePodDirection);
        writer.Write(hit.BouncePodDirection);
        writer.Write(hit.ExtraUpDirection.HasValue);
        writer.Write(hit.ExtraUpDirection ?? 0f);
        writer.Write(hit.IgnoreInvulnerable);
        writer.Write(hit.MagnitudeMultiplier);
        writer.Write(hit.UseCorpseMagnitudeMult);
        writer.Write(hit.CorpseMagnitudeMultiplier);
        writer.Write(hit.UseCurrencyMagnitudeMult);
        writer.Write(hit.CurrencyMagnitudeMult);
        writer.Write(hit.MoveAngle);
        writer.Write(hit.MoveDirection);
        writer.Write(hit.Multiplier);
        writer.Write((int) hit.SpecialType);
        writer.Write((int) hit.HitEffectsType);
        writer.Write(hit.NonLethal);
        writer.Write(hit.RageHit);
        writer.Write(hit.CriticalHit);
        writer.Write(hit.HunterCombo);
        writer.Write(hit.IsManualTrigger);
        writer.Write(hit.ForceNotWeakHit);
        writer.Write(hit.IsHeroDamage);
        writer.Write(hit.IsNailTag);
        writer.Write(hit.IgnoreNailPosition);
        writer.Write(hit.IsHarpoon);
        writer.Write(enemyPosition.HasValue);
        writer.Write(enemyPosition?.x ?? 0f);
        writer.Write(enemyPosition?.y ?? 0f);
        writer.Write(enemyPosition?.z ?? 0f);

        var hero = creature != null ? HeroController.SilentInstance : null;
        writer.Write(hero != null);
        if (hero != null) {
            var beside = hero.transform.position - creature!.transform.position;
            writer.Write(beside.x);
            writer.Write(beside.y);
        }

        WriteRanges(writer, struck != null ? struck.gameObject : null);

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Puts the source of a hit that spreads out from it where it was from the enemy in the partner's game, rather than
    /// where it was in the world. Such a hit goes the way from its source to the enemy, and the enemy never stands in
    /// quite the same spot in both games: a burst that pulls enemies onto itself has the source almost inside the
    /// enemy, where the smallest difference turns the spray of the wound around - up out of the head here while it
    /// went sideways over there.
    /// </summary>
    /// <param name="source">The state of the source that was read, whose position is moved.</param>
    /// <param name="enemy">The enemy here.</param>
    private static void PlaceAroundEnemy(ref HitSourceState source, Transform enemy) {
        if (source.EnemyPosition is { } enemyThere) {
            source.Position = enemy.position + (source.Position - enemyThere);
        }
    }

    /// <summary>
    /// Reads a hit that <see cref="WriteHit"/> wrote. The hit has no source object yet and generates no silk.
    /// </summary>
    /// <returns>Whether the hit could be read.</returns>
    private static bool TryReadHit(byte[] data, out HitInstance hit, out HitSourceState source) {
        hit = default;
        source = default;

        try {
            using var reader = new BinaryReader(new MemoryStream(data));

            source.Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            source.Tag = reader.ReadString();
            source.Layer = reader.ReadInt32();
            source.HasBody = reader.ReadBoolean();
            source.Velocity = new Vector2(reader.ReadSingle(), reader.ReadSingle());

            hit.IsFirstHit = reader.ReadBoolean();
            hit.AttackType = (AttackTypes) reader.ReadInt32();
            hit.NailElement = (NailElements) reader.ReadInt32();
            hit.IsUsingNeedleDamageMult = reader.ReadBoolean();
            var toolName = reader.ReadString();
            hit.RepresentingTool = toolName.Length > 0 ? ToolItemManager.GetToolByName(toolName) : null;
            hit.PoisonDamageTicks = reader.ReadInt32();
            hit.ZapDamageTicks = reader.ReadInt32();
            hit.DamageScalingLevel = reader.ReadInt32();
            hit.ToolDamageFlags = (ToolDamageFlags) reader.ReadInt32();
            hit.CircleDirection = reader.ReadBoolean();
            hit.DamageDealt = reader.ReadInt32();
            hit.StunDamage = reader.ReadSingle();
            hit.CanWeakHit = reader.ReadBoolean();
            hit.Direction = reader.ReadSingle();
            hit.UseCorpseDirection = reader.ReadBoolean();
            hit.CorpseDirection = reader.ReadSingle();
            hit.CanTriggerBouncePod = reader.ReadBoolean();
            hit.UseBouncePodDirection = reader.ReadBoolean();
            hit.BouncePodDirection = reader.ReadSingle();
            var hasExtraUpDirection = reader.ReadBoolean();
            var extraUpDirection = reader.ReadSingle();
            hit.ExtraUpDirection = hasExtraUpDirection ? extraUpDirection : null;
            hit.IgnoreInvulnerable = reader.ReadBoolean();
            hit.MagnitudeMultiplier = reader.ReadSingle();
            hit.UseCorpseMagnitudeMult = reader.ReadBoolean();
            hit.CorpseMagnitudeMultiplier = reader.ReadSingle();
            hit.UseCurrencyMagnitudeMult = reader.ReadBoolean();
            hit.CurrencyMagnitudeMult = reader.ReadSingle();
            hit.MoveAngle = reader.ReadSingle();
            // Without a body, the game would look for one on the parent of the source, which has no parent
            hit.MoveDirection = reader.ReadBoolean() && source.HasBody;
            hit.Multiplier = reader.ReadSingle();
            hit.SpecialType = (SpecialTypes) reader.ReadInt32();
            hit.HitEffectsType = (EnemyHitEffectsProfile.EffectsTypes) reader.ReadInt32();
            hit.NonLethal = reader.ReadBoolean();
            hit.RageHit = reader.ReadBoolean();
            hit.CriticalHit = reader.ReadBoolean();
            hit.HunterCombo = reader.ReadBoolean();
            hit.IsManualTrigger = reader.ReadBoolean();
            hit.ForceNotWeakHit = reader.ReadBoolean();
            hit.IsHeroDamage = reader.ReadBoolean();
            hit.IsNailTag = reader.ReadBoolean();
            hit.IgnoreNailPosition = reader.ReadBoolean();
            hit.IsHarpoon = reader.ReadBoolean();
            var hasEnemyPosition = reader.ReadBoolean();
            var enemyPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            source.EnemyPosition = hasEnemyPosition ? enemyPosition : null;
            source.Beside = reader.ReadBoolean() ? new Vector2(reader.ReadSingle(), reader.ReadSingle()) : null;
            source.Ranges = ReadRanges(reader);

            // What a hit on an object of the room rolled in the game of the player who struck, after the hit, and the
            // name that what it set going rolls under from then on
            source.Dice = SharedDice.Read(reader);
            source.HitName = ReadHitName(reader);

            hit.SilkGeneration = HitSilkGeneration.None;
            return true;
        } catch (IOException) {
            return false;
        }
    }

    /// <summary>
    /// Whose hit is being processed.
    /// </summary>
    private enum HitContext {
        /// <summary>
        /// No hit, or a hit that isn't from a player, like from a hazard.
        /// </summary>
        None,

        /// <summary>
        /// A hit of an attack of the local player.
        /// </summary>
        Local,

        /// <summary>
        /// A hit of the local copy of an attack of a remote player.
        /// </summary>
        Remote
    }

    /// <summary>
    /// The state of the object that a hit came from, which the object that replayed hits come from takes on.
    /// </summary>
    private struct HitSourceState {
        /// <summary>
        /// The position of the object.
        /// </summary>
        public Vector3 Position;

        /// <summary>
        /// The tag of the object.
        /// </summary>
        public string Tag;

        /// <summary>
        /// The layer of the object.
        /// </summary>
        public int Layer;

        /// <summary>
        /// Whether the direction of the hit came from a moving body.
        /// </summary>
        public bool HasBody;

        /// <summary>
        /// The velocity of that body.
        /// </summary>
        public Vector2 Velocity;

        /// <summary>
        /// For a hit that goes the way from its source to the enemy, where the enemy stood in the game of the player
        /// who struck, or null.
        /// </summary>
        public Vector3? EnemyPosition;

        /// <summary>
        /// For a hit on a creature that every game runs by itself, where the player who struck was from it in their
        /// game, else null.
        /// </summary>
        public Vector2? Beside;

        /// <summary>
        /// For a hit on an object of the room, what its ranges had inside them in the game of the player who struck.
        /// </summary>
        public RangeState[] Ranges;

        /// <summary>
        /// For a hit on an object of the room, the dice that the hit rolled in the game of the player who struck, or
        /// null.
        /// </summary>
        public int[]? Dice;

        /// <summary>
        /// For a hit on an object of the room, the name that what it set going rolls under from then on, or null.
        /// </summary>
        public string? HitName;
    }

    /// <summary>
    /// What a range of an object had inside it in the game of the player who struck.
    /// </summary>
    private struct RangeState {
        /// <summary>
        /// How many of what it counts were inside it.
        /// </summary>
        public byte Inside;

        /// <summary>
        /// For an alert range, whether it said that a player was near.
        /// </summary>
        public bool InRange;
    }

    /// <summary>
    /// The state of the attack that a touch came from, which the object that replayed touches come from takes on.
    /// </summary>
    private struct TouchSourceState {
        /// <summary>
        /// The position of the attack.
        /// </summary>
        public Vector3 Position;

        /// <summary>
        /// The name of the attack, which some actions look at.
        /// </summary>
        public string Name;

        /// <summary>
        /// The tag of the attack.
        /// </summary>
        public string Tag;

        /// <summary>
        /// The layer of the attack.
        /// </summary>
        public int Layer;

        /// <summary>
        /// What the ranges of the object that was touched had inside them in the game of the player who struck.
        /// </summary>
        public RangeState[] Ranges;

        /// <summary>
        /// The dice that the touch rolled in the game of the player who struck, or null.
        /// </summary>
        public int[]? Dice;

        /// <summary>
        /// The name that what the touch set going rolls under from then on, or null.
        /// </summary>
        public string? HitName;
    }
}
