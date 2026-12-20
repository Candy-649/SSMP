using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The actions that move their creature after another object at every frame, to a distance from it or right at it,
/// which a creature that every game runs by itself moves by in a move after a player (see Entity.OwnCreatures). They go
/// on as the game has them in every game, after the player as that game shows them; a game that does not run the room
/// puts its creature where the scene host's is only when it is far from it (see CoopSave.OwnFollows).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The kinds of action that move their object after another at every frame.
    /// </summary>
    private static readonly string[] FollowMoverKinds = [
        "DistanceFly", "DistanceFlyV2", "DistanceFlyV3", "DistanceFlyHorizontal", "DistanceFlySmooth", "ChaseObject",
        "ChaseObjectGround", "ChaseObjectV2", "ChaseObjectV3", "ChaseObjectVertical", "ChaseObjectWisp", "DistanceWalk",
        "DistanceWalkV2", "DistanceWalkServitor", "DistanceWalkServitorV"
    ];

    /// <summary>
    /// The kinds of action of <see cref="FollowMoverKinds"/> as they are in the game.
    /// </summary>
    private static readonly HashSet<Type> FollowMovers = [];

    /// <summary>
    /// The fields of each kind of follow mover in which it is given an object, by type (see
    /// <see cref="MovesAfterAPlayer"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> FollowMoverObjectFields = new();

    /// <summary>
    /// Finds the kinds of action of <see cref="FollowMoverKinds"/> in the game.
    /// </summary>
    private static void FindFollowMovers() {
        foreach (var name in FollowMoverKinds) {
            if (GetFsmActionTypeByName(name) is { } type) {
                FollowMovers.Add(type);
            } else {
                Logger.Warn($"Could not find the action {name}, so a move by it is not taken for one after a player");
            }
        }
    }

    /// <summary>
    /// Whether an action is of the kinds that move an object after another at every frame.
    /// </summary>
    internal static bool IsFollowMover(FsmStateAction action) {
        return FollowMovers.Contains(action.GetType());
    }

    /// <summary>
    /// Whether an action moves the object of its state machine after a player at every frame: a follow mover of its
    /// own object that is given a player, this game's or the figure of another (see
    /// Entity.Action.FsmReader.IsAPlayer), as the creature's target is put in its fields.
    /// </summary>
    internal static bool MovesAfterAPlayer(FsmStateAction action) {
        if (!IsFollowMover(action)) {
            return false;
        }

        var type = action.GetType();
        if (!FollowMoverObjectFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.FieldType == typeof(FsmGameObject) || field.FieldType == typeof(FsmOwnerDefault)
            );
            FollowMoverObjectFields[type] = fields;
        }

        var movesItsOwn = true;
        var afterAPlayer = false;
        foreach (var field in fields) {
            switch (field.GetValue(action)) {
                case FsmOwnerDefault moved:
                    movesItsOwn &= action.Fsm.GetOwnerDefaultTarget(moved) == action.Fsm.GameObject;
                    break;
                case FsmGameObject { Value: { } followed } when followed != null:
                    afterAPlayer |= Entity.Action.FsmReader.IsAPlayer(followed);
                    break;
            }
        }

        return movesItsOwn && afterAPlayer;
    }
}
