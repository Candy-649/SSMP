using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client;

namespace SSMP.Ui;

internal sealed class TeammateSelection {
    private Dictionary<ushort, ClientPlayerData> _players = new();
    private Func<ushort, bool> _canTrack = _ => false;
    private ClientPlayerData? _selected;

    public void SetRoster(Dictionary<ushort, ClientPlayerData> players, Func<ushort, bool> canTrack) {
        _players = players;
        _canTrack = canTrack;
        _selected = null;
    }

    public ClientPlayerData? Target {
        get {
            if (_selected != null && IsAvailable(_selected)) return _selected;
            _selected = null;
            ClientPlayerData? only = null;
            foreach (var player in _players.Values) {
                if (!_canTrack(player.Id)) continue;
                if (only != null) return null;
                only = player;
            }
            return _selected = only;
        }
    }

    public bool HasChoices => _players.Values.Count(player => _canTrack(player.Id)) > 1;

    public ClientPlayerData[] Choices() => _players.Values.Where(player => _canTrack(player.Id))
        .OrderBy(player => player.Username, StringComparer.OrdinalIgnoreCase).ThenBy(player => player.Id).ToArray();

    public void Select(ClientPlayerData player) {
        if (IsAvailable(player)) _selected = player;
    }

    private bool IsAvailable(ClientPlayerData player) =>
        _players.TryGetValue(player.Id, out var current) && ReferenceEquals(current, player) && _canTrack(player.Id);
}
