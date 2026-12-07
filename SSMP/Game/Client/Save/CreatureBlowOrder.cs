using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal readonly record struct CreatureBlow(ushort Striker, ulong Number);

internal sealed class AppliedCreatureBlows<TMachine> where TMachine : notnull {
    private readonly Dictionary<(TMachine Machine, ushort Striker), ulong> _latest = new();

    public void Record(TMachine machine, CreatureBlow blow) {
        var key = (machine, blow.Striker);
        if (!_latest.TryGetValue(key, out var previous) || blow.Number > previous) {
            _latest[key] = blow.Number;
        }
    }

    public bool HasAppliedThrough(TMachine machine, CreatureBlow blow) =>
        _latest.TryGetValue((machine, blow.Striker), out var latest) && blow.Number <= latest;

    public void Clear() => _latest.Clear();
}

internal sealed class CreatureBlowQueue<TStep>(
    TStep firstStep, CreatureBlow firstBlow, float firstArrival, Func<TStep, CreatureBlow?> otherBlowOf
) {
    private readonly List<(TStep Step, CreatureBlow? Blow, float ArrivedAt)> _steps =
        [(firstStep, firstBlow, firstArrival)];
    private readonly HashSet<CreatureBlow> _replayed = new();

    public int Count => _steps.Count;
    public bool IsDraining { get; set; }
    public bool HeadReplayed { get; private set; }
    public CreatureBlow? WaitingFor { get; private set; } = firstBlow;

    public void Add(TStep step, float arrivedAt) => _steps.Add((step, otherBlowOf(step), arrivedAt));

    public bool OnReplay(CreatureBlow blow) {
        if (blow.Number != 0 && IsPending(blow)) {
            _replayed.Add(blow);
        }

        if (WaitingFor != blow) {
            return false;
        }

        HeadReplayed = true;
        return true;
    }

    public bool HasTimedOut(float now, float wait) => _steps.Count > 0 && now - _steps[0].ArrivedAt >= wait;

    public List<TStep> TakeReadySteps() {
        var ready = new List<TStep>();
        var blow = WaitingFor;
        WaitingFor = null;
        HeadReplayed = false;

        foreach (var entry in _steps) {
            if (ready.Count > 0 && entry.Blow is { } nextBlow && nextBlow != blow) {
                if (!_replayed.Contains(nextBlow)) {
                    WaitingFor = nextBlow;
                    break;
                }

                blow = nextBlow;
            }

            ready.Add(entry.Step);
        }

        _steps.RemoveRange(0, ready.Count);
        _replayed.RemoveWhere(replayed => !IsPending(replayed));
        return ready;
    }

    private bool IsPending(CreatureBlow blow) =>
        WaitingFor == blow || _steps.Exists(entry => entry.Blow == blow);
}

internal enum KeptCreatureStep {
    Wait,
    TakeFirst,
    CatchUp
}

internal static class CreatureStepOrder {
    public static bool HasDifferentBranch(string? hostFrom, string hostTo, string? localFrom, string localTo) {
        return !string.IsNullOrEmpty(hostFrom) && hostFrom == localFrom && hostTo != localTo;
    }

    public static void PruneLocalSteps<TStep>(List<TStep> steps, float now, Func<TStep, float> timeOf) {
        const float historySeconds = 1f;
        var expired = 0;
        while (expired < steps.Count - 1 && now - timeOf(steps[expired]) > historySeconds) {
            expired++;
        }

        if (expired > 0) {
            steps.RemoveRange(0, expired);
        }
    }

    public static KeptCreatureStep DecideKeptStep(
        bool held, bool interrupted, bool cannotReach, float elapsed, float wait
    ) {
        if (held || interrupted || cannotReach) {
            return KeptCreatureStep.TakeFirst;
        }

        return elapsed < wait ? KeptCreatureStep.Wait : KeptCreatureStep.CatchUp;
    }

    public static int FindLocalStep<TStep>(
        IReadOnlyList<TStep> steps, string state, Func<TStep, string> stateOf,
        Predicate<TStep> sameRolls, Predicate<TStep> ownWay
    ) {
        var firstOwnWay = -1;
        for (var i = 0; i < steps.Count; i++) {
            var step = steps[i];
            if (stateOf(step) != state) {
                continue;
            }

            if (sameRolls(step)) {
                return i;
            }

            if (firstOwnWay < 0 && ownWay(step)) {
                firstOwnWay = i;
            }
        }

        return firstOwnWay;
    }
}
