using System;
using SSMP.Game.Client;
using SSMP.Game.Client.Skin;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// A player whom the game hides. It hides the hero while a creature holds them, and shows them by the creature instead:
/// a stand-in of the hero that the creature carries, or its own animation of holding them. It hides them while the room
/// has them too - on a ride that brings them up from a pit, behind a door they come in by, in a scene it plays, lying
/// in a bed - and shows them there by the room's own figure of them, if it has one (see <see cref="HeroRoomFigure"/>).
/// Only the hero's own animation reached the other players, so they saw the figure of the player where the game had
/// put the hidden hero: beside the creature's stand-in of them, the same player twice, or standing in the pit that the
/// ride was about to bring them up from. The figure of a hidden player now hides for the other players too, as their
/// hero does. The hero's own moves that hide it for effects of their own are left to the effects that show them. A
/// player who comes into a room is hidden too for as long as their own screen is dark (see <see cref="ComesIn"/>).
/// Being hidden is a look of the player, said with every update of theirs while it lasts (see <see cref="ILook"/>).
/// </summary>
internal class HeroHidden : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly HeroHidden Instance = new();

    /// <summary>
    /// The FSM of the hero that holds it while a creature does: stunned, out of the player's hands and hidden, until
    /// the creature lets go.
    /// </summary>
    private const string HoldFsmName = "Roar and Wound States";

    /// <summary>
    /// The states of <see cref="HoldFsmName"/> in which the hero is held. It leaves them only when the creature lets
    /// go, whatever else the creature tells it meanwhile, and each way out shows the hero again - or not at all, for a
    /// player who dies in the creature's hold and goes down in a cocoon still held (see <see cref="HidesTheLocalHero"/>).
    /// </summary>
    private static readonly string[] HeldStates = ["Hero Grab Invuln", "Hero Grab"];

    /// <summary>
    /// How long the figure of a player who just came into the room stays hidden at most until they say whether the
    /// game hides them, in seconds (see <see cref="HideNewcomer"/>).
    /// </summary>
    private const float NewcomerHiddenFor = 0.25f;

    /// <summary>
    /// The look that says a player is hidden, by a creature.
    /// </summary>
    internal static readonly byte[] Hidden = [1];

    /// <summary>
    /// What <see cref="HiddenByRoom"/> says.
    /// </summary>
    private const byte RoomHides = 2;

    /// <summary>
    /// The look that says a player is hidden by the room, which hides the name over their head as well (see
    /// <see cref="HidesNameOf"/>).
    /// </summary>
    internal static readonly byte[] HiddenByRoom = [RoomHides];

    /// <summary>
    /// What watches the local hero, which is told when the room hides it.
    /// </summary>
    private static HeroHiddenWatcher? _watcher;

    /// <summary>
    /// Starts watching whether the local hero is hidden, which may be a new hero or the same one again. Like the other
    /// watches of the hero, this can run while the hero is still being made (see <see cref="HeroChildEffects.Watch"/>),
    /// so the FSM that holds it is looked for once the hero runs.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    public static void Watch(HeroController hero) {
        if (!hero.gameObject.TryGetComponent<HeroHiddenWatcher>(out var watcher)) {
            watcher = hero.gameObject.AddComponent<HeroHiddenWatcher>();
        }

        watcher.StartOver();
        _watcher = watcher;
    }

    /// <summary>
    /// Keeps the local player out of the others' sight until their own screen shows them the room that they come into
    /// now. The game puts them there behind a dark screen, and only then has them walk in, sit, or lie on the ground
    /// where they wake out of a dream, a second and more after the room is there: the others, whose screens are lit,
    /// saw them stand there until they lay down only to get up. The pose was told ahead for the door of a dream alone,
    /// and one who had died in the dream comes out of it another way (the user, 12-31).
    /// </summary>
    internal static void ComesIn() {
        _watcher?.ComesIn();
    }

    /// <summary>
    /// Whether the local player comes into a room that their dark screen has not shown them yet (see
    /// <see cref="ComesIn"/>).
    /// </summary>
    internal static bool LocalHeroInTheDark => _watcher != null && _watcher.IsInTheDark;

    /// <summary>
    /// Whether the local hero is hidden now, as the other players are told.
    /// </summary>
    internal static bool LocalHeroHidden => _watcher != null && _watcher.IsHidden;

    /// <summary>
    /// Whether the room hides the local hero now and shows nobody in their place, as it does for a film that it plays:
    /// the names over the heads of all players are out of sight then (see <see cref="HidesNameOf"/>; the user, 12-01).
    /// </summary>
    internal static bool RoomHidesLocalHero =>
        _watcher != null && _watcher.IsHiddenByTheRoom && !HeroRoomFigure.ShowsLocalHero;

    /// <summary>
    /// Whether the name over the head of another player is out of sight: the room hides them, as far as they said, and
    /// shows no figure of its own for them. While a creature holds them, their name says whom it holds.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    internal static bool HidesNameOf(GameObject playerObject) {
        return playerObject.TryGetComponent<HiddenFigure>(out var figure) && figure.ByTheRoom && figure.IsHidden &&
               !HeroRoomFigure.IsShown(playerObject);
    }

    /// <summary>
    /// Notes that the room or a creature just hid the local hero: an FSM that is not the hero's own switched its sprite
    /// off (see <see cref="HeroRoomFigure"/>). The hero counts as hidden by it until its sprite shows again.
    /// </summary>
    /// <param name="byCreature">Whether it was a creature, like one that shows the hero in its own sprites through a
    /// combo of its blows on them.</param>
    internal static void HiddenByTheRoom(bool byCreature) {
        _watcher?.HiddenByTheRoom(byCreature);
    }

    /// <summary>
    /// Keeps the figure of a player who just came into the room hidden for a moment, until they have said whether the
    /// game hides them: a room hides a player who comes in by a ride right as they come, and without this the other
    /// players saw them stand where the ride brings them up from until the word arrived. The update that went with
    /// their coming in went to the room they came from, as the server moves the player only after it passed it on; the
    /// first update of theirs heard here says it, and ends the moment (see <see cref="AnimationManager.OnPlayerLooks"/>).
    /// </summary>
    /// <param name="playerObject">The character of the player who came in.</param>
    internal static void HideNewcomer(GameObject playerObject) {
        if (!playerObject.TryGetComponent<HiddenFigure>(out var figure)) {
            figure = playerObject.AddComponent<HiddenFigure>();
        }

        figure.NewcomerUntil = Time.unscaledTime + NewcomerHiddenFor;
        HeroChildEffects.ShowBodyUnlessHidden(playerObject);
    }

    /// <summary>
    /// The FSM that holds the hero (see <see cref="HoldFsmName"/>) among its FSMs, or null if it has none.
    /// </summary>
    /// <param name="fsms">The FSMs of the hero.</param>
    internal static PlayMakerFSM? FindHoldFsm(PlayMakerFSM[] fsms) {
        foreach (var fsm in fsms) {
            if (fsm.FsmName == HoldFsmName) {
                return fsm;
            }
        }

        Logger.Warn($"The hero has no FSM '{HoldFsmName}' to tell other players that it is held by");
        return null;
    }

    /// <summary>
    /// Whether the local hero is hidden now: its sprite is off, and either a creature holds it, as the FSM that holds
    /// it says (see <see cref="HoldFsmName"/>), or the room hid it since its sprite last showed. A player lying in a
    /// cocoon is not, whatever hid them: the partner has to find them there.
    /// </summary>
    /// <param name="holdFsm">The FSM that holds the hero, or null if it has none.</param>
    /// <param name="hiddenByTheRoom">Whether the room hid the hero since its sprite last showed.</param>
    /// <param name="hero">The hero.</param>
    /// <param name="body">The hero's own sprite, or null if it has none.</param>
    internal static bool HidesTheLocalHero(
        PlayMakerFSM? holdFsm,
        bool hiddenByTheRoom,
        GameObject hero,
        MeshRenderer? body
    ) {
        return (body == null || !body.enabled) && (hiddenByTheRoom || HoldsTheLocalHero(holdFsm)) &&
               !PlayerTargetRegistry.IsPlayerDown(hero);
    }

    /// <summary>
    /// Whether a creature holds the local hero, as the FSM that holds it says (see <see cref="HoldFsmName"/>).
    /// </summary>
    /// <param name="holdFsm">The FSM that holds the hero, or null if it has none.</param>
    internal static bool HoldsTheLocalHero(PlayMakerFSM? holdFsm) {
        return holdFsm != null && Array.IndexOf(HeldStates, holdFsm.ActiveStateName) >= 0;
    }

    /// <inheritdoc/>
    public byte[]? LocalLook() {
        if (LocalHeroInTheDark) {
            return HiddenByRoom;
        }

        if (_watcher == null || !_watcher.IsHidden) {
            return null;
        }

        return _watcher.IsHiddenByTheRoom ? HiddenByRoom : Hidden;
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (info is not [var hidden]) {
            return;
        }

        if (!playerObject.TryGetComponent<HiddenFigure>(out var figure)) {
            figure = playerObject.AddComponent<HiddenFigure>();
        }

        var byTheRoom = hidden == RoomHides;
        if (figure.Hidden && figure.ByTheRoom == byTheRoom) {
            return;
        }

        figure.Hidden = true;
        figure.NewcomerUntil = 0f;
        figure.ByTheRoom = byTheRoom;
        HeroChildEffects.ShowBodyUnlessHidden(playerObject);
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!playerObject.TryGetComponent<HiddenFigure>(out var figure) || !figure.IsHidden) {
            return;
        }

        figure.Hidden = false;
        figure.NewcomerUntil = 0f;
        figure.StopLooking();
        HeroChildEffects.ShowBodyUnlessHidden(playerObject);
    }

    /// <summary>
    /// Whether the character of another player is hidden, as far as that player said.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    public static bool IsHidden(GameObject playerObject) {
        return playerObject.TryGetComponent<HiddenFigure>(out var figure) && figure.IsHidden;
    }
}

