using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class CreatureStepHistory<TPlayer> where TPlayer : notnull {
    private readonly Dictionary<(TPlayer, string, string, string), (string State, float At, int? Number)> _latest = new();

    public bool TryRecord(
        TPlayer player, string scene, string place, string fsm, int? number, string state, float at,
        out (string State, float At)? previous
    ) {
        var key = (player, scene, place, fsm);
        previous = null;
        if (_latest.TryGetValue(key, out var last)) {
            if (number is { } next && last.Number is { } seen && unchecked(next - seen) <= 0) {
                return false;
            }

            previous = (last.State, last.At);
        }

        _latest[key] = (state, at, number ?? last.Number);
        return true;
    }

    public void Clear() => _latest.Clear();
}
