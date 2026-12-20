using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Fsm;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Traps of the world that go off when a player walks into them, in a checked two-player save. A boulder hanging over a
/// path waits for whoever passes underneath, a floor gives way under whoever stands on it, a wire across a corridor
/// waits to be walked through - and the game only ever asks its own hero. The partner walks straight through all of it
/// without any of it noticing, so one player sees the trap go off and the other keeps seeing it wait, and afterwards
/// the two of them are standing on different ground.
///
/// The traps that go off at a touch of a player feel the partner themselves now, by the body that the partner's character
/// has on the player's layer, which only the room's mechanisms feel (D137, see FigureBody): plates, floors that give way,
/// spikes that a step brings up, a platform on a chain. What is here goes off otherwise: as a player comes within the
/// sight of the trap, which is also how creatures see a player and is no body's to set off, through a wire that tells
/// others, as a player sits on a bench, or at a strike. Of those, what the trap did is carried over and done again here.
///
/// This is not the same thing as <see cref="CoopSave.ReplayLoadedCollapses"/>, which carries the floors that give way
/// as the save has them: those are written down, so the save of the partner has them either way and that replay is only
/// about how it looks when a room loads. Most of what is here is saved nowhere. It waits there again the next time the
/// room loads, so there is nothing to put in the save and nothing to send to a partner in another room - only the
/// moment itself, while both of them are there to see it.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Part of the name of the boulders that something else drops rather than the ground doing it. They are made when
    /// their trap goes off, so the game of the partner has no copy of them to bring down.
    /// </summary>
    private const string BoulderSummonedPart = "Summon";

    /// <summary>
    /// The start of the name of the object that holds the parts of a boss fight. Anything under it belongs to the
    /// fight, which sets its own traps off on both sides already, so all of it is left alone.
    /// </summary>
    private const string BossSceneNamePrefix = "Boss Scene";

    /// <summary>
    /// How long a trap is tried for, in seconds, while its copy here is still starting up (see
    /// <see cref="IsStartingWorldTrigger"/>).
    /// </summary>
    private const float WorldTriggerRetryTime = 2f;

    /// <summary>
    /// The type of the action that sends an event to everything in the game that listens for it.
    /// </summary>
    private const string SendEventToRegisterTypeName = "SendEventToRegister";

    /// <summary>
    /// The traps that a player walking near them sets off, other than by a touch that the partner's body can make (see
    /// the summary), each named by what its objects are called and by the one event that sets it going.
    ///
    /// Every one of these has the same shape, which is why one table covers them: a state it waits in, and a single
    /// event that takes it out of that state and plays the whole thing - the shake, the dust, the camera, whatever it
    /// drops and whatever it leaves behind. Sending that event by hand is the trap going off, not an imitation of it.
    ///
    /// Only the detector is listed, never what it sets going. A wire tells its spikes to fall through events of its own,
    /// and those follow from the one sent here without being asked.
    ///
    /// Being wrong in this table is cheap in one direction and not the other. A name or state that does not exist
    /// simply never matches, and that trap stays as unsynced as it is today. An event sent to a trap that is not
    /// waiting is what must not happen, and cannot: every one of these events only has a way out of the waiting
    /// states, and the states are checked before it is sent either way.
    /// </summary>
    private static readonly WorldTriggerKind[] WorldTriggerKinds = [
        // Boulders hanging over a path. Two of the waiting states are the same boulder being shaken loose and one
        // that was switched off, both of which can still come down.
        new(["Bone_Boulder"], "Control", "DROP", "Drop Antic", ["Idle", "Shake", "Drop Skip"],
            ["Idle", "Shake", "Idle Inert"]),

        // Floors that crumble under a player and come back a moment later are not here: each player has their own (see
        // PersonalPlaces). Breaking them together left the other player waiting for the floor, or falling into lava.

        // Spikes that come down from above as a player comes beneath them
        new(["Dust Trap Spike Dropper"], "Control", "FALL", "Fall Antic", ["Idle"], ["Idle"]),

        // Wires across a path, which tell their own spikes and stones to come down once they are walked through.
        // The pilgrim one looks at the camera first, so replaying it for a partner who is off screen quietly does
        // nothing - which is the right answer anyway.
        new(["Swamp Trap Wire"], "Control", "TOUCH", "Touch", ["Idle"], ["Idle"]),
        new(["Pilgrim Trap Wire"], "Control", "TOUCH", "Cam Check", ["Idle"], ["Idle"]),

        // A mine that throws itself at a player who comes within its sight
        new(["Trapper Barb Trap Landmine"], "Control", "ATTACK", "Throw Out", ["Dormant"], ["Dormant"]),

        // Jaws on the ground that snap shut at a player who walks into them, or at a strike, and hold that player until
        // they let go, once. Each game has its own, which catches its own player in it, as a game of one does; set off
        // in one game, they snap in every other at whoever is in them there (the 11-08 verdict). Before, they were the
        // walking mites' (kept by name), and those of every game but the scene host's never snapped at the player in
        // them. Set by its state, not by TINK: its gleam takes no event, and one that gleamed as the word came stayed
        // open. Snapped at a mite that walked in, they snap in every other game too, whose own mite died at the word of
        // its death on its way there and would never walk in: the jaws there snap on nothing (its InstaDeath of the
        // mite it holds holds none)
        new(["Mite Trap"], "Control", "", "Antic", ["Idle", "Mite?"], ["Idle", "Gleam"]),
        new(["Mite Trap"], "Control", "", "Antic Q", ["Snap Mite"], ["Idle", "Gleam"]),

        // Things overhead that a player walking under brings down or wakes
        new(["Drop Bell"], "Control", "DROP", "Drop Antic", ["Idle"], ["Idle"]),
        new(["Zap Worm Lightning"], "Control", "ALERT", "Do Zaps", ["Idle"], ["Idle"]),
        new(["Lava_Waterfall Set"], "Control", "ALERT", "Lava 1", ["Wait For Range"], ["Wait For Range"]),

        // A ledge that breaks away. It is written into the save as well, so a partner in another room gets it when
        // their own room loads; this is only about seeing it happen while both are standing there.
        new(["Abyss_Weaver_Hanging_Plat"], "Break Control", "ENTER", "Tendrils Up", ["Idle"], ["Idle"]),

        // A chunk of a pillar that breaks off and falls as a player strikes it (FsmScan --hazards), which it hears as
        // the same event as a touch. A touch sets it off in every game by itself, by the partner's body; one that came
        // here first finds it falling already.
        new(["drop pillar_chunk"], "Control", "TOUCH", "Break Antic 1", ["Idle"], ["Idle"]),

        // A roof that bursts open as a player walks under it, letting in the creatures that wait above, once
        new(["Dock Bomber Ambush"], "Control", "ENTER", "Explode", ["Idle"], ["Idle"]),

        // A bench that gives way under whoever sits on it and drops them down with it. It is written into the save as
        // well; this is the floor going here as it goes over there. The copy here only falls: taking the sitter off
        // the bench, carrying them down, the camera on them and handing them back their controls are about them.
        new(["Fake Bench Collapser"], "Control", "FAKE BENCH SIT", "Antic", ["Idle"], ["Idle"], keepOffThePlayer: true),

        // A sickle that swings down at a bench as a player sits on it, or that a plate sets swinging. The bench of one
        // room sets it off by sitting the player down itself, with all that is about them, which has nothing here to
        // send: the sickle is, and it swings here too at whoever stands there (USER 12-17 "任何一个玩家坐下就算坐下").
        // A plate that sets one off goes down in every game by itself, by the partner's body, and sets it off there;
        // whichever comes second finds the sickle swinging already.
        new(["Hunter Sickle Trap"], "Control", "ACTIVATE", "Pre Delay", ["Idle", "Tink Up", "Tink Down"],
            ["Idle", "Tink Up", "Tink Down"]),

        // Not a trap, but it goes the same way: a character cowering among creatures, who stops once none of them is
        // left. The room counts what is still in the group of those creatures every few seconds. There is no event
        // that takes it there from where it waits, so its state is set. It stays rescued until the room loads again,
        // so a partner who walks in later is told too, or they never have the conversation that follows.
        new(["Courier Scene"], "Save Courier", "", "Send Event", ["Count Enemies"], ["Idle", "Count Enemies"],
            lasting: true),

        // Not a trap either: a flea asleep in the open, which wakes and flies off as a player walks into it, sings
        // near it or strikes it in sight of it. Only the game of the player who woke it saw that. The other was told
        // only that it was saved, which its flea reads as it settles back to sleep, as a strike that it cannot see
        // puts it back, and there it vanished without flying off (USER 11-12 "有个跳蚤，我这边打了一下直接没了，没有那个
        // 飞走的动画"). The game of a player who walks in afterwards has it gone, as the save says.
        new(["Flea Rescue Sleeping"], "Call Out", "RESCUE", "Rescue 1", ["Sleeping", "Range Check", "Check LOS"],
            ["Sleeping", "Range Check", "Check LOS"]),

        // Crows perched about a room for show, which fly off when the crows there that fight wake up, and are gone
        // until the room loads again. While both players are in the room the waking plays in both games, so nothing is
        // sent at the moment itself. A partner who walked in later had them perched again with nothing left to wake
        // them, and walking up to them did nothing; now they are sent the ones that flew, which fly off as they come in.
        new(["FlyAway Crow"], "Control", "FLY AWAY", "Deactivate", [], ["Init", "Idle L", "Idle R"],
            lasting: true, endsSwitchedOff: true)
    ];

    /// <summary>
    /// The states that a trap going off puts it into, taken from <see cref="WorldTriggerKinds"/>.
    ///
    /// Kept as a set because the hook this serves is called for every change of state of every state machine in the
    /// game. One lookup here turns almost all of them away before anything else is asked.
    /// </summary>
    private static readonly HashSet<string> WorldTriggerGoneOffStateNames =
        BuildWorldTriggerGoneOffStateNames();

    /// <summary>
    /// Whether a trap is being set off because the partner set theirs off, in which case it is not sent back to them.
    ///
    /// It covers the moment that starts as the event is sent, which is the ordinary one. A boulder that was made
    /// inert first goes through a state in between and only starts falling on the frame after, by which time this is
    /// false again and one needless fall is sent back. That one is harmless - the boulder it describes is already
    /// falling over there, so nothing is done with it - but anything that lets a sprung trap wait again would turn it
    /// into the two games setting each other off for ever.
    /// </summary>
    private bool _replayingWorldTrigger;

    /// <summary>
    /// What the names that the traps set off here roll under start with, so that the names of two games never meet.
    /// </summary>
    private static readonly string TrapNamePrefix = "trap." + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>
    /// The number of the last name that a trap set off here was given.
    /// </summary>
    private static int _lastTrapName;

    /// <summary>
    /// Collects the states of <see cref="WorldTriggerKinds"/> that say a trap has gone off.
    /// </summary>
    private static HashSet<string> BuildWorldTriggerGoneOffStateNames() {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in WorldTriggerKinds) {
            names.Add(kind.GoneOffStateName);
        }

        return names;
    }

    /// <summary>
    /// Makes the update that sends a trap that a player set off here to the partner, if the change of state is a trap
    /// going off. Called from the hook on changes of FSM state that <see cref="RegisterInteractionHooks"/> puts in
    /// place, because one hook on it is enough, before the change: the trap goes off in the change, and the update
    /// goes once it has, with the dice it rolled (see <see cref="SetOffWorldTrigger"/>).
    /// </summary>
    /// <param name="fsm">The FSM that is changing state.</param>
    /// <param name="toState">The state it is changing into.</param>
    /// <returns>The update, or null if no trap goes off.</returns>
    private CoopSaveUpdate? OnWorldTriggerSwitch(Fsm fsm, FsmState toState) {
        if (_replayingWorldTrigger ||
            !WorldTriggerGoneOffStateNames.Contains(toState.Name) ||
            _checkedMembers.Count == 0 ||
            fsm.GameObject is not { } gameObject ||
            FindWorldTriggerKind(gameObject, fsm.Name, toState.Name) is not { } kind ||
            Array.IndexOf(kind.FromStateNames, fsm.ActiveStateName) < 0) {
            return null;
        }

        // From here on the trap rolls under a name that goes with it, as the partner's does: the dice of its going off
        // only cover what rolls as it goes off, and some roll later or tell parts that do, like the spikes that a wire
        // tells to come up once it has snapped, which then roll under a name made from it (see ToldParts.PassOn). One
        // that was just given a name for this, which nothing rolled under yet, keeps it: the partner's game gives it
        // the same one, as another trap here told it to go off, or as the partner's trap went off here and only came
        // to this state a frame later (review of the traps that roll under names, 10-13)
        var name = SharedDice.FreshName(gameObject) ?? $"{TrapNamePrefix}.{++_lastTrapName}";
        var seeds = new NamedSeeds();
        SharedDice.RollByName(gameObject, name, seeds);
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.WorldTrigger,
            Scene = gameObject.scene.name,
            ObjectPath = ScenePath.Get(gameObject.transform),
            FsmName = fsm.Name,
            StateName = toState.Name,
            Names = [name],
            Bytes = seeds.ToBytes()
        };
    }

    /// <summary>
    /// Lets a trap that a player set off here go off, writing down what it rolls, and sends it to the partner with
    /// those dice for their game to roll the same: a mine leaps out, turns and lands by them (see
    /// <see cref="SharedDice"/>). A trap that it sets off in turn is sent before it, having gone off first; the dice
    /// of each roll go by the action that rolled, so it does not matter which goes off first over there. It is sent
    /// even if going off here broke, as it was before the dice went with it.
    /// </summary>
    /// <param name="trap">The update of the trap, from <see cref="OnWorldTriggerSwitch"/>.</param>
    /// <param name="goOff">Lets it go off.</param>
    private void SetOffWorldTrigger(CoopSaveUpdate trap, Action goOff) {
        try {
            trap.Amounts = [.. SharedDice.Record(goOff)];
        } finally {
            SendToMembers(trap);
            Logger.Info($"Sent the trap '{trap.ObjectPath}' going off to {GetCheckedNames()}");
        }
    }

    /// <summary>
    /// Sends a partner who has just walked into the room the ones of <see cref="WorldTriggerKinds"/> that went off here
    /// and stay that way until the room loads again (<see cref="WorldTriggerKind.Lasting"/>). Otherwise what goes off
    /// is only sent at the moment it does, which a partner who came in later never hears: the character that the room
    /// had them rescue stayed cowering in their game, and the conversation that follows was lost to them. Also that the
    /// local hero is maggoted (see CoopSave.Maggots), the looks of the deliveries it carries (see
    /// CoopSave.DeliveryLooks), how the things here that break and count as creatures stand (see
    /// CoopSave.BreakingCreatures), which of the groups of the room that let some of those creatures out at random are
    /// out (see CoopSave.RoomPicks), and where the creatures that every game runs by itself are and what they do (see
    /// CoopSave.OwnCreatures).
    /// </summary>
    /// <param name="player">The player who walked in.</param>
    /// <param name="cameIn">Whether they just came in, which their game loaded the room for, rather than were here
    /// already as this game came in or without this game having heard of them.</param>
    internal void OnPlayerEnterScene(ClientPlayerData player, bool cameIn) {
        // Their game makes the character of the local player anew, without the maggots of the local hero or the looks
        // of the deliveries it carries
        SendMaggotsTo(player);
        SendDeliveryLooksTo(player);

        // Their game has the creatures that every game runs by itself where the room starts them, and let out of
        // their groups as their game picked, before what the creatures here do comes
        SendOwnRoomTo(player);

        // The people that the local player talks to are busy in their game too (see CoopSave.NpcTalks)
        SendNpcTalksTo(player);

        // The heat lamps are whole in their game, which just loaded the room (see CoopSave.HeatLamps)
        if (cameIn) {
            try {
                RestoreHeatLamps(player, true);
            } catch (Exception e) {
                Logger.Warn($"Could not bring back the heat lamps for {player.Username}, who came in: {e.Message}");
            }
        }

        try {
            if (!_checkedMembers.Contains(player.Id) || GetCurrentMarker() is not { } marker ||
                !IsMember(player, marker)) {
                return;
            }

            // Switched off ones too, since some of these switch themselves off as they end
            foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None
                     )) {
                if (fsm == null || GetLastingGoneOffStateName(fsm) is not { } stateName) {
                    continue;
                }

                var path = ScenePath.Get(fsm.transform);
                Send(new CoopSaveUpdate {
                    TargetId = player.Id,
                    Kind = CoopSaveUpdateKind.WorldTrigger,
                    Scene = fsm.gameObject.scene.name,
                    ObjectPath = path,
                    FsmName = fsm.FsmName,
                    StateName = stateName
                });
                Logger.Info($"Sent '{path}', which went off here before {player.Username} came in, to them");
            }
        } catch (Exception e) {
            Logger.Warn($"Could not send what went off here to {player.Username}, who came in: {e.Message}");
        }

        // And the rings that the local player holds here (see CoopSave.PullRings), and the plates of doors that are
        // down here (see SendDownDoorPlatesTo). The plates that the local player stands on feel the local player's body
        // in their game (see FigureBody)
        try {
            if (_checkedMembers.Contains(player.Id) && GetCurrentMarker() is { } marker && IsMember(player, marker)) {
                SendRingHoldsTo(player);
                SendDownDoorPlatesTo(player);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not send the rings and plates held here to {player.Username}, who came in: {e.Message}");
        }

        // Their game loaded these from its own save, as a creature of a room that others are in is not
        if (cameIn) {
            try {
                if (_checkedMembers.Contains(player.Id) && GetCurrentMarker() is { } marker &&
                    IsMember(player, marker)) {
                    SendBreakingCreaturesTo(player);
                }
            } catch (Exception e) {
                Logger.Warn($"Could not send how the lanterns stand to {player.Username}, who came in: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Sends a member who walked into the room the plates of doors here that are down with nothing on them any more: in
    /// the member's game, which just loaded the room, such a plate was up, and the door that it opens shut (USER 12-04
    /// "123去修", D130). A plate of a timed door and one that stays down for good; not a lift's, which is the lift's
    /// (see OnLiftPlateActivate), nor one that went down here for a member who came in, whose game tells it. Each
    /// stands on itself there (see FigureBodyParts.PressAlone). A plate that someone still stands on goes down there
    /// under their body (see FigureBody).
    /// </summary>
    /// <param name="player">The member who walked in.</param>
    private void SendDownDoorPlatesTo(ClientPlayerData player) {
        var doors = new HashSet<TempPressurePlate>();
        foreach (var gate in UnityEngine.Object.FindObjectsByType<TempGate>(FindObjectsSortMode.None)) {
            doors.Add(gate.plate);
        }

        foreach (var plate in UnityEngine.Object.FindObjectsByType<PressurePlateBase>(FindObjectsSortMode.None)) {
            var door = plate is PersistentPressurePlate || plate is TempPressurePlate temp && doors.Contains(temp);
            if (!door || plate.col.enabled || plate.player == plate.gameObject) {
                continue;
            }

            var path = ScenePath.Get(plate.transform);
            Send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.WorldTrigger,
                Scene = plate.gameObject.scene.name,
                ObjectPath = path,
                StateName = ""
            });
            Logger.Info($"Sent the door plate '{path}', which is down here, to {player.Username}, who came in");
        }
    }

    /// <summary>
    /// The state that one of <see cref="WorldTriggerKinds"/> that lasts went off into here, or null if the FSM is none
    /// of them or hasn't gone off. One that switches itself off as it ends forgets its state as it goes off (it starts
    /// over when switched on), so it is known by being off, having run, while what it is in is on.
    /// </summary>
    private static string? GetLastingGoneOffStateName(PlayMakerFSM fsm) {
        var gameObject = fsm.gameObject;
        if (gameObject.activeInHierarchy) {
            return fsm.ActiveStateName is { } stateName && WorldTriggerGoneOffStateNames.Contains(stateName) &&
                   FindWorldTriggerKind(gameObject, fsm.FsmName, stateName) is { Lasting: true }
                ? stateName
                : null;
        }

        // One that its room keeps off never started, and one whose parent is off went off with it, not by itself
        if (gameObject.activeSelf || fsm.Fsm is not { Started: true } ||
            gameObject.transform.parent is { } parent && !parent.gameObject.activeInHierarchy) {
            return null;
        }

        foreach (var kind in WorldTriggerKinds) {
            if (kind is { Lasting: true, EndsSwitchedOff: true } && kind.FsmName == fsm.FsmName &&
                FindWorldTriggerKind(gameObject, fsm.FsmName, kind.GoneOffStateName) == kind) {
                return kind.GoneOffStateName;
            }
        }

        return null;
    }

    /// <summary>
    /// The partner walked into a trap, so the copy here goes off as well.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update, which names the trap by its path in its scene.</param>
    private void OnWorldTrigger(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) ||
            !_checkedMembers.Contains(player.Id)) {
            return;
        }

        // A plate of a door, which names no FSM, that is down in the game of a member who was here first (see
        // SendDownDoorPlatesTo): it goes down here too, unless something stands on it or it is down already
        if (update.FsmName.Length == 0) {
            if (ScenePath.Find(update.ObjectPath, update.Scene) is { activeInHierarchy: true } target &&
                target.GetComponent<PressurePlateBase>() is { } plate && plate.CanDepress && plate.col.enabled &&
                plate.player == null) {
                FigureBodyParts.PressAlone(plate);
                Logger.Info($"The door plate '{target.name}' goes down here, as it is down for {player.Username}");
            }

            return;
        }

        // The seeds that the partner's game rolled for the trap wait for its name here
        NamedSeeds.Read(update.Bytes);
        MonoBehaviourUtil.Instance.StartCoroutine(SpringWorldTrigger(
            player.Username, update.Scene, update.ObjectPath, update.FsmName, update.StateName, update.Amounts,
            update.Names.Count > 0 ? update.Names[0] : null
        ));
    }

    /// <summary>
    /// Sets a trap off, waiting for it if its room has only just loaded here.
    /// </summary>
    /// <param name="username">The name of the partner, for the log.</param>
    /// <param name="scene">The scene the trap is in.</param>
    /// <param name="path">The path of the trap in that scene.</param>
    /// <param name="fsmName">The name of the FSM that runs it.</param>
    /// <param name="goneOffStateName">The state it went into over there, which says which trap this is.</param>
    /// <param name="dice">The dice of the partner's game as it went off there.</param>
    /// <param name="rollName">The name it rolls under from then on in the partner's game, or null for none.</param>
    private IEnumerator SpringWorldTrigger(
        string username,
        string scene,
        string path,
        string fsmName,
        string goneOffStateName,
        List<int> dice,
        string? rollName
    ) {
        var until = Time.unscaledTime + WorldTriggerRetryTime;

        while (true) {
            // Nothing is kept for a partner who is somewhere else: almost all of these wait there again the next
            // time their room loads, so one that nobody here can see is one that never needed to happen here
            var target = ScenePath.Find(path, scene);
            if (target == null || !target.activeInHierarchy) {
                yield break;
            }

            if (FindWorldTriggerKind(target, fsmName, goneOffStateName) is not { } kind) {
                yield break;
            }

            var starting = false;
            foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
                if (fsm == null || fsm.FsmName != fsmName) {
                    continue;
                }

                if (IsWaitingWorldTrigger(fsm, kind)) {
                    ReplayWorldTrigger(fsm, kind, target.name, username, dice, rollName);

                    yield break;
                }

                starting |= IsStartingWorldTrigger(fsm, kind);
            }

            // Both players walking into the same room at once is how this is met: the one who got there first walks
            // into the trap while the room of the other is still starting up, and a trap that is still starting up
            // takes no events at all. Giving up on it is not a small loss - most of these are saved nowhere, so one
            // dropped here never happens here, and the two of them walk out onto different ground. Some wait a while
            // before they wait for a player, like a roof that waits a second first (review of the traps, 10-13).
            if (!starting || Time.unscaledTime > until) {
                yield break;
            }

            yield return null;
        }
    }

    /// <summary>
    /// Sends a waiting trap the event that sets it off, without letting that go back to the partner, with the dice
    /// that the partner's game had as it went off there.
    /// </summary>
    /// <param name="fsm">The FSM that runs the trap.</param>
    /// <param name="kind">What kind of trap it is.</param>
    /// <param name="name">The name of the trap, for the log.</param>
    /// <param name="username">The name of the partner, for the log.</param>
    /// <param name="dice">The dice of the partner's game.</param>
    /// <param name="rollName">The name the trap rolls under from then on in the partner's game, or null.</param>
    private void ReplayWorldTrigger(
        PlayMakerFSM fsm,
        WorldTriggerKind kind,
        string name,
        string username,
        List<int> dice,
        string? rollName
    ) {
        _replayingWorldTrigger = true;
        try {
            if (rollName is { Length: > 0 }) {
                SharedDice.RollByName(fsm.gameObject, rollName);
            }

            var keptOff = kind.KeepOffThePlayer ? KeepTrapOffThePlayer(fsm) : 0;
            SharedDice.Throw(dice, () => {
                if (kind.EventName.Length == 0) {
                    fsm.SetStateAsItRuns(kind.GoneOffStateName);
                } else {
                    fsm.SendEvent(kind.EventName);
                }
            });
            Logger.Info(
                keptOff > 0
                    ? $"Set off '{name}' the way {username} did, without the {keptOff} of its actions about them"
                    : $"Set off '{name}' the way {username} did"
            );
        } catch (Exception e) {
            Logger.Warn($"Could not set off '{name}' the way the partner did: {e.Message}");
        } finally {
            _replayingWorldTrigger = false;
        }
    }

    /// <summary>
    /// Whether a state machine is of one of the kinds of traps that the game of the player who sets one off tells the
    /// others of (see WorldTriggerKinds), whichever state it is in: the bodies of other players are kept from them (see
    /// FigureBodyRules), or they would go off twice.
    /// </summary>
    internal static bool IsWorldTrigger(PlayMakerFSM machine) {
        var name = machine.gameObject.name;
        foreach (var kind in WorldTriggerKinds) {
            if (kind.FsmName != machine.FsmName) {
                continue;
            }

            foreach (var prefix in kind.NamePrefixes) {
                if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// What kind of trap an object is, or null if it is none of them or is one that is driven by something the two
    /// games already agree about.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="fsmName">The name of the FSM in question.</param>
    /// <param name="goneOffStateName">The state that says it has gone off.</param>
    private static WorldTriggerKind? FindWorldTriggerKind(
        GameObject gameObject,
        string fsmName,
        string goneOffStateName
    ) {
        // A boulder that a trap makes when it springs has no copy over there to bring down, and anything belonging
        // to a boss fight is set off by the fight in both games already
        var name = gameObject.name;
        if (name.Contains(BoulderSummonedPart)) {
            return null;
        }

        // The kind before the parents: some of the states these go into, such as "Antic", are ones that creatures
        // go into all the time, and none of those is one of these
        if (MatchWorldTriggerKind(name, fsmName, goneOffStateName) is not { } kind) {
            return null;
        }

        for (var parent = gameObject.transform.parent; parent != null; parent = parent.parent) {
            if (parent.name.StartsWith(BossSceneNamePrefix, StringComparison.Ordinal)) {
                return null;
            }
        }

        return kind;
    }

    /// <summary>
    /// The kind of trap that objects of a name are, going by the FSM and the state that says it went off.
    /// </summary>
    private static WorldTriggerKind? MatchWorldTriggerKind(string name, string fsmName, string goneOffStateName) {
        foreach (var kind in WorldTriggerKinds) {
            if (kind.FsmName != fsmName || kind.GoneOffStateName != goneOffStateName) {
                continue;
            }

            foreach (var prefix in kind.NamePrefixes) {
                if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                    return kind;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Switches off, in the copy of a trap here, whatever it does to the player who set it off. In their game that
    /// player is them; here the same actions would take hold of the local player, who set nothing off. The copy only
    /// ever goes off once, so they stay off: the next time the room loads, it is a new copy.
    ///
    /// Unless the local player sits on it as well: on the bench that gives way, the partner sitting down sets it off,
    /// and the local player could sit down on it too while it is still coming down, or as the partner did. It then
    /// left them sitting in the air, with nothing to take them off a bench that was gone (USER 11-04 "我卡住了，卡在椅子
    /// 上了，但是椅子已经碎了，我坐在半空中"). So as it gets to each state that does something to its sitter, it looks
    /// whether the local player sits on it, and if they do, it does all of it to them.
    /// </summary>
    /// <returns>How many actions were switched off.</returns>
    private static int KeepTrapOffThePlayer(PlayMakerFSM fsm) {
        var hero = HeroController.instance;
        var switchedOff = new List<FsmStateAction>();
        var statesWithThem = new List<FsmState>();
        foreach (var state in fsm.FsmStates) {
            var before = switchedOff.Count;
            foreach (var action in state.Actions) {
                if (action is not { Enabled: true } || !IsAboutThePlayer(action, fsm.Fsm, hero)) {
                    continue;
                }

                action.Enabled = false;
                switchedOff.Add(action);
            }

            if (switchedOff.Count > before) {
                statesWithThem.Add(state);
            }
        }

        foreach (var state in statesWithThem) {
            FsmStateActionInjector.Inject(state, _ => TakeTheLocalSitterToo(fsm, switchedOff), 0, TrapSitterHookName);
        }

        return switchedOff.Count;
    }

    /// <summary>
    /// The name of the hook of a trap's copy that does to the local player what it does to its sitter, if they sit on it.
    /// </summary>
    private const string TrapSitterHookName = "Trap Sitter";

    /// <summary>
    /// The variable of a bench's FSMs that says that the local player sits on that bench: set as they sit down on it,
    /// cleared as the bench is cancelled under them.
    /// </summary>
    private const string AtThisBenchVariable = "At This Bench";

    /// <summary>
    /// Switches back on what a trap's copy does to its sitter, if the local player sits on one of its benches. The
    /// states still ahead then do it to them, as they would have, had their own sitting down set the trap off.
    /// </summary>
    /// <param name="trap">The FSM of the trap's copy.</param>
    /// <param name="keptOff">The actions about its sitter that were switched off, emptied once they are back on.</param>
    private static void TakeTheLocalSitterToo(PlayMakerFSM trap, List<FsmStateAction> keptOff) {
        if (keptOff.Count == 0) {
            return;
        }

        var sitting = false;
        foreach (var bench in trap.GetComponentsInChildren<PlayMakerFSM>(true)) {
            sitting |= bench.FsmVariables.FindFsmBool(AtThisBenchVariable) is { Value: true };
        }

        if (!sitting) {
            return;
        }

        foreach (var action in keptOff) {
            action.Enabled = true;
        }

        Logger.Info(
            $"'{trap.name}' takes the local player down as well, who sits on it: its {keptOff.Count} actions about " +
            $"its sitter are back on from '{trap.ActiveStateName}'"
        );
        keptOff.Clear();
    }

    /// <summary>
    /// Whether an action of a trap does something to the local player: moves, parents, frees or animates them, has the
    /// camera follow them or plays a sound on them - or sends an event to everything in the game that listens, which
    /// for the bench that gives way takes whoever sits on a bench off it.
    ///
    /// The object an action names is worked out through the FSM it belongs to, not through the action: an action only
    /// learns its FSM when its state is first entered, and these are states the copy has never been in.
    /// </summary>
    private static bool IsAboutThePlayer(FsmStateAction action, Fsm fsm, HeroController? hero) {
        if (action.GetType().Name == SendEventToRegisterTypeName) {
            return true;
        }

        if (hero == null) {
            return false;
        }

        foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            var target = field.GetValue(action) switch {
                FsmOwnerDefault owner => fsm.GetOwnerDefaultTarget(owner),
                FsmGameObject gameObject => gameObject.Value,
                _ => null
            };

            if (target != null && target.transform.IsChildOf(hero.transform)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an FSM belongs to a trap that is still set and waiting to be walked into. One that has already gone
    /// off, or has nothing left to do, is in none of its waiting states - which is what keeps a trap from going off
    /// twice when both players walk into it at once, and keeps one that resets from being sprung again by the echo
    /// of its own.
    /// </summary>
    private static bool IsWaitingWorldTrigger(PlayMakerFSM fsm, WorldTriggerKind kind) {
        return Array.IndexOf(kind.WaitingStateNames, fsm.ActiveStateName) >= 0 &&
               fsm.GetStateOrNull(kind.GoneOffStateName) != null;
    }

    /// <summary>
    /// Whether a trap is still on its way to the states it waits in, as its room starts up: not started yet, or in a
    /// state that its start leads to without going through one where it waits or goes off.
    /// </summary>
    private static bool IsStartingWorldTrigger(PlayMakerFSM machine, WorldTriggerKind kind) {
        if (machine.Fsm is not { } fsm) {
            return false;
        }

        if (!fsm.Started || fsm.ActiveState is not { } active) {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>();
        next.Enqueue(fsm.StartState);
        while (next.Count > 0) {
            var name = next.Dequeue();
            if (!seen.Add(name) || name == kind.GoneOffStateName || Array.IndexOf(kind.WaitingStateNames, name) >= 0) {
                continue;
            }

            if (name == active.Name) {
                return true;
            }

            foreach (var transition in fsm.GetState(name)?.Transitions ?? []) {
                if (transition.ToState is { Length: > 0 } to) {
                    next.Enqueue(to);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// One kind of trap that a player walking into it sets off.
    /// </summary>
    private sealed class WorldTriggerKind {
        public WorldTriggerKind(
            string[] namePrefixes,
            string fsmName,
            string eventName,
            string goneOffStateName,
            string[] fromStateNames,
            string[] waitingStateNames,
            bool keepOffThePlayer = false,
            bool lasting = false,
            bool endsSwitchedOff = false
        ) {
            NamePrefixes = namePrefixes;
            FsmName = fsmName;
            EventName = eventName;
            GoneOffStateName = goneOffStateName;
            FromStateNames = fromStateNames;
            WaitingStateNames = waitingStateNames;
            KeepOffThePlayer = keepOffThePlayer;
            Lasting = lasting;
            EndsSwitchedOff = endsSwitchedOff;
        }

        /// <summary>
        /// What the objects of this kind are called, of which the name of one starts with any of them. Everything a
        /// kind does is in one state machine shared by all of them, so the name is what tells them from the rest of
        /// the world.
        /// </summary>
        public string[] NamePrefixes { get; }

        /// <summary>
        /// The state machine that runs it.
        /// </summary>
        public string FsmName { get; }

        /// <summary>
        /// The event that sets it off, which the game itself sends when its own trigger sees the hero, or empty for one
        /// that no event takes from where it waits to where it goes off, whose state is set instead.
        /// </summary>
        public string EventName { get; }

        /// <summary>
        /// The state it goes into as it springs, which is how it is noticed here and how the partner knows which of
        /// these it was.
        /// </summary>
        public string GoneOffStateName { get; }

        /// <summary>
        /// The states it comes into <see cref="GoneOffStateName"/> from when a player set it off here. Anything else
        /// means it was already going off, which must not be sent again.
        /// </summary>
        public string[] FromStateNames { get; }

        /// <summary>
        /// The states it can still be set off from.
        /// </summary>
        public string[] WaitingStateNames { get; }

        /// <summary>
        /// Whether it does things to the player who set it off, which the copy here must not do to the local player.
        /// Those are switched off before it is set off here (<see cref="KeepTrapOffThePlayer"/>), so for these the
        /// event sent by hand plays everything of the trap except what happens to that player.
        /// </summary>
        public bool KeepOffThePlayer { get; }

        /// <summary>
        /// Whether it stays gone off until its room loads again, in <see cref="GoneOffStateName"/> or switched off
        /// (<see cref="EndsSwitchedOff"/>), so that a partner who walks in afterwards is sent it too
        /// (<see cref="OnPlayerEnterScene"/>).
        /// </summary>
        public bool Lasting { get; }

        /// <summary>
        /// Whether going off ends with it switching its own object off, which also makes its FSM forget its state, so
        /// one that lasts is found by being off rather than by its state.
        /// </summary>
        public bool EndsSwitchedOff { get; }
    }
}
