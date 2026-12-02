using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class CreatureStepHistory<TPlayer> where TPlayer : notnull {
    private sealed class Sender {
        public readonly Dictionary<(string, string, string), (string State, float At, int? Number)> Steps = new();
        public int? Latest;
        public int? BeforeReplay;
        public int? LatestPick;
        public ulong SeenPicks;
    }

    private readonly Dictionary<TPlayer, Sender> _senders = new();

    public bool TryRecord(
        TPlayer player, string scene, string place, string fsm, int? number, string state, float at,
        out (string State, float At)? previous
    ) {
        var sender = GetSender(player);
        var key = (scene, place, fsm);
        previous = null;
        if (number is { } step && !IsNewer(step, sender.BeforeReplay)) {
            return false;
        }

        if (sender.Steps.TryGetValue(key, out var last)) {
            if (number is { } next && !IsNewer(next, last.Number)) {
                return false;
            }

            previous = (last.State, last.At);
        }

        sender.Steps[key] = (state, at, number ?? last.Number);
        if (number is { } accepted && IsNewer(accepted, sender.Latest)) {
            sender.Latest = accepted;
        }

        return true;
    }

    public bool TryRecordPick(TPlayer player, int? number) {
        if (number is not { } pick) {
            return true;
        }

        var sender = GetSender(player);
        const int width = sizeof(ulong) * 8;
        if (sender.LatestPick is { } last) {
            var distance = unchecked(pick - last);
            if (distance <= 0) {
                if (distance <= -width) {
                    return false;
                }

                var bit = 1UL << -distance;
                if ((sender.SeenPicks & bit) != 0) {
                    return false;
                }

                sender.SeenPicks |= bit;
                return true;
            }

            sender.SeenPicks = distance < width ? sender.SeenPicks << distance : 0;
        }

        sender.LatestPick = pick;
        sender.SeenPicks |= 1;
        return true;
    }

    public void BeginReplay() {
        foreach (var sender in _senders.Values) {
            sender.BeforeReplay = sender.Latest;
            sender.Steps.Clear();
            sender.SeenPicks = sender.LatestPick.HasValue ? ulong.MaxValue : 0;
        }
    }

    public void Forget(TPlayer player) => _senders.Remove(player);
    public void Clear() => _senders.Clear();

    private Sender GetSender(TPlayer player) {
        if (!_senders.TryGetValue(player, out var sender)) {
            sender = new Sender();
            _senders.Add(player, sender);
        }

        return sender;
    }

    private static bool IsNewer(int number, int? previous) =>
        previous is not { } seen || unchecked(number - seen) > 0;
}
