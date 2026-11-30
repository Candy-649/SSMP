using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Objects of a room that pick at random how they start as the room loads: the beast of a bellway station starts
/// awake, or one time in five asleep. Each game picked for itself, so on about one visit in three the players saw it
/// asleep in one game and awake in the other (USER 11-04 "我们坐电梯切换房间的时候有时候看到钟道兽的形态不一致"). The
/// couriers who hand out deliveries pick the same way, and asleep they cannot be spoken to until a player sings to them
/// or strikes them: one player could talk to them and the other had no prompt (USER 11-14 "我朋友对话了我就对话不了了",
/// "直接没有对话的键").
///
/// Each game picks so by itself, alike: the pick rolls under the visit of the room, the same in every game (see
/// CoopSave.RoomVisits), which a game that comes in where someone is has as it loads, and the other ways out of where
/// the object picks go by each game's own save (USER 11-30 "如果进的房间还没有定房主，那就两个人都用骰子掷，如果已经定了
/// 房主了，房主就发过来那是那个种子的第几轮骰子"). Before, the scene host's game told the others how its started, which
/// they waited for where they picked, the way the room's machines went by the host's then (CoopSave.PacedMachines).
///
/// Only the beast is told still, which starts awake when it carried the scene host's player in, a way out of where it
/// picks that is no pick, which goes by a player: the scene host tells the others in the room as its own starts, and
/// whoever walks in later; the other game's beast starts that way, and where the word isn't there yet, waits for it
/// where it picks, for up to <see cref="StartPickWait"/>. Only the start: what a player does to such an object later,
/// the way they wake the beast, each game has as it comes.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long an object here waits where it picks for the scene host's word of how it started, in seconds, before it
    /// goes the way it picked. The host tells it as the local player walks in, which is as the room here is there: the
    /// word comes a round trip after that, well before an object here picks, unless the two games loaded the room
    /// within a round trip of each other, and then it comes as the host's own object picks.
    /// </summary>
    private const float StartPickWait = 3f;

    /// <summary>
    /// The objects that pick how they start, each by its name, its state machine that picks, the state where it picks,
    /// the states that its pick goes into, and the starts that the other ways out of that state come to: they aren't a
    /// pick, but are how the room has the object for whoever walks in after.
    /// </summary>
    private static readonly StartPickKind[] StartPickKinds = [
        // The beast of a bellway station: awake or asleep, by a pick of four to one, except at the one station where it
        // always sleeps. It wakes for a player who came by teleport without a pick, and is awake once it has carried a
        // player in.
        new(
            "Bone Beast NPC", "Interaction", "Start State", ["Wake Up", "Start Asleep"],
            new Dictionary<string, string> { ["Wait Finished Entering"] = "Wake Up" }
        ),

        // The couriers who hand out deliveries: awake, or one time in five asleep, when nobody can speak to them until
        // a player sings to them or strikes them
        new(
            "Couriers Quest Giver", "Dialogue", "Start State?", ["Idle", "Start Asleep"],
            new Dictionary<string, string>()
        )
    ];

    /// <summary>
    /// How each object of the room here that picks how it starts started in this game, by its key (see
    /// <see cref="StartPickKey"/>): as it picked, as the scene host's word had it, or as a way out of where it picks
    /// that isn't a pick has it, and whether it is of a kind that the others take a start from that is no pick of
    /// (see StartPickKind.HasOtherWays), which the scene host tells whoever walks in.
    /// </summary>
    private readonly Dictionary<string, (string Scene, string ObjectPath, string FsmName, string StateName, bool Told)>
        _startPicksHere = new();

    /// <summary>
    /// How the scene host's objects of the room started, by key, as its words said.
    /// </summary>
    private readonly Dictionary<string, string> _toldStartPicks = new();

    /// <summary>
    /// The objects here that wait where they pick for the scene host's word: the key, the object by its place, the
    /// state where it picks, the state that its own pick went to, and since when it waits, in unscaled time.
    /// </summary>
    private readonly Dictionary<Fsm, (string Key, (string Scene, string ObjectPath, string FsmName) Place,
        StartPickKind Kind, FsmState From, FsmState Own, float Since)> _heldStartPicks = new();

    /// <summary>
    /// The way each state machine of a person of the room here picks how it starts, or null for one that doesn't, as
    /// worked out the first time it changes state (see <see cref="FindPersonStartPick"/>).
    /// </summary>
    private readonly Dictionary<Fsm, StartPickKind?> _personStartPicks = new();

    /// <summary>
    /// The members that the scene host saw in the room as it last looked, by ID, so that it tells one who walks in.
    /// </summary>
    private readonly HashSet<ushort> _startPickMembers = [];

    /// <summary>
    /// The object that is let out of where it picks, into the scene host's start or its own, past the hook.
    /// </summary>
    private Fsm? _releasingStartPick;

    /// <summary>
    /// What a change of state out of the state where an object picks how it starts does (see
    /// <see cref="StartPickKinds"/>). Its start is noted; it picked under the visit of the room, alike in every game.
    /// The beast's is told to the others in the room by the scene host, or by a game with nobody else in the room. In
    /// another game, the beast goes the way the scene host's started instead of the way it picked, or waits where it is
    /// for the host's word. A way out that isn't a pick, like the beast carrying the local player in, goes as it goes.
    /// </summary>
    /// <param name="fsm">The state machine that changes state.</param>
    /// <param name="toState">The state it changes into.</param>
    /// <returns>The state it goes into, which may be another one, or null when it waits where it is.</returns>
    private FsmState? TakeStartPick(Fsm fsm, FsmState toState) {
        if (_checkedMembers.Count == 0 || MachineSwitchToStateField == null || fsm == _releasingStartPick ||
            fsm.ActiveState is not { } from || fsm.GameObject is not { } gameObject ||
            FindStartPickKind(gameObject, fsm, from) is not { } kind || kind.StartOf(toState.Name) is not { } start) {
            return toState;
        }

        (string Scene, string ObjectPath, string FsmName) place =
            (gameObject.scene.name, ScenePath.Get(gameObject.transform), fsm.Name);
        var key = StartPickKey(place.Scene, place.ObjectPath, place.FsmName);

        // A person of the room picks only as it starts: where it comes back to pick again, it goes as it picks
        if (kind.Found && _startPicksHere.ContainsKey(key)) {
            return toState;
        }

        // Its pick rolled under the visit of the room, alike in every game (see RoomRollNameOf): what the scene host's
        // game tells is a start that is no pick of it, which the others take, like the beast that carried its player in
        if (!kind.HasOtherWays) {
            NoteStartPick(
                key, place, start,
                kind.IsPick(toState.Name)
                    ? "as it picked under the visit of the room, as every game picks"
                    : $"as it went to '{toState.Name}'",
                false
            );
            return toState;
        }

        if (!kind.IsPick(toState.Name) || IsSceneHost?.Invoke() == true || !IsMemberInRoom()) {
            var how = kind.IsPick(toState.Name) ? "as it picked" : $"as it went to '{toState.Name}'";
            NoteStartPick(key, place, start, how, true);
            return toState;
        }

        if (_toldStartPicks.TryGetValue(key, out var told) && fsm.GetState(told) is { } toldState) {
            NoteStartPick(key, place, told, AsTheHostsDid(toState.Name, told), true);
            return toldState;
        }

        if (!_heldStartPicks.ContainsKey(fsm)) {
            _heldStartPicks[fsm] = (key, place, kind, from, toState, Time.unscaledTime);
            Logger.Info(
                $"'{place.ObjectPath}' in '{place.Scene}' waits where it picks how it starts for the word of how the " +
                $"scene host's started, rather than start as it picked, '{toState.Name}'"
            );
        }

        return null;
    }

    /// <summary>
    /// Notes how an object here started, says so, and in the scene host's game tells the others in the room, for one of
    /// a kind that they take a start from that is no pick of (see StartPickKind.HasOtherWays).
    /// </summary>
    private void NoteStartPick(
        string key,
        (string Scene, string ObjectPath, string FsmName) place,
        string stateName,
        string how,
        bool told
    ) {
        _startPicksHere[key] = (place.Scene, place.ObjectPath, place.FsmName, stateName, told);
        var tells = told && IsSceneHost?.Invoke() == true;
        Logger.Info(
            $"'{place.ObjectPath}' in '{place.Scene}' starts in '{stateName}' here, {how}" +
            (tells ? ", which the others in the room take" : "")
        );

        if (tells) {
            SendToRoomMembers(StartPickWord(_startPicksHere[key]));
        }
    }

    /// <summary>
    /// In the scene host's game, tells a member who walked into the room how the objects that pick how they start
    /// started here. In the other game, lets an object that waits where it picks go the host's way once the word came,
    /// or its own way once this game runs the room, or after <see cref="StartPickWait"/>.
    /// </summary>
    private void UpdateStartPicks() {
        if (IsSceneHost?.Invoke() == true) {
            TellStartPicksToWalkIns();
        } else {
            _startPickMembers.Clear();
        }

        if (_heldStartPicks.Count == 0) {
            return;
        }

        foreach (var (fsm, held) in _heldStartPicks.ToList()) {
            // Gone, or sent on from where it picks by something else meanwhile
            if (fsm.GameObject == null || fsm.ActiveState != held.From) {
                _heldStartPicks.Remove(fsm);
                continue;
            }

            string start;
            string how;
            if (_toldStartPicks.TryGetValue(held.Key, out var told) && fsm.GetState(told) != null) {
                start = told;
                how = AsTheHostsDid(held.Own.Name, told);
            } else if (IsSceneHost?.Invoke() == true || !IsMemberInRoom()) {
                start = held.Own.Name;
                how = "as it picked, since nobody else runs the room now";
            } else if (Time.unscaledTime - held.Since >= StartPickWait) {
                start = held.Own.Name;
                how = $"as it picked, since no word of how the scene host's started came in {StartPickWait} s";
            } else {
                continue;
            }

            _heldStartPicks.Remove(fsm);
            NoteStartPick(held.Key, held.Place, start, how, true);
            _releasingStartPick = fsm;
            try {
                fsm.SetStateAsItRuns(start);
            } finally {
                _releasingStartPick = null;
            }
        }
    }

    /// <summary>
    /// Tells a member who walked into the room of the scene host how the objects of the room that pick how they start
    /// started here, to everyone in the room. A member who left and comes back walks in anew.
    /// </summary>
    private void TellStartPicksToWalkIns() {
        var walkedIn = false;
        var inRoom = 0;
        foreach (var id in _checkedMembers) {
            if (_playerData.TryGetValue(id, out var member) && member.IsInLocalScene) {
                inRoom++;
                walkedIn |= _startPickMembers.Add(id);
            } else {
                _startPickMembers.Remove(id);
            }
        }

        // A player who is no longer one of them walks in anew if they come back
        if (_startPickMembers.Count != inRoom) {
            _startPickMembers.IntersectWith(_checkedMembers);
        }

        if (!walkedIn) {
            return;
        }

        foreach (var start in _startPicksHere.Values) {
            if (!start.Told) {
                continue;
            }

            Logger.Info(
                $"Telling the players who walked in that '{start.ObjectPath}' in '{start.Scene}' started in " +
                $"'{start.StateName}' here"
            );
            SendToRoomMembers(StartPickWord(start));
        }
    }

    /// <summary>
    /// Takes the scene host's word of how an object of the room started, which an object here that picks how it starts
    /// takes as it picks, or as it waits where it picks.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update, which names the object by its path in its scene.</param>
    private void OnStartPick(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !player.IsInLocalScene || IsSceneHost?.Invoke() != false) {
            return;
        }

        var key = StartPickKey(update.Scene, update.ObjectPath, update.FsmName);
        _toldStartPicks[key] = update.StateName;

        // One here that started another way already, before the word came, stays as it started
        var late = _startPicksHere.TryGetValue(key, out var start) && start.StateName != update.StateName
            ? $", where it started in '{start.StateName}' already, which stays"
            : "";
        Logger.Info(
            $"The scene host's '{update.ObjectPath}' in '{update.Scene}' started in '{update.StateName}'{late}"
        );
    }

    /// <summary>
    /// Forgets how the objects of the room started, for a new room.
    /// </summary>
    private void ResetStartPicks() {
        _startPicksHere.Clear();
        _toldStartPicks.Clear();
        _heldStartPicks.Clear();
        _startPickMembers.Clear();
        _personStartPicks.Clear();
        _releasingStartPick = null;
    }

    /// <summary>
    /// How an object here that starts the way the scene host's did started, for the log, by what it picked itself.
    /// </summary>
    private static string AsTheHostsDid(string picked, string told) {
        return picked == told
            ? "as the scene host's did, which it picked too"
            : $"as the scene host's did, rather than as it picked, '{picked}'";
    }

    /// <summary>
    /// The word of how an object of the room started.
    /// </summary>
    private static CoopSaveUpdate StartPickWord(
        (string Scene, string ObjectPath, string FsmName, string StateName, bool Told) start
    ) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.StartPick,
            Scene = start.Scene,
            ObjectPath = start.ObjectPath,
            FsmName = start.FsmName,
            StateName = start.StateName
        };
    }

    /// <summary>
    /// The key of an object that picks how it starts: its scene, its path in it and the state machine that picks,
    /// which are the same in every game.
    /// </summary>
    private static string StartPickKey(string scene, string objectPath, string fsmName) {
        return scene + "|" + objectPath + "|" + fsmName;
    }

    /// <summary>
    /// The kind of an object that picks how it starts, by its name, the state machine and the state it is in, if it
    /// picks there: one of <see cref="StartPickKinds"/>, or a person of the room found by how its machine is made
    /// (see <see cref="FindPersonStartPick"/>).
    /// </summary>
    private StartPickKind? FindStartPickKind(GameObject gameObject, Fsm fsm, FsmState from) {
        foreach (var kind in StartPickKinds) {
            if (kind.FsmName == fsm.Name && kind.ObjectName == gameObject.name) {
                return kind.PickStateName == from.Name ? kind : null;
            }
        }

        if (!_personStartPicks.TryGetValue(fsm, out var found)) {
            found = FindPersonStartPick(gameObject, fsm);
            _personStartPicks[fsm] = found;
        }

        return found != null && found.PickStateName == from.Name ? found : null;
    }

    /// <summary>
    /// How a state machine of a person of the room picks at random how they start, or null for one that doesn't (USER
    /// 11-29 "我朋友说她那边这个罪途的趴在网上的npc不见了": the grub farmer rolls as the room loads whether they are at
    /// home, tending or away, and was away in one game and at home in the other). A person is what the game names as
    /// one ("NPC" in its name or in the name of a part of it), with no health of its own or above it. Their pick is the
    /// first state that rolls where it goes (<see cref="RollActionTypes"/>) on the way from where the machine starts
    /// that it takes by itself, by FINISHED alone, and what the roll can go to; the other ways out of there go by each
    /// game's own save. Of the game's people, nine pick so (FsmScan over every room, 11-29), the couriers above among
    /// them; two of the nine only start a round of idling by it.
    /// </summary>
    private static StartPickKind? FindPersonStartPick(GameObject gameObject, Fsm fsm) {
        if (!IsPerson(gameObject) || string.IsNullOrEmpty(fsm.StartState)) {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>();
        next.Enqueue(fsm.StartState);
        while (next.Count > 0) {
            var name = next.Dequeue();
            if (!seen.Add(name) || fsm.GetState(name) is not { } state) {
                continue;
            }

            if (RollOf(state) is { } roll) {
                var picked = state.Transitions.Where(way => Array.IndexOf(roll, way.EventName) >= 0)
                    .Select(way => way.ToState).Distinct().ToArray();
                return picked.Length == 0 ? null : new StartPickKind(gameObject.name, fsm.Name, state.Name, picked);
            }

            foreach (var way in state.Transitions) {
                if (way.EventName == "FINISHED") {
                    next.Enqueue(way.ToState);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The kinds of action that roll where a state goes, among events of their own.
    /// </summary>
    private static readonly HashSet<string> RollActionTypes = new(StringComparer.Ordinal) {
        "SendRandomEvent", "SendRandomEventV2", "SendRandomEventV3", "SendRandomEventV3ActiveBool",
        "SendRandomEventV4", "SendRandomEventFair"
    };

    /// <summary>
    /// The names of the events that an action of a state that is on rolls among, or null for a state with none.
    /// </summary>
    private static string[]? RollOf(FsmState state) {
        foreach (var action in state.Actions) {
            if (!action.Enabled || !RollActionTypes.Contains(action.GetType().Name)) {
                continue;
            }

            // The fair roll keeps each of its events with how likely it is to come, the others keep them in a row
            var events = action is HutongGames.PlayMaker.Actions.SendRandomEventFair fair
                ? fair.Events.Select(each => each.SendEvent).ToArray()
                : (FsmEvent[]) action.GetType()
                    .GetField("events", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetValue(action);
            return events.Where(each => each != null).Select(each => each.Name).ToArray();
        }

        return null;
    }

    /// <summary>
    /// Whether an object is a person of the room, the way the game names them, and not a creature or the player.
    /// </summary>
    private static bool IsPerson(GameObject gameObject) {
        if (gameObject.scene.name == "DontDestroyOnLoad" ||
            gameObject.GetComponentInParent<HealthManager>(true) != null ||
            gameObject.GetComponentInParent<HeroController>(true) != null) {
            return false;
        }

        if (gameObject.name.Contains("NPC", StringComparison.Ordinal)) {
            return true;
        }

        foreach (var component in gameObject.GetComponents<Component>()) {
            if (component != null && component.GetType().Name.Contains("NPC", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// An object that picks how it starts (see <see cref="StartPickKinds"/>), or a person of the room found by how
    /// its machine is made (see <see cref="FindPersonStartPick"/>).
    /// </summary>
    /// <param name="objectName">The name of the object.</param>
    /// <param name="fsmName">The name of its state machine that picks.</param>
    /// <param name="pickStateName">The state where it picks.</param>
    /// <param name="pickedStateNames">The states that its pick goes into.</param>
    /// <param name="otherWays">The starts that the other ways out of where it picks come to, by the state each goes
    /// into, which the other games take too; null for a person found, whose other ways go by each game's own save
    /// and are their own start.</param>
    private sealed class StartPickKind(
        string objectName,
        string fsmName,
        string pickStateName,
        string[] pickedStateNames,
        Dictionary<string, string>? otherWays = null
    ) {
        public string ObjectName { get; } = objectName;

        public string FsmName { get; } = fsmName;

        public string PickStateName { get; } = pickStateName;

        public string[] PickedStateNames { get; } = pickedStateNames;

        /// <summary>
        /// Whether this is a person found by how its machine is made, which picks only as it starts.
        /// </summary>
        public bool Found => otherWays == null;

        /// <summary>
        /// Whether a way out of where the object picks that is no pick of it comes to a start that the other games take
        /// from the scene host's, like the beast that carried its player in, which is awake: their objects wait where
        /// they pick for the scene host's word of how its started (see TakeStartPick). Of one without, every game picks
        /// alike under the visit of the room, and goes the other ways by its own save.
        /// </summary>
        public bool HasOtherWays => otherWays is { Count: > 0 };

        /// <summary>
        /// Whether going into a state from where the object picks is its pick.
        /// </summary>
        public bool IsPick(string stateName) => Array.IndexOf(PickedStateNames, stateName) >= 0;

        /// <summary>
        /// The start that going from where the object picks into a state comes to, or null for a state that isn't one.
        /// </summary>
        public string? StartOf(string stateName) {
            return IsPick(stateName) || otherWays == null ? stateName
                : otherWays.TryGetValue(stateName, out var start) ? start
                : null;
        }
    }
}
