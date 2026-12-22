using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The visits of the rooms. What a room rolls as it starts, and what its things that go by no player roll after, rolls
/// under a name of the room and of the number of its visit, the same in every game, which every game rolls by itself:
/// how its people start (see CoopSave.StartPicks), what its parts make of the creatures that every game runs by itself
/// (see RoomCreatures), what those creatures roll (see OwnCreatures.RollName, GamePatcher.PlainCreatures) (USER
/// 11-30 "如果进的房间还没有定房主，那就两个人都用骰子掷，如果已经定了房主了，房主就发过来那是那个种子的第几轮骰子"). Before, those
/// names were of the place alone, and their rolls started from the first at every visit, so that a room rolled the
/// same each time; or the scene host's game told how its people started, and a game that came in waited for the word.
///
/// A visit of a room starts as a player comes into it with nobody else in it, and goes on while anyone is in it. Every
/// game counts the visits of every room alike: the game of the player who starts one tells every member its number
/// as the player is in the room (see <see cref="TellStartedVisit"/>), and the members tell a player who comes to the
/// server how many each room had, as do members whose saves are checked with each other (see
/// <see cref="SendRoomVisits"/>). So a game that comes into a room where someone is knows the visit of it as it loads,
/// without a word of the scene host's to wait for, and two that come into an empty room at once both start the same
/// next one. With three or four players, every game counts so too.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The number of the latest visit of each room, by the name of its scene, as every game counts them.
    /// </summary>
    private readonly Dictionary<string, int> _roomVisits = new();

    /// <summary>
    /// The number after which the visits of a room that nobody was in yet are counted: another one each time the
    /// player who comes to the server first does so, told with the visits to who comes after. Counted from none, the
    /// first visit of each room rolled the same every time that the game was started: the same gulls rested for the
    /// same moments in two test runs (12-22; USER 11-30 "如果是同一个种子，每次抽出来的也不是一个数啊").
    /// </summary>
    private int _visitsFrom = RollVisitsFrom();

    /// <summary>
    /// The visit of each load of a room that this game is in or on its way into, by the handle of its scene: as the
    /// next room loads, the things of the room being left go on in its visit, as they do in the game of a member who
    /// stays there.
    /// </summary>
    private readonly Dictionary<int, int> _visitsByLoad = new();

    /// <summary>
    /// The scene of the room that this game came into last, or is on its way into, and the number of its visit.
    /// </summary>
    private string _visitRoom = "";

    private int _visit;

    /// <summary>
    /// The visit that this game started and has not told the members of yet, with the scene of its room.
    /// </summary>
    private (string Room, int Visit)? _untoldVisit;

    /// <summary>
    /// The number of the visit of the room that an object is in, as this game has it. The first that asks of a load of
    /// the room that this game goes into starts the visit there (see <see cref="StartVisit"/>), as the things of the
    /// room that roll as they wake do so while it loads, before it is the room this game is in; one of another scene,
    /// like a part of the room loaded later, goes by the visit of the room this game came into last.
    /// </summary>
    /// <param name="thing">The object.</param>
    internal int VisitOf(GameObject thing) {
        var scene = thing.scene;
        if (_visitsByLoad.TryGetValue(scene.handle, out var visit)) {
            return visit;
        }

        var gameManager = global::GameManager.instance;
        return gameManager != null && scene.name == gameManager.nextSceneName ? StartVisit(scene) : _visit;
    }

    /// <summary>
    /// Has the visit of the room that this game came into, as it became the room this game is in, if no object of it
    /// asked for it as it loaded (see <see cref="VisitOf"/>), and forgets the loads of the rooms left, with what rolled
    /// under a name in them (see SharedDice.ForgetRollNames).
    /// </summary>
    /// <param name="room">The scene of the room.</param>
    private void StartVisitOf(Scene room) {
        var visit = _visitsByLoad.TryGetValue(room.handle, out var had) ? had : StartVisit(room);
        _visitsByLoad.Clear();
        _visitsByLoad[room.handle] = visit;
        _letsCreaturesOut.Clear();
        SharedDice.ForgetRollNames(room);
    }

    /// <summary>
    /// The name that a thing of the room rolls under from the start of the room, as an action of it rolls, if it goes
    /// by no player and starts alike in every game so (see SharedDice.RoomRollName), or null: a part of the room that
    /// makes creatures that every game runs by itself (see OwnCreatures.IsRoomMaker), one that each game runs alone
    /// (see OwnCreatures.IsAlone), one that lets creatures out (see <see cref="LetsCreaturesOut"/>), a person of the
    /// room as they pick how they start (see <see cref="FindStartPickKind"/>), one that picks which of the people under it
    /// is out (see <see cref="PicksAPerson"/>), and a mechanism that any player sets off in every game by themselves or by
    /// their body (see FigureBodyRules.IsBodyMechanism), which rolled with each game's own dice for the same touch (USER
    /// 12-20 "就一定要发随机数才可以？").
    /// </summary>
    /// <param name="action">The action that rolls.</param>
    private string? RoomRollNameOf(FsmStateAction action) {
        var fsm = action.Fsm;
        if (fsm.GameObject is not { } thing || thing == null) {
            return null;
        }

        var picksItsStart = action.State is { } state && FindStartPickKind(thing, fsm, state) != null;
        return OwnCreatures.IsRoomMaker(thing) || OwnCreatures.IsAlone(thing) || picksItsStart ||
               PicksAPerson(action) || LetsCreaturesOut(thing) ||
               fsm.FsmComponent is { } machine && FigureBodyRules.IsBodyMechanism(machine)
            ? OwnCreatures.RoomRollName(thing)
            : null;
    }

    /// <summary>
    /// Whether each object of the room that rolled, with no name to roll under, lets creatures out (see
    /// <see cref="LetsCreaturesOut"/>).
    /// </summary>
    private readonly Dictionary<GameObject, bool> _letsCreaturesOut = new();

    /// <summary>
    /// Whether an object is a part of the room, and no creature, that has creatures under it, which it picks, places or
    /// sends by the dice, like the one that picks which scholars are back in a hall as the room loads, the one that
    /// picks which of its lily pads is a trap, or the one that picks in what order its drillers charge; or a part of a
    /// wave of an arena, like its trapdoors, each of which waits a moment that it rolls; or one that makes things in
    /// places of its own that it picks (see <see cref="MakesThingsAtRandom"/>). Each game rolled for its own, and had other
    /// creatures out than the scene host's, whose steps of theirs went nowhere here. Not a machine that rolls under names
    /// of its own, like one that the scene host paces or that lays a room of the maze out.
    /// </summary>
    private bool LetsCreaturesOut(GameObject thing) {
        if (!_letsCreaturesOut.TryGetValue(thing, out var lets)) {
            lets = (thing.GetComponentInChildren<HealthManager>(true) != null ||
                    thing.GetComponentInParent<BattleWave>(true) != null || MakesThingsAtRandom(thing)) &&
                   thing.GetComponentInParent<HealthManager>(true) == null && OwnCreatures.Owning(thing) == null &&
                   LayoutOf(thing) == null &&
                   thing.GetComponents<PlayMakerFSM>().All(
                       machine => FindMachineKind(thing, machine.FsmName) == null && BeatMachineOf(machine) == null
                   );
            _letsCreaturesOut[thing] = lets;
        }

        return lets;
    }

    /// <summary>
    /// Whether an object makes things in places that it picks at random among those under it: how many of the beast's
    /// young ones are at a station, and where (the one kind of the game that does, FsmScan 12-22).
    /// </summary>
    private static bool MakesThingsAtRandom(GameObject thing) {
        return thing.GetComponents<PlayMakerFSM>().Any(
            machine => StatesOf(machine).Any(
                state => state.Actions.Any(action => action is HutongGames.PlayMaker.Actions.GetRandomChild) &&
                         state.Actions.Any(action => action is HutongGames.PlayMaker.Actions.CreateObject)
            )
        );
    }

    /// <summary>
    /// Has the visit of a load of a room: the one it is in, if another player is in it, or else the next one, which
    /// every member is told of as the local player is in the room (see <see cref="TellStartedVisit"/>).
    /// </summary>
    /// <param name="room">The scene of the room.</param>
    /// <returns>The number of the visit.</returns>
    private int StartVisit(Scene room) {
        TellStartedVisit();
        var heard = _roomVisits.TryGetValue(room.name, out var last);
        if (!heard) {
            last = _visitsFrom;
        }

        var inIt = _playerData.Values.FirstOrDefault(player => player.Room == room.name);
        var visit = inIt != null ? last : last + 1;
        _visitsByLoad[room.handle] = visit;
        _visitRoom = room.name;
        _visit = visit;
        if (inIt != null) {
            Logger.Info(
                $"[Room visits] '{room.name}' goes on in its visit {last} here, which {inIt.Username} is in" +
                (heard ? "" : ", though this game has heard of no visit of it")
            );
            return visit;
        }

        _roomVisits[room.name] = visit;
        _untoldVisit = (room.name, visit);
        Logger.Info(
            $"[Room visits] '{room.name}' starts its visit {visit} here, as nobody else is in it, which every " +
            "member is told as the local player is in it"
        );
        return visit;
    }

    /// <summary>
    /// Tells every member of the visit that this game started, if it hasn't yet: as the local player is in its room,
    /// which the server tells them at the same time (ClientManager.OnEnterScene), as the next one starts, or as this
    /// game comes to the server. Told as it started, while the room loaded here, a member who came into the room before
    /// the server's word of the local player there went by that visit as by one that nobody was in, and started the
    /// next.
    /// </summary>
    internal void TellStartedVisit() {
        if (_untoldVisit is not { } told || !_netClient.IsConnected) {
            return;
        }

        _untoldVisit = null;
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Names = [told.Room],
            Amounts = [told.Visit]
        });
    }

    /// <summary>
    /// Forgets the visits that this game counted before it came to the server, but the one of the room that the local
    /// player is in, as the members tell how many each room had (see <see cref="OnPlayerConnect"/>): one counted
    /// alone, in a session before, could be higher than theirs of a room that one of them is in.
    /// </summary>
    private void ForgetRoomVisits() {
        _roomVisits.Clear();
        _visitsFrom = RollVisitsFrom();
        if (IsInGame() && _visitRoom.Length > 0) {
            _roomVisits[_visitRoom] = _visit;
        }
    }

    /// <summary>
    /// Tells a player who came to the server, or the members once the saves were checked with them (see FinishCheck),
    /// how many visits each room had, as this game counts them, and from what number those of the others are counted.
    /// </summary>
    /// <param name="to">The player who came to the server, or null for every member.</param>
    private void SendRoomVisits(ushort? to = null) {
        var update = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Key = (ulong) _visitsFrom,
            Names = _roomVisits.Keys.ToList(),
            Amounts = _roomVisits.Values.ToList()
        };
        Logger.Info(
            $"[Room visits] {(to == null ? "The members are" : $"Player {to} is")} told how many visits each of " +
            $"{_roomVisits.Count} room(s) had"
        );
        if (to is { } id) {
            update.TargetId = id;
            Send(update);
        } else {
            SendToMembers(update);
        }
    }

    /// <summary>
    /// Rolls a number after which the visits of rooms are counted (see <see cref="_visitsFrom"/>), none of the game's
    /// own rolls.
    /// </summary>
    private static int RollVisitsFrom() => new System.Random().Next(1, 1 << 20);

    /// <summary>
    /// Takes the number of a visit that another game started, or how many visits each room had there (see
    /// <see cref="SendRoomVisits"/>), of which this game keeps the higher.
    /// </summary>
    private void OnRoomVisit(ClientPlayerData player, CoopSaveUpdate update) {
        var counts = update.Key != 0;
        if (counts) {
            _visitsFrom = (int) update.Key;
        }

        var count = update.Names.Count;
        for (var i = 0; i < count; i++) {
            var room = update.Names[i];
            var visit = update.Amounts[i];
            if (counts) {
                _roomVisits.TryGetValue(room, out var had);
                _roomVisits[room] = System.Math.Max(had, visit);
            } else {
                _roomVisits[room] = visit;
                Logger.Info(
                    $"[Room visits] {player.Username} started the visit {visit} of '{room}'" +
                    (room == _visitRoom && visit != _visit
                        ? $", where this game is in its visit {_visit}, which it goes on with"
                        : "")
                );
            }
        }

        if (counts) {
            Logger.Info($"[Room visits] {player.Username} told how many visits each of {count} room(s) had");
        }
    }
}
