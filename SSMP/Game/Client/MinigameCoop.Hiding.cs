using SSMP.Util;

namespace SSMP.Game.Client;

/// <summary>
/// Who is hidden while a round is played. The local player sees and hears nobody else while they play a round, and a
/// player who plays a round is seen and heard by nobody but those who watch them (see <see cref="HiddenPlayers"/>). In
/// a room that each player has to themselves, like the one out at sea, nobody else is seen or heard at any time but a
/// player who is watched. A player who watches sees neither their own hero nor their own game's parts of the watched
/// place, which the picture of the round shows in their stead (see <see cref="MinigameMirror"/>).
/// </summary>
internal partial class MinigameCoop {
    /// <summary>
    /// The other players who are hidden here.
    /// </summary>
    private readonly HiddenPlayers _othersHidden = new();

    /// <summary>
    /// The local player's own hero and their own game's parts of a place, while they watch a round there.
    /// </summary>
    private readonly KeptFromDrawing _ownHidden = new();

    /// <summary>
    /// Hides who should not be seen this frame, and shows again what no longer needs hiding.
    /// </summary>
    private void UpdateHiding(HeroController hero, Game? local) {
        _othersHidden.Gather();
        _ownHidden.Gather();

        var inOwnRoom = PersonalPlaces.IsHeroInOwnRoom();
        var alone = local != null || inOwnRoom && _watchedId == null;
        foreach (var player in _playerData.Values) {
            var inRound = _memberGames.TryGetValue(player.Id, out var member) && member.Game != null;
            if (alone || (inOwnRoom || inRound) && player.Id != _watchedId) {
                _othersHidden.Hide(player);
            }
        }

        if (alone) {
            _othersHidden.HideAttacks();
        }

        if (_watchedId != null) {
            _ownHidden.KeepOff(hero.gameObject, true);
            if (LocalKnight.Body is { } knight) {
                _ownHidden.KeepOff(knight, true);
            }

            if (_mirror.ViewedParts is { } parts) {
                for (var index = 0; index < parts.Count; index++) {
                    if (parts[index] is { } part && part != null) {
                        _ownHidden.KeepOff(part, false);
                    }
                }
            }
        }

        _othersHidden.Apply();
        _ownHidden.Apply();
    }

    /// <summary>
    /// Shows everything again that was hidden here.
    /// </summary>
    private void ShowEverything() {
        _othersHidden.ShowEveryone();
        _ownHidden.LetGoOfAll();
    }
}
