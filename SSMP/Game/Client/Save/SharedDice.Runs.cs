using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The dice of the actions that roll on and on while their state lasts, rather than as it starts: what throws things on
/// a clock (see <see cref="TimedThrows"/>) and what buzzes about in the air (see <see cref="OnBuzz"/>). Each visit of
/// the state has a run of dice of its own, from a seed that every game makes alike, with no word between them.
/// </summary>
internal static partial class SharedDice {
    /// <summary>
    /// The latest run of each of those actions, by action.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, Run> Runs = new();

    /// <summary>
    /// The run of an action for the visit of its state that it is in now, begun as it first rolls in it. Its seed is of
    /// a thing that a creature threw, from its name (see <see cref="ThrownThings"/>), of a machine of the room that
    /// rolls under a name, from the name (see <see cref="NextSeedByName"/>), or of a creature that every game runs by
    /// itself, or of a part of it, from its roll counts (see <see cref="NextOwnRunSeed"/>), which names what the
    /// action throws after the run too. Null for an action of anything else, which rolls each game's own dice.
    /// </summary>
    public static Run? RunOf(FsmStateAction action) {
        var visit = action.State.RealStartTime;
        if (Runs.TryGetValue(action, out var run) && run.Visit.Equals(visit)) {
            return run;
        }

        if (action.Fsm?.FsmComponent is not { } fsm || fsm == null) {
            return null;
        }

        if ((ThrownThings.Count > 0 && ThrownThings.TryGetMark(fsm.gameObject, out var mark)
                ? mark.NextRoll(IdentifyThrown(action, fsm, mark))
                : NextSeedByName(action)) is { } seed) {
            run = new Run(seed, null, visit);
        } else if (NextOwnRunSeed(action) is { } ownSeed) {
            var creature = Entity.OwnCreatures.Owning(fsm.gameObject);
            run = new Run(
                ownSeed,
                new ThrownThings.Series(
                    "o." + ownSeed.ToString("x8", CultureInfo.InvariantCulture),
                    creature != null ? GamePatcher.TargetOf(creature) : null
                ),
                visit
            );
        } else {
            return null;
        }

        Runs.Remove(action);
        Runs.Add(action, run);
        return run;
    }

    /// <summary>
    /// A run of an action that rolls on while its state lasts, from the beginning of a visit of the state to its end.
    /// </summary>
    internal sealed class Run {
        /// <summary>
        /// The names of what the action throws in it, or null where it throws nothing that is named after it.
        /// </summary>
        public readonly ThrownThings.Series? Names;

        /// <summary>
        /// When the visit of the state began.
        /// </summary>
        public readonly float Visit;

        /// <summary>
        /// The dice of the run, as they are after its rolls so far.
        /// </summary>
        private Random.State _dice;

        /// <summary>
        /// Whether something rolls with the dice of the run now.
        /// </summary>
        private bool _rolls;

        public Run(int seed, ThrownThings.Series? names, float visit) {
            Names = names;
            Visit = visit;
            Rolling(seed, () => _dice = Random.state);
        }

        /// <summary>
        /// Has everything roll with the dice of the run until what this gives is disposed of, which hands the game back
        /// its own. What is done so within it, as the wisp's buzz within its start, goes on with the same dice.
        /// </summary>
        public Rolls Roll() => new(this);

        /// <summary>
        /// The time for which everything rolls with the dice of a run (see <see cref="Roll"/>): a value, as what buzzes
        /// rolls at each step of the game's physics.
        /// </summary>
        public readonly struct Rolls : IDisposable {
            /// <summary>
            /// The run, or null within a time of it that began before.
            /// </summary>
            private readonly Run? _run;

            /// <summary>
            /// The dice of the game, as they were before.
            /// </summary>
            private readonly Random.State _own;

            public Rolls(Run run) {
                if (run._rolls) {
                    return;
                }

                (_run, _own) = (run, Random.state);
                Random.state = run._dice;
                run._rolls = true;
            }

            /// <inheritdoc/>
            public void Dispose() {
                if (_run == null) {
                    return;
                }

                _run._rolls = false;
                _run._dice = Random.state;
                Random.state = _own;
            }
        }
    }
}
