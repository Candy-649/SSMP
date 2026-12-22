using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity.Action;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What is kept off this game's player while a creature, a thing or a machine of the room plays here what it does to
/// another player: a catch, a hold, an extraction. Each action that is the player's own (see
/// FsmReader.PlayersOwnActionsOf) goes by the figure of that player where it takes where the player is, or puts
/// something at them (see FsmReader.PointAtFigure), and is switched off otherwise. The conch fly that drills along the
/// player it caught took where the player was with an action that was switched off, drilled to the corner of the world
/// and flew back from there, 92 away (Luminary's log of 11-29, 15:18:02.168; USER "这个小螺蝇好像有bug").
/// </summary>
internal sealed class KeptOff {
    /// <summary>
    /// Each action, with the field that named this game's player and what it held where the action goes by a figure,
    /// or with none where it is switched off.
    /// </summary>
    private readonly List<(FsmStateAction Action, FieldInfo? Field, object? Before)> _actions = [];

    /// <summary>
    /// How many actions are kept off.
    /// </summary>
    public int Count => _actions.Count;

    /// <summary>
    /// Switches an action off.
    /// </summary>
    public void Off(FsmStateAction action) {
        action.Enabled = false;
        _actions.Add((action, null, null));
    }

    /// <summary>
    /// Has an action go by the figure of another player, if it is one that can. Whether it does.
    /// </summary>
    public bool Point(FsmStateAction action, GameObject figure) {
        if (FsmReader.PointAtFigure(action, figure) is not { } pointed) {
            return false;
        }

        _actions.Add((action, pointed.Field, pointed.Before));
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
        foreach (var (action, field, before) in _actions) {
            if (field != null) {
                FsmReader.PointBack(action, field, before);
            } else {
                action.Enabled = true;
            }
        }
    }
}
