using System.Collections.Generic;
using System.Linq;
using SSMP.Animation;
using SSMP.Animation.Effects;
using SSMP.Animation.Effects.Tools;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The other players whom one part of the mod hides from the local player for a while, like those who play a round of a
/// game of their own. Their characters, and the things that they had thrown before, are neither drawn nor heard (see
/// <see cref="KeptOff{T}"/>). What comes with their moves is not made here at all meanwhile, as most of it is made in
/// the room rather than on the character: only the characters were hidden once, and a player heard and saw the slashes
/// and the dust of someone who was not to be seen (the user, 12-28). Who is hidden is gathered anew each frame.
/// </summary>
internal sealed class HiddenPlayers {
    /// <summary>
    /// The parts of the mod that hide players, each with those that it hides.
    /// </summary>
    private static readonly List<HiddenPlayers> Each = [];

    /// <summary>
    /// The characters of those who are hidden here.
    /// </summary>
    private readonly HashSet<GameObject> _characters = [];

    /// <summary>
    /// The characters gathered to be hidden this frame.
    /// </summary>
    private readonly HashSet<GameObject> _gathered = [];

    /// <summary>
    /// What is not drawn of them.
    /// </summary>
    private readonly KeptFromDrawing _notDrawn = new();

    /// <summary>
    /// What is not heard of them.
    /// </summary>
    private readonly KeptSilent _silent = new();

    public HiddenPlayers() {
        Each.Add(this);
    }

    /// <summary>
    /// Whether anything is hidden here.
    /// </summary>
    public bool Any => _characters.Count > 0 || _notDrawn.Any;

    /// <summary>
    /// Whether the player of a character is hidden from the local player, so that nothing that comes with their moves
    /// is made here.
    /// </summary>
    /// <param name="character">The character.</param>
    public static bool Contains(GameObject character) => Each.Any(hidden => hidden._characters.Contains(character));

    /// <summary>
    /// Starts gathering who is hidden this frame.
    /// </summary>
    public void Gather() {
        _gathered.Clear();
        _notDrawn.Gather();
        _silent.Gather();
    }

    /// <summary>
    /// Hides a player this frame, if they are in the room.
    /// </summary>
    /// <param name="player">The player.</param>
    public void Hide(ClientPlayerData player) {
        if (!player.IsInLocalScene || player.PlayerContainer is not { } container || container == null ||
            player.PlayerObject is not { } character) {
            return;
        }

        // What a move of theirs has out ends with another word of theirs, which does nothing while they are hidden: it
        // goes now, or it would still be there once they show again. Their looks are said again all the time
        _gathered.Add(character);
        if (_characters.Add(character)) {
            AnimationManager.EndLooks(character);
            PlayerManager.TakeOffEffects(character);
        }

        Hide(container);
        foreach (var thing in ThrownTool.CopiesOf(character)) {
            Hide(thing);
        }

        if (character.TryGetComponent<KnightShown>(out var knight)) {
            Hide(knight.PiecesInRoom);
        }
    }

    /// <summary>
    /// Hides the attacks of all the other players this frame, those that were under way as their players were hidden.
    /// </summary>
    public void HideAttacks() {
        foreach (var attack in RemoteAttackComponent.Active) {
            if (attack != null) {
                Hide(attack.gameObject);
            }
        }
    }

    /// <summary>
    /// Hides an object this frame, with everything under it.
    /// </summary>
    private void Hide(GameObject gameObject) {
        _notDrawn.KeepOff(gameObject, true);
        _silent.KeepOff(gameObject, true);
    }

    /// <summary>
    /// Hides who was gathered, and shows again who was hidden and is no longer gathered.
    /// </summary>
    public void Apply() {
        _characters.IntersectWith(_gathered);
        _notDrawn.Apply();
        _silent.Apply();
    }

    /// <summary>
    /// Shows everyone again.
    /// </summary>
    public void ShowEveryone() {
        Gather();
        Apply();
    }
}
