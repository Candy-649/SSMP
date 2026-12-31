using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity.Action;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What is kept off this game's player while a creature, a thing or a machine of the room plays here what it does to
/// another player: a catch, a hold, an extraction. Each action that is the player's own (see
/// FsmReader.PlayersOwnActionsOf) goes by the figure of that player where it looks at a player (see
/// GamePatcher.PointLooks) or puts something at them (see FsmReader.PointAtFigure), and is switched off otherwise. The
/// conch fly that drills along the player it caught took where the player was with an action that was switched off,
/// drilled to the corner of the world and flew back from there, 92 away (the partner's log of 11-29, 15:18:02.168; the
/// user). The threads of the silk sucker, which it turns and stretches by where the player is, reached nobody (the
/// partner's log of 11-29, 14:48:05.374). A boss turned to the player it had caught in their game alone, and sprang
/// back from them to another side in each (the user, 12-31).
/// </summary>
internal sealed class KeptOff {
    /// <summary>
    /// What has each action act on this game's player again.
    /// </summary>
    private readonly List<Action> _back = [];

    /// <summary>
    /// How many actions are kept off.
    /// </summary>
    public int Count => _back.Count;

    /// <summary>
    /// Switches an action off.
    /// </summary>
    public void Off(FsmStateAction action) {
        action.Enabled = false;
        _back.Add(() => action.Enabled = true);
    }

    /// <summary>
    /// Has an action go by the figure of another player, if it is one that can. Whether it does.
    /// </summary>
    public bool Point(FsmStateAction action, GameObject figure) {
        if (GamePatcher.PointLooks(action, figure)) {
            _back.Add(() => GamePatcher.GiveBackAims(action));
            return true;
        }

        if (FsmReader.PointAtFigure(action, figure) is not { } pointed) {
            return false;
        }

        _back.Add(() => pointed.Field.SetValue(action, pointed.Before));
        return true;
    }

    /// <summary>
    /// Has each of these actions go by the figure of another player, or switches it off.
    /// </summary>
    /// <param name="actions">The actions.</param>
    /// <param name="figure">The figure, or null for none, where each is switched off.</param>
    public void Keep(IEnumerable<FsmStateAction> actions, GameObject? figure) {
        foreach (var action in actions) {
            if (figure == null || !Point(action, figure)) {
                Off(action);
            }
        }
    }

    /// <summary>
    /// Has every action act on this game's player again.
    /// </summary>
    public void LetBackIn() {
        foreach (var back in _back) {
            back();
        }
    }
}
