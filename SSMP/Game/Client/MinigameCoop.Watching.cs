using System;
using System.Collections.Generic;
using GlobalEnums;
using HutongGames.PlayMaker;
using SSMP.Animation.Effects.Tools;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Watching the round of another player, and being watched. A player is asked in the game's own box whether to watch
/// (the user, 2026-10-22) as they stand by with nothing to do while another one plays, or while another one still plays
/// as their own round is over and the character who runs the game is through with speaking of it (the user, 12-29).
/// Watching holds their hero still and hides it, puts their camera where the camera of the player who plays is, and
/// shows them that round as its player sees it (see <see cref="MinigameMirror"/>).
///
/// With more players than two (the user, 2026-10-22 to this): left and right go from one player who still plays to the
/// next, in the order of their IDs, and once the round of the watched player is over, the next one who still plays is
/// watched. Watching ends when nobody plays any more, or when the player presses jump. The line that says whom they
/// watch is at the bottom of the screen, as the user asked. The game of a player who plays sends the picture only while
/// somebody watches.
///
/// A round out at sea, in a room of its own, is watched there, to which its watcher is taken and back (see
/// <see cref="SeaTrip"/>).
/// </summary>
internal partial class MinigameCoop {
    /// <summary>
    /// How often the line that says who is watched is written again, in seconds, for the score in it.
    /// </summary>
    private const float WatchLineEvery = 0.25f;

    /// <summary>
    /// The members who watch the round that the local player plays, each with the game they said they watch.
    /// </summary>
    private readonly Dictionary<ushort, string> _watchers = new();

    /// <summary>
    /// The watchers who no longer watch the local player's round, kept to be filled again.
    /// </summary>
    private readonly List<ushort> _goneWatchers = [];

    /// <summary>
    /// The members who play a round that the local player can watch from this room, in the order of their IDs, kept to
    /// be filled again (see <see cref="FindWatchable"/>).
    /// </summary>
    private readonly List<ushort> _watchable = [];

    /// <summary>
    /// Sends a piece of the picture of the local player's round, made once.
    /// </summary>
    private Action<byte[]>? _sendViewPiece;

    /// <summary>
    /// The member whose round the local player watches, or null while they watch none.
    /// </summary>
    private ushort? _watchedId;

    /// <summary>
    /// The game that the watched member plays, by its name.
    /// </summary>
    private string? _watchedGame;

    /// <summary>
    /// The name of the watched member, for the line and the log.
    /// </summary>
    private string _watchedName = "";

    /// <summary>
    /// What is off here for as long as the round is watched, as it is in the game of its player: what the round puts
    /// away that is not of its own place. Some of the fleas that sit about the festival swim beside one of its games,
    /// and their splashes were seen in the middle of the round.
    /// </summary>
    private readonly List<GameObject> _putAway = [];

    /// <summary>
    /// Whether the jump button was up since watching began. The press that said yes in the box can be the jump button
    /// too, and must not stop watching in the same moment.
    /// </summary>
    private bool _jumpUpSinceWatching;

    /// <summary>
    /// When the line that says who is watched is written again, in unscaled time.
    /// </summary>
    private float _watchLineAt;

    /// <summary>
    /// What the line that says who is watched said last: whom, their score, where they are among those who play, and
    /// how many play. Null when it has to be written anew.
    /// </summary>
    private (ushort Id, int Score, int Index, int Playing)? _watchLineSaid;

    /// <summary>
    /// Holds the hero still and out of harm's way for watching, and for the box that asks about it.
    /// </summary>
    private readonly HeroHold _heroHold = new(isSafe: true);

    /// <summary>
    /// Whether the camera was held still for watching.
    /// </summary>
    private bool _cameraHeld;

    /// <summary>
    /// The box that asks whether to watch, while it is open, or null.
    /// </summary>
    private object? _watchBox;

    /// <summary>
    /// What the box held as its yes once it opened, which tells whether it is still the box that asks.
    /// </summary>
    private object? _watchBoxYes;

    /// <summary>
    /// How it stands with the question whether to watch, which the local player is asked.
    /// </summary>
    private enum Offer {
        /// <summary>
        /// They are asked as they stand by with nothing to do while another member plays a round beside them (see
        /// <see cref="IsBesideRound"/>). They do once they were idle for as long as the game waits before it takes a
        /// player who holds up or down for one who wants to look around: a hero is idle for a moment too as they land
        /// on their way past, and one who ran to another game was asked there (the user, 12-29).
        /// </summary>
        Open,

