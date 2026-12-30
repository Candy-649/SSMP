using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Animation.Effects;
using SSMP.Animation.Effects.Tools;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// Co-op rules for the games that each player plays on their own: the three games of the festival, where the fleas
/// that fly about are hit or dodged for points, the contest of throwing pins at small targets, and the game out at sea,
/// where what leaps out of the water around a boat is hit for points.
///
/// Each player plays them in their own game (see <see cref="PersonalPlaces"/>): every game runs its own round for its
/// own player, and the score, the saving and how hard it gets are all as when playing alone. Two of the festival's
/// games were played with the same fleas, which the scene host's game ran, until the user had every game played this
/// way (2026-10-22). Each player starts a round as they like. They were held until every player had said yes at the
/// same character, so that a player who had won all there was to win still had to say yes each time that their partner
/// wanted another round (the user, 12-28).
///
/// While the local player plays a round they see and hear nobody else, and a player who plays a round is seen and heard
/// by nobody but those who watch them (see <see cref="UpdateHiding"/>): what they play with is in their own game only,
/// so anyone else would see them jump at nothing. A player who plays none is asked whether to watch (see
/// <see cref="Offer"/>), and is then shown the round of one of them as its player sees it (see
/// <see cref="MinigameMirror"/>), going on to another with left and right or when that round ends, until nobody plays
/// any more or they stop watching with the jump button. A round out at sea is watched there: they are taken out to it
/// and back (see <see cref="SeaTrip"/>).
///
/// The games tell each other which game their player plays a round of, and the score of the round, so that each player
/// knows whom to hide and whom they can watch. The score is sent as a total rather than as single points, so a lost or
/// a repeated message cannot make it drift. They also tell each other how their player stands in the games of the
/// festival, which its score board shows and its end goes by (see <see cref="Standing"/>).
/// </summary>
internal partial class MinigameCoop {
    /// <summary>
    /// Binding flags for the private members of the game.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// A kind of game that each player plays on their own: the state machine that runs a round of it, the states in
    /// which nobody plays it, the states in which a round that is decided ends, what gives the score of a round by that
    /// state machine, if it counts one, and the variables of it with what a round puts away that is not of its own
    /// place.
    /// </summary>
    private sealed record GameKind(
        string FsmName,
        string[] IdleStateNames,
        string[] EndingStateNames,
        Func<PlayMakerFSM, Func<int>>? ScoreOf,
        params string[] PutAwayNames
    );

    /// <summary>
    /// The kinds of games that each player plays on their own. Whether the local player plays one is read from the
    /// state machine itself rather than from the events it sends, because one event name of a game is not told apart
    /// from another's in what can be read of them. A round counts as played from its start until it is decided: once it
    /// ends, its player is seen again, is no longer to be watched, and can watch another's.
    /// </summary>
    private static readonly GameKind[] GameKinds = [
        // The three games of the festival, each run by a state machine of this name on its object, which counts the
        // score of the round and saves the best one. It still has the score of the last round on the way into the next
        // one. A round that is lost takes the hero, fades out, puts the hero by the character who runs the game, saves
        // the best score and gives the hero back. The fleas that sit about the festival and the characters of its other
        // games are gone for as long as a round lasts
        new(
            "flea_game_master_control",
            ["Init", "Inactive"],
            ["Take Control", "Manual End", "End Fadeout", "Transition From Game", "Save Max", "Pass Control"],
            fsm => {
                var score = fsm.FsmVariables.FindFsmInt("Score");
                return () => fsm.ActiveStateName is "Transition To Game" or "Transitioning - Can End" ? 0 : score.Value;
            },
            "Scene Fleas", "Other Host 1", "Other Host 2"
        ),

        // The contest of throwing pins, whose state machine waits in "Inert" between rounds. A round is decided when
        // its last target is done with, or the player missed too often or stepped out
        new(
            "Pin Challenge",
            ["Init", "Inert"],
            ["Level 1 End 2", "Level 2 End", "Fail Wait", "End Pin Challenge"],
            null
        ),

        // The game out at sea, in a room of its own that the yes takes the player to and a talk after the round takes
        // them back from. A round lasts from when they come into that room until its time is up, or until they play the
        // needolin, which breaks it off. In "Pause" the room is there for one who came to watch
        new(
            "Game Control",
            ["Pause"],
            [
                "End Game", "Game End", "Wait For Range", "Take Control Dlg", "End Dialogue", "Needolin",
                "Needolin Cancel", "Award Journal Entries?", "Add Journal Entries", "Journal Msg Delay", "End",
                "Fade Out", "Reset Tools"
            ],
            _ => () => PlayerData.instance.BoatbugGameScore
        )
    ];

