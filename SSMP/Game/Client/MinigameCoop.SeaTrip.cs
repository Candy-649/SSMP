using SSMP.Game.Client.Save;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Watching a round of the game out at sea, which is played in a room of its own that a character on the shore takes
/// its player to. A game shows its player only what goes on in the room that they are in, so one who wants to watch
/// from the shore is taken out there for it, and put back where they stood once it is over or they press jump (the
/// user, 12-29).
///
/// Both ways go through the doors that the character's own way there and back uses, with what the character does at
/// them left out: no round begins for one who only watches, and nobody talks to them as they are back. Their screen
/// stays black from when they set out until there is something of the round to see. With more players, one who watches
/// goes on to the round of another out there before they are taken back.
/// </summary>
internal partial class MinigameCoop {
    /// <summary>
    /// The object that runs the game out at sea, by which the games name it to each other.
    /// </summary>
    private const string SeaGameName = "Catching Game Control";

    /// <summary>
    /// The room of the game out at sea.
    /// </summary>
    private const string SeaRoomName = "Bay_Open_Sea";

    /// <summary>
    /// The door of that room that its players come in by.
    /// </summary>
    private const string SeaDoorName = "door_startGame";

    /// <summary>
    /// The door of the room of the character that the players come back by.
    /// </summary>
    private const string ShoreDoorName = "door_gameEnd";

    /// <summary>
    /// The character on the shore who takes players out to sea for a round.
    /// </summary>
    private const string SeaCharacterName = "Bay Boatbug Game Pre";

    /// <summary>
    /// How far a player who is taken out to sea to watch has come.
    /// </summary>
    private enum TripStage {
        /// <summary>
        /// They said yes, and set out once the box is gone.
        /// </summary>
        SettingOut,

        /// <summary>
        /// They are on the way there, or there.
        /// </summary>
        Out,

        /// <summary>
        /// They are on the way back.
        /// </summary>
        GoingBack
    }

    /// <summary>
    /// The way of the local player out to sea and back, to watch a round there.
    /// </summary>
    private sealed class SeaTrip {
        /// <summary>
        /// The room that they set out from.
        /// </summary>
        public required string Shore { get; init; }

        /// <summary>
        /// Where they stood in it.
        /// </summary>
        public required Vector2 StoodAt { get; init; }

        /// <summary>
        /// Which way they faced there.
        /// </summary>
        public required bool FacedRight { get; init; }

        /// <summary>
        /// The name of the member whose round they wanted to watch.
        /// </summary>
        public required string Whose { get; init; }

        /// <summary>
        /// How far they have come.
        /// </summary>
        public TripStage Stage { get; set; }

        /// <summary>
        /// Whether they saw something of a round there.
        /// </summary>
        public bool SawRound { get; set; }
    }

    /// <summary>
    /// The way out to sea and back that the local player is on, or null.
    /// </summary>
    private SeaTrip? _trip;

    /// <summary>
    /// The character on the shore who takes players out to sea, or null in a room without them.
    /// </summary>
    private GameObject? _seaCharacter;

    /// <summary>
    /// Has the local player set out to sea for the round of a member there.
    /// </summary>
    private void BeginTrip(HeroController hero, ushort id) {
        _trip = new SeaTrip {
            Shore = SceneUtil.GetCurrentSceneName(),
            StoodAt = hero.transform.position,
            FacedRight = hero.cState.facingRight,
            Whose = _playerData[id].Username
        };
        Logger.Info($"The local player sets out to sea for the round of {_trip.Whose}");
    }