/// <summary>
/// Watches whether the local hero is hidden, for <see cref="HeroHidden"/>, which the other players are told with every
/// update while it lasts.
/// </summary>
internal class HeroHiddenWatcher : MonoBehaviour {
    /// <summary>
    /// How opaque what the game lays over the screen is while nothing is seen through it, and below which the player
    /// has seen the room, so that a dark screen after that is no part of their coming in any more.
    /// </summary>
    private const float ScreenIsDark = 0.99f, ScreenIsLit = 0.5f;

    /// <summary>
    /// Whether the hero came into a room that the screen has not shown yet.
    /// </summary>
    [NonSerialized]
    private bool _comesIn;

    /// <summary>
    /// Whether the FSM that holds the hero was looked for, which is once the hero runs.
    /// </summary>
    [NonSerialized]
    private bool _lookedForFsm;

    /// <summary>
    /// The FSM that holds the hero, or null if it has none.
    /// </summary>
    [NonSerialized]
    private PlayMakerFSM? _fsm;

    /// <summary>
    /// The hero's own sprite, which the game hides while the hero is hidden.
    /// </summary>
    [NonSerialized]
    private MeshRenderer? _body;

    /// <summary>
    /// Whether the room hid the hero since its sprite last showed.
    /// </summary>
    [NonSerialized]
    private bool _hiddenByTheRoom;