        /// <summary>
        /// They play one, or it is over and the character who runs the game has yet to speak of it. The game takes the
        /// hero only a moment after a round is decided, so one who stood on the ground just then would be asked at
        /// once, and have the character speak over what they watch (the user, 12-28).
        /// </summary>
        AtWords,

        /// <summary>
        /// The character speaks of their round. They are asked as soon as that is over, also about a round elsewhere in
        /// the room.
        ///
        /// Before, the character waited with those words until the player was asked and through watching, and they were
        /// asked only on the ground: one whose round ended in the water counted as in the air until they were given
        /// back, so that they stood there held until nobody played any more (the user, 12-29).
        /// </summary>
        AfterWords,

        /// <summary>
        /// They did not want to watch, or no longer. They are asked again only after another round of their own.
        /// </summary>
        Declined
    }

    /// <summary>
    /// How it stands with the question whether to watch.
    /// </summary>
    private Offer _offer;

    /// <summary>
    /// The character who speaks, or spoke last, of a round of the local player.
    /// </summary>
    private PlayMakerFSM? _speaker;

    /// <summary>
    /// Whether the round that the local player was last asked about is elsewhere in the room, rather than beside them.
    /// </summary>
    private bool _askedElsewhere;

    /// <summary>
    /// Whether the local player did not want to watch a round elsewhere in this room, or no longer. They are not asked
    /// about one again here: one who plays another game over and over was asked after each round of theirs, and stopped
    /// watching at once each time (the user, 12-29).
    /// </summary>
    private bool _wantsNoneElsewhere;

    /// <summary>
    /// Since when the local player has stood by with nothing to do, or null while they don't.
    /// </summary>
    private float? _idleSince;

    /// <summary>
    /// The handle of the room the local player was last seen in, or -1.
    /// </summary>
    private int _room = -1;

    /// <summary>
    /// Takes whether a member watches the round that the local player plays, from whoever says it, as which game they
    /// play is (see <see cref="OnMemberGame"/>).
    /// </summary>
    /// <param name="player">The player who sent it.</param>
    /// <param name="update">The update.</param>
    public void OnMemberWatch(ClientPlayerData player, CoopSaveUpdate update) {
        if (update.Part != 0) {
            _watchers[player.Id] = update.ObjectPath;

            // A player who just began to watch sees the whole round at once rather than its pieces as they change
            _mirror.SendWholeSoon();
            Logger.Info($"{player.Username} watches the local player's round of '{update.ObjectPath}'");
        } else if (_watchers.Remove(player.Id)) {
            Logger.Info($"{player.Username} stopped watching the local player's round");
        }
    }

    /// <summary>
    /// Takes a piece of the picture of another player's round.
    /// </summary>
    private void OnViewPiece(GameObject playerObject, byte[] piece) {
        _mirror.Take(playerObject, piece);
    }

    /// <summary>
    /// What lets something out now by code of its own rather than by a state machine: what goes into the water or comes
    /// out of it, or what catches things in nets; or null.
    /// </summary>
    private Component? _lettingOut;

    /// <summary>
    /// What the round let out last, if it is there to play a sound, which the game has it do right after.
    /// </summary>
    private AudioSource? _sounding;

    /// <summary>
    /// Hook for something coming out of the pools of the game, which is shown with the round of the local player to
    /// those who watch it if it is of the round: if a state machine of the round's place, or of something that came out
    /// there itself, lets it out, like what is thrown at the player, or if the game does at such a thing, as it is
    /// struck or splashes.
    /// </summary>
    private GameObject OnPoolSpawn(
        ToolCopies.SpawnMethod orig,
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    ) {
        var thing = orig(prefab, parent, position, rotation, stealActiveSpawned);
        if (_localGame == null || thing == null) {
            return thing!;
        }

        // The same thing comes out again and again, for one and then for another
        _sounding = null;
        try {
            if (IsOfRound(FsmExecutionStack.ExecutingFsm?.GameObject)) {
                _mirror.AddThrown(thing, prefab);
            } else if (IsOfRound(CoopHits.Struck?.gameObject) || IsOfRound(_lettingOut?.gameObject)) {
                _mirror.AddLetOut(thing, prefab);
            } else {
                return thing;
            }

            thing.TryGetComponent(out _sounding);
        } catch (Exception e) {
            PartSteps.Tell("take note of what a round lets out", e);
        }

        return thing;

        // Of what is kept in no room, only what the round let out itself. Out at sea all of it is the player's own (see
        // PersonalPlaces.Rooms), the hero with it, and what the hero lets out comes to who watches with their moves
        bool IsOfRound(GameObject? one) =>
            one != null && (_mirror.IsThrown(one.transform) ||
                            PersonalPlaces.Contains(one) && !PersonalPlaces.IsKeptInNoRoom(one));
    }

