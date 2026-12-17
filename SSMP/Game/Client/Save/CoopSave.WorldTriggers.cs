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
/// It cannot be fixed where it goes wrong. The partner's body is on the layer everything else is on and carries no tag,
/// and every one of these traps asks for the player's own layer or tag by number - so none of them can see it. It was
/// on the player's layer once and was deliberately moved off, because on that layer it set off doors and prompts that
/// belong to whoever is playing. So the trap is not made to see them; what it did is carried over and done again here.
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
    /// The traps that a player walking into them sets off, each named by what its objects are called and by the one
    /// event that sets it going.
    ///
    /// Every one of these has the same shape, which is why one table covers them: a state it waits in, and a single
    /// event that takes it out of that state and plays the whole thing - the shake, the dust, the camera, whatever it
    /// drops and whatever it leaves behind. Sending that event by hand is the trap going off, not an imitation of it.
    ///
    /// Only the detector is listed, never what it sets going. A wire tells its spikes to fall and a plate tells its
    /// device to swing, through events of their own, and those follow from the one sent here without being asked.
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

        // Spikes that a step brings out of the floor, and spikes that a step brings down from above
        new(["Dust Trap Spike Plate"], "Control", "STEP", "Step", ["Idle"], ["Idle"]),
        new(["Dust Trap Spike Dropper"], "Control", "FALL", "Fall Antic", ["Idle"], ["Idle"]),

        // Wires across a path, which tell their own spikes and stones to come down once they are walked through.
        // The pilgrim one looks at the camera first, so replaying it for a partner who is off screen quietly does
        // nothing - which is the right answer anyway.
        new(["Swamp Trap Wire"], "Control", "TOUCH", "Touch", ["Idle"], ["Idle"]),
        new(["Pilgrim Trap Wire"], "Control", "TOUCH", "Cam Check", ["Idle"], ["Idle"]),

        // A plate that sets off whatever it is wired to, and a mine that throws itself
        new(["Hunter Trap Plate"], "Control", "STEP", "Cam Check", ["Idle"], ["Idle"]),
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

        // Floors and ledges that break away. These are written into the save as well, so a partner in another room
        // gets them when their own room loads; this is only about seeing it happen while both are standing there.
        new(["Collapser Small"], "Control", "BREAK", "Antic Type", ["Idle"], ["Idle"]),
        new(["Abyss_Weaver_Hanging_Plat"], "Break Control", "ENTER", "Tendrils Up", ["Idle"], ["Idle"]),

        // A platform hung on a chain that gives way under a player who lands on it and crushes whoever is below, and a
        // chunk of a pillar that breaks off and falls as a player touches or strikes it (FsmScan --hazards). Struck,
        // the platform breaks another way, which goes to the partner as any struck part of the room does (CoopHits).
        new(["Chain Drop Platform"], "Control", "LAND", "Break Antic", ["Idle"], ["Idle"]),
        new(["drop pillar_chunk"], "Control", "TOUCH", "Break Antic 1", ["Idle"], ["Idle"]),

        // A boat that fires a volley of flares as a player passes it, once
        new(["Pirate_Flare_Volley"], "Control", "ENTER", "Fire Flares", ["Idle"], ["Idle"]),

        // A roof that bursts open as a player walks under it, letting in the creatures that wait above, once
        new(["Dock Bomber Ambush"], "Control", "ENTER", "Explode", ["Idle"], ["Idle"]),

        // A bench that gives way under whoever sits on it and drops them down with it. It is written into the save as
        // well; this is the floor going here as it goes over there. The copy here only falls: taking the sitter off
        // the bench, carrying them down, the camera on them and handing them back their controls are about them.
        new(["Fake Bench Collapser"], "Control", "FAKE BENCH SIT", "Antic", ["Idle"], ["Idle"], keepOffThePlayer: true),

        // A sickle that swings down at a bench as a player sits on it, or that a plate sets swinging. The bench of one
        // room sets it off by sitting the player down itself, with all that is about them, which has nothing here to
        // send: the sickle is, and it swings here too at whoever stands there (USER 12-17 "任何一个玩家坐下就算坐下").
        // A plate that sets one off is sent as well, whichever word comes second finds the sickle swinging already.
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
    /// What an update of a plate says in place of the state a trap went into when the player got off it again before it
    /// went down. An update of a plate that says nothing there is the player stepping onto it.
    /// </summary>
    private const string PlateLeftName = "Left";

    /// <summary>
    /// What an update of a trap plate says in place of a state when the player stepped onto it while it was down
    /// already, so the step set nothing off. It keeps the plate down for them, but doesn't press one that is up: a
    /// plate that was still coming up in their game, or that something else of their game holds down, set nothing off
    /// there.
    /// </summary>
    private const string TrapPlateStoodName = "Stood";

    /// <summary>
    /// The members who stand on each trap plate here in their own games, for whom it stays down until the last of them
    /// got off (see <see cref="OnTrapPlateStep"/>). A plate pressed for a partner came up again on its own while the
    /// partner still stood on it, and a step onto it then set the trap off in one game only (review of fd8e3fd, 10-15).
    /// </summary>
    private readonly MemberHolds<TrapPressurePlate> _trapPlatesStoodOn = new();

    /// <summary>
    /// The trap plates that the local player stands on and that the members were told of, who are told again once the
    /// player got off.
    /// </summary>
    private readonly HashSet<TrapPressurePlate> _trapPlatesStoodOnHere = [];

    /// <summary>
    /// The members who stand on each plate here in their own games, for whom the plate stands on itself once, until the
    /// last of them got off (<see cref="OnWorldTrigger"/>). Two members on one plate, of whom the first stepped off,
    /// would otherwise let it up under the other.
    /// </summary>
    private readonly MemberHolds<PressurePlateBase> _platesStoodOn = new();

    /// <summary>
    /// Takes a member who left the room or the save off every plate they stood on, letting a plate up that nobody else
    /// stands on: their game sends no getting off for a plate of a room it left, as when they died on it or were carried
    /// off it (D48).
    /// </summary>
    private void ForgetPlatesOf(ushort id) {
        ForgetTrapPlatesOf(id);
        foreach (var plate in _platesStoodOn.Forget(id)) {
            if (plate != null && plate.player == plate.gameObject) {
                plate.OnTouchEnd(plate.gameObject);
            }
        }
    }

    /// <summary>
    /// Sends a member who walked into the room the plates here that the local player holds down, which were only sent
    /// as they were stepped on: in the member's game, a plate that the local player stood on before they came in was
    /// up, and the door that it opens shut (USER 12-04 "123去修"). Each stands on itself there as for a step, and gets
    /// off again as the local player's getting off is sent to the members: a plate going down under the local player,
    /// and a door's plate that went down, not for a member (see <see cref="OnWorldTrigger"/>), one of a timed door or
    /// one that stays down for good, whose save opens no door that is there already (review of 06f0f71). Not another
    /// plate that is down for a while: one that started a run of bounce pods would start it anew there (review of
    /// 06f0f71), and a lift's is the lift's (see OnLiftPlateActivate). A trap plate of the prison that the local player
    /// stands on is told as one that was down already: it stays down there for as long as the local player stands on
    /// it, once it goes down there, but is not pressed, which would set its trap off in their game alone, long after it
    /// went off here.
    /// </summary>
    /// <param name="player">The member who walked in.</param>
    private void SendPlatesTo(ClientPlayerData player) {
        var doors = new HashSet<TempPressurePlate>();
        foreach (var gate in UnityEngine.Object.FindObjectsByType<TempGate>(FindObjectsSortMode.None)) {
            doors.Add(gate.plate);
        }

        foreach (var plate in UnityEngine.Object.FindObjectsByType<PressurePlateBase>(FindObjectsSortMode.None)) {
            // A plate that came up again may keep whom it last felt as its player, with nothing on it, which its rise
            // marks as untouched (review of 06f0f71)
            var goingDown = plate.col.enabled && plate.isTouched && plate.player != null &&
                            plate.player != plate.gameObject;
            var door = plate is PersistentPressurePlate || plate is TempPressurePlate temp && doors.Contains(temp);
            var down = !plate.col.enabled && plate.player != plate.gameObject && door;
            if (!goingDown && !down) {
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
            Logger.Info(
                $"Sent the plate '{path}', which is {(goingDown ? "going down" : "down")} here, to {player.Username}, " +
                "who came in"
            );
        }

        foreach (var plate in UnityEngine.Object.FindObjectsByType<TrapPressurePlate>(FindObjectsSortMode.None)) {
            if (!IsLocalHeroIn(plate.tracker)) {
                continue;
            }

            // Their game hears the local player get off it too
            _trapPlatesStoodOnHere.Add(plate);
            var path = ScenePath.Get(plate.transform);
            Send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.WorldTrigger,
                Scene = plate.gameObject.scene.name,
                ObjectPath = path,
                StateName = TrapPlateStoodName
            });
            Logger.Info(
                $"Sent the trap plate '{path}', which the local player stands on, to {player.Username}, who came in"
            );
        }
    }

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
    /// Sends the player here stepping onto a plate, the moment the plate feels them, and stepping off it again before
    /// it went down. It is a trap like the others, only not an FSM: the game asks its own hero, so the plate stayed up
    /// for the player who did not stand on it. The partner's plate is stood on in turn by itself (see
    /// <see cref="OnWorldTrigger"/>) and goes through what this one does - the wait for its weight to stay on, going
    /// down, a door - a moment behind, and gives up where this one gave up. Every plate goes this way. A lift that a
    /// plate calls or unlocks is told only by the plate of the player who stood on it, and the other game takes it
    /// from the updates about the lift (see <see cref="OnLiftPlateActivate"/>).
    /// </summary>
    private void OnPlateTouch(
        Action<PressurePlateBase, GameObject> orig,
        PressurePlateBase self,
        GameObject toucher,
        bool leaving
    ) {
        // A plate stands on itself only for the partner. Getting off one that has gone down already changes nothing:
        // it has put its collider away by then
        var send = toucher != self.gameObject && (!leaving || self.player == toucher && self.col.enabled);
        orig(self, toucher);

        if (!send || _checkedMembers.Count == 0) {
            return;
        }

        var path = ScenePath.Get(self.transform);
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.WorldTrigger,
            Scene = self.gameObject.scene.name,
            ObjectPath = path,
            StateName = leaving ? PlateLeftName : ""
        });
        Logger.Info(
            leaving ? $"Sent getting off the plate '{path}' to the partner" : $"Sent the plate '{path}' to the partner"
        );
    }

    /// <summary>
    /// Whether a trap plate here is being pressed for a partner, whose press must not go back to them.
    /// </summary>
    private bool _pressingTrapPlateForPartner;

    /// <summary>
    /// Something stepped onto a trap plate of the prison or the last thing on it got off. The plate is no
    /// <see cref="PressurePlateBase"/>: it watches who is on it with a <see cref="TrackTriggerObjects"/>, goes down and
    /// sets off its trap - a blade that runs along its rail, or spikes - and comes up again a while after the last
    /// thing got off. It counts only the hero of its own game, so the trap went off only for the player who stepped on
    /// it. The local player's step and getting off are sent, and the partner's plate is stood on in turn (see
    /// <see cref="OnTrapPlateStep"/>): it goes down with the step that pressed this one and stays down until the player
    /// got off again. Each game runs its own trap, which hurts whoever is in its way there.
    /// </summary>
    private void OnTrapPlateInside(Action<TrapPressurePlate, bool> orig, TrapPressurePlate self, bool isInside) {
        var wasUp = self.dropRoutine == null;
        orig(self, isInside);
        if (_pressingTrapPlateForPartner) {
            return;
        }

        if (!isInside) {
            // Down for a member who still stands on it in their game, after the last thing here got off
            if (_trapPlatesStoodOn.IsHeld(self)) {
                self.canReturn = false;
            }

            if (_trapPlatesStoodOnHere.Remove(self) && _checkedMembers.Count > 0) {
                SendTrapPlateStep(self, PlateLeftName);
            }

            return;
        }

        if (_checkedMembers.Count == 0 || !IsLocalHeroIn(self.tracker) || !_trapPlatesStoodOnHere.Add(self)) {
            return;
        }

        // Only a step that starts the plate going down sets its trap off
        SendTrapPlateStep(self, wasUp && self.dropRoutine != null ? "" : TrapPlateStoodName);
    }

    /// <summary>
    /// Sends the local player stepping onto a trap plate, with whether the step pressed it, or getting off it.
    /// </summary>
    private void SendTrapPlateStep(TrapPressurePlate plate, string step) {
        var path = ScenePath.Get(plate.transform);
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.WorldTrigger,
            Scene = plate.gameObject.scene.name,
            ObjectPath = path,
            StateName = step
        });
        Logger.Info(
            step == PlateLeftName
                ? $"Sent getting off the trap plate '{path}' to the partner"
                : $"Sent the trap plate '{path}' to the partner{(step.Length == 0 ? "" : ", which was down already")}"
        );
    }

    /// <summary>
    /// A partner stepped onto a trap plate in their game or got off it. A step that pressed it there presses it here,
    /// so it goes down and sets its trap off here too, unless it is down already, as it would be under a second player.
    /// Either step keeps it down for as long as they stand on it, and it comes up once the last member got off and
    /// nothing here stands on it.
    /// </summary>
    private void OnTrapPlateStep(TrapPressurePlate plate, ClientPlayerData player, string step) {
        if (step == PlateLeftName) {
            if (_trapPlatesStoodOn.Release(plate, player.Id) && !_trapPlatesStoodOn.IsHeld(plate)) {
                LetTrapPlateUp(plate);
            }

            return;
        }

        if (!_trapPlatesStoodOn.Hold(plate, player.Id) || plate.plate == null) {
            return;
        }

        if (plate.dropRoutine != null) {
            plate.canReturn = false;
            Logger.Info($"{player.Username} stands on the trap plate '{plate.name}', which is down here already");
            return;
        }

        if (step == TrapPlateStoodName) {
            return;
        }

        _pressingTrapPlateForPartner = true;
        try {
            plate.OnInsideStateChanged(true);
        } finally {
            _pressingTrapPlateForPartner = false;
        }

        Logger.Info($"{player.Username} stepped on the trap plate '{plate.name}'");
    }

    /// <summary>
    /// Lets a trap plate that no member stands on any more come up, unless something here stands on it.
    /// </summary>
    private void LetTrapPlateUp(TrapPressurePlate? plate) {
        if (plate == null || plate.tracker != null && plate.tracker.IsInside) {
            return;
        }

        _pressingTrapPlateForPartner = true;
        try {
            plate.OnInsideStateChanged(false);
        } finally {
            _pressingTrapPlateForPartner = false;
        }
    }

    /// <summary>
    /// Takes a member off every trap plate here that they stood on, for a member who left the room or the save.
    /// </summary>
    private void ForgetTrapPlatesOf(ushort id) {
        foreach (var plate in _trapPlatesStoodOn.Forget(id)) {
            LetTrapPlateUp(plate);
        }
    }

    /// <summary>
    /// Whether the local hero is among what a trigger counts as inside it.
    /// </summary>
    private static bool IsLocalHeroIn(TrackTriggerObjects? tracker) {
        var hero = HeroController.instance != null ? HeroController.instance.transform : null;
        if (tracker == null || hero == null) {
            return false;
        }

        foreach (var inside in tracker.InsideGameObjects) {
            if (inside != null && (inside.transform == hero || inside.transform.IsChildOf(hero))) {
                return true;
            }
        }

        return false;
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

        // And the rings and the plates that the local player holds here (see CoopSave.PullRings, SendPlatesTo)
        try {
            if (_checkedMembers.Contains(player.Id) && GetCurrentMarker() is { } marker && IsMember(player, marker)) {
                SendRingHoldsTo(player);
                SendPlatesTo(player);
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

        // A plate, which names no FSM. It stands on itself for the partner and so does all that it does for a player on
        // it - waits for them to stay, goes down, opens the door, makes the call that three plates of a shrine count -
        // and gives up if they get off in time. Not one that the player here is on already, or that went down already.
        // Nothing gets off a plate that has gone down, so one that came up again may still stand on itself
        if (update.FsmName.Length == 0) {
            if (ScenePath.Find(update.ObjectPath, update.Scene) is not { activeInHierarchy: true } target) {
                return;
            }

            if (target.GetComponent<TrapPressurePlate>() is { } trapPlate) {
                OnTrapPlateStep(trapPlate, player, update.StateName);
                return;
            }

            if (target.GetComponent<PressurePlateBase>() is not { } plate) {
                return;
            }

            // The plate stands on itself for each member who stepped on it while it could feel them, and gets off
            // only once the last of them did. A member whose step it couldn't feel, like while the local player was
            // the one on it, is not counted: their game sends no getting off for a plate that never took them
            if (update.StateName == PlateLeftName) {
                if (_platesStoodOn.Release(plate, player.Id) && !_platesStoodOn.IsHeld(plate)) {
                    plate.OnTouchEnd(target);
                }
            } else if (plate.CanDepress && plate.col.enabled && (plate.player == null || plate.player == target)) {
                // Those counted on a plate that stands on nothing are left from a press that went down, whose getting
                // off never came: one of them kept it down here as a third member got off in time (review of 06f0f71)
                if (plate.player == null) {
                    _platesStoodOn.Drop(plate);
                }

                _platesStoodOn.Hold(plate, player.Id);
                plate.OnTouchStart(target);
                Logger.Info($"{player.Username} is on the plate '{target.name}'");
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
