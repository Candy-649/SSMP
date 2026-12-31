using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What a creature that every game runs by itself does as something outside it tells it to: a part of the room that the
/// player of this game came into, like the ground under the bats that wakes them, the player's own harpoon, another
/// creature or an alarm of the room. The game that is told plays it at once, as a game of one does, and a game that
/// follows the scene host's tells that game of it, whose creature is told the same, with what told it set on it there,
/// as if its own part of the room told it now, and which every other game takes as a step of the scene host's (the
/// user, 11-25). Before, a game that follows the scene host's held such a step for the scene host's, which never came
/// where only its own player had come into the part of the room: no part of a room feels the figure of a partner. What
/// tells it may have set it somewhere and set the way it goes first: a part of a room that a player of the ward sets
/// off by taking what lies there puts the husk that lies in wait at the hole it leaps out of, and sets the way of its
/// leap, before it tells it to leap, which only the game of that player has: a creature far from where it was in the
/// game that was told, or out of sight, is put there first (see StaysNear).
///
/// What another creature that every game runs by itself tells it, like the boss that sends out its pack, and what its
/// own state machines and parts tell one another, every game plays by itself at once, and no game waits for the scene
/// host's step of it or tells that game of it: the teller of every game tells it at the same step, and picks whom it
/// tells by the same dice (see <see cref="TellsInEveryGame"/>, CoopSave.OwnPicks; the user, 12-08). Not where the state
/// of the teller goes by where the players are or by a value that each game has for itself, where what it tells may
/// differ in each game: what the creature itself, its maker or a summon of it tells it so stays the scene host's step,
/// taken once what tells it is as far here (see ToldOnTheWay), and what another creature tells it so goes as from
/// outside.
///
/// What tells it from outside in every game comes to the scene host's game both by itself and at the word of each other
/// game, and is played there once: whichever comes first (see <see cref="TellTakenAlready"/>). Not what a state machine
/// of that game's player tells it, like that their harpoon took it, nor what a state machine of its own that each game
/// runs by itself does, like the one that sees the harpoon of that game's player coming, which each game tells it of
/// its own player: one of two players a moment after another's went nowhere (review of 4aae450; see
/// <see cref="ToldByLocalPlayer"/>). Such a tell is answered at that player in every game, as a blow of theirs is (see
/// GamePatcher.AnswerWound): the flying bomb of the under rooms dies to a harpoon in the direction that the player
/// faces, and in the scene host's game, which read its own player's facing, the one that the harpoon of another killed
/// flew the other way and burst 24.9 from there (the user, 11-30).
///
/// A machine of the room that picks at random which creature it tells picks in each game by itself, another than in the
/// next one, as the creatures that lie there differ: what it tells is the scene host's step too (see
/// <see cref="PicksWhomItTells"/>). Taken as told, the rocks and boulders that some fights let fall fell twice over in
/// every game, those that this game picked and those that the scene host's did (46 of the 56 that fell so in the game
/// that followed on 11-29; the user, 11-30). Those rocks and boulders, and the needles and stalactites that such
/// machines let out, are no creatures now, but parts of the room that each game runs alone, which every game lets out
/// by its own machine (see EntityRegistryEntry.EachGameAlone; the user, 12-02).
///
/// Nor is a blow of that game's player told so, though a state machine of theirs makes it, as their harpoon does in a
/// step of its own: it goes to the others as the strike that it is, which they replay. Told besides, each blow of a
/// harpoon put the scene host's creature where it was in the game of the player who struck, up to 12.0 away, and
/// counted twice in its stun (103 such blows of 11-29; the user, 11-30).
///
/// So goes a touch of this game's player that a state machine of the creature feels itself, as what it watches feels
/// them come in (see <see cref="FeltByLocalPlayer"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when a game that follows the scene host's tells
    /// that game that something outside the creature told a state machine of it to go on there, with the event (see
    /// <see cref="TellOwnTell"/>): the scene host's game takes it (see <see cref="TakeOwnTell"/>).
    /// <see cref="CoopSaveUpdate.Key"/> is <see cref="PlayersTellKey"/> for a tell that only that game has of its
    /// player, <see cref="FeltTellKey"/> for a touch of that game's player that the state machine felt itself (see
    /// <see cref="FeltByLocalPlayer"/>), which only that game has, and 0 for any other.
    /// </summary>
    private const ushort OwnTellPart = 16;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of the word of what a state machine of that game's player, or one that each
    /// game runs by itself for its own player, tells a creature (see <see cref="OwnTellPart"/>,
    /// <see cref="ToldByLocalPlayer"/>).
    /// </summary>
    private const ulong PlayersTellKey = 1;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of the word of a touch of that game's player that a state machine of a
    /// creature felt itself (see <see cref="OwnTellPart"/>).
    /// </summary>
    private const ulong FeltTellKey = 2;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of a step of the scene host's (<see cref="CoopSaveUpdate.PartCount"/> 0)
    /// that a thing that is no player touched the creature into there, like the ground that it fell on (see
    /// <see cref="TouchedByAThing"/>): every other game's creature touches it by itself, and a thing that flies by
    /// itself lets the step go where nothing takes it into that state any more, as it touched something else here
    /// already (the user, 12-08; see <see cref="IsFlyingThing"/>).
    /// </summary>
    private const ulong ThingTouchKey = 1;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of a step of the scene host's (<see cref="CoopSaveUpdate.PartCount"/> 0)
    /// that a player touched the creature into there, the scene host's player or, at the word of their game, another
    /// player, whichever touch that game had first (see <see cref="TakeOwnTell"/>): every other game takes it as it
    /// comes, a thing that flies by itself put where it was there (see <see cref="IsFlyingThing"/>), which lets it go
    /// where nothing takes it into that state any more, as it touched something else here already (the user, 12-08).
    /// </summary>
    private const ulong PlayerTouchKey = 2;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of a step of the scene host's (<see cref="CoopSaveUpdate.PartCount"/> 0)
    /// that another creature that every game runs by itself told the creature to take there, as it tells it in every
    /// game (see <see cref="TellsInEveryGame"/>), like a boss what it puts in place and throws: every other game's
    /// creature gets to it by itself, as the teller there tells it (see <see cref="ToldEventOf"/>), and is put where it
    /// was there only where that does not come in time (see <see cref="MovesAt"/>). Taken as it came, in a game whose
    /// boss was 0.3 s behind, the corpse that the boss throws flew off from where it lies away until then, 144 from the
    /// room, and stayed away: 10 of 22 throws (two test games, 12-23).
    /// </summary>
    private const ulong ToldKey = 3;

    /// <summary>
    /// The state machine of a creature that every game runs by itself that a touch of a player of another game takes
    /// into a state now, in the scene host's game, at the word of that game (see <see cref="TakeOwnTell"/>), with the
    /// state: its step goes to the others as of a player's touch (see <see cref="PlayerTouchKey"/>). Null otherwise.
    /// </summary>
    private (Fsm Fsm, string State)? _feltOnWord;

    /// <summary>
    /// How long, in seconds, the scene host's game takes the same tell of a state machine as played already, by itself
    /// or at the word of a game that follows it (see <see cref="TellTakenAlready"/>).
    /// </summary>
    private const float OwnTellWindow = 2f;

    /// <summary>
    /// The latest tell from outside a creature that every game runs by itself that each of its state machines took in
    /// the scene host's game: the event, when, by Time.unscaledTime, and whether at the word of another game. In a game
    /// that follows, each event by which it took a step of the scene host's, with when it last did (see
    /// <see cref="ToldAsThereAlready"/>).
    /// </summary>
    private readonly Dictionary<Fsm, Dictionary<string, (float At, bool Worded)>> _tellsTaken = new();

    /// <summary>
    /// The variables of a state machine that what told it in another game set on it there, while the scene host's game
    /// tells it the same (see <see cref="TakeOwnTell"/>): the step of it that the scene host's game tells the others
    /// first carries them, as one that something outside it tells it there does. Without them, a creature that the
    /// game of one player has leap up out of the maggot water leapt in the game of a third player as its last leap
    /// went.
    /// </summary>
    private IEnumerable<string>? _toldOnWord;

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes to a state as something outside the
    /// creature tells it: another state machine than its own and those of its parts, whose event takes it there, or
    /// one of them that each game runs by itself for its own player (see OwnCreatures.RunsInEachGame), which hears
    /// what only this game's player does, like the throw of their harpoon. Not the creature that made it, or one that
    /// it made, its summon (see OwnCreatures.AreKin), whose orders are the creature's own, as those of its parts (see
    /// IsWaitedFor). Nor what tells it in every game, which every game plays by itself (see
    /// <see cref="TellsInEveryGame"/>).
    ///
    /// Nor a machine of the room that runs by the scene host's word, like the controller of a fight (see
    /// CoopSave.PacedMachines): the scene host's tells the scene host's creature, whose step every other game takes. A
    /// game that follows has the start of a fight by itself, as its player walks in, and its controller told the great
    /// centipede to strike at the end of it, which went at once, and went to the scene host's game, whose centipede was
    /// in the fight long since and was sent into a strike out of turn (review of e499a84). Nor one that picks at random
    /// which creature it tells (see <see cref="PicksWhomItTells"/>).
    /// </summary>
    private bool ToldFromOutside(Fsm fsm, FsmState toState, GameObject creature) {
        return Fsm.EventData?.SentByFsm is { } teller && teller != fsm && fsm.LastTransition is { } way &&
               way.ToState == toState.Name && !TellsInEveryGame(teller) &&
               (teller.GameObject is not { } tellerObject ||
                FindMachineKind(tellerObject, teller.Name) == null && !PicksWhomItTells(teller, creature) &&
                (!OwnCreatures.AreKin(OwnCreatures.Owning(tellerObject), OwnCreatures.Owning(creature)) ||
                 teller.FsmComponent is { } heard && OwnCreatures.RunsInEachGame(heard)));
    }

    /// <summary>
    /// Whether a state machine that tells a creature that every game runs by itself to go on tells it alike in every
    /// game: one of a creature that every game runs by itself, or of a part of one, this creature or another, out of a
    /// state that goes neither by where the players are nor by a value that each game has for itself (see
    /// GoesByPlayers, ChoosesByOwnValue). The teller of every game comes to that state as the steps of the scene host's
    /// take it there, and picks whom it tells by the same dice (see CoopSave.OwnPicks): every game plays the tell by
    /// itself at once, and no game waits for the scene host's step of it or tells that game of it (the user, 12-08).
    /// Not one that each game runs by itself for its own player (see OwnCreatures.RunsInEachGame), whose tell is of
    /// that player alone. Before, what the creature itself, its maker or a summon of it told it waited for the scene
    /// host's step, and what another creature told it went to the scene host's game as a tell from outside (see
    /// <see cref="ToldFromOutside"/>). The state is the one that sent the tell, which a tell sent with a wait carries
    /// (Fsm.EventData.SentByState): the one that the teller is in as the tell comes may be another in each game (review
    /// of the tells of every game). So does the summoner of the fights with the giant bone flyer, which every game runs
    /// by itself as the flyer or its cage tells it (see CoopSave.OwnSummoners), and the controller of a fight that
    /// counts its own dead, which every game runs by itself too (see MachineKind.CountsOwnDead), as each game's wave of
    /// an own arena calls its creatures out: the husks that it sends out leave it, and the dead come back to it, as it
    /// counts them in each game. Held for the scene host's step, a husk left it here a trip later than the controller
    /// here sent it out, and a count half a second after that, as the controller of the ward fight makes, could take
    /// the wave on early (review of 78abd6ef).
    /// </summary>
    private bool TellsInEveryGame(Fsm teller) {
        return IsOwnSummoner(teller) || teller.GameObject is { } tellerObject && tellerObject != null &&
               teller.FsmComponent is { } machine &&
               (OwnCreatures.Owning(tellerObject) != null && !OwnCreatures.RunsInEachGame(machine) ||
                FindDirector(teller) is { CountsOwnDead: true }) &&
               (Fsm.EventData?.SentByState ?? teller.ActiveState) is { } at && !GoesByPlayers(at) &&
               !ChoosesByOwnValue(at);
    }

    /// <summary>
    /// The variables in which a state machine keeps the children that it picks at random (see
    /// <see cref="PicksWhomItTells"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<Fsm, string[]> RandomPicks = new();

    /// <summary>
    /// Whether a machine of the room told a creature that it picked at random, like one that sends out one of the
    /// creatures that lie under it: each game's picks another, as they come and go at other moments in each. Not one
    /// that sends creatures at the player of each game (see GamePatcher.SendsAtPlayers), each of which is that
    /// player's, nor a creature, which picks by the same dice in every game (see CoopSave.OwnPicks), nor the summoner
    /// of the fights with the giant bone flyer, which tells in every game (see <see cref="TellsInEveryGame"/>).
    /// </summary>
    private static bool PicksWhomItTells(Fsm teller, GameObject creature) {
        if (teller.GameObject is not { } thing || OwnCreatures.Owning(thing) != null) {
            return false;
        }

        if (!RandomPicks.TryGetValue(teller, out var kept)) {
            kept = teller.States.SelectMany(state => state.Actions).OfType<GetRandomChild>()
                .Where(pick => pick.Enabled && pick.storeResult is { UseVariable: true, Name.Length: > 0 })
                .Select(pick => pick.storeResult.Name).Distinct().ToArray();
            RandomPicks.Add(teller, kept);
        }

        foreach (var name in kept) {
            if (teller.Variables.GetFsmGameObject(name).Value == creature) {
                return !GamePatcher.SendsAtPlayers(thing);
            }
        }

        return false;
    }

    /// <summary>
    /// The field of each kind of action that feels what touches it which says whether it feels a thing come in, stay
    /// or leave, by type, or null for a kind without one (see <see cref="FeltByLocalPlayer"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo?> TouchKindFields = new();

    /// <summary>
    /// The field of each kind of action that feels what touches it which says what object it feels it on, by type, or
    /// null for a kind without one (see <see cref="FeelsOnOwner"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo?> TouchObjectFields = new();

    /// <summary>
    /// The field of each kind of action that feels what touches it which says on what layer it feels it, by type, or
    /// null for a kind without one (see <see cref="FeelsOnPlayerLayer"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo?> TouchLayerFields = new();

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// goes to a state as it feels this game's player touch what it watches itself: a trigger or a collision of an
    /// action of the state it is in, which this game's player came into, they or a strike of theirs, like a creature
    /// lying dormant that sets off as they come to it. No other game feels them there: the figure of a player in
    /// another game touches nothing that waits for one. It plays here at once, and the scene host's game is told, as of
    /// what something outside the creature tells it here (the user, 11-25), or, for a strike, as of the touch it was
    /// (see CoopHits.OnLocalAttackTouch), which every other game replays, and which the state machine there feels as it
    /// does here: as what a strike sets off as it is made, which this game waits for the scene host's answer to (see
    /// AwaitsLocalBlow). Before, it went its own way here, which the scene host's game never heard of, and was put back
    /// onto the steps of the scene host's a moment later, or waited for good for a step of the scene host's where its
    /// state goes by where the players are. Not a player leaving what it watches, which says nothing of the others, nor
    /// a way into a state that their leaving takes it out of again, which each player is in or out of by themselves:
    /// told the way in and never the way out, the fog that walks with whoever is in it went on in the scene host's
    /// game, and in every game that follows it, after this game's player walked out, but for one that the state leaves
    /// again at once by a test of its own (see <see cref="GoesOnAtOnce"/>), whose leaving takes it nowhere. Nor a way
    /// into a state that does something to the player itself, as each game's strand of the silk boss catches its own
    /// player and tells the boss so; nor the start of a boss fight, which waits for every player in its own way (see
    /// BossRoomCoop).
    ///
    /// So goes a touch that the state machine feels through a component of its own object, whose tell no state
    /// machine sends, on a layer that only this game's player is on (see <see cref="FeelsOnPlayerLayer"/>), as this
    /// game's player touches the object: the lily pad of the clover woods that hides the chomper lands as a player
    /// comes down on it, which only their body does, and in a game that follows the scene host's it waited for good
    /// for the scene host's step, as its drift goes by where the players are, while its player stood on it unbitten.
    /// </summary>
    private bool FeltByLocalPlayer(Fsm fsm, FsmState toState, GameObject creature) {
        return OwnCreatures.FollowsSceneHost(creature) && IsTouchOfLocalPlayer(fsm, toState);
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes to a state as it feels this game's
    /// player touch what it watches itself, in any game (see <see cref="FeltByLocalPlayer"/>): in the scene host's
    /// game, its step goes to the others as of a player's touch (see <see cref="PlayerTouchKey"/>).
    /// </summary>
    private bool IsTouchOfLocalPlayer(Fsm fsm, FsmState toState) {
        var sender = Fsm.EventData?.SentByFsm;
        if (sender != null && sender != fsm || fsm.LastTransition is not { } way || way.ToState != toState.Name ||
            fsm.ActiveState is not { } from ||
            (sender == fsm
                ? !TouchedByLocalPlayer(fsm, from, way.EventName)
                : !FeelsOnPlayerLayer(from, way.EventName))) {
            return false;
        }

        return (!toState.Actions.Any(action => FeelsTouch(action, out _) && FeelsLeaving(action)) ||
                GoesOnAtOnce(toState)) &&
               !IsAboutAPlayer(toState) &&
               StartsBossFight?.Invoke(fsm, from, way.EventName) != true &&
               (sender == fsm || Entity.Catches.TouchesTheLocalPlayer(fsm.GameObject));
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes to a state as a thing that is no
    /// player touches what it watches itself, like the ground that a falling creature lands on or the wall that a
    /// charge runs into: each game's creature touches it by itself, and waits for no word of it (the user, 12-08; see
    /// <see cref="ThingTouchKey"/>). Every action of the state that it leaves that can send the event feels something
    /// come in or stay (see <see cref="SentByTouchAlone"/>). What such an action of its own object felt last is no part
    /// of this game's player, no strike of a player and no copy of another player's strike; one that hears of it
    /// through a component feels it on a layer that no player is on. Before, a creature in a state that goes by where
    /// the players are held such a step here for the scene host's, and one whose step of the scene host's came first
    /// went into it where it was, short of the ground or the wall.
    /// </summary>
    private static bool TouchedByAThing(Fsm fsm, FsmState toState) {
        var sender = Fsm.EventData?.SentByFsm;
        if (sender != null && sender != fsm || fsm.LastTransition is not { } way || way.ToState != toState.Name ||
            fsm.ActiveState is not { } from || !SentByTouchAlone(from, way.EventName)) {
            return false;
        }

        foreach (var action in from.Actions) {
            if (!action.Enabled || !Sends(action, way.EventName) || !FeelsTouch(action, out var trigger)) {
                continue;
            }

            if (sender == fsm) {
                var toucher = trigger ? fsm.TriggerCollider2D : fsm.Collision2DInfo?.collider;
                if (!FeelsOnOwner(action) || toucher == null || LocalKnight.IsPlayerPart(toucher.transform) ||
                    toucher.gameObject.layer is (int) GlobalEnums.PhysLayers.PLAYER or
                        (int) GlobalEnums.PhysLayers.HERO_BOX or (int) GlobalEnums.PhysLayers.HERO_ATTACK ||
                    RemoteAttackComponent.IsRemoteAttack(toucher.gameObject)) {
                    return false;
                }
            } else if (TouchObjectOf(action) != null ||
                       TouchLayerOf(action) is not { } layer ||
                       layer is (int) GlobalEnums.PhysLayers.PLAYER or (int) GlobalEnums.PhysLayers.HERO_BOX or
                           (int) GlobalEnums.PhysLayers.HERO_ATTACK) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// What the scene host's game tells a step of a creature that every game runs by itself with as its
    /// <see cref="CoopSaveUpdate.Key"/>, as a touch took it into the state: a touch of a player, its own player's or
    /// one of another game that that game told (see <see cref="PlayerTouchKey"/>), or of a thing that is no player (see
    /// <see cref="ThingTouchKey"/>), or 0 for a step that no touch took it into.
    /// </summary>
    private ulong TouchKeyOf(Fsm fsm, FsmState toState) {
        if (_feltOnWord is { } felt && felt.Fsm == fsm && felt.State == toState.Name) {
            return PlayerTouchKey;
        }

        // What another game told it of, which this game tells it now, is no touch here (see TakeOwnTell, TakeOwnHit)
        if (_toldOnWord != null || _takingHit == fsm) {
            return 0UL;
        }

        return IsTouchOfLocalPlayer(fsm, toState) ? PlayerTouchKey
            : TouchedByAThing(fsm, toState) ? ThingTouchKey : 0UL;
    }

    /// <summary>
    /// Whether every action of a state that can send an event feels something touch what it watches come in or stay,
    /// by a trigger or a collision, and at least one does: not one that feels a thing leave, which says nothing of what
    /// is there, nor one of another kind, which may have sent it (see <see cref="TouchedByAThing"/>).
    /// </summary>
    private static bool SentByTouchAlone(FsmState state, string eventName) {
        var sent = false;
        foreach (var action in state.Actions) {
            if (!action.Enabled || !Sends(action, eventName)) {
                continue;
            }

            if (!FeelsTouch(action, out _) || FeelsLeaving(action)) {
                return false;
            }

            sent = true;
        }

        return sent;
    }

    /// <summary>
    /// Whether a step of the scene host's, or the word of a game that follows it of a touch that it felt, is of a
    /// touch of a player (see <see cref="PlayerTouchKey"/>, <see cref="FeltTellKey"/>).
    /// </summary>
    private static bool IsPlayersTouch(CoopSaveUpdate update) {
        return update.PartCount == 0 && update.Key == PlayerTouchKey ||
               update.PartCount == OwnTellPart && update.Key == FeltTellKey;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is a thing that flies by itself, like a rock or a spit (the
    /// user, 12-08): it has no health to be fought with, none of its state machines makes its moves by where the
    /// players are (see MakesMoves), and it is no part of another. A touch or a hurt of a player of another game puts
    /// it where it was there (the user, 12-08), as it goes off there. A creature plays a hurt of a player of another
    /// game where it is (the user, 11-22; see CoopSave.OwnHits), as does a crawler that walks on after it hurt someone.
    /// </summary>
    private bool IsFlyingThing(GameObject creature) {
        return !creature.TryGetComponent<HealthManager>(out _) && MakesNoMoves(creature);
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is a thing that goes by what let it go alone, with health or
    /// without: none of its state machines makes its moves by where the players are (see MakesMoves), and it is no part
    /// of another.
    /// </summary>
    private bool MakesNoMoves(GameObject creature) {
        return !OwnCreatures.IsPart(creature) &&
               Array.TrueForAll(creature.GetComponents<PlayMakerFSM>(), machine => !MakesMoves(machine.Fsm));
    }

    /// <summary>
    /// The event by which another creature told a state machine of a creature to take a step of the scene host's there
    /// (see <see cref="ToldKey"/>): that of the way into the state of the step out of the one that it was in there, or,
    /// where no step of it came before, out of the one that it is in here. Null for any other step.
    /// </summary>
    private static string? ToldEventOf(Fsm fsm, CoopSaveUpdate step) {
        return step is { PartCount: 0, Key: ToldKey }
            ? fsm.GetState(step.LeftThere ?? fsm.ActiveStateName).Transitions.Concat(fsm.GlobalTransitions)
                .FirstOrDefault(way => way.ToState == step.StateName)?.EventName
            : null;
    }

    /// <summary>
    /// Whether a step of the scene host's, or the word of a game that follows it of something that told the creature,
    /// puts the creature where it was there: one whose state machine makes its moves (see MovesAt), a thing that makes
    /// no move at a touch of a player (see <see cref="IsPlayersTouch"/>, <see cref="IsFlyingThing"/>), and one that
    /// goes from point to point, as it is set onto the latest step there (see <see cref="IsSetOntoItsWay"/>), but
    /// where it stays where it is (see StaysAtPut, StaysNear).
    /// </summary>
    private bool PutsThere(Fsm fsm, CoopSaveUpdate update, bool stays) {
        return !stays && (MovesAt(fsm, update) || IsPlayersTouch(update) && IsFlyingThing(fsm.GameObject) ||
                          IsSetOntoItsWay(fsm));
    }

    /// <summary>
    /// Whether a creature that goes from point to point, by a state machine that makes no moves, is set onto the
    /// latest step of another game now, which puts it where it was there.
    /// </summary>
    private bool IsSetOntoItsWay(Fsm fsm) => _settingOntoLatest && !MakesMoves(fsm) && GoesFromPointToPoint(fsm);

    /// <summary>
    /// Whether an action of a state that feels what touches the state machine's own object through a component of the
    /// object, whose tell no state machine sends then (Collision2dEventLayer and the like, which name no object, see
    /// <see cref="TouchObjectOf"/>; for one that its state machine tells of it too, see <see cref="FeelsOnOwner"/>),
    /// can send an event as something on the layer of the player's body or of their hit box comes into it, or stays in
    /// it: no one but this game's player is on either, as the figures of the others are on none (see
    /// <see cref="FeltByLocalPlayer"/>). Another such action of the state may send the same event for something else, as
    /// the lily pad lands as well when a creature comes down on it, so whether this game's player touches the object
    /// now is asked too.
    /// </summary>
    private static bool FeelsOnPlayerLayer(FsmState from, string eventName) {
        foreach (var action in from.Actions) {
            if (FeelsTouch(action, out _) && !FeelsLeaving(action) && TouchObjectOf(action) == null &&
                TouchLayerOf(action) is (int) GlobalEnums.PhysLayers.PLAYER or (int) GlobalEnums.PhysLayers.HERO_BOX &&
                Sends(action, eventName)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The layer on which an action that feels what touches it feels it, or null for one that feels it on any (see
    /// <see cref="FeelsOnPlayerLayer"/>).
    /// </summary>
    private static int? TouchLayerOf(FsmStateAction action) {
        return TouchLayerFieldOf(action)?.GetValue(action) is FsmInt { IsNone: false } layer ? layer.Value : null;
    }

    /// <summary>
    /// The field of an action that feels what touches it which says on what layer it feels it, or null for one of a
    /// kind without one.
    /// </summary>
    private static FieldInfo? TouchLayerFieldOf(FsmStateAction action) {
        var type = action.GetType();
        if (!TouchLayerFields.TryGetValue(type, out var layerField)) {
            layerField = type.GetField("collideLayer", BindingFlags.Instance | BindingFlags.Public);
            TouchLayerFields[type] = layerField;
        }

        return layerField;
    }

    /// <summary>
    /// Whether a state goes on at once as it starts by a test of its own value (BoolTest), as the value is now: the
    /// lily pad that hides the chomper goes on into its snap as a player lands on it, where an ordinary one waits on it
    /// until they leave (see <see cref="FeltByLocalPlayer"/>).
    /// </summary>
    private static bool GoesOnAtOnce(FsmState state) {
        foreach (var action in state.Actions) {
            if (action is HutongGames.PlayMaker.Actions.BoolTest { Enabled: true, everyFrame: false } test &&
                (test.boolVariable.Value ? test.isTrue : test.isFalse) is { } sent &&
                state.Transitions.Any(way => way.EventName == sent.Name)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action of a state that feels what touches the state machine's own object, and can send an event,
    /// felt this game's player come into it, they or a strike of theirs: each by what the state machine keeps of what
    /// touched it last, by a trigger or by a collision as the action feels it (see <see cref="FeltByLocalPlayer"/>).
    /// Not one that feels what touches another object, which hears of it through a component of that object, whose
    /// tell no state machine sends (review of fab59c0).
    /// </summary>
    private static bool TouchedByLocalPlayer(Fsm fsm, FsmState from, string eventName) {
        foreach (var action in from.Actions) {
            if (!FeelsTouch(action, out var trigger) || !FeelsOnOwner(action) || FeelsLeaving(action) ||
                !Sends(action, eventName)) {
                continue;
            }

            var toucher = trigger ? fsm.TriggerCollider2D : fsm.Collision2DInfo?.collider;
            if (toucher != null &&
                (LocalKnight.IsPlayerPart(toucher.transform) || Entity.Catches.IsStrikeOfTheLocalPlayer(toucher))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action that is on feels what touches it, by a trigger or by a collision, and by which (see
    /// <see cref="FeltByLocalPlayer"/>).
    /// </summary>
    private static bool FeelsTouch(FsmStateAction action, out bool trigger) {
        var kind = action.GetType().Name;
        trigger = kind.StartsWith("Trigger", StringComparison.Ordinal);
        return action.Enabled && (trigger || kind.StartsWith("Collision", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether an action that feels what touches it feels it on the state machine's own object, which tells the state
    /// machine itself of the touch (see <see cref="TouchedByLocalPlayer"/>): one whose object is its owner, and one
    /// that names a layer but no object (Collision2dEventLayer and the like). That one hears of it through a component
    /// that it puts on the object, and from its state machine too where any other action has that one told of such
    /// touches: the boss of the peak, whose landings a look at the sides that it hits (CheckCollisionSide) has told to
    /// its state machine, was not seen to land out of its dash in the air, and in the game that followed the other it
    /// lay on the ground in the dash until the step came (both logs of 12-27, 13 of 27 landings).
    /// </summary>
    private static bool FeelsOnOwner(FsmStateAction action) {
        return TouchObjectOf(action) is { } watched
            ? watched.OwnerOption == OwnerDefaultOption.UseOwner
            : TouchLayerFieldOf(action) != null;
    }

    /// <summary>
    /// The object on which an action that feels what touches it feels it, as the action names it, or null for one
    /// without a field for it (see <see cref="FeelsOnOwner"/>).
    /// </summary>
    private static FsmOwnerDefault? TouchObjectOf(FsmStateAction action) {
        var type = action.GetType();
        if (!TouchObjectFields.TryGetValue(type, out var objectField)) {
            objectField = type.GetField("gameObject", BindingFlags.Instance | BindingFlags.Public);
            TouchObjectFields[type] = objectField;
        }

        return objectField?.GetValue(action) as FsmOwnerDefault;
    }

    /// <summary>
    /// Whether an action that feels what touches it feels a thing leave, rather than come in or stay (see
    /// <see cref="FeltByLocalPlayer"/>).
    /// </summary>
    private static bool FeelsLeaving(FsmStateAction action) {
        var type = action.GetType();
        if (!TouchKindFields.TryGetValue(type, out var kindField)) {
            kindField = type.GetField("trigger", BindingFlags.Instance | BindingFlags.Public) ??
                        type.GetField("collision", BindingFlags.Instance | BindingFlags.Public);
            TouchKindFields[type] = kindField;
        }

        return kindField?.GetValue(action)?.ToString()?.Contains("Exit") == true;
    }

    /// <summary>
    /// Whether an action can send an event by its name (see <see cref="FeltByLocalPlayer"/>).
    /// </summary>
    private static bool Sends(FsmStateAction action, string eventName) {
        foreach (var field in EventFieldsOf(action.GetType())) {
            if (field.GetValue(action) is FsmEvent sent && sent.Name == eventName) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether what tells a state machine to go on now is a state machine of this game's player, like their harpoon, or
    /// one that each game runs by itself for its own player (see OwnCreatures.RunsInEachGame), whose tell is of this
    /// player and comes from no other game.
    /// </summary>
    private static bool ToldByLocalPlayer() {
        return Fsm.EventData?.SentByFsm is { } teller &&
               (CoopHits.IsLocalPlayers(teller) ||
                teller.FsmComponent is { } machine && OwnCreatures.RunsInEachGame(machine));
    }

    /// <summary>
    /// Tells the scene host's game that something outside a creature that every game runs by itself told a state
    /// machine of it here to go on, from the state it was in, by the event (see <see cref="TakeOwnTell"/>).
    /// </summary>
    private void TellOwnTell(PlayMakerFSM machine, FsmState toState) {
        var fsm = machine.Fsm;
        var teller = Fsm.EventData?.SentByFsm;

        // A touch of this game's player that the state machine feels itself, or through a component of its own
        // object, whose tell no state machine sends, sets nothing on it from outside (see FeltByLocalPlayer)
        var felt = teller == null || teller == fsm;
        var word = FirstStepWord(
            machine, OwnTellPart, [fsm.LastTransition!.EventName, toState.Name],
            teller != null && !felt ? ToldValues.SetBy(teller, machine.gameObject, machine) : null
        );
        word.Key = felt ? FeltTellKey : ToldByLocalPlayer() ? PlayersTellKey : 0UL;
        var by = felt
            ? "is set off by this game's player"
            : $"is told by '{teller?.Name}' of '{(teller?.GameObject != null ? teller.GameObject.name : "?")}'";
        Logger.Info(
            $"[Own creatures] '{word.ObjectPath}' {by} to go from '{word.StateName}' to '{toState.Name}' of " +
            $"'{word.FsmName}' by '{word.Names[0]}', and goes at once, as the scene host's game is told"
        );
        if (word.Key == PlayersTellKey) {
            // The move of this game's player's thing, whose checks of what they have on find in every game what they
            // find here (see CoopSave.OwnToolChecks)
            word.Names.AddRange(ToolChecksOf(fsm));
        }

        SendToRoomMembers(word);
    }

    /// <summary>
    /// Whether the scene host's game took a tell from outside a creature that every game runs by itself already, of the
    /// same event to the same state machine a moment before: where it comes at the word of a game that follows it, by
    /// itself or at the word of another game, and where it comes by itself, at such a word. A tell that every game has
    /// comes both ways, and from each game. A tell taken now is noted.
    /// </summary>
    private bool TellTakenAlready(Fsm fsm, string by, bool worded) {
        var now = Time.unscaledTime;
        if (_tellsTaken.TryGetValue(fsm, out var events) && events.TryGetValue(by, out var taken) &&
            (worded || taken.Worded) && now - taken.At < OwnTellWindow) {
            return true;
        }

        _tellsTaken[fsm] = new() { [by] = (now, worded) };
        return false;
    }

    /// <summary>
    /// Whether a game that follows the scene host's took a step of that game's that an event took it to a moment before
    /// something outside the creature tells it the same here, like a trapdoor that lets it out a moment later than the
    /// scene host's: that tell is the step, which plays once. Told once more, the creature that had come out began to
    /// come out again, from in the middle of its first moves, and the scene host's game was told so (the user's log of
    /// 11-29, 20:12:44.879). The step is taken for one tell of its event alone, and a tell of another event leaves it
    /// be: one used up by such a tell would let its own come again (review of the tells of every game). So do the steps
    /// that it takes after it: kept as the last step alone, that by which a hand of a boss had begun to swipe was
    /// forgotten with its next two, and told to swipe as the boss got there here 0.04 s later, it began once more, and
    /// waited 24 away from where it was there for three seconds (two test games, 12-22).
    /// </summary>
    private bool ToldAsThereAlready(Fsm fsm, string by) {
        return _tellsTaken.TryGetValue(fsm, out var events) && events.TryGetValue(by, out var taken) && taken.Worded &&
               events.Remove(by) && Time.unscaledTime - taken.At < OwnTellWindow;
    }

    /// <summary>
    /// Takes the word of a game that follows the scene host's that something outside a creature that every game runs by
    /// itself told it to go on there (see <see cref="TellOwnTell"/>): in the scene host's game, the creature is turned
    /// and goes as it was there as it was told, put where it was there if it is far from there, or however near, a
    /// thing that flies by itself that that game's player touched (see <see cref="IsFlyingThing"/>), with what told it
    /// set on it there (see PutAtSceneHostsStep), and is told the same, as if what told it there told it here now, and
    /// goes on as the game has it, which every other game takes as a step of the scene host's: what that game's player
    /// did, it answers at them. The first touch of a player that comes goes so, and one after it finds the creature in
    /// a state that it takes nowhere (the user, 12-08). Not where it took the same tell a moment before, but for one of
    /// that game's player (see <see cref="ToldByLocalPlayer"/>), or a touch that the state machine felt there, which
    /// are of that game's player alone: two players who came into the dormant creature one after the other, the second
    /// one's touch went nowhere (review of fab59c0). Nor where it holds a player or plays a move that another player's
    /// game leads, which goes on to its end.
    /// </summary>
    private void TakeOwnTell(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        var place = update.ObjectPath;
        var (by, into) = (update.Names[0], update.Names[1]);
        var told = $"'{place}' was told in {player.Username}'s game to go from '{update.StateName}' to '{into}' of " +
                   $"'{update.FsmName}' by '{by}'";

        // What the checks of what that player has on in the move find, which they find in every game through it (see
        // CoopSave.OwnToolChecks), where it is the scene host's step that takes it there too
        NoteToolChecks(creature, update, into, 2);
        if (!OwnCreatures.RunsHere(creature)) {
            Logger.Info($"[Own creatures] {told}, which comes here with the scene host's step");
            return;
        }

        var fsm = MachineKeys.FindOn(creature, update.FsmName)!.Fsm;
        if (OwnCreatures.RunsInEachGame(fsm.FsmComponent)) {
            Logger.Info($"[Own creatures] {told}, which each game runs by itself for its own player here");
            return;
        }

        // One that comes as the creature here holds a player, in any state machine of its own or of a part of it (see
        // HoldsAPlayer), or plays a move that another player's game leads, goes nowhere, as a catch over a catch that
        // it plays already does (see TakeOwnCatch): the move goes on here to its end. The shaman of the swamp, holding
        // the scene host's player, would have gone to swallow the bomb of another player, whose game had it swallow
        // that as it still sucked there, and never come to spit the player out; and a move of a third player's, set
        // off there as it was in the other's here, would have taken the place of that one (review of d9dee93)
        if (_ledMoves.ContainsKey(fsm) || HoldsAPlayer(OwnCreatures.Owning(creature) ?? creature)) {
            Logger.Info($"[Own creatures] {told}, and is in '{fsm.ActiveStateName}' here, in a move that goes on");
            return;
        }

        if (update.Key == 0 && TellTakenAlready(fsm, by, true)) {
            Logger.Info($"[Own creatures] {told}, which it was told here too a moment before");
            return;
        }

        var way = fsm.ActiveState?.Transitions.FirstOrDefault(each => each.EventName == by) ??
                  fsm.GlobalTransitions.FirstOrDefault(each => each.EventName == by);
        if (way == null) {
            Logger.Info($"[Own creatures] {told}, and is in '{fsm.ActiveStateName}' here, which that takes nowhere");
            return;
        }

        // A thing that flies by itself, which that game's player touched, is put where it was there, however near (see
        // IsFlyingThing)
        var away = Vector2.Distance(
            OwnCreatures.BodyOf(creature).position, new Vector2(update.Values[0], update.Values[1])
        );
        var stays = !(update.Key == FeltTellKey && IsFlyingThing(creature)) && StaysNear(creature, update);
        Logger.Info(
            $"[Own creatures] {told}, and is told the same here, from '{fsm.ActiveStateName}' into '{way.ToState}', " +
            $"where it {(PutsThere(fsm, update, stays) ? "was there" : "is here")}, {away:F1} away"
        );
        PutAtSceneHostsStep(fsm, update, stays);

        using (var reader = new BinaryReader(new MemoryStream(update.Bytes))) {
            _toldOnWord = ToldValues.Read(reader).Names;
        }

        // It turns to whom it goes after there where that game had them, as at a blow (see SeeTargetAsTold), as every
        // other game then does from here. The step of a touch that that game's player felt goes to them as of a
        // player's touch (see PlayerTouchKey)
        SeeTargetAsTold(fsm, update);
        try {
            if (update.Key == PlayersTellKey && player.PlayerObject is { } figure) {
                GamePatcher.AnswerWound(creature, figure, () => fsm.Event(way.FsmEvent));
            } else {
                _feltOnWord = update.Key == FeltTellKey ? (fsm, way.ToState) : null;
                fsm.Event(way.FsmEvent);
            }
        } finally {
            _toldOnWord = null;
            _feltOnWord = null;
            OwnCreatures.SeeTargetHere();
        }
    }
}