    /// <summary>
    /// Whether it was a creature of the room that hid the hero then.
    /// </summary>
    [NonSerialized]
    private bool _hiddenByCreature;

    /// <summary>
    /// Whether the hero is hidden, as last seen.
    /// </summary>
    [NonSerialized]
    private bool _hidden;

    /// <summary>
    /// Whether the hero came into a room and the screen is still dark (see <see cref="HeroHidden.ComesIn"/>).
    /// </summary>
    public bool IsInTheDark => _comesIn && ScreenFaderState.Alpha >= ScreenIsDark;

    /// <summary>
    /// Whether the hero is hidden, as last seen, which the other players are told.
    /// </summary>
    public bool IsHidden => _hidden;

    /// <summary>
    /// Whether the hero is hidden by the room, rather than by a creature, as last seen.
    /// </summary>
    public bool IsHiddenByTheRoom => _hidden && !_hiddenByCreature && !HeroHidden.HoldsTheLocalHero(_fsm);

    /// <summary>
    /// Starts watching again, for a new hero or the same one again, which may be hidden already. What the room hid
    /// stays hidden: the room does not hide the hero again for a new connection.
    /// </summary>
    public void StartOver() {
        _lookedForFsm = false;
        _fsm = null;
    }

    /// <summary>
    /// Notes that the hero comes into a room now (see <see cref="HeroHidden.ComesIn"/>).
    /// </summary>
    public void ComesIn() {
        _comesIn = true;
    }

    /// <summary>
    /// Notes that the room just hid the hero (see <see cref="HeroHidden.HiddenByTheRoom"/>).
    /// </summary>
    public void HiddenByTheRoom(bool byCreature) {
        _hiddenByTheRoom = true;
        _hiddenByCreature = byCreature;
    }

