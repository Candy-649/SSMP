using SSMP.Game.Client.Save;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// A class containing all the relevant data managed by the client about a player.
/// </summary>
internal class ClientPlayerData {
    /// <summary>
    /// The ID of the player.
    /// </summary>
    public required ushort Id { get; init; }

    /// <summary>
    /// The username of the player.
    /// </summary>
    public required string Username { get; init; }

    /// <summary>
    /// The key that identifies the player for two-player saves, or an empty string if the server didn't send it.
    /// </summary>
    public string SaveKey { get; init; } = "";

    /// <summary>
    /// The room the player is in, as far as this game has heard, or an empty string while they are in none.
    /// </summary>
    public string Room { get; set; } = "";

    /// <summary>
    /// Whether the player is in our local scene.
    /// </summary>
    public bool IsInLocalScene { get; set; }

    /// <summary>
    /// When an update of this player came last, by Time.unscaledTime: while they are in the room, their game sends
    /// where they are several times a second at the least, whether they move or not (see
    /// ClientManager.StillPositionEvery).
    /// </summary>
    public float HeardAt { get; private set; }

    /// <summary>
    /// How long, in seconds, nothing has to come of a player for the link to them, or their game, to count as held up:
    /// while they are in the room, their game says how they look with every packet, 60 times a second. In 2.4 hours of
    /// 12-20 what came of the other player paused for more than 0.04 s once a second, for more than 0.1 s at least 373
    /// times, and for more than 0.3 s 10 times (the user's log).
    /// </summary>
    public const float QuietAfter = 0.1f;

    /// <summary>
    /// When an update of this player last came after none had for longer than <see cref="QuietAfter"/>, by
    /// Time.unscaledTime, and how far <see cref="TimeHeard"/> has been behind since.
    /// </summary>
    private float _backAt;
    private float _behind;

    /// <summary>
    /// Notes that an update of this player came now.
    /// </summary>
    public void Hear() {
        var now = Time.unscaledTime;
        if (now - HeardAt > QuietAfter) {
            _behind = now - TimeHeard;
            _backAt = now;
        }

        HeardAt = now;
    }

    /// <summary>
    /// Whether something comes of this player only now, or again since less than the given seconds ago, after nothing
    /// had for longer than <see cref="QuietAfter"/>: what was held up on the way comes all at once then, and tells of
    /// moments long past.
    /// </summary>
    public bool IsBackWithin(float seconds) {
        return Time.unscaledTime - HeardAt > QuietAfter || Time.unscaledTime - _backAt < seconds;
    }

    /// <summary>
    /// The time by which this game keeps the steps of its own creatures until those of this player's game come for them
    /// (see CoopSave.KeptOwnSteps), which come as late as the link was held up: Time.unscaledTime, but it stands still
    /// while nothing comes of them, and goes on from there as something does again, for as long as a step is kept.
    /// </summary>
    public float TimeHeard {
        get {
            var at = Time.unscaledTime - HeardAt > QuietAfter ? HeardAt : Time.unscaledTime;
            return at - _backAt < CoopSave.OwnStepsKeptFor ? at - _behind : at;
        }
    }

    /// <summary>
    /// The Unity game object for the player container. This container contains all player relevant
    /// game objects, such as the player object, effects, silk skills, animations etc.
    /// </summary>
    public GameObject? PlayerContainer { get; set; }

    /// <summary>
    /// The Unity game object for the player object, or null while the player is not in the local scene: the objects
    /// are used again for whoever comes in next.
    /// </summary>
    public GameObject? PlayerObject { get; set; }

    /// <summary>
    /// Which positions of this player are newer than the one they are standing at. Kept for as long as they are
    /// known, across rooms.
    /// </summary>
    public PositionSequence PositionSequence => _positionSequence ??= new PositionSequence($"player {Username}");

    /// <summary>
    /// Backing field for <see cref="PositionSequence"/>, made when it is first asked for so that it can be named
    /// after the player rather than before their name is known.
    /// </summary>
    private PositionSequence? _positionSequence;

    /// <summary>
    /// The floor of this game that carries the player along (see <see cref="CarryingFloor"/>), or null while none does,
    /// and the number that every game has for it.
    /// </summary>
    public Transform? Floor { get; set; }
    public uint FloorId { get; set; }

    /// <summary>
    /// The current team of the player.
    /// </summary>
    public Team Team { get; set; }

    /// <summary>
    /// What the player wears through skin mods, as text with a line for each part, empty for the game's own look.
    /// </summary>
    public string Skin { get; set; } = "";

    /// <summary>
    /// The type of crest the player is using.
    /// </summary>
    public CrestType CrestType { get; set; }
}