    /// <summary>
    /// The characters who run the games, by the name of their object and of the state machine that they talk by, with
    /// the states in which they begin to speak of a round that is over (see <see cref="Offer.AfterWords"/>). The one on
    /// the shore does as the player comes back from the game out at sea.
    /// </summary>
    private static readonly (string Name, string FsmName, string[] Words)[] Characters = [
        ("Flea Games Host NPC", "Control", ["Completed"]),
        ("Lady Bug Large", "Convo", ["Win Level Check", "Challenge Failed", "Disqualified 2"]),
        (SeaCharacterName, "Dialogue", ["Door Entry"])
    ];

    /// <summary>
    /// The state in which each of those characters waits to be talked to, and which they are back in once they are
    /// through with what they say, and with what they give for it.
    /// </summary>
    private const string RestingStateName = "Idle";

    /// <summary>
    /// How a player stands in the three games of the festival: whether they have won every one of them, and the best
    /// score of theirs in each.
    /// </summary>
    private readonly record struct Standing(bool HasWonAll, int Juggling, int Bouncing, int Dodging) {
        /// <summary>
        /// The best score in the game whose best score the player data keeps under a name.
        /// </summary>
        public int BestUnder(string name) => name switch {
            nameof(PlayerData.fleaGames_juggling_highscore) => Juggling,
            nameof(PlayerData.fleaGames_bouncing_highscore) => Bouncing,
            _ => Dodging
        };
    }

    /// <summary>
    /// The flag of a message about a member's game that says they play a round of one.
    /// </summary>
    private const ushort InGameFlag = 1;

    /// <summary>
    /// The net client, for telling the members which game the local player is in.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The data of the other players, which tells whether a member is in the local player's room.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Gets the IDs of the members of the two-player save that it was checked with, none when no co-op save is loaded.
    /// </summary>
    private readonly Func<IReadOnlyCollection<ushort>> _getMembers;

    /// <summary>
    /// The UI manager, for the line that says how to stop watching.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The picture of the round that the local player plays, for those who watch it, and of the round that the local
    /// player watches.
    /// </summary>
    private readonly MinigameMirror _mirror = new();

    /// <summary>
    /// The hooks of the games.
    /// </summary>
    private readonly HookSet _hooks = new();

    /// <summary>
    /// The games in the loaded rooms. They are looked up again after a room has loaded rather than whenever they are
    /// needed, since that looks through every state machine there is.
    /// </summary>
    private Game[] _games = [];

    /// <summary>
    /// The characters who run the games in the loaded rooms, by the number of the place that their game is played in
    /// (see <see cref="PersonalPlaces.TryFindPlace"/>), looked up along with the games.
    /// </summary>
    private readonly Dictionary<int, Transform> _characters = new();

    /// <summary>
    /// Whether a room has loaded since the games were last looked up.
    /// </summary>
    private bool _gamesStale = true;

    /// <summary>
    /// The game whose round the local player plays, as of the last frame, or null for none.
    /// </summary>
    private Game? _localGame;

