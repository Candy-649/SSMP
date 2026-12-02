using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class BossPhaseHealth<THealth> where THealth : notnull {
    private readonly Dictionary<THealth, int> _confirmed = new();
    private readonly Dictionary<THealth, (CreatureBlow Blow, int Health)> _waiting = new();
    private readonly Dictionary<(THealth Health, ushort Striker), ulong> _replayed = new();

    public bool ReportEmpty(THealth health, int current, CreatureBlow? cause) {
        if (cause is { } blow &&
            (!_replayed.TryGetValue((health, blow.Striker), out var taken) || taken < blow.Number)) {
            _waiting[health] = (blow, current);
            return false;
        }

        _waiting.Remove(health);
        _confirmed[health] = current;
        return true;
    }

    public CreatureBlow? ReportReplay(THealth health, int current, CreatureBlow blow) {
        _replayed[(health, blow.Striker)] = blow.Number;
        if (!_waiting.TryGetValue(health, out var waited) ||
            waited.Blow.Striker != blow.Striker || waited.Blow.Number > blow.Number) {
            return null;
        }

        _waiting.Remove(health);
        if (waited.Blow == blow) {
            _confirmed[health] = System.Math.Min(waited.Health, current);
        }

        return waited.Blow;
    }

    public bool IsEmptyAsTold(THealth health, int current) =>
        _confirmed.TryGetValue(health, out var at) && current <= System.Math.Max(at, 1);

    public bool ForgetIfHealed(THealth health, int current, out int at) =>
        _confirmed.TryGetValue(health, out at) && current > System.Math.Max(at, 1) && _confirmed.Remove(health);

    public bool ConsumeAtZero(THealth health, int current) =>
        current <= 0 && _confirmed.Remove(health);

    public void Clear() {
        _confirmed.Clear();
        _waiting.Clear();
        _replayed.Clear();
    }
}
