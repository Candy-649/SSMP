using System;
using System.Collections;
using System.Collections.Generic;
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
using InputControlState = InControl.InputControlState;
using OneAxisInputControl = InControl.OneAxisInputControl;
using PlayerAction = InControl.PlayerAction;
using Trigger2dEventLayerIfBool = HutongGames.PlayMaker.Actions.Trigger2dEventLayerIfBool;
using Trigger2dEventLayerNoTriggers = HutongGames.PlayMaker.Actions.Trigger2dEventLayerNoTriggers;
using Trigger2dEventToParent = HutongGames.PlayMaker.Actions.Trigger2dEventToParent;

/// <summary>
/// Replays hits between the players of a two-player save. When the local player hits an object of the room, such as a
/// wall that breaks, a lever or a rock that explodes, the game of the partner replays the hit on its own of that
/// object, so that both worlds change in the same way. Many objects notice an attack by its touch rather than by its
/// hit, and a touch that such an object answered is replayed the same way. The copies of the partner's attacks in the
/// local game only show the attacks and leave those objects alone, so that nothing is hit twice and nothing is missed.
/// A replayed hit gives the local player nothing: no knockback, no bounce, no silk and no hit pause. What the object
/// drops is dropped in both games, so each player gets their own.
/// A creature that every game runs by itself takes the hits of the partner the same way (see OwnCreatures).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Binding flags for the instance methods that are hooked.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// The state of the hero's silk skills in which the hero's parry clashes with an attack, and the game stands still.
    /// </summary>
    private const string ParryClashState = "Parry Clash";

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
    /// The entity manager, which knows whether this game runs the room.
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
    /// What a blow is dealt to here now: one of this game's player through an attack (see <see cref="OnDamagerHit"/>),
    /// or one of another player replayed (see <see cref="ReplayHit"/>). Null between blows.
    /// </summary>
    private static GameObject? _struck;

    /// <summary>
    /// The attack of a creature that the game works out a clash of the needle of this game's player with now
    /// (DamageHero.TryClashTinkCollider), or null.
    /// </summary>
    private static GameObject? _clashWith;

    /// <summary>
    /// What hurts this game's player as the game works out now whether they parry it (HeroController.CheckParry,
    /// HeroController.TakeDamage), or null.
    /// </summary>
    private static GameObject? _parried;

    /// <summary>
    /// The creature that a blow of the bind of this game's player with the Witch crest struck last
    /// (WitchBindEffects.OnDamagedEnemyHealthManager), whose moment that it stands the game still for comes right
    /// after.
    /// </summary>
    private static GameObject? _bound;

    /// <summary>
    /// The creature that the moment that the game stands still for now stops instead of the game (see
    /// <see cref="StoppedBy"/>, <see cref="FreezeAsTold"/>), or null.
    /// </summary>
    private static GameObject? _stopping;

    /// <summary>
    /// Whether this game's player stops with the creature for the moment now (see <see cref="StoppedBy"/>,
    /// <see cref="HoldLocalPlayer"/>).
    /// </summary>
    private static bool _stoppingHero;

    /// <summary>
    /// The figure of the player of another game who stops with the creature there for the moment now, which stands as
    /// long here (see <see cref="StoppedBy"/>, <see cref="FigureStandStill"/>), or null.
    /// </summary>
    private static GameObject? _stoppingFigure;

    /// <summary>
    /// Until when each creature that stands still alone for a moment does (see <see cref="StandStill"/>), in real time.
    /// </summary>
    private static readonly Dictionary<GameObject, float> StillUntil = new();

    /// <summary>
    /// Until when the clips of each figure of a player of another game who stands still with a creature for a moment
    /// stand (see <see cref="FigureStandStill"/>), in real time.
    /// </summary>
    private static readonly Dictionary<GameObject, float> FigureStillUntil = new();

    /// <summary>
    /// Until when this game's player stands still with a creature for a moment (see <see cref="HoldLocalPlayer"/>), in
    /// real time. In a game of one the player stands still at a clash with everything else. While others play the save
    /// the creature alone did, and the player struck on at once, at the same attack, which was still out as the
    /// creature stood still: each strike clashed and stopped it anew, 12 times within 2.5 s in the middle of one charge
    /// (the user's log of 12-12, 20:25:19.368; USER "这些怪的格挡会卡住"). A clash with a creature that stood still less
    /// than a second ago then stopped nothing, which kept the moment from many a clash of a game of one (USER 12-16
    /// "不能改成1秒不能拼啊，很多拼刀远小于一秒的").
    /// </summary>
    private static float _playerStillUntil;

    /// <summary>
    /// Whether this game's player stands still for a moment, from the moment until they are let go of (see
    /// <see cref="EndPlayerStill"/>), the rest of its frame included, in which they do not stand yet (see
    /// <see cref="HoldPlayerAtFrameEnd"/>).
    /// </summary>
    private static bool _playerHolding;

    /// <summary>
    /// When this game's player began to stand still, in the game's time (Time.timeAsDouble).
    /// </summary>
    private static double _playerHeldFrom;

    /// <summary>
    /// What holds the state machines, clips, bodies and tweens of this game's player still, from the end of the frame
    /// of the moment on (see <see cref="Still"/>), or null.
    /// </summary>
    private static Still? _playerStill;

    /// <summary>
    /// The buttons of the hero's play pressed while this game's player stood still, which the game sees pressed once
    /// they are let go of (see <see cref="GiveHeldPresses"/>).
    /// </summary>
    private static readonly List<PlayerAction> PressedWhileStill = [];

    /// <summary>
    /// The buttons of the hero's play let go of while this game's player stood still, which the game sees let go of
    /// once they are (see <see cref="GiveHeldPresses"/>).
    /// </summary>
    private static readonly List<PlayerAction> ReleasedWhileStill = [];

    /// <summary>
    /// Whether this game's player stands still with a creature for a moment now (see <see cref="HoldLocalPlayer"/>),
    /// from the end of the frame of the moment until it is over: the game's own code of the hero and of its clips
    /// takes no step meanwhile (see <see cref="SkipWhilePlayerStands"/>), and their clocks stand.
    /// </summary>
    private static bool PlayerStands => _playerStill != null && Time.unscaledTime < _playerStillUntil;

    /// <summary>
    /// Whether the moment that the game stands still for now goes half as long as the game has it (see
    /// <see cref="HurtMoment"/>).
    /// </summary>
    private static bool _halfMoment;

    /// <summary>
    /// Whether a hit or touch of another member's player is being played here as it came, or a blow by no player that
    /// the scene host's game took (see <see cref="IsReplayingBlowByNoPlayer"/>, CoopSave.OnOwnCreatureStep).
    /// </summary>
    public static bool IsReplayingPartnersStrike => _isReplaying;

    /// <summary>
    /// Whether the hit being played here as it came is a blow by no player that the scene host's game took, for every
    /// game (see <see cref="TakeByNoPlayer"/>): no player struck, and its number is of that game's blows.
    /// </summary>
    public static bool IsReplayingBlowByNoPlayer => _isReplaying && _replayByNoPlayer;

    /// <summary>
    /// Whether the hit being replayed is a blow by no player (see <see cref="IsReplayingBlowByNoPlayer"/>).
    /// </summary>
    private static bool _replayByNoPlayer;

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
    /// still for, which is the feel of the blow, played by the game of the player who struck, unless every game stands
    /// still for it (see <see cref="IsEveryonesMoment"/>), or it stops the creature in every game, as the answer
    /// of a creature to a blow that it blocked does (see <see cref="StoppedBy"/>).
    /// </summary>
    public static bool TakesAnothersBlow { get; set; }

    /// <summary>
    /// What this game does once it is through with replaying a blow or touch of another player on an object of the
    /// room, whatever it set off here, with the object, that player and the number of the strike in their game (see
    /// CoopSave.TookOthersBlow); for one that the scene host's game passed on, the player who struck it (see
    /// PassOnBlow).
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
    /// The state machine of another object that counts the hits on an object, by that object (see
    /// <see cref="NoteCounter"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, PlayMakerFSM> CountersElsewhere = new();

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
    /// How deep the blows by no player that the scene host's game takes for every game go (see
    /// <see cref="IsMakingBlowByNoPlayer"/>).
    /// </summary>
    private static int _blowByNoPlayerDepth;

    /// <summary>
    /// Whether a blow by no player on a creature that every game runs by itself is being made here, in the scene host's
    /// game, which alone takes such blows, for every game (see <see cref="TakeByNoPlayer"/>). It has a number as a
    /// strike of the local player has, which goes with it and with the steps that it sets off to the others, but
    /// nothing in it goes by the player who struck, as there is none.
    /// </summary>
    public static bool IsMakingBlowByNoPlayer => _blowByNoPlayerDepth > 0;

    /// <summary>
    /// The number of the strike of the local player that is being made, while <see cref="IsMakingLocalStrike"/>, or of
    /// the blow by no player, while <see cref="IsMakingBlowByNoPlayer"/>: each has its own, which goes with what it
    /// sends the others (see <see cref="CoopHitUpdate.Strike"/>). One made within another has its own too, and the
    /// other's is the number again once it is through.
    /// </summary>
    public static uint LocalStrikeNumber { get; private set; }

    /// <summary>
    /// The number of the last strike of the local player that was made (see <see cref="LocalStrikeNumber"/>).
    /// </summary>
    private static uint _lastLocalStrike;

    /// <summary>
    /// Marks a hit or touch of the local player's attack as being made while it lasts (see
    /// <see cref="IsMakingLocalStrike"/>), or a blow by no player that the scene host's game takes for every game (see
    /// <see cref="IsMakingBlowByNoPlayer"/>), under a number of its own (see <see cref="LocalStrikeNumber"/>).
    /// </summary>
    private readonly struct LocalStrike : IDisposable {
        /// <summary>
        /// Whether this one marks anything: only a strike of the local player, or a blow by no player, does.
        /// </summary>
        private readonly bool _marks;

        /// <summary>
        /// Whether this one is of a blow by no player.
        /// </summary>
        private readonly bool _byNoPlayer;

        /// <summary>
        /// The number of the strike that this one is made within, or 0 for none.
        /// </summary>
        private readonly uint _within;

        public LocalStrike(bool marks, bool byNoPlayer = false) {
            _marks = marks;
            _byNoPlayer = byNoPlayer;
            _within = LocalStrikeNumber;
            if (!marks) {
                return;
            }

            if (byNoPlayer) {
                _blowByNoPlayerDepth++;
            } else {
                _localStrikeDepth++;
            }

            LocalStrikeNumber = ++_lastLocalStrike;
        }

        public void Dispose() {
            if (!_marks) {
                return;
            }

            if (_byNoPlayer) {
                _blowByNoPlayerDepth--;
            } else {
                _localStrikeDepth--;
            }

            LocalStrikeNumber = _within;
        }
    }

    /// <summary>
    /// Whether a copy of an attack of another player is hitting something here, which pays this game's player nothing.
    /// </summary>
    private bool _isMakingRemoteHit;

    /// <summary>
    /// Whether sending a hit threw, which is only logged once.
    /// </summary>
    private bool _sendFailed;

    /// <summary>
    /// Whether looking at what a pull holds threw, which is only logged once.
    /// </summary>
    private bool _pullFailed;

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
    /// The state machine of the room that a tink of the local player's hit tells of it, while the hit is made (see
    /// <see cref="HitRoomTink"/>).
    /// </summary>
    private PlayMakerFSM? _toldByTink;

    /// <summary>
    /// What the tink told <see cref="_toldByTink"/> during the hit and it answered: each event, with the dice as it was
    /// told and the way it took the state machine in the same breath (see <see cref="OnFsmSendEvent"/>).
    /// </summary>
    private readonly List<(string EventName, int[] Dice, SignWay? Way)> _toldRoom = [];

    /// <summary>
    /// Whether the way that <see cref="_toldByTink"/> takes as it is told is written down (see
    /// <see cref="OnFsmSendEvent"/>): not for a thing that a creature threw, whose steps in the others' games go by the
    /// holds of their own (see OnThrownTransition and ChaserTransition), which a walk would set past.
    /// </summary>
    private bool _tinkWayKept;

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
    /// Event raised when an attack of a player reaches a creature in this room, one of the local player's or the copy
    /// of one of another player's, and when a player's blow takes health off one, however it comes (see
    /// <see cref="TakeLoss"/>). With the creature and what struck the hit, if this game knows, for the outline of the
    /// player's own hero in a fight (FightOutline), which goes on while a creature that was hit is alive.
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
    /// Sends a blow of the local player: one on a creature that every game runs by itself, from a game that does not run
    /// it, to the game that runs it alone, the game it was handed to (see CoopSave.OwnRunners) or else the scene
    /// host's, which the server finds (see CoopTargets.SceneHost), and which passes it on to the others as it takes it
    /// (see PassOnBlow); anything else to every member in the room.
    /// </summary>
    /// <param name="update">The blow.</param>
    /// <param name="struck">What it struck: the creature's, a part's or one that passes what it takes on to it (see
    /// OwnCreatures.OwningHealth), or anything else.</param>
    private void SendBlow(CoopHitUpdate update, Component struck) {
        var creature = struck is HealthManager health
            ? OwnCreatures.OwningHealth(health)
            : OwnCreatures.Owning(struck.gameObject);
        if (creature == null || OwnCreatures.RunsHere(creature)) {
            SendToRoomMembers(update);
        } else if (GetRoomMembers().Count > 0) {
            update.TargetId = OwnCreatures.RunnerOf(creature) is { Here: false } runner
                ? runner.Player
                : CoopTargets.SceneHost;
            update.ForRunner = true;
            _netClient.UpdateManager.SetCoopHitUpdate(update);
        }
    }

    /// <summary>
    /// Sends a hit to every checked member in this room: the first of them gets the update itself and every other one
    /// a copy of its own, since an update is queued as it is and goes to the one player it names.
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
            typeof(global::GameManager).GetMethod(
                nameof(global::GameManager.FreezeMoment),
                InstanceFlags,
                null,
                [typeof(float), typeof(float), typeof(float), typeof(float), typeof(Action)],
                null
            ),
            new Func<Func<global::GameManager, float, float, float, float, Action?, IEnumerator>, global::GameManager,
                float, float, float, float, Action?, IEnumerator>(OnFreezeMomentTimes)
        );
        AddILHook(
            typeof(HeroController).GetNestedTypes(BindingFlags.NonPublic)
                .FirstOrDefault(type => type.Name.StartsWith("<StartRecoil>", StringComparison.Ordinal))
                ?.GetMethod("MoveNext", InstanceFlags),
            RecoilThroughHurtMoment
        );
        AddHook(
            typeof(DamageHero).GetMethod("TryClashTinkCollider", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<DamageHero, Collider2D>, DamageHero, Collider2D>(OnClashTink)
        );
        AddILHook(
            typeof(HeroController).GetMethod("Update", InstanceFlags, null, Type.EmptyTypes, null),
            SkipHeroUpdateWhilePlayerStands
        );
        foreach (var (type, name) in new[] {
                     (typeof(HeroController), "FixedUpdate"), (typeof(HeroController), "LateUpdate"),
                     (typeof(HeroAnimationController), "Update"), (typeof(HeroNailImbuement), "Update"),
                     (typeof(HeroSilkAcid), "Update"), (typeof(HeroWaterController), "Update"),
                     (typeof(HeroWaterController), "FixedUpdate")
                 }) {
            AddILHook(type.GetMethod(name, InstanceFlags, null, Type.EmptyTypes, null), SkipWhilePlayerStands);
        }

        AddILHook(
            typeof(HeroController).GetNestedTypes(BindingFlags.NonPublic)
                .FirstOrDefault(type => type.Name.StartsWith("<Invulnerable>", StringComparison.Ordinal))
                ?.GetMethod("MoveNext", InstanceFlags),
            PlayerFramesInRoutine
        );
        AddILHook(
            typeof(DamageHero).GetNestedTypes(BindingFlags.NonPublic)
                .FirstOrDefault(type => type.Name.StartsWith("<NailClash>", StringComparison.Ordinal))
                ?.GetMethod("MoveNext", InstanceFlags),
            PlayerWaitInClash
        );
        if (PlayerClocks.Length < 10) {
            Logger.Error($"Found {PlayerClocks.Length} of the 10 clocks of the hero that stand with the player");
        }
        AddHook(
            typeof(HeroController).GetMethod("CheckParry", InstanceFlags, null, [typeof(DamageHero)], null),
            new Action<Action<HeroController, DamageHero?>, HeroController, DamageHero?>(OnCheckParry)
        );
        AddHook(
            typeof(HeroController).GetMethod(
                nameof(HeroController.TakeDamage),
                InstanceFlags,
                null,
                [
                    typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType),
                    typeof(DamagePropertyFlags), typeof(bool)
                ],
                null
            ),
            new Action<Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool>,
                HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool>(OnHeroTakeDamage)
        );
        AddHook(
            typeof(WitchBindEffects).GetMethod(
                "OnDamagedEnemyHealthManager", InstanceFlags, null, [typeof(HealthManager)], null
            ),
            new Action<Action<WitchBindEffects, HealthManager?>, WitchBindEffects, HealthManager?>(OnBindDamaged)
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
        RegisterLagHitHooks();
        RegisterLossHooks();
        RegisterOwnTagHooks();
        RegisterBreakHooks();
        RegisterNoiseHooks();
        RegisterCannonHooks();
        RegisterPushHooks();
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += ReleaseHeldReplays;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += UpdateChasers;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += UpdateEarlyThingStrikes;
    }

    /// <summary>
    /// Disposes the hooks and the objects that replayed hits come from.
    /// </summary>
    public void DeregisterHooks() {
        GamePatcher.HitInDirectionDetour = null;

        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
        InControl.InputManager.OnUpdate -= OnInputUpdate;
        if (_playerStill != null) {
            EndPlayerStill();
        }

        _playerHolding = false;
        _playerStillUntil = 0f;
        PressedWhileStill.Clear();
        ReleasedWhileStill.Clear();
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= ReleaseHeldReplays;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= UpdateChasers;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= UpdateEarlyThingStrikes;
        _heldReplays.Clear();
        _earlyChases.Clear();
        _earlyThingStrikes.Clear();
        _heldChasers.Clear();
        _releasingReplays.Clear();
        DeregisterThrownHooks();
        DeregisterBreakHooks();
        DeregisterNoiseHooks();
        _isReplaying = false;
        _isMakingRemoteHit = false;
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
    /// Replays a hit or touch of the partner on this game's object of what they hit or touched.
    /// </summary>
    public void OnCoopHitUpdate(CoopHitUpdate update) {
        if (!_getMembers().Contains(update.PlayerId) || !_playerData.TryGetValue(update.PlayerId, out var member) ||
            !member.IsInLocalScene) {
            return;
        }

        // A blow that the scene host's game passes on is of the player who struck (see PassOnBlow)
        if (update.PassedOn) {
            update.PlayerId = update.Striker;
        }

        // A strike on a thing that a creature here has not thrown yet, as this game is a moment behind, waits for it
        if (WaitsForItsThing(update)) {
            return;
        }

        if (update.Kind == CoopHitKind.EnemyTag) {
            ShowTagPut(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectTouch) {
            ReplayTouch(update);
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

        if (update.Kind == CoopHitKind.ObjectSignWalk) {
            WalkSignHere(update);
            return;
        }

        if (update.Kind == CoopHitKind.ObjectBreak) {
            BreakAsTold(update);
            return;
        }

        if (update.Kind == CoopHitKind.Freeze) {
            FreezeAsTold(update, FigureOf(update.PlayerId));
            return;
        }

        if (update.Kind == CoopHitKind.Noise) {
            NoiseAsTold(update);
            return;
        }

        if (update.Kind == CoopHitKind.ThrownCatch) {
            ShowThrownCatch(update);
            return;
        }

        if (update.Kind == CoopHitKind.ThrownHold) {
            ShowThrownHold(update);
            return;
        }

        if (update.Kind == CoopHitKind.Push) {
            PushAsTold(update);
            return;
        }

        ReplayHit(update);
    }

    /// <summary>
    /// Replays a hit of the partner's attack on the local copy of the object of the room that it hit, through the same
    /// part that took it in their game. A blow on a creature that every game runs by itself that came to this game as
    /// the game that runs it (see SendBlow) goes on to the others once this game is through with it, replayed or with
    /// nothing here to take it, but not while it waits (see PassOnBlow).
    /// </summary>
    /// <param name="update">The hit.</param>
    /// <param name="waited">For a replay that waited for its thing to wait for hits again, how long it waited, in
    /// seconds; null for one that has just come (see <see cref="HoldReplay"/>).</param>
    private void ReplayHit(CoopHitUpdate update, float? waited = null) {
        // Passed on also by a game that does not run it now: the game of the player who struck had not heard yet that
        // it was handed to another, and the others get it from here all the same, the game that runs it too (see
        // CoopSave.OwnRunners)
        if (TakeHit(update, waited) && update.ForRunner) {
            PassOnBlow(update);
        }
    }

    /// <summary>
    /// Replays a hit of the partner's attack here (see <see cref="ReplayHit"/>), returning whether this game is through
    /// with it: false for one that waits (see <see cref="HoldReplay"/>).
    /// </summary>
    private bool TakeHit(CoopHitUpdate update, float? waited) {
        var type = typeof(IHitResponder).Assembly.GetType(update.Responder);
        if (type == null || !typeof(IHitResponder).IsAssignableFrom(type)) {
            NotReplayed(update, "hit", "that kind of object is unknown here");
            return true;
        }

        if (IsPersonal(type)) {
            return true;
        }

        var target = FindPlace(update);
        if (target == null) {
            // What a summon lost there before it is made here it loses here too
            if (update.Took != 0 && OwnCreatures.IsSummonPlace(update.Path)) {
                OwnLosses.OweToSummon(update.Path, update.Took, update.Sets);
            }

            NotReplayed(update, "hit", "the object is not here");
            return true;
        }

        var components = target.GetComponents(type);
        if (update.Index >= components.Length) {
            NotReplayed(update, "hit", $"the object has only {components.Length} parts of that kind here");
            return true;
        }

        var component = components[update.Index];
        if (component is not IHitResponder responder) {
            return true;
        }

        // One that is not out here yet loses what it lost there all the same
        if (component is Behaviour { isActiveAndEnabled: false }) {
            if (component is HealthManager notOut && OwnCreatures.OwningHealth(notOut) != null) {
                OwnLosses.TakeOff(notOut, update.Took, update.Sets);
            }

            NotReplayed(update, "hit", "the object is switched off here");
            return true;
        }

        if (!IsRoomObject(component)) {
            NotReplayed(update, "hit", "the object is not a part of the room here");
            return true;
        }

        // A person in a talk with a player is busy, and no blow moves them (see BusyPeople)
        if (component is not HealthManager && BusyPeople.IsBusy(component)) {
            NotReplayed(update, "hit", "they are in a talk with a player, and busy");
            return true;
        }

        // The blow that a creature died of there, whose death came before it and is played here
        if (component is HealthManager dead && DiedOfBlow?.Invoke(dead, update.PlayerId, update.Strike) == true) {
            NotReplayed(update, "hit", "the creature died of it there, and as told here");
            ReplayedStrike?.Invoke(component.gameObject, update.PlayerId, update.Strike);
            return true;
        }

        if (waited == null && HoldReplay(update, target)) {
            return false;
        }

        if (!TryReadHit(update.Hit, out var hit, out var source)) {
            Logger.Warn($"Could not read a hit of the partner on {update.Path}");
            return true;
        }

        // A blow by no player has nobody that what it struck would go after (see TakeByNoPlayer)
        if (!update.ByNoPlayer) {
            TurnThrownToStriker(target, update);
        }

        var sourceObject = GetHitSource(source);
        hit.Source = sourceObject;

        // A blow on a creature that every game runs by itself goes here as it went in the game of the player who
        // struck, which says whether the creature blocked it there or kept the nail off itself there, and is not judged
        // again by what the creature does here as it comes (USER 11-17 "这一刀有没有让怪物掉血本来就要让房主知道的吧", "不
        // 需要重放啊", "就让客机说有没有被挡住"). One that it took there it takes here as the wound that it was (see
        // TakeAsWound), one that it kept off so there it takes nothing of here either (see TakeAsImmune), and one that
        // it blocked there takes no health anywhere and is blocked here as the game does (see TakeAsBlock). A blow of a
        // player whose game is not the scene host's comes to the others from the scene host's game as that game takes
        // it (see SendBlow; USER 11-17 "我觉得应该是房主跟其他人说boss的这一招格挡挡到了")
        // A blow of the partner on a creature that every game runs by itself counts for this player's journal too, as a
        // blow of the player does (see OwnCreatures.AwardJournalKill), and one by no player as what dealt it counted
        // there (see CoopHitUpdate.AwardsJournal)
        if (component is HealthManager ownHealth && OwnCreatures.OwningHealth(ownHealth) != null &&
            (!update.ByNoPlayer || update.AwardsJournal)) {
            OwnCreatures.AwardJournalKill(ownHealth);
        }

        var response = default(IHitResponder.HitResponse);
        bool answered;
        _isReplaying = true;
        _struck = component.gameObject;
        ReplayedStriker = update.PlayerId;
        ReplayedStrikeNumber = update.Strike;
        _replayUncounted = update.Uncounted;
        _replayByNoPlayer = update.ByNoPlayer;
        try {
            // An object that takes a hit only while the player is near goes by where the partner stood in their game.
            // A blow by no player goes by no player at all
            GameObject? striker = null;
            if (!update.ByNoPlayer) {
                SetReplayedRanges(target, source.Ranges);
                striker = _playerData.TryGetValue(update.PlayerId, out var partner) ? partner.PlayerObject : null;
            }

            using var loss = new Loss(component as HealthManager, update);
            Func<IHitResponder.HitResponse> strike = component is not HealthManager creature
                ? () => responder.Hit(hit)
                : update.Blocked
                    ? () => TakeAsBlock(creature, hit)
                    : update.ExtraDamage
                        ? () => TakeAsExtraDamage(creature, hit, update.Tag)
                        : update.Immune
                            ? () => TakeAsImmune(creature)
                            : !update.ByNoPlayer && HitCounters.Extracts(creature, hit) &&
                              OwnCreatures.Has(creature.gameObject)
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
            return true;
        } finally {
            _isReplaying = false;
            _struck = null;
            _replayUncounted = false;
            _replayByNoPlayer = false;
            ReplayedRanges.Clear();

            if (_movingHitSource != null) {
                _movingHitSource.linearVelocity = Vector2.zero;
            }
        }

        NoteCounter(component.gameObject);
        NoteReplayed(
            update, "hit", response.response != IHitResponder.Response.None || answered, DescribeMoves(component),
            waited
        );

        ReplayedStrike?.Invoke(component.gameObject, update.PlayerId, update.Strike);
        return true;
    }

    /// <summary>
    /// Passes on to the others in the room a blow of another member's player on a creature that every game runs by
    /// itself, which came to this game as the scene host's (see SendBlow), as this game is through with it, naming
    /// whose it is: it comes to them after the steps that the creature took here before it and with those that it set
    /// off, as a blow of the scene host's player does. Sent to every game at once, a third player's blow came to a
    /// game that follows a while before the scene host's step into the hurt, and the creature there, a moment behind,
    /// could get through the hurt meanwhile to the state of a step from before the blow that it was to get to by
    /// itself, and take its new state for that step (review of 8c03028; USER 12-09 "不能总是房主来转发吗", "我的意思是照
    /// 这个改").
    /// </summary>
    private void PassOnBlow(CoopHitUpdate update) {
        var told = update.Copy();
        told.PassedOn = true;
        told.ForRunner = false;
        told.Striker = update.PlayerId;
        if (SendToRoomMembers(told, update.PlayerId)) {
            NoteTraffic(
                update.Scene, update.Path, $"passed on a hit of player {update.PlayerId} on {update.Responder}"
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
    /// Whether a state machine that counts the hits on an object, its own or one of another object (see
    /// <see cref="NoteCounter"/>), does not wait for one right now, but comes back to waiting by itself, as it does
    /// while it plays the last hit that it took.
    /// </summary>
    private static bool IsBetweenHits(GameObject target) {
        foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
            if (IsBetweenHits(fsm)) {
                return true;
            }
        }

        return CountersElsewhere.TryGetValue(target, out var counter) && IsBetweenHits(counter);
    }

    private static bool IsBetweenHits(PlayMakerFSM? fsm) {
        return fsm != null && fsm.isActiveAndEnabled && fsm.Fsm is { Started: true, ActiveState: { } state } &&
               !HitMachines.ListensForHits(state) && HitMachines.CountsHits(fsm) &&
               HitMachines.FindOnWay(fsm, state, ListensForHitsTest) != null;
    }

    /// <summary>
    /// Notes the state machine of another object that felt the hit just made on an object, so that the replays of hits
    /// on the object wait for that one too (see <see cref="IsBetweenHits(GameObject)"/>). A lump of metal counts the
    /// hits on a part of it, and the boss who sleeps in the snow on the peak those on her body, which lies loose in the
    /// room: a hit of the partner right after one of this player's was lost here, and counted there. Not a creature's
    /// own state machine, which answers a hit on a part of it with a move as it comes.
    /// </summary>
    private void NoteCounter(GameObject struck) {
        foreach (var (fsm, from, _) in _lastMoves) {
            if (from != null && fsm.GameObject != struck && HitMachines.ListensForHitsOn(from, struck) &&
                !fsm.GameObject.TryGetComponent<HealthManager>(out _)) {
                CountersElsewhere.Remove(struck);
                CountersElsewhere.Add(struck, fsm.FsmComponent);
            }
        }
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
                    CoopHitKind.ObjectHurtPlayer => "hurt",
                    CoopHitKind.ThrownCatch => "catch",
                    _ => "hit"
                };
                if (held.Target == null) {
                    NoteTraffic(
                        update.Scene, update.Path,
                        $"got a {what} through {update.Responder}, not replayed: the object went away while it waited"
                    );
                    continue;
                }

                // Behind another for the same thing that still waits, or the thing is still between hits, which events,
                // hurts and catches do not wait for, or its creature still plays a move through here, or it is still on
                // its way to the state that theirs answered it from (see ComesToTake)
                var waited = now - held.Since;
                var waits = IsHeld(held.Target) || WaitsForAMove?.Invoke(held.Target) == true ||
                            update.Kind is not (CoopHitKind.ObjectEvents or CoopHitKind.ObjectHurtPlayer or
                                CoopHitKind.ThrownCatch) &&
                            IsBetweenHits(held.Target) || StillComesToTake(update, held.Target);
                if (waited < HeldReplayTime && waits) {
                    _heldReplays.Add(held);
                    continue;
                }

                if (update.Kind == CoopHitKind.ObjectTouch) {
                    ReplayTouch(update, waited);
                } else if (update.Kind == CoopHitKind.ObjectEvents) {
                    ReplayObjectEvents(update, waited);
                } else if (update.Kind == CoopHitKind.ObjectHurtPlayer) {
                    ReplayPartHurt(update, waited);
                } else if (update.Kind == CoopHitKind.ThrownCatch) {
                    ShowThrownCatch(update, waited);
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
        if (_isReplaying || _isMakingRemoteHit) {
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
        return _isReplaying || _isMakingRemoteHit ? Array.Empty<object>().GetEnumerator() : orig(self);
    }

    /// <summary>
    /// Hook for <see cref="HeroController.NailHitEnemy"/>, which keeps a replayed hit, or the copy of a swing of the
    /// partner, from paying the local player for landing it.
    ///
    /// This is what the health of an enemy calls on the player who hit it, and everything it hands out it hands to
    /// <see cref="HeroController.instance"/> - healing on a hit, the time a crest's own state is kept alive for, the
    /// effect that goes with it. In a game with one player that is the only player there is.
    ///
    /// Creatures whose hits are replayed never reach it from a copy of the partner's swing, because such a copy is
    /// turned away before it touches them at all. Enemies that nothing is told of are a different matter: each game
    /// runs its own, and the copy of the swing is exactly what makes the one here take the same hit as the one over
    /// there. That is wanted. What is not wanted is that it pays for it twice - once over there to the player who
    /// really swung, and once here to the player who did not.
    /// </summary>
    private void OnNailHitEnemy(
        Action<HeroController, HealthManager, HitInstance> orig,
        HeroController self,
        HealthManager target,
        HitInstance hit
    ) {
        if (_isReplaying || _isMakingRemoteHit) {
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
    /// the partner's own crest did to their strike shows with the replay of their hit.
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
    /// Hook for <see cref="global::GameManager.FreezeMoment(FreezeMomentTypes, Action)"/>, which keeps a replayed hit,
    /// and what another player's blow set off (see <see cref="TakesAnothersBlow"/>), from pausing the game of the local
    /// player for a moment, but for the moments that every game in the room stands still for (see
    /// <see cref="IsEveryonesMoment"/>). While others play the save, a moment that acts on a creature stops that
    /// creature instead, in every game, and the player whose moment it is (see <see cref="StoppedBy"/>), and the burst
    /// of the local player's trap stands no game still (see <see cref="LocalToolMoment"/>).
    /// </summary>
    private void OnFreezeMoment(
        Action<global::GameManager, FreezeMomentTypes, Action?> orig,
        global::GameManager self,
        FreezeMomentTypes type,
        Action? onFinish
    ) {
        // One that another game told of stops its creature already (see FreezeAsTold)
        if (_stopping == null) {
            if (HasMembers && LocalToolMoment() is { } tool) {
                Logger.Info(
                    $"[Tools] This player's '{tool.PrefabName}' ({tool.Id}) stands no game still, as others play " +
                    $"the save ({type})"
                );
                onFinish?.Invoke();
                return;
            }

            if (StoppedBy(type) is var (creature, why, hero, figure)) {
                Logger.Info(
                    $"[Strikes] {why} stands '{creature.name}' still" + (hero
                        ? " with the local player"
                        : figure != null ? $" with the figure '{figure.name}'" : " alone") + $" ({type})"
                );
                _stopping = creature;
                _stoppingHero = hero;
                _stoppingFigure = figure;
                try {
                    orig(self, type, onFinish);
                } finally {
                    _stopping = null;
                    _stoppingHero = false;
                    _stoppingFigure = null;
                }

                return;
            }

            if ((_isReplaying || TakesAnothersBlow) && !IsEveryonesMoment(type)) {
                onFinish?.Invoke();
                return;
            }
        }

        orig(self, type, onFinish);
    }

    /// <summary>
    /// Hook for the routine that stands the game still for a moment
    /// (<see cref="global::GameManager.FreezeMoment(float, float, float, float, Action)"/>), which a moment that stops
    /// a creature instead (see <see cref="_stopping"/>) has stop the creature for as long as the game would have lost
    /// (see <see cref="StandStill"/>), and with it the player whose moment it is (see <see cref="HoldLocalPlayer"/>,
    /// <see cref="FigureStandStill"/>), and the moments that go half as long (see <see cref="HurtMoment"/>) get with
    /// half of each of the times that the game gives them.
    /// </summary>
    private static IEnumerator OnFreezeMomentTimes(
        Func<global::GameManager, float, float, float, float, Action?, IEnumerator> orig,
        global::GameManager self,
        float rampDownTime,
        float waitTime,
        float rampUpTime,
        float targetSpeed,
        Action? onFinish
    ) {
        // The game slows down to its speed, stands at it and speeds up again, and loses this much of its time
        if (_stopping != null) {
            var length = (1f - targetSpeed) * ((rampDownTime + rampUpTime) / 2f + waitTime);
            if (_stoppingHero) {
                HoldLocalPlayer(self, length);
            } else if (_stoppingFigure != null) {
                self.StartCoroutine(FigureStandStill(_stoppingFigure, length));
            }

            return StandStill(_stopping, length, onFinish);
        }

        return _halfMoment
            ? orig(self, rampDownTime / 2f, waitTime / 2f, rampUpTime / 2f, targetSpeed, onFinish)
            : orig(self, rampDownTime, waitTime, rampUpTime, targetSpeed, onFinish);
    }

    /// <summary>
    /// The thing of a tool of the local player whose state machine stands the game still for a moment by an action of
    /// its own, while it does: the trap of the Sting Shard ('Tool Barb') as it bursts ('Burst Antic Short'), the only
    /// one of the hero's thrown things with such an action (by a scan of their state machines, 12-15). It stood the
    /// game of its player alone still, as the copies of it in the others' games run no such action (see
    /// ToolCopies.QuietActionPrefixes), and left the creatures of that game that much behind theirs: about 0.08 s at
    /// 20:41:47 of 12-12, when two creatures that blow themselves up as they land came down that much later in the game
    /// of the player of the trap, and the word of their deaths from the scene host's game came first. While others play
    /// the save it stands no game still (USER 12-15 "改成联机不停").
    /// </summary>
    private static TrackedTool? LocalToolMoment() {
        return FsmExecutionStack.ExecutingAction is global::FreezeMoment or global::FreezeMomentV2 &&
               FsmExecutionStack.ExecutingFsm?.GameObject is { } thing && thing != null &&
               thing.TryGetComponent<TrackedTool>(out var tool) && tool.Live
            ? tool
            : null;
    }

    /// <summary>
    /// Whether a moment that the game stands still for, set off here by the blow of another player, stands every game
    /// in the room still, as it stood the game of the player who struck: the slow motion of what the blow ended - a
    /// battle, a boss, a race - which is everyone's as the end is: it played for the player of the last blow alone
    /// (USER 12-01 "这个遭遇战没有结算慢放是正常的吗"). A moment that one game stood still for alone left its creatures that
    /// much behind those of the others, and they jumped where a step of the scene host's set them right (USER 12-04
    /// "一招之内如果拉开差距还是会瞬移"). A moment that acts on a creature stops that creature in every game, and the
    /// player whose moment it is (see <see cref="StoppedBy"/>). A hurt stands only the hurt player's game still, half
    /// as long while others play the save (see <see cref="HurtMoment"/>).
    /// </summary>
    private static bool IsEveryonesMoment(FreezeMomentTypes type) {
        return type is FreezeMomentTypes.BossDeathStrike or FreezeMomentTypes.BossDeathSlow or
            FreezeMomentTypes.EnemyBattleEndSlow or FreezeMomentTypes.RaceWinSlow;
    }

    /// <summary>
    /// The creature here that a moment that the game stands still for acts on, which stops for it in every game while
    /// others play the save, with the player whose moment it is, who stops with it as in a game of one, and what set it
    /// off, for the log: this game's player stands still with it here (Hero), and the figure of a player of another
    /// game stands as long here (Figure); nothing else stops. Every game stood still for these whole before, and its
    /// players and other creatures with them, or the binder's game alone, half as long, for a bind (USER 12-06
    /// "格挡啊，暴击啊之类的所有人都受到的时停，能不能改成作用在哪只怪上停哪只", 12-07 "做吧", "把女巫纹章那个缚丝改成所有人都
    /// 停"). The creature stopped alone then, as the user was told, and the player went on (USER 12-16 "我说只停那只怪的意
    /// 思是只停人和那只怪，别的怪不停，或者只停那个人和那只怪"). These are:
    /// <list type="bullet">
    /// <item>A clash of the needle of this game's player with an attack, and a parry of an attack by them: the creature
    /// of the attack, which the others are told of, as no other game plays the needle or the parry (see
    /// <see cref="TellStill"/>). They stood every game still from 12-04 (USER "我倾向于拼刀和弹反还有暴击可以真的停"), as
    /// Luminary's game, which stood still at the knight's parry of the user's blow, looked as if she had struck it
    /// (her log of 11-19, 20:39:42.224).</item>
    /// <item>A blow of the bind of this game's player with the Witch crest: the creature that it struck, told too, as
    /// the others replay the blow but not the bind (WitchBindEffects). It stood only the binder's game still, half as
    /// long, from 12-06, as binds come often (USER "敷丝极端条件下可以很常见").</item>
    /// <item>A critical hit: the creature struck, in every game as it plays the blow, a replay as it was there
    /// (HealthManager.TakeDamage). One not played here, as the creature is not here or died of it, stops
    /// nothing.</item>
    /// <item>A creature's answer to a blow that it blocked, like the counter of the lace, by the state that the game
    /// takes it to as it blocks (see CoopSave.AnswersABlock): that creature, in every game as its state machine gets
    /// there.</item>
    /// </list>
    /// The player whose moment it is: the one whose needle clashed, who parried or bound, whose blow was critical or
    /// was blocked. Of a blow of another player played here, the figure of that player.
    /// Null for any other moment, and while nobody else plays the save.
    /// </summary>
    private (GameObject Creature, string Why, bool Hero, GameObject? Figure)? StoppedBy(FreezeMomentTypes type) {
        if (!HasMembers) {
            return null;
        }

        if (_clashWith != null) {
            return (TellStill("clash", _clashWith, type), "A clash of the local player's needle", true, null);
        }

        if (_parried != null && IsLocalParry()) {
            return (TellStill("parry", _parried, type), "A parry of the local player", true, null);
        }

        if (type == FreezeMomentTypes.WitchBindHit && _bound != null) {
            return (TellStill("bind", _bound, type), "A blow of the local player's bind", true, null);
        }

        if (type == FreezeMomentTypes.HeroDamageShort && _struck != null) {
            return _isReplaying
                ? (CreatureOf(_struck), $"The critical hit of player {ReplayedStriker}'s blow", false, StrikerFigure())
                : (CreatureOf(_struck), "The critical hit of the local player's blow", true, null);
        }

        if (FsmExecutionStack.ExecutingFsm is { } fsm && CoopSave.AnswersABlock(fsm)) {
            var why = $"The answer in '{fsm.ActiveStateName}' of '{fsm.Name}' to a blow that it blocked";
            return IsMakingLocalStrike
                ? (CreatureOf(fsm.GameObject), why + ", of the local player", true, null)
                : (CreatureOf(fsm.GameObject), why, false, StrikerFigure());
        }

        return null;
    }

    /// <summary>
    /// The figure of the player whose blow is being played here as it came, or null: none for a blow by no player, nor
    /// where none is played.
    /// </summary>
    private GameObject? StrikerFigure() {
        return _isReplaying && !_replayByNoPlayer ? FigureOf(ReplayedStriker) : null;
    }

    /// <summary>
    /// What a moment that acts on something stops (see <see cref="StoppedBy"/>): the creature that every game runs by
    /// itself that the thing is or is under, or else the part of one that it is or is under, like a hand of a boss
    /// that left it, or else the thing itself, like a thing that a creature threw.
    /// </summary>
    private static GameObject CreatureOf(GameObject thing) {
        GameObject? part = null;
        for (var at = thing.transform; at != null; at = at.parent) {
            if (OwnCreatures.Has(at.gameObject)) {
                return at.gameObject;
            }

            if (part == null && OwnCreatures.IsPart(at.gameObject)) {
                part = at.gameObject;
            }
        }

        return part ?? thing;
    }

    /// <summary>
    /// Stops a creature alone for as long as a moment would have stood the game still (see <see cref="StoppedBy"/>),
    /// in real time, as the game counts its own moment, and lets it go on as it was then. One that stands still already
    /// stands until the later end of the two. What was to be done at the end of the moment is done then.
    /// </summary>
    private static IEnumerator StandStill(GameObject creature, float length, Action? onFinish) {
        var until = Time.unscaledTime + length;
        if (StillUntil.TryGetValue(creature, out var stands)) {
            StillUntil[creature] = Mathf.Max(stands, until);
            while (Time.unscaledTime < until) {
                yield return null;
            }

            onFinish?.Invoke();
            yield break;
        }

        // Held once what set off the moment is through, which may set it moving afresh: a clash tells the attack that
        // it was parried, and a creature that charged is knocked back at once (review of 273a6e7: let go, it went on
        // at the speed of its charge)
        StillUntil[creature] = until;
        yield return new WaitForEndOfFrame();
        var still = new Still(creature);
        while (Time.unscaledTime < StillUntil[creature]) {
            yield return null;
        }

        StillUntil.Remove(creature);
        still.LetGo();
        onFinish?.Invoke();
    }

    /// <summary>
    /// Has this game's player stand still with a creature for a moment, for as long as it does (see
    /// <see cref="StoppedBy"/>), as in a game of one, where the whole game stands still; here nothing else does. One
    /// that stands still already stands until the later end of the two. From the end of the frame on, as the creature
    /// (see <see cref="HoldPlayerAtFrameEnd"/>), the game's own code of the hero takes no step (see
    /// <see cref="SkipWhilePlayerStands"/>), its state machines, clips, bodies and tweens stand, what it waits for does
    /// not come nearer (see <see cref="PlayerDeltaTime"/>, <see cref="PlayerWait"/>, <see cref="MovePlayerClocks"/>),
    /// and the buttons of their play that they press or let go of meanwhile are kept for after (see
    /// <see cref="SkipsHeroUpdate"/>). They go on as the moment is over (see <see cref="EndPlayerStill"/>). The
    /// player's figure in the others' games stands with them as they do, but for its clips, which stand as told (see
    /// <see cref="FigureStandStill"/>).
    /// </summary>
    private static void HoldLocalPlayer(MonoBehaviour runner, float length) {
        _playerStillUntil = Mathf.Max(_playerStillUntil, Time.unscaledTime + length);
        if (!_playerHolding) {
            _playerHolding = true;
            // The input forgets whom it tells once it is reloaded (InControl.InputManager.ResetInternal)
            InControl.InputManager.OnUpdate -= OnInputUpdate;
            InControl.InputManager.OnUpdate += OnInputUpdate;
            runner.StartCoroutine(HoldPlayerAtFrameEnd());
        }
    }

    /// <summary>
    /// Has this game's player stand still at the end of the frame of the moment, as a creature does: what set off the
    /// moment may set the hero moving afresh, like the recoil of a clash, and in a game of one the frame goes on at its
    /// speed too. Not where they were let go of already, nor twice.
    /// </summary>
    private static IEnumerator HoldPlayerAtFrameEnd() {
        yield return new WaitForEndOfFrame();
        if (!_playerHolding || _playerStill != null) {
            yield break;
        }

        if (Time.unscaledTime >= _playerStillUntil || HeroController.SilentInstance is not { } hero) {
            _playerHolding = false;
            yield break;
        }

        _playerStill = new Still(hero.gameObject, true);
        _playerHeldFrom = _clocksMovedTo = Time.timeAsDouble;
    }

    /// <summary>
    /// Lets this game's player go on if the moment for which they stand still is over (see
    /// <see cref="EndPlayerStill"/>).
    /// </summary>
    private static void LetPlayerGoIfOver() {
        if (_playerStill != null && !PlayerStands) {
            EndPlayerStill();
        }
    }

    /// <summary>
    /// Lets this game's player go on as the moment for which they stood still is over, at the first step of their own
    /// or of the input after it (see <see cref="LetPlayerGoIfOver"/>), or as this game leaves the others: what holds
    /// them lets go (review of 93fb40fa: left by the others within the moment, the player stood for good).
    /// </summary>
    private static void EndPlayerStill() {
        _playerHolding = false;
        var still = _playerStill;
        _playerStill = null;
        still?.LetGo();
        Logger.Info(
            $"[Strikes] The local player goes on after standing still for {Time.timeAsDouble - _playerHeldFrom:F3}s " +
            $"of the game's time, with {PressedWhileStill.Count} button(s) pressed and {ReleasedWhileStill.Count} " +
            "let go of meanwhile"
        );
    }

    /// <summary>
    /// The time of the game up to which the times that the hero keeps went on with this game's player standing still
    /// (see <see cref="MovePlayerClocks"/>).
    /// </summary>
    private static double _clocksMovedTo;

    /// <summary>
    /// Has the times that the hero keeps go on by as much of the game's time as passed since they last did, at each
    /// step of the hero's own code that this game's player skips as they stand still (see <see cref="PlayerClocks"/>):
    /// so they stand for the player for as long as the hero's code does, and one that the hero set meanwhile, as
    /// another creature hurt them, goes on from then (review of 93fb40fa: moved on by the whole moment, the harpoon
    /// dash waited 0.4 s after a hurt at its end, not 0.1 s).
    /// </summary>
    private static void MovePlayerClocks() {
        var now = Time.timeAsDouble;
        var by = now - _clocksMovedTo;
        _clocksMovedTo = now;
        if (by <= 0d || HeroController.SilentInstance is not { } hero) {
            return;
        }

        var water = hero.GetComponent<HeroWaterController>();
        foreach (var clock in PlayerClocks) {
            var of = clock.DeclaringType == typeof(HeroController) ? hero : (object?) water;
            switch (of == null ? null : clock.GetValue(of)) {
                case double at:
                    clock.SetValue(of, at + by);
                    break;
                case float at:
                    clock.SetValue(of, at + (float) by);
                    break;
            }
        }
    }

    /// <summary>
    /// The times that the hero keeps by the clocks of the game, of the start or the end of what it waits for: of the
    /// next throw of a tool, of the last slash, which the next turns the other way within a while of, of a hazard's
    /// respawn, of the harpoon dash, of a recoil, of a soft landing, of the jump of a shuttlecock, and in water of a
    /// dash, its burst and an entry. These go on by as much as the player stood still, as they stand in a game of one
    /// with the clock (scanned 12-16 in the game 1.1: read and written by the hero's own code alone).
    /// </summary>
    private static readonly FieldInfo[] PlayerClocks = new[] {
        (typeof(HeroController), "canThrowTime"), (typeof(HeroController), "altAttackTime"),
        (typeof(HeroController), "lastHazardRespawnTime"), (typeof(HeroController), "HARPOON_DASH_TIME"),
        (typeof(HeroController), "recoilAllowTime"), (typeof(HeroController), "preventSoftLandTimer"),
        (typeof(HeroController), "noShuttlecockTime"), (typeof(HeroWaterController), "nextDashTime"),
        (typeof(HeroWaterController), "dashBurstEndTime"), (typeof(HeroWaterController), "entryDelayTime")
    }.Select(each => each.Item1.GetField(each.Item2, InstanceFlags)).OfType<FieldInfo>().ToArray();

    /// <summary>
    /// The time since the last frame for what the hero waits by the frame, like its spell of invulnerability after a
    /// hurt (HeroController.Invulnerable): none while this game's player stands still, as in a game of one.
    /// </summary>
    private static float PlayerDeltaTime() {
        return PlayerStands ? 0f : Time.deltaTime;
    }

    /// <summary>
    /// What the game's end of a clash waits for before the player may strike again (DamageHero.NailClash, 0.1 s of the
    /// game's time): where this game's player stands still for it, from the end of its frame on, that time of theirs,
    /// which stands meanwhile, as it does in a game of one (see <see cref="PlayerTimeWait"/>; review of ad34caa0: it
    /// ran out within the moment, and they struck again sooner than alone). Else the game's own wait.
    /// </summary>
    private static object PlayerWait(float seconds) {
        return _playerHolding ? new PlayerTimeWait(seconds) : new WaitForSeconds(seconds);
    }

    /// <summary>
    /// A wait for so much of the game's time as passes while this game's player does not stand still (see
    /// <see cref="PlayerWait"/>).
    /// </summary>
    private sealed class PlayerTimeWait(float seconds) : CustomYieldInstruction {
        /// <summary>
        /// The time left to wait.
        /// </summary>
        private float _left = seconds;

        /// <summary>
        /// The frame of the last count, as the wait may be asked more than once a frame.
        /// </summary>
        private int _counted = Time.frameCount;

        public override bool keepWaiting {
            get {
                if (_counted != Time.frameCount) {
                    _counted = Time.frameCount;
                    _left -= PlayerDeltaTime();
                }

                return _left > 0f;
            }
        }
    }

    /// <summary>
    /// The buttons of the hero's play that are kept while this game's player stands still (see
    /// <see cref="OnInputUpdate"/>), of the actions of the game's input: the hero's moves and those of its tools and
    /// skills, not the directions, nor the menus, which go on as they are meanwhile.
    /// </summary>
    private static IEnumerable<PlayerAction> HeldButtons(HeroActions actions) {
        yield return actions.Jump;
        yield return actions.Evade;
        yield return actions.Dash;
        yield return actions.SuperDash;
        yield return actions.DreamNail;
        yield return actions.Attack;
        yield return actions.Cast;
        yield return actions.QuickCast;
        yield return actions.Taunt;
    }

    /// <summary>
    /// What this game does as the game's input is read for a frame (InControl.InputManager.OnUpdate), before the hero
    /// or anything else of the frame reads it, in that order: lets this game's player go on if the moment for which
    /// they stand still is over (see <see cref="LetPlayerGoIfOver"/>), and has the game read the buttons kept meanwhile
    /// once they go on, so that their state machines read them as their code does (see
    /// <see cref="GiveHeldPresses"/>).
    /// </summary>
    private static void OnInputUpdate(ulong tick, float time) {
        LetPlayerGoIfOver();
        if (_playerStill == null) {
            GiveHeldPresses();
        }
    }

    /// <summary>
    /// Notes the buttons of the play of this game's player pressed or let go of that the hero's own code would read at
    /// a step skipped as they stand still (see <see cref="SkipsHeroUpdate"/>), which a game of one reads at steps of no
    /// time within its moment.
    /// </summary>
    private static void NoteHeldButtons() {
        if (InputHandler.Instance is not { inputActions: { } actions }) {
            return;
        }

        foreach (var button in HeldButtons(actions)) {
            if (button.WasPressed && !PressedWhileStill.Contains(button)) {
                PressedWhileStill.Add(button);
            }

            if (button.WasReleased && !ReleasedWhileStill.Contains(button)) {
                ReleasedWhileStill.Add(button);
            }
        }
    }

    /// <summary>
    /// Has the game read the buttons of the play of this game's player that they pressed or let go of while they
    /// stood still (see <see cref="NoteHeldButtons"/>) as pressed or let go of in this frame, once they go on, at the
    /// first of the input's reading (see <see cref="OnInputUpdate"/>) and the hero's own step (see
    /// <see cref="SkipsHeroUpdate"/>): one pressed and let go of meanwhile as held for this frame, and let go of in the
    /// next, as a game of one reads such a press within its moment.
    /// </summary>
    private static void GiveHeldPresses() {
        if (PressedWhileStill.Count == 0 && ReleasedWhileStill.Count == 0) {
            return;
        }

        var held = new InputControlState { State = true, Value = 1f, RawValue = 1f };
        foreach (var button in PressedWhileStill) {
            LastStateField?.SetValue(button, default(InputControlState));
            if (!button.IsPressed) {
                ThisStateField?.SetValue(button, held);
            }
        }

        foreach (var button in ReleasedWhileStill) {
            if (!PressedWhileStill.Contains(button) && !button.IsPressed) {
                LastStateField?.SetValue(button, held);
            }
        }

        PressedWhileStill.Clear();
        ReleasedWhileStill.Clear();
    }

    /// <summary>
    /// The state of a control of the game's input in this frame (OneAxisInputControl.thisState).
    /// </summary>
    private static readonly FieldInfo? ThisStateField =
        typeof(OneAxisInputControl).GetField("thisState", InstanceFlags);

    /// <summary>
    /// The state of a control of the game's input in the frame before (OneAxisInputControl.lastState).
    /// </summary>
    private static readonly FieldInfo? LastStateField =
        typeof(OneAxisInputControl).GetField("lastState", InstanceFlags);

    /// <summary>
    /// Has the clips of the figure of a player of another game stand for as long as the moment for which that player
    /// stands still there (see <see cref="StoppedBy"/>): the figure stands where that game shows them anyway, but
    /// plays the clip on that it was told of. A clip that a later word starts meanwhile stands at its start until the
    /// end, as the game pauses a clip so. One that stands already stands until the later end of the two (review of
    /// ad34caa0: the first let it go at its own end).
    /// </summary>
    private static IEnumerator FigureStandStill(GameObject figure, float length) {
        var until = Time.unscaledTime + length;
        if (FigureStillUntil.TryGetValue(figure, out var stands)) {
            FigureStillUntil[figure] = Mathf.Max(stands, until);
            yield break;
        }

        FigureStillUntil[figure] = until;
        var clips = figure.GetComponentsInChildren<tk2dSpriteAnimator>()
            .Where(clip => clip.Playing && !clip.Paused).ToList();
        foreach (var clip in clips) {
            clip.Pause();
        }

        while (Time.unscaledTime < FigureStillUntil[figure]) {
            yield return null;
        }

        FigureStillUntil.Remove(figure);
        foreach (var clip in clips) {
            if (clip != null && clip.Paused) {
                clip.Resume();
            }
        }
    }

    /// <summary>
    /// IL hook for the updates of the hero's own code (HeroController.Update, FixedUpdate and LateUpdate), of the
    /// choice of its clips (HeroAnimationController.Update), of its imbued needle, its silk in acid and its swimming
    /// (HeroNailImbuement, HeroSilkAcid, HeroWaterController): none takes a step of its own while this game's player
    /// stands still with a creature for a moment (see <see cref="PlayerStands"/>), as none does in a game of one, where
    /// the game stands still; the first after it lets the player go on (see <see cref="LetPlayerGoIfOver"/>). The
    /// hero's own update notes meanwhile what it would read of the input (see <see cref="SkipsHeroUpdate"/>). What
    /// hangs off the hero's update (EventHooks.HeroControllerUpdate) runs on.
    /// </summary>
    private void SkipWhilePlayerStands(ILContext il) {
        SkipStepsBy(il, SkipsPlayerStep);
    }

    /// <summary>
    /// IL hook for the hero's own update (HeroController.Update), as for its other steps (see
    /// <see cref="SkipWhilePlayerStands"/>, <see cref="SkipsHeroUpdate"/>).
    /// </summary>
    private void SkipHeroUpdateWhilePlayerStands(ILContext il) {
        SkipStepsBy(il, SkipsHeroUpdate);
    }

    /// <summary>
    /// Has a method return at once where the given check says so (see <see cref="SkipWhilePlayerStands"/>).
    /// </summary>
    private static void SkipStepsBy(ILContext il, Func<bool> skips) {
        var c = new ILCursor(il);
        var go = c.DefineLabel();
        c.EmitDelegate(skips);
        c.Emit(OpCodes.Brfalse, go);
        c.Emit(OpCodes.Ret);
        c.MarkLabel(go);
    }

    /// <summary>
    /// Whether a step of the hero's own code waits while this game's player stands still (see
    /// <see cref="SkipWhilePlayerStands"/>), letting them go on first if the moment is over.
    /// </summary>
    private static bool SkipsPlayerStep() {
        LetPlayerGoIfOver();
        return PlayerStands;
    }

    /// <summary>
    /// Whether the hero's own update waits while this game's player stands still (see
    /// <see cref="SkipWhilePlayerStands"/>), letting them go on first if the moment is over. A step that waits takes
    /// the clocks of the hero along (see <see cref="MovePlayerClocks"/>) and notes what it would read of the input,
    /// which none but it reads (HeroController.LookForInput and LookForQueueInput), whichever comes first in a frame,
    /// the hero or the input (see <see cref="NoteHeldButtons"/>; review of 93fb40fa: noted as the input was read, a
    /// press might be read twice or never, by the order of the two). The first that goes on reads them, if the input
    /// did not tell them yet (see <see cref="GiveHeldPresses"/>).
    /// </summary>
    private static bool SkipsHeroUpdate() {
        LetPlayerGoIfOver();
        if (PlayerStands) {
            MovePlayerClocks();
            NoteHeldButtons();
            return true;
        }

        GiveHeldPresses();
        return false;
    }

    /// <summary>
    /// IL hook for a routine of the hero that waits by the time of each frame (HeroController.Invulnerable): it takes
    /// that of the player, which stands while they do (see <see cref="PlayerDeltaTime"/>).
    /// </summary>
    private void PlayerFramesInRoutine(ILContext il) {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.Before, i => i.MatchCall(typeof(Time), "get_deltaTime"))) {
            c.Remove();
            c.EmitDelegate<Func<float>>(PlayerDeltaTime);
        }
    }

    /// <summary>
    /// IL hook for the game's end of a clash with the player's needle (DamageHero.NailClash), whose wait before the
    /// player may strike again is of the player's time (see <see cref="PlayerWait"/>).
    /// </summary>
    private void PlayerWaitInClash(ILContext il) {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.Before, i => i.MatchNewobj<WaitForSeconds>())) {
            c.Remove();
            c.EmitDelegate<Func<float, object>>(PlayerWait);
        }
    }

    /// <summary>
    /// A creature that stands still alone for a moment (see <see cref="StandStill"/>), or this game's player, who
    /// stands still with one (see <see cref="HoldLocalPlayer"/>): its state machines and those of what is under it
    /// take no steps of their own time, which a word or a blow still takes them through; its clips, bodies and tweens
    /// stand, and go on as they were once it is let go of. A thing under it gone meanwhile is left be, and so is what
    /// is under it but not of it (see <see cref="IsOf"/>).
    /// </summary>
    private sealed class Still {
        /// <summary>
        /// The state machines held, which ran by themselves before, with the state that each was in and when it
        /// entered it.
        /// </summary>
        private readonly List<(Fsm Machine, FsmState? State, float Entered)> _machines = [];

        /// <summary>
        /// What runs the state machines of a thing at each step of physics and after each frame, which ran before
        /// (PlayMakerFixedUpdate, PlayMakerLateUpdate): the state machines take no steps of their own time there either
        /// (review of 273a6e7: what chases or flies to a distance went on so).
        /// </summary>
        private readonly List<Behaviour> _runners = [];

        /// <summary>
        /// The clips held, which played before.
        /// </summary>
        private readonly List<tk2dSpriteAnimator> _clips = [];

        /// <summary>
        /// The bodies held, with how they moved and what held them before.
        /// </summary>
        private readonly List<(Rigidbody2D Body, Vector2 Speed, float Turn, RigidbodyConstraints2D Held)> _bodies = [];

        /// <summary>
        /// The things whose tweens are held, which ran before.
        /// </summary>
        private readonly List<GameObject> _tweened = [];

        /// <summary>
        /// Whether what is held is this game's player, of whom everything under them is, but for a creature.
        /// </summary>
        private readonly bool _player;

        /// <summary>
        /// Holds a creature still, or this game's player. One gone by then holds nothing.
        /// </summary>
        public Still(GameObject creature, bool player = false) {
            _player = player;
            if (creature == null) {
                return;
            }

            foreach (var machine in creature.GetComponentsInChildren<PlayMakerFSM>()) {
                if (IsOf(machine, creature) && !machine.Fsm.ManualUpdate) {
                    machine.Fsm.ManualUpdate = true;
                    var state = machine.Fsm.ActiveState;
                    _machines.Add((machine.Fsm, state, state?.RealStartTime ?? 0f));
                }
            }

            foreach (var runner in creature.GetComponentsInChildren<PlayMakerFixedUpdate>()) {
                Hold(runner, creature);
            }

            foreach (var runner in creature.GetComponentsInChildren<PlayMakerLateUpdate>()) {
                Hold(runner, creature);
            }

            foreach (var clip in creature.GetComponentsInChildren<tk2dSpriteAnimator>()) {
                if (IsOf(clip, creature) && clip.Playing && !clip.Paused) {
                    clip.Pause();
                    _clips.Add(clip);
                }
            }

            foreach (var body in creature.GetComponentsInChildren<Rigidbody2D>()) {
                if (IsOf(body, creature)) {
                    _bodies.Add((body, body.linearVelocity, body.angularVelocity, body.constraints));
                    body.constraints = RigidbodyConstraints2D.FreezeAll;
                    body.linearVelocity = Vector2.zero;
                    body.angularVelocity = 0f;
                }
            }

            // The game's own pause of the tweens of a thing, which nothing in the game pauses otherwise
            foreach (var tween in creature.GetComponentsInChildren<iTween>()) {
                if (IsOf(tween, creature) && tween.enabled && !_tweened.Contains(tween.gameObject)) {
                    iTween.Pause(tween.gameObject);
                    _tweened.Add(tween.gameObject);
                }
            }
        }

        /// <summary>
        /// Holds what runs the state machines of a thing of a creature, which ran.
        /// </summary>
        private void Hold(Behaviour runner, GameObject creature) {
            if (IsOf(runner, creature) && runner.enabled) {
                runner.enabled = false;
                _runners.Add(runner);
            }
        }

        /// <summary>
        /// Whether a thing under a creature is of it: not of another creature under it, like a wasp of its hive, which
        /// was held twice where both stopped, and kept held for good by the second, and no player that it holds, like
        /// one that a creature takes under itself in a catch (review of 273a6e7). Under this game's player, everything
        /// is theirs but a creature, which every game runs by itself.
        /// </summary>
        private bool IsOf(Component thing, GameObject creature) {
            for (var at = thing.transform; at.gameObject != creature; at = at.parent) {
                if (OwnCreatures.Has(at.gameObject) ||
                    !_player && PlayerTargetRegistry.IsHeroLikeObject(at.gameObject)) {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Lets the creature go on as it was. Where a blow or a word took one of its state machines into another state
        /// meanwhile, what that set its bodies moving at was taken by the hold, and they go on from standing, not at
        /// their speed from before, as a creature knocked back by a blow did (review of 273a6e7). The player goes on
        /// at their speed from before all the same, as their own code, not their state machines, moves them, and sets
        /// it anew at once where it moves them otherwise now (review of ad34caa0: the game's own end of a clash, which
        /// does not wait for the hold, cancels their attack, and they lost the speed of a jump or a fall).
        /// </summary>
        public void LetGo() {
            var stepped = !_player && _machines.Exists(each =>
                each.Machine.ActiveState != each.State || each.State != null && each.State.RealStartTime != each.Entered
            );
            foreach (var (machine, _, _) in _machines) {
                machine.ManualUpdate = false;
            }

            foreach (var runner in _runners) {
                if (runner != null) {
                    runner.enabled = true;
                }
            }

            foreach (var clip in _clips) {
                if (clip != null) {
                    clip.Resume();
                }
            }

            foreach (var (body, speed, turn, held) in _bodies) {
                if (body != null) {
                    body.constraints = held;
                    if (!stepped) {
                        body.linearVelocity = speed;
                        body.angularVelocity = turn;
                    }
                }
            }

            foreach (var tweened in _tweened) {
                if (tweened != null) {
                    iTween.Resume(tweened);
                }
            }
        }
    }

    /// <summary>
    /// Whether the game stands still now for a parry of this game's player: its silk skill that parries an attack
    /// (Cross Stitch) stands it still as the state machine of the hero's silk skills goes to its clash.
    /// </summary>
    private static bool IsLocalParry() {
        var hero = HeroController.SilentInstance;
        return hero != null && hero.silkSpecialFSM != null &&
               FsmExecutionStack.ExecutingFsm == hero.silkSpecialFSM.Fsm &&
               hero.silkSpecialFSM.ActiveStateName == ParryClashState;
    }

    /// <summary>
    /// Hook for DamageHero.TryClashTinkCollider, which works out a clash of the needle of this game's player with an
    /// attack of a creature: the moment that it stands the game still for stops the attack's creature and the player
    /// (see <see cref="StoppedBy"/>). The attacks of the characters of other players never clash here, as their copies
    /// do not parry (DamageAnimationEffect.FixRemoteAttack).
    /// </summary>
    private static void OnClashTink(Action<DamageHero, Collider2D> orig, DamageHero self, Collider2D collider) {
        _clashWith = self.gameObject;
        try {
            orig(self, collider);
        } finally {
            _clashWith = null;
        }
    }

    /// <summary>
    /// Hook for HeroController.CheckParry, which works out whether this game's player parries an attack that reaches
    /// them: a parry stops the attack's creature and the player (see <see cref="StoppedBy"/>).
    /// </summary>
    private static void OnCheckParry(
        Action<HeroController, DamageHero?> orig,
        HeroController self,
        DamageHero? attack
    ) {
        _parried = attack != null ? attack.gameObject : null;
        try {
            orig(self, attack);
        } finally {
            _parried = null;
        }
    }

    /// <summary>
    /// Hook for HeroController.TakeDamage, which parries what hurts this game's player too where they parry: a parry
    /// stops the creature of what hurt them and the player (see <see cref="StoppedBy"/>).
    /// </summary>
    private static void OnHeroTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self,
        GameObject go,
        CollisionSide damageSide,
        int damageAmount,
        HazardType hazardType,
        DamagePropertyFlags damagePropertyFlags,
        bool playWoundAudio
    ) {
        _parried = go;
        try {
            orig(self, go, damageSide, damageAmount, hazardType, damagePropertyFlags, playWoundAudio);
        } finally {
            _parried = null;
        }
    }

    /// <summary>
    /// Hook for WitchBindEffects.OnDamagedEnemyHealthManager, which hears of a creature that a blow of the bind of this
    /// game's player with the Witch crest struck, right before the moment that the blow stands the game still for: that
    /// moment stops the creature and the player (see <see cref="StoppedBy"/>).
    /// </summary>
    private static void OnBindDamaged(
        Action<WitchBindEffects, HealthManager?> orig,
        WitchBindEffects self,
        HealthManager? struck
    ) {
        _bound = struck != null ? struck.gameObject : null;
        orig(self, struck);
    }

    /// <summary>
    /// Tells every other member in the room of a moment that stops a creature and this game's player, set off by them
    /// in a way that no other game plays (see <see cref="StoppedBy"/>): theirs stops it too as they hear it, for as
    /// long, and the figure of this game's player (see <see cref="FreezeAsTold"/>). The creature that stops.
    /// </summary>
    private GameObject TellStill(string what, GameObject thing, FreezeMomentTypes type) {
        var creature = CreatureOf(thing);
        if (TryGetPlace(creature, out var scene, out var path) && SendToRoomMembers(new CoopHitUpdate {
                Kind = CoopHitKind.Freeze, Scene = scene, Path = path, Responder = what, Index = (byte) type
            })) {
            Logger.Info(
                $"[Strikes] {scene}: the {what} of the local player stands '{path}' still, as told to the room"
            );
        }

        return creature;
    }

    /// <summary>
    /// Stops a creature for a moment that stopped it in the game of another member in this room, set off by their
    /// player in a way that no other game plays (see <see cref="TellStill"/>), from when the word comes, for as long as
    /// there, and the clips of the figure of that player with it (see <see cref="FigureStandStill"/>).
    /// </summary>
    private static void FreezeAsTold(CoopHitUpdate update, GameObject? figure) {
        var type = (FreezeMomentTypes) update.Index;
        if (FindPlace(update) is not { } found) {
            Logger.Info(
                $"[Strikes] {update.Scene}: the {update.Responder} of player {update.PlayerId} stands " +
                $"'{update.Path}' still, which is not here ({type})"
            );
            return;
        }

        var creature = CreatureOf(found);
        Logger.Info(
            $"[Strikes] {update.Scene}: the {update.Responder} of player {update.PlayerId} stands '{creature.name}' " +
            $"still here too, with {(figure != null ? $"the figure '{figure.name}'" : "no figure here")} ({type})"
        );
        _stopping = creature;
        _stoppingFigure = figure;
        try {
            global::GameManager.instance.FreezeMoment(type, null);
        } finally {
            _stopping = null;
            _stoppingFigure = null;
        }
    }

    /// <summary>
    /// IL hook on the routine of the local hero's recoil from a hurt (HeroController.StartRecoil), which has the moment
    /// that it stands the game still for go through <see cref="HurtMoment"/>.
    /// </summary>
    private void RecoilThroughHurtMoment(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(
                MoveType.Before,
                i => i.MatchCallvirt(typeof(global::GameManager), nameof(global::GameManager.FreezeMoment))
            );
            c.Remove();
            c.EmitDelegate<Func<global::GameManager, float, float, float, float, Action?, IEnumerator>>(HurtMoment);
        } catch (Exception e) {
            Logger.Error($"Could not change the routine of the hero's recoil from a hurt:\n{e}");
        }
    }

    /// <summary>
    /// The moment that a hurt of the local player stands the game still for, which the recoil waits out before the
    /// player is thrown back: while others play the save with them, half as long as alone, about 0.1 s. It stands only
    /// the game of the player who was hurt still, and leaves its creatures that much behind those of the others (the
    /// lace went on its guard 0.22 s later in the user's game than in Luminary's at 22:22:56 of 12-03, 0.13 s of it by
    /// the user's hurt, of a whole moment). With none at all, a hurt felt much worse (USER 12-04 "尝试一下把挨打停顿关了
    /// 呢", then 12-05 "这个受击停顿完全取消掉不行，手感会差很多，建议减半"). The recoil gives it nothing to call at its
    /// end. The times are halved where every moment that goes half as long gets them (see
    /// <see cref="OnFreezeMomentTimes"/>).
    /// </summary>
    private IEnumerator HurtMoment(
        global::GameManager gm,
        float rampDownTime,
        float waitTime,
        float rampUpTime,
        float targetSpeed,
        Action? onFinish
    ) {
        if (!HasMembers) {
            return gm.FreezeMoment(rampDownTime, waitTime, rampUpTime, targetSpeed, onFinish);
        }

        _halfMoment = true;
        try {
            return gm.FreezeMoment(rampDownTime, waitTime, rampUpTime, targetSpeed, onFinish);
        } finally {
            _halfMoment = false;
        }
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

        IHitResponder.HitResponse response;
        _struck = (responder as Component)?.gameObject;
        try {
            response = MakeDamagerHit(responder, hit, damager);
        } finally {
            _struck = null;
        }

        // Whatever took the hit, a block too. A copy of another player's attack counts as it reaches the creature,
        // although the creature takes their hit as a replay of it rather than from the copy (see MakeDamagerHit)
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

        // A person in a talk with a player is busy, and no blow moves them (see BusyPeople)
        if (responder is Component taker and not HealthManager && BusyPeople.IsBusy(taker)) {
            Logger.Info(
                $"[Busy] A blow on '{ScenePath.Get(taker.transform)}' is let go of: they are in a talk with a player"
            );
            return IHitResponder.Response.None;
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

            // A blow by no player on a creature that every game runs by itself, of a thing of the room, a hazard or
            // another creature: the scene host's game alone takes it, for every game, whose creatures take it as it
            // went there (see TakeByNoPlayer), and a game that follows takes none of its own, neither the hurt nor what
            // the creature does at it, while what struck it goes on as the game has it (see AnswerUntaken; USER 12-16
            // "要么就都以房主那边为准，房主那边被场景物体打到了才算打到了"). Before,
            // the scene host's game told the others what it took off, and every game played its own hurt and what its
            // creature did at it, so that where one game's creature was struck alone, they showed in that game alone:
            // the shell of a dead bomber burst on the cannon pirate in her game, and not in the user's, the scene
            // host's (both logs of 12-12, 20:41:51.179 in hers)
            if (!own && responder is HealthManager health) {
                switch (TakesByNoPlayer(health)) {
                    case true:
                        var taken = TakeByNoPlayer(health, hit, false, () => responder.Hit(hit));
                        NoteCounter(component.gameObject);
                        return taken;
                    case false:
                        if (TryGetPlace(component.gameObject, out var struckScene, out var struckPath)) {
                            NoteTraffic(
                                struckScene, struckPath,
                                $"struck here by '{damager.name}', no player's, which the scene host's game alone takes"
                            );
                        }

                        return AnswerUntaken(health, hit);
                }
            }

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
            NoteCounter(component.gameObject);
            if (update != null && answered && _netClient.IsConnected) {
                update.Uncounted = breakable != null && breakable.isBroken == wasBroken &&
                    breakable.hitsLeft == hitsLeft;
                update.Blocked = responder is HealthManager &&
                                 response.response == IHitResponder.Response.Invincible;
                update.Immune = !update.Blocked && nailGuarded;
                loss.WriteTo(update);
                update.Hit = AppendRolls(update.Hit, dice, hitName ?? "", seeds);
                update.Strike = LocalStrikeNumber;
                SendBlow(update, component);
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

        // Nor one that each player has to themselves, like a fly to bounce off: the partner's is in their game, and
        // nothing of what they do to it shows here
        if (isRemote && responder is Component personal && PersonalPlaces.Contains(personal.gameObject)) {
            return IHitResponder.Response.None;
        }

        SayWhatWasHit(responder, hit, isRemote);

        // Anything else takes the hit as usual, and a copy of the partner's attack pays this game's player nothing
        var outer = _isMakingRemoteHit;
        _isMakingRemoteHit = isRemote;
        try {
            return responder.Hit(hit);
        } finally {
            _isMakingRemoteHit = outer;
        }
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
    /// it from the game of the player who struck, and every other game from the scene host's (see SendBlow). The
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
    /// hit named takes the new name, and so does one that rolls under the visit of its room from its start (see
    /// CoopSave.RoomVisits), whose rolls before the hit each game may have made more or fewer of.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="hitName">The name of the hit or touch.</param>
    /// <param name="seeds">For a hit or touch of the local player's: where the seeds rolled here for the object go,
    /// to go with it (see SharedDice.RollByName). Null for a replay.</param>
    private static void RollByHitName(GameObject gameObject, string hitName, NamedSeeds? seeds) {
        if (ThrownThings.Count > 0 && ThrownThings.IsThrown(gameObject) ||
            SharedDice.NameOf(gameObject) is { } name && !name.StartsWith(HitNameStart, StringComparison.Ordinal) &&
            !name.StartsWith(OwnCreatures.RoomNameStart, StringComparison.Ordinal)) {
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
    /// Writes down a hit on something that is none of the kinds whose hits are carried over.
    ///
    /// For the things that can be hit alone and cannot be hit together. Such an object is not turned away anywhere
    /// here and the hit is handed straight to it, so if it never reacts, either the hit never reached this at all -
    /// and the swing is being stopped somewhere before it - or it reached it and the object refused it for a reason
    /// of its own. Those are very different faults and nothing currently tells them apart.
    /// </summary>
    /// <param name="responder">What is being hit.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="isRemote">Whether this is a copy of the partner's swing.</param>
    private static void SayWhatWasHit(IHitResponder responder, HitInstance hit, bool isRemote) {
        if (responder is not Component component) {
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
    /// Hook for the step of physics of <see cref="RecoilEnemiesToRadius"/>, which moves the enemies in its reach to a
    /// ring around it, pushing out those inside and drawing in those just outside, like the storm of a silk skill does
    /// around the player. An enemy that is gone while it is held, destroyed without ever leaving the reach, is let go
    /// of first. The game's own step stops at the first one that is gone, so every enemy after it went unmoved for as
    /// long as the pull lasted, every step throwing.
    /// </summary>
    private void OnPullEnemies(Action<RecoilEnemiesToRadius> orig, RecoilEnemiesToRadius self) {
        try {
            self.enemies.RemoveAll(enemy =>
                enemy.Obj == null || enemy.Transform == null || enemy.Collider == null || enemy.Recoil == null
            );
        } catch (Exception e) {
            if (!_pullFailed) {
                _pullFailed = true;
                Logger.Error($"Could not look at what a pull holds:\n{e}");
            }
        }

        orig(self);
    }

    /// <summary>
    /// Hook for <see cref="PlayMakerFSM.SendEvent(string)"/>. While a tink of the local player's hit tells a state
    /// machine of the room (see <see cref="HitRoomTink"/>), what it tells is told and written down with what it rolled,
    /// to go to the partner.
    /// </summary>
    private void OnFsmSendEvent(Action<PlayMakerFSM, string> orig, PlayMakerFSM self, string eventName) {
        // Told here as usual, and written down with the dice it rolled, for the partner's game to be told the same with
        // the same dice. An event that leads nowhere from where the state machine is does nothing. What the state
        // machine tells itself on the way follows from this over there by itself, but what it judges of the local
        // player on the way, like which side of it they stand on, is judged here: the way it takes is written down as
        // for a sign (see WalkOwnSign), and the partner's game goes the same way, where it judged its own player. A cart
        // of the pirates struck from above rolled off to the side that the player of each game stood on (USER 12-20
        // "这个可以滑动的炮台不是很同步")
        if (ReferenceEquals(self, _toldByTink) && Answers(self, eventName)) {
            var told = _toldByTink;
            _toldByTink = null;
            var recording = _signRecording == null && _tinkWayKept ? new SignRecording() : null;
            if (recording != null) {
                _signRecording = recording;
            }

            try {
                var dice = SharedDice.Record(SendEventCall(orig, self, eventName));
                var way = recording != null && recording.Ways.TryGetValue(self.Fsm, out var taken) ? taken : null;
                _toldRoom.Add((eventName, dice, way));
            } finally {
                _toldByTink = told;
                if (recording != null) {
                    _signRecording = null;
                }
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
        // A thing that a creature threw goes after the player who struck it, and goes by its name as they struck: what
        // the tink tells it can put it back into the pool, which takes its name off it. The tink is a strike of this
        // game's player, to what it tells too (see IsMakingLocalStrike)
        using var strike = new LocalStrike(true);
        var turned = TurnThrownToLocalPlayer(tink.gameObject, out var before);
        var thrownPath = turned != null ? ThrownThings.PathOf(told.gameObject) : null;

        _toldByTink = told;
        _tinkWayKept = turned == null && !ThrownThings.TryGetMark(told.gameObject, out _);
        _toldRoom.Clear();
        var from = told.Fsm.ActiveStateName;

        IHitResponder.HitResponse response;
        try {
            response = HitAsLocal(tink, hit);
        } finally {
            _toldByTink = null;
            _tinkWayKept = false;
        }

        // Where it stood as the first of the ways that sets it rolling began, which it rolls from in every game
        var place = _toldRoom.Select(each => each.Way).FirstOrDefault(way => way != null && SetsItsBodyGoing(way))
            ?.Place;

        try {
            if (_toldRoom.Count == 0) {
                TurnThrownBack(turned, before);
            } else if (CreateEventsUpdate(told, _toldRoom, from, thrownPath, place) is { } update &&
                       _netClient.IsConnected) {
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
        TurnThrownToStriker(target, update);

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
    /// <param name="from">The state that it was told them in, which a state machine a moment behind in another game
    /// waits for (see <see cref="ComesToTake"/>).</param>
    /// <param name="thrownPath">For a state machine of a thing that a creature threw, its path as it was before it
    /// was told them (see <see cref="ThrownThings.PathOf(GameObject)"/>), which they can take away.</param>
    /// <param name="place">For a thing that rolls by itself once it is set going, where it stood as it was told them
    /// (see <see cref="RollingPlace"/>), or null.</param>
    /// <returns>The update, or null if no member is in the scene or the object can't be found by others.</returns>
    private CoopHitUpdate? CreateEventsUpdate(
        PlayMakerFSM fsm,
        List<(string EventName, int[] Dice, SignWay? Way)> events,
        string from,
        string? thrownPath,
        Vector2? place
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

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) events.Count);
        foreach (var (eventName, dice, _) in events) {
            writer.Write(eventName);
            SharedDice.Write(writer, dice);
        }

        writer.Write(from);

        // The way that each took it in the same breath, which the partner's game goes (see ReplayObjectEvents), and
        // where it stood
        foreach (var (_, _, way) in events) {
            var steps = way != null && way.States.Count <= MaxSignWaySteps ? way.States.Count : 0;
            writer.Write((byte) steps);
            for (var i = 0; i < steps; i++) {
                writer.Write(way!.States[i].Name);
                writer.Write(way.LeftAt[i] is >= 0 and < LeftByTelling ? (byte) way.LeftAt[i] : LeftByTelling);
            }
        }

        writer.Write(place.HasValue);
        if (place is { } at) {
            writer.Write(at.x);
            writer.Write(at.y);
        }

        writer.Flush();

        return new CoopHitUpdate {
            Kind = CoopHitKind.ObjectEvents,
            Scene = scene,
            Path = path,
            Responder = MachineKeys.Of(fsm),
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

        var told = MachineKeys.Find(target, update.Responder);
        if (told == null) {
            NotReplayed(update, "events", "the object has no such state machine here");
            return;
        }

        if (!told.isActiveAndEnabled || !IsRoomObject(told)) {
            NotReplayed(update, "events", "the state machine is switched off or not a part of the room here");
            return;
        }

        ToldEvents toldThere;
        try {
            toldThere = ReadEvents(update);
        } catch (IOException) {
            Logger.Warn($"Could not read the events the partner's game told {update.Path}");
            return;
        }

        var (events, fromThere) = toldThere;

        // One on a state machine a moment behind on its way to the state that theirs took it in waits for it (see
        // ComesToTake), and so does one that comes while another for the same thing waits, behind it (review of
        // dd88369)
        if (waited == null && (WaitsForAMove?.Invoke(target) == true || IsHeld(target) ||
                               ComesToTake(told, fromThere, state => EventsWay(told.Fsm, state, events)))) {
            _heldReplays.Add((update, target, Time.unscaledTime));
            return;
        }

        TurnThrownToStriker(target, update);
        if (toldThere.Place is { } place && told.Fsm.ActiveState is { } now &&
            EventsWay(told.Fsm, now, events) != null) {
            PutRolling(told.gameObject, place, "strike");
        }

        // Each goes the way it took theirs in the same breath, step by step as a sign's does, where something of it
        // judges a player (see OnFsmSendEvent and WalkSignHere)
        var answered = false;
        var decided = 0;
        _isReplaying = true;
        ReplayedStriker = update.PlayerId;
        ReplayedStrikeNumber = update.Strike;
        try {
            _gamePatcher.RunAsRemoteHit(() => {
                for (var i = 0; i < events.Count; i++) {
                    var (eventName, dice) = events[i];
                    answered |= Answers(told, eventName);
                    var walk = i < toldThere.Ways.Count ? EventWalk(told.Fsm, eventName, toldThere.Ways[i]) : null;
                    if (walk != null) {
                        _signWalks[told.Fsm] = walk;
                    }

                    try {
                        SharedDice.Throw(dice, () => TellAndWalk(told, eventName, walk));
                    } finally {
                        if (walk != null) {
                            _signWalks.Remove(told.Fsm);
                            decided += walk.Redirected;
                        }
                    }
                }
            });
        } catch (Exception e) {
            Logger.Warn($"Could not replay the events the partner's game told {update.Path}:\n{e}");
            return;
        } finally {
            _isReplaying = false;
        }

        NoteReplayed(update, "events", answered, decided > 0 ? $"{decided} way(s) decided as there" : null);
        ReplayedStrike?.Invoke(target, update.PlayerId, update.Strike);
    }

    /// <summary>
    /// Reads the events that a state machine of the room was told in another game, each with the dice as it was told
    /// there, and the state that it was told them in (see <see cref="CreateEventsUpdate"/>).
    /// </summary>
    private static ToldEvents ReadEvents(CoopHitUpdate update) {
        var told = new ToldEvents();
        using var reader = new BinaryReader(new MemoryStream(update.Hit));
        var count = reader.ReadByte();
        for (var i = 0; i < count; i++) {
            var eventName = reader.ReadString();
            told.Events.Add((eventName, SharedDice.Read(reader) ?? []));
        }

        told.From = reader.ReadString();
        for (var i = 0; i < count; i++) {
            var states = new string[reader.ReadByte()];
            var leftAt = new int[states.Length];
            for (var j = 0; j < states.Length; j++) {
                states[j] = reader.ReadString();
                var at = reader.ReadByte();
                leftAt[j] = at == LeftByTelling ? -1 : at;
            }

            told.Ways.Add((states, leftAt));
        }

        if (reader.ReadBoolean()) {
            told.Place = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        }

        return told;
    }

    /// <summary>
    /// Tells a state machine of the room an event of the partner's tink, and has it go on the way that it took theirs,
    /// if one came (see <see cref="EventWalk"/>): the event itself first, as the game tells it, which something here may
    /// turn down, and then on the way from wherever the state machine stops on it, as a sign's way goes (see Walk),
    /// once the event took it onto the way.
    /// </summary>
    private static void TellAndWalk(PlayMakerFSM told, string eventName, SignWalk? walk) {
        told.SendEvent(eventName);
        if (walk is { At: > 0 }) {
            Walk(walk);
        }
    }

    /// <summary>
    /// Whether a way that a state machine of the room took sets its body going: a state of it sets how fast its own
    /// object goes, or pushes it, as the cart of the pirates is sent rolling (see <see cref="RollingPlace"/>). A
    /// character that turns round to greet a sign, which walks by itself in each game, is not put where it stood there.
    /// </summary>
    private static bool SetsItsBodyGoing(SignWay way) {
        var body = way.Fsm.GameObject;
        return way.States.Exists(
            state => Array.Exists(state.Actions, action => action.Enabled && SetsGoing(action, body))
        );
    }

    /// <summary>
    /// Whether an action sets how fast an object goes, or pushes it: one of the kinds that set a velocity or add a
    /// force, given that object.
    /// </summary>
    private static bool SetsGoing(FsmStateAction action, GameObject body) {
        var name = action.GetType().Name;
        if (name.StartsWith("Get", StringComparison.Ordinal) ||
            !name.Contains("Velocity") && !name.Contains("Force")) {
            return false;
        }

        foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            if (field.FieldType == typeof(FsmOwnerDefault) && field.GetValue(action) is FsmOwnerDefault given &&
                action.Fsm.GetOwnerDefaultTarget(given) == body) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The walk that a state machine goes as it is told an event of the partner's tink, the way it took theirs (see
    /// <see cref="ToldEvents.Ways"/>), or null if no way came, if the event takes this one elsewhere from where it is,
    /// which goes its own way then as before, if this one has no such state, or if another walk takes it already.
    /// </summary>
    private SignWalk? EventWalk(Fsm fsm, string eventName, (string[] States, int[] LeftAt) way) {
        if (way.States.Length == 0 || _signWalks.ContainsKey(fsm) || fsm.ActiveState is not { } from ||
            TakenOn(fsm, from, eventName)?.ToState != way.States[0]) {
            return null;
        }

        var states = new FsmState[way.States.Length];
        for (var i = 0; i < states.Length; i++) {
            if (fsm.GetState(way.States[i]) is not { } state) {
                return null;
            }

            states[i] = state;
        }

        return new SignWalk(fsm, states, way.LeftAt);
    }

    /// <summary>
    /// The events that a state machine of the room was told in the partner's game, as <see cref="ReadEvents"/> reads
    /// them (see <see cref="CreateEventsUpdate"/>).
    /// </summary>
    private sealed class ToldEvents {
        /// <summary>
        /// Each event, with the dice as it was told.
        /// </summary>
        public List<(string EventName, int[] Dice)> Events { get; } = [];

        /// <summary>
        /// The state it was told them in.
        /// </summary>
        public string From { get; set; } = "";

        /// <summary>
        /// For each event, the states it went to in the same breath and the action of the state before that it left
        /// that state at, or -1 (see <see cref="SignWay"/>); none for one whose way was not written down.
        /// </summary>
        public List<(string[] States, int[] LeftAt)> Ways { get; } = [];

        /// <summary>
        /// For a thing that rolls by itself once it is set going, where it stood (see <see cref="RollingPlace"/>).
        /// </summary>
        public Vector2? Place { get; set; }

        public void Deconstruct(out List<(string EventName, int[] Dice)> events, out string from) {
            events = Events;
            from = From;
        }
    }

    /// <summary>
    /// Where a thing of the room stands that a strike sets rolling or sliding by itself, which it does from there in
    /// every game, as a cart of the pirates does when it is struck: one with a body of its own that the physics moves,
    /// not a creature, which goes as every game runs it, nor one held on a joint, like a lantern on its chain, which
    /// swings back to where its joint holds it. Null for anything else. It is put there only where the way that the
    /// strike took it sets its body going (see <see cref="SetsItsBodyGoing"/>).
    /// </summary>
    /// <param name="thing">The thing that the strike tells.</param>
    private static Vector2? RollingPlace(GameObject thing) {
        return thing.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic &&
               body.simulated && !thing.TryGetComponent<Joint2D>(out _) &&
               thing.GetComponentInParent<HealthManager>() == null
            ? body.position
            : null;
    }

    /// <summary>
    /// Puts a thing that rolls by itself once it is set going where it stood in the partner's game as their strike or
    /// bump set it going, so that it rolls from there here too: each game rolled its own from where it stood there,
    /// and after a few strikes the carts of the two games stood apart (USER 12-20 "这个可以滑动的炮台不是很同步"). Only
    /// as it is set going, however near, as a creature is put as it makes a move.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="place">Where it stood there.</param>
    /// <param name="by">What set it going there, for the log.</param>
    private static void PutRolling(GameObject thing, Vector2 place, string by) {
        if (RollingPlace(thing) is not { } here || !thing.TryGetComponent<Rigidbody2D>(out var body)) {
            return;
        }

        body.position = place;
        var position = thing.transform.position;
        thing.transform.position = new Vector3(place.x, place.y, position.z);
        Logger.Info(
            $"[Strikes] '{thing.name}' is put where it stood in the game of the player whose {by} set it going, " +
            $"{Vector2.Distance(here, place):F2} away"
        );
    }

    /// <summary>
    /// The way by which the first of some events that a state machine is told takes it on from a state, or null where
    /// none does (see <see cref="ComesToTake"/>).
    /// </summary>
    private static FsmTransition? EventsWay(Fsm fsm, FsmState state, List<(string EventName, int[] Dice)> events) {
        foreach (var (eventName, _) in events) {
            if (TakenOn(fsm, state, eventName) is { } way) {
                return way;
            }
        }

        return null;
    }

    /// <summary>
    /// The figure of a player in this room that creatures go after, or null if they have none here.
    /// </summary>
    /// <param name="playerId">The ID of the player.</param>
    private GameObject? FigureOf(ushort playerId) {
        return _playerData.TryGetValue(playerId, out var player) && player.PlayerObject is { } figure &&
               PlayerTargetRegistry.GetTrackedPlayers().Contains(figure)
            ? figure
            : null;
    }

    /// <summary>
    /// The tags of damage of the game by their name, as found (see <see cref="FindTag"/>), with null for a name that
    /// names none.
    /// </summary>
    private static readonly Dictionary<string, DamageTag?> TagsByName = new();

    /// <summary>
    /// How often a tag that is on an enemy already goes to the members as it is put on again, at most, in seconds.
    /// </summary>
    private const float TagAgainInterval = 0.5f;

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
            Hit = WriteHit(hit, component)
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
        TurnThrownToStriker(target, update);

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
              "the object to take it"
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
        for (var current = component.transform; !countsWhenSpawned && current != null; current = current.parent) {
            if (current.name.Contains("(Clone)")) {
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
    private static void WriteRanges(BinaryWriter writer, GameObject target) {
        var ranges = GetRanges(target);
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
    /// <param name="struck">What it struck.</param>
    private static byte[] WriteHit(HitInstance hit, Component struck) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        var creature = OwnCreatures.Owning(struck.gameObject);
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
        writer.Write(hit.IgnoreBlock);

        var hero = creature != null ? HeroController.SilentInstance : null;
        writer.Write(hero != null);
        if (hero != null) {
            var beside = hero.transform.position - creature!.transform.position;
            writer.Write(beside.x);
            writer.Write(beside.y);
        }

        WriteRanges(writer, struck.gameObject);

        writer.Flush();
        return stream.ToArray();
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
            hit.IgnoreBlock = reader.ReadBoolean();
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
