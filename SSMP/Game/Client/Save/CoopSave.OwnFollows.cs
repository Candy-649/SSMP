using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The way of a creature that every game runs by itself through a move in which it keeps after a player where they
/// are, at a distance from them or right at them (see GamePatcher.MovesAfterAPlayer). The move and whom it goes after
/// are the scene host's game's (USER 11-28 "因为这种怪招式也瞄人，也要等房主说出什么招，往哪打"): that game tells the members
/// in the room where its creature is, how fast it goes and whom it goes after a few times a second. In every game the
/// actions that move the creature after the player go on as the game has them, after that player as that game shows
/// them, and what the state aims at a player, like which way it faces, aims at whom that game's goes after. A game that
/// does not run the room compares its creature with where that game's was as each word comes, guessing nothing: the
/// move began here as the word of its step came, as late as this word is, so both tell of the same moment of it. It
/// puts it there only when it is farther from it than <see cref="OwnCreatureNear"/> (USER 12-20 "保留位置校准，差的多的直接
/// 校准", "然后就不要猜了"). Before, every other game moved it by the scene host's motion of it, gone on from the word at
/// its speed and pulled toward it: there it went after where the player was a whole ping before, as the scene host's
/// went after the figure of that player, and the player chased saw it answer them a ping late. A knockback here plays
/// out first, as there (see <see cref="OwnFollowAfterKnock"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells where it is in a
    /// move after a player (see <see cref="TellOwnFollows"/>): the state machine and state of the move, whom it goes
    /// after in <see cref="CoopSaveUpdate.Part"/>, where it is and how fast it goes in
    /// <see cref="CoopSaveUpdate.Values"/>, x, y and the two speeds, and how many such words that game sent before it
    /// in <see cref="CoopSaveUpdate.Sequence"/>.
    /// </summary>
    private const ushort OwnFollowPart = 23;

    /// <summary>
    /// How long the scene host's game waits between its words of where its creatures are in moves after a player.
    /// </summary>
    private const float OwnFollowInterval = 0.15f;

    /// <summary>
    /// How long a word of where a creature is in a move after a player stands: after it, with no newer one, the
    /// creature is compared with the scene host's no more.
    /// </summary>
    private const float OwnFollowLifetime = 0.6f;

    /// <summary>
    /// How long after its knockback here ends a creature is still not put where the scene host's is, besides the
    /// round trip: the word of where it is there tells of the knockback only a round trip after the blow, and put
    /// where that one was, its knockback was undone (USER 11-18 "检查位置越频繁，就越是会因为正好客机在做反击或者正好客机攻击到怪而
    /// 重置部分位移").
    /// </summary>
    private const float OwnFollowAfterKnock = 0.1f;

    /// <summary>
    /// When the scene host's game next tells where its creatures in moves after a player are.
    /// </summary>
    private float _nextOwnFollowWord;

    /// <summary>
    /// How many words of where its creatures in moves after a player are this game sent.
    /// </summary>
    private ulong _ownFollowWords;

    /// <summary>
    /// A word of the scene host's game of where a creature, or a part of one, is in a move after a player.
    /// </summary>
    private sealed record OwnFollow(
        ushort From,
        ulong Number,
        string FsmName,
        string StateName,
        Vector2 Place,
        Vector2 Speed,
        float CameAt,
        bool Over = false
    );

    /// <summary>
    /// The latest word of the scene host's game of where each creature, or part of one, is in a move after a player.
    /// </summary>
    private readonly Dictionary<GameObject, OwnFollow> _ownFollows = new();

    /// <summary>
    /// The creatures that are compared with the scene host's in a move after a player, with the state machine and the
    /// state that they are in, when it started, the farthest they were from where that game's is and how many times
    /// they were put there, for the log.
    /// </summary>
    private readonly Dictionary<GameObject, (string Fsm, string State, float Since, float Farthest, int Puts)>
        _followingHost = new();

    /// <summary>
    /// Until when a creature knocked back here is not put where the scene host's is (see
    /// <see cref="OwnFollowAfterKnock"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _followHeldAfterKnock = new();

    /// <summary>
    /// Tells where its creatures in moves after a player are, if this game is the scene host's, and looks over the
    /// creatures here that are compared with the scene host's, if it follows that game.
    /// </summary>
    private void UpdateOwnFollows() {
        TellOwnFollows();
        LookOverFollows();
    }

    /// <summary>
    /// Tells the members in the room where the creatures that this game, the scene host's, runs are in moves after a
    /// player, how fast they go and whom they go after, a few times a second (see <see cref="OwnFollowInterval"/>),
    /// having each look whom it goes after first (see GamePatcher.KeepAfterTarget).
    /// </summary>
    private void TellOwnFollows() {
        var now = Time.unscaledTime;
        if (now < _nextOwnFollowWord || IsSceneHost?.Invoke() != true || !IsMemberInRoom()) {
            return;
        }

        _nextOwnFollowWord = now + OwnFollowInterval;
        foreach (var moving in OwnCreatures.AllWithMachines()) {
            if (moving == null || !moving.activeInHierarchy || !OwnCreatures.RunsHere(moving) ||
                !moving.TryGetComponent<Rigidbody2D>(out var body)) {
                continue;
            }

            foreach (var machine in moving.GetComponents<PlayMakerFSM>()) {
                if (OwnCreatures.RunsInEachGame(machine) || machine.Fsm.ActiveState is not { } state ||
                    !KeepsAfterAPlayer(state)) {
                    continue;
                }

                GamePatcher.KeepAfterTarget(machine);
                var at = moving.transform.position;
                var speed = body.linearVelocity;
                SendToRoomMembers(new CoopSaveUpdate {
                    Kind = CoopSaveUpdateKind.OwnCreature,
                    Scene = moving.scene.name,
                    ObjectPath = OwnCreatures.PlaceOf(moving),
                    PartCount = OwnFollowPart,
                    FsmName = MachineKeys.Of(machine),
                    StateName = state.Name,
                    Part = ThrownThings.CodeOf?.Invoke(AimedAtHere(moving)) ?? ThrownThings.NoPlayer,
                    Values = [at.x, at.y, speed.x, speed.y],
                    Sequence = ++_ownFollowWords
                });
                break;
            }
        }
    }

    /// <summary>
    /// Takes the word of the scene host's game of where a creature, or a part of one, is in a move after a player
    /// there (see <see cref="TellOwnFollows"/>), unless a newer one of that game came already, and, if it is in the
    /// move here too, whom it goes after there, and puts it there if it is far from it.
    /// </summary>
    private void TakeOwnFollow(ClientPlayerData player, GameObject moving, CoopSaveUpdate update) {
        if (update.Values.Count < 4 ||
            _ownFollows.TryGetValue(moving, out var had) && had.From == player.Id && had.Number >= update.Sequence) {
            return;
        }

        var word = _ownFollows[moving] = new OwnFollow(
            player.Id, update.Sequence, update.FsmName, update.StateName,
            new Vector2(update.Values[0], update.Values[1]), new Vector2(update.Values[2], update.Values[3]),
            Time.unscaledTime
        );
        if (MachineKeys.FindOn(moving, update.FsmName) is not { } machine || !ComparesWith(word, machine.Fsm)) {
            return;
        }

        if (ThrownThings.FigureOf?.Invoke(update.Part, player.Id) is { } target && target != null) {
            GamePatcher.TakeSceneHostsTarget(moving, target);
            GamePatcher.PointNow(machine);
        }

        PutIfFar(moving, word);
    }

    /// <summary>
    /// Puts a creature in a move after a player where the scene host's was as that game told it, going as fast as it
    /// went there, if it is farther from it than <see cref="OwnCreatureNear"/>; not one knocked back here, through its
    /// knockback and a round trip after (see <see cref="OwnFollowAfterKnock"/>).
    /// </summary>
    private void PutIfFar(GameObject moving, OwnFollow word) {
        var at = moving.transform.position;
        var away = Vector2.Distance(word.Place, at);
        NoteFollowing(moving, word, away);
        if (away <= OwnCreatureNear ||
            _followHeldAfterKnock.TryGetValue(moving, out var until) && Time.unscaledTime < until) {
            return;
        }

        moving.transform.position = new Vector3(word.Place.x, word.Place.y, at.z);
        if (moving.TryGetComponent<Rigidbody2D>(out var body)) {
            body.linearVelocity = word.Speed;
        }

        _followingHost[moving] = _followingHost[moving] with { Puts = _followingHost[moving].Puts + 1 };
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' was {away:F1} from where the scene host's is in its " +
            $"move '{word.StateName}' after a player, and is put there"
        );
    }

    /// <summary>
    /// Whether a state machine of a creature here is compared with a word of the scene host's game of where that game's
    /// is: the word is new, of the state that the machine is in and come since it went into it, and the creature plays
    /// no move here by itself.
    /// </summary>
    private bool ComparesWith(OwnFollow word, Fsm fsm) {
        return !word.Over && Time.unscaledTime - word.CameAt < OwnFollowLifetime &&
               word.FsmName == MachineKeys.Of(fsm) && word.StateName == fsm.ActiveStateName &&
               OwnCreatures.FollowsSceneHost(fsm.GameObject) && !PlaysOwnMove(fsm);
    }

    /// <summary>
    /// Compares a creature no more with the word of the scene host's game of where that game's is that came before a
    /// state machine of it goes into another state here, or into the same one again: it told where that game's was in
    /// the state that it was in then. The great bone flyer, a moment ahead here, went by the word of the slam before in
    /// its next one, 8.5 to 12.1 from where it was told, and slid up to 4.6 across in the moment until a word of the
    /// new one came (the user's log of 11-29, 21:04:52.435, 21:05:01.654 and 21:05:13.860).
    /// </summary>
    private void LetGoOfOwnFollow(Fsm fsm) {
        if (_ownFollows.TryGetValue(fsm.GameObject, out var word) && word.FsmName == MachineKeys.Of(fsm)) {
            _ownFollows[fsm.GameObject] = word with { Over = true };
            EndFollowingHost(fsm.GameObject);
        }
    }

    /// <summary>
    /// Notes that a creature here is compared with the scene host's in the state of a word, how far from where that
    /// game's is, which logs it as it starts in that state.
    /// </summary>
    private void NoteFollowing(GameObject moving, OwnFollow word, float away) {
        if (!_followingHost.TryGetValue(moving, out var following) || following.Fsm != word.FsmName ||
            following.State != word.StateName) {
            EndFollowingHost(moving);
            following = (word.FsmName, word.StateName, Time.unscaledTime, away, 0);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' goes after a player by itself in its move " +
                $"'{word.StateName}' of '{word.FsmName}', {away:F1} from where the scene host's is"
            );
        }

        _followingHost[moving] = following with { Farthest = Mathf.Max(following.Farthest, away) };
    }

    /// <summary>
    /// Forgets the words of the scene host's game that are old, and ends the comparing of the creatures whose words
    /// they were, or that are in another state than that of their word; notes a knockback here of one that is still
    /// compared (see <see cref="OwnFollowAfterKnock"/>).
    /// </summary>
    private void LookOverFollows() {
        if (_ownFollows.Count == 0) {
            return;
        }

        foreach (var (moving, word) in _ownFollows.ToList()) {
            if (moving == null || Time.unscaledTime - word.CameAt >= OwnFollowLifetime) {
                _ownFollows.Remove(moving!);
                EndFollowingHost(moving);
            } else if (MachineKeys.FindOn(moving, word.FsmName) is not { } machine ||
                       !ComparesWith(word, machine.Fsm)) {
                EndFollowingHost(moving);
            } else if (moving.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) {
                _followHeldAfterKnock[moving] =
                    Time.unscaledTime + _netClient.UpdateManager.AverageRtt / 1000f + OwnFollowAfterKnock;
            }
        }
    }

    /// <summary>
    /// Ends the comparing of a creature here with the scene host's, which logs how long it went, how far it was from
    /// it at the most and how many times it was put there.
    /// </summary>
    private void EndFollowingHost(GameObject? moving) {
        if (moving is null || !_followingHost.Remove(moving, out var following)) {
            return;
        }

        _followHeldAfterKnock.Remove(moving);
        if (moving != null) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' went after a player by itself in " +
                $"'{following.State}' for {Time.unscaledTime - following.Since:F2} s, " +
                $"{following.Farthest:F1} from where the scene host's was at the most, put there {following.Puts} " +
                "time(s)"
            );
        }
    }

    /// <summary>
    /// Forgets the words of where creatures are in moves after a player, as the room is left.
    /// </summary>
    private void ForgetOwnFollows() {
        _ownFollows.Clear();
        _followingHost.Clear();
        _followHeldAfterKnock.Clear();
        _nextOwnFollowWord = 0f;
    }
}
