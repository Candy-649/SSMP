using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The creatures that fight the room's creatures beside the players, as the allies of some fights do, which every game
/// runs by itself (see EntityRegistryEntry.FightsCreatures). Which creature one goes for is the scene host's game's
/// pick, and so is what it does by where that creature is, as what a creature does by where a player is, but for the
/// end of its run at it, as of a run at a player (see EndsRun; the user, 11-27, of the pick following the scene host's
/// as the look at a player does). Each game's would pick the creature nearest it there, and choose its charge, jump or
/// slash by how far that one is: a creature a little elsewhere in each game, or one that waits for a step of the scene
/// host's there, would have it pick another and choose another move (the user). The state that picks it goes by the
/// players (see GoesByPlayers), and every step tells the creature that it fights there (see ToldValues.FoughtCreature):
/// the games that follow wait there for the scene host's step and fight that one. What it does by where that creature
/// is already went so, as the actions of the kinds that look at a player look at anything else than the creature itself
/// (see LooksAtPlayers), and every step tells where that creature is beside it, where the looks of the step at it look
/// in every game, as those at a player do (see OwnCreatures.FoughtThere): the second sentinel, which turned to the reed
/// that it fought for its rising slash, sprang 5.8 apart in the two games, as the reed had hopped past it in the one,
/// and 8.0 apart at the end of a crossed slash after (both logs of 01-02, 01:21:44.777 and 01:21:53.622). Whether that
/// creature is still there is each game's own look, which needs no wait in a move: its death goes to every game, as any
/// death does, and the next pick is the scene host's again. One of them picks it by a part that it lets go of and goes
/// after, which stands where that creature is all along (see StandsForFought). Its blows land in each game on that
/// game's creatures. It comes out in every game where it is out in another, and so does a creature of another kind
/// whose entry says so (see ComesOutAsThere).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The kind of action by which two of the creatures that fight the room's creatures pick the one they go for: the
    /// nearest of those in their range.
    /// </summary>
    private const string FightPickActionType = "GetTrackTriggerClosestObject";

    /// <summary>
    /// The tag that the game marks the creatures with that the second sentinel fights beside the players, of which the
    /// cursor that it goes after picks the nearest to itself, wherever in the room (FindClosest).
    /// </summary>
    private const string FoughtTag = "Song Knight Target";

    /// <summary>
    /// The variables in which each state machine of a creature that fights the room's creatures keeps the creature
    /// that it fights, found the first time they are asked for (see <see cref="FoughtBy"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<Fsm, HashSet<string>> Fought = new();

    /// <summary>
    /// The variables in which a state machine keeps the creature that it fights, those in which its picks keep what
    /// they found, like the 'Target' of one ally and the 'Target Enemy' of another, for one of a creature that fights
    /// the room's creatures; none for any other.
    /// </summary>
    private static HashSet<string> FoughtBy(Fsm fsm) {
        if (Fought.TryGetValue(fsm, out var names)) {
            return names;
        }

        names = new HashSet<string>(StringComparer.Ordinal);
        if (fsm.GameObject is { } owner && OwnCreatures.FightsCreatures(owner)) {
            foreach (var state in fsm.States) {
                foreach (var action in state.Actions) {
                    if (IsFightPick(action)) {
                        names.UnionWith(ToldValues.ObjectsStoredBy(action));
                    }
                }
            }
        }

        Fought.Add(fsm, names);
        return names;
    }

    /// <summary>
    /// Whether an action is a pick of the creature to fight (see <see cref="FightPickActionType"/>,
    /// <see cref="FoughtTag"/>).
    /// </summary>
    private static bool IsFightPick(FsmStateAction action) {
        return action.GetType().Name == FightPickActionType ||
               action is HutongGames.PlayMaker.Actions.FindClosest { withTag.Value: FoughtTag };
    }

    /// <summary>
    /// Whether an object is a part of a creature that fights the room's creatures that picks the one to go for by a
    /// state machine of its own and stands where that one is, like the cursor of the second sentinel, which the
    /// sentinel goes after in all that it does: a look at it is a look at the creature fought (see
    /// Entity.Action.FsmReader.LooksOnlyAtItsCreature).
    /// </summary>
    internal static bool StandsForFought(GameObject thing) {
        return OwnCreatures.IsPart(thing) &&
               thing.GetComponents<PlayMakerFSM>().Any(machine => FoughtBy(machine.Fsm).Count > 0);
    }

    /// <summary>
    /// What a state machine of a creature that fights the room's creatures goes after: the creature that it fights
    /// (see <see cref="FoughtBy"/>), or the part that stands where that one is (see <see cref="StandsForFought"/>), or
    /// null while it fights none, as in a spar with a player.
    /// </summary>
    internal static GameObject? FoughtThing(Fsm fsm) {
        var names = FoughtBy(fsm);
        return Array.Find(
            fsm.Variables.GameObjectVariables,
            variable => variable.Value is { } thing && thing != null && !PlayerTargetRegistry.IsHeroLikeObject(thing) &&
                        (names.Contains(variable.Name) || StandsForFought(thing))
        )?.Value;
    }

    /// <summary>
    /// What a state machine of a creature that fights the room's creatures goes after (see <see cref="FoughtThing"/>),
    /// where this game has it, or as the game whose step it takes had it (see OwnCreatures.FoughtThere); null for any
    /// other creature.
    /// </summary>
    private static GameObject? FoughtHere(Fsm fsm) {
        return !OwnCreatures.FightsCreatures(fsm.GameObject) ? null
            : OwnCreatures.TargetThere?.Creature == fsm.GameObject ? OwnCreatures.FoughtThere
            : FoughtThing(fsm);
    }

    /// <summary>
    /// Writes where what a creature that fights the room's creatures goes after is beside it, as the last of the word
    /// of a step of it, or no place while it fights none; nothing for any other creature.
    /// </summary>
    /// <param name="writer">The writer of the word.</param>
    /// <param name="fsm">The state machine that takes the step.</param>
    /// <param name="place">Where the creature is.</param>
    private static void WriteFoughtPlace(BinaryWriter writer, Fsm fsm, Vector3 place) {
        if (OwnCreatures.FightsCreatures(fsm.GameObject)) {
            var fought = FoughtHere(fsm);
            var beside = fought != null ? fought.transform.position - place : Vector3.one * float.NaN;
            writer.Write(beside.x);
            writer.Write(beside.y);
        }
    }

    /// <summary>
    /// Where what a creature that fights the room's creatures went after was beside it in the game that took a step of
    /// it (see <see cref="WriteFoughtPlace"/>), or null for none.
    /// </summary>
    private static Vector3? FoughtBeside(Fsm fsm, CoopSaveUpdate step) {
        if (!OwnCreatures.FightsCreatures(fsm.GameObject)) {
            return null;
        }

        var at = step.Bytes.Length - 2 * sizeof(float);
        var across = BitConverter.ToSingle(step.Bytes, at);
        return float.IsNaN(across)
            ? null
            : new Vector3(across, BitConverter.ToSingle(step.Bytes, at + sizeof(float)), 0f);
    }

    /// <summary>
    /// Whether an action of a state machine that keeps the creature it fights in the given variables (see
    /// <see cref="FoughtBy"/>) picks that creature.
    /// </summary>
    private static bool PicksFought(FsmStateAction action, HashSet<string> fought) {
        return fought.Count > 0 && IsFightPick(action);
    }

    /// <summary>
    /// The words of other games for each creature that is not out here yet, by its name, and for its parts, in the order
    /// they came, taken once it is out and its state machines run (see <see cref="UpdateComingOut"/>): one that came out
    /// here at one of them, one that its wave or the room has let out there and not here yet (see
    /// <see cref="ComesOutAsThere"/>), or a summon that is not made here yet (see <see cref="KeepsSummonWord"/>).
    /// </summary>
    private readonly Dictionary<(string Scene, string Place), List<(ClientPlayerData Player, CoopSaveUpdate Word)>>
        _wordsAsItComesOut = new();

    /// <summary>
    /// The creatures that came out here at a word of another game (see <see cref="ComesOutAsThere"/>), each once in a
    /// stay in the room: one that the room switches off again stays so.
    /// </summary>
    private readonly HashSet<GameObject> _broughtOut = [];

    /// <summary>
    /// The creatures that are gone from the room here without having died here, for the rest of a stay in it: those of
    /// the kinds that come out as in another game that left it by themselves (see <see cref="NoteLeaving"/>), and those
    /// that were taken away as another game told that they are dead or gone there (see <see cref="TellTakenAway"/>). A
    /// word of another game does not bring them out, and a member who comes in is told that they are gone.
    /// </summary>
    private readonly HashSet<GameObject> _gone = [];

    /// <summary>
    /// Notes that a creature that comes out as in another game (see <see cref="ComesOutAsThere"/>) leaves the room, as
    /// it goes into a state that switches it off, like the second sentinel, which leaps away once there is nothing left
    /// to fight. Every game has it leave, and the word of its last step there, which comes about when it leaves here,
    /// would bring it out once more. Not one that is not there at all by the save of this game's player, which switches
    /// itself off as it starts, and which another game may have: the old ally in the third act, whom a member who came
    /// in was told gone, for their whole stay (review of 8941c6d).
    /// </summary>
    private void NoteLeaving(Fsm fsm, FsmState state) {
        var creature = fsm.GameObject;
        if (OwnCreatures.ComesOutAsThere(creature) && Array.Exists(
                state.Actions,
                action => action is HutongGames.PlayMaker.Actions.ActivateGameObject {
                              Enabled: true, activate.Value: false
                          } leaves && fsm.GetOwnerDefaultTarget(leaves.gameObject) == creature
            ) && fsm.ActiveState is { } left && !ChoosesByWhatPlayerHas(left)) {
            _gone.Add(creature);
        }
    }

    /// <summary>
    /// How long, in seconds, the words of a state machine of a creature that is not out here yet are kept past a later
    /// one of it (see <see cref="ComesOutAsThere"/>): one that comes out a moment after the scene host's goes through
    /// all that it did there, and one that comes out long after it goes on from the last.
    /// </summary>
    private const float WordsKeptForComingOut = 2f;

    /// <summary>
    /// Switches on a creature that fights the room's creatures, or another that comes out so (see
    /// EntityRegistryEntry.ComesOutAsThere), which is out in the game whose word came, where it is off while what it
    /// stands in is on, once in a stay in the room, and tells whether it did or waits so. What has it come out reads
    /// each player's own save or waits for each player's own touch: whether the player asked for its aid, where they
    /// have been, whether they walked into the part of the room where it waits, whether they broke the cage that
    /// holds it. One game would have it fight beside the players and another have it nowhere. The word, and those that
    /// come after it, are taken once its state machines run (see <see cref="UpdateComingOut"/>): what the word of a
    /// member who has just come in tells it does there would be lost otherwise, and a creature at the end of its fight
    /// there sends no more of them (review of c3c6288: it stood unseen at its start).
    ///
    /// The words for a creature that is not out here yet wait too, until it is, however it comes out: by its wave, by
    /// something else of the room at a moment of its own in each game, or by itself as a player comes near (see
    /// <see cref="HasNotComeOut"/>). Let go of, they left it without what the scene host's game had picked for it
    /// since, like where it flies in, and it waited for that at the pick in its entrance, until the next: the sentry
    /// that drops in hung unseen until the scene host's had landed (the user, 11-29), and the pilgrim in a sack came
    /// out 0.2 s after the scene host's, whose attack had begun, lay in wait for the first step of it, and went the
    /// other way at the one that it got, 11.6 apart (the partner's log of 11-29, 20:07:32.838). Its wave lets it out as
    /// other things do, and nothing waits for the wave itself: the words for one of a wave waited for its wave here,
    /// and held one that jumps in by itself as a player comes near unseen where the room starts it for the 25 s that it
    /// fought in the scene host's game (both logs of 12-12, from 20:31:35.968; the user, 12-15). And so do the words
    /// for one that the room just let out here, whose state machines start in the next frame and would start over what
    /// the word set them to, like the creatures of a part of the room that comes out at the scene host's word (see
    /// CoopSave.RoomPicks), before the words of what they do there. And so does the word of the step by which the
    /// summoner of the fights with the giant bone flyer sent out one of its creatures there, and those after it, until
    /// this game's summoner sends it out, or for <see cref="SummonWait"/> at most (see CoopSave.OwnSummoners): taken at
    /// once, it sent the creature out of the summoner here, which then picked another of those left under it.
    ///
    /// And one that is off here with the cage that held it comes out of it (see <see cref="GoneInSaveAround"/>).
    /// </summary>
    private bool ComesOutAsThere(ClientPlayerData player, CoopSaveUpdate update, GameObject creature) {
        // A part is of its creature also once the creature is gone (see OwnCreatures.Owning), and the gone creature,
        // which ?? takes as it is, threw here (the user's log of 12-01, 20:36:06)
        var owner = OwnCreatures.Owning(creature);
        var whole = owner != null ? owner : creature;
        var name = whole == creature ? (update.Scene, update.ObjectPath) : OwnCreatures.NameOf(whole);
        if (_wordsAsItComesOut.ContainsKey(name)) {
            KeepUntilOut(name, player, update);
            return true;
        }

        if (!whole.activeInHierarchy && GoneInSaveAround(whole) is { } cage && !_gone.Contains(whole) &&
            !_deathsOwed.ContainsKey(whole) && _broughtOut.Add(whole)) {
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' is out in {player.Username}'s game, in '{update.StateName}', " +
                $"and comes out here too, out of '{cage.name}', which this save has gone"
            );
            whole.transform.SetParent(null, true);
            KeepUntilOut(name, player, update);
            return true;
        }

        if (!_deathsOwed.ContainsKey(whole)) {
            var until = WaitsForOwnSummoner(creature, whole, update) ? "the summoner here sends it out"
                : IsHeldByItsArena(whole) ? "its arena lets it out here"
                : IsStarting(whole) || IsStarting(creature) ? ""
                : HasNotComeOut(whole) && !OwnCreatures.ComesOutAsThere(whole) ? "it comes out here"
                : null;
            if (until != null) {
                KeepUntilOut(name, player, update);

                // One that starts in the next frame is as good as out
                if (until.Length > 0) {
                    Logger.Info(
                        $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' in {player.Username}'s " +
                        $"game, where it is out, and goes on as there once {until}"
                    );
                }

                return true;
            }
        }

        // With the part of the room that it stands in, which a mark of this player's save alone keeps off here, like
        // that of having met it there before
        if (!_gone.Contains(creature) && OwnCreatures.ComesOutAsThere(creature) &&
            creature.transform.parent is { } off && !off.gameObject.activeSelf) {
            BringOutDespiteSave(off.gameObject);
        }

        // Nor one that died there, whose death waits here for it to come out (see UpdateDeathsOwed): the flea goes on
        // through steps of its own after its health runs out, each of which the scene host's game tells, and one of
        // them had a member who came in then bring it out only to have it taken away again (review of 3f3cad7)
        if (creature.activeSelf || !OwnCreatures.ComesOutAsThere(creature) || _deathsOwed.ContainsKey(creature) ||
            creature.transform.parent is { } stand && !stand.gameObject.activeInHierarchy ||
            _gone.Contains(creature) || !_broughtOut.Add(creature)) {
            return false;
        }

        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' is out in {player.Username}'s game, in '{update.StateName}', and " +
            "comes out here too, to go on as there once it runs"
        );
        // Its mark of having come out in this room, kept in each player's own save, switches it off again as it first
        // runs (PersistentBoolItem: disableIfActivated, taken in Awake, then the save's value in Start): a player who
        // had met it here before had it nowhere while it fought beside the others
        foreach (var mark in creature.GetComponents<PersistentBoolItem>()) {
            mark.disableIfActivated = false;
        }

        creature.SetActive(true);
        KeepUntilOut(name, player, update);
        return true;
    }

    /// <summary>
    /// Keeps a word of another game for a creature that is not out here yet, behind those that wait for it. An old one
    /// of the same state machine goes (see <see cref="WordsKeptForComingOut"/>), but not one of what its health lost or
    /// got there, each of which counts.
    /// </summary>
    private void KeepUntilOut((string Scene, string Place) creature, ClientPlayerData player, CoopSaveUpdate update) {
        if (!_wordsAsItComesOut.TryGetValue(creature, out var words)) {
            _wordsAsItComesOut[creature] = words = [];
        }

        words.RemoveAll(
            kept => kept.Word.FsmName == update.FsmName && kept.Word.ObjectPath == update.ObjectPath &&
                    (update.FsmName.Length > 0 || kept.Word.PartCount == update.PartCount) &&
                    kept.Word.PartCount is not (OwnLossPart or OwnSetPart or OwnHealPart) &&
                    Time.unscaledTime - kept.Word.CameAt > WordsKeptForComingOut
        );
        words.Add((player, update));
    }

    /// <summary>
    /// The thing that a creature is off with here as this player's save has it gone (PersistentBoolItem:
    /// disableIfActivated), or null for none: a cage that somebody broke, and that the save has broken since, as the
    /// player left the room, or as a member saved it at a hazard or a rest, with the creature still alive. The game
    /// takes the creature that it held away with it as the room loads. Who came in, or in again, found nothing there of
    /// one that fought the member who had stayed (two test games, 2027-01-01).
    /// </summary>
    private static GameObject? GoneInSaveAround(GameObject creature) {
        return creature.transform.parent is { } parent && parent != null &&
               parent.GetComponentInParent<PersistentBoolItem>(true) is {
                   disableIfActivated: true, HasLoadedValue: true, LoadedValue: true
               } holder && !holder.gameObject.activeSelf
            ? holder.gameObject
            : null;
    }

    /// <summary>
    /// Switches on a part of the room that the tests of this player's save that it has switched off as the room
    /// loaded, which would switch it off again (DeactivateIfPlayerdataTrue, DeactivateIfPlayerdataFalse); not one that
    /// has none of them, which something else keeps off.
    /// </summary>
    private static void BringOutDespiteSave(GameObject part) {
        var tests = part.GetComponents<MonoBehaviour>()
            .Where(each => each is DeactivateIfPlayerdataTrue or DeactivateIfPlayerdataFalse).ToList();
        if (tests.Count == 0) {
            return;
        }

        foreach (var test in tests) {
            test.enabled = false;
        }

        Logger.Info(
            $"[Own creatures] '{ScenePath.Get(part.transform)}', which this player's save keeps off, comes out too"
        );
        part.SetActive(true);
    }

    /// <summary>
    /// Whether the arena of a creature holds it here: it stands in the room with its state machines all off, as the
    /// arena switches them off after loading and on as its wave lets it out (BattleSceneEnemy). A step that one of them
    /// took while off was undone as the wave switched it on, as it starts over then (RestartOnEnable): what a member
    /// who comes into a battle is told each creature does there was taken at once, and lost as its wave came here
    /// (review of 330bca94).
    /// </summary>
    private static bool IsHeldByItsArena(GameObject creature) {
        var machines = creature.GetComponents<PlayMakerFSM>();
        return creature.TryGetComponent<BattleSceneEnemy>(out _) && machines.Length > 0 &&
               Array.TrueForAll(machines, machine => !machine.enabled);
    }

    /// <summary>
    /// Whether a creature is out, with a state machine that has yet to start.
    /// </summary>
    private static bool IsStarting(GameObject creature) {
        return creature.activeInHierarchy &&
               creature.GetComponents<PlayMakerFSM>().Any(machine => machine.enabled && !machine.Fsm.Started);
    }

    /// <summary>
    /// Whether a creature has not come out of where the room, or what made it, keeps it yet.
    /// </summary>
    private static bool HasNotComeOut(GameObject creature) {
        return !creature.activeInHierarchy && !OwnCreatures.HasBeenOut(creature);
    }

    /// <summary>
    /// Lets go of the words that wait for a creature to come out here, as they are of a life of it that ended, or as this
    /// game runs it now; none for a part of one, whose creature goes on.
    /// </summary>
    private void ForgetWordsForComingOut(GameObject creature) {
        if (OwnCreatures.Has(creature)) {
            _wordsAsItComesOut.Remove(OwnCreatures.NameOf(creature));
        }
    }

    /// <summary>
    /// Whether a creature is not out here yet, with its state machines running, for whatever keeps it.
    /// </summary>
    private static bool IsNotOutYet(GameObject creature) {
        return HasNotComeOut(creature) || IsStarting(creature) || IsHeldByItsArena(creature);
    }

    /// <summary>
    /// Lets go of the words for the creatures that are not out here yet, as this game runs the room now, in which they
    /// come out by themselves: the last words of a game that had left long before were played over them (review of
    /// 3ca6e9e).
    /// </summary>
    public void OnBecomeSceneHost() {
        _wordsAsItComesOut.Clear();
    }

    /// <summary>
    /// Takes the words that came for a creature that was not out here yet (see <see cref="_wordsAsItComesOut"/>), once
    /// it is out and its state machines run, and those of the parts that they are of, or lets go of them if the room
    /// switched it off again.
    /// </summary>
    private void UpdateComingOut() {
        if (_wordsAsItComesOut.Count == 0) {
            return;
        }

        foreach (var (name, words) in _wordsAsItComesOut.ToList()) {
            var creature = OwnCreatures.Find(name.Scene, name.Place);
            if (creature == null
                    ? OwnCreatures.IsSummonPlace(name.Place)
                    : IsNotOutYet(creature) || words.Exists(
                          kept => OwnCreatures.Find(name.Scene, kept.Word.ObjectPath) is { } part && IsStarting(part)
                      ) || WaitsUnderOwnSummoner(creature) &&
                      Time.unscaledTime - words[0].Word.CameAt < SummonWait) {
                continue;
            }

            _wordsAsItComesOut.Remove(name);
            if (creature == null || !creature.activeInHierarchy) {
                Logger.Info(
                    $"[Own creatures] '{name.Place}' is gone again, and {words.Count} word(s) that waited for it go"
                );
                continue;
            }

            Logger.Info($"[Own creatures] '{name.Place}' runs here now, and takes {words.Count} word(s) that waited");
            foreach (var (player, word) in words) {
                OnOwnCreature(player, word);
            }
        }
    }
}
