using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Which game runs each creature that every game runs by itself: the game of the player that it goes after, which
/// decides every step of it that looks at the players, whom it goes after and where it goes by where they are, as the
/// scene host's game did for every creature, and tells the others its steps, which take them as they took the scene
/// host's (USER 12-20 "这只怪就整个交给被追的人", "直到那边说要换目标", "然后再交给新的被追的人"). As one went after a
/// player in a game that did not run it, it went after where that game showed them, half a ping late, and the game of
/// the player chased took every step of it half a ping late in turn: what it did by itself meanwhile, like a move that
/// came out there first, was taken back as the step came, and it was put back where the other had it (USER 12-20 "就是有
/// 很多怪重复做动作...招式都出来了又瞬移回去...").
///
/// The game that runs a creature hands it to the game of another player once it goes after them, by whatever turned it,
/// a look for the nearest player, a roll at the start of a move or the wound of their blow (see
/// GamePatcher.TurnedToAnother), as soon as it is through with what it does at a player now: a move at one player, like
/// a catch or a strike back, the answer to a wound, which turns it to the player who dealt it only for a while, and a
/// move that another player's game leads (see <see cref="UpdateRunners"/>). Handed over at the turn itself, it went to
/// the game of the player who struck it at every blow, also when it went back to the other after it, and a catch that
/// it had of one player went on in the game of the other, where the player caught could no longer struggle (review). It
/// tells every member in the room, with the number of the handover, and follows that game from then on. That game runs
/// it from the word on, from where it is there, and every other game follows that game from it. A creature that goes
/// after no one stays with the game that ran it last. One that was never handed over is the scene host's, and so is
/// one whose runner left the room or the game (see <see cref="GiveBackRunsOf"/>), and a boss, whose fight the scene
/// host's game runs. Only a member in the room whose game is told the creatures here is handed one (see
/// SendOwnCreaturesTo): a game that has them where the room starts them would run them from there. A member who comes
/// in is told by each game which creatures it runs (see <see cref="TellRunsTo"/>). With three or four players, each
/// creature is run by the game of the one it goes after, and every other game follows that one; two handovers of one
/// creature with the same number, made by two games at once, go by the one to the player with the higher number, in
/// every game alike.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when the game that runs it hands it to another
    /// (see <see cref="HandOver"/>): the player whose game runs it from then on in <see cref="CoopSaveUpdate.Key"/>, as
    /// the game that sends it names them (see ThrownThings.CodeOf), and the number of the handover in
    /// <see cref="CoopSaveUpdate.Sequence"/>.
    /// </summary>
    private const ushort OwnRunnerPart = 28;

    /// <summary>
    /// The number of the latest handover that this game made or heard of, after which its next one goes (see
    /// <see cref="HandOver"/>): only the game that runs a creature hands it over, so the numbers of its handovers go up
    /// from game to game.
    /// </summary>
    private ulong _handOvers;

    /// <summary>
    /// The creatures that this game runs that were turned to another player, as whom they go after is kept for them
    /// (see GamePatcher.GetEnemyTargetOwner), until each is through with what it does at a player now and is handed
    /// over or goes after this game's player again (see <see cref="UpdateRunners"/>).
    /// </summary>
    private readonly HashSet<GameObject> _turnedToAnother = [];

    /// <summary>
    /// The creatures of <see cref="_turnedToAnother"/> looked at in a frame, kept to make no garbage.
    /// </summary>
    private readonly List<GameObject> _turnedLookedAt = [];

    /// <summary>
    /// The players who left the game, by their numbers: a handover to one of them that comes after they left names no
    /// one here, and the creature is the scene host's (see <see cref="TakeRunnerWord"/>). This game's own player is the
    /// one whose number is not among those of the others.
    /// </summary>
    private readonly HashSet<ushort> _playersGone = [];

    /// <summary>
    /// Has the game patcher tell this game as a creature that it runs turns to another player (see
    /// <see cref="UpdateRunners"/>).
    /// </summary>
    private void RegisterRunnerHooks() {
        GamePatcher.TurnedToAnother = (owner, _) => _turnedToAnother.Add(owner);
    }

    /// <summary>
    /// Hands each creature that this game runs and that was turned to another player to the game of the player whom it
    /// goes after, once it is through with what it does at a player now (see the summary above), each frame: one that
    /// goes after this game's player again, or after no one, stays here. One that goes after a member in the room whose
    /// game is not told the creatures here yet waits for it.
    /// </summary>
    private void UpdateRunners() {
        if (_turnedToAnother.Count == 0) {
            return;
        }

        _turnedLookedAt.Clear();
        _turnedLookedAt.AddRange(_turnedToAnother);
        foreach (var owner in _turnedLookedAt) {
            if (owner == null || !OwnCreatures.RunsHere(owner)) {
                _turnedToAnother.Remove(owner!);
                continue;
            }

            if (!GamePatcher.IsSettled(owner, out var player) ||
                OwnCreatures.Owning(owner) is not { } creature || FollowsLedMove(creature)) {
                continue;
            }

            if (player == null || HeroController.SilentInstance is { } hero && player == hero.gameObject ||
                ThrownThings.CodeOf?.Invoke(player) is not { } code || !_playerData.TryGetValue(code, out var member) ||
                !member.IsInLocalScene) {
                _turnedToAnother.Remove(owner);
                continue;
            }

            if (!_checkedMembers.Contains(code)) {
                continue;
            }

            _turnedToAnother.Remove(owner);
            HandOver(creature, code);
        }
    }

    /// <summary>
    /// Whether a state machine of a creature follows a move that another player's game leads (see CoopSave.OwnLedMoves).
    /// </summary>
    private bool FollowsLedMove(GameObject creature) {
        foreach (var fsm in _ledMoves.Keys) {
            if (fsm.GameObject != null && fsm.GameObject.transform.IsChildOf(creature.transform)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Hands a creature that this game runs to the game of another player whom it goes after here, which runs it from
    /// then on (see the summary above), and follows that game from now on: the members in the room are told.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="code">The number of the player.</param>
    private void HandOver(GameObject creature, ushort code) {
        // A boss stays with the scene host's game, which runs its room, its arena and the parts of its fight, and every
        // step of it goes with those there
        if (BossRoomCoop.FindBossRoot(creature.transform) != null) {
            return;
        }

        var number = ++_handOvers;
        OwnCreatures.SetRunner(creature, new OwnCreatures.Runner(code, false, number));
        LetGoOfRunning(creature);
        var place = OwnCreatures.PlaceOf(creature);
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = place,
            PartCount = OwnRunnerPart,
            Key = code,
            Sequence = number
        });
        Logger.Info(
            $"[Own creatures] '{place}' goes after the player {code} now, and is handed to their game, which runs it " +
            $"from now on (handover {number}); this game follows it"
        );
    }

    /// <summary>
    /// Takes the word of the game that ran a creature that it hands it to another (see <see cref="HandOver"/>), unless a
    /// later handover of it came already: this game runs it from now on if it is handed to this game's player, and
    /// follows the game that it is handed to otherwise. Handed to a player who is not in the room any more, or who left
    /// the game, it is the scene host's.
    /// </summary>
    private void TakeRunnerWord(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        var number = update.Sequence;
        if (number > _handOvers) {
            _handOvers = number;
        }

        // The player as the game that sent it names them: its own, as it tells a member who came in what it runs, or
        // another, whose number is theirs in every game
        var code = (ushort) update.Key;
        var runner = code == ThrownThings.ThrowersPlayer ? player.Id : code;
        var place = OwnCreatures.PlaceOf(creature);
        if (OwnCreatures.RunnerOf(creature) is { } had &&
            (had.Number > number || had.Number == number && had.Player >= runner)) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game handed '{place}' to the game of the player {runner} " +
                $"(handover {number}), which a later handover here went past (handover {had.Number})"
            );
            return;
        }

        var ranHere = OwnCreatures.RunsHere(creature);
        var known = _playerData.TryGetValue(runner, out var member);
        if (known ? !member!.IsInLocalScene : _playersGone.Contains(runner)) {
            OwnCreatures.ForgetRunner(creature);
            var hosts = IsSceneHost?.Invoke() == true;
            Logger.Info(
                $"[Own creatures] {player.Username}'s game handed '{place}' to the game of the player {runner} " +
                $"(handover {number}), who is not in the room any more: " +
                (hosts ? "this game, the scene host's, runs it from now on" : "it follows the scene host's")
            );
            if (hosts && !ranHere) {
                TakeOverRunning(creature, false);
            } else if (!hosts && ranHere) {
                LetGoOfRunning(creature);
            }

            return;
        }

        var here = !known;
        OwnCreatures.SetRunner(creature, new OwnCreatures.Runner(runner, here, number));
        if (here) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game handed '{place}' to this game, whose player it goes after " +
                $"(handover {number}): this game runs it from now on"
            );
            if (!ranHere) {
                TakeOverRunning(creature, true);
            }

            return;
        }

        Logger.Info(
            $"[Own creatures] {player.Username}'s game handed '{place}' to the game of the player {runner} (handover " +
            $"{number}), which this game follows from now on"
        );
        if (ranHere) {
            LetGoOfRunning(creature);
        }
    }

    /// <summary>
    /// Tells a member who came into the room which creatures this game runs as they were handed to it (see
    /// <see cref="HandOver"/>), so that their game follows this one for them. Every game tells its own.
    /// </summary>
    private void TellRunsTo(ClientPlayerData player) {
        if (!_checkedMembers.Contains(player.Id)) {
            return;
        }

        foreach (var (creature, runner) in OwnCreatures.AllRunners()) {
            if (!runner.Here || creature == null || !creature.activeInHierarchy) {
                continue;
            }

            SendToMember(player.Id, new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.OwnCreature,
                Scene = creature.scene.name,
                ObjectPath = OwnCreatures.PlaceOf(creature),
                PartCount = OwnRunnerPart,
                Key = ThrownThings.ThrowersPlayer,
                Sequence = runner.Number
            });
            Logger.Info(
                $"[Own creatures] {player.Username} is told that this game runs '{OwnCreatures.PlaceOf(creature)}' " +
                $"(handover {runner.Number})"
            );
        }
    }

    /// <summary>
    /// Gives each creature that the game of a player ran back to the scene host's, as that player left the room or the
    /// game: the scene host's game runs it from now on, from where it is there, and every other game follows that one.
    /// </summary>
    /// <param name="id">The number of the player.</param>
    /// <param name="leftTheGame">Whether they left the game, rather than the room.</param>
    private void GiveBackRunsOf(ushort id, bool leftTheGame) {
        if (leftTheGame) {
            _playersGone.Add(id);
        }

        var given = OwnCreatures.ForgetRunnerOf(id);
        if (given.Count == 0) {
            return;
        }

        var runsHere = IsSceneHost?.Invoke() == true;
        foreach (var creature in given) {
            if (creature == null) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' was run by the game of the player {id}, who left, " +
                (runsHere ? "and this game, the scene host's, runs it from now on" : "and follows the scene host's")
            );
            if (runsHere) {
                TakeOverRunning(creature, false);
            }
        }
    }

    /// <summary>
    /// Has this game run a creature from now on, from where it is here, as it was handed to this game or given back to
    /// it as the scene host's (see the summary above): what this game kept as one that followed the game that ran it
    /// goes, as it would as this game came to run the room. Its steps held for a step of that game take their states
    /// again by themselves (see UpdateOwnCreatureHolds), the moves of another player's that it followed end (see
    /// UpdateLedMoves), and a move that it played here by itself as a follower goes on as its own, telling no one. Handed
    /// to this game, it goes after this game's player, as it went after them there.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="toLocalPlayer">Whether it was handed to this game as it turned to this game's player.</param>
    private void TakeOverRunning(GameObject creature, bool toLocalPlayer) {
        if (toLocalPlayer && HeroController.SilentInstance is { } hero) {
            GamePatcher.TakeSceneHostsTarget(creature, hero.gameObject);
        }

        _ownFollows.Remove(creature);
        EndFollowingHost(creature);
        _wordsAsItComesOut.Remove(creature);
        _stepsInLine.Remove(creature);
        GamePatcher.RetellOwnWalksOf(creature);
        ForgetOf(creature, _ownLeaps);
        ForgetOf(creature, _awaitedBlows);
        ForgetOf(creature, _stepsBeforeBlow);
        ForgetOf(creature, _keptOwnSteps);
        ForgetOf(creature, _stepsHeldInMove);
    }

    /// <summary>
    /// Forgets what this game kept of the state machines of a creature, as one that followed the game that ran it (see
    /// <see cref="TakeOverRunning"/>).
    /// </summary>
    private static void ForgetOf<TValue>(GameObject creature, Dictionary<HutongGames.PlayMaker.Fsm, TValue> kept) {
        if (kept.Count == 0) {
            return;
        }

        foreach (var fsm in new List<HutongGames.PlayMaker.Fsm>(kept.Keys)) {
            if (fsm.GameObject == null || fsm.GameObject.transform.IsChildOf(creature.transform)) {
                kept.Remove(fsm);
            }
        }
    }

    /// <summary>
    /// Has this game follow a creature that it ran from now on, as it hands it to another game (see
    /// <see cref="HandOver"/>): it tells no more where it is in a move after a player (see CoopSave.OwnFollows), nor
    /// anything else of it, and takes the steps of the game that runs it now.
    /// </summary>
    private void LetGoOfRunning(GameObject creature) {
        _ownFollows.Remove(creature);
        EndFollowingHost(creature);
    }

    /// <summary>
    /// Sends an update that only the game that runs a creature takes to that game alone: the catch of a player, the
    /// strike back at their blow and the steps of a move that their game leads, which the scene host's game took for
    /// every creature before (see SendToSceneHost). Nothing goes for one that this game runs now, as it was handed to
    /// this game in the move: what it does here is its own.
    /// </summary>
    private void SendToRunnerOf(GameObject part, CoopSaveUpdate update) {
        if (OwnCreatures.RunsHere(part)) {
            return;
        }

        if (OwnCreatures.Owning(part) is { } creature && OwnCreatures.RunnerOf(creature) is { Here: false } runner) {
            if (IsLeavingOnDebugTrip?.Invoke() != true) {
                SendToMember(runner.Player, update);
            }

            return;
        }

        SendToSceneHost(update);
    }

    /// <summary>
    /// Sends an update to one member, as one in the room is sent (see SendToRoomMembers).
    /// </summary>
    private void SendToMember(ushort id, CoopSaveUpdate update) {
        update.TargetId = id;
        Send(update);
    }
}
