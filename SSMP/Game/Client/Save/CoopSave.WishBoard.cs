using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using SSMP.Util;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Wish boards in a checked co-op save. Turning in wishes at a board asks every other member in the save in a box,
/// wherever they are, as a donation there does (see CoopSave.WishCopyCheck), and each of them pays their own copy of
/// what the board takes and gets the reward too. What they carry comes with their answer, and a wish that any of them is
/// short for stays on the board. Where one of them isn't in the save or doesn't agree, the board still opens to look at
/// and accept wishes, and its wishes that are ready to turn in stay on it. Every player can look at a board at the same
/// time; while one of them turns in or donates there, the others' boards open without turning in and don't take a
/// donation.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long, in seconds, until opening a board without every member in the save tells the local player again why its
    /// wishes stay on it.
    /// </summary>
    private const float BoardHoldNoticeInterval = 30f;

    private static readonly FieldInfo? BoardHandInFsmField =
        typeof(QuestBoardInteractable).GetField("handInSequenceFsm", InstanceFlags);

    private static readonly FieldInfo? BoardItemBoardField =
        typeof(QuestBoardInteractable).GetField("questBoard", InstanceFlags);

    private static readonly FieldInfo? BoardQueuedCompletionsField =
        typeof(QuestBoardInteractable).GetField("queuedCompletions", InstanceFlags);

    private static readonly FieldInfo? BoardDonateQuestField =
        typeof(QuestBoardInteractable).GetField("donateQuest", InstanceFlags);

    private static readonly FieldInfo? BoardYesNoQuestField =
        typeof(QuestItemBoard).GetField("yesNoQuest", InstanceFlags);

    private static readonly MethodInfo? BoardCloseMethod =
        typeof(QuestItemBoard).GetMethod("CloseBoard", InstanceFlags, null, Type.EmptyTypes, null);

    private static readonly MethodInfo? BoardQuestActionedMethod =
        typeof(QuestItemBoard).GetMethod("QuestActioned", InstanceFlags, null, Type.EmptyTypes, null);

    private static readonly FieldInfo? BoardFadeRoutineField =
        typeof(QuestItemBoard).GetField("fadeStateRoutine", InstanceFlags);

    private static readonly FieldInfo? BoardPaneField = typeof(QuestItemBoard).GetField("pane", InstanceFlags);

    /// <summary>
    /// The board that asks the local player whether to donate right now. The partner can complete the wish that it asks
    /// about meanwhile.
    /// </summary>
    private QuestItemBoard? _donationPrompt;

    /// <summary>
    /// How many openings of boards that turn nothing in run right now, during which no wish is ready to turn in at a
    /// board.
    /// </summary>
    private int _boardTurnInBlockDepth;

    /// <summary>
    /// How many completions of wishes by a board run right now, whose rewards the board gives itself.
    /// </summary>
    private int _boardCompletionDepth;

    /// <summary>
    /// When opening a board without every member in the save tells the local player again why its wishes stay on it.
    /// </summary>
    private float _nextBoardHoldNoticeTime;

    /// <summary>
    /// Registers the hooks for wish boards.
    /// </summary>
    private void RegisterWishBoardHooks() {
        AddWishTalkHook(
            typeof(QuestBoardInteractable).GetMethod(
                "OnStartDialogue", InstanceFlags | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null
            ),
            new Action<Action<QuestBoardInteractable>, QuestBoardInteractable>(OnBoardStartDialogue)
        );
        AddWishTalkHook(
            typeof(QuestBoardInteractable).GetMethod(
                "ProcessQueuedCompletions", InstanceFlags, null, Type.EmptyTypes, null
            ),
            new Action<Action<QuestBoardInteractable>, QuestBoardInteractable>(OnBoardProcessCompletions)
        );
        AddWishTalkHook(
            typeof(FullQuestBase).GetMethod("GetIsReadyToTurnIn", InstanceFlags, null, [typeof(bool)], null),
            new Func<Func<FullQuestBase, bool, bool>, FullQuestBase, bool, bool>(OnGetIsReadyToTurnIn)
        );
        AddWishTalkHook(
            typeof(QuestItemBoard).GetMethod(
                "SubmitQuestSelection", InstanceFlags, null, [typeof(BasicQuestBase)], null
            ),
            new Action<Action<QuestItemBoard, BasicQuestBase>, QuestItemBoard, BasicQuestBase>(OnBoardSubmitSelection)
        );
        AddWishTalkHook(
            typeof(QuestItemBoard).GetMethod("AcceptDonation", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<QuestItemBoard>, QuestItemBoard>(OnBoardAcceptDonation)
        );
        AddWishTalkHook(
            typeof(QuestItemBoard).GetMethod("DeclineDonation", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<QuestItemBoard>, QuestItemBoard>(OnBoardDeclineDonation)
        );
    }

    /// <summary>
    /// Hook for QuestBoardInteractable.OnStartDialogue: the use of a board is recorded like dialogue about wishes. Before
    /// it turns wishes in, it waits for the members to agree in their boxes, and the wishes that not every one of them
    /// agrees to or can pay for stay on it (see <see cref="StartBoardTalk"/>).
    /// </summary>
    private void OnBoardStartDialogue(Action<QuestBoardInteractable> orig, QuestBoardInteractable self) {
        var resumed = _resumedBoardOpen;
        var holdTurnIns = false;
        HashSet<string>? leftOut = null;
        try {
            if (_everChecked && GetCurrentMarker() is { } marker) {
                // Runs again from UpdateWishCopyChecks once every member answered or the wait ended
                if (resumed == null && AskBeforeBoardTurnIns(self, marker, () => OnBoardStartDialogue(orig, self))) {
                    return;
                }

                holdTurnIns = StartBoardTalk(self, marker, resumed, out leftOut);
            } else if (resumed != null) {
                // The save stopped being shared while the board waited, so nothing is handed in for both
                holdTurnIns = true;
            }
        } catch (Exception e) {
            LogWishTalkError(e);

            // Handing wishes in without having checked the partner's copy would give them the wish for nothing
            holdTurnIns = _everChecked;
            leftOut = null;
        }

        if (!holdTurnIns && leftOut == null) {
            orig(self);
            return;
        }

        // Without wishes to turn in, the board opens its list instead
        if (holdTurnIns) {
            _boardTurnInBlockDepth++;
        }

        _boardTurnInsLeftOut = leftOut;
        try {
            orig(self);
        } finally {
            _boardTurnInsLeftOut = null;
            if (holdTurnIns) {
                _boardTurnInBlockDepth--;
            }
        }
    }

    /// <summary>
    /// Starts recording the use of a board. Its wishes that are ready to turn in are turned in once every member agreed,
    /// but for those that one of them is short for, which stay on the board.
    /// </summary>
    /// <param name="board">The board.</param>
    /// <param name="marker">The marker of the loaded save.</param>
    /// <param name="resumed">The opening that waited for the members' answers, or null if it didn't wait.</param>
    /// <param name="leftOut">The wishes that stay on the board while the others are turned in, or null.</param>
    /// <returns>Whether all the wishes that are ready to turn in stay on the board.</returns>
    private bool StartBoardTalk(
        QuestBoardInteractable board,
        CoopSaveMarker marker,
        BoardOpenHold? resumed,
        out HashSet<string>? leftOut
    ) {
        leftOut = null;
        var fsms = GetBoardFsms(board);
        EndWishTalk();

        var ready = new List<FullQuestBase>();
        foreach (var quest in GetBoardQuests(board)) {
            if (quest.GetIsReadyToTurnIn(true)) {
                ready.Add(quest);
            }
        }

        if (ready.Count == 0) {
            _wishTalk = new WishTalk(board, fsms, false);
            return false;
        }

        // A member started to turn in or donate here while the local hero walked up to the board
        if (GetMemberTalkingAt(board) is { } talker) {
            Chat(Lang.Pick(
                $"{talker.Username} is turning in or donating at this board right now, so it opens without " +
                "turning in wishes.",
                $"{talker.Username} 正在这块板子上交愿望或捐赠，所以这次只打开，不交愿望。"
            ));
            _wishTalk = new WishTalk(board, fsms, false);
            return true;
        }

        // Each of them pays and is rewarded, so all of them have to be in the save
        var missing = GetMissingMemberNames(marker);
        if (missing.Count > 0) {
            var names = JoinNames(missing);

            // Looking at the board again soon doesn't repeat why its wishes stay
            if (Time.unscaledTime >= _nextBoardHoldNoticeTime) {
                _nextBoardHoldNoticeTime = Time.unscaledTime + BoardHoldNoticeInterval;
                Chat(Lang.Pick(
                    $"{names} {(missing.Count == 1 ? "isn't" : "aren't")} in your {SaveWord()} yet, so this board opens " +
                    "without turning in its wishes. Each of you pays for them.",
                    $"{names} 还没进你们的{SaveWord()}，所以这块板子这次只打开，不交愿望（每个人都要出一份）。"
                ));
            }

            _wishTalk = new WishTalk(board, fsms, false);
            Logger.Info($"Wishes stay on the board '{board.name}', because not every member is in the save: {names}");
            return true;
        }

        if (resumed == null || !CanTurnInTogether(resumed)) {
            _wishTalk = new WishTalk(board, fsms, false);
            return true;
        }

        leftOut = GetBoardTurnInsLeftOut(ready, resumed);
        if (leftOut != null && leftOut.Count >= ready.Count) {
            // Nothing is left to turn in, so the board opens its list
            leftOut = null;
            _wishTalk = new WishTalk(board, fsms, false);
            return true;
        }

        resumed.WentThrough = true;
        var agreed = JoinNames(resumed.Members.Select(member => member.Name));
        Chat(Lang.Pick(
            resumed.Members.Count == 1
                ? $"{agreed} agreed, so you turn in together."
                : $"{agreed} all agreed, so you turn in together.",
            $"{agreed} 也同意了，一起交。"
        ));

        var talk = new WishTalk(board, fsms, true);
        _wishTalk = talk;
        SendToMembers(CreateWishTalkUpdate(CoopTargets.Everyone, talk.Scene, talk.Path, WishTalkStarted));
        Logger.Info($"Wishes are turned in at the board '{board.name}' with {agreed}, who agreed");
        return false;
    }

    /// <summary>
    /// Hook for QuestBoardInteractable.ProcessQueuedCompletions, which completes the next wish that the board took in and
    /// gives its reward itself.
    /// </summary>
    private void OnBoardProcessCompletions(Action<QuestBoardInteractable> orig, QuestBoardInteractable self) {
        _boardCompletionDepth++;

        // The reward is recorded from the wish, so what giving it makes isn't recorded again
        _talkGainDepth++;
        try {
            orig(self);
        } finally {
            _talkGainDepth--;
            _boardCompletionDepth--;
        }
    }

    /// <summary>
    /// Records the reward of a wish that a board just completed, which the board gives once the completion was shown,
    /// outside of any FSM, for the change of that wish.
    /// </summary>
    private void RecordBoardReward(FullQuestBase quest) {
        if (_wishTalk is not { Npc: QuestBoardInteractable } talk || talk.Changes.Count == 0 ||
            talk.Changes[talk.Changes.Count - 1] != quest.name) {
            return;
        }

        var reward = quest.RewardItem;
        var count = quest.RewardCount;
        if (reward == null || reward is BasicQuestBase || count <= 0) {
            return;
        }

        talk.AddItem(GetItemChangeKey(GetItemChange, reward), count, false);
    }

    /// <summary>
    /// Whether the board that the local player uses takes in a wish right now, from queueing it or accepting its
    /// donation until it is completed. The local player pays for it and gets its reward there.
    /// </summary>
    private bool IsTurningInAtBoard(string name) {
        if (_wishTalk?.Npc is not QuestBoardInteractable board || board == null) {
            return false;
        }

        if (BoardDonateQuestField?.GetValue(board) is FullQuestBase donation && donation != null &&
            donation.name == name) {
            return true;
        }

        if (BoardQueuedCompletionsField?.GetValue(board) is IEnumerable queued) {
            foreach (var entry in queued) {
                if (entry is FullQuestBase quest && quest != null && quest.name == name) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Hook for <see cref="FullQuestBase.GetIsReadyToTurnIn"/>: while a board opens without turning in wishes, no wish is
    /// ready to turn in at a board, and while it opens without the wishes that the partner is short for, those aren't.
    /// </summary>
    private bool OnGetIsReadyToTurnIn(Func<FullQuestBase, bool, bool> orig, FullQuestBase self, bool atQuestBoard) {
        if (atQuestBoard && (_boardTurnInBlockDepth > 0 ||
                             (_boardTurnInsLeftOut != null && self != null && _boardTurnInsLeftOut.Contains(self.name)))) {
            return false;
        }

        return orig(self!, atQuestBoard);
    }

    /// <summary>
    /// Hook for QuestItemBoard.SubmitQuestSelection: a wish that the partner turned in meanwhile is taken off the list
    /// instead of asking the local player to pay for it, and a question whether to donate is watched, so that it is taken
    /// down once the partner completes its wish. Whether the partner can pay a donation too is asked once the local
    /// player says yes (see CoopSave.WishCopyCheck).
    /// </summary>
    private void OnBoardSubmitSelection(
        Action<QuestItemBoard, BasicQuestBase> orig,
        QuestItemBoard self,
        BasicQuestBase quest
    ) {
        try {
            // It still shows, since the list is only drawn again once something on it was taken, and picking it asked
            // the local player to pay for a wish that is done
            if (_checkedMembers.Count > 0 && quest is FullQuestBase { IsCompleted: true } done && done != null &&
                BoardQuestActionedMethod != null && BoardFadeRoutineField?.GetValue(self) == null) {
                Chat(_checkedMembers.Count == 1
                    ? Lang.Pick(
                        $"{GetPartnerName()} already turned in this wish with you.",
                        $"这个愿望 {GetPartnerName()} 已经和你一起交过了。"
                    )
                    : Lang.Pick(
                        "Your teammates already turned in this wish with you.",
                        "这个愿望队友们已经和你一起交过了。"
                    ));
                BoardQuestActionedMethod.Invoke(self, null);
                return;
            }
        } catch (Exception e) {
            LogWishTalkError(e);
        }

        orig(self, quest);
        try {
            if (_checkedMembers.Count > 0 && quest is FullQuestBase { IsDonateType: true } donation && donation != null &&
                BoardYesNoQuestField?.GetValue(self) as FullQuestBase == donation) {
                _donationPrompt = self;
            }
        } catch (Exception e) {
            LogWishTalkError(e);
        }
    }

    /// <summary>
    /// Hook for QuestItemBoard.AcceptDonation: a donation needs every other member in the save, agreeing and able to pay
    /// too, since every player pays it, and none of them using the board themselves. Where they are doesn't matter: each
    /// of them is asked in a box, and their game looks at what it carries as they answer. The yes waits for their
    /// answers and runs again once they came (see CoopSave.WishCopyCheck). Otherwise the board goes back to its list. A
    /// wish that a member completed while the board asked is never paid again.
    /// </summary>
    private void OnBoardAcceptDonation(Action<QuestItemBoard> orig, QuestItemBoard self) {
        _donationPrompt = null;
        var resumed = _resumedDonation;
        try {
            if (BoardYesNoQuestField?.GetValue(self) is FullQuestBase { IsCompleted: true } done && done != null) {
                self.DeclineDonation();
                return;
            }

            // Pressing yes again while the members are being asked does nothing more
            if (resumed == null && _donationHold is { } waiting) {
                if (waiting.ItemBoard == self) {
                    return;
                }

                DropDonationHold("a donation at another board was said yes to");
            }

            if (_everChecked && GetCurrentMarker() is { } marker &&
                BoardYesNoQuestField?.GetValue(self) is FullQuestBase quest && quest != null) {
                if (!CanDonateTogether(self, quest, marker, out var board, out var members)) {
                    self.DeclineDonation();
                    return;
                }

                if (board != null && members is { Count: > 0 }) {
                    if (NeedsPartnerCopy(quest)) {
                        if (resumed == null) {
                            // Runs again from UpdateWishCopyChecks once every member answered or the wait ran out
                            AskBeforeDonation(self, quest, members, () => OnBoardAcceptDonation(orig, self));
                            return;
                        }

                        if (!CanPartnerPayDonation(quest, resumed)) {
                            self.DeclineDonation();
                            return;
                        }
                    }

                    StartDonationTalk(board, members, quest);
                    if (resumed != null) {
                        resumed.WentThrough = true;
                        var agreed = JoinNames(resumed.Members.Select(member => member.Name));
                        Chat(Lang.Pick(
                            resumed.Members.Count == 1
                                ? $"{agreed} agreed, so you donate together."
                                : $"{agreed} all agreed, so you donate together.",
                            $"{agreed} 也同意了，一起捐。"
                        ));
                    }
                }
            } else if (resumed != null) {
                // The save stopped being shared while the donation waited, so it isn't paid for both
                self.DeclineDonation();
                return;
            }
        } catch (Exception e) {
            LogWishTalkError(e);

            // A donation that goes through without having checked the partner's copy would give them the wish for
            // nothing
            if (_everChecked) {
                self.DeclineDonation();
                return;
            }
        }

        orig(self);
    }

    /// <summary>
    /// Hook for QuestItemBoard.DeclineDonation: the board goes back to its list, and closes when the list has nothing
    /// left. The game only ever goes back, because on its own the list keeps the wish that it asks about; the partner
    /// can take the last wishes off it meanwhile, by turning them in or accepting them, which used to leave the local
    /// player in front of a question with no way out. Answering no while the members are asked about a yes takes that
    /// yes back.
    /// </summary>
    private void OnBoardDeclineDonation(Action<QuestItemBoard> orig, QuestItemBoard self) {
        if (_donationPrompt == self) {
            _donationPrompt = null;
        }

        if (_donationHold is { } waiting && waiting.ItemBoard == self) {
            DropDonationHold("it was taken back at the board");
        }

        var closing = false;
        try {
            if (self.AvailableQuestsCount <= 0 && BoardCloseMethod != null) {
                closing = true;
                if (BoardYesNoQuestField?.GetValue(self) is FullQuestBase quest && quest != null) {
                    self.HideCurrencyCounters(quest);
                }

                BoardYesNoQuestField?.SetValue(self, null);

                // A change of what the board shows that closing cuts off never finishes, and the board never took input
                // again the next time it opened
                if (BoardFadeRoutineField?.GetValue(self) is Coroutine fade) {
                    self.StopCoroutine(fade);
                    BoardFadeRoutineField.SetValue(self, null);
                }

                BoardCloseMethod.Invoke(self, null);
                return;
            }
        } catch (Exception e) {
            LogWishTalkError(e);

            // The game's own way back would hide the counters of a question that isn't there any more, and throw
            if (closing) {
                return;
            }
        }

        orig(self);
    }

    /// <summary>
    /// Takes down the question of a board whether to donate once the partner completed the wish that it asks about, as
    /// the chat about their turn-in says, so the local player isn't asked to pay for a wish that is done.
    /// </summary>
    private void UpdateDonationPrompt() {
        if (_donationPrompt is not { } board) {
            return;
        }

        // Not by the state of the board: it only switches to the question once the list faded out
        if (board == null || BoardYesNoQuestField?.GetValue(board) is not FullQuestBase quest || quest == null) {
            _donationPrompt = null;
            return;
        }

        // Only once the question is up: the board takes nothing while it fades from one to the other, and going back or
        // closing in the middle of that left it half way
        if (quest.IsCompleted && BoardFadeRoutineField?.GetValue(board) == null) {
            Logger.Info($"The donation '{quest.name}' that the board asked about was completed, so the board stops asking");
            board.DeclineDonation();
        }
    }

    /// <summary>
    /// Checks that a donation at a board can go through with every other member: in the save, and none of them using the
    /// board themselves. Where they are doesn't matter, since each of them is asked in a box (CoopSave.WishCopyCheck).
    /// The local player hears why not.
    /// </summary>
    /// <param name="itemBoard">The list of the board that asked.</param>
    /// <param name="quest">The wish that the donation completes.</param>
    /// <param name="marker">The marker of the loaded save.</param>
    /// <param name="board">The board, or null if it can't be found, in which case the members don't pay.</param>
    /// <param name="members">The members who pay too, or null if they don't.</param>
    /// <returns>Whether the donation may go through.</returns>
    private bool CanDonateTogether(
        QuestItemBoard itemBoard,
        FullQuestBase quest,
        CoopSaveMarker marker,
        out QuestBoardInteractable? board,
        out List<ClientPlayerData>? members
    ) {
        members = null;
        board = FindBoard(itemBoard);
        if (board == null) {
            Logger.Warn($"Could not find the board of the donation '{quest.name}', so the members don't pay it");
            return true;
        }

        if (GetMemberTalkingAt(board) is { } talker) {
            Chat(Lang.Pick(
                $"{talker.Username} is turning in or donating at this board right now. Donate once they are done.",
                $"{talker.Username} 正在这块板子上交愿望或捐赠，等交完再捐。"
            ));
            return false;
        }

        var missing = GetMissingMemberNames(marker);
        if (missing.Count > 0) {
            var names = JoinNames(missing);
            var one = missing.Count == 1;
            Chat(marker.Members.Count <= 1
                ? Lang.Pick(
                    $"{names} isn't in your {SaveWord()} yet. You can donate once they are, since both of you pay.",
                    $"{names} 还没进你们的{SaveWord()}，进来了才能一起捐（两个人都要出一份）。"
                )
                : Lang.Pick(
                    one
                        ? $"{names} isn't in your {SaveWord()} yet. You can donate once they are, since all of you pay."
                        : $"{names} aren't in your {SaveWord()} yet. You can donate once they are, since all of you pay.",
                    $"{names} 还没进你们的{SaveWord()}，进来了才能一起捐（每个人都要出一份）。"
                ));
            return false;
        }

        members = GetCheckedMembers();
        return true;
    }

    /// <summary>
    /// Records a donation that goes through with the use of its board, which the members can't use until it went
    /// through.
    /// </summary>
    private void StartDonationTalk(QuestBoardInteractable board, List<ClientPlayerData> members, FullQuestBase quest) {
        // The use of the board may have stopped recording while its list stayed open for long
        var talk = _wishTalk;
        if (talk == null || talk.Npc != board) {
            EndWishTalk();
            talk = new WishTalk(board, GetBoardFsms(board), true);
            _wishTalk = talk;
            SendToMembers(CreateWishTalkUpdate(CoopTargets.Everyone, talk.Scene, talk.Path, WishTalkStarted));
        } else if (!talk.IsKey) {
            talk.IsKey = true;
            SendToMembers(CreateWishTalkUpdate(CoopTargets.Everyone, talk.Scene, talk.Path, WishTalkStarted));
        }

        Logger.Info(
            $"Donation '{quest.name}' goes through, paid by {JoinNames(members.Select(member => member.Username))} too"
        );
    }

    /// <summary>
    /// Finds the board that shows a board list, which isn't a child of the board.
    /// </summary>
    private QuestBoardInteractable? FindBoard(QuestItemBoard itemBoard) {
        if (_wishTalk?.Npc is QuestBoardInteractable talkBoard && talkBoard != null &&
            (BoardItemBoardField?.GetValue(talkBoard) as QuestItemBoard) == itemBoard) {
            return talkBoard;
        }

        foreach (var board in UnityEngine.Object.FindObjectsByType<QuestBoardInteractable>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None
                 )) {
            if (board != null && (BoardItemBoardField?.GetValue(board) as QuestItemBoard) == itemBoard) {
                return board;
            }
        }

        return null;
    }

    /// <summary>
    /// The member whose key dialogue or use of a board is with a character or board, or null.
    /// </summary>
    private ClientPlayerData? GetMemberTalkingAt(NPCControlBase npc) {
        foreach (var pair in _partnerTalks) {
            if (pair.Value.Npc is { } talkNpc && talkNpc != null && talkNpc == npc &&
                _playerData.TryGetValue(pair.Key, out var member)) {
                return member;
            }
        }

        return null;
    }

    /// <summary>
    /// The names of the members of the save who aren't checked in with the local game: not connected, or not in the
    /// save yet. They are named from the marker.
    /// </summary>
    private List<string> GetMissingMemberNames(CoopSaveMarker marker) {
        return MatchMembers(marker)
            .Where(match => match.Player == null || !_checkedMembers.Contains(match.Player.Id))
            .Select(match => match.Member.Name)
            .ToList();
    }

    /// <summary>
    /// Whether the list of a board is open, or the question whether to donate that it shows. A list whose panel can't
    /// be read counts as open.
    /// </summary>
    private static bool IsBoardListOpen(QuestItemBoard itemBoard) {
        return BoardPaneField?.GetValue(itemBoard) is not InventoryPaneBase pane || pane == null || pane.IsPaneActive;
    }

    /// <summary>
    /// The full wishes that a board lists.
    /// </summary>
    private static IEnumerable<FullQuestBase> GetBoardQuests(QuestBoardInteractable board) {
        if (board.Quests == null) {
            yield break;
        }

        foreach (var group in board.Quests) {
            if (group == null) {
                continue;
            }

            foreach (var quest in group.GetQuests()) {
                if (quest is FullQuestBase fullQuest && fullQuest != null) {
                    yield return fullQuest;
                }
            }
        }
    }

    /// <summary>
    /// The FSMs that run what a board does when wishes are turned in or donated, like its hand-in sequence.
    /// </summary>
    private static HashSet<PlayMakerFSM> GetBoardFsms(QuestBoardInteractable board) {
        var fsms = new HashSet<PlayMakerFSM>();
        if (BoardHandInFsmField?.GetValue(board) is PlayMakerFSM handIn && handIn != null) {
            fsms.Add(handIn);
        }

        foreach (var fsm in board.GetComponents<PlayMakerFSM>()) {
            if (fsm != null) {
                fsms.Add(fsm);
            }
        }

        return fsms;
    }
}
