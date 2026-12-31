using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Which game runs each creature that every game runs by itself: the game of the player that it goes after, which
/// decides every step of it that looks at the players, whom it goes after and where it goes by where they are, as the
/// scene host's game did for every creature, and tells the others its steps, which take them as they took the scene
/// host's (the user, 12-20). As one went after a player in a game that did not run it, it went after where that game
/// showed them, half a ping late, and the game of the player chased took every step of it half a ping late in turn:
/// what it did by itself meanwhile, like a move that came out there first, was taken back as the step came, and it was
/// put back where the other had it (the user, 12-20).
///
/// The game that runs a creature hands it to the game of another player once it goes after them, by whatever turned it,
/// a look for the nearest player, a roll at the start of a move or the wound of their blow (see
/// GamePatcher.TurnedToAnother), as soon as it is through with what it does at a player now: a move at one player, like
/// a catch or a strike back, the answer to a wound, which turns it to the player who dealt it only for a while, and a
/// move that another player's game leads (see <see cref="UpdateRunners"/>). Handed over at the turn itself, it went to
/// the game of the player who struck it at every blow, also when it went back to the other after it, and a catch that
/// it had of one player went on in the game of the other, where the player caught could no longer struggle (review). It
/// tells every member in the room, with the number of the handover, and follows that game from then on. That game runs
/// it from the word on, from where it is there, and every other game follows that game from it.
///
/// One that goes after another player from a step on that takes it into a state in which it keeps after them is handed
/// over before the step (see <see cref="HandsOverBefore"/>), which the game that it is handed to takes, and every other
/// game waits for that game to start it as it goes into its next move after a player, and for no other move (see
/// <see cref="WaitsForStart"/>; the user, 12-21). Handed over a frame after the step, it had started that move here
/// already, a round trip before the word of that game came, and there after the player that it had turned from, until
/// it was handed over: a flyer that keeps its distance flew off to one side of them in one game and to the other in the
/// other, and was put back 2.0 to 3.9 half a second later, at 4 of the 29 handovers of two test games (12-21). Any
/// other step, like the start of a strike, it still takes here, at the player that it turned to, and is handed over
/// after: handed over as it came to where it strikes from, a flyer flew on for the round trip until the word of its
/// strike came, and was put back 1.7 (12-21). The game that it is handed to takes every step of that game's that came
/// before the word first, also those that still wait here behind a move that ends (see
/// <see cref="TakeStepsBeforeRunning"/>).
///
/// A game that has a creature out, which waits there for a step of the game that runs it, asks that one for it, which
/// hands it over where it does not have it out itself (see <see cref="AskForIt"/>): the game of a player who goes into
/// the chamber of a boss puts away what is above it, and the birds there stood still for 68 s in the game of the other
/// player, who had come back into the room from their death, until they went into the chamber too (the user's log of
/// 12-21, 21:28:08; both games have them for their own player, as each has the room around them).
///
/// A creature that goes after no one stays with the game that ran it last. One that was never handed over is the scene
/// host's, and so is one whose runner left the room or the game (see <see cref="GiveBackRunsOf"/>). A boss is handed
/// over like any creature (the user, 12-22); until 0.5.35 it stayed with the scene host's game, whoever it went after.
/// What of its fight is no creature, like the controller that calls its moves (see CoopSave.DirectedFights) and the
/// start of the fight, stays with that game, and tells the boss there and in every other game. Only a member in the
/// room whose game is told the creatures here is handed one (see SendOwnCreaturesTo): a game that has them where the
/// room starts them would run them from there. A member who comes in is told by each game which creatures it runs (see
/// <see cref="TellRunsTo"/>). With three or four players, each creature is run by the game of the one it goes after,
/// and every other game follows that one; two handovers of one creature with the same number, made by two games at
/// once, go by the one to the player with the higher number, in every game alike.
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
    /// What an update of a creature that every game runs by itself is when a game that has it out asks the game that
    /// runs it for it (see <see cref="AskForIt"/>).
    /// </summary>
    private const ushort OwnAskPart = 29;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when a game in which it came into what kills it
    /// asks the game that runs it where it is there (see <see cref="AskWhereItIs"/>).
    /// </summary>
    private const ushort OwnLostPart = 33;

    /// <summary>
    /// How long a creature waits here for a step of the game that runs it, in seconds, before this game asks that one
    /// for it, and before it asks once more: of the 2060 waits in both logs of 12-21, 2.4 hours, 36 were longer.
    /// </summary>
    private const float AskAfter = 0.5f;

    /// <summary>
    /// When this game last asked for each creature that waited here for long, by Time.unscaledTime (see
    /// <see cref="AskForIt"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _askedAt = new();

    /// <summary>
    /// The creatures handed to this game that it runs only once another creature has told them here what it told them
    /// there, each with the word of the handover and whose game it came from (see <see cref="WaitsToBeTold"/>).
    /// </summary>
    private readonly Dictionary<GameObject, (ClientPlayerData Player, CoopSaveUpdate Word)> _handedBeforeTold = new();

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
    /// The state machines of the creatures that another game was handed that it has not started here yet (see
    /// <see cref="WaitsForStart"/>).
    /// </summary>
    private readonly HashSet<Fsm> _awaitsStart = [];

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
            HandOverOnceThrough(owner);
        }
    }

    /// <summary>
    /// Settles whom a creature that this game runs goes after from a step on that a state machine of it takes by itself:
    /// as it rolls that at the start of a move, or as its answer to a wound or its move at a player ends (see
    /// GamePatcher.SettleTargetFor). If that is another player, as one of its ranges found them or by the step, and it is
    /// through with what it does at a player now (see <see cref="UpdateRunners"/>), hands it to their game before the
    /// step, where the step takes it into a state in which it keeps after them. Whether this game follows another from
    /// the step on.
    /// </summary>
    /// <param name="machine">The state machine, in the state that the step leads out of.</param>
    /// <param name="toState">The state that the step leads to.</param>
    private bool HandsOverBefore(PlayMakerFSM machine, FsmState toState) {
        GamePatcher.SettleTargetFor(machine, toState, machine.Fsm.ActiveState);
        if (_turnedToAnother.Count == 0 || !KeepsAfterAPlayer(toState)) {
            return false;
        }

        var creature = OwnCreatures.Owning(machine.gameObject);
        foreach (var owner in _turnedToAnother) {
            if (owner != null && OwnCreatures.Owning(owner) == creature) {
                HandOverOnceThrough(owner);
                break;
            }
        }

        return OwnCreatures.FollowsSceneHost(machine.gameObject);
    }

    /// <summary>
    /// Hands a creature that this game runs and that was turned to another player to the game of the player whom it goes
    /// after, if it is through with what it does at a player now (see <see cref="UpdateRunners"/>).
    /// </summary>
    /// <param name="owner">The creature, as whom it goes after is kept for it (see
    /// <see cref="_turnedToAnother"/>).</param>
    private void HandOverOnceThrough(GameObject owner) {
        if (owner == null || !OwnCreatures.RunsHere(owner)) {
            _turnedToAnother.Remove(owner!);
            return;
        }

        if (!GamePatcher.IsSettled(owner, out var player) ||
            OwnCreatures.Owning(owner) is not { } creature || FollowsLedMove(creature)) {
            return;
        }

        if (player == null || HeroController.SilentInstance is { } hero && player == hero.gameObject ||
            ThrownThings.CodeOf?.Invoke(player) is not { } code || !_playerData.TryGetValue(code, out var member) ||
            !member.IsInLocalScene) {
            _turnedToAnother.Remove(owner);
            return;
        }

        if (!_checkedMembers.Contains(code)) {
            return;
        }

        _turnedToAnother.Remove(owner);
        HandOver(creature, code);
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
    /// Asks the game that runs a creature for it, as a state machine of it has waited here for a step of that game's for
    /// <see cref="AskAfter"/>, and each time that it has for as long again: that game may not have it out, and would never
    /// take one (see <see cref="OnAskedFor"/>).
    /// </summary>
    /// <param name="fsm">The state machine that waits.</param>
    /// <param name="held">How it waits.</param>
    private void AskForIt(Fsm fsm, OwnHold held) {
        var now = Time.unscaledTime;
        if (now - held.At < AskAfter || held.In != fsm.ActiveStateName) {
            return;
        }

        var creature = OwnCreatures.Owning(fsm.GameObject);
        if (creature == null || !creature.activeInHierarchy ||
            _askedAt.TryGetValue(creature, out var asked) && now - asked < AskAfter ||
            !OwnCreatures.FollowsSceneHost(creature) || OwnCreatures.IsMarkedDead(creature)) {
            return;
        }

        _askedAt[creature] = now;
        SendToRunnerOf(creature, new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(creature),
            PartCount = OwnAskPart
        });
    }

    /// <summary>
    /// Takes the word of a game that has a creature out which waits there for a step of this game's (see
    /// <see cref="AskForIt"/>): one that this game runs and that is alive but not out here, as the room put away what it
    /// hangs under or as it never came out, is handed to that game, which runs it from then on. One that is out here has
    /// just not taken the step yet, and one that went away here by itself after it was out is gone. While the saves are
    /// checked anew, as another member joins, no one is told of a handover: that game asks once more after it.
    /// </summary>
    private void OnAskedFor(ClientPlayerData player, CoopSaveUpdate update) {
        if (_checkedMembers.Contains(player.Id) && player.IsInLocalScene &&
            OwnCreatures.Find(update.Scene, update.ObjectPath) is { activeInHierarchy: false } creature &&
            OwnCreatures.RunsHere(creature) && !OwnCreatures.IsMarkedDead(creature) && !_gone.Contains(creature) &&
            (creature.activeSelf || !OwnCreatures.HasBeenOut(creature))) {
            HandOver(creature, player.Id);
        }
    }

    /// <summary>
    /// Asks the game that runs a creature where it is there, as it came into what kills it here, like the sea, which it
    /// does in that game alone (see CoopHits.KeptAlive): it went another way here, and is put back where it is there
    /// (see <see cref="OnLost"/>), unless it dies there too. A creature is put where it is there only as it makes
    /// a move there: one that landed on the deck of a submarine in the partner's game had come down short of it in the
    /// user's, and made no move for 16 s, in which the partner struck it six times and bounced up off it, by the user,
    /// who saw nothing there, as theirs was 142 below (both logs of 12-25, 22:00:22.470 to 22:00:40.736). Another was
    /// handed to the game in which it lay in the sea, which ran it from there (both logs, 22:12:29.609).
    /// </summary>
    private void AskWhereItIs(GameObject creature) {
        var place = OwnCreatures.PlaceOf(creature);
        Logger.Info($"[Own creatures] The game that runs '{place}' is asked where it is there");
        SendToRunnerOf(creature, new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = place,
            PartCount = OwnLostPart
        });
    }

    /// <summary>
    /// Takes the word of a game that a creature came into what kills it there (see <see cref="AskWhereItIs"/>): that
    /// game is told how it stands here, as a member who comes into the room is, unless it died here, as that game hears
    /// anyway. So does a game that has just handed it to that one, whose word of that crossed with this one.
    /// </summary>
    private void OnLost(ClientPlayerData player, CoopSaveUpdate update) {
        if (_checkedMembers.Contains(player.Id) && player.IsInLocalScene &&
            OwnCreatures.Find(update.Scene, update.ObjectPath) is { activeInHierarchy: true } creature &&
            !OwnCreatures.IsMarkedDead(creature)) {
            TellOwnStates(player, creature, null);
        }
    }

    /// <summary>
    /// Hands a creature that this game runs to the game of another player whom it goes after here, or who has it out
    /// while it is not out here, which runs it from then on (see the summary above), and follows that game from now on:
    /// the members in the room are told.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="code">The number of the player.</param>
    private void HandOver(GameObject creature, ushort code) {
        var number = ++_handOvers;
        OwnCreatures.SetRunner(creature, new OwnCreatures.Runner(code, false, number));
        ForgetStepsCame(creature);
        LetGoOfRunning(creature);
        AwaitStartOf(creature);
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
            $"[Own creatures] '{place}' " + (creature.activeInHierarchy ? "goes after" : "is not out here, but is for") +
            $" the player {code} now, and is handed to their game, which runs it from now on (handover {number}); this " +
            "game follows it"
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
        if (!known && !ranHere && WaitsToBeTold(creature)) {
            _handedBeforeTold[creature] = (player, update);
            Logger.Info(
                $"[Own creatures] {player.Username}'s game handed '{place}' to this game (handover {number}), which " +
                "runs it once what told it to go there has told it here"
            );
            return;
        }

        ForgetStepsCame(creature);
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
        if (here && !ranHere) {
            TakeStepsBeforeRunning(creature);
        }

        OwnCreatures.SetRunner(creature, new OwnCreatures.Runner(runner, here, number));
        if (here) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game handed '{place}' to this game, whose player it goes after " +
                $"or which has it out (handover {number}): this game runs it from now on"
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

        AwaitStartOf(creature);
    }

    /// <summary>
    /// Whether a creature keeps a step of the game that runs it that another creature told it to take there, and has
    /// not here yet (see <see cref="ToldKey"/>), like what a boss puts in place and throws. Handed over right as it was
    /// thrown there, it took the step at once, before this game runs it (see <see cref="TakeStepsBeforeRunning"/>), and
    /// flew off from where it lies away, 159 from the room, and the boss here, a moment behind, threw another one (two
    /// test games, 12-23).
    /// </summary>
    private bool WaitsToBeTold(GameObject creature) {
        return _keptOwnSteps.Any(
            pair => IsOf(pair.Key, creature) && pair.Value.Exists(each => each.Step is { PartCount: 0, Key: ToldKey })
        );
    }

    /// <summary>
    /// Has this game run each creature handed to it that waited to be told here (see <see cref="WaitsToBeTold"/>), once
    /// it has been, or was put to that step as it was not told in time.
    /// </summary>
    private void UpdateHandedBeforeTold() {
        if (_handedBeforeTold.Count == 0) {
            return;
        }

        foreach (var creature in _handedBeforeTold.Keys.ToList()) {
            if (creature != null && WaitsToBeTold(creature)) {
                continue;
            }

            _handedBeforeTold.Remove(creature!, out var handed);
            if (creature != null) {
                TakeRunnerWord(handed.Player, creature, handed.Word);
            }
        }
    }

    /// <summary>
    /// Has the state machines of a creature that was handed to another game wait for that game to start it (see
    /// <see cref="WaitsForStart"/>).
    /// </summary>
    private void AwaitStartOf(GameObject creature) {
        foreach (var machine in creature.GetComponentsInChildren<PlayMakerFSM>(true)) {
            _awaitsStart.Add(machine.Fsm);
        }
    }

    /// <summary>
    /// Whether a state machine of a creature that was handed to another game waits, as it would go by a way of its own
    /// into a state in which it keeps after a player (see <see cref="KeepsAfterAPlayer"/>), for that game to start it:
    /// by the first step of it that it did not take here already, or by the first word of where it is in that state (see
    /// CoopSave.OwnFollows). The game that ran it until then is a round trip ahead of that one and would start the move
    /// from elsewhere, at the player where it has them, and what is different as such a move starts adds up over it, most
    /// of all where it keeps its distance from the player. So does one that would go into a state that goes by the
    /// players (see <see cref="GoesByPlayers"/>), whose step out of it waits for that game, and in which it runs, as it
    /// ran before or as it sets off in it (see <see cref="SetsOffIn"/>): a round trip ahead, it ran on for so long as
    /// it waited there, in the middle of its flight, and was put 4.0 back (the partner's log of 12-31, 23:01:32.736).
    /// From that start on it is behind that game, as in any that follows, and goes on by itself where it did before.
    /// Not one on a way of its own from a blow here, which plays at once.
    /// </summary>
    private bool WaitsForStart(Fsm fsm, FsmState state) {
        return _awaitsStart.Contains(fsm) && !_ownWays.Contains(fsm) &&
               (KeepsAfterAPlayer(state) ||
                GoesByPlayers(state) && (SetsOffIn(state) || !StandsStill(fsm)));
    }

    /// <summary>
    /// Whether a creature sets off in a state: it gives the creature a speed at which that runs rather than stands (see
    /// <see cref="RunsPastSpeed"/>), or one that is worked out as it starts, or speeds it up.
    /// </summary>
    private static bool SetsOffIn(FsmState state) {
        return Array.Exists(
            state.Actions,
            action => action.Enabled && SetsSpeed(action) && action switch {
                SetVelocity2d set => Runs(set.x) || Runs(set.y) || set.vector is { IsNone: false } both &&
                    (both.UseVariable || both.Value.magnitude >= RunsPastSpeed),
                SetVelocityByScale set => Runs(set.speed) || Runs(set.ySpeed),
                _ => !action.GetType().Name.StartsWith("Decelerate", StringComparison.Ordinal)
            }
        );

        static bool Runs(FsmFloat speed) {
            return speed is { IsNone: false } && (speed.UseVariable || Mathf.Abs(speed.Value) >= RunsPastSpeed);
        }
    }

    /// <summary>
    /// Tells a member who came into the room which creatures this game runs as they were handed to it (see
    /// <see cref="HandOver"/>), so that their game follows this one for them, or asks this one for those that are not
    /// out here (see <see cref="AskForIt"/>). Every game tells its own.
    /// </summary>
    private void TellRunsTo(ClientPlayerData player) {
        foreach (var (creature, runner) in OwnCreatures.AllRunners()) {
            if (!runner.Here || creature == null) {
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

            ForgetStepsCame(creature);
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
    /// Has a creature that is handed to this game take the steps of the game that ran it that came before and still wait
    /// here, as it was a moment behind, before this game runs it: they are its steps, which every other game took. Let
    /// go of, the same step came once more from this game, and the game that had handed it over played it twice: a flyer
    /// drew back, stood where it had begun to and drew back again (two test games, 12-21). Not in a move that it plays
    /// here by itself, like a catch of this game's player, which goes on.
    /// </summary>
    private void TakeStepsBeforeRunning(GameObject creature) {
        // One that is through such a move goes on from the steps that waited for the end of it first
        UpdateOwnLeaps();
        if (InOwnLeap(creature) || HoldsAPlayer(creature) ||
            LineOf(creature) == null && !_keptOwnSteps.Keys.Any(fsm => IsOf(fsm, creature))) {
            return;
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' takes the steps of the game that ran it that wait " +
            "here first, before this game runs it"
        );
        TakeStepsAtHand(creature, PlayLastFramesAsIs);
    }

    /// <summary>
    /// Has this game run a creature from now on, from where it is here, as it was handed to this game or given back to
    /// it as the scene host's (see the summary above): what this game kept as one that followed the game that ran it
    /// goes, as it would as this game came to run the room. Its steps held for a step of that game take their states
    /// again by themselves (see UpdateOwnCreatureHolds), the moves of another player's that it followed end (see
    /// UpdateLedMoves), and a move that it played here by itself as a follower goes on as its own, telling no one. The
    /// strikes that waited among the steps in its line are taken all the same, as every other game took them. Handed to
    /// this game, it goes after this game's player, as it went after them there, also with what it does now, and the
    /// others are told at once where it is in a move after them (see CoopSave.OwnFollows).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="toLocalPlayer">Whether it was handed to this game as it turned to this game's player.</param>
    private void TakeOverRunning(GameObject creature, bool toLocalPlayer) {
        if (toLocalPlayer && HeroController.SilentInstance is { } hero) {
            GamePatcher.TakeSceneHostsTarget(creature, hero.gameObject);
        }

        _nextOwnFollowWord = 0f;
        ForgetPath(creature);
        ForgetOf(creature, _awaitsStart);
        _ownFollows.Remove(creature);
        EndFollowingHost(creature);
        ForgetWordsForComingOut(creature);
        _stepsInLine.Remove(creature, out var line);
        GamePatcher.RetellOwnWalksOf(creature);
        ForgetOf(creature, _ownLeaps);
        ForgetOf(creature, _awaitedBlows);
        ForgetOf(creature, _stepsBeforeBlow);
        ForgetOf(creature, _keptOwnSteps);
        ForgetOf(creature, _earlyWords);
        foreach (var (player, strike) in line?.Steps.Where(each => each.Step.Blow != null) ?? []) {
            TakeWord(player, strike, true);
        }
    }

    /// <summary>
    /// Forgets what this game kept of the state machines of a creature, as one that followed the game that ran it (see
    /// <see cref="TakeOverRunning"/>).
    /// </summary>
    private static void ForgetOf<TValue>(GameObject creature, Dictionary<Fsm, TValue> kept) {
        if (kept.Count == 0) {
            return;
        }

        foreach (var fsm in new List<Fsm>(kept.Keys)) {
            if (IsOf(fsm, creature)) {
                kept.Remove(fsm);
            }
        }
    }

    /// <inheritdoc cref="ForgetOf{TValue}"/>
    private static void ForgetOf(GameObject creature, HashSet<Fsm> kept) {
        kept.RemoveWhere(fsm => IsOf(fsm, creature));
    }

    /// <summary>
    /// Whether a state machine is of a creature or of a part of it, or is gone.
    /// </summary>
    private static bool IsOf(Fsm fsm, GameObject creature) {
        return fsm.GameObject == null || fsm.GameObject.transform.IsChildOf(creature.transform);
    }

    /// <summary>
    /// Has this game follow a creature that it ran from now on, as it hands it to another game (see
    /// <see cref="HandOver"/>): it tells no more where it is in a move after a player (see CoopSave.OwnFollows), nor
    /// anything else of it, and takes the steps of the game that runs it now. None of those is a step that it took
    /// here as it ran it, which it told itself, and none of its state machines goes on by itself from a blow here,
    /// which every game had by its steps.
    /// </summary>
    private void LetGoOfRunning(GameObject creature) {
        ForgetPath(creature);
        _ownFollows.Remove(creature);
        EndFollowingHost(creature);
        ForgetOf(creature, _ownSteps);
        ForgetOf(creature, _ownWays);
        ForgetOf(creature, _earlyWords);
    }

    /// <summary>
    /// Sends an update that only the game that runs a creature takes to that game alone: the catch of a player, the
    /// strike back at their blow, a hurt of theirs and the steps of a move that their game leads, which the scene
    /// host's game took for every creature before (see SendToSceneHost). Nothing goes for one that this game runs now,
    /// as it was handed to this game in the move: what it does here is its own.
    /// </summary>
    private void SendToRunnerOf(GameObject part, CoopSaveUpdate update) {
        if (OwnCreatures.RunsHere(part)) {
            return;
        }

        if (OwnCreatures.Owning(part) is { } creature && OwnCreatures.RunnerOf(creature) is { Here: false } runner) {
            SendToMember(runner.Player, update);
        } else {
            SendToSceneHost(update);
        }
    }

    /// <summary>
    /// Sends an update to one member, as one in the room is sent (see SendToRoomMembers).
    /// </summary>
    private void SendToMember(ushort id, CoopSaveUpdate update) {
        if (IsLeavingOnDebugTrip?.Invoke() == true) {
            return;
        }

        update.TargetId = id;
        Send(update);
    }
}
