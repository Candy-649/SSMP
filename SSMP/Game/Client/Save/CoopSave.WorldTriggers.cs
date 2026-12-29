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
/// about how it looks when a room loads. Most of what is here is saved nowhere, or only until the next rest. It waits
/// there again the next time the room loads, so there is nothing to put in the save and nothing to send to a partner in
/// another room - only the moment itself, while both of them are there to see it.
///
/// One who comes in later is told of what went off here for good, whatever set it off (see
/// <see cref="SendGoneOffTo"/>): theirs is as the game has it once it went off, where the game knows such a state, and
/// goes off again otherwise. Before, a trap that went off while they were still loading the room, or before they came,
/// waited in their game for good (the user, 12-22).
///
/// What a trap rolls as it goes off, like where a mine lands, comes from the dice of the room, the same in every game
/// (see <see cref="RoomRollNameOf"/>).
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
    /// The states in which a floor that crumbles or sinks under a player, and comes back a moment later, starts to give
    /// way.
    /// </summary>
    private static readonly HashSet<string> OwnFloorGivesWayStateNames = new(StringComparer.Ordinal) {
        "Crumble Antic", "Drop Antic", "Break Antic"
    };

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
        // that was switched off, both of which can still come down. One that fell into water, into lava or out of
        // reach switches itself off, and so is any that fell for one who comes in later, whom it could land on
        new(["Bone_Boulder"], "Control", "DROP", "Drop Antic", ["Idle", "Shake", "Drop Skip"],
            ["Idle", "Shake", "Idle Inert"], after: "Deactivate", endsSwitchedOff: true),

        // Floors that crumble under a player and come back a moment later are not here: each player has their own (see
        // PersonalPlaces). Breaking them together left the other player waiting for the floor, or falling into lava.

        // Spikes that come down from above as a player comes beneath them
        new(["Dust Trap Spike Dropper"], "Control", "FALL", "Fall Antic", ["Idle"], ["Idle"]),

        // Wires across a path, which tell their own spikes and stones to come down once they are walked through. The
        // pilgrim one looks first whether it is on the screen, so it is told once it was, as it is touched and as it is
        // cut, and breaks in every other game wherever its player is. Told of the touch, it asked the screen of the
        // player there: it stayed whole for one who was further off in the room, or came in away from it, and brought
        // its spikes down on them alone as they walked through it later (review of 84fc8f8b)
        new(["Swamp Trap Wire"], "Control", "TOUCH", "Touch", ["Idle"], ["Idle"], after: "Activated"),
        new(["Pilgrim Trap Wire"], "Control", "", "Touch", ["Cam Check"], ["Idle"]),
        new(["Pilgrim Trap Wire"], "Control", "", "Snap", ["Cam Check 2"], ["Idle"]),

        // A mine that throws itself at a player who comes within its sight, and is gone once it burst
        new(["Trapper Barb Trap Landmine"], "Control", "ATTACK", "Throw Out", ["Dormant"], ["Dormant"],
            after: "Break End"),

        // Jaws on the ground that snap shut at a player who walks into them, or at a strike, and hold that player until
        // they let go, once. Each game has its own, which catches its own player in it, as a game of one does; set off
        // in one game, they snap in every other at whoever is in them there (the 11-08 verdict). Before, they were the
        // walking mites' (kept by name), and those of every game but the scene host's never snapped at the player in
        // them. Set by its state, not by TINK: its gleam takes no event, and one that gleamed as the word came stayed
        // open. Snapped at a mite that walked in, they snap in every other game too, whose own mite died at the word of
        // its death on its way there and would never walk in: the jaws there snap on nothing (its InstaDeath of the
        // mite it holds holds none)
        new(["Mite Trap"], "Control", "", "Antic", ["Idle", "Mite?"], ["Idle", "Gleam"], after: "Activated"),
        new(["Mite Trap"], "Control", "", "Antic Q", ["Snap Mite"], ["Idle", "Gleam"], after: "Activated"),

        // Things overhead that a player walking under brings down or wakes
        new(["Drop Bell"], "Control", "DROP", "Drop Antic", ["Idle"], ["Idle"]),
        new(["Zap Worm Lightning"], "Control", "ALERT", "Do Zaps", ["Idle"], ["Idle"]),
        new(["Lava_Waterfall Set"], "Control", "ALERT", "Lava 1", ["Wait For Range"], ["Wait For Range"]),

        // A ledge that breaks away. It is written into the save as well, so a partner in another room gets it when
        // their own room loads; this is only about seeing it happen while both are standing there.
        new(["Abyss_Weaver_Hanging_Plat"], "Break Control", "ENTER", "Tendrils Up", ["Idle"], ["Idle"],
            after: "Activated"),

        // A chunk of a pillar that breaks off and falls as a player strikes it (FsmScan --hazards), which it hears as
        // the same event as a touch. A touch sets it off in every game by itself, by the partner's body; one that came
        // here first finds it falling already.
        new(["drop pillar_chunk"], "Control", "TOUCH", "Break Antic 1", ["Idle"], ["Idle"], after: "Activated"),

        // A roof that bursts open as a player walks under it, letting in the creatures that wait above, once
        new(["Dock Bomber Ambush"], "Control", "ENTER", "Explode", ["Idle"], ["Idle"]),

        // A bench that gives way under whoever sits on it and drops them down with it. It is written into the save as
        // well; this is the floor going here as it goes over there. The copy here only falls: taking the sitter off
        // the bench, carrying them down, the camera on them and handing them back their controls are about them.
        new(["Fake Bench Collapser"], "Control", "FAKE BENCH SIT", "Antic", ["Idle"], ["Idle"], after: "Activate",
            keepOffThePlayer: true),

        // A sickle that swings down at a bench as a player sits on it, or that a plate sets swinging. The bench of one
        // room sets it off by sitting the player down itself, with all that is about them, which has nothing here to
        // send: the sickle is, and it swings here too at whoever stands there (the user, 12-17). A plate that sets one
        // off goes down in every game by itself, by the partner's body, and sets it off there; whichever comes second
        // finds the sickle swinging already.
        new(["Hunter Sickle Trap"], "Control", "ACTIVATE", "Pre Delay", ["Idle", "Tink Up", "Tink Down"],
            ["Idle", "Tink Up", "Tink Down"]),

        // Not a trap, but it goes the same way: a character cowering among creatures, who stops once none of them is
        // left. The room counts what is still in the group of those creatures every few seconds. There is no event
        // that takes it there from where it waits, so its state is set. It stays rescued until the room loads again,
        // so a partner who walks in later is told too, or they never have the conversation that follows.
        new(["Courier Scene"], "Save Courier", "", "Send Event", ["Count Enemies"], ["Idle", "Count Enemies"]),

        // Not a trap either: a flea asleep in the open, which wakes and flies off as a player walks into it, sings near
        // it or strikes it in sight of it. Only the game of the player who woke it saw that. The other was told only
        // that it was saved, which its flea reads as it settles back to sleep, as a strike that it cannot see puts it
        // back, and there it vanished without flying off (the user, 11-12). The game of a player who walks in
        // afterwards has it gone, as the save says.
        new(["Flea Rescue Sleeping"], "Call Out", "RESCUE", "Rescue 1", ["Sleeping", "Range Check", "Check LOS"],
            ["Sleeping", "Range Check", "Check LOS"]),

        // Crows perched about a room for show, which fly off when the crows there that fight wake up, and are gone
        // until the room loads again. While both players are in the room the waking plays in both games, so nothing is
        // sent at the moment itself. A partner who walked in later had them perched again with nothing left to wake
        // them, and walking up to them did nothing; now they are sent the ones that flew, which fly off as they come in.
        new(["FlyAway Crow"], "Control", "FLY AWAY", "Deactivate", [], ["Init", "Idle L", "Idle R"],
            endsSwitchedOff: true),

        // Nor are the two characters who come out where nobody was at a song played near them, and go back in once no
        // player is near (see GamePatcher.OnAlertRangeGetUnalertTime and GamePatcher.NpcZones). Only a game whose
        // player was in the room for the song had them out: the partner who came in later found nobody there (the
        // user, 12-30)
        new(["Mr Mushroom NPC"], "Control", "", "To Idle", ["Appearing", "Queue Hit"],
            ["Hidden", "Appearing", "Disappearing"], comesOut: true),
        new(["Slab Prisoner"], "Dialogue", "", "Sing End", ["Appear"],
            ["Hidden", "Small Rumbling", "Appear", "Disappear"], after: "Idle", comesOut: true),

        // What takes the blows of every player in every game until it breaks, by a count of its own: a cage that holds
        // a creature, and the one that a trap drops on a player, which stands there until it is struck to pieces. One
        // who came in while it was struck has none of those blows in their game, so it is told as it breaks. A cage
        // that dropped before they came stands there in their game as well, without them caught in it: before the
        // plates, which take one that still waits overhead for gone as they are put down (the user, 12-23)
        new(["Enemy Break Cage"], "Control", "", "Break", ["Hit"], ["Idle", "Hit Dir", "Hit L", "Hit R", "Hit"]),
        new(["Hunter Trap Cage"], "Control", "", "Break", ["Hit"],
            ["Pause", "Init", "Range Check", "Capture", "Miss", "Idle", "Hit", "Heavy Break"], after: "Activated"),
        new(["Hunter Trap Cage"], "Control", "", "Miss", [], ["Pause", "Init"]),

        // Spools and sacks that float on water or in the air and break at a blow, and signposts, which a heavy blow
        // breaks, or their fall as a blow sends them over a ledge: nothing is left of them
        new(["Float spool", "Float Spool", "Float Sack"], "Destroy", "", "Destroy", [], ["Init", "Idle"],
            endsSwitchedOff: true),
        new(["caravan_signpost"], "Hit Animate", "", "Break", [], ["Idle"], endsSwitchedOff: true),

        // What every game's own player and the bodies of the others set off by themselves (see FigureBodyRules), so
        // that nothing is sent at the moment itself either: spikes that a step brings out of the floor, a boat that
        // fires its flares, plates that set off what they are wired to, cages that drop, and floors and platforms that
        // give way. A cage or a plate that the save has gone off until the next rest is so in the game of a player who
        // was there alone.
        new(["Dust Trap Spike Plate"], "Control", "STEP", "Step", [], ["Idle"]),
        new(["Pirate_Flare_Volley"], "Control", "ENTER", "Fire Flares", [], ["Idle"]),
        new(["Hunter Trap Plate"], "Control", "", "Step", [], ["Idle"], after: "Activated"),
        new(["Plat Collider"], "Detect Landing", "", "Break", [], ["Idle"], after: "Activated"),
        new(["Collapser Small", "Pipe_Vent_Hatch Broken"], "Control", "BREAK", "Antic", [], ["Idle"],
            after: "Activate"),
        new(["Chain Drop Platform"], "Control", "LAND", "Break Antic", [], ["Idle"], after: "Activate")
    ];

    /// <summary>
    /// The states that a trap going off puts it into, of those of <see cref="WorldTriggerKinds"/> that the others are
    /// told of as they go off.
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
    /// Collects the states of <see cref="WorldTriggerKinds"/> that say a trap has gone off.
    /// </summary>
    private static HashSet<string> BuildWorldTriggerGoneOffStateNames() {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in WorldTriggerKinds) {
            if (kind.IsTold) {
                names.Add(kind.GoneOffStateName);
            }
        }

        return names;
    }

    /// <summary>
    /// Makes the update that sends a trap that a player set off here to the partner, if the change of state is a trap
    /// going off. Called from the hook on changes of FSM state that <see cref="RegisterInteractionHooks"/> puts in
    /// place, because one hook on it is enough, before the change: the trap goes off in the change, and the update
    /// goes once it has (see <see cref="SetOffWorldTrigger"/>).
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

        return WorldTriggerWord(gameObject, fsm.Name, toState.Name);
    }

    /// <summary>
    /// Writes down what has a floor that the local player has to themselves (see <see cref="PersonalPlaces"/>) start to
    /// give way: the player on it or at its side, or a blow, which rising lava deals it too as it gets there.
    /// </summary>
    private void LogOwnFloor(Fsm fsm, FsmState toState) {
        if (!OwnFloorGivesWayStateNames.Contains(toState.Name) || fsm.GameObject is not { } floor ||
            !PersonalPlaces.IsThingPart(floor)) {
            return;
        }

        var lava = _lavaChase is { } chase && chase.Riser != null ? $", the lava at {GetLavaY(chase):F1}" : "";
        Logger.Info(
            $"[Floors] '{floor.name}' at {(Vector2) floor.transform.position} starts to give way, from " +
            $"'{fsm.ActiveStateName}' by {fsm.LastTransition?.EventName}, with the local player at " +
            $"{(Vector2) HeroController.instance.transform.position}{lava}"
        );
    }

    /// <summary>
    /// The update that a trap goes off, or went off, with the state that it is to go into in the other game.
    /// </summary>
    private static CoopSaveUpdate WorldTriggerWord(GameObject gameObject, string fsmName, string stateName) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.WorldTrigger,
            Scene = gameObject.scene.name,
            ObjectPath = ScenePath.Get(gameObject.transform),
            FsmName = fsmName,
            StateName = stateName
        };
    }

    /// <summary>
    /// Lets a trap that a player set off here go off, and sends it to the others. A trap that it sets off in turn is
    /// sent before it, having gone off first. It is sent even if going off here broke.
    /// </summary>
    /// <param name="trap">The update of the trap, from <see cref="OnWorldTriggerSwitch"/>.</param>
    /// <param name="goOff">Lets it go off.</param>
    private void SetOffWorldTrigger(CoopSaveUpdate trap, Action goOff) {
        try {
            goOff();
        } finally {
            SendToMembers(trap);
            Logger.Info($"Sent the trap '{trap.ObjectPath}' going off to {GetCheckedNames()}");
        }
    }

    /// <summary>
    /// Sends a member who has just walked into the room the ones of <see cref="WorldTriggerKinds"/> that went off here
    /// for good, or until the room loads again. What goes off is only sent at the moment it does, or not at all where
    /// every game has it go off by itself, which one who was still loading the room, or came later, never hears: a
    /// trap waited in their game that was sprung here, and a character that the room had them rescue stayed cowering
    /// there, so that the conversation that follows was lost to them.
    /// </summary>
    /// <param name="player">The member who walked in.</param>
    private void SendGoneOffTo(ClientPlayerData player) {
        // Switched off ones too, since some of these switch themselves off as they end. In the order of the kinds, as
        // one can set off another where it is put
        var gone = new List<(PlayMakerFSM Machine, WorldTriggerKind Kind)>();
        foreach (var machine in RoomParts.All<PlayMakerFSM>()) {
            if (machine != null && FindGoneOffKind(machine) is { } kind) {
                gone.Add((machine, kind));
            }
        }

        foreach (var (fsm, kind) in gone.OrderBy(found => Array.IndexOf(WorldTriggerKinds, found.Kind))) {
            var stateName = kind.AfterStateName is { } after && fsm.GetStateOrNull(after) != null
                ? after
                : kind.GoneOffStateName;
            var word = WorldTriggerWord(fsm.gameObject, fsm.FsmName, stateName);
            word.TargetId = player.Id;
            word.Key = IsResetInSave(fsm.GetComponent<PersistentBoolItem>()) ? ResetInSavesKey : 0;
            Send(word);
            Logger.Info(
                $"Sent '{word.ObjectPath}', which went off here before {player.Username} came in, to them, to go into " +
                $"'{stateName}'"
            );
        }
    }

    /// <summary>
    /// Sends a member who walked into the room the plates of doors here that are down with nothing on them any more: in
    /// the member's game, which just loaded the room, such a plate was up, and the door that it opens shut (the user,
    /// 12-04, D130). A plate of a timed door and one that stays down for good; not a lift's, which is the lift's (see
    /// OnLiftPlateActivate), nor one that went down here for a member who came in, whose game tells it. Each stands on
    /// itself there (see FigureBodyParts.PressAlone). A plate that someone still stands on goes down there under their
    /// body (see FigureBody).
    /// </summary>
    /// <param name="player">The member who walked in.</param>
    private void SendDownDoorPlatesTo(ClientPlayerData player) {
        var doors = new HashSet<TempPressurePlate>();
        foreach (var gate in RoomParts.Active<TempGate>()) {
            doors.Add(gate.plate);
        }

        foreach (var plate in RoomParts.Active<PressurePlateBase>()) {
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
    /// The one of <see cref="WorldTriggerKinds"/> by which a state machine went off here for good, or null if it is of
    /// none of them, waits, or comes back to wait by itself, but for one that is out here now. One that switches itself
    /// off as it ends forgets its state as it goes off (it starts over when switched on), so it is known by being off,
    /// having run, while what it is in is on. Not one that each player has to themselves.
    /// </summary>
    private static WorldTriggerKind? FindGoneOffKind(PlayMakerFSM machine) {
        var gameObject = machine.gameObject;
        if (machine.Fsm is not { Started: true } fsm ||
            FindWorldTriggerKind(gameObject, machine.FsmName) == null || PersonalPlaces.Contains(gameObject)) {
            return null;
        }

        var isOff = !gameObject.activeSelf &&
                    (gameObject.transform.parent is not { } parent || parent.gameObject.activeInHierarchy);
        return MatchWorldTriggerKinds(gameObject.name, machine.FsmName, null).FirstOrDefault(
            kind => fsm.GetState(kind.GoneOffStateName) != null &&
                    (!gameObject.activeInHierarchy ? kind.EndsSwitchedOff && isOff
                        : kind.ComesOut ? IsOut(gameObject, fsm, kind)
                        : IsGoneForGood(fsm, kind))
        );
    }

    /// <summary>
    /// Whether a character who comes out at a song is out: drawn, and in none of the states before they are.
    /// </summary>
    private static bool IsOut(GameObject gameObject, Fsm fsm, WorldTriggerKind kind) =>
        gameObject.GetComponent<MeshRenderer>().enabled &&
        Array.IndexOf(kind.WaitingStateNames, fsm.ActiveStateName) < 0;

    /// <summary>
    /// Whether no way leads from where the FSM of a trap is back to a state that it waits in.
    /// </summary>
    private static bool IsGoneForGood(Fsm fsm, WorldTriggerKind kind) {
        if (fsm.ActiveState is not { } active) {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>();
        next.Enqueue(active.Name);
        while (next.Count > 0) {
            var name = next.Dequeue();
            if (!seen.Add(name)) {
                continue;
            }

            if (Array.IndexOf(kind.WaitingStateNames, name) >= 0) {
                return false;
            }

            foreach (var way in fsm.GetState(name)?.Transitions ?? []) {
                next.Enqueue(way.ToState);
            }
        }

        return true;
    }

    /// <summary>
    /// The partner walked into a trap, so the copy here goes off as well.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update, which names the trap by its path in its scene.</param>
    private void OnWorldTrigger(ClientPlayerData player, CoopSaveUpdate update) {
        // Also from a member who is in the save while this game still finishes the round: what went off before they met
        // comes once the round is through in the member's game (see CoopSave.Newcomers)
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player)) {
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

        MonoBehaviourUtil.Instance.StartCoroutine(SpringWorldTrigger(
            player.Username, update.Scene, update.ObjectPath, update.FsmName, update.StateName,
            update.Key == ResetInSavesKey
        ));
    }

    /// <summary>
    /// Sets a trap off, waiting for it if its room has only just loaded here.
    /// </summary>
    /// <param name="username">The name of the partner, for the log.</param>
    /// <param name="scene">The scene the trap is in.</param>
    /// <param name="path">The path of the trap in that scene.</param>
    /// <param name="fsmName">The name of the FSM that runs it.</param>
    /// <param name="stateName">The state it is to go into, which says which trap this is.</param>
    /// <param name="isReset">Whether a rest has brought it back in the saves since (see
    /// <see cref="IsResetInSave"/>).</param>
    private IEnumerator SpringWorldTrigger(
        string username,
        string scene,
        string path,
        string fsmName,
        string stateName,
        bool isReset
    ) {
        var until = Time.unscaledTime + WorldTriggerRetryTime;

        while (true) {
            // Nothing is kept for a partner who is somewhere else: almost all of these wait there again the next
            // time their room loads, so one that nobody here can see is one that never needed to happen here
            var target = ScenePath.Find(path, scene);
            if (target == null || !target.activeInHierarchy) {
                yield break;
            }

            if (FindWorldTriggerKind(target, fsmName, stateName) is not { } kind) {
                yield break;
            }

            var starting = false;
            foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
                if (fsm == null || fsm.FsmName != fsmName) {
                    continue;
                }

                if (IsWaitingWorldTrigger(fsm, kind, stateName)) {
                    if (isReset) {
                        LeaveOutOfSave(fsm.GetComponent<PersistentBoolItem>());
                    }

                    ReplayWorldTrigger(fsm, kind, stateName, username);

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
    /// Sends a waiting trap the event that sets it off, without letting that go back to the partner, or puts it where it
    /// is once it went off (see <see cref="WorldTriggerKind.AfterStateName"/>), or takes it away, if it is one of those
    /// that only one who comes in is told of and nothing is left of it: its end played for them as they came in, with
    /// its sound and its shake.
    /// </summary>
    /// <param name="fsm">The FSM that runs the trap.</param>
    /// <param name="kind">What kind of trap it is.</param>
    /// <param name="stateName">The state it is to go into.</param>
    /// <param name="username">The name of the partner, for the log.</param>
    private void ReplayWorldTrigger(PlayMakerFSM fsm, WorldTriggerKind kind, string stateName, string username) {
        var name = fsm.gameObject.name;
        var goesOff = stateName == kind.GoneOffStateName;
        var isGone = goesOff && kind is { IsTold: false, EndsSwitchedOff: true, EventName.Length: 0 };
        _replayingWorldTrigger = true;
        try {
            var keptOff = goesOff && kind.KeepOffThePlayer ? KeepTrapOffThePlayer(fsm) : 0;
            if (isGone) {
                fsm.gameObject.SetActive(false);
            } else if (goesOff && kind.EventName.Length > 0) {
                fsm.SendEvent(kind.EventName);
            } else {
                if (kind.ComesOut && fsm.GetComponentInChildren<NeedolinAppearTimeline>(true) is { } wayOut) {
                    // Out to the end: they go back in by the same way run backwards, which ends only if it was begun
                    wayOut.currentTime = wayOut.maxTime;
                }

                fsm.SetStateAsItRuns(stateName);
            }

            Logger.Info(
                isGone ? $"'{name}' is gone here, as it is for {username}"
                : !goesOff ? $"'{name}' is in '{stateName}' here, as it went off for {username} before"
                : keptOff > 0 ? $"Set off '{name}' the way {username} did, without the {keptOff} of its actions about them"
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
            if (!kind.IsTold || kind.FsmName != machine.FsmName) {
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
    /// <param name="stateName">The state that says it has gone off, or null for a trap in any state.</param>
    private static WorldTriggerKind? FindWorldTriggerKind(
        GameObject gameObject,
        string fsmName,
        string? stateName = null
    ) {
        // A boulder that a trap makes when it springs has no copy over there to bring down, and anything belonging
        // to a boss fight is set off by the fight in both games already
        var name = gameObject.name;
        if (name.Contains(BoulderSummonedPart)) {
            return null;
        }

        // The kind before the parents: some of the states these go into, such as "Antic", are ones that creatures
        // go into all the time, and none of those is one of these
        if (MatchWorldTriggerKinds(name, fsmName, stateName).FirstOrDefault() is not { } kind) {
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
    /// The kinds of trap that objects of a name are, going by the FSM and the state that says it went off, if any.
    /// </summary>
    private static IEnumerable<WorldTriggerKind> MatchWorldTriggerKinds(
        string name,
        string fsmName,
        string? stateName
    ) {
        return WorldTriggerKinds.Where(
            kind => kind.FsmName == fsmName &&
                    (stateName == null || kind.GoneOffStateName == stateName || kind.AfterStateName == stateName) &&
                    Array.Exists(kind.NamePrefixes, prefix => name.StartsWith(prefix, StringComparison.Ordinal))
        );
    }

    /// <summary>
    /// Switches off, in the copy of a trap here, whatever it does to the player who set it off. In their game that
    /// player is them; here the same actions would take hold of the local player, who set nothing off. The copy only
    /// ever goes off once, so they stay off: the next time the room loads, it is a new copy.
    ///
    /// Unless the local player sits on it as well: on the bench that gives way, the partner sitting down sets it off,
    /// and the local player could sit down on it too while it is still coming down, or as the partner did. It then left
    /// them sitting in the air, with nothing to take them off a bench that was gone (the user, 11-04). So as it gets to
    /// each state that does something to its sitter, it looks whether the local player sits on it, and if they do, it
    /// does all of it to them.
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
    private static bool IsWaitingWorldTrigger(PlayMakerFSM fsm, WorldTriggerKind kind, string stateName) {
        return Array.IndexOf(kind.WaitingStateNames, fsm.ActiveStateName) >= 0 && fsm.GetStateOrNull(stateName) != null;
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
            string? after = null,
            bool keepOffThePlayer = false,
            bool endsSwitchedOff = false,
            bool comesOut = false
        ) {
            NamePrefixes = namePrefixes;
            FsmName = fsmName;
            EventName = eventName;
            GoneOffStateName = goneOffStateName;
            FromStateNames = fromStateNames;
            WaitingStateNames = waitingStateNames;
            AfterStateName = after;
            KeepOffThePlayer = keepOffThePlayer;
            EndsSwitchedOff = endsSwitchedOff;
            ComesOut = comesOut;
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
        /// means it was already going off, which must not be sent again. None for one that every game has go off by
        /// itself.
        /// </summary>
        public string[] FromStateNames { get; }

        /// <summary>
        /// Whether the others are told of one as it goes off. The bodies of other players are kept from these (see
        /// FigureBodyRules), or they would go off twice.
        /// </summary>
        public bool IsTold => FromStateNames.Length > 0;

        /// <summary>
        /// The states it can still be set off from.
        /// </summary>
        public string[] WaitingStateNames { get; }

        /// <summary>
        /// The state that the game puts it into as its room loads where it went off before, without any of the show of
        /// it, which one of a member who walks in later goes into (see <see cref="SendGoneOffTo"/>); or null for one
        /// that has none, which goes off again there.
        /// </summary>
        public string? AfterStateName { get; }

        /// <summary>
        /// Whether it does things to the player who set it off, which the copy here must not do to the local player.
        /// Those are switched off before it is set off here (<see cref="KeepTrapOffThePlayer"/>), so for these the
        /// event sent by hand plays everything of the trap except what happens to that player.
        /// </summary>
        public bool KeepOffThePlayer { get; }

        /// <summary>
        /// Whether going off can end with it switching its own object off, which also makes its FSM forget its state, so
        /// that it is found by being off rather than by its state.
        /// </summary>
        public bool EndsSwitchedOff { get; }

        /// <summary>
        /// Whether going off is a character coming out, who goes back to wait by themselves: one who comes into the
        /// room is told of them for as long as they are out (see <see cref="IsOut"/>).
        /// </summary>
        public bool ComesOut { get; }
    }
}
