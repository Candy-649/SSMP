using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The ferryman's boat in a room of the bay. Each game sails it for its own player alone: it slides in from the left with
/// them as they arrive by it, and off to the left as they leave, while the boat of the other games lies still or slides
/// for a player of their own. So a player on it is told by where they are on the boat, wherever it is (see
/// <see cref="PlayerUpdateType.OnBoat"/>), and their character is shown there on the boat as it is here. Told by where
/// they were in the room, one who left slid off a boat that lay still, and one who arrived slid onto it from 6 away
/// (USER 12-22 "船滑动的时候队友能看见我平移出去了", "能不能用相对位置的办法给队友那边我的影子绑定在船这个物体上"). How high they are
/// goes by the boat as well, whose sea stands still in the game of a player who just came in until it is where the
/// others' is (see Save.CoopSave.RoomClocks), up to 0.7 off for some seconds.
/// </summary>
internal static class TravelBoat {
    /// <summary>
    /// The name of the FSM of the door on the boat, which has its hero arrive by it.
    /// </summary>
    public const string ArrivalFsmName = "Arrive By Boat";

    /// <summary>
    /// The variable of that FSM that holds the boat.
    /// </summary>
    private const string BoatVariableName = "Boat Parent";

    /// <summary>
    /// The state of that FSM that sets the boat aside, to slide in from there. The hero follows in the next state, a
    /// quarter of a second later, in the dark.
    /// </summary>
    private const string SetAsideStateName = "Set Up Pos";

    /// <summary>
    /// How far below the hero the deck may be for them to be on the boat, in units: in a jump off it they still are.
    /// </summary>
    private const float DeckReach = 10f;

    /// <summary>
    /// The layer of the ground and the walls (8).
    /// </summary>
    private const int TerrainMask = 1 << 8;

    /// <summary>
    /// The boat of the room, or null in a room without one.
    /// </summary>
    private static Transform? _boat;

    /// <summary>
    /// The FSM that has the hero arrive by it.
    /// </summary>
    private static Fsm? _arrival;

    /// <summary>
    /// Where across the room the boat lies.
    /// </summary>
    private static float _liesAt;

    /// <summary>
    /// Hook that hears the FSMs being made as a room loads.
    /// </summary>
    private static Hook? _fsmInitHook;

    /// <summary>
    /// The boat of the room as it is here, or null in a room without one.
    /// </summary>
    public static Transform? Here => _boat != null ? _boat : null;

    /// <summary>
    /// Registers the hook that finds the boat of each room.
    /// </summary>
    public static void RegisterHooks() {
        _fsmInitHook = new Hook(
            typeof(PlayMakerFSM).GetMethod("Init", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null)!,
            new Action<Action<PlayMakerFSM>, PlayMakerFSM>(OnFsmMade)
        );
    }

    /// <summary>
    /// Disposes the hook.
    /// </summary>
    public static void DeregisterHooks() {
        _fsmInitHook?.Dispose();
        _fsmInitHook = null;
    }

    /// <summary>
    /// Finds where on the boat a hero is.
    /// </summary>
    /// <param name="hero">Where in the room they are.</param>
    /// <param name="onBoat">Where they are from the boat, if they are on it.</param>
    /// <returns>Whether they are on it: its deck is the ground below them.</returns>
    public static bool Carries(Vector3 hero, out Vector3 onBoat) {
        onBoat = default;
        if (_boat == null) {
            return false;
        }

        var boat = _boat.position;
        if (_arrival?.ActiveStateName == SetAsideStateName) {
            boat.x = _liesAt;
        } else if (!Helper.Raycast2DHit(hero, Vector2.down, DeckReach, TerrainMask, out var ground) ||
                   !ground.collider.transform.IsChildOf(_boat)) {
            return false;
        }

        onBoat = hero - boat;
        return true;
    }

    /// <summary>
    /// Takes the boat of a room that loads, while it still lies in its place.
    /// </summary>
    private static void OnFsmMade(Action<PlayMakerFSM> orig, PlayMakerFSM self) {
        orig(self);

        if (self.FsmName != ArrivalFsmName || self.FsmVariables.FindFsmGameObject(BoatVariableName)?.Value is not { } boat) {
            return;
        }

        _boat = boat.transform;
        _liesAt = _boat.position.x;
        _arrival = self.Fsm;
    }
}
