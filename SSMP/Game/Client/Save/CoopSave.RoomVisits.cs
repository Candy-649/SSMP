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
/// (see RoomCreatures), what those creatures roll (see OwnCreatures.RollName) and the flocks of little flyers (USER
/// 11-30 "为什么会从同一个数开始掷，如果是同一个种子，每次抽出来的也不是一个数啊，如果进的房间还没有定房主，那就两个人都用骰子
/// 掷，如果已经定了房主了，房主就发过来那是那个种子的第几轮骰子"). Before, those names were of the place alone, and their rolls
/// started from the first at every visit, so that a room rolled the same each time; or the scene host's game told how
/// its people started, and a game that came in waited for the word.
///
/// A visit of a room starts as a player comes into it with nobody else in it, and goes on while anyone is in it. Every
/// game counts the visits of every room alike: the game of the player who starts one tells every member its number,
/// and members whose saves are checked with each other are told how many each room had (see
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
    /// The load of the room that this game is in, or on its way into, by the handle of its scene, whose visit is
    /// <see cref="_visit"/>.
    /// </summary>
    private int _visitLoad;

    /// <summary>
    /// The scene of the room that this game is in, or on its way into, and the number of its visit.
    /// </summary>
    private string _visitRoom = "";

    private int _visit;

    /// <summary>
    /// The number of the visit of the room that an object is in, as this game has it. The first that asks of a load of
    /// the room that this game goes into starts the visit there (see <see cref="StartVisit"/>), as the things of the
    /// room that roll as they wake do so while it loads, before it is the room this game is in; one of another scene,
    /// like a part of the room loaded later, goes by the visit of the room this game is in.
    /// </summary>
    /// <param name="thing">The object.</param>
    internal int VisitOf(GameObject thing) {
        var scene = thing.scene;
        var gameManager = global::GameManager.instance;
        if (scene.handle != _visitLoad && gameManager != null && scene.name == gameManager.nextSceneName) {
            StartVisit(scene);
        }

        return _visit;
    }

    /// <summary>
    /// Has the visit of the room that this game came into, as it became the room this game is in, if no object of it
    /// asked for it as it loaded (see <see cref="VisitOf"/>).
    /// </summary>
    /// <param name="room">The scene of the room.</param>
    private void StartVisitOf(Scene room) {
        if (room.handle != _visitLoad) {
            StartVisit(room);
        }
    }

    /// <summary>
    /// The name that a thing of the room rolls under from the start of the room, as an action of it rolls, if it goes
    /// by no player and starts alike in every game so (see SharedDice.RoomRollName), or null: a part of the room that
    /// makes creatures that every game runs by itself (see OwnCreatures.IsRoomMaker), and a person of the room as they
    /// pick how they start (see <see cref="FindStartPickKind"/>).
    /// </summary>
    /// <param name="action">The action that rolls.</param>
    private string? RoomRollNameOf(FsmStateAction action) {
        var fsm = action.Fsm;
        if (fsm.GameObject is not { } thing || thing == null) {
            return null;
        }

        var picksItsStart = action.State is { } state && FindStartPickKind(thing, fsm, state) != null;
        return OwnCreatures.IsRoomMaker(thing) || picksItsStart ? OwnCreatures.RoomRollName(thing) : null;
    }

    /// <summary>
    /// Has the visit of a load of a room: the one it is in, if another player is in it, or else the next one, which
    /// every member is told of. What rolled under a name in the room before is forgotten first, before anything of
    /// this one rolls under a name of its own (see SharedDice.ForgetRollNames): forgotten later, as the room became
    /// the one this game is in, what had rolled as the room loaded rolled again from the start of its name.
    /// </summary>
    /// <param name="room">The scene of the room.</param>
    private void StartVisit(Scene room) {
        SharedDice.ForgetRollNames();
        _visitLoad = room.handle;
        _visitRoom = room.name;
        _roomVisits.TryGetValue(room.name, out var last);
        if (_playerData.Values.FirstOrDefault(player => player.Room == room.name) is { } inIt) {
            _visit = last;
            Logger.Info(
                $"[Room visits] '{room.name}' goes on in its visit {last} here, which {inIt.Username} is in" +
                (last == 0 ? ", though this game has heard of no visit of it" : "")
            );
            return;
        }

        _visit = last + 1;
        _roomVisits[room.name] = _visit;
        Logger.Info(
            $"[Room visits] '{room.name}' starts its visit {_visit} here, as nobody else is in it, which every " +
            "member is told"
        );
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Names = [room.name],
            Amounts = [_visit]
        });
    }

    /// <summary>
    /// Tells the members how many visits each room had, as this game counts them, once the saves were checked with
    /// them (see FinishCheck): one who came to the server later counted none of those before.
    /// </summary>
    private void SendRoomVisits() {
        if (_roomVisits.Count == 0) {
            return;
        }

        Logger.Info($"[Room visits] The members are told how many visits each of {_roomVisits.Count} room(s) had");
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomVisit,
            Key = 1,
            Names = _roomVisits.Keys.ToList(),
            Amounts = _roomVisits.Values.ToList()
        });
    }

    /// <summary>
    /// Takes the number of a visit that another game started, or how many visits each room had there (see
    /// <see cref="SendRoomVisits"/>), of which this game keeps the higher.
    /// </summary>
    private void OnRoomVisit(ClientPlayerData player, CoopSaveUpdate update) {
        var counts = update.Key == 1;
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