    /// <summary>
    /// Hook for anything playing a sound once, which those who watch the round of the local player hear if it is of
    /// the round.
    /// </summary>
    private void OnPlayOneShot(
        Action<AudioSource, AudioClip, float> orig,
        AudioSource self,
        AudioClip clip,
        float volumeScale
    ) {
        orig(self, clip, volumeScale);
        if (!_mirror.IsSending || clip == null || self != _sounding && !_mirror.IsHeardIn(self)) {
            return;
        }

        try {
            _mirror.SendSound(self, clip, self.volume * volumeScale, _sendViewPiece!);
        } catch (Exception e) {
            PartSteps.Tell("tell of a sound of a round", e);
        }
    }

    /// <summary>
    /// Hook for something falling into the water, which has its splash known as its own.
    /// </summary>
    private void OnSplashIn(Action<SurfaceWaterSplasher> orig, SurfaceWaterSplasher self) {
        _lettingOut = self;
        try {
            orig(self);
        } finally {
            _lettingOut = null;
        }
    }

    /// <summary>
    /// Hook for something falling into a net, which has the sounds of the net and of the score known as its own.
    /// </summary>
    private void OnFallIntoNet(
        Action<CatchingGameCatcher, Collider2D, GameObject> orig,
        CatchingGameCatcher self,
        Collider2D what,
        GameObject sender
    ) {
        _lettingOut = self;
        try {
            orig(self, what, sender);
        } finally {
            _lettingOut = null;
        }
    }

    /// <summary>
    /// Hook for something coming out of the water, which has its splash known as its own.
    /// </summary>
    private void OnSplashOut(
        Action<SurfaceWaterSplasher, Collider2D> orig,
        SurfaceWaterSplasher self,
        Collider2D water
    ) {
        _lettingOut = self;
        try {
            orig(self, water);
        } finally {
            _lettingOut = null;
        }
    }

    /// <summary>
    /// Sends the picture of the local player's round while members in the room watch it, and forgets the watchers who
    /// are gone or watch another round. One who was taken out to sea can say that they watch before this game has heard
    /// that they came into the room.
    /// </summary>
    private void UpdateWatchers(Game? local) {
        var anyHere = false;
        if (_watchers.Count > 0) {
            _goneWatchers.Clear();
            foreach (var pair in _watchers) {
                if (local == null || pair.Value != local.Name || !_playerData.TryGetValue(pair.Key, out var player)) {
                    _goneWatchers.Add(pair.Key);
                } else {
                    anyHere |= player.IsInLocalScene;
                }
            }

            foreach (var id in _goneWatchers) {
                _watchers.Remove(id);
            }
        }

        if (local == null) {
            _mirror.ForgetThrown();
        }

        if (local == null || !anyHere) {
            if (_mirror.IsSending) {
                _mirror.StopSending();
            }

            return;
        }

        if (!PersonalPlaces.TryFindPlace(local.Fsm.gameObject, out var place)) {
            return;
        }

        var controller = GetCameraController();
        var camera = controller != null ? (Vector2) controller.transform.position : Vector2.zero;
        _mirror.Send(local.Fsm.gameObject.scene, place, camera, _sendViewPiece ??= SendViewPiece);
    }