    /// <summary>
    /// The game the members were last told the local player is in, by its name, or null for none.
    /// </summary>
    private string? _sentGame;

    /// <summary>
    /// The score the members were last told the local player has in <see cref="_sentGame"/>.
    /// </summary>
    private int _sentScore;

    /// <summary>
    /// The members that <see cref="_sentGame"/> and <see cref="_sentScore"/> were told to. One who comes back has
    /// forgotten them, and has another ID, so they are told as anyone who is new.
    /// </summary>
    private readonly HashSet<ushort> _sentTo = [];

    /// <summary>
    /// The number the last message about the local player's game went under. They are only sent on a change, and a
    /// lost one is sent again later, which can bring it in after a newer one: the number lets the members tell. It
    /// starts from the clock, so that it still counts up when this game is started again.
    /// </summary>
    private ulong _sentSequence = (ulong) DateTime.UtcNow.Ticks;

    /// <summary>
    /// What each member said of the game they are in, by their ID.
    /// </summary>
    private readonly Dictionary<ushort, MemberGame> _memberGames = new();

    /// <summary>
    /// How the players stand in the games of the festival, by their ID. Kept for whoever says it rather than only for
    /// the members: the game that finishes the check first says it at once, often before the other game has finished
    /// its own half, and it is only said again on a change - so a word turned away for coming that early was never
    /// heard at all, and the festival of the other player waited for it for good.
    /// </summary>
    private readonly Dictionary<ushort, Standing> _standingOf = new();

    /// <summary>
    /// What the members were last told about how the local player stands, so it is only sent on a change.
    /// </summary>
    private Standing? _sentStanding;

    /// <summary>
    /// The members that <see cref="_sentStanding"/> was told to. One who comes back has forgotten it, and has another
    /// ID, so they are told as anyone who is new: said only on a change, it never changed again once every game was won,
    /// and the festival of the partner who came back waited for it for good.
    /// </summary>
    private readonly HashSet<ushort> _sentStandingTo = [];

    public MinigameCoop(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        Func<IReadOnlyCollection<ushort>> getMembers,
        UiManager uiManager
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _getMembers = getMembers;
        _uiManager = uiManager;

        // The parts of a place are numbered as its room loads, before anything in it has moved, which every game has
        // to do alike: from here on each room is, whether or not a session is on when it loads
        PersonalPlaces.LookThroughLoaded();
    }

    /// <summary>
    /// A game that each player plays on their own, in a loaded room.
    /// </summary>
    private sealed class Game {
        /// <summary>
        /// The state machine that runs its rounds.
        /// </summary>
        public required PlayMakerFSM Fsm { get; init; }

        /// <summary>
        /// What kind of game it is.
        /// </summary>
        public required GameKind Kind { get; init; }

        /// <summary>
        /// The name of the object of its state machine, which is how the games tell each other which game.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gives the score of the round, if it counts one.
        /// </summary>
        public Func<int>? Score { get; init; }

        /// <summary>
        /// What a round puts away that is not of its own place.
        /// </summary>
        public IEnumerable<GameObject> PutAway =>
            Kind.PutAwayNames.Select(name => Fsm.FsmVariables.FindFsmGameObject(name).Value);

        /// <summary>
        /// Whether a round of it is played and not yet decided. One whose state machine has not started, as in a room
        /// where the festival is not on, is played by nobody.
        /// </summary>
        public bool IsPlayed => Fsm != null && Fsm.Fsm?.ActiveState is { } state &&
                                Array.IndexOf(Kind.IdleStateNames, state.Name) < 0 &&
                                Array.IndexOf(Kind.EndingStateNames, state.Name) < 0;
    }

    /// <summary>
    /// Whether a player is a member that the save was checked with.
    /// </summary>
    private bool IsMember(ushort playerId) => _getMembers().Contains(playerId);