    /// <summary>
    /// Takes the local player out to sea, has them watch there for as long as somebody plays a round, and takes them
    /// back.
    /// </summary>
    private void UpdateTrip(HeroController hero, SeaTrip trip) {
        if (trip.Stage == TripStage.SettingOut) {
            if (!CoopSave.IsDialogueOrBoxBusy() && MoveOnTrip(hero, SeaRoomName, SeaDoorName)) {
                trip.Stage = TripStage.Out;
            }

            return;
        }

        // The round stays on the screen while it goes black for the way back
        if (trip.Stage == TripStage.GoingBack && _watchedId != null) {
            ShowRound();
            return;
        }

        if (HeroHold.IsTakenByGame(hero)) {
            return;
        }

        if (trip.Stage == TripStage.GoingBack || !PersonalPlaces.IsHeroInOwnRoom()) {
            _trip = null;
            _heroHold.LetGo();
            Logger.Info($"The local player is back from the sea at {hero.transform.position}");
            return;
        }

        // The change of rooms gave them back
        _heroHold.Take(hero);
        if (_watchedId is { } watched) {
            KeepWatching(hero, watched);
            if (!trip.SawRound && _mirror.Camera != null) {
                trip.SawRound = true;
                global::GameManager.instance.FadeSceneIn();
            }

            return;
        }

        FindWatchable();
        if (_watchable.Count > 0) {
            StartWatching(_watchable[0]);
        } else if (!IsAnyoneAtSea()) {
            GoBack(hero, trip, "nobody plays a round there any more");
        }
    }

    /// <summary>
    /// Whether another player plays a round out at sea by what they said: also before this game has heard that they are
    /// in the room, and while nobody is a member for a moment, as the save of one who joins is checked.
    /// </summary>
    private bool IsAnyoneAtSea() {
        foreach (var pair in _memberGames) {
            if (pair.Value.Game == SeaGameName && _playerData.ContainsKey(pair.Key)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes the local player back to where they stood on the shore. The picture of the round goes as the room does.
    /// </summary>
    private void GoBack(HeroController hero, SeaTrip trip, string reason) {
        if (!MoveOnTrip(hero, trip.Shore, ShoreDoorName)) {
            return;
        }

        trip.Stage = TripStage.GoingBack;
        _uiManager.MinigamePrompt.Hide();
        if (!trip.SawRound) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                $"{trip.Whose}'s round was over already.", $"{trip.Whose} 那局已经结束了。"
            ));
        }

        Logger.Info($"The local player goes back from the sea: {reason}");
    }

    /// <summary>
    /// Takes the local player to a room on their way, with their hero let go of for the game to take. Not while the
    /// pause menu is open: the game closes it on the way, but goes on taking the hero for paused, who could not move
    /// behind the door.
    /// </summary>
    /// <returns>Whether the game started the move, which it does not while it loads another room either.</returns>
    private bool MoveOnTrip(HeroController hero, string room, string door) {
        if (global::GameManager.instance.IsGamePaused()) {
            return false;
        }

        _heroHold.LetGo();
        return CoopSave.BeginMove(hero, new global::GameManager.SceneLoadInfo {
            SceneName = room,
            EntryGateName = door,
            WaitForSceneTransitionCameraFade = true
        });
    }

    /// <summary>
    /// Makes the door that the local player comes in by ready for one who only watches, as its room loads. The state
    /// machine that it tells of a player who comes in is left out: it is what begins a round out at sea, and has the
    /// character talk on the shore. Out at sea the screen stays black, as that state machine has the door leave it, and
    /// on the shore the door is put where the player stood.
    /// </summary>
    private static void PrepareDoor(SeaTrip trip, Scene room) {
        var isBack = trip.Stage == TripStage.GoingBack;
        if (ScenePath.Find(isBack ? ShoreDoorName : SeaDoorName, room.name) is not { } found ||
            !found.TryGetComponent<TransitionPoint>(out var door)) {
            return;
        }

        door.customEntryFSM = null;
        if (isBack) {
            door.customFade = false;
            door.transform.SetPosition2D(trip.StoodAt);
            door.alwaysEnterRight = trip.FacedRight;
            door.alwaysEnterLeft = !trip.FacedRight;
        }
    }
}