    /// <summary>
    /// Sends a piece of the picture of the local player's round to the players in the room.
    /// </summary>
    private void SendViewPiece(byte[] piece) {
        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(SSMP.Animation.AnimationClip.MinigameView, 0, piece);
        }
    }

    /// <summary>
    /// Keeps up watching another player's round, or else waits for the answer of the box that asks about it, or else
    /// asks about it when the time comes. One who is taken out to sea for it watches there (see
    /// <see cref="UpdateTrip"/>).
    /// </summary>
    private void UpdateWatching(HeroController hero, Game? local) {
        if (_trip is { } trip) {
            UpdateTrip(hero, trip);
            return;
        }

        if (_watchedId is { } watched) {
            KeepWatching(hero, watched);
            return;
        }

        if (_watchBox != null) {
            CheckWatchBox();
            return;
        }

        OfferToWatch(hero, local);
    }

    /// <summary>
    /// Fills <see cref="_watchable"/> with the members who play a round in this room, or one out at sea while the
    /// character who takes players out there is in this room, in the order of their IDs.
    /// </summary>
    private void FindWatchable() {
        _watchable.Clear();
        foreach (var pair in _memberGames) {
            if (pair.Value.Game is { } game && IsMember(pair.Key) &&
                _playerData.TryGetValue(pair.Key, out var player) &&
                (player.IsInLocalScene && player.PlayerObject != null && FindGame(game) is { } own &&
                 PersonalPlaces.TryFindPlace(own.Fsm.gameObject, out _) ||
                 game == SeaGameName && _seaCharacter != null && _seaCharacter.activeInHierarchy)) {
                _watchable.Add(pair.Key);
            }
        }

        _watchable.Sort();
    }

    /// <summary>
    /// Asks the local player whether to watch when it is time to (see <see cref="Offer"/>) and another member plays a
    /// round, with no other box or dialogue up.
    /// </summary>
    private void OfferToWatch(HeroController hero, Game? local) {
        if (local != null || _offer is Offer.AtWords or Offer.Declined || !hero.CanInteract() ||
            HeroHold.IsTakenByGame(hero)) {
            _idleSince = null;
            return;
        }

        var isAfterWords = _offer == Offer.AfterWords;
        if (isAfterWords) {
            if (_speaker!.ActiveStateName != RestingStateName) {
                return;
            }
        } else if (hero.hero_state != ActorStates.idle) {
            _idleSince = null;
            return;
        } else {
            _idleSince ??= Time.time;
            if (Time.time - _idleSince < hero.LOOK_DELAY) {
                return;
            }
        }

        FindWatchable();
        var first = _watchable.FindIndex(IsBesideRound);
        if (first < 0 && isAfterWords && !_wantsNoneElsewhere && _watchable.Count > 0) {
            first = 0;
        }

        // Whether a box or dialogue is up is read last: reading it makes garbage, and this runs every frame
        if (first < 0) {
            _offer = Offer.Open;
        } else if (!CoopSave.IsDialogueOrBoxBusy()) {
            AskToWatch(hero, _watchable[first], _watchable.Count);
        }
    }

    /// <summary>
    /// Whether the local player is where one of <see cref="_watchable"/> plays: where that member would be seen, if
    /// they were not hidden, or the character who runs their game, as one of the festival's takes its player out to a
    /// raft that is out of sight from there, and another takes them out to sea.
    /// </summary>
    private bool IsBesideRound(ushort id) {
        if (!_playerData[id].IsInLocalScene) {
            return CameraInfoCache.IsWithinBounds(_seaCharacter!.transform.position, Vector2.zero);
        }

        return CameraInfoCache.IsWithinBounds(_playerData[id].PlayerObject!.transform.position, Vector2.zero) ||
               PersonalPlaces.TryFindPlace(FindGame(_memberGames[id].Game!)!.Fsm.gameObject, out var place) &&
               _characters.TryGetValue(place, out var character) &&
               CameraInfoCache.IsWithinBounds(character.position, Vector2.zero);
    }

    /// <summary>
    /// Asks the local player in the game's own box whether to watch, with their hero held still. Unless they say yes,
    /// they are not asked again until they have played another round.
    /// </summary>
    /// <param name="hero">The hero.</param>
    /// <param name="first">The member who is watched first, whom the box names.</param>
    /// <param name="playing">How many members play a round that can be watched.</param>
    private void AskToWatch(HeroController hero, ushort first, int playing) {
        _askedElsewhere = !IsBesideRound(first);
        _offer = Offer.Declined;
        _idleSince = null;
        _heroHold.Take(hero);

        var shown = new object();
        _watchBox = shown;

        // Only the box that is still asking may answer: one that is only finishing its closing animation must not
        void Answer(bool yes) {
            if (!ReferenceEquals(_watchBox, shown)) {
                return;
            }

            _watchBox = null;
            _watchBoxYes = null;
            if (yes) {
                _offer = Offer.Open;
                if (StartWatching(first)) {
                    return;
                }
            } else {
                Decline();
                Logger.Info("The local player chose not to watch");
            }

            _heroHold.LetGo();
        }

        var name = _playerData.TryGetValue(first, out var player) ? player.Username : "";
        CoopSave.AskInBox(
            () => Answer(true),
            () => Answer(false),
            playing > 1
                ? Lang.Pick($"{name} and {playing - 1} more are playing. Watch?", $"{name} 等 {playing} 人在玩。要观战吗？")
                : Lang.Pick($"{name} is playing. Watch?", $"{name} 在玩。要观战吗？")
        );

        // The box sets its yes as it opens. Without one, the game had no box to open, or which box is on screen can't
        // be told, and nothing would ever answer it: the hero would stay held for good
        _watchBoxYes = CoopSave.GetItemBoxYes();
        if (_watchBoxYes == null) {
            _watchBox = null;
            _heroHold.LetGo();
            Logger.Warn("Could not ask the local player whether to watch: the game's box did not open");
            return;
        }

        Logger.Info($"Asked the local player whether to watch the round of {name}, one of {playing} who play");
    }

    /// <summary>
    /// Takes that the local player does not want to watch, or no longer (see <see cref="Offer.Declined"/>).
    /// </summary>
    private void Decline() {
        _offer = Offer.Declined;
        _wantsNoneElsewhere |= _askedElsewhere;
    }

    /// <summary>
    /// Gives up on the box that asks whether to watch if something else took its place, which never answers it, once
    /// nothing is on screen any more. The hero would otherwise stay held for good.
    /// </summary>
    private void CheckWatchBox() {
        if (_watchBoxYes == null || ReferenceEquals(CoopSave.GetItemBoxYes(), _watchBoxYes) ||
            CoopSave.IsDialogueOrBoxBusy()) {
            return;
        }

        Logger.Info("The box that asked whether to watch went away without an answer");
        _watchBox = null;
        _watchBoxYes = null;
        _heroHold.LetGo();
    }

    /// <summary>
    /// Closes the box that asks whether to watch, if it is still open, for a game that leaves the session: its answer
    /// would do nothing any more.
    /// </summary>
    private void CloseWatchBox() {
        var stillAsking = _watchBox != null && _watchBoxYes != null &&
                          ReferenceEquals(CoopSave.GetItemBoxYes(), _watchBoxYes);
        _watchBox = null;
        _watchBoxYes = null;
        if (stillAsking) {
            DialogueYesNoBox.ForceClose();
        }
    }

    /// <summary>
    /// Starts watching the rounds of the members who play one: the member the box named, or the first one who still
    /// plays if that one is done already. For a round out at sea the local player sets out there first.
    /// </summary>
    /// <returns>Whether watching started, or the way there.</returns>
    private bool StartWatching(ushort first) {
        FindWatchable();
        if (_watchable.Count == 0) {
            Logger.Info("The rounds that the local player chose to watch were over already");
            return false;
        }

        var id = _watchable.Contains(first) ? first : _watchable[0];
        if (!_playerData[id].IsInLocalScene) {
            BeginTrip(HeroController.instance, id);
            return true;
        }

        if (!Watch(id)) {
            return false;
        }

        _jumpUpSinceWatching = false;
        HoldCamera();
        return true;
    }

    /// <summary>
    /// Begins to take the picture of a member's round, and tells them.
    /// </summary>
    /// <returns>Whether this game has the place of their round.</returns>
    private bool Watch(ushort id) {
        if (!_playerData.TryGetValue(id, out var player) || player.PlayerObject is not { } character ||
            character == null || !_memberGames.TryGetValue(id, out var member) || member.Game is not { } game ||
            FindGame(game) is not { } own || !PersonalPlaces.TryFindPlace(own.Fsm.gameObject, out var place) ||
            !_mirror.StartViewing(character, own.Fsm.gameObject.scene, place)) {
            Logger.Warn($"Could not find the round of member {id} in this room to watch it");
            return false;
        }

        _watchedId = id;
        _watchedGame = game;
        _watchedName = player.Username;
        _watchLineAt = 0f;
        _watchLineSaid = null;
        foreach (var thing in own.PutAway) {
            if (thing.activeSelf) {
                thing.SetActive(false);
                _putAway.Add(thing);
            }
        }

        Send(id, CoopSaveUpdateKind.MinigameWatch, 0, 1, game);
        Logger.Info($"Watching the round of '{game}' that {player.Username} plays");
        return true;
    }

    /// <summary>
    /// Keeps the picture, the camera and the line of the watched round up. Left and right go to another member who
    /// plays, and so does the end of the watched round or the watched member leaving. Watching ends once nobody
    /// plays, the local player's hero is taken by the game, or the local player presses jump.
    /// </summary>
    private void KeepWatching(HeroController hero, ushort id) {
        if (HeroHold.IsTakenByGame(hero)) {
            FinishWatching(hero, "the game took the local player's hero");
            return;
        }

        if (_mirror.IsMismatched) {
            FinishWatching(hero, "the watched place is not the same in both games");
            return;
        }

        FindWatchable();
        if (!_memberGames.TryGetValue(id, out var member) || member.Game != _watchedGame || !_watchable.Contains(id)) {
            if (_watchable.Count == 0) {
                FinishWatching(hero, "nobody plays a round any more");
            } else {
                WatchAnother(GetNextWatchable(id, 1), $"the round of {_watchedName} is over");
            }

            return;
        }

        if (InputHandler.Instance is { } input && global::GameManager.instance is { isPaused: false } &&
            PlayerData.instance is { isInventoryOpen: false }) {
            var actions = input.inputActions;
            if (!_jumpUpSinceWatching) {
                _jumpUpSinceWatching = !actions.Jump.IsPressed;
            } else if (actions.Jump.WasPressed) {
                Decline();
                FinishWatching(hero, "the local player pressed jump");
                return;
            }

            var step = actions.Right.WasPressed ? 1 : actions.Left.WasPressed ? -1 : 0;
            if (step != 0 && _watchable.Count > 1) {
                WatchAnother(GetNextWatchable(id, step), "the local player switched");
                return;
            }
        }

        ShowRound();
        ShowWatchLine(member, id);
    }

    /// <summary>
    /// Shows the watched round as it was last told, with the camera where its player's is, and around that player the
    /// light and the dark at the edge of it that each game has around its own hero.
    /// </summary>
    private void ShowRound() {
        _mirror.UpdateView();
        if (_mirror.Camera is { } camera) {
            PlaceCamera(camera);
        }

        if (_watchedId is { } id && _playerData.TryGetValue(id, out var player) &&
            player.PlayerObject is { } character && character != null) {
            var light = HeroController.instance.heroLight;
            var at = (Vector2) character.transform.position + light.initialLocalPosition;
            light.transform.SetPosition2D(at);
            light.vignette.SetPosition2D(at);
        }
    }

    /// <summary>
    /// The member who plays next to one in the order of their IDs, going round, in a direction. One who no longer plays
    /// counts from where they were in that order. <see cref="_watchable"/> has to be filled, and not be empty.
    /// </summary>
    private ushort GetNextWatchable(ushort from, int step) {
        var count = _watchable.Count;
        var at = _watchable.IndexOf(from);
        if (at >= 0) {
            return _watchable[(at + step + count) % count];
        }

        var after = 0;
        while (after < count && _watchable[after] < from) {
            after++;
        }

        return _watchable[step > 0 ? after % count : (after - 1 + count) % count];
    }

    /// <summary>
    /// Watches the round of another member instead, with the hero and the camera still held.
    /// </summary>
    /// <param name="id">The member.</param>
    /// <param name="reason">Why, for the log.</param>
    private void WatchAnother(ushort id, string reason) {
        var before = _watchedName;
        EndView(tell: true);
        if (Watch(id)) {
            Logger.Info($"Watching {_watchedName} rather than {before}: {reason}");
            return;
        }

        LetCameraGo();
        _heroHold.LetGo();
        _uiManager.MinigamePrompt.Hide();
        Logger.Info($"Stopped watching, since no other round could be watched: {reason}");
    }

    /// <summary>
    /// Stops taking the picture of the watched round, has back what it put away, and tells its member if asked to.
    /// </summary>
    private void EndView(bool tell) {
        if (tell && _watchedId is { } id) {
            Send(id, CoopSaveUpdateKind.MinigameWatch, 0, 0, _watchedGame);
        }

        _watchedId = null;
        _watchedGame = null;
        _mirror.StopViewing();
        foreach (var thing in _putAway) {
            if (thing != null) {
                thing.SetActive(true);
            }
        }

        _putAway.Clear();
    }

    /// <summary>
    /// Ends watching of the game's own accord or the local player's: at once, or by taking them back from out at sea.
    /// </summary>
    private void FinishWatching(HeroController hero, string reason) {
        if (_trip is { } trip) {
            GoBack(hero, trip, reason);
        } else {
            StopWatching(reason);
        }
    }

    /// <summary>
    /// Stops watching: tells the watched member, takes the picture away, and gives the camera and the hero back.
    /// </summary>
    /// <param name="reason">Why, for the log.</param>
    /// <param name="tell">Whether to tell the watched member, which a game that left the session cannot.</param>
    private void StopWatching(string reason, bool tell = true) {
        if (_watchedId == null) {
            return;
        }

        EndView(tell);
        LetCameraGo();
        _heroHold.LetGo();
        _uiManager.MinigamePrompt.Hide();
        Logger.Info($"Stopped watching the round of {_watchedName}: {reason}");
    }

    /// <summary>
    /// Shows at the bottom of the screen who is watched, their score where the game counts one, and how to switch and
    /// to stop.
    /// </summary>
    private void ShowWatchLine(MemberGame member, ushort id) {
        var now = Time.unscaledTime;
        if (now < _watchLineAt) {
            return;
        }

        // Written again only when something in it changed, rather than made anew every time
        _watchLineAt = now + WatchLineEvery;
        var playing = _watchable.Count;
        var index = _watchable.IndexOf(id);
        var said = (id, member.Score, index, playing);
        if (_watchLineSaid == said) {
            return;
        }

        _watchLineSaid = said;
        var place = $"{index + 1}/{playing}";
        var scored = _watchedGame != null && FindGame(_watchedGame)?.Score != null;
        var english = (playing > 1 ? $"Watching {_watchedName} ({place})" : $"Watching {_watchedName}") +
                      (scored ? $": {member.Score}. " : ". ") +
                      (playing > 1 ? "Left or right to switch, jump to stop watching" : "Press jump to stop watching");
        var chinese = (playing > 1 ? $"正在观战 {_watchedName}（{place}）" : $"正在观战 {_watchedName}") +
                      (scored ? $"：{member.Score} 分。" : "。") +
                      (playing > 1 ? "按左右换人，按跳跃键停止观战" : "按跳跃键停止观战");
        _uiManager.MinigamePrompt.Show(Lang.Pick(english, chinese));
    }

    /// <summary>
    /// The controller of the game's camera, or null if there is none.
    /// </summary>
    private static CameraController? GetCameraController() {
        var cameras = GameCameras.instance;
        return cameras != null ? cameras.cameraController : null;
    }

    /// <summary>
    /// Holds the camera still, and the light around the hero, so that they no longer follow the hero and only go where
    /// they are put.
    /// </summary>
    private void HoldCamera() {
        var controller = GetCameraController();
        if (controller == null) {
            return;
        }

        if (controller.mode != CameraController.CameraMode.FROZEN) {
            controller.FreezeInPlace(true);
        }

        HeroController.instance.DetachHeroLight();
        _cameraHeld = true;
    }

    /// <summary>
    /// Puts the camera where the camera of the player who plays is.
    /// </summary>
    private void PlaceCamera(Vector2 at) {
        var controller = GetCameraController();
        if (controller == null) {
            return;
        }

        // Something of the room may have let go of it
        if (controller.mode != CameraController.CameraMode.FROZEN) {
            controller.FreezeInPlace(true);
            _cameraHeld = true;
        }

        controller.SnapTo(at.x, at.y);
    }

    /// <summary>
    /// Lets the camera follow the hero again, the way the game lets go of it (the CameraStopFreeze action), which also
    /// locks it back to the area of the room the hero is in, and the light around the hero.
    /// </summary>
    private void LetCameraGo() {
        if (!_cameraHeld) {
            return;
        }

        _cameraHeld = false;
        HeroController.instance.ReattachHeroLight();
        var controller = GetCameraController();
        if (controller != null && controller.mode == CameraController.CameraMode.FROZEN) {
            controller.StopFreeze(true);
        }
    }
}