    /// <summary>
    /// What a member said of the game they are in, made the first time it is asked for.
    /// </summary>
    private MemberGame GetMemberGame(ushort playerId) {
        if (!_memberGames.TryGetValue(playerId, out var member)) {
            member = new MemberGame();
            _memberGames[playerId] = member;
        }

        return member;
    }

    /// <summary>
    /// Registers the hooks of the games.
    /// </summary>
    public void RegisterHooks() {
        _hooks.Add(
            typeof(ScoreBoardUI).GetMethod("OnEnable", InstanceFlags),
            OnScoreBoardEnable,
            "the other players have no rows on the score board"
        );
        _hooks.Add(
            typeof(PlayerData).GetMethod("get_FleaGamesOutroReady", InstanceFlags),
            OnFleaGamesOutroReady,
            "the festival will end for one player"
        );
        _hooks.Add(
            typeof(ObjectPool).GetMethod(
                nameof(ObjectPool.Spawn),
                BindingFlags.Static | BindingFlags.Public,
                null,
                [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)],
                null
            ),
            new Func<ToolCopies.SpawnMethod, GameObject, Transform, Vector3, Quaternion, bool, GameObject>(OnPoolSpawn),
            "those who watch a round don't see what it lets out"
        );
        _hooks.Add(
            typeof(SurfaceWaterSplasher).GetMethod(nameof(SurfaceWaterSplasher.DoSplashIn), InstanceFlags),
            new Action<Action<SurfaceWaterSplasher>, SurfaceWaterSplasher>(OnSplashIn),
            "those who watch a round don't see what falls into the water splash"
        );
        _hooks.Add(
            typeof(SurfaceWaterSplasher).GetMethod("OnTriggerExit2D", InstanceFlags),
            new Action<Action<SurfaceWaterSplasher, Collider2D>, SurfaceWaterSplasher, Collider2D>(OnSplashOut),
            "those who watch a round don't see what leaps out of the water splash"
        );
        _hooks.Add(
            typeof(CatchingGameCatcher).GetMethod("OnTriggerEntered", InstanceFlags),
            new Action<
                Action<CatchingGameCatcher, Collider2D, GameObject>, CatchingGameCatcher, Collider2D, GameObject
            >(OnFallIntoNet),
            "those who watch a round don't hear what falls into a net"
        );
        _hooks.Add(
            typeof(AudioSource).GetMethod(nameof(AudioSource.PlayOneShot), [typeof(AudioClip), typeof(float)]),
            new Action<Action<AudioSource, AudioClip, float>, AudioSource, AudioClip, float>(OnPlayOneShot),
            "those who watch a round don't hear what it lets out"
        );

        MinigameView.Received = OnViewPiece;
        EventHooks.HeroControllerUpdate += OnHeroControllerUpdate;
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.sceneUnloaded += OnSceneUnloaded;

