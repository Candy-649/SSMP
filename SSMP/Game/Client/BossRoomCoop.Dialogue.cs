using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using TeamCherry.Localization;
using TMProOld;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Dialogue rules for boss rooms. Dialogue of a boss only runs for the scene host, so the other players in the scene
/// are shown the same lines, and nobody waits for them: each player reads at their own pace. A fight that comes after
/// dialogue waits for every player to get to it: dialogue of a room runs for every player, so the room waits before
/// its fight until every player got there, and so does a creature that every game runs by itself after its talk.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The event that dialogue sends to its FSM when the conversation ends.
    /// </summary>
    private const string ConversationEndEventName = "CONVO_END";

    /// <summary>
    /// The longest a player is held while reading dialogue that the scene host shared, in seconds, however unread it
    /// still looks.
    ///
    /// Long enough for anyone to read one box, and no longer:
    /// a player held here has no control and no pause menu, so every second past what it takes to read is a second
    /// of a game that can only be killed. It was a minute, and a minute of that per line is not a game.
    /// </summary>
    private const float SharedDialogueReadTime = 12f;

    /// <summary>
    /// How long, in seconds, shared dialogue may take to open before it counts as ended.
    /// </summary>
    private const float DialogueOpenTime = 1f;

    /// <summary>
    /// How often, in seconds, the local player checks whether the rooms that other players wait at can still get to
    /// their fight.
    /// </summary>
    private const float FightReachCheckInterval = 1f;

    /// <summary>
    /// The field with the dialogue box of the game.
    /// </summary>
    private static readonly FieldInfo? DialogueBoxField = typeof(DialogueBox).GetField(
        "_instance",
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
    );

    /// <summary>
    /// The field with whether the dialogue box shows dialogue.
    /// </summary>
    private static readonly FieldInfo? DialogueRunningField = typeof(DialogueBox).GetField(
        "isDialogueRunning",
        InstanceFlags
    );

    /// <summary>
    /// Hooks for sharing dialogue of bosses with the other players.
    /// </summary>
    private readonly List<Hook> _startDialogueHooks = [];

    /// <summary>
    /// The dialogue of bosses that other players read, by the FSM of the boss.
    /// </summary>
    private readonly Dictionary<Fsm, SharedDialogue> _sharedDialogues = new();

    /// <summary>
    /// Whether a boss of the current scene fell into the end that each game plays for its own player
    /// (Entity.EachGamePartBegan). What a boss says from then on, each game shows its own player itself: shared as well,
    /// it came to the other player twice, the shared copy taking the dialogue box and their control from their own.
    /// </summary>
    private bool _eachGamePartBegan;

    /// <summary>
    /// Dialogue that the scene host shared, which is shown to the local player in order.
    /// </summary>
    private readonly Queue<BossRoomUpdate> _dialogueQueue = new();

    /// <summary>
    /// The players who got to the fight of each room with dialogue, by the FSM of the room.
    /// </summary>
    private readonly Dictionary<Fsm, RoomArrivals> _fightReadiness = new();

    /// <summary>
    /// Fights of rooms with dialogue that are held back until every player got to them, by the FSM of the room.
    /// </summary>
    private readonly Dictionary<Fsm, HeldFight> _heldFights = new();

    /// <summary>
    /// The bodies of creatures that fight starts which wait keep still (see HeldFight.HoldStill): how each was going
    /// as it was stopped, and how many waits keep it. One whose start both the dialogue of its room and everyone being
    /// in the room hold back, which the scene host's game does to an event of the room that another player passes on,
    /// went on down out of the world as the first of them let it go (review of 766bb64).
    /// </summary>
    private static readonly Dictionary<Rigidbody2D, (Vector2 Velocity, int Holds)> StillBodies = new();

    /// <summary>
    /// The FSMs of rooms with dialogue whose fight started, which aren't held back again.
    /// </summary>
    private readonly HashSet<Fsm> _startedFights = [];

    /// <summary>
    /// The transitions into the fight of each room with dialogue, by the FSM of the room.
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _fightTransitions = new();

    /// <summary>
    /// The FSMs that started dialogue for the local player in the current scene.
    /// </summary>
    private readonly HashSet<Fsm> _dialogueFsms = [];

    /// <summary>
    /// How many starts of dialogue are running, as newer dialogue actions may start their dialogue through older ones.
    /// </summary>
    private int _startDialogueDepth;

    /// <summary>
    /// The shared dialogue that is shown to the local player, or null.
    /// </summary>
    private BossRoomUpdate? _shownDialogue;

    /// <summary>
    /// Counts the shared dialogue that was shown, so that callbacks of an earlier conversation are ignored.
    /// </summary>
    private int _shownDialogueId;

    /// <summary>
    /// When the shared dialogue that is shown opened, in unscaled seconds.
    /// </summary>
    private float _shownDialogueTime;

    /// <summary>
    /// Whether control was taken from the local player to read shared dialogue.
    /// </summary>
    private bool _tookHeroControl;

    /// <summary>
    /// When the local player next checks whether the rooms that other players wait at can still get to their fight.
    /// </summary>
    private float _nextFightReachCheckTime;

    /// <summary>
    /// Registers the hooks for dialogue in boss rooms.
    /// </summary>
    private void RegisterDialogueHooks() {
        // Newer dialogue actions start their dialogue in their own way, so each of them is hooked
        AddStartDialogueHook<RunDialogueBase>();
        AddStartDialogueHook<RunDialogueV4>();
        AddStartDialogueHook<RunDialogueV5>();
        Entity.Entity.EachGamePartBegan += OnEachGamePartBegan;
    }

    /// <summary>
    /// Says that the local player got to the fight of a creature that another game runs, as a dialogue that sets it
    /// going, like a shrine outside its room, sends the room's own creature the event that starts its fight here. That
    /// one sleeps in this game, so the event never reaches its FSM, where the fight gate is asked otherwise (see
    /// <see cref="TryHoldFightGate"/>): this game never said that it got there, and the scene host's game held the
    /// fight for this player for good (USER 11-07 "我动不了", "我朋友直接跳击败了"). It is said of each FSM of the
    /// creature that the event starts the fight of from the state the scene host says it is in, as the gate says it of
    /// an FSM that takes the event.
    /// </summary>
    /// <param name="sender">The FSM of the dialogue that sends the event.</param>
    /// <param name="eventTarget">Where the event goes.</param>
    /// <param name="eventName">The event.</param>
    private void NoteFightReachedForSleeper(Fsm sender, FsmEventTarget eventTarget, string eventName) {
        if (eventTarget.target is not (FsmEventTarget.EventTarget.GameObject or
                FsmEventTarget.EventTarget.GameObjectFSM) ||
            sender.GetOwnerDefaultTarget(eventTarget.gameObject) is not { } target ||
            !Entity.Entity.IsRoomObjectOfAnEntity(target)) {
            return;
        }

        var fsmName = eventTarget.target == FsmEventTarget.EventTarget.GameObjectFSM ? eventTarget.fsmName?.Value : null;
        foreach (var component in target.GetComponents<PlayMakerFSM>()) {
            if ((fsmName != null && component.FsmName != fsmName) || component.Fsm is not { } fsm ||
                _startedFights.Contains(fsm) || Entity.Entity.StateOfSleeper(component) is not { } state ||
                GetBossRoom(fsm) is not { } room || !IsEventStart(room, fsm, state, eventName)) {
                continue;
            }

            var readiness = GetFightReadiness(fsm);
            if (readiness.Local) {
                continue;
            }

            readiness.Local = true;
            Logger.Info(
                $"'{GetPath(sender)}' sends '{eventName}' to '{GetPath(fsm)}' in '{state.Name}', which another game " +
                "runs: the local player got to its fight"
            );
            Send(BossRoomUpdateKind.Ready, fsm, "", "", "");
        }
    }

    /// <summary>
    /// Takes it that a boss of the current scene fell into the end that each game plays for its own player.
    /// </summary>
    private void OnEachGamePartBegan() {
        _eachGamePartBegan = true;
    }

    /// <summary>
    /// Hooks how a type of dialogue action starts its dialogue.
    /// </summary>
    private void AddStartDialogueHook<TAction>() where TAction : RunDialogueBase {
        var method = typeof(TAction).GetMethod(
            "StartDialogue",
            InstanceFlags | BindingFlags.DeclaredOnly,
            null,
            [typeof(PlayMakerNPC)],
            null
        );
        if (method == null) {
            Logger.Warn($"Could not find how '{typeof(TAction).Name}' starts dialogue, its dialogue is not shared");
            return;
        }

        var hook = CreateHook(
            method,
            new Action<Action<TAction, PlayMakerNPC>, TAction, PlayMakerNPC>(
                (orig, self, npc) => OnStartDialogue(() => orig(self, npc), self)
            )
        );
        if (hook != null) {
            _startDialogueHooks.Add(hook);
        }
    }

    /// <summary>
    /// Disposes the hooks for dialogue in boss rooms.
    /// </summary>
    private void DeregisterDialogueHooks() {
        foreach (var hook in _startDialogueHooks) {
            hook.Dispose();
        }

        _startDialogueHooks.Clear();
        Entity.Entity.EachGamePartBegan -= OnEachGamePartBegan;
    }

    /// <summary>
    /// Has a talk of the local player with a creature that every game runs by itself, whose fight started already in
    /// the room, hold back the fight that comes after it until every player is through their own talk, as the first one
    /// was: the map seller asks again after her spar, whoever won it (see CoopSave.OwnTalks). A fight that started is
    /// never held back again, so the next spar would begin as each player was through their talk, while the others
    /// still read.
    /// </summary>
    private void BeginsNextFight(Fsm fsm) {
        if (!_startedFights.Contains(fsm) || !GetInfo(fsm).IsOwn) {
            return;
        }

        _startedFights.Remove(fsm);
        _fightReadiness.Remove(fsm);
        Logger.Info($"A new talk with '{GetPath(fsm)}' after its fight: the next one waits for every player again");
    }

    /// <summary>
    /// Shares dialogue that a boss of the scene host starts with the other players in the scene.
    /// </summary>
    private void OnStartDialogue(Action startDialogue, RunDialogueBase action) {
        _startDialogueDepth++;
        try {
            startDialogue();
        } finally {
            _startDialogueDepth--;
        }

        var fsm = action.Fsm;
        var state = action.State;
        if (fsm != null) {
            _dialogueFsms.Add(fsm);
            BeginsNextFight(fsm);

            // The fight after the talk of a part of a creature is the creature's own (see AddTalkHandOvers). A part is
            // its creature's also once the creature is gone (OwnCreatures.Owning), which has no fight then: the corpse
            // of the second sentinel talks after the knight is gone, and reading the knight threw out of the first
            // line, whose state never took the player, who ran and jumped through the talk in both games (USER 11-29
            // "次席庶卫打完的对话为啥我这里还没点上他就演了")
            if (fsm.GameObject is { } talker && Entity.OwnCreatures.Owning(talker) is { } creature &&
                creature != talker && creature != null) {
                foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
                    BeginsNextFight(machine.Fsm);
                }
            }
        }

        if (_startDialogueDepth > 0 || fsm == null || state == null) {
            return;
        }

        if (!IsCoopActive() || !_entityManager.IsSceneHost || _eachGamePartBegan) {
            return;
        }

        // Entities that aren't bosses, like characters to talk to, keep their dialogue to the player who talks to them.
        // A creature that every game runs by itself talks in each game, to each player as they read it (see
        // CoopSave.OwnTalks): shared too, its lines came again in another game over the talk that played there
        // (review)
        var info = GetInfo(fsm);
        if (!info.IsEntity || (!info.ClosesGates && !info.IsInBossScene) ||
            fsm.GameObject != null && Entity.OwnCreatures.Owning(fsm.GameObject) != null) {
            return;
        }

        BossRoomUpdate update;
        try {
            update = CreateDialogueUpdate(fsm, state.Name, action);
        } catch (Exception e) {
            Logger.Error($"Could not read the dialogue of '{GetPath(fsm)}' to share it:\n{e}");
            return;
        }

        Logger.Info($"Sharing the dialogue of '{GetPath(fsm)}' with the other players in the scene");
        var dialogue = new SharedDialogue(state.Name, update);
        _sharedDialogues[fsm] = dialogue;
        ShareDialogue(dialogue);
    }

    /// <summary>
    /// Creates the update that shows the dialogue of an action to other players.
    /// </summary>
    private static BossRoomUpdate CreateDialogueUpdate(Fsm fsm, string stateName, RunDialogueBase action) {
        var actionType = action.GetType();
        var usesCustomText = actionType.GetMethods(InstanceFlags)
            .FirstOrDefault(method => method.Name == "UsesCustomText" && method.GetParameters().Length == 0)
            ?.Invoke(action, []) is true;
        var sheet = usesCustomText ? "" : GetStringValue(GetActionField(action, "Sheet"));
        var key = usesCustomText ? "" : GetStringValue(GetActionField(action, "Key"));

        // Without a sheet and a key, the text of the scene host is all there is to show
        var text = sheet.Length > 0 && key.Length > 0
            ? ""
            : actionType.GetProperties(InstanceFlags)
                .FirstOrDefault(property => property.Name == "DialogueText")
                ?.GetValue(action) as string ?? "";

        // The same options as the dialogue action shows its dialogue with
        var options = new DialogueBox.DisplayOptions {
            ShowDecorators = GetActionField(action, "HideDecorators") is not FsmBool { Value: true },
            Alignment = GetActionField(action, "TextAlignment") is FsmEnum { Value: { } alignment }
                ? (TextAlignmentOptions) Convert.ToInt32(alignment)
                : DialogueBox.DisplayOptions.Default.Alignment,
            OffsetY = GetActionField(action, "OffsetY") is FsmFloat offsetY ? offsetY.Value : 0f,
            TextColor = Color.white
        };
        if (actionType.GetMethods(InstanceFlags)
                .FirstOrDefault(method => method.Name == "GetDisplayOptions" && method.GetParameters().Length == 1)
                ?.Invoke(action, [options]) is DialogueBox.DisplayOptions actionOptions) {
            options = actionOptions;
        }

        return new BossRoomUpdate {
            Kind = BossRoomUpdateKind.DialogueStarted,
            Path = GetPath(fsm),
            FsmName = MachineKeys.Of(fsm),
            FromState = stateName,
            DialogueSheet = sheet,
            DialogueKey = key,
            DialogueText = text,
            HideDecorators = !options.ShowDecorators,
            OverrideContinue = GetActionField(action, "OverrideContinue") is FsmBool { IsNone: false, Value: true },
            TextAlignment = (int) options.Alignment,
            OffsetY = options.OffsetY
        };
    }

    /// <summary>
    /// Gets the value of a field that holds a string, or an empty string.
    /// </summary>
    private static string GetStringValue(object? value) {
        return value switch {
            FsmString fsmString => fsmString.Value ?? "",
            string text => text,
            _ => ""
        };
    }

    /// <summary>
    /// Sends shared dialogue to the players in the scene who didn't get it yet.
    /// </summary>
    private void ShareDialogue(SharedDialogue dialogue) {
        var hasNewReaders = false;
        foreach (var playerData in _playerData.Values) {
            if (playerData.IsInLocalScene && !dialogue.Done.Contains(playerData.Id)) {
                hasNewReaders |= dialogue.Waiting.Add(playerData.Id);
            }
        }

        if (hasNewReaders && _netClient.IsConnected) {
            dialogue.Update.SceneName = SceneManager.GetActiveScene().name;
            _netClient.UpdateManager.SetBossRoomUpdate(dialogue.Update);
        }
    }

    /// <summary>
    /// Shares dialogue that is still being read, and the fights that the local player got to, with a player who entered
    /// the local scene.
    /// </summary>
    private void ShareDialoguesWithNewPlayers() {
        foreach (var dialogue in _sharedDialogues.Values) {
            ShareDialogue(dialogue);
        }

        // But for the fight of a creature that every game runs by itself that started here, which went by already:
        // the newcomer held its word for the next one, which then went on for them as they were through their talk,
        // while the others still read (see BeginsNextFight; review)
        foreach (var pair in _fightReadiness) {
            if (pair.Value.Local && pair.Key.GameObject != null &&
                !(_startedFights.Contains(pair.Key) && GetInfo(pair.Key).IsOwn)) {
                Send(BossRoomUpdateKind.Ready, pair.Key, "", "", "");
            }
        }
    }

    /// <summary>
    /// Forgets the shared dialogue of a boss once it ends. Its end is never held: each player reads at their own pace.
    /// </summary>
    private void ForgetEndedDialogue(Fsm fsm, string eventName) {
        if (eventName == ConversationEndEventName) {
            _sharedDialogues.Remove(fsm);
        }
    }

    /// <summary>
    /// Remembers that another player read shared dialogue.
    /// </summary>
    private void OnDialogueDone(BossRoomUpdate update) {
        var fsm = FindFsm(update.Path, update.FsmName);
        if (fsm == null || !_sharedDialogues.TryGetValue(fsm, out var dialogue) ||
            dialogue.StateName != update.FromState) {
            return;
        }

        dialogue.Waiting.Remove(update.PlayerId);
        dialogue.Done.Add(update.PlayerId);
    }

    /// <summary>
    /// Shows dialogue that a boss of the scene host started to the local player.
    /// </summary>
    private void OnDialogueStarted(BossRoomUpdate update) {
        // Every way out of here says so. Nothing about what the reading side of this did ever reached a log, so a
        // player standing still with a line of dialogue on their screen and a player standing still with nothing
        // both left exactly the same trace: none at all.
        var what = $"'{update.Path}' ({update.FromState})";

        if (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) {
            Logger.Info($"Not showing the shared dialogue of {what}: this game hosts the scene it belongs to");
            return;
        }

        var key = GetDialogueKey(update);
        if ((_shownDialogue != null && GetDialogueKey(_shownDialogue) == key) ||
            _dialogueQueue.Any(queued => GetDialogueKey(queued) == key)) {
            Logger.Info($"Not showing the shared dialogue of {what} again: it is already shown or waiting");
            return;
        }

        // A player who is in a conversation of their own is not shown this one. There is one box, and it is theirs:
        // opening over it would take away what they are reading, and holding this line behind it keeps the player
        // who shared it standing still for as long as that conversation runs. Their own conversation is also the
        // one that fits where they are - two players at different points of the same wish are not even being told
        // the same words - so the line is answered as read and let go.
        //
        // Only when the box is not already ours. Line after line of the same shared conversation arrives while the
        // one before it is up, and those are what this is for.
        if (_shownDialogue == null && IsDialogueRunning() == true) {
            Logger.Info(
                $"The shared dialogue of {what} counts as read: this player is in a conversation of their own"
            );
            SendDialogueDone(update);
            return;
        }

        Logger.Info($"Taking in the shared dialogue of {what}, with {_dialogueQueue.Count} already waiting");
        _dialogueQueue.Enqueue(update);
        ShowNextDialogue();
    }

    /// <summary>
    /// Gets what identifies shared dialogue: the state of the boss that started it.
    /// </summary>
    private static string GetDialogueKey(BossRoomUpdate update) {
        return update.Path + "\n" + update.FsmName + "\n" + update.FromState;
    }

    /// <summary>
    /// Shows the next shared dialogue to the local player, once no dialogue is shown.
    /// </summary>
    private void ShowNextDialogue() {
        // Dialogue that the local player is in already, like a talk with a character, is finished first
        while (_shownDialogue == null && _dialogueQueue.Count > 0 && IsDialogueRunning() != true) {
            var update = _dialogueQueue.Dequeue();
            var text = GetDialogueText(update);
            var scene = SceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(text) || scene != update.SceneName) {
                Logger.Info(
                    $"The shared dialogue of '{update.Path}' counts as read without being shown: " +
                    (string.IsNullOrEmpty(text)
                        ? $"it has no text here (sheet '{update.DialogueSheet}', key '{update.DialogueKey}')"
                        : $"it belongs to '{update.SceneName}' and this game is in '{scene}'")
                );
                SendDialogueDone(update);
                continue;
            }

            _shownDialogue = update;
            _shownDialogueTime = Time.unscaledTime;
            var dialogueId = ++_shownDialogueId;

            var options = new DialogueBox.DisplayOptions {
                ShowDecorators = !update.HideDecorators,
                Alignment = update.TextAlignment >= 0
                    ? (TextAlignmentOptions) update.TextAlignment
                    : DialogueBox.DisplayOptions.Default.Alignment,
                OffsetY = update.OffsetY,
                TextColor = Color.white
            };

            try {
                DialogueBox.StartConversation(
                    text,
                    null,
                    // Never the sender's own answer to this, however it was written. It decides whether the last
                    // line of a box shows the mark that says "press to go on", and a box without it answers to no
                    // button at all: the game's own Update leaves without looking at the input unless the box is
                    // still printing or waiting. The object that shared it closes its own box from its FSM, which is
                    // why it can do without the mark. The player reading a copy of it has no such FSM, so a box
                    // shared without the mark is one they cannot get out of, and the whole room stands waiting on
                    // them for as long as the reading is allowed to take.
                    false,
                    options,
                    () => OnSharedDialogueEnded(dialogueId),
                    () => OnSharedDialogueEnded(dialogueId)
                );
            } catch (Exception e) {
                Logger.Error($"Could not show the dialogue that the scene host shared:\n{e}");
                OnSharedDialogueEnded(dialogueId);
                continue;
            }

            // Control is taken only once the box is really up, and never before it. The game's own
            // StartConversation returns without a word when the box it draws into does not exist - no error, no
            // exception, nothing to catch - and taking control first turned that silence into a game that could
            // only be killed: this player standing still with nothing to read, and the player who shared it waiting
            // for word that this one had finished reading, which could now never come.
            if (IsDialogueRunning() != true) {
                Logger.Warn(
                    "The dialogue that the scene host shared did not open, so it counts as read rather than " +
                    "leaving both players waiting on it"
                );
                OnSharedDialogueEnded(dialogueId);
                continue;
            }

            Logger.Info($"Showing the shared dialogue of '{update.Path}' ({text.Length} characters)");
            TakeHeroControl();
        }
    }

    /// <summary>
    /// Ends shared dialogue that the local player is being shown, counting it as read and closing its box, for
    /// something that has to have that box to itself and matters more than a line of dialogue.
    /// </summary>
    /// <returns>Whether there was any to end.</returns>
    public bool EndSharedDialogueNow() {
        if (_shownDialogue == null) {
            return false;
        }

        // Closed rather than only let go of. Letting go gives the player back their legs, but the box stays on the
        // screen and the game goes on calling itself busy - and the box is the one thing every question in the game
        // has to have to itself, so leaving it open is how one line of dialogue ends up refusing a wish.
        if (IsDialogueRunning() == true) {
            DialogueBox.EndConversation();
        }

        OnSharedDialogueEnded(_shownDialogueId);

        return true;
    }

    /// <summary>
    /// Tells the scene host that the local player read shared dialogue, and shows the next one.
    /// </summary>
    private void OnSharedDialogueEnded(int dialogueId) {
        if (dialogueId != _shownDialogueId || _shownDialogue == null) {
            return;
        }

        var update = _shownDialogue;
        _shownDialogue = null;
        GiveHeroControlBack();
        SendDialogueDone(update);
        ShowNextDialogue();
    }

    /// <summary>
    /// Tells the scene host that the local player read shared dialogue.
    /// </summary>
    private void SendDialogueDone(BossRoomUpdate update) {
        Send(BossRoomUpdateKind.DialogueDone, update.Path, update.FsmName, update.FromState, "", "");
    }

    /// <summary>
    /// Gets the text of shared dialogue, in the language of the local player if it is localised.
    /// </summary>
    private static string GetDialogueText(BossRoomUpdate update) {
        return update.DialogueSheet.Length > 0 && update.DialogueKey.Length > 0
            ? new LocalisedString(update.DialogueSheet, update.DialogueKey).ToString()
            : update.DialogueText;
    }

    /// <summary>
    /// Whether the dialogue box of the game shows dialogue, or null if that can't be read.
    /// </summary>
    private static bool? IsDialogueRunning() {
        if (DialogueBoxField == null || DialogueRunningField == null) {
            return null;
        }

        var dialogueBox = DialogueBoxField.GetValue(null) as DialogueBox;
        return dialogueBox != null && DialogueRunningField.GetValue(dialogueBox) is true;
    }

    /// <summary>
    /// Takes control from the local player while they read shared dialogue, so that continuing the dialogue doesn't
    /// also make them jump or attack. Control that something else took already is left alone.
    /// </summary>
    private void TakeHeroControl() {
        var heroController = HeroController.instance;
        if (heroController == null || heroController.controlReqlinquished) {
            return;
        }

        _changingHero = true;
        try {
            heroController.RelinquishControl();
        } finally {
            _changingHero = false;
        }

        _tookHeroControl = true;
    }

    /// <summary>
    /// Gives control back to the local player after they read shared dialogue.
    /// </summary>
    private void GiveHeroControlBack() {
        if (!_tookHeroControl) {
            return;
        }

        _tookHeroControl = false;
        var heroController = HeroController.instance;
        if (heroController == null) {
            return;
        }

        // Giving back the control that shared dialogue took doesn't count as the game giving control back to a room
        _changingHero = true;
        try {
            heroController.RegainControl();
        } finally {
            _changingHero = false;
        }
    }

    /// <summary>
    /// Whether shared dialogue is shown to the local player and took control from them.
    /// </summary>
    public bool HasSharedDialogueControl => _shownDialogue != null && _tookHeroControl;

    /// <summary>
    /// Gives control back to the local player after something else took it for a moment, like bringing them to a
    /// delivery of a two-player save. Shared dialogue that is shown keeps control until it is read instead. Giving
    /// control back this way doesn't count as the game giving it back to a room that waits.
    /// </summary>
    public void GiveBackTakenControl(HeroController heroController) {
        if (_shownDialogue != null) {
            _tookHeroControl = true;
            return;
        }

        _changingHero = true;
        try {
            heroController.RegainControl();
        } finally {
            _changingHero = false;
        }
    }

    /// <summary>
    /// Holds back the transition of a room with dialogue into its fight until every player got there, so that nobody
    /// is attacked while still reading.
    /// </summary>
    /// <returns>Whether the transition is held back.</returns>
    private bool TryHoldFightGate(Fsm fsm, FsmState state, string eventName) {
        // A fight that started isn't held back again, so that a player who died doesn't stop it
        if (_startedFights.Contains(fsm)) {
            return false;
        }

        // The end of dialogue and the steps of the room itself happen for one player at a time, while events from
        // elsewhere, like a lever, start the fight for every player at once. Events from the dialogue of another object
        // of the boss room, like a character to talk to, happen for one player at a time too
        var sender = FsmExecutionStack.ExecutingFsm;
        bool isAfterDialogue;
        if (eventName == ConversationEndEventName || sender == fsm) {
            if (!IsFightTransition(GetFightTransitions(fsm), state.Name, eventName)) {
                return false;
            }

            // A creature that every game runs by itself comes there after the talk of this game's player with it, or
            // on the way into its fight from the scene host's in the game of a player who came in after it started,
            // which runs none of the talk and holds nothing (see CoopSave.OwnTalks)
            isAfterDialogue = _dialogueFsms.Contains(fsm);
        } else if (sender != null && _dialogueFsms.Contains(sender) && GetBossRoom(fsm) is { } room &&
                   IsEventStart(room, fsm, state, eventName)) {
            isAfterDialogue = true;
        } else if (sender != null && _dialogueFsms.Contains(sender) && GetInfo(fsm).IsOwn &&
                   IsFightTransition(GetFightTransitions(fsm), state.Name, eventName)) {
            // The talk of a part of a creature that every game runs by itself, out of a boss room too, that tells the
            // creature to fight as it ends, like that of the spar in the library (see AddTalkHandOvers)
            isAfterDialogue = true;
        } else if (SharedStepOf(fsm) != null && IsFightTransition(GetFightTransitions(fsm), state.Name, eventName)) {
            // A step of the story that waits for every player, whoever tells the FSM to take it, like the reward of the
            // flea festival that ends it (see SharedSteps)
            isAfterDialogue = true;
        } else {
            return false;
        }

        var readiness = GetFightReadiness(fsm);
        if (!readiness.Local && !StillReadingWhatTheFightWaitsFor()) {
            readiness.Local = true;
            Send(BossRoomUpdateKind.Ready, fsm, "", "", "");
        }

        // Only a room whose dialogue the local player went through waits. Without dialogue, like in a room that was won
        // before, the room goes on like it does alone, and only tells the other players that it got there
        _heldFights.TryGetValue(fsm, out var held);
        if (!isAfterDialogue || HaveAllReached(readiness)) {
            if (held != null) {
                _heldFights.Remove(fsm);
                RestoreHero(held);
                held.LetGo(true);
                EndRoomWaitFor(fsm);
            }

            _startedFights.Add(fsm);
            OnBossFightStarting(fsm);
            return false;
        }

        if (held == null || held.StateName != state.Name || held.EventName != eventName) {
            // A creature that waits on in the same state goes on as it was going, to be kept still again as it was
            held?.LetGo(held.StateName == state.Name);
            held = new HeldFight(state.Name, eventName);
            _heldFights[fsm] = held;
            FreeHero(held);
            if (fsm.GameObject != null) {
                held.HoldStill(fsm.GameObject);
            }

            Logger.Info(
                SharedStepOf(fsm) is { } step
                    ? $"Holding back the step of '{GetPath(fsm)}' from '{state.Name}' by '{eventName}' into " +
                      $"'{step.StateName}' until every player got there"
                    : $"Holding back the fight of '{GetPath(fsm)}' until every player finished its dialogue"
            );

            if (GetBossRoom(fsm) is { } bossRoom) {
                BeginRoomWait(bossRoom, null, fsm, false);
            }
        }

        NotifyWaiting(readiness);
        return true;
    }

    /// <summary>
    /// Adds the ways of a state machine of a creature that every game runs by itself that the talk of a part of it
    /// takes it, as the talk ends with no way out of where it ends and tells the creature to go on, like that of the
    /// spar in the library, whose yes tells the creature to fight and switches the talk off. Ways out of where a talk
    /// ends are what the fight waits on, and this talk has none: the scene host's creature went into the spar as soon
    /// as the scene host's player said yes, while the others still read, and a game whose creature had no fight to get
    /// to said at once that its player got there (11-27 research of the allies; review of c3c6288).
    /// </summary>
    private static void AddTalkHandOvers(Fsm fsm, HashSet<string> transitions) {
        if (fsm.GameObject is not { } creature) {
            return;
        }

        foreach (var machine in creature.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (machine.gameObject == creature || Entity.OwnCreatures.Owning(machine.gameObject) != creature) {
                continue;
            }

            foreach (var end in machine.Fsm.States) {
                if (end.Transitions.Length > 0 || !end.Actions.Any(action => action.Enabled && action is EndDialogue)) {
                    continue;
                }

                foreach (var action in end.Actions) {
                    if (!action.Enabled || GetSentEventName(action) is not { } sent) {
                        continue;
                    }

                    foreach (var state in fsm.States) {
                        if (state.Transitions.Any(transition => transition.EventName == sent)) {
                            transitions.Add(GetTransitionKey(state.Name, sent));
                        }
                    }

                    if (fsm.GlobalTransitions.Any(transition => transition.EventName == sent)) {
                        transitions.Add(GetTransitionKey("", sent));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Gives control back to the local player while their room waits for the other players, so that they can move and
    /// pause instead of standing still for as long as that takes. What was changed is remembered to restore it.
    /// </summary>
    internal static void FreeHero(FreedHero freed) {
        _changingHero = true;
        try {
            var heroController = HeroController.instance;
            if (heroController != null) {
                if (heroController.controlReqlinquished) {
                    // Giving control back also ends the interaction that holds the player, like the inspection that
                    // leads to the fight (HeroController.RegainControl), which goes on again when control is taken
                    freed.Interaction = InteractManager.BlockingInteractable;
                    heroController.RegainControl();
                    freed.RegainedControl = true;
                    if (freed.Interaction != null) {
                        Logger.Info($"Giving control back to the waiting player ends their interaction with " +
                                    $"'{freed.Interaction.name}' until the wait is over");
                    }
                }

                if (heroController.AnimCtrl != null && !heroController.AnimCtrl.controlEnabled) {
                    heroController.StartAnimationControl();
                    freed.StartedAnimation = true;
                }
            }

            var playerData = PlayerData.instance;
            if (playerData != null && playerData.disablePause) {
                playerData.disablePause = false;
                freed.EnabledPause = true;
            }
        } finally {
            _changingHero = false;
        }
    }

    /// <summary>
    /// Takes control from the local player again as their room took it, before the room continues to its fight.
    /// </summary>
    internal static void RestoreHero(FreedHero freed) {
        _changingHero = true;
        try {
            var heroController = HeroController.instance;
            if (heroController != null) {
                if (freed.RegainedControl) {
                    heroController.RelinquishControl();

                    // The game ends an interaction by force when the player is interrupted
                    // (InteractManager.OnHeroInterrupted), like by the roar of the boss that the inspection led to,
                    // and it brings back the health display that the inspection sent away then. With the interaction
                    // over since the wait, that display never came back (USER 11-08 "…一旦出现等待对方入场，前一个人
                    // 的状态栏就一直不会回来了")
                    if (freed.Interaction != null && InteractManager.BlockingInteractable == null) {
                        InteractManager.BlockingInteractable = freed.Interaction;
                        Logger.Info($"The interaction with '{freed.Interaction.name}' holds the player again, as before the wait");
                    }
                }

                if (freed.StartedAnimation) {
                    heroController.StopAnimationControl();
                }
            }

            if (freed.EnabledPause && PlayerData.instance != null) {
                PlayerData.instance.disablePause = true;
            }
        } finally {
            _changingHero = false;
        }

        freed.RegainedControl = false;
        freed.StartedAnimation = false;
        freed.EnabledPause = false;
        freed.Interaction = null;
    }

    /// <summary>
    /// Gets the transitions of an FSM with dialogue that go into a state that closes gates, which is where its fight
    /// starts, or, for a creature that every game runs by itself, those out of its talk, and the ways into a step of
    /// the story that waits for every player (see SharedSteps). FSMs of bosses that only the scene host's game runs and
    /// of arenas, and other FSMs without dialogue, have none.
    /// </summary>
    private HashSet<string> GetFightTransitions(Fsm fsm) {
        if (_fightTransitions.TryGetValue(fsm, out var transitions)) {
            return transitions;
        }

        transitions = [];
        _fightTransitions[fsm] = transitions;

        var states = fsm.States ?? [];
        if (SharedStepOf(fsm) is { } step) {
            foreach (var state in states) {
                foreach (var transition in state.Transitions ?? []) {
                    if (transition.ToState == step.StateName) {
                        transitions.Add(GetTransitionKey(state.Name, transition.EventName));
                    }
                }
            }

            foreach (var transition in fsm.GlobalTransitions ?? []) {
                if (transition.ToState == step.StateName) {
                    transitions.Add(GetTransitionKey("", transition.EventName));
                }
            }

            return transitions;
        }

        // What the talk of a part of a creature that every game runs by itself tells it as it ends (see
        // AddTalkHandOvers)
        var info = GetInfo(fsm);
        if (info.IsOwn) {
            AddTalkHandOvers(fsm, transitions);
        }

        if (!states.Any(state => (state.Actions ?? []).Any(action => action is RunDialogueBase))) {
            return transitions;
        }

        // A creature that every game runs by itself talks in every game, as a room does (see CoopSave.OwnTalks), and
        // what comes after its talk, like its fight, starts by a way out of a state that ends its dialogue that leads
        // to no more of the talk (see Entity.EndsTalk). Taken for a boss that only the scene host's game runs, it went
        // into its fight there as the scene host's player was through the talk, while the others still read (USER
        // 11-17 "为啥房主读完就开打，不应该都读完才开打吗", "所有对话框都各看各的，只在关键节点等对方看完/决策"). A way back
        // to where the creature waits to be talked to again leads to nothing that comes after the talk, like the map
        // seller's after a no to her spar, which would hold her stand until every player was through a talk, though
        // nobody fights (see Entity.ComesBackToTalk)
        if (info.IsOwn) {
            foreach (var state in states) {
                if (!state.Actions.Any(action => action.Enabled && action is EndDialogue)) {
                    continue;
                }

                foreach (var transition in state.Transitions) {
                    if ((transition.ToFsmState ?? fsm.GetState(transition.ToState)) is { } to &&
                        !Entity.Entity.MoreTalkFollows(fsm, to) && !Entity.Entity.ComesBackToTalk(fsm, to)) {
                        transitions.Add(GetTransitionKey(state.Name, transition.EventName));
                    }
                }
            }

            return transitions;
        }

        var gameObject = fsm.GameObject;
        if (info.IsEntity || !info.ClosesGates || gameObject == null ||
            gameObject.GetComponentInParent<BattleScene>(true) != null) {
            return transitions;
        }

        var closingStates = new HashSet<string>(
            states.Where(state => (state.Actions ?? []).Any(action =>
                    GetSentEventName(action) is { } sentEvent && CloseEventNames.Contains(sentEvent)
                ))
                .Select(state => state.Name)
        );
        foreach (var state in states) {
            foreach (var transition in state.Transitions ?? []) {
                if (transition.ToState != null && closingStates.Contains(transition.ToState)) {
                    transitions.Add(GetTransitionKey(state.Name, transition.EventName));
                }
            }
        }

        foreach (var transition in fsm.GlobalTransitions ?? []) {
            if (transition.ToState != null && closingStates.Contains(transition.ToState)) {
                transitions.Add(GetTransitionKey("", transition.EventName));
            }
        }

        return transitions;
    }

    /// <summary>
    /// Gets the transitions of an FSM that wait for every player: into the fight of a room with dialogue, and the events
    /// that start the fight of its boss room.
    /// </summary>
    private HashSet<string> GetGatedTransitions(Fsm fsm) {
        var transitions = GetFightTransitions(fsm);
        if (GetBossRoom(fsm) is not { } room || !room.EventStarts.TryGetValue(fsm, out var starts) ||
            starts.Count == 0) {
            return transitions;
        }

        var gated = new HashSet<string>(transitions);
        gated.UnionWith(starts);
        return gated;
    }

    /// <summary>
    /// Whether an event in a state is one of the transitions into the fight of a room.
    /// </summary>
    private static bool IsFightTransition(HashSet<string> transitions, string stateName, string eventName) {
        return transitions.Count > 0 && (transitions.Contains(GetTransitionKey(stateName, eventName)) ||
                                         transitions.Contains(GetTransitionKey("", eventName)));
    }

    /// <summary>
    /// Gets what identifies a transition of an FSM: its state, or an empty string for a global transition, and its
    /// event.
    /// </summary>
    private static string GetTransitionKey(string stateName, string? eventName) {
        return stateName + "\n" + eventName;
    }

    /// <summary>
    /// Gets which players got to the fight of a room with dialogue.
    /// </summary>
    private RoomArrivals GetFightReadiness(Fsm fsm) {
        if (!_fightReadiness.TryGetValue(fsm, out var readiness)) {
            readiness = new RoomArrivals();
            _fightReadiness[fsm] = readiness;
        }

        return readiness;
    }

    /// <summary>
    /// Whether the local player and every other connected player got somewhere. Players in other scenes haven't.
    /// </summary>
    private bool HaveAllReached(RoomArrivals progress) {
        if (!progress.Local) {
            return false;
        }

        if (!IsHoldActive()) {
            return true;
        }

        // The partner of a two-player save counts as not there while they aren't on the server
        if (_isPartnerMissing()) {
            return false;
        }

        foreach (var playerData in _playerData.Values) {
            if (!playerData.IsInLocalScene || !progress.Remote.Contains(playerData.Id)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Remembers that another player got to the fight of a room with dialogue.
    /// </summary>
    private void OnReady(BossRoomUpdate update) {
        var fsm = FindFsm(update.Path, update.FsmName);
        if (fsm == null) {
            return;
        }

        var readiness = GetFightReadiness(fsm);
        readiness.Remote.Add(update.PlayerId);
        PassUnreachableFight(fsm, readiness);
    }

    /// <summary>
    /// Tells the other players that the local player won't get to the fight of a room, because the room of the local
    /// player can't get there anymore, for example because the local player won that fight before. Rooms that aren't
    /// there or didn't start for the local player may still get there, so they keep the other players waiting.
    /// </summary>
    private void PassUnreachableFight(Fsm fsm, RoomArrivals readiness) {
        var gameObject = fsm.GameObject;
        if (readiness.Local || _startedFights.Contains(fsm) || gameObject == null ||
            !gameObject.activeInHierarchy || fsm.ActiveState == null || StillReadingWhatTheFightWaitsFor()) {
            return;
        }

        var transitions = GetGatedTransitions(fsm);
        if (transitions.Count > 0 && CanReachFight(fsm, transitions)) {
            return;
        }

        readiness.Local = true;
        Logger.Info($"The room '{GetPath(fsm)}' can't get to its fight for the local player, so nobody waits for it");
        Send(BossRoomUpdateKind.Ready, fsm, "", "", "");
    }

    /// <summary>
    /// Whether the local player still has lines of a boss to get through that were shared with them.
    ///
    /// This is what the fight waits for now that the lines themselves no longer wait for anybody. A player who is
    /// still reading has not got to the fight, however far the room of the player who read it first has come, and
    /// saying so is the whole of what keeps the pair of them together.
    /// </summary>
    private bool StillReadingWhatTheFightWaitsFor() {
        return _shownDialogue != null || _dialogueQueue.Count > 0;
    }

    /// <summary>
    /// Whether an FSM can still take one of the transitions into its fight from its active state.
    /// </summary>
    private static bool CanReachFight(Fsm fsm, HashSet<string> transitions) {
        var activeState = fsm.ActiveState;
        if (activeState == null) {
            return false;
        }

        // Global transitions can be taken from any state
        if (transitions.Any(key => key.StartsWith("\n", StringComparison.Ordinal))) {
            return true;
        }

        var statesByName = new Dictionary<string, FsmState>();
        foreach (var state in fsm.States ?? []) {
            statesByName[state.Name] = state;
        }

        var queue = new Queue<FsmState>();
        queue.Enqueue(activeState);
        foreach (var transition in fsm.GlobalTransitions ?? []) {
            if (transition.ToState != null && statesByName.TryGetValue(transition.ToState, out var target)) {
                queue.Enqueue(target);
            }
        }

        var visited = new HashSet<string>();
        while (queue.Count > 0) {
            var state = queue.Dequeue();
            if (!visited.Add(state.Name)) {
                continue;
            }

            foreach (var transition in state.Transitions ?? []) {
                if (transitions.Contains(GetTransitionKey(state.Name, transition.EventName))) {
                    return true;
                }

                if (transition.ToState != null && statesByName.TryGetValue(transition.ToState, out var next)) {
                    queue.Enqueue(next);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="IsNotInLocalScene"/>, made once, as it is asked every frame of a room with a fight to get to.
    /// </summary>
    private Predicate<ushort>? _isNotInLocalScene;

    /// <summary>
    /// Whether the player with the given ID is gone from the server or not in the local scene.
    /// </summary>
    private bool IsNotInLocalScene(ushort id) {
        return !_playerData.TryGetValue(id, out var playerData) || !playerData.IsInLocalScene;
    }

    /// <summary>
    /// Forgets shared dialogue of bosses that moved on from it, shows shared dialogue to the local player, and starts
    /// fights of rooms with dialogue once every player got to them.
    /// </summary>
    private void UpdateDialogues() {
        if (_sharedDialogues.Count > 0) {
            foreach (var pair in _sharedDialogues.ToList()) {
                var fsm = pair.Key;
                var dialogue = pair.Value;
                if (fsm.GameObject == null || fsm.ActiveState?.Name != dialogue.StateName) {
                    _sharedDialogues.Remove(fsm);
                }
            }
        }

        // Dialogue that couldn't open, or that closed without calling back, doesn't keep the player who shared it
        // waiting.
        //
        // The second of these is the one that has to be time. Asking the game whether its box is still up answers
        // "yes" for a box that is stuck as surely as for one being read, and it answers neither when it cannot be
        // read at all - so on its own it is no way out, and there was none. Whatever is really happening, a player
        // cannot be left standing there: no line of dialogue is worth this long, and every second past it is a
        // second of a game with no pause menu. The two are told apart in the log, because which one fires says
        // which half of this is going wrong.
        if (_shownDialogue != null && Time.unscaledTime - _shownDialogueTime > DialogueOpenTime) {
            var waited = Time.unscaledTime - _shownDialogueTime;
            if (IsDialogueRunning() == false) {
                Logger.Info($"The shared dialogue box closed without ending, after {waited:0.0}s");
                OnSharedDialogueEnded(_shownDialogueId);
            } else if (waited > SharedDialogueReadTime) {
                Logger.Warn($"The shared dialogue was never got through in {waited:0.0}s, so it counts as read");
                EndSharedDialogueNow();
            }
        }

        ShowNextDialogue();

        if (_fightReadiness.Count == 0) {
            return;
        }

        foreach (var readiness in _fightReadiness.Values) {
            readiness.Remote.RemoveWhere(_isNotInLocalScene ??= IsNotInLocalScene);
        }

        foreach (var pair in _heldFights.ToList()) {
            var fsm = pair.Key;
            var held = pair.Value;
            if (fsm.GameObject == null || fsm.ActiveState?.Name != held.StateName) {
                _heldFights.Remove(fsm);
                held.LetGo(false);
                continue;
            }

            // A fight that the room got to while a shared line was still being read is got to once it is read. The
            // room does not ask a second time, so this is the only place left to say so, and without it both players
            // waited for the rest of their stay: this one for the other's word, the other for this one's
            var readiness = GetFightReadiness(fsm);
            if (!readiness.Local && !StillReadingWhatTheFightWaitsFor()) {
                readiness.Local = true;
                Send(BossRoomUpdateKind.Ready, fsm, "", "", "");
            }

            if (!HaveAllReached(readiness)) {
                NotifyWaiting(readiness);
                continue;
            }

            _heldFights.Remove(fsm);
            _startedFights.Add(fsm);
            OnBossFightStarting(fsm);
            RestoreHero(held);
            held.LetGo(true);
            EndRoomWaitFor(fsm);
            Logger.Info(
                SharedStepOf(fsm) is { } step
                    ? $"Every player got to the step of '{GetPath(fsm)}' into '{step.StateName}', which goes on"
                    : $"Every player finished the dialogue of '{GetPath(fsm)}', starting its fight"
            );
            fsm.Event(held.EventName);
        }

        if (Time.unscaledTime < _nextFightReachCheckTime) {
            return;
        }

        _nextFightReachCheckTime = Time.unscaledTime + FightReachCheckInterval;
        foreach (var pair in _fightReadiness.ToList()) {
            if (pair.Value.Remote.Count > 0) {
                PassUnreachableFight(pair.Key, pair.Value);
            }
        }
    }

    /// <summary>
    /// Forgets the dialogue and fights of the rooms of the current scene. Rooms that still wait for other players
    /// continue without them if they are still there, like after disconnecting. Shown dialogue ends by itself.
    /// </summary>
    private void ClearDialogues() {
        // What the local player was reading goes with the rest of it. Nothing else ever let go of this: a player who
        // changed rooms, or whose connection ended, while shared dialogue was open kept the control it had taken
        // from them, and kept it for good. The count is stepped on so that a callback arriving afterwards finds
        // nothing of its own left to end.
        if (_shownDialogue != null) {
            _shownDialogue = null;
            _shownDialogueId++;
            GiveHeroControlBack();
        }

        var heldFights = _heldFights.ToList();

        _sharedDialogues.Clear();
        _eachGamePartBegan = false;
        _dialogueQueue.Clear();
        _fightReadiness.Clear();
        _heldFights.Clear();
        _startedFights.Clear();
        _fightTransitions.Clear();
        _dialogueFsms.Clear();

        if (heldFights.Count == 0) {
            return;
        }

        _bypassGates = true;
        try {
            foreach (var pair in heldFights) {
                if (pair.Key.GameObject != null && pair.Key.ActiveState?.Name == pair.Value.StateName) {
                    RestoreHero(pair.Value);
                    pair.Value.LetGo(true);
                    pair.Key.Event(pair.Value.EventName);
                } else {
                    pair.Value.LetGo(false);
                }
            }
        } finally {
            _bypassGates = false;
        }
    }

    /// <summary>
    /// Dialogue of a boss of the scene host that other players read.
    /// </summary>
    private class SharedDialogue {
        /// <summary>
        /// The state of the boss that runs the dialogue.
        /// </summary>
        public readonly string StateName;

        /// <summary>
        /// The update that shows the dialogue to other players.
        /// </summary>
        public readonly BossRoomUpdate Update;

        /// <summary>
        /// The IDs of the players who still read the dialogue.
        /// </summary>
        public readonly HashSet<ushort> Waiting = [];

        /// <summary>
        /// The IDs of the players who read the dialogue.
        /// </summary>
        public readonly HashSet<ushort> Done = [];

        public SharedDialogue(string stateName, BossRoomUpdate update) {
            StateName = stateName;
            Update = update;
        }
    }

    /// <summary>
    /// What was given back to the local player while something waits for the other players, which is taken again once
    /// it goes on.
    /// </summary>
    internal class FreedHero {
        /// <summary>
        /// Whether control was given back to the local player while waiting.
        /// </summary>
        public bool RegainedControl;

        /// <summary>
        /// Whether the animations of the local player were started again while waiting.
        /// </summary>
        public bool StartedAnimation;

        /// <summary>
        /// Whether pausing was allowed again while waiting.
        /// </summary>
        public bool EnabledPause;

        /// <summary>
        /// The interaction that held the local player when control was given back, which that ended.
        /// </summary>
        public InteractableBase? Interaction;
    }

    /// <summary>
    /// The fight of a room with dialogue that is held back until every player got to it.
    /// </summary>
    private class HeldFight : FreedHero {
        /// <summary>
        /// The state of the room that waits for the other players.
        /// </summary>
        public readonly string StateName;

        /// <summary>
        /// The event that continues the room to its fight.
        /// </summary>
        public readonly string EventName;

        /// <summary>
        /// The body of the creature that waits, kept still while it waits (see <see cref="HoldStill"/>), or null.
        /// </summary>
        private Rigidbody2D? _body;

        public HeldFight(string stateName, string eventName) {
            StateName = stateName;
            EventName = eventName;
        }

        /// <summary>
        /// Keeps the creature whose FSM waits where it is while it waits, if its room set it going: the room that
        /// shoots its boss up out of the ground and down into the arena tells it of its fight as it lands, and only the
        /// start of the fight stops it, so held there it went on down out of the world, where the game took it for dead
        /// and the fight for won before anybody fought it (USER 11-07 "我朋友直接跳击败了…但是我们还没打"). Only a body
        /// that nothing but its scripts moves is stopped, by its speed alone: one that falls lands by itself, and
        /// everything of it is still there to hit and be hit while it waits. A creature that another wait already
        /// keeps still stays so until both let it go (see <see cref="StillBodies"/>).
        /// </summary>
        /// <param name="gameObject">The object of the FSM that waits.</param>
        public void HoldStill(GameObject gameObject) {
            if (!gameObject.TryGetComponent<Rigidbody2D>(out var body)) {
                return;
            }

            if (StillBodies.TryGetValue(body, out var still)) {
                StillBodies[body] = (still.Velocity, still.Holds + 1);
            } else if (body.bodyType == RigidbodyType2D.Kinematic && body.linearVelocity != Vector2.zero) {
                StillBodies[body] = (body.linearVelocity, 1);
                body.linearVelocity = Vector2.zero;
            } else {
                return;
            }

            _body = body;
        }

        /// <summary>
        /// Lets the creature that waited move again once no other wait keeps it still (see <see cref="HoldStill"/>):
        /// going on as it was going when it goes on with what it waited for, or left as it is when its FSM went on
        /// without it, whose new state says how it goes.
        /// </summary>
        /// <param name="asItWasGoing">Whether it goes on as it was going.</param>
        public void LetGo(bool asItWasGoing) {
            // Not Unity's ==: a body gone with its room is still counted off
            if (_body is not { } body) {
                return;
            }

            _body = null;
            var still = StillBodies[body];
            if (still.Holds > 1) {
                StillBodies[body] = (still.Velocity, still.Holds - 1);
                return;
            }

            StillBodies.Remove(body);
            if (asItWasGoing) {
                body.linearVelocity = still.Velocity;
            }
        }
    }
}
