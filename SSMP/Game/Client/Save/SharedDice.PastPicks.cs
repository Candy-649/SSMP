using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the picks at random of a creature that every game runs by itself keep of their past picks, which goes with each
/// step of the creature as its rolls do (see CoopSave.OwnCreatures). SendRandomEventV4 weighs its pick by how many
/// times in a row each way came and how many times it did not, which it keeps for itself in each game: from the same
/// roll, a game whose counts came apart from the scene host's picked otherwise, until both happened to take, at the
/// same pick, a way that starts the counts over. The map seller's pick whether to charge came out otherwise in the
/// user's game than in the scene host's 13 times in the spars of 11-21, each time to be set into the scene host's move
/// (21:30:02.828, 8.3 away): the user's game had gone past the pick straight 61 times there, set to a later step of
/// the scene host's that came as it was a moment behind (0.5.17, before the kept steps of a0d1558). A member who comes
/// into the room, or back into it, starts with none, while the scene host's counted on.
///
/// A creature that is put to a step of another game goes on from what the picks of that game kept, and picks by itself
/// as before, from the same roll. A wait for the scene host's pick, tried first, held the knight in its pick of a move
/// for a round trip after a blow here, which takes it there from where it stands (the user, 11-22).
/// </summary>
internal static partial class SharedDice {
    /// <summary>
    /// The picks of each state machine that started whose steps were written or put here that go by their past picks,
    /// in the order of its states and of their actions, the same in every game: those at random, and those that take
    /// the next of a row each time, like the next point of the round of a flyer, which count that inside themselves.
    /// </summary>
    private static readonly Dictionary<
        HutongGames.PlayMaker.Fsm, (SendRandomEventV4[] AtRandom, ArrayGetNext[] InTurn)
    > PastPickers = new();

    /// <summary>
    /// Writes what the picks of a state machine kept of their past picks (see <see cref="PutPastPicks"/>): for each at
    /// random, whether it picked yet, and if so how many times in a row each of its ways came, then how many times each
    /// did not; then which of its row each other takes next.
    /// </summary>
    public static void WritePastPicks(BinaryWriter writer, HutongGames.PlayMaker.Fsm fsm) {
        var (picks, inTurn) = PastPickersOf(fsm);
        WriteCount(writer, picks.Length);
        foreach (var pick in picks) {
            writer.Write(pick.setupArrays);
            if (pick.setupArrays) {
                WriteCounts(writer, pick.trackingInts);
                WriteCounts(writer, pick.trackingIntsMissed);
            }
        }

        WriteCounts(writer, inTurn.Select(pick => pick.nextItemIndex).ToArray());
    }

    /// <summary>
    /// Has the picks of a state machine go on from what the same picks of another game kept of their past picks, as
    /// that game wrote them with a step that this one is put to or got to by itself (see <see cref="WritePastPicks"/>).
    /// </summary>
    /// <param name="reader">What the picks are read from.</param>
    /// <param name="fsm">The state machine.</param>
    /// <param name="but">The state whose own picks go on from those here, or null for none.</param>
    /// <param name="whose">Which past picks they are, for the log.</param>
    public static void PutPastPicks(
        BinaryReader reader,
        HutongGames.PlayMaker.Fsm fsm,
        HutongGames.PlayMaker.FsmState? but = null,
        string whose = "there in the game whose step it takes"
    ) {
        var (picks, inTurn) = PastPickersOf(fsm);
        var count = ReadCount(reader);
        for (var i = 0; i < count; i++) {
            var setUp = reader.ReadBoolean();
            int[] inARow = setUp ? ReadCounts(reader) : [];
            int[] missed = setUp ? ReadCounts(reader) : [];

            // One that has not started here has none to go on from yet (see PastPickersOf)
            if (i >= picks.Length || picks[i].State == but) {
                continue;
            }

            var pick = picks[i];
            if (pick.setupArrays == setUp && (!setUp || pick.trackingInts.SequenceEqual(inARow) &&
                                              pick.trackingIntsMissed.SequenceEqual(missed))) {
                continue;
            }

            Log(
                pick, PastOf(setUp, inARow, missed),
                PastOf(pick.setupArrays, pick.trackingInts, pick.trackingIntsMissed)
            );
            pick.setupArrays = setUp;
            if (setUp) {
                pick.trackingInts = inARow;
                pick.trackingIntsMissed = missed;
            }
        }

        var next = ReadCounts(reader);
        for (var i = 0; i < next.Length && i < inTurn.Length; i++) {
            var pick = inTurn[i];
            if (pick.State != but && pick.nextItemIndex != next[i]) {
                Log(pick, $"number {next[i]} of its row next", $"number {pick.nextItemIndex}");
                pick.nextItemIndex = next[i];
            }
        }

        return;

        void Log(FsmStateAction pick, string there, string here) {
            // A machine of the room that dances to a beat is no creature, and has no place of one (see
            // CoopSave.BeatMachines): asked for one, the log threw, and the step was lost (12-01, the dancers)
            var place = Entity.OwnCreatures.RollsUnderPlace(fsm.GameObject)
                ? Entity.OwnCreatures.PlaceOf(fsm.GameObject)
                : ScenePath.Get(fsm.GameObject.transform);
            Logger.Info(
                $"[Own creatures] '{place}' picks at '{pick.State.Name}' of '{fsm.Name}' from the past picks " +
                $"{whose}, {there}, rather than its own, {here}"
            );
        }
    }

