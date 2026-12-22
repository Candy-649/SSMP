using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects.SilkSkills;
using SSMP.Game.Client.Entity.Action;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The things that creatures throw, which every game knows by the same name (see <see cref="ThrownThings"/>). This part
/// names them as they come out of the pool, rolls their bounces by their names, and sends what the local player does to
/// them to the others like what they do to an object of the room, under the thing's name rather than its place: a
/// strike, a touch of their attack, a touch of their body and a hurt. Its twin takes each where it is, and the thing
/// goes after that player from then on. What a thing does in a replay of the partner's never works on this game's own
/// player (see <see cref="OnThrownTransition"/>).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Binding flags for the static methods that are hooked.
    /// </summary>
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// How many states a thrown thing goes through by itself after a replay of the partner's takes it into one, as far
    /// as they are looked through for what works on this game's player (see <see cref="WorksOnThePlayerFrom"/>).
    /// </summary>
    private const int MaxStatesLookedThrough = 8;

    /// <summary>
    /// The fields of each kind of action that hold a text, by kind, which are looked through for one that names the
    /// player's controller (see <see cref="NamesThePlayer"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> TextFields = new();

    /// <summary>
    /// The states of thrown things that a replay of the partner's was kept out of, by the thing and the state, each
    /// written down once.
    /// </summary>
    private static readonly HashSet<string> KeptOutOfStates = [];

    /// <summary>
    /// The state in which the replay that goes on now found each state machine of a thrown thing (see
    /// <see cref="StruckIn"/>).
    /// </summary>
    private static readonly Dictionary<Fsm, FsmState?> StruckStates = new();

    /// <summary>
    /// Whether naming a thrown thing or sending what happened to one threw, which is only logged once.
    /// </summary>
    private bool _thrownFailed;

    /// <summary>
    /// How long a strike of another player on a thing that a creature threw waits here at most for the thing, which the
    /// creature here has not thrown yet, in seconds (see <see cref="_earlyThingStrikes"/>).
    /// </summary>
    private const float EarlyThingTime = 1f;

    /// <summary>
    /// The strikes of other players on things that creatures threw, which came before the creature here threw the
    /// thing, in the order they came, with when each came and the frame in which its thing was first seen out here, or
    /// -1: in a game a moment behind, the bubbles that her tool popped as they came out were still to come, the strikes
    /// on all 15 were dropped, and they stayed whole there (12-01 22:11:29; USER 12-04 "123去修", to "这一下先留 1 秒左
    /// 右，泡泡出来了再算到它身上").
    /// </summary>
    private readonly List<(CoopHitUpdate Update, float Since, int OutAt)> _earlyThingStrikes = [];

    /// <summary>
    /// The spawn method of the pool that all others end in.
    /// </summary>
    private delegate GameObject PoolSpawn(
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    );

    /// <summary>
    /// Registers the hooks that name thrown things, roll their bounces, send what hurts the local player and keep
    /// replays from working on the local player.
    /// </summary>
    private void RegisterThrownHooks() {
        ThrownThings.CodeOf = CodeOfPlayer;
        ThrownThings.FigureOf = FigureOfThrowTarget;
        ThrownThings.Forgetting = LetThrownCatchesGoOf;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += ThrownThings.ForgetSwitchedOff;

        _hooks.Add(
            typeof(ObjectPool).GetMethod(
                "Spawn",
                StaticFlags,
                null,
                [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)],
                null
            ),
            new Func<PoolSpawn, GameObject, Transform, Vector3, Quaternion, bool, GameObject>(OnPoolSpawn)
        );
        _hooks.Add(
            typeof(ObjectPool).GetMethod(
                "ActivateSpawningObject", StaticFlags, null, [typeof(GameObject), typeof(bool)], null
            ),
            new Action<Action<GameObject, bool>, GameObject, bool>(OnActivateSpawningObject)
        );
        _hooks.Add(
            typeof(ObjectBounce).GetMethod("OnCollisionEnter2D", InstanceFlags, null, [typeof(Collision2D)], null),
            new Action<Action<ObjectBounce, Collision2D>, ObjectBounce, Collision2D>(OnObjectBounce)
        );
        _hooks.Add(
            typeof(DamageHero).GetMethod("SendHeroDamagedEvent", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<DamageHero>, DamageHero>(OnSendHeroDamagedEvent)
        );
        _hooks.Add(
            GetTouchMethod(typeof(EnemyBullet), "OnTriggerEnter2D"),
            new Action<Action<EnemyBullet, Collider2D>, EnemyBullet, Collider2D>(OnBulletTouch)
        );
        _hooks.Add(
            GetTouchMethod(typeof(FireballProjectile), "OnTriggerEnter2D"),
            new Action<Action<FireballProjectile, Collider2D>, FireballProjectile, Collider2D>(OnRockTouch)
        );
        _hooks.Add(
            typeof(Fsm).GetMethod("DoTransition", InstanceFlags, null, [typeof(FsmTransition), typeof(bool)], null),
            new Func<Func<Fsm, FsmTransition, bool, bool>, Fsm, FsmTransition, bool, bool>(OnThrownTransition)
        );
    }

    /// <summary>
    /// Lets go of what <see cref="RegisterThrownHooks"/> set, apart from the hooks themselves.
    /// </summary>
    private void ForgetThrownThings() {
        ThrownThings.CodeOf = null;
        ThrownThings.FigureOf = null;
        ThrownThings.Forgetting = null;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= ThrownThings.ForgetSwitchedOff;
        LetThrownCatchesGo();
    }

    /// <summary>
    /// Hook for the spawn of the pool that all others end in, which has what comes out of it named if it is thrown (see
    /// <see cref="ExpectThrown"/>), or if it is a cluster or a blast of the local player's Rune Rage (see
    /// <see cref="RuneRolls"/>), whatever the two-player save.
    /// </summary>
    private GameObject OnPoolSpawn(
        PoolSpawn orig,
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    ) {
        IDisposable? runeNaming = null;
        IDisposable? naming = null;
        try {
            runeNaming = RuneRolls.ExpectSpawn(prefab);
            naming = ExpectThrown(prefab);
        } catch (Exception e) {
            if (!_thrownFailed) {
                _thrownFailed = true;
                Logger.Error($"Could not name what a creature threw:\n{e}");
            }
        }

        try {
            return orig(prefab, parent, position, rotation, stealActiveSpawned);
        } finally {
            naming?.Dispose();
            runeNaming?.Dispose();
        }
    }

    /// <summary>
    /// Has what comes out of the pool now named if it is thrown: by a named thrown thing, whose state machines run in
    /// every game alike, by a machine of the room, or by a creature, which every game runs by itself.
    /// </summary>
    /// <param name="prefab">What comes out of the pool.</param>
    /// <returns>What stops the naming once it is out, or null if it is not named.</returns>
    private IDisposable? ExpectThrown(GameObject? prefab) {
        if (prefab == null || !HasMembers) {
            return null;
        }

        var owner = FsmExecutionStack.ExecutingFsm?.GameObject;
        if (owner != null && ThrownThings.TryGetMark(owner, out var parent)) {
            return ThrownThings.CanBeThrown(prefab) ? ThrownThings.ExpectChild(parent, prefab) : null;
        }

        // Only what the action itself throws, as it starts: the action stays the last one of its state for as long as
        // the state lasts, and what else comes out of the pool meanwhile - the effect that a black thread puts on each
        // thing thrown, what the state spawns later - is not a part of the throw
        var action = FsmExecutionStack.ExecutingAction;
        var thrownPrefab = action switch {
            SpawnObjectFromGlobalPool spawn => spawn.gameObject?.Value,
            FlingObjectsFromGlobalPool fling => fling.gameObject?.Value,
            FlingObjectsFromGlobalPoolVel flingVel => flingVel.gameObject?.Value,
            SpawnRandomObjectsRadialV2 radial => radial.Prefab?.Value,
            _ => null
        };
        if (action == null || thrownPrefab == null || thrownPrefab != prefab || action.Finished ||
            !ThrownThings.CanBeThrown(prefab)) {
            return null;
        }

        // What a machine of the room that the scene host paces throws in a round of the host's, which every game names
        // after the round alike (CoopSave.PacedMachines): a fireball of a room lantern
        if (ThrownThings.RoundOf?.Invoke(action.Fsm) is { } round) {
            return ThrownThings.ExpectRoundThrow(round, prefab);
        }

        // What a creature that every game runs by itself throws is named alike in every game, each naming its own. It
        // goes after the player the creature goes after, which its own actions are pointed at, and otherwise after this
        // game's player
        if (SharedDice.NextOwnThrowKey(action) is not { } ownKey) {
            return null;
        }

        var hero = HeroController.SilentInstance;
        var ownCreature = Entity.OwnCreatures.Owning(action.Fsm.GameObject);
        var goesAfter = (ownCreature != null ? GamePatcher.TargetOf(ownCreature) : null) ??
                        (hero != null ? hero.gameObject : null);
        return ThrownThings.ExpectOwnThrow(ownKey, prefab, goesAfter);
    }

    /// <summary>
    /// Hook for the pool switching on what comes out of it, which gives a thrown thing its name first, so that the
    /// first rolls of its state machines go by it.
    /// </summary>
    private void OnActivateSpawningObject(Action<GameObject, bool> orig, GameObject gameObject, bool alreadyActive) {
        try {
            ThrownThings.OnActivating(gameObject);
            RuneRolls.OnActivating(gameObject);
        } catch (Exception e) {
            if (!_thrownFailed) {
                _thrownFailed = true;
                Logger.Error($"Could not name what a creature threw:\n{e}");
            }
        }

        orig(gameObject, alreadyActive);
    }

    /// <summary>
    /// Hook for a bounce of a thing that bounces off what it hits, which takes how high it bounces from the name of a
    /// thrown thing, or of a creature that every game runs by itself or of what hung under one (see
    /// SharedDice.RollForBounce), the same in every game.
    /// </summary>
    private static void OnObjectBounce(
        Action<ObjectBounce, Collision2D> orig,
        ObjectBounce self,
        Collision2D collision
    ) {
        if (ThrownThings.Count > 0 && ThrownThings.TryGetMark(self.gameObject, out var mark)) {
            ThrownThings.Rolling(mark.NextBounce(), () => orig(self, collision));
            return;
        }

        if (Entity.OwnCreatures.HasPlace(self.gameObject)) {
            SharedDice.RollForBounce(self.gameObject, () => orig(self, collision));
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Hook for a thing that hurt the local player being told of it, which for a thrown thing is sent to the others
    /// after, for their twin of it to be told the same (see <see cref="ReplayHurt"/>): a caltrop that hurt the player
    /// flies off in every game. The thing goes after the player it hurt from then on. A part of the room is told of it
    /// in every game in a way of its own (see <see cref="TellPartHurt"/>).
    /// </summary>
    private void OnSendHeroDamagedEvent(Action<DamageHero> orig, DamageHero self) {
        if (_isReplaying || !HasMembers) {
            orig(self);
            return;
        }

        if (ThrownThings.Count == 0 || !ThrownThings.TryGetMark(self.gameObject, out var mark)) {
            TellPartHurt(orig, self);
            return;
        }

        // Its name as it hurt the player: what it does on it can put it back into the pool, which takes its name off it
        var key = mark.Key;
        var index = Array.IndexOf(self.GetComponents<DamageHero>(), self);
        TurnThrownToLocalPlayer(self.gameObject, out _);

        orig(self);

        try {
            if (key == null || index is < 0 or > byte.MaxValue || !_netClient.IsConnected || !IsAnyMemberInRoom()) {
                return;
            }

            var update = new CoopHitUpdate {
                Kind = CoopHitKind.ObjectHurtPlayer,
                Scene = SceneManager.GetActiveScene().name,
                Path = ThrownThings.PathOf(key, mark, self.gameObject),
                Responder = nameof(DamageHero),
                Index = (byte) index
            };
            SendToRoomMembers(update);
            NoteTraffic(update.Scene, update.Path, "sent a hurt of the player");
        } catch (Exception e) {
            if (!_thrownFailed) {
                _thrownFailed = true;
                Logger.Error($"Could not send a hurt of the player by a thrown thing:\n{e}");
            }
        }
    }

    /// <summary>
    /// Tells the twin here of a thing that a creature threw that it hurt the partner's player, as their game told it:
    /// the same event to its state machine, the same that a script of it hears. A rock whose blast hurt them, its time
    /// up, bursts where it flies on here: the lava rock of a flyer of the docks burst in the air above Luminary in her
    /// game, and flew on to the ground here (the user's log of 11-29, 20:20:03.601). What it does on it to the player
    /// it hurt does not happen here (see <see cref="OnThrownTransition"/>). A part of the room takes a hurt in a way of
    /// its own (see <see cref="ReplayPartHurt"/>).
    /// </summary>
    private void ReplayHurt(CoopHitUpdate update) {
        if (!ThrownThings.IsPath(update.Path)) {
            ReplayPartHurt(update);
            return;
        }

        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "hurt", "the thing is not here");
            return;
        }

        var damagers = target.GetComponents<DamageHero>();
        if (update.Index >= damagers.Length) {
            NotReplayed(update, "hurt", $"the thing has only {damagers.Length} parts that hurt here");
            return;
        }

        var damager = damagers[update.Index];
        var rock = damager.isActiveAndEnabled ? null : damager.GetComponentInParent<FireballProjectile>();
        var fliesOn = rock != null && rock.isActive;
        if (!damager.isActiveAndEnabled && !fliesOn || !IsRoomObject(damager)) {
            NotReplayed(update, "hurt", "the part that hurt is switched off here");
            return;
        }

        TurnThrownToStriker(target, update);

        _isReplaying = true;
        try {
            if (fliesOn) {
                rock!.Break();
            } else {
                _gamePatcher.RunAsRemoteHit(damager.SendHeroDamagedEvent);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not replay a hurt of the partner by {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, "got a hurt of the partner, whose replay failed");
            return;
        } finally {
            EndReplay();
        }

        NoteTraffic(update.Scene, update.Path, "got a hurt of the partner, replayed");
    }

    /// <summary>
    /// Hooks for the scripts of the game's projectiles that burst as a player's hit box goes into them, which they tell
    /// by its tag, like the bullets, or by its layer, like the bombs of the docks, whether it hurts the player or not.
    /// One that a creature threw bursts so on the local player alone here, as the figure of another has no hit box, and
    /// that goes to the others, whose twin bursts too, where it is. Told as it hurt the player, as it was before, one
    /// that burst on a player who could not be hurt, as just after a hurt, flew on in the other games. Before that, the
    /// twin was only put where it hurt them, and flew on, or hung there and fell straight down (USER 11-14
    /// "它这个弹有时候碰到什么东西会垂直下去", "那其他用类似的投射物的呢"). The game's other projectile scripts look only at the
    /// ground they land on.
    /// </summary>
    private void OnBulletTouch(Action<EnemyBullet, Collider2D> orig, EnemyBullet self, Collider2D other) {
        if (ThrownThings.Count > 0 && FliesOn(self) && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else {
            orig(self, other);
        }
    }

    private void OnRockTouch(Action<FireballProjectile, Collider2D> orig, FireballProjectile self, Collider2D other) {
        if (ThrownThings.Count > 0 && FliesOn(self) && IsBodyTouchOnThrown(self, other, out var thrown)) {
            OnLocalTouchOfThrown(thrown, self, other, TouchCall(orig, self, other));
        } else {
            orig(self, other);
        }
    }

    /// <summary>
    /// Whether a projectile has not burst yet (see <see cref="OnBulletTouch"/>); no for anything else.
    /// </summary>
    private static bool FliesOn(Component projectile) {
        return projectile switch {
            EnemyBullet bullet => bullet.active,
            FireballProjectile rock => rock.isActive,
            _ => false
        };
    }

    /// <summary>
    /// Whether something touching an object is the body of the local player, rather than their attack, and the object
    /// a part of a named thrown thing, which then hears of it through <see cref="OnLocalTouchOfThrown"/>. Asked of
    /// every touch that is not an attack once something is named, so the cheap checks come first.
    /// </summary>
    /// <param name="receiver">The component that tells the object of the touch.</param>
    /// <param name="other">What touches the object.</param>
    /// <param name="mark">The mark of the thrown thing.</param>
    private bool IsBodyTouchOnThrown(Component receiver, Collider2D other, out ThrownMark mark) {
        mark = null!;
        return !_isReplaying && other.gameObject.layer != (int) PhysLayers.HERO_ATTACK &&
               IsLocalHeroPart(other.gameObject) && HasMembers &&
               ThrownThings.TryGetMark(receiver.gameObject, out mark);
    }

    /// <summary>
    /// Handles the local player's body touching a thing that a creature threw. A touch that the thing answered, as a
    /// state machine of it did or it burst, goes to the others like a touch of an attack, with what touched it - its
    /// name, kind and place - for their twin of it to be told of a touch of the same through the same component (see
    /// <see cref="ReplayTouch"/>). The update is made after the touch, which only answers now and then while the player
    /// stands on the thing, from its name as it was before it.
    /// </summary>
    /// <param name="mark">The mark of the thing.</param>
    /// <param name="receiver">The component that tells the thing of the touch.</param>
    /// <param name="body">The part of the player that touches it.</param>
    /// <param name="touch">Tells the thing of the touch.</param>
    /// <param name="callback">For a receiver that hears more than one kind of touch, which it was.</param>
    private void OnLocalTouchOfThrown(
        ThrownMark mark,
        Component receiver,
        Collider2D body,
        Action touch,
        string? callback = null
    ) {
        var key = mark.Key;
        var turned = TurnThrownToLocalPlayer(receiver.gameObject, out var before);
        var flew = FliesOn(receiver);
        int[] dice = [];
        if (!AnswersAttack(() => dice = SharedDice.Record(touch)) && (!flew || FliesOn(receiver))) {
            TurnThrownBack(turned, before);
            return;
        }

        if (key == null || !_netClient.IsConnected ||
            CreateTouchUpdate(receiver, body, ThrownThings.PathOf(key, mark, receiver.gameObject), callback) is
                not { } update) {
            return;
        }

        update.Hit = SharedDice.Append(update.Hit, dice);
        SendToRoomMembers(update);
        NoteTraffic(update.Scene, update.Path, $"sent a touch of the body through {update.Responder}");
    }

    /// <summary>
    /// Hook for a state machine going on from an event, which keeps a thing that a creature threw from going into a
    /// state on a replay of the partner's when that state, or one it goes on to by itself, works on the player. Such a
    /// state is about the player it touched or hurt, the partner, who has no character here: a catcher grabbed, a glob
    /// stuck to, a blob made sick this game's player, wherever they stood, for something the partner did. The thing
    /// stays as it is here, as it did before the partner's touches and hurts were sent at all: a catch of theirs plays
    /// here at the word of their game instead (see <see cref="WatchThrownCatches"/>, <see cref="WatchThrownHolds"/>).
    /// One that carries this game's player goes on as the game has it: what it does to the player in it is theirs,
    /// whoever strikes it. A thing that goes after a player by itself has its chase picked and paced by the scene
    /// host's game (see <see cref="ChaserTransition"/>).
    /// </summary>
    private bool OnThrownTransition(
        Func<Fsm, FsmTransition, bool, bool> orig,
        Fsm self,
        FsmTransition transition,
        bool isGlobal
    ) {
        ThrownMark? chaser = null;
        ChaserKind? chaserKind = null;
        try {
            if ((_isReplaying || _replayingDirection) && ThrownThings.Count > 0 && transition?.ToFsmState is { } to &&
                self.FsmComponent is { } fsm && fsm != null && ThrownThings.TryGetMark(fsm.gameObject, out var hit) &&
                hit != _carriedBy?.Thing && WorksOnThePlayerFrom(to, StruckIn(self)) is { } acting) {
                SayKeptOutOfState(fsm, to, acting);
                return false;
            }

            if (ThrownThings.Count > 0 && transition != null) {
                WatchThrownCatches(self, transition);
                WatchThrownHolds(self, transition, isGlobal);
            }

            if (ThrownThings.Count > 0 && transition != null && IsChaserTransition(self, out var mark, out var kind)) {
                chaser = mark;
                chaserKind = kind;
            }
        } catch (Exception e) {
            if (!_thrownFailed) {
                _thrownFailed = true;
                Logger.Error($"Could not look at where a thrown thing goes on a replay:\n{e}");
            }
        }

        return chaser != null && chaserKind != null
            ? ChaserTransition(orig, self, transition!, isGlobal, chaser, chaserKind)
            : orig(self, transition!, isGlobal);
    }

    /// <summary>
    /// The state in which what is replayed now found a state machine of a thrown thing, noted as it is first about to go
    /// on from there, until the replay ends (see <see cref="EndReplay"/>). A gull's spit that a weak blow of the partner's
    /// wobbled was kept from coming back out of the wobble into its flight, two states on, and hung in it for good: it
    /// touched nothing and nobody any more, and did not burst, as it did in their game (both of the two in both logs of
    /// 12-21, 20:36:01.857, 20:49:43.495).
    /// </summary>
    private static FsmState? StruckIn(Fsm fsm) {
        if (!StruckStates.TryGetValue(fsm, out var state)) {
            StruckStates[fsm] = state = fsm.ActiveState;
        }

        return state;
    }

    /// <summary>
    /// Ends the replay of what another player did, and with it what <see cref="StruckIn"/> noted for it.
    /// </summary>
    private static void EndReplay() {
        _isReplaying = false;
        StruckStates.Clear();
    }

    /// <summary>
    /// The first action that works on this game's player in a state, or in the states it goes on to by itself once
    /// it is finished, or null. The state that the replay found the thing in counts for nothing as it comes back to it,
    /// however many states it goes through first (see <see cref="StruckIn"/>), nor does what comes after a test there
    /// that sends it on at once: the spit of a gull flies in a state that also puts the player it carries at it, and
    /// bursts by way of one that lets that player go if it carries one, so that a partner's needle turned it aside in
    /// their game alone (the user's log of 12-12, 20:15:28.442).
    /// </summary>
    private static FsmStateAction? WorksOnThePlayerFrom(FsmState state, FsmState? struckIn) {
        var current = state;
        for (var i = 0; current != null && current != struckIn && i < MaxStatesLookedThrough; i++) {
            FsmTransition? on = null;
            foreach (var action in current.Actions) {
                if (action is not { Enabled: true }) {
                    continue;
                }

                if (WorksOnThePlayer(action)) {
                    return action;
                }

                if (action is BoolTest test && (test.boolVariable.Value ? test.isTrue : test.isFalse) is { } sent) {
                    on = Array.Find(current.Transitions, way => way.FsmEvent == sent);
                    if (on != null) {
                        break;
                    }
                }
            }

            current = (on ?? Array.Find(current.Transitions, next => next.EventName == "FINISHED"))?.ToFsmState;
        }

        return null;
    }

    /// <summary>
    /// Whether an action of a thrown thing works on, or goes by, this game's player: one that acts on the character or
    /// what it carries (FsmReader), one named for the player or that calls on its controller by name, a state
    /// machine run inside the state, and a message to everything that listens. A thing setting how much it hurts the
    /// player only sets something of its own.
    /// </summary>
    private static bool WorksOnThePlayer(FsmStateAction action) {
        var name = action.GetType().Name;
        if (name.StartsWith("SetDamageHero", StringComparison.Ordinal)) {
            return false;
        }

        return name.Contains("Hero") || action is RunFSM ||
               name.StartsWith("SendEventToRegister", StringComparison.Ordinal) || NamesThePlayer(action) ||
               FsmReader.WorksOnThePlayerCharacter(action);
    }

    /// <summary>
    /// Whether a text that an action is given names the player's controller, as a call of one of its methods does.
    /// </summary>
    private static bool NamesThePlayer(FsmStateAction action) {
        var type = action.GetType();
        if (!TextFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Public | BindingFlags.Instance),
                field => field.FieldType == typeof(FsmString)
            );
            TextFields[type] = fields;
        }

        foreach (var field in fields) {
            if (field.GetValue(action) is FsmString { Value: { } text } && text.Contains("Hero")) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Writes down once, for each thing and state, that a replay of the partner's was kept from taking a thrown thing
    /// into a state that works on the player.
    /// </summary>
    private static void SayKeptOutOfState(PlayMakerFSM fsm, FsmState state, FsmStateAction acting) {
        var thing = ThrownThings.TryGetMark(fsm.gameObject, out var mark) ? mark.name : fsm.name;
        if (KeptOutOfStates.Add($"{thing}/{fsm.FsmName}/{state.Name}")) {
            Logger.Info(
                $"[Thrown] Kept '{thing}' ({fsm.FsmName}) out of '{state.Name}' on a replay of the partner's: " +
                $"{acting.GetType().Name} there works on this game's player"
            );
        }
    }

    /// <summary>
    /// Has a thrown thing that the local player strikes or touches go after them, as it then does in the others' games,
    /// before it answers: what it does on it that aims at a player aims at them.
    /// </summary>
    /// <param name="target">The object struck or touched.</param>
    /// <param name="before">Whom the thing went after before, for one that took no notice.</param>
    /// <returns>The mark of the thing, or null if the object is no part of a named thrown thing.</returns>
    private static ThrownMark? TurnThrownToLocalPlayer(GameObject target, out GameObject? before) {
        before = null;
        if (ThrownThings.Count == 0 || !ThrownThings.TryGetMark(target, out var mark)) {
            return null;
        }

        before = mark.Target;
        var hero = HeroController.SilentInstance;
        var player = hero != null ? hero.gameObject : null;
        if (before != player) {
            ThrownThings.TurnTo(mark, player);
        }

        return mark;
    }

    /// <summary>
    /// Has a thrown thing that the local player struck or touched without it taking any notice go after whom it went
    /// after before, as it does in the others' games, which hear nothing of it. One that went back into the pool on
    /// the way goes after no one any more.
    /// </summary>
    /// <param name="turned">The mark that <see cref="TurnThrownToLocalPlayer"/> gave, or null.</param>
    /// <param name="before">Whom it went after before.</param>
    private static void TurnThrownBack(ThrownMark? turned, GameObject? before) {
        if (turned != null && turned.Key != null && turned.Target != before) {
            ThrownThings.TurnTo(turned, before);
        }
    }

    /// <summary>
    /// Has the twin here of a thing that a creature threw go after the figure of the partner who struck it, touched it
    /// or was hurt by it from now on, as it goes after them in their game.
    /// </summary>
    /// <param name="target">The object of the thing that the update is for.</param>
    /// <param name="update">The update of the partner.</param>
    private void TurnThrownToStriker(GameObject target, CoopHitUpdate update) {
        if (ThrownThings.IsPath(update.Path) && ThrownThings.TryGetMark(target, out var mark)) {
            ThrownThings.TurnTo(mark, FigureOf(update.PlayerId));
        }
    }

    /// <summary>
    /// The scene and path that find an object in the others' games: its place in the room, for a part of a thing that
    /// a creature threw its name (see <see cref="ThrownThings.PathOf(GameObject)"/>), and for a creature that every
    /// game runs by itself, or something of one, the name that it has in every game (see OwnCreatures.PathOf).
    /// </summary>
    /// <param name="target">The object.</param>
    /// <param name="scene">The scene.</param>
    /// <param name="path">The path.</param>
    /// <returns>Whether the object can be found by the others.</returns>
    private static bool TryGetPlace(GameObject target, out string scene, out string path) {
        if (ThrownThings.Count > 0 && ThrownThings.PathOf(target) is { } thrownPath) {
            scene = SceneManager.GetActiveScene().name;
            path = thrownPath;
            return true;
        }

        if (Entity.OwnCreatures.PathOf(target) is { } own) {
            (scene, path) = own;
            return true;
        }

        scene = target.scene.name;
        path = "";
        if (!target.scene.IsValid() || scene == "DontDestroyOnLoad") {
            return false;
        }

        path = ScenePath.Get(target.transform);
        return true;
    }

    /// <summary>
    /// Has a strike of another player on a thing that a creature threw wait for the thing, where the creature here has
    /// not thrown it yet, and one that comes while another on the same thing waits, behind it (see
    /// <see cref="_earlyThingStrikes"/>). A word of whom a thing goes after waits by itself (see
    /// <see cref="ApplyThrownChase"/>).
    /// </summary>
    /// <returns>Whether it waits.</returns>
    private bool WaitsForItsThing(CoopHitUpdate update) {
        if (update.Kind is CoopHitKind.EnemyTag or CoopHitKind.ObjectSignWalk or CoopHitKind.ThrownChase or
                CoopHitKind.Freeze ||
            !ThrownThings.IsPath(update.Path)) {
            return false;
        }

        // Behind another on any object of the same thing (review of 3b9d621)
        var thing = ThrownThings.ThingOf(update.Path);
        if (ThrownThings.Find(update.Path) != null &&
            !_earlyThingStrikes.Exists(waiting => ThrownThings.ThingOf(waiting.Update.Path) == thing)) {
            return false;
        }

        _earlyThingStrikes.Add((update, Time.unscaledTime, -1));
        return true;
    }

    /// <summary>
    /// Every frame: takes the strikes that waited for their things (see <see cref="WaitsForItsThing"/>), in the order
    /// they came, each in the frame after the one in which its thing came out here. A thing made anew starts its state
    /// machines before the Update of the next frame, and until then drops what it is told (review of 3b9d621). Lets a
    /// strike go once it waited for <see cref="EarlyThingTime"/> with its thing not here.
    /// </summary>
    private void UpdateEarlyThingStrikes() {
        if (_earlyThingStrikes.Count == 0) {
            return;
        }

        var waiting = _earlyThingStrikes.ToArray();
        _earlyThingStrikes.Clear();
        var now = Time.unscaledTime;
        var frame = Time.frameCount;
        foreach (var (update, since, outAt) in waiting) {
            if (ThrownThings.Find(update.Path) != null) {
                if (outAt < 0 || outAt == frame) {
                    _earlyThingStrikes.Add((update, since, outAt < 0 ? frame : outAt));
                    continue;
                }

                NoteTraffic(
                    update.Scene, update.Path,
                    $"came out here {now - since:F2}s after a strike of another player on it, which it takes now"
                );
                OnCoopHitUpdate(update);
            } else if (now - since < EarlyThingTime) {
                _earlyThingStrikes.Add((update, since, -1));
            } else {
                var what = update.Kind switch {
                    CoopHitKind.ObjectTouch => "touch",
                    CoopHitKind.ObjectEvents => "events",
                    CoopHitKind.ObjectDirection => "direction",
                    CoopHitKind.ObjectHurtPlayer => "hurt",
                    CoopHitKind.ObjectBreak => "break",
                    CoopHitKind.ThrownCatch => "catch",
                    CoopHitKind.ThrownHold => "hold",
                    _ => "hit"
                };
                NotReplayed(update, what, $"the thing was not here for {EarlyThingTime:0.#} s");
            }
        }
    }

    /// <summary>
    /// Finds the object that an update of the partner names (see <see cref="TryGetPlace"/>).
    /// </summary>
    private static GameObject? FindPlace(CoopHitUpdate update) {
        return FindPlace(update.Scene, update.Path);
    }

    /// <summary>
    /// Finds the object that a scene and path from another game name (see <see cref="TryGetPlace"/>,
    /// Entity.OwnCreatures.FindTold).
    /// </summary>
    private static GameObject? FindPlace(string scene, string path) {
        return ThrownThings.IsPath(path) ? ThrownThings.Find(path) : Entity.OwnCreatures.FindTold(scene, path);
    }

    /// <summary>
    /// How a message names a player to the other games (see <see cref="ThrownThings.CodeOf"/>).
    /// </summary>
    /// <param name="target">The player's object: this game's player or the figure of another.</param>
    private ushort CodeOfPlayer(GameObject? target) {
        if (target == null) {
            return ThrownThings.NoPlayer;
        }

        var hero = HeroController.SilentInstance;
        if (hero != null && target == hero.gameObject) {
            return ThrownThings.ThrowersPlayer;
        }

        foreach (var pair in _playerData) {
            if (pair.Value.PlayerObject == target) {
                return pair.Key;
            }
        }

        return ThrownThings.NoPlayer;
    }

    /// <summary>
    /// The player here that a message from another game names (see <see cref="ThrownThings.FigureOf"/>): the figure of
    /// the player of that game, the figure of another, or this game's player, whose number is not among those of the
    /// others.
    /// </summary>
    /// <param name="code">What the message says.</param>
    /// <param name="thrower">The player of the game it came from.</param>
    private GameObject? FigureOfThrowTarget(ushort code, ushort thrower) {
        switch (code) {
            case ThrownThings.NoPlayer:
                return null;
            case ThrownThings.ThrowersPlayer:
                return FigureOf(thrower);
        }

        if (_playerData.ContainsKey(code)) {
            return FigureOf(code);
        }

        var hero = HeroController.SilentInstance;
        return hero != null ? hero.gameObject : null;
    }
}
