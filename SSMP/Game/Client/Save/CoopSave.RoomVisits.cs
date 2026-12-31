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
/// The visits of the rooms. What the things of a room roll, as it starts and after, rolls under a name of the room and
/// of the number of its visit, the same in every game, which every game rolls by itself: how its people start and go on
/// (see <see cref="RoomRollNameOf"/>), what its parts make of the creatures that every game runs by itself (see
/// RoomCreatures), what those creatures roll (see OwnCreatures.RollName, GamePatcher.PlainCreatures) (the user, 11-30).
/// Before, those names were of the place alone, and their rolls started from the first at every visit, so that a room
/// rolled the same each time; or the scene host's game told how its people started, and a game that came in waited for
/// the word.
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
    /// The number after which the visits of a room that nobody was in yet are counted: another one each time the player
    /// who comes to the server first does so, told with the visits to who comes after. Counted from none, the first
    /// visit of each room rolled the same every time that the game was started: the same gulls rested for the same
    /// moments in two test runs (12-22; the user, 11-30).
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
        _rollsAsRoom.Clear();
        SharedDice.ForgetRollNames(room);
    }

    /// <summary>
    /// The name that a thing of the room rolls under from its first roll until something gives it another, like a
    /// strike or a trap that goes off (see SharedDice.RoomRollName): that of its place and of the visit of the room; or
    /// null for what is not the room's (see <see cref="RollsAsRoom"/>). It is every thing of the room, whatever it is:
    /// the names were given to what was found to go otherwise in each game, one kind after another - what makes
    /// creatures or lets them out, how people start, which of them is out, what a body sets off - and all else rolled
    /// for itself until somebody saw it, as the servant of the mansion, who stood in the hall in one game and rummaged
    /// behind it in the other (both logs of 12-21, 20:44:00; the user, 12-22, to rolling all of the room alike but what
    /// is kept out). A thing that each game sets off another number of times goes otherwise in each, as it did.
    /// </summary>
    private string? RoomRollNameOf(GameObject thing) {
        if (!OwnCreatures.IsRoomMaker(thing) && !OwnCreatures.IsAlone(thing)) {
            if (!_rollsAsRoom.TryGetValue(thing, out var does)) {
                _rollsAsRoom[thing] = does = RollsAsRoom(thing);
            }

            if (!does) {
                return null;
            }
        }

        return OwnCreatures.RoomRollName(thing);
    }

    /// <summary>
    /// Whether each object that rolled with no name to roll under is one that rolls as the room does (see
    /// <see cref="RollsAsRoom"/>).
    /// </summary>
    private readonly Dictionary<GameObject, bool> _rollsAsRoom = new();

    /// <summary>
    /// Whether an object rolls under its place in the room: it is there from the start of the room in every game, and
    /// neither a creature nor a part of one, which rolls under a name of its own (see OwnCreatures.RollName), nor of a
    /// room of the maze, whose parts roll as it was laid out (see CoopSave.RoomLayouts).
    /// </summary>
    private bool RollsAsRoom(GameObject thing) {
        return CoopHits.IsRoomObject(thing.transform) && GamePatcher.IsOfTheRoom(thing.transform) &&
               thing.GetComponentInParent<HealthManager>(true) == null && OwnCreatures.Owning(thing) == null &&
               LayoutOf(thing) == null;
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
        _visitFlags[room.name] = RolledByTime.ToDictionary(flag => flag, FlagHere);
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
        SendToMembers(VisitOfRoom(told.Room, told.Visit));
    }

    /// <summary>
    /// The word of a visit of a room, with what the flags that time rolls were as it started.
    /// </summary>
    private CoopSaveUpdate VisitOfRoom(string room, int visit) {
        var flags = _visitFlags.GetValueOrDefault(room) ?? [];
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Names = [room],
            Amounts = [visit],
            FlagNames = flags.Keys.ToList(),
            FlagValues = flags.Values.ToList()
        };
    }

    /// <summary>
    /// Forgets the visits that this game counted before it came to the server, but the one of the room that the local
    /// player is in, as the members tell how many each room had (see <see cref="OnPlayerConnect"/>): one counted
    /// alone, in a session before, could be higher than theirs of a room that one of them is in.
    /// </summary>
    private void ForgetRoomVisits() {
        var here = _visitFlags.GetValueOrDefault(_visitRoom);
        _roomVisits.Clear();
        _visitFlags.Clear();
        _madeByTime.Clear();
        _visitsFrom = RollVisitsFrom();
        if (IsInGame() && _visitRoom.Length > 0) {
            _roomVisits[_visitRoom] = _visit;
            _visitFlags[_visitRoom] = here ?? [];
        }
    }

    /// <summary>
    /// Tells a player who came to the server, or the members once the saves were checked with them (see FinishCheck),
    /// how many visits each room had, as this game counts them, and from what number those of the others are counted;
    /// and what the flags that time rolls are by it, with what they were as the visit of the room of the local player
    /// started (see CoopSave.TimeRolls).
    /// </summary>
    /// <param name="to">The player who came to the server, or null for every member.</param>
    private void SendRoomVisits(ushort? to = null) {
        var update = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Key = (ulong) _visitsFrom,
            Names = _roomVisits.Keys.ToList(),
            Amounts = _roomVisits.Values.ToList(),
            FlagNames = _madeByTime.Keys.ToList(),
            FlagValues = _madeByTime.Values.ToList()
        };
        Logger.Info(
            $"[Room visits] {(to == null ? "The members are" : $"Player {to} is")} told how many visits each of " +
            $"{_roomVisits.Count} room(s) had"
        );
        if (to is { } id) {
            update.TargetId = id;
            Send(update);
            if (IsInGame() && _visitFlags.ContainsKey(_visitRoom)) {
                var room = VisitOfRoom(_visitRoom, _visit);
                room.TargetId = id;
                Send(room);
            }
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
        var flags = update.FlagNames.Zip(update.FlagValues, (flag, value) => (flag, value)).ToList();
        if (counts) {
            _visitsFrom = (int) update.Key;
            flags.ForEach(made => _madeByTime[made.flag] = made.value);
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
                _visitFlags[room] = flags.ToDictionary(had => had.flag, had => had.value);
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
