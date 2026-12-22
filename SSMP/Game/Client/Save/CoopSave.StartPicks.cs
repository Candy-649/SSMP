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
/// 房主了，房主就发过来那是那个种子的第几轮骰子").
///
/// But the beast starts awake without a pick for the player that it carried in, or who came by teleport: a start that
/// goes by a player (see StartPickKind.GoesByPlayer). The game of that player tells the others in the room that it is
/// awake, and every game that knows so tells whoever walks in later. Where it sleeps, as it picked, it wakes as the
/// game wakes it; one that hasn't picked yet starts awake. Before, only the scene host's game told the others, how its
/// own beast started, and they waited for the word where they picked, for up to 3 s (USER 11-30 "钟道兽载着人进来有什么
/// 特殊的？不都是进房间？"). With three or four players too, the game of whoever it carried in tells. Only the start:
/// what a player does to the beast later, the way they wake it, each game has as it comes.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The objects that pick how they start, each by its name, its state machine that picks, the state where it picks,
    /// the states that its pick goes into, the starts that the other ways out of that state come to, which go by a
    /// player, the test of the local player that sends it into one of the states of its pick without the pick, and
    /// where it sleeps as it picked, with the event that wakes it there.
    /// </summary>
    private static readonly StartPickKind[] StartPickKinds = [
        // The beast of a bellway station: awake or asleep, by a pick of four to one, except at the one station where it
        // always sleeps. It wakes without a pick for a player who came by teleport, and is awake once it has carried a
        // player in. Asleep, it wakes by WAKE.
        new(
            "Bone Beast NPC", "Interaction", "Start State", ["Wake Up", "Start Asleep"],
            new Dictionary<string, string> { ["Wait Finished Entering"] = "Wake Up" },
            () => PlayerData.instance.IsTeleporting, ("Start Asleep", "WAKE")
        ),

        // The couriers who hand out deliveries: awake, or one time in five asleep, when nobody can speak to them until
        // a player sings to them or strikes them
        new(
            "Couriers Quest Giver", "Dialogue", "Start State?", ["Idle", "Start Asleep"],
            new Dictionary<string, string>()
        )
    ];

    /// <summary>
    /// The state machines that <see cref="StartPickKinds"/> names, for the check of one before the saves are checked
    /// with a member (see <see cref="NoteStartBeforeCheck"/>).
    /// </summary>
    private static readonly HashSet<string> StartPickFsmNames =
        new(StartPickKinds.Select(kind => kind.FsmName), StringComparer.Ordinal);

    /// <summary>
    /// How each object of the room here that picks how it starts started in this game, by its key (see
    /// <see cref="StartPickKey"/>): as it picked, as a way out of where it picks that isn't a pick has it, or as
    /// another game told; and whether this game knows that it started so for a player, here or in another game, which
    /// it tells whoever walks in.
    /// </summary>
    private readonly Dictionary<string, (string Scene, string ObjectPath, string FsmName, string StateName, bool Told)>
        _startPicksHere = new();

    /// <summary>
    /// How the objects of the room started in other games for a player there, by key, as their words said.
    /// </summary>
    private readonly Dictionary<string, string> _toldStartPicks = new();

    /// <summary>
    /// The way each state machine of a person of the room here picks how it starts, or null for one that doesn't, as
    /// worked out the first time it changes state (see <see cref="FindPersonStartPick"/>).
    /// </summary>
    private readonly Dictionary<Fsm, StartPickKind?> _personStartPicks = new();

    /// <summary>
    /// The members that this game saw in the room as it last looked, by ID, so that it tells one who walks in.
    /// </summary>
    private readonly HashSet<ushort> _startPickMembers = [];

    /// <summary>
    /// What a change of state out of the state where an object picks how it starts does (see
    /// <see cref="StartPickKinds"/>). Its start is noted; it picked under the visit of the room, alike in every game.
    /// A start that goes by the local player, like the beast that carried them in, the others in the room are told
    /// of; where another game told of one, a pick here goes that way instead.
    /// </summary>
    /// <param name="fsm">The state machine that changes state.</param>
    /// <param name="toState">The state it changes into.</param>
    /// <returns>The state it goes into, which may be another one.</returns>
    private FsmState TakeStartPick(Fsm fsm, FsmState toState) {
        if (fsm.ActiveState is not { } from || fsm.GameObject is not { } gameObject ||
            FindStartPickKind(gameObject, fsm, from) is not { } kind || kind.StartOf(toState.Name) is not { } start) {
            return toState;
        }

        (string Scene, string ObjectPath, string FsmName) place =
            (gameObject.scene.name, ScenePath.Get(gameObject.transform), MachineKeys.Of(fsm));
        var key = StartPickKey(place.Scene, place.ObjectPath, place.FsmName);

        // A person of the room picks only as it starts: where it comes back to pick again, it goes as it picks
        if (kind.Found && _startPicksHere.ContainsKey(key)) {
            return toState;
        }

        if (kind.GoesByPlayer(toState.Name)) {
            NoteStartPick(
                key, place, start,
                $"as it went to '{toState.Name}' for the local player, which the others in the room are told", true
            );
            SendToRoomMembers(StartPickWord(_startPicksHere[key]));
            return toState;
        }

        // Its pick rolled under the visit of the room, alike in every game (see RoomRollNameOf), but where it started
        // otherwise in another game for a player there, it starts so here
        if (_toldStartPicks.TryGetValue(key, out var toldStart) && toldStart != start &&
            fsm.GetState(toldStart) is { } toldState) {
            NoteStartPick(key, place, toldStart, $"as it was told, rather than as it picked, '{toState.Name}'", true);
            return toldState;
        }

        NoteStartPick(
            key, place, start,
            kind.IsPick(toState.Name)
                ? "as it picked under the visit of the room, as every game picks"
                : $"as it went to '{toState.Name}'",
            _toldStartPicks.ContainsKey(key)
        );
        return toState;
    }

    /// <summary>
    /// Notes how an object here started, and says so.
    /// </summary>
    /// <param name="key">The key of the object.</param>
    /// <param name="place">The object by its place.</param>
    /// <param name="stateName">The state it started in.</param>
    /// <param name="how">How it started so, for the log.</param>
    /// <param name="told">Whether it started so for a player, here or in another game, which whoever walks in is
    /// told.</param>
    private void NoteStartPick(
        string key,
        (string Scene, string ObjectPath, string FsmName) place,
        string stateName,
        string how,
        bool told
    ) {
        _startPicksHere[key] = (place.Scene, place.ObjectPath, place.FsmName, stateName, told);
        Logger.Info(
            $"'{place.ObjectPath}' in '{place.Scene}' starts in '{stateName}' here, {how}" +
            (told ? ", which whoever walks in is told too" : "")
        );
    }

    /// <summary>
    /// Notes the start of an object of the room for the local player, where the saves were not checked with a member
    /// yet, for one who comes later (see <see cref="TakeStartPick"/>, which notes those from then on).
    /// </summary>
    /// <param name="fsm">The state machine that changes state.</param>
    /// <param name="toState">The state it changes into.</param>
    private void NoteStartBeforeCheck(Fsm fsm, FsmState toState) {
        if (!StartPickFsmNames.Contains(fsm.Name) || fsm.GameObject is not { } gameObject ||
            fsm.ActiveState is not { } from || GetCurrentMarker() == null ||
            StartPickKinds.FirstOrDefault(
                each => each.FsmName == fsm.Name && each.ObjectName == gameObject.name &&
                        each.PickStateName == from.Name
            ) is not { } kind || !kind.GoesByPlayer(toState.Name) || kind.StartOf(toState.Name) is not { } start) {
            return;
        }

        (string Scene, string ObjectPath, string FsmName) place =
            (gameObject.scene.name, ScenePath.Get(gameObject.transform), MachineKeys.Of(fsm));
        NoteStartPick(
            StartPickKey(place.Scene, place.ObjectPath, place.FsmName), place, start,
            $"as it went to '{toState.Name}' for the local player, before the saves were checked with a member", true
        );
    }

    /// <summary>
    /// Tells a member who walked into the room how the objects of the room that started so for a player started here,
    /// as every game in the room does that knows so. A member who left and comes back walks in anew.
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
                $"'{start.StateName}' for a player"
            );
            SendToRoomMembers(StartPickWord(start));
        }
    }

    /// <summary>
    /// Takes another game's word of how an object of the room started for a player there. One here that sleeps, as it
    /// picked, wakes as the game wakes it (see StartPickKind.Wake), and one that hasn't picked yet starts so as it
    /// picks (see <see cref="TakeStartPick"/>). This game tells whoever walks in after of it too. The start of one here
    /// before the saves were checked with a member, which was not noted, is found by its machine.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update, which names the object by its path in its scene.</param>
    private void OnStartPick(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !player.IsInLocalScene) {
            return;
        }

        var key = StartPickKey(update.Scene, update.ObjectPath, update.FsmName);
        _toldStartPicks[key] = update.StateName;
        var said = $"{player.Username}'s '{update.ObjectPath}' in '{update.Scene}' started in '{update.StateName}' " +
                   "for a player";
        var noted = _startPicksHere.TryGetValue(key, out var start);
        if (noted && start.StateName == update.StateName) {
            _startPicksHere[key] = start with { Told = true };
            Logger.Info($"{said}, as the one here started too");
            return;
        }

        var asleep = SleepingHere(update);
        if (!noted && asleep == null) {
            Logger.Info($"{said}, where the one here does not sleep, and hasn't picked yet or started as not noted");
            return;
        }

        // It is awake there, however it started here
        _startPicksHere[key] = (update.Scene, update.ObjectPath, update.FsmName, update.StateName, true);
        if (asleep is not { } sleeper) {
            Logger.Info($"{said}, where the one here started in '{start.StateName}' and sleeps there no longer");
            return;
        }

        Logger.Info($"{said}, so the one here wakes from '{sleeper.Machine.ActiveStateName}', where it sleeps");
        sleeper.Machine.SendEvent(sleeper.Event);
    }

    /// <summary>
    /// The state machine here of an object that another game's word names, with the event that wakes it, where it
    /// sleeps as it picked, or null.
    /// </summary>
    private static (PlayMakerFSM Machine, string Event)? SleepingHere(CoopSaveUpdate update) {
        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } thing ||
            MachineKeys.FindOn(thing, update.FsmName) is not { } machine ||
            StartPickKinds.FirstOrDefault(kind => kind.ObjectName == thing.name && kind.FsmName == machine.FsmName)
                ?.Wake is not { } wake || machine.ActiveStateName != wake.Asleep) {
            return null;
        }

        return (machine, wake.Event);
    }

    /// <summary>
    /// Forgets how the objects of the room started, for a new room.
    /// </summary>
    private void ResetStartPicks() {
        _startPicksHere.Clear();
        _toldStartPicks.Clear();
        _startPickMembers.Clear();
        _personStartPicks.Clear();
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
    /// that it takes by itself, by FINISHED alone or as it tests what the save has (see <see cref="TestsTheSave"/>), and
    /// what the roll can go to; the other ways out of there go by each game's own save. Of the game's people, nine pick
    /// so by FINISHED alone (FsmScan over every room, 11-29), the couriers above among them; two of the nine only start a
    /// round of idling by it. Two more pick behind a test of the save (FsmScan, 12-22): the servant of the mansion, who
    /// stood in the hall in one game and rummaged behind it in the other at both visits of the two players after he had
    /// put his boards up (both logs of 12-21, 20:44:00, 20:45:54), and a courier who sleeps or not in the town.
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

            var tests = TestsTheSave(state);
            foreach (var way in state.Transitions) {
                if (tests || way.EventName == "FINISHED") {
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
    /// Whether a state does nothing but go on by what the save has, a flag of it or how far a wish of it is.
    /// </summary>
    private static bool TestsTheSave(FsmState state) {
        var running = Array.FindAll(state.Actions, action => action.Enabled);
        return running.Length > 0 && Array.TrueForAll(
            running,
            action => action.GetType().Name is "PlayerDataBoolTest" or "PlayerDataVariableTest" or "CheckQuestState" or
                "CheckQuestStateV2"
        );
    }

    /// <summary>
    /// Whether an action picks at random which of the people of the room under an object is out, like the place where the
    /// servant of the mansion rummages, which was another in each of the two games (both logs of 12-21, 20:42:42).
    /// </summary>
    private static bool PicksAPerson(FsmStateAction action) {
        return action is HutongGames.PlayMaker.Actions.GetRandomChild pick &&
               action.Fsm.GetOwnerDefaultTarget(pick.gameObject) is { } among && among != null &&
               among.transform.Cast<Transform>().Any(each => IsPerson(each.gameObject));
    }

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
    /// into, which go by the local player and the other games take too (see <see cref="GoesByPlayer"/>); null for a
    /// person found, whose other ways go by each game's own save and are their own start.</param>
    /// <param name="playerTest">Whether the local player sends it into one of the states of its pick without the pick,
    /// like one who came by teleport, or null for one that no player does.</param>
    /// <param name="wake">Where it sleeps as it picked, and the event that wakes it there, or null for one that a start
    /// in another game doesn't wake.</param>
    private sealed class StartPickKind(
        string objectName,
        string fsmName,
        string pickStateName,
        string[] pickedStateNames,
        Dictionary<string, string>? otherWays = null,
        Func<bool>? playerTest = null,
        (string Asleep, string Event)? wake = null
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
        /// Where the object sleeps as it picked, and the event that wakes it there, as the game wakes it.
        /// </summary>
        public (string Asleep, string Event)? Wake { get; } = wake;

        /// <summary>
        /// Whether going into a state from where the object picks is a start that goes by the local player, which the
        /// other games take: one of the other ways out of there, like the beast that carried the player in, or one of
        /// the states of its pick that the local player sends it into without the pick, like the beast that wakes for
        /// one who came by teleport.
        /// </summary>
        public bool GoesByPlayer(string stateName) {
            return otherWays?.ContainsKey(stateName) == true || IsPick(stateName) && playerTest?.Invoke() == true;
        }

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