    /// <summary>
    /// The picks of a state machine that go by their past picks (see <see cref="PastPickers"/>), none for one that has
    /// not started: it picked nothing yet, and one made from a template holds a stand-in of its own until then, whose
    /// states have no actions to ask for (see AddRollers).
    /// </summary>
    private static (SendRandomEventV4[] AtRandom, ArrayGetNext[] InTurn) PastPickersOf(
        HutongGames.PlayMaker.Fsm fsm
    ) {
        if (!fsm.Started) {
            return ([], []);
        }

        if (!PastPickers.TryGetValue(fsm, out var picks)) {
            var actions = fsm.States.SelectMany(state => state.Actions).ToList();
            picks = (actions.OfType<SendRandomEventV4>().ToArray(), actions.OfType<ArrayGetNext>().ToArray());
            PastPickers[fsm] = picks;
        }

        return picks;
    }

    /// <summary>
    /// What a pick at random kept of its past picks, for the log.
    /// </summary>
    private static string PastOf(bool setUp, int[] inARow, int[] missed) {
        return setUp ? $"in a row {string.Join(", ", inARow)}, not {string.Join(", ", missed)}" : "none yet";
    }

    /// <summary>
    /// Writes a row of counts, with how many there are (see <see cref="WriteCount"/>).
    /// </summary>
    private static void WriteCounts(BinaryWriter writer, int[] counts) {
        WriteCount(writer, counts.Length);
        foreach (var count in counts) {
            WriteCount(writer, count);
        }
    }

    /// <summary>
    /// Reads a row of counts (see <see cref="WriteCounts"/>).
    /// </summary>
    private static int[] ReadCounts(BinaryReader reader) {
        var counts = new int[ReadCount(reader)];
        for (var i = 0; i < counts.Length; i++) {
            counts[i] = ReadCount(reader);
        }

        return counts;
    }

    /// <summary>
    /// Writes a count, none or more, in as few bytes as it takes: seven bits in each, all but the last with the eighth
    /// bit set. A count of past picks is below 128, and takes one.
    /// </summary>
    private static void WriteCount(BinaryWriter writer, int count) {
        var rest = (uint) count;
        while (rest >= 0x80) {
            writer.Write((byte) (rest | 0x80));
            rest >>= 7;
        }

        writer.Write((byte) rest);
    }

    /// <summary>
    /// Reads a count (see <see cref="WriteCount"/>).
    /// </summary>
    private static int ReadCount(BinaryReader reader) {
        var count = 0;
        for (var shift = 0;; shift += 7) {
            var part = reader.ReadByte();
            count |= (part & 0x7F) << shift;
            if (part < 0x80) {
                return count;
            }
        }
    }
}
