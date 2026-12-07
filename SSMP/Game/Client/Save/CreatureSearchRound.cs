using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class CreatureSearchRound<TState>(TState first, int frame, uint order) where TState : class {
    private readonly HashSet<TState> _visited = new();
    private readonly HashSet<(TState From, TState To)> _loop = new();

    public bool Ended { get; set; }
    public int Rounds { get; private set; } = 2;
    public HashSet<string> Worked { get; } = new();

    public bool CanContinue(int currentFrame, uint currentOrder, TState? from, TState to) =>
        !Ended && frame == currentFrame && order == currentOrder && from != null && _loop.Contains((from, to));

    public void RecordLoopStep(TState? from, TState to) {
        if (from != null) {
            _loop.Add((from, to));
        }
    }

    public void Visit(TState? from, TState to, Func<TState, IEnumerable<string>> readVariables) {
        Collect(from, readVariables);
        if (EqualityComparer<TState>.Default.Equals(first, to)) {
            Rounds++;
        }
    }

    public void Collect(TState? state, Func<TState, IEnumerable<string>> readVariables) {
        if (state != null && _visited.Add(state)) {
            Worked.UnionWith(readVariables(state));
        }
    }
}

internal static class CreatureSearchAction {
    public static bool CanWait(string type, bool repeats = false, bool variableDelay = false, float delay = 0f) {
        return type switch {
            "Wait" or "WaitRandom" or "RandomWait" or "NextFrameEvent" or "WaitForHeroInPosition" or
                "SetBoolValueAtTime" or "CheckCollisionSideEnter" => true,
            "SendEvent" => repeats || variableDelay || delay > 0f,
            _ => false
        };
    }
}
