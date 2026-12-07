using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class CreatureSearchRound<TState>(TState first, int frame, uint order) where TState : class {
    private readonly HashSet<TState> _visited = new();

    public bool Ended { get; set; }
    public int Rounds { get; private set; } = 2;
    public HashSet<string> Worked { get; } = new();

    public bool CanContinue(int currentFrame, uint currentOrder) =>
        !Ended && frame == currentFrame && order == currentOrder;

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
