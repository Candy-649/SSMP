using System;
using System.Reflection;
using GlobalEnums;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The ferryman's boat in a room of the bay. Each game sails it for its own player alone: it slides in from the left
/// with them as they arrive by it, and off to the left as they leave, while the boat of the other games lies still or
/// slides for a player of their own. So a player on it is told by where they are on the boat, wherever it is (see
/// <see cref="PlayerUpdate.Carrier"/>), and their character is shown there on the boat as it is here. Told by where
/// they were in the room, one who left slid off a boat that lay still, and one who arrived slid onto it from 6 away
/// (the user, 12-22). How high they are goes by the boat as well, whose sea hurries or stands still in the game of a
/// player who just came in, if it had no time of a room from the others yet, until it is where the others' is (see
/// GamePatcher.RoomTimed), up to 0.7 off for some seconds.
/// </summary>
internal static class TravelBoat {
    /// <summary>
    /// The name of the FSM of the door on the boat, which has its hero arrive by it.
    /// </summary>
    public const string ArrivalFsmName = "Arrive By Boat";

    /// <summary>
    /// The number by which the games name the boat to each other: a room has one at most.
    /// </summary>
    public static readonly uint CarrierId = StableHash.Of(ArrivalFsmName);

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
    /// How far below the hero the deck of the boat may be, or another floor that carries players, for them to be on it,
    /// in units: in a jump off it they still are.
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
    /// Where the hero was from the boat when they were last asked about, or null if they were not on it.
    /// </summary>
    private static Vector3? _lastOnBoat;

    /// <summary>
    /// Hook that hears the FSMs being made as a room loads.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// The boat of the room as it is here, or null in a room without one.
    /// </summary>
    public static Transform? Here => _boat != null ? _boat : null;

    /// <summary>
    /// Registers the hook that finds the boat of each room.
    /// </summary>
    public static void RegisterHooks() {
        Hooks.Add(
            typeof(PlayMakerFSM).GetMethod("Init", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null),
            new Action<Action<PlayMakerFSM>, PlayMakerFSM>(OnFsmMade)
        );
    }

    /// <summary>
    /// Disposes the hook.
    /// </summary>
    public static void DeregisterHooks() {
        Hooks.TakeOff();
    }

    /// <summary>
    /// Finds where on the boat a hero is.
    /// </summary>
    /// <param name="hero">Where in the room they are.</param>
    /// <param name="onBoat">Where they are from the boat, if they are on it.</param>
    /// <returns>Whether they are on it: its deck is the ground below them.</returns>
    public static bool Carries(Vector3 hero, out Vector3 onBoat) {
        // Once the next room loads, nothing holds them on the boat any more, which goes on from under them until they are
        // there: they are where they were on it as long (review of 6ba0a15e)
        if (_boat == null || HeroController.SilentInstance is not { transitionState: HeroTransitionState.EXITING_SCENE }) {
            _lastOnBoat = PlaceOn(hero);
        }

        onBoat = _lastOnBoat ?? default;
        return _lastOnBoat != null;
    }

    /// <summary>
    /// Where a hero is from the boat, or null if they are not on it.
    /// </summary>
    private static Vector3? PlaceOn(Vector3 hero) {
        if (_boat == null) {
            return null;
        }

        var boat = _boat.position;
        if (_arrival?.ActiveStateName == SetAsideStateName) {
            boat.x = _liesAt;
        } else if (!IsBelow(_boat, hero)) {
            return null;
        }

        return hero - boat;
    }

    /// <summary>
    /// Whether a thing that carries players along is the ground below a hero, as far down as they may be from it in a
    /// jump off it.
    /// </summary>
    /// <param name="carrier">The thing.</param>
    /// <param name="hero">Where in the room the hero is.</param>
    public static bool IsBelow(Transform carrier, Vector3 hero) =>
        GroundBelow(hero) is { } ground && ground.IsChildOf(carrier);

    /// <summary>
    /// Finds the ground below a hero, as far down as it may be from them in a jump off it.
    /// </summary>
    /// <param name="hero">Where in the room the hero is.</param>
    public static Transform? GroundBelow(Vector3 hero) =>
        Helper.Raycast2DHit(hero, Vector2.down, DeckReach, TerrainMask, out var ground)
            ? ground.collider.transform
            : null;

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