        // Rooms loaded while unhooked were not noticed
        _gamesStale = true;
    }

    /// <summary>
    /// Deregisters the hooks of the games, and gives back whatever the local player was held, hidden or shown for.
    /// </summary>
    public void DeregisterHooks() {
        StopWatching("this game left the session", tell: false);
        CloseWatchBox();
        _heroHold.LetGo();
        _mirror.StopSending();
        _watchers.Clear();
        ShowEverything();

        _hooks.TakeOff();

        MinigameView.Received = null;
        EventHooks.HeroControllerUpdate -= OnHeroControllerUpdate;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneUnloaded -= OnSceneUnloaded;

        _standingOf.Clear();
        _sentStanding = null;
        _sentStandingTo.Clear();

        _sentGame = null;
        _sentScore = 0;
        _sentTo.Clear();
        _memberGames.Clear();
        _localGame = null;
        _offer = Offer.Open;
        _room = -1;

        // Every way out of a session leads to the menu, also from out at sea
        _trip = null;
    }

    /// <summary>
    /// Takes which game a member plays a round of, and their score in it. The score is their total rather than a single
    /// point, and a message that was overtaken on the way is left out, so the last one that is taken says how it is.
    /// Before, the highest was kept, and a member who began another round was said to have the score of their last one
    /// until they had more (the user, 12-29). Taken from whoever says it, as how they stand is (see
    /// <see cref="_standingOf"/>): what a player said while a third one's save was being checked, when nobody is a
    /// member for a moment, was lost, and one whose round ended just then stayed hidden here until their next.
    /// </summary>
    /// <param name="player">The player who sent it.</param>
    /// <param name="update">The update.</param>
    public void OnMemberGame(ClientPlayerData player, CoopSaveUpdate update) {
        var member = GetMemberGame(player.Id);
        if (member.Sequence is { } newest && update.Sequence <= newest) {
            return;
        }

        member.Sequence = update.Sequence;
        member.Game = (update.Part & InGameFlag) != 0 ? update.ObjectPath : null;
        member.Score = (int) update.Key;
    }

    /// <summary>
    /// Tells the members which game the local player plays a round of and their score in it, whenever either changes,
    /// including when they no longer play one. A member who was not told yet, like one who came back, is told on their
    /// own.
    /// </summary>
    private void SendLocalGame(Game? local) {
        if (!_netClient.IsConnected) {
            return;
        }

        var game = local?.Name;
        var score = local?.Score?.Invoke() ?? 0;
        if (game != _sentGame || score != _sentScore) {
            _sentGame = game;
            _sentScore = score;
            _sentTo.Clear();
        }

        var part = game != null ? InGameFlag : (ushort) 0;
        foreach (var memberId in _getMembers()) {
            if (_sentTo.Add(memberId)) {
                Send(memberId, CoopSaveUpdateKind.FleaGameScore, (ulong) System.Math.Max(score, 0), part, game,
                    ++_sentSequence);
            }
        }
    }

    /// <summary>
    /// Sends something about the games to a member of the two-player save.
    /// </summary>
    /// <param name="memberId">The ID of the member.</param>
    /// <param name="kind">What is being told.</param>
    /// <param name="key">The running count it carries, if any.</param>
    /// <param name="part">The flags it carries, if any.</param>
    /// <param name="game">The game it is about, by its name, if any.</param>
    /// <param name="sequence">The number it goes under, if any.</param>
    /// <param name="scores">The scores it carries, if any.</param>
    private void Send(
        ushort memberId,
        CoopSaveUpdateKind kind,
        ulong key,
        ushort part,
        string? game = null,
        ulong sequence = 0,
        List<int>? scores = null
    ) {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.SetCoopSaveUpdate(
            new CoopSaveUpdate {
                TargetId = memberId,
                Kind = kind,
                Key = key,
                Part = part,
                ObjectPath = game ?? "",
                Sequence = sequence,
                Amounts = scores ?? []
            }
        );
    }

    /// <summary>
    /// Gets the game whose round the local player plays, or null when they play none.
    /// </summary>
    private Game? GetLocalGame() {
        RefreshGames();

        foreach (var game in _games) {
            if (game.IsPlayed) {
                return game;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds a game of the loaded rooms by its name.
    /// </summary>
    private Game? FindGame(string name) {
        RefreshGames();

        foreach (var game in _games) {
            if (game.Name == name && game.Fsm != null) {
                return game;
            }
        }

        return null;
    }

    /// <summary>
    /// Looks the games up again if a room has loaded since they were last looked up.
    /// </summary>
    private void RefreshGames() {
        if (!_gamesStale) {
            return;
        }

        _gamesStale = false;
        _characters.Clear();
        _seaCharacter = null;
        var games = new List<Game>();
        foreach (var fsm in RoomParts.All<PlayMakerFSM>()) {
            if (fsm.Fsm == null) {
                continue;
            }

            NoteCharacter(fsm);
            foreach (var kind in GameKinds) {
                if (fsm.Fsm.Name != kind.FsmName) {
                    continue;
                }

                games.Add(new Game {
                    Fsm = fsm,
                    Kind = kind,
                    Name = fsm.gameObject.name,
                    Score = kind.ScoreOf?.Invoke(fsm)
                });
            }
        }

        _games = games.ToArray();
    }

    /// <summary>
    /// Takes note of a character who runs a game, if a state machine is the one that they talk by, and of when they
    /// speak of a round that is over (see <see cref="Characters"/>).
    /// </summary>
    private void NoteCharacter(PlayMakerFSM fsm) {
        foreach (var (name, fsmName, words) in Characters) {
            if (fsm.gameObject.name != name || fsm.Fsm.Name != fsmName) {
                continue;
            }

            if (name == SeaCharacterName) {
                _seaCharacter = fsm.gameObject;
            } else if (PersonalPlaces.TryFindPlace(fsm.gameObject, out var place)) {
                _characters[place] = fsm.transform;
            } else {
                continue;
            }

            foreach (var stateName in words) {
                if (fsm.GetState(stateName).Actions[0] is not Util.InvokeMethod) {
                    fsm.InsertMethod(stateName, 0, () => {
                        _offer = Offer.AfterWords;
                        _speaker = fsm;
                    });
                }
            }
        }
    }

    /// <summary>
    /// Callback for a room having loaded, after which the games are looked up again. The door that a player who is
    /// taken out to sea or back comes in by is made ready for them, before they do.
    /// </summary>
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        _gamesStale = true;
        if (_trip is { } trip) {
            PrepareDoor(trip, scene);
        }
    }

    /// <summary>
    /// Callback for a room having gone, which ends watching a round in it, so that the camera that was held still for
    /// it is let go: a player who quits to the menu while they watch would otherwise find it held in their next game.
    /// </summary>
    private void OnSceneUnloaded(Scene scene) {
        if (_watchedId != null && _mirror.IsViewingIn(scene)) {
            StopWatching("the room was left");
        }
    }

    /// <summary>
    /// Forgets a round that the local player left before the character who runs the game was through with speaking of
    /// it, and that they wanted to watch none elsewhere, once they are in another room.
    /// </summary>
    private void NoteRoom() {
        var room = SceneManager.GetActiveScene().handle;
        if (room == _room) {
            return;
        }

        _room = room;
        _wantsNoneElsewhere = false;
        if (_offer == Offer.AtWords || _offer == Offer.AfterWords && _speaker == null) {
            _offer = Offer.Open;
        }
    }

    /// <summary>
    /// Takes how a player stands in the games of the festival, which counts once they are a member.
    /// </summary>
    /// <param name="player">The player who sent it.</param>
    /// <param name="update">The update.</param>
    public void OnMemberStanding(ClientPlayerData player, CoopSaveUpdate update) {
        if (update.Amounts is not [var juggling, var bouncing, var dodging]) {
            return;
        }

        var standing = new Standing(update.Part != 0, juggling, bouncing, dodging);
        _standingOf[player.Id] = standing;
        Logger.Info($"{player.Username} stands in the games of the festival with {standing}");
    }

    /// <summary>
    /// Hook for whether the local player has won every game of the festival. What follows the festival is one
    /// thing that happens to all the players at once, in a place they are all standing in, and it can only happen
    /// once, so it waits until every one of them has earned it. Each still wins their games on their own.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The player data.</param>
    /// <returns>Whether the festival may move on.</returns>
    private bool OnFleaGamesOutroReady(Func<PlayerData, bool> orig, PlayerData self) {
        var ready = orig(self);
        if (!ready) {
            return false;
        }

        foreach (var memberId in _getMembers()) {
            if (!_standingOf.TryGetValue(memberId, out var standing) || !standing.HasWonAll) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Everything about the games that is done every frame: telling the members which game the local player is in,
    /// sending the picture of their round to those who watch it, asking about and keeping up watching another player's
    /// round, hiding who should not be seen, and telling the members how the local player stands in the games of the
    /// festival.
    /// </summary>
    /// <param name="hero">The hero controller that updated.</param>
    private void OnHeroControllerUpdate(HeroController hero) {
        var members = _getMembers();
        if (members.Count == 0) {
            if (_watchedId != null || _localGame != null || _othersHidden.Any) {
                StopWatching("no other member is left", tell: false);
                _localGame = null;
                _mirror.StopSending();
                _mirror.ForgetThrown();
                _watchers.Clear();
                ShowEverything();
            }

            if (_trip is { } trip) {
                UpdateTrip(hero, trip);
            }

            return;
        }

        NoteRoom();
        var local = GetLocalGame();
        if (local != _localGame) {
            Logger.Info(local != null
                ? $"The local player began a round of '{local.Name}'"
                : $"The local player's round of '{_localGame?.Name}' is over");
            _localGame = local;
        }

        if (local != null) {
            _offer = Offer.AtWords;
        }

        SendLocalGame(local);
        UpdateWatchers(local);
        UpdateWatching(hero, local);
        UpdateHiding(hero, local);
        SendStanding(members);
    }

    /// <summary>
    /// Tells the members how the local player stands in the games of the festival, whenever that changes. Whether they
    /// have won every one is read from the three games one by one rather than from the answer above, which this game's
    /// own hook has already changed.
    /// </summary>
    private void SendStanding(IReadOnlyCollection<ushort> members) {
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return;
        }

        var standing = new Standing(
            playerData.FleaGamesIsJugglingChampion &&
            playerData.FleaGamesIsBouncingChampion &&
            playerData.FleaGamesIsDodgingChampion,
            playerData.fleaGames_juggling_highscore,
            playerData.fleaGames_bouncing_highscore,
            playerData.fleaGames_dodging_highscore
        );
        if (_sentStanding != standing) {
            _sentStanding = standing;
            _sentStandingTo.Clear();
        }

        foreach (var memberId in members) {
            if (_sentStandingTo.Add(memberId)) {
                Send(
                    memberId, CoopSaveUpdateKind.FleaGamesStanding, 0, (ushort) (standing.HasWonAll ? 1 : 0),
                    scores: [standing.Juggling, standing.Bouncing, standing.Dodging]
                );
            }
        }
    }

    /// <summary>
    /// Hook for the score board appearing, on which each member has a row in the column of every game, as the local
    /// player does, with their name and their best score. The board sorts the rows that it finds by their scores.
    ///
    /// Before, a member had one row, in the first column, for whichever game they played last and what they scored in
    /// it, and that went into the row of the local player instead of their own, which kept the number that it was made
    /// with. Both were called Hornet (a picture of 12-28: 0 above the 4 of a character, and 5 below it).
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The score board.</param>
    private void OnScoreBoardEnable(Action<ScoreBoardUI> orig, ScoreBoardUI self) {
        try {
            foreach (var own in self.GetComponentsInChildren<ScoreBoardUIBadgeHero>(true)) {
                foreach (var memberId in _getMembers()) {
                    var row = own.transform.parent.GetComponentsInChildren<MemberScoreBadge>(true)
                        .FirstOrDefault(badge => badge.MemberId == memberId) ?? AddMemberRow(own, memberId);
                    if (_playerData.TryGetValue(memberId, out var player)) {
                        row.NameText.text = player.Username;
                    }
                }
            }
        } catch (Exception e) {
            PartSteps.Tell("give the other players rows on the score board", e);
        }

        orig(self);
        self.StartCoroutine(FitColumns(self));
    }

    /// <summary>
    /// Gives a member a row in a column of a score board, made from the row of the local player so that it matches the
    /// others. It shows while they are a member, once the game of the column was played, as that row does.
    /// </summary>
    /// <param name="own">The badge of the row of the local player in that column.</param>
    /// <param name="memberId">The ID of the member.</param>
    private MemberScoreBadge AddMemberRow(ScoreBoardUIBadgeHero own, ushort memberId) {
        var row = Object.Instantiate(own.gameObject, own.transform.parent);
        row.name = $"SSMP Score {memberId}";
        row.SetActive(false);

        // The copy is the local player's row until its own badge is taken off it, which alone knows the text of this
        // row that the score is drawn into
        var copied = row.GetComponent<ScoreBoardUIBadgeHero>();
        var badge = row.AddComponent<MemberScoreBadge>();
        badge.scoreText = copied.scoreText;
        Object.DestroyImmediate(copied);

        // The name is a text of the game's, which would put its own words there again. A name longer than the place
        // for it is cut short, as the score is right below
        var gameText = row.GetComponentInChildren<SetTextMeshProGameText>(true);
        badge.NameText = gameText.GetComponent<TMP_Text>();
        badge.NameText.enableWordWrapping = false;
        badge.NameText.OverflowMode = TextOverflowModes.Ellipsis;
        Object.DestroyImmediate(gameText);

        badge.MemberId = memberId;
        badge.GetScore = () =>
            _standingOf.TryGetValue(memberId, out var standing) ? standing.BestUnder(own.scoreInt) : 0;
        badge.IsShown = () => own.IsVisible && IsMember(memberId);
        return badge;
    }

    /// <summary>
    /// Makes a column of a score board that has more rows than its own smaller, so that it still ends above what is
    /// drawn below it, with its top where it was. Its own are one for each character, of whom one is on it only later
    /// on, and one for the local player. Done a frame after the board appears, as that character takes their row off
    /// only as it starts.
    /// </summary>
    private static IEnumerator FitColumns(ScoreBoardUI board) {
        yield return null;

        foreach (var column in board.columns) {
            var rows = column.GetComponentsInChildren<ScoreBoardUIBadgeBase>(true);
            var ownRows = rows.Count(row => row is not MemberScoreBadge);
            var shownRows = rows.Count(row => row.gameObject.activeSelf);
            var size = Mathf.Min(1f, (float) ownRows / shownRows);
            var area = (RectTransform) column;
            area.anchoredPosition += Vector2.up * (area.rect.height / 2f * (area.localScale.y - size));
            area.localScale = new Vector3(size, size, 1f);
        }
    }
}

/// <summary>
/// A row of the score board of the festival that shows the best score of a member in the game of its column. The board
/// asks every row it finds for its score and puts them in order, so this one ranks itself against the local player and
/// the characters already on the board without any of them being touched.
/// </summary>
internal class MemberScoreBadge : ScoreBoardUIBadgeBase {
    /// <summary>
    /// The ID of the member whose row it is.
    /// </summary>
    public ushort MemberId { get; set; }

    /// <summary>
    /// The text of the row that says whose it is.
    /// </summary>
    public TMP_Text NameText { get; set; } = null!;

    /// <summary>
    /// Gets the best score of the member.
    /// </summary>
    public Func<int>? GetScore { get; set; }

    /// <summary>
    /// Gets whether the row is shown.
    /// </summary>
    public Func<bool>? IsShown { get; set; }

    /// <inheritdoc />
    public override int Score => GetScore?.Invoke() ?? 0;

    /// <inheritdoc />
    public override bool IsVisible => IsShown?.Invoke() ?? false;
}

/// <summary>
/// What a member of the two-player save said of the game they play a round of.
/// </summary>
internal sealed class MemberGame {
    /// <summary>
    /// The number of the newest message about it so far, or null before the first.
    /// </summary>
    public ulong? Sequence { get; set; }

    /// <summary>
    /// The game they play a round of, by its name, or null when they play none.
    /// </summary>
    public string? Game { get; set; }

    /// <summary>
    /// Their score in the round being played.
    /// </summary>
    public int Score { get; set; }
}
