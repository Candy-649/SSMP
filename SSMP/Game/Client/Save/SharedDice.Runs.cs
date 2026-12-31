using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using UnityEngine;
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
    /// Whether an action of the state that a state machine is in, by its number, has rolled in it already, and so is in
    /// the middle of a run (see <see cref="RunOf"/>).
    /// </summary>
    private static bool IsInRun(PlayMakerFSM fsm, int roller) {
        return fsm.Fsm.ActiveState is { } state && Array.Exists(
            state.Actions,
            action => Runs.TryGetValue(action, out var run) && run.Visit.Equals(state.RealStartTime) &&
                      Identify(action, fsm) == roller
        );
    }

    /// <summary>
    /// How much less time went by in this game than outside of it since it started, in seconds, and the frame that told
    /// it: a frame that takes over a third of a second counts as a third, and a hurt or a heavy blow has the time of the
    /// game stand still for a moment.
    /// </summary>
    private static (double Seconds, int Frame) _timeLost;

    /// <summary>
    /// Notes how much time this game has lost, each frame (see <see cref="_timeLost"/>).
    /// </summary>
    public static void NoteTimeLost() {
        _timeLost = (Time.unscaledTimeAsDouble - Time.timeAsDouble, Time.frameCount);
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

        /// <summary>
        /// How much time this game had lost as the run was last where time outside has it, in seconds, which it falls
        /// behind by as more is lost (see <see cref="IsToMakeUp"/>). Null until that is told, which it is only after
        /// the first steps of the frame that the run begins in: a room that was just loaded comes with a long one.
        /// </summary>
        private double? _levelAt;

        /// <summary>
        /// The frame in which the run began here, and how long ago what it goes on from was then, in seconds.
        /// </summary>
        private (int Frame, float Ago) _began = (Time.frameCount, 0f);

        /// <summary>
        /// Whether the run took one more step at the last step of the game's physics.
        /// </summary>
        private bool _madeUp;

        /// <summary>
        /// Whether something flies about by the run already (see <see cref="StartsToHover"/>).
        /// </summary>
        private bool _hovers;

        public Run(int seed, ThrownThings.Series? names, float visit) {
            Names = names;
            Visit = visit;
            Rolling(seed, () => _dice = Random.state);
        }

        /// <summary>
        /// The dice of the run, as numbers.
        /// </summary>
        public int[] Dice => ToNumbers(_dice);

        /// <summary>
        /// Goes on with the dice of the same run in another game, from as long ago.
        /// </summary>
        public void GoOnFrom(Random.State dice, float ago) {
            _dice = dice;
            _levelAt = null;
            _began = (Time.frameCount, ago);
        }

        /// <summary>
        /// How long the run is behind where time outside has it, in seconds.
        /// </summary>
        public float Behind => _levelAt is { } level ? (float) (_timeLost.Seconds - level) : _began.Ago;

        /// <summary>
        /// Whether something takes its first turn now of flying about a place of its own by the run (see
        /// <see cref="OnHover"/>).
        /// </summary>
        public bool StartsToHover() {
            var starts = !_hovers;
            _hovers = true;
            return starts;
        }

        /// <summary>
        /// Whether what goes by the run at each step of the game's physics is to go one more step now, as it is behind
        /// by one at least: at every other step, half as fast again (see CoopSave.OwnRounds).
        /// </summary>
        public bool IsToMakeUp() {
            if (_timeLost.Frame >= _began.Frame) {
                _levelAt ??= _timeLost.Seconds - _began.Ago;
            }

            _madeUp = !_madeUp && Behind >= Time.fixedDeltaTime;
            if (_madeUp) {
                _levelAt += Time.fixedDeltaTime;
            }

            return _madeUp;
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
