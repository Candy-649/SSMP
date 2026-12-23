using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the picks at random of a part of the room that a creature tells to go keep of their past picks (see
/// SharedDice.PastPicks), by the tells that the part had. A tell gives the part a name to roll under that is the same
/// in every game (see ToldParts), but what its picks weigh by, how many times in a row each way came and how many times
/// it did not, each game counted by itself for good. A boss that went one throw further by itself in one game, as
/// nothing came of the other for a third of a second, had its pins thrown once more there, and from then on they came
/// in another pattern than in the other game at most throws until the fight was over: from the claws at the side for
/// the one player, as they rained down on the other (two test games, 12-23). So would they for a player who came in
/// later.
///
/// The game that runs the creature tells the others what the picks kept after each pick (see
/// <see cref="PickedByTell"/>). From a tell on, a part picks from what it kept after the tell before it: as that game
/// had it where it said so, and as this one had it otherwise. A tell that a part has again under the same name, as what
/// tells it was put back to how many things it had told there, starts where it started the first time.
/// </summary>
internal static partial class SharedDice {
    /// <summary>
    /// How many tells of a part are kept with what its picks had kept after each, here and as told: a game is a tell or
    /// two ahead of another at most.
    /// </summary>
    private const int TellsKept = 4;

    /// <summary>
    /// What the picks of each part that picked by a tell kept after its tells.
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, TellPicks> PicksByTell = new();

    /// <summary>
    /// Tells the members in the room what the picks of a part kept after a pick here, under the name of its tell, if
    /// this game runs what told it, and gives whether it does (set by CoopSave).
    /// </summary>
    public static Func<PlayMakerFSM, string, byte[], bool>? PickedByTell { get; set; }

    /// <summary>
    /// Has an object of the room that something told to go roll under the name of the tell from its first roll on, also
    /// where it had a tell of that name already: what told it was put back since to how many things it had told in the
    /// game that runs it (see <see cref="SetTells"/>), so that the tell before was none there.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="name">The name.</param>
    /// <param name="teller">What the tells that came to the object started from, like a creature.</param>
    public static void RollByTell(GameObject gameObject, string name, GameObject teller) {
        NamedRollers.Remove(gameObject);
        RollByName(gameObject, name);
        NamedRollers[gameObject].Teller = teller;
    }

    /// <summary>
    /// What the tells that came to an object of the room started from (see <see cref="RollByTell"/>), or null for one
    /// that rolls under no name of a tell.
    /// </summary>
    public static GameObject? TellerOf(GameObject gameObject) {
        return NamedRollers.TryGetValue(gameObject, out var named) ? named.Teller : null;
    }

    /// <summary>
    /// An action of a thing of the room as the pick at random by its past picks of a part that was told to go, or null
    /// for any other, and for one that picks nothing now.
    /// </summary>
    private static SendRandomEventV4? PickByTell(NamedRoller named, FsmStateAction action) {
        return named.Teller != null && action is SendRandomEventV4 pick &&
               (pick.activeBool.IsNone || pick.activeBool.Value)
            ? pick
            : null;
    }

    /// <summary>
    /// Has the picks of a part go on from what they kept after the tell before the one that it has now, before its
    /// first pick by it.
    /// </summary>
    /// <param name="machine">The state machine of the part.</param>
    /// <param name="named">What the part rolls under.</param>
    private static void GoOnFromTellBefore(PlayMakerFSM machine, NamedRoller named) {
        var picks = PicksByTellOf(machine);
        if (picks.Tell == named) {
            return;
        }

        picks.Tell = named;
        var name = named.Name;
        var again = picks.Here.FindIndex(tell => tell.Name == name);
        if (again >= 0) {
            picks.Here.RemoveRange(again, picks.Here.Count - again);
        }

        // As told, unless the part had later tells here than the last that was told
        var before = picks.There.FindIndex(tell => tell.Name == name) is >= 0 and var at ? at : picks.There.Count;
        if (before > 0) {
            var there = picks.There[before - 1];
            var here = picks.Here.FindIndex(tell => tell.Name == there.Name);
            if (here < 0) {
                picks.Here.Add(there);
            } else if (here == picks.Here.Count - 1) {
                picks.Here[here] = there;
            }
        }

        using var reader = new BinaryReader(new MemoryStream(picks.Here[^1].Past));
        PutPastPicks(reader, machine.Fsm, null, "after the tell before in the game that runs what tells it");
        picks.Here.Add((name, []));
        picks.Here.RemoveRange(0, Mathf.Max(0, picks.Here.Count - TellsKept));
    }

    /// <summary>
    /// Keeps what the picks of a part are after a pick by the tell that it has, and tells the others.
    /// </summary>
    /// <param name="machine">The state machine of the part.</param>
    /// <param name="pick">The pick.</param>
    /// <param name="name">The name of the tell.</param>
    private static void KeepPickByTell(PlayMakerFSM machine, SendRandomEventV4 pick, string name) {
        var picks = PicksByTell[machine];
        var past = PastPicksOf(machine.Fsm);
        picks.Here[^1] = (name, past);
        var told = PickedByTell?.Invoke(machine, name, past) == true;
        if (told) {
            picks.There.Clear();
        }

        // Where none of its ways may come once more, the game takes the first of them. One of them may be to stay
        var way = Array.FindIndex(pick.trackingInts, inARow => inARow > 0);
        Logger.Info(
            $"[Told parts] '{ScenePath.Get(machine.transform)}' picks '{pick.events[Mathf.Max(way, 0)]?.Name}' at " +
            $"'{pick.State.Name}' of '{machine.FsmName}' under '{name}'" +
            (told ? ", as the members in the room are told" : "")
        );
    }

    /// <summary>
    /// Takes what the picks of a part of the room kept after a pick in the game that runs what told it, for its next
    /// tell here (see <see cref="GoOnFromTellBefore"/>).
    /// </summary>
    /// <param name="machine">The state machine of the part.</param>
    /// <param name="name">The name of the tell that it picked by there.</param>
    /// <param name="past">What its picks kept there.</param>
    public static void TakePicksByTell(PlayMakerFSM machine, string name, byte[] past) {
        var picks = PicksByTellOf(machine);
        var at = picks.There.FindIndex(tell => tell.Name == name);
        if (at >= 0) {
            picks.There.RemoveRange(at, picks.There.Count - at);
        }

        picks.There.Add((name, past));
        picks.There.RemoveRange(0, Mathf.Max(0, picks.There.Count - TellsKept));
    }

    /// <summary>
    /// What the picks of each part of the room that picked by a tell kept after its last one, here or as told, with the
    /// name of the tell, for a player who comes in.
    /// </summary>
    public static IEnumerable<(PlayMakerFSM Machine, string Name, byte[] Past)> LastPicksByTell() {
        foreach (var (machine, picks) in PicksByTell) {
            if (machine != null) {
                var (name, past) = (picks.Tell != null ? picks.Here : picks.There)[^1];
                yield return (machine, name, past);
            }
        }
    }

    /// <summary>
    /// Forgets the picks of the parts of a room that was left.
    /// </summary>
    /// <param name="left">Whether an object is of a room that was left, or gone.</param>
    private static void ForgetPicksByTell(Func<GameObject?, bool> left) {
        foreach (var machine in PicksByTell.Keys.ToList()) {
            if (machine == null || left(machine.gameObject)) {
                PicksByTell.Remove(machine!);
            }
        }
    }

    /// <summary>
    /// The tells of a part with what its picks kept after each. Before the first, they are as the part has them as it
    /// is asked for first.
    /// </summary>
    private static TellPicks PicksByTellOf(PlayMakerFSM machine) {
        if (!PicksByTell.TryGetValue(machine, out var picks)) {
            PicksByTell[machine] = picks = new TellPicks();
            picks.Here.Add(("", PastPicksOf(machine.Fsm)));
        }

        return picks;
    }

    /// <summary>
    /// What the picks of a state machine kept of their past picks (see <see cref="WritePastPicks"/>).
    /// </summary>
    private static byte[] PastPicksOf(HutongGames.PlayMaker.Fsm fsm) {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            WritePastPicks(writer, fsm);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The last tells of a part that picks at random by its past picks.
    /// </summary>
    private sealed class TellPicks {
        /// <summary>
        /// What the part rolls under by the tell that it picked by last here, a new one for each tell, or null.
        /// </summary>
        public NamedRoller? Tell { get; set; }

        /// <summary>
        /// The names of the tells by which it picked here, in their order, with what its picks kept after each.
        /// </summary>
        public List<(string Name, byte[] Past)> Here { get; } = [];

        /// <summary>
        /// The same of the game that runs what tells it, as that game told it.
        /// </summary>
        public List<(string Name, byte[] Past)> There { get; } = [];
    }
}