    private void LateUpdate() {
        if (!_lookedForFsm) {
            _lookedForFsm = true;
            _fsm = HeroHidden.FindHoldFsm(GetComponents<PlayMakerFSM>());
            _body = GetComponent<MeshRenderer>();
        }

        if (_comesIn && ScreenFaderState.Alpha < ScreenIsLit) {
            _comesIn = false;
        }

        // Hornet's sprite is off for as long as the player plays the Knight, whose look says whether he is drawn (see
        // KnightLook)
        if (LocalKnight.Body != null) {
            _hiddenByTheRoom = false;
            _hidden = false;
            return;
        }

        // What the room hid lasts until the sprite shows again, whoever shows it
        if (_hiddenByTheRoom && _body != null && _body.enabled) {
            _hiddenByTheRoom = false;
        }

        _hidden = HeroHidden.HidesTheLocalHero(_fsm, _hiddenByTheRoom, gameObject, _body);
    }
}

/// <summary>
/// Keeps the figure of another player hidden while the game hides them, for <see cref="HeroHidden"/>, and for a moment
/// after they came into the room, until they say whether it does. Meanwhile a creature near them may draw them in its
/// own sprites, which are drawn in their look (see <see cref="HeldLook"/>).
/// </summary>
internal class HiddenFigure : MonoBehaviour {
    /// <summary>
    /// Whether the player said that the game hides them.
    /// </summary>
    [NonSerialized]
    public bool Hidden;

    /// <summary>
    /// Until when the figure of a player who just came into the room stays hidden, in unscaled time, or 0 (see
    /// <see cref="HeroHidden.HideNewcomer"/>).
    /// </summary>
    [NonSerialized]
    public float NewcomerUntil;

    /// <summary>
    /// Whether the figure is hidden now.
    /// </summary>
    public bool IsHidden => Hidden || NewcomerUntil > Time.unscaledTime;

    /// <summary>
    /// Whether the room hides the player, rather than a creature.
    /// </summary>
    [NonSerialized]
    public bool ByTheRoom;

    /// <summary>
    /// When the creatures near the player are looked at again, in unscaled time, or 0 while they are not.
    /// </summary>
    [NonSerialized]
    private float _lookAgainAt;

    /// <summary>
    /// Stops drawing the creatures near the player in the player's look.
    /// </summary>
    public void StopLooking() {
        if (_lookAgainAt > 0f) {
            _lookAgainAt = 0f;
            HeldLook.Stop(gameObject);
        }
    }

    private void Update() {
        // A player who came in and has not said yet whether the game hides them shows once the moment is over
        if (NewcomerUntil > 0f && Time.unscaledTime >= NewcomerUntil) {
            NewcomerUntil = 0f;
            HeroChildEffects.ShowBodyUnlessHidden(gameObject);
        }

        if (!IsHidden) {
            StopLooking();
            return;
        }

        if (Time.unscaledTime >= _lookAgainAt) {
            // The first look takes in the creatures that are there now, as one that catches the player is
            var first = _lookAgainAt <= 0f;
            _lookAgainAt = Time.unscaledTime + HeldLook.LookAgainEvery;
            HeldLook.Look(gameObject, first);
        }
    }

    private void OnDisable() {
        StopLooking();
    }
}

/// <summary>
/// Keeps the name over the head of a player out of sight while the room hides them, or plays the local player a film
/// (see <see cref="HeroHidden.HidesNameOf"/>, <see cref="HeroHidden.RoomHidesLocalHero"/>), or the local player takes
/// pictures (<see cref="Ui.PhotoMode"/>), on the name.
/// </summary>
internal class NameWhileHidden : MonoBehaviour {
    /// <summary>
    /// The character of the other player whose name it is, or null for the local player's.
    /// </summary>
    [NonSerialized]
    private Transform? _character;

    /// <summary>
    /// Whether the name is out of sight.
    /// </summary>
    [NonSerialized]
    private bool _hides;

    private void Start() {
        _character = transform.parent.Find(PlayerManager.PlayerObjectPrefabName);
    }

    private void LateUpdate() {
        var hides = Ui.PhotoMode.IsOn || HeroHidden.RoomHidesLocalHero ||
                    _character != null && HeroHidden.HidesNameOf(_character.gameObject);
        if (hides == _hides) {
            return;
        }

        _hides = hides;
        foreach (var part in GetComponentsInChildren<Renderer>(true)) {
            part.enabled = !hides;
        }
    }
}
