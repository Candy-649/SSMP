using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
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
/// 校准", "然后就不要猜了"). Not by what was held up on the way, which is later than the word of its step was: as the link
/// was back after 0.6 s, a flyer 0.1 from where that game had it was put back 6.9 to where it had been, and on from
/// there by each word after (two test games, 12-21). Before, every other game moved it by the scene host's motion of
/// it, gone on from the word at its speed and pulled toward it: there it went after where the player was a whole ping
/// before, as the scene host's went after the figure of that player, and the player chased saw it answer them a ping
/// late. A knockback here plays out first, as there (see <see cref="OwnFollowAfterKnock"/>), and so does a stand still
/// of the whole game (see <see cref="_stoodStillAt"/>).
///
/// Handed over in the middle of such a move, as it turned to another player (see CoopSave.OwnRunners), the creature
/// goes after them at once in the game of that player, which tells where it is there, and in every other game from that
/// word on, put there by it, however near: the move begins again at another player with it, and a creature that moves
/// is put where that of the game that runs it is (D119). Turned as each game came to know of it, 0.1 s apart, it flew
/// off to one side of the player it had turned to in one game and to the other in the other, once from 0.3 to 4.4 apart
/// (two test games, 12-21; USER "这种拉开太容易两边飞了").
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells where it is in a
    /// move after a player (see <see cref="TellOwnFollows"/>): the state machine and state of the move, whom it goes
    /// after in <see cref="CoopSaveUpdate.Part"/>, where it is and how fast it goes in
    /// <see cref="CoopSaveUpdate.Values"/>, x, y and the two speeds, with the time of that game to the server and back
    /// after them, and how many such words that game sent before it in <see cref="CoopSaveUpdate.Sequence"/>.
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
    /// How long after its knockback here ends a creature is still not put where the scene host's is, besides the time
    /// there and back between the two games (see <see cref="OwnFollow.RoundTrip"/>): the word of where it is there tells
    /// of the knockback only that long after the blow, and put where that one was, its knockback was undone (USER 11-18
    /// "检查位置越频繁，就越是会因为正好客机在做反击或者正好客机攻击到怪而重置部分位移").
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
    /// A word of the scene host's game of where a creature, or a part of one, is in a move after a player, with the time
    /// in seconds that a word takes from this game to that one and back: that of each of the two to the server and back,
    /// which is nothing for the game that runs the server.
    /// </summary>
    private sealed record OwnFollow(
        ushort From,
        ulong Number,
        string FsmName,
        string StateName,
        Vector2 Place,
        Vector2 Speed,
        float CameAt,
        float RoundTrip,
        bool Over = false
    );

    /// <summary>
    /// The latest word of the scene host's game of where each creature, or part of one, is in a move after a player.
    /// </summary>
    private readonly Dictionary<GameObject, OwnFollow> _ownFollows = new();

    /// <summary>
    /// The creatures that are compared with the scene host's in a move after a player, with the state machine and the
    /// state that they are in, when it started, the farthest they were from where that game's is, how many times they
    /// were put there and how many they were left where they are, for the log.
    /// </summary>
    private readonly Dictionary<GameObject, (string Fsm, string State, float Since, float Farthest, int Puts, int Left)>
        _followingHost = new();

    /// <summary>
    /// When a creature was last seen knocked back here, for which it is not put where the scene host's is a while (see
    /// <see cref="OwnFollowAfterKnock"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _knockedHereAt = new();

    /// <summary>
    /// When this game last stood still or went slower, as at a clash, for which no creature here is put where the game
    /// that runs it has it for as long as after a knockback (see <see cref="OwnFollowAfterKnock"/>). Both games stand
    /// still for as long, but each at the moment of the move that its creature is at then, and the words of that while
    /// tell of another moment of it: a flyer in the middle of its leap was put on 3.6 and back 5.6 at one clash of
    /// another creature (12-21, two test games).
    /// </summary>
    private float _stoodStillAt = float.NegativeInfinity;

    /// <summary>
    /// Tells where its creatures in moves after a player are, if this game is the scene host's, and looks over the
    /// creatures here that are compared with the scene host's, if it follows that game.
    /// </summary>
    private void UpdateOwnFollows() {
        if (Time.timeScale < 1f) {
            _stoodStillAt = Time.unscaledTime;
        }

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
        if (now < _nextOwnFollowWord || !IsMemberInRoom()) {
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
                var at = OwnCreatures.BodyOf(moving).position;
                var speed = body.linearVelocity;
                SendToRoomMembers(new CoopSaveUpdate {
                    Kind = CoopSaveUpdateKind.OwnCreature,
                    Scene = moving.scene.name,
                    ObjectPath = OwnCreatures.PlaceOf(moving),
                    PartCount = OwnFollowPart,
                    FsmName = MachineKeys.Of(machine),
                    StateName = state.Name,
                    Part = ThrownThings.CodeOf?.Invoke(AimedAtHere(moving)) ?? ThrownThings.NoPlayer,
                    Values = [at.x, at.y, speed.x, speed.y, _netClient.UpdateManager.AverageRtt],
                    Sequence = ++_ownFollowWords
                });
                break;
            }
        }
    }

    /// <summary>
    /// Takes the word of the scene host's game of where a creature, or a part of one, is in a move after a player
    /// there (see <see cref="TellOwnFollows"/>), unless a newer one of that game came already or it was held up on the
    /// way, and, if it is in the move here too, whom it goes after there, and puts it there if it is far from it.
    /// </summary>
    private void TakeOwnFollow(ClientPlayerData player, GameObject moving, CoopSaveUpdate update) {
        if (update.Values.Count < 5 || player.IsBackWithin(OwnFollowInterval) ||
            _ownFollows.TryGetValue(moving, out var had) && had.From == player.Id && had.Number >= update.Sequence) {
            return;
        }

        var word = _ownFollows[moving] = new OwnFollow(
            player.Id, update.Sequence, update.FsmName, update.StateName,
            new Vector2(update.Values[0], update.Values[1]), new Vector2(update.Values[2], update.Values[3]),
            Time.unscaledTime, 2f * WordAge(update.Values[4])
        );
        if (MachineKeys.FindOn(moving, update.FsmName) is not { } machine) {
            return;
        }

        var target = ThrownThings.FigureOf?.Invoke(update.Part, player.Id);

        // It waits here for a step of the game that it was handed to, which has it in another move already, into which
        // it had gone there by itself before it came to that game, which tells no step into it then (see
        // WaitsForStart): it goes into it now, from where it is there, whatever way it was to go here. Only where it
        // waited to go into that very move, one whose way on was that game's to choose stood for 1 s, to that game's
        // next step, and was put 9.1 away then (12-21, two test games)
        if (_awaitsStart.Contains(machine.Fsm) && _heldOwnSteps.TryGetValue(machine.Fsm, out var held) &&
            held.In == machine.Fsm.ActiveStateName && held.In != word.StateName && RunnerOf(machine.Fsm) == player) {
            _awaitsStart.Remove(machine.Fsm);
            _heldOwnSteps.Remove(machine.Fsm);
            if (target != null) {
                GamePatcher.TakeSceneHostsTarget(moving, target);
            }

            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' goes from '{held.In}' to '{word.StateName}' of " +
                $"'{machine.FsmName}', in which the game that runs it has it"
            );
            if (!WouldTouchAt(moving, word.Place)) {
                PutThere(moving, word);
            }

            machine.Fsm.SetStateAsItRuns(word.StateName);
            return;
        }

        if (!ComparesWith(word, machine.Fsm)) {
            return;
        }

        if (target != null) {
            GamePatcher.TakeSceneHostsTarget(moving, target);
            GamePatcher.PointNow(machine);
        }

        PutIfFar(moving, word, _awaitsStart.Remove(machine.Fsm));
    }

    /// <summary>
    /// Puts a creature in a move after a player where the scene host's was as that game told it, going as fast as it
    /// went there, if it is farther from it than <see cref="OwnCreatureNear"/>; not one knocked back here, through its
    /// knockback and a round trip after (see <see cref="OwnFollowAfterKnock"/>), nor any as long after this game stood
    /// still (see <see cref="_stoodStillAt"/>). By the first word of the game that it was handed to, as it
    /// turned to another player in the middle of the move, it is put there however near. Where it would touch the local
    /// player there, it goes on from where it is (see WouldTouchAt), and the next word may put it.
    /// </summary>
    /// <param name="moving">The creature, or a part of one.</param>
    /// <param name="word">Where that of the game that runs it was.</param>
    /// <param name="turned">Whether it is the first word of the game that it was handed to.</param>
    private void PutIfFar(GameObject moving, OwnFollow word, bool turned) {
        var at = OwnCreatures.BodyOf(moving).position;
        var away = Vector2.Distance(word.Place, at);
        NoteFollowing(moving, word, away);
        var stirredAt = _knockedHereAt.TryGetValue(moving, out var knockedAt)
            ? Mathf.Max(knockedAt, _stoodStillAt)
            : _stoodStillAt;
        if (Time.unscaledTime < stirredAt + word.RoundTrip + OwnFollowAfterKnock ||
            (turned
                ? moving.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling
                : away <= OwnCreatureNear)) {
            return;
        }

        var following = _followingHost[moving];
        if (WouldTouchAt(moving, word.Place)) {
            _followingHost[moving] = following with { Left = following.Left + 1 };
            return;
        }

        PutThere(moving, word);
        _followingHost[moving] = following with { Puts = following.Puts + 1 };
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' was {away:F1} from where the game that runs it has it in its " +
            $"move '{word.StateName}' after a player" + (turned ? ", as it turned to another," : ",") + " and is put there"
        );
    }

    /// <summary>
    /// Puts a creature where that of the game that runs it was as it told so, going as fast as it went there.
    /// </summary>
    private void PutThere(GameObject moving, OwnFollow word) {
        PutAt(moving, word.Place);
        if (moving.TryGetComponent<Rigidbody2D>(out var body)) {
            body.linearVelocity = word.Speed;
        }
    }

    /// <summary>
    /// Whether a state machine of a creature here is compared with a word of the scene host's game of where that game's
    /// is: the word is new, of the state that the machine is in and come since it went into it, and the creature plays
    /// no move here by itself.
    /// </summary>
    private bool ComparesWith(OwnFollow word, Fsm fsm) {
        return TellsOfNow(word) && word.FsmName == MachineKeys.Of(fsm) && word.StateName == fsm.ActiveStateName &&
               OwnCreatures.FollowsSceneHost(fsm.GameObject) && !PlaysOwnMove(fsm);
    }

    /// <summary>
    /// Whether a word of where a creature is in a move after a player tells of the move that it is in there now: it is
    /// new, and came since the state machine here went into the state that it is in (see
    /// <see cref="LetGoOfOwnFollow"/>).
    /// </summary>
    private static bool TellsOfNow(OwnFollow word) {
        return !word.Over && Time.unscaledTime - word.CameAt < OwnFollowLifetime;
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
            following = (word.FsmName, word.StateName, Time.unscaledTime, away, 0, 0);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' goes after a player by itself in its move " +
                $"'{word.StateName}' of '{word.FsmName}', {away:F1} from where the game that runs it has it"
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
                _knockedHereAt[moving] = Time.unscaledTime;
            }
        }
    }

    /// <summary>
    /// Ends the comparing of a creature here with the scene host's, which logs how long it went, how far it was from
    /// it at the most, how many times it was put there and how many it was not as it would touch the local player.
    /// </summary>
    private void EndFollowingHost(GameObject? moving) {
        if (moving is null || !_followingHost.Remove(moving, out var following)) {
            return;
        }

        _knockedHereAt.Remove(moving);
        if (moving != null) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(moving)}' went after a player by itself in " +
                $"'{following.State}' for {Time.unscaledTime - following.Since:F2} s, " +
                $"{following.Farthest:F1} from where the game that runs it had it at the most, put there {following.Puts} " +
                "time(s)" + (following.Left > 0
                    ? $", and left {following.Left} time(s) as it would touch the local player there"
                    : "")
            );
        }
    }

    /// <summary>
    /// Forgets the words of where creatures are in moves after a player, as the room is left.
    /// </summary>
    private void ForgetOwnFollows() {
        _ownFollows.Clear();
        _followingHost.Clear();
        _knockedHereAt.Clear();
        _nextOwnFollowWord = 0f;
    }
}
