using System.Collections.Generic;

namespace SSMP.Game.Client;

internal sealed class RoomMenuPause {
    private enum Presence {
        Pending,
        Connected,
        Left
    }

    private readonly record struct MenuState(Presence Presence, ulong Sequence, bool Open);

    private readonly Dictionary<ushort, MenuState> _players = new();

    public bool AnyOpen {
        get {
            foreach (var state in _players.Values) {
                if (state is { Presence: Presence.Connected, Open: true }) return true;
            }
            return false;
        }
    }

    public void Connect(ushort id) {
        _players.TryGetValue(id, out var state);
        if (state.Presence != Presence.Left) {
            _players[id] = state with { Presence = Presence.Connected };
        }
    }

    public void Disconnect(ushort id) => _players[id] = new(Presence.Left, 0, false);

    public void Receive(ushort id, ulong sequence, bool open) {
        _players.TryGetValue(id, out var state);
        if (state.Presence != Presence.Left && sequence > state.Sequence) {
            _players[id] = new(state.Presence, sequence, open);
        }
    }

    public void Clear() => _players.Clear();
}
