using System.Linq;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The floors of a room that move with a player who stands on them: those that the game makes its hero a child of
/// (HeroPlatformStick), like the decks of the submarine and of the flying ships, the raft, the platforms and barrels
/// that rise with one (census of 12-25: 140 in all rooms, lifts among them), and the carts, which roll from where a
/// strike sends them (see Save.CoopHits.IsCart). A player on one is told by where they are
/// from it (see <see cref="PlayerUpdate.Carrier"/>), and shown there from the same floor as it is in the other game, as
/// on the ferryman's boat (see <see cref="TravelBoat"/>; the user, 12-25). Told by where they were in the room, they
/// were shown at where the floor was a moment ago, or was in their game: up to 1 above or below the deck of the
/// submarine, which swayed by itself in each game.
/// </summary>
internal static class CarryingFloor {
    /// <summary>
    /// The floor that carried the hero as they were last asked about, or null for none, and the number by which the
    /// games name it to each other.
    /// </summary>
    private static Transform? _floor;
    private static uint _carrierId;

    /// <summary>
    /// What the hero was a child of as that was last looked up, and the floor that has them for one, if it is one.
    /// </summary>
    private static Transform? _parent;
    private static HeroPlatformStick? _floorOfParent;

    /// <summary>
    /// The ground below the hero as that was last looked up, and the cart that it is of, if it is of one.
    /// </summary>
    private static Transform? _ground;
    private static Transform? _cartOfGround;

    /// <summary>
    /// Finds the floor that carries a hero along: the deck or the cart that is the ground below them, also in a jump
    /// off it, or the platform with a zone above it in which it has them for a child as it moves.
    /// </summary>
    /// <returns>The number that every game has for it, and where it is, or null if none carries them.</returns>
    public static (uint CarrierId, Transform Transform)? Under(HeroController hero) {
        // Not only by whose child they are: one who turns back where two parts of a deck lie over each other is
        // nobody's, and what a flying ship has them a child of is the ship, in which the deck goes up and down
        var ground = TravelBoat.GroundBelow(hero.transform.position);
        if (ground == null || !ground.TryGetComponent<HeroPlatformStick>(out var stick)) {
            stick = FloorOf(hero.transform.parent);
        }

        var floor = stick == null ? CartOf(ground) : stick.IsActive ? stick.transform : null;
        if (floor == null) {
            return null;
        }

        if (floor != _floor) {
            _floor = floor;
            _carrierId = IdOf(floor);
        }

        return (_carrierId, floor);
    }

    /// <summary>
    /// Finds the floor of this game that carries another player along in theirs, also one that is switched off here,
    /// like the submarine for a player who came into the room before the save had it.
    /// </summary>
    /// <param name="carrierId">The number that every game has for it.</param>
    /// <param name="near">Where the player was last: of floors with the same name, like those of two ships of a kind,
    /// it is the nearest.</param>
    /// <returns>Where it is, or null if this game does not have it.</returns>
    public static Transform? Find(uint carrierId, Vector3 near) {
        return Object.FindObjectsByType<HeroPlatformStick>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Select(floor => floor.transform)
            .Concat(
                Object.FindObjectsByType<Rigidbody2D>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                    .Select(cart => cart.transform)
            )
            .Where(floor => IdOf(floor) == carrierId)
            .OrderByDescending(floor => floor.gameObject.activeInHierarchy)
            .ThenBy(floor => (floor.position - near).sqrMagnitude)
            .FirstOrDefault();
    }

    /// <summary>
    /// Finds the floor that has a hero for a child of something.
    /// </summary>
    /// <param name="parent">What the hero is a child of, or null for nothing.</param>
    private static HeroPlatformStick? FloorOf(Transform? parent) {
        if (parent != _parent) {
            _parent = parent;
            _floorOfParent = parent != null
                ? parent.GetComponentsInChildren<HeroPlatformStick>().FirstOrDefault(each => each.SetParent == parent)
                : null;
        }

        return _floorOfParent;
    }

    /// <summary>
    /// Finds the cart that the ground below a hero is of.
    /// </summary>
    /// <param name="ground">The ground, or null for none.</param>
    private static Transform? CartOf(Transform? ground) {
        if (ground != _ground) {
            _ground = ground;

            // Its top is a body of its own
            _cartOfGround = ground == null
                ? null
                : ground.GetComponentsInParent<Rigidbody2D>()
                    .FirstOrDefault(body => CoopHits.IsCart(body.gameObject))?.transform;
        }

        return _cartOfGround;
    }

    /// <summary>
    /// The number by which the games name a floor to each other: that of the names from the root of its scene to it.
    /// </summary>
    private static uint IdOf(Transform floor) {
        var id = StableHash.Of(floor.name);
        for (var above = floor.parent; above != null; above = above.parent) {
            id = StableHash.Add(id, "/" + above.name);
        }

        return id;
    }
}
