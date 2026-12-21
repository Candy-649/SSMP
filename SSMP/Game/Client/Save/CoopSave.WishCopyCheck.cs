using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Asking the other members at the moment that wishes are turned in or donated to at a board, which takes a full copy
/// from each of them and rewards each. Whether the partner had theirs used to be read from amounts that their game
/// pushed whenever they changed. One push that never arrived, like one that came while the local game was riding between
/// rooms, which drops what arrives meanwhile, then kept a partner who had plenty "short" until their amount changed
/// again. So nothing about the partner's bag is kept any more: each member is asked in a box, wherever they are, and
/// what they carry comes with their yes, as their game looks at it then.
/// A donation waits at the board for their answers (the user's rule of 2026-11-01: "捐钱修建可以改成远程弹窗"), and so does the
/// opening of a board that has wishes ready to turn in, which needed every member close by before (USER 12-21 "一个交付祈愿
/// 为啥一定要等我朋友靠近我才能交", then "那个交付祈愿改掉吧，改成远程弹窗").
/// A character's own turn-in needs no question of its own, because the partner says yes at their own prompt, and
/// their game answers no at once, with what it has, when its own copy is short (see CoopSave.WishConfirm).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long, in seconds, a turn-in or a donation at a board waits for the members' answers. Their games always
    /// answer: a question waits there at most <see cref="WishConfirmTimeout"/> for a moment when it can be shown, and is
    /// then in front of them for at most as long again, so this only runs out when the connection lost an answer.
    /// </summary>
    private const float BoardAgreeTimeout = 2 * WishConfirmTimeout + 5f;

    /// <summary>
    /// The index of the target in an answer for a wish that the answering save completed already, whose turn-in takes
    /// nothing from that save.
    /// </summary>
    private const int CopyOfCompletedWish = -1;

    /// <summary>
    /// How many wishes that the partner is short for are named in chat at most, one line each.
    /// </summary>
    private const int MaxShortCopyNotices = 3;

    /// <summary>
    /// The opening of a board that waits for the members' answers, or null.
    /// </summary>
    private BoardOpenHold? _boardOpenHold;

    /// <summary>
    /// The opening of a board that runs again now that the members answered or the wait ended, or null.
    /// </summary>
    private BoardOpenHold? _resumedBoardOpen;

    /// <summary>
    /// The donation that waits for the members' answers, or null.
    /// </summary>
    private DonationHold? _donationHold;

    /// <summary>
    /// The donation that runs again now that the members answered or the wait ran out, or null.
    /// </summary>
    private DonationHold? _resumedDonation;

    /// <summary>
    /// The wishes that the board opening right now leaves on it because the partner is short of what they take, or
    /// null.
    /// </summary>
    private HashSet<string>? _boardTurnInsLeftOut;

    /// <summary>
    /// Whether handing a wish in takes something from the partner too, which their game is asked about first. A wish
    /// that the check left completed in only one save is handed in with the local copy alone.
    /// </summary>
    private bool NeedsPartnerCopy(FullQuestBase quest) {
        if (_differentWishNames.Contains(quest.name)) {
            return false;
        }

        foreach (var target in quest.Targets) {
            if (IsTakenFromEach(target)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a target of a wish is something that its turn-in takes from each player, like money or items. A
    /// delivery runs against time for each carrier on their own.
    /// </summary>
    private static bool IsTakenFromEach(FullQuestBase.QuestTarget target) {
        return target.Counter != null && target.Count > 0 && target.Counter is not DeliveryQuestItem &&
               target.Counter.CanConsume;
    }

    /// <summary>
    /// Finds the first thing that a wish takes from each player which a copy is short of.
    /// </summary>
    /// <param name="quest">The wish.</param>
    /// <param name="amounts">How much the copy has of each target of the wish, or null when that isn't known.</param>
    /// <param name="amount">How much the copy has of it, or -1 when that isn't known.</param>
    /// <param name="needed">How much the wish takes of it.</param>
    /// <param name="counter">What the wish counts it with.</param>
    /// <returns>Whether the copy is short of something that the wish takes.</returns>
    private static bool LacksCopy(
        FullQuestBase quest,
        int[]? amounts,
        out int amount,
        out int needed,
        out QuestTargetCounter? counter
    ) {
        var targets = quest.Targets;
        for (var i = 0; i < targets.Count; i++) {
            var target = targets[i];
            if (!IsTakenFromEach(target)) {
                continue;
            }

            amount = amounts != null && i < amounts.Length ? amounts[i] : -1;
            if (amount >= target.Count) {
                continue;
            }

            needed = target.Count;
            counter = target.Counter;
            return true;
        }

        amount = 0;
        needed = 0;
        counter = null;
        return false;
    }

    /// <summary>
    /// Says how short a copy is, for chat: loose rosaries are named as such, because rosaries on strings don't count
    /// until they are broken off, so a player can have plenty and still be short.
    /// </summary>
    /// <param name="who">The player who is short, or null for the local player.</param>
    /// <param name="amount">How much they have, or -1 when their game didn't say.</param>
    /// <param name="needed">How much it takes.</param>
    /// <param name="counter">What the wish counts it with.</param>
    private static string DescribeShortCopy(string? who, int amount, int needed, QuestTargetCounter? counter) {
        if (amount < 0) {
            return Lang.Pick(
                $"{who}'s game didn't say what they carry for this.",
                $"{who} 那边没说身上有多少。"
            );
        }

        var rosaries = counter is QuestTargetCurrency { CurrencyType: CurrencyType.Money };
        if (who == null) {
            return rosaries
                ? Lang.Pick(
                    $"You have only {amount} of the {needed} loose rosaries this takes (rosaries on strings only count " +
                    "once they are broken off).",
                    $"你身上的念珠只有 {amount}/{needed}（念珠串不算，要先拆开）。"
                )
                : Lang.Pick(
                    $"You have only {amount} of the {needed} this takes.",
                    $"你身上只有 {amount}/{needed}。"
                );
        }

        return rosaries
            ? Lang.Pick(
                $"{who} has only {amount} of the {needed} loose rosaries this takes (rosaries on strings only count " +
                "once they are broken off).",
                $"{who} 身上的念珠只有 {amount}/{needed}（念珠串不算，要先拆开）。"
            )
            : Lang.Pick(
                $"{who} has only {amount} of the {needed} this takes.",
                $"{who} 身上只有 {amount}/{needed}。"
            );
    }

    /// <summary>
    /// Adds what the local save carries for a wish to an update: an entry for each target, or one entry that says the
    /// wish is completed here, so its turn-in takes nothing from this save.
    /// </summary>
    private static void AddCopyEntries(CoopSaveUpdate update, FullQuestBase quest, PlayerData playerData) {
        if (quest.IsCompleted) {
            update.WishNames.Add(quest.name);
            update.WishValues.Add(CopyOfCompletedWish);
            update.Amounts.Add(0);
            return;
        }

        var amounts = GetLocalWishProgress(quest, playerData.QuestCompletionData.GetData(quest.name));
        for (var i = 0; i < amounts.Length; i++) {
            update.WishNames.Add(quest.name);
            update.WishValues.Add(i);
            update.Amounts.Add(amounts[i]);
        }
    }

    /// <summary>
    /// Reads what the partner carries for wishes from an update with entries of <see cref="AddCopyEntries"/>.
    /// </summary>
    private static PartnerCopies ReadCopies(CoopSaveUpdate update) {
        var copies = new PartnerCopies();
        for (var i = 0; i < update.WishNames.Count && i < update.WishValues.Count && i < update.Amounts.Count; i++) {
            var name = update.WishNames[i];
            var index = update.WishValues[i];
            if (index == CopyOfCompletedWish) {
                copies.Completed.Add(name);
                continue;
            }

            if (index < 0 || index >= MaxWishTargets) {
                continue;
            }

            if (!copies.Amounts.TryGetValue(name, out var amounts) || amounts.Length <= index) {
                // A target that the answer skipped counts as one whose amount isn't known
                var grown = new int[index + 1];
                for (var j = 0; j < grown.Length; j++) {
                    grown[j] = -1;
                }

                amounts?.CopyTo(grown, 0);
                amounts = grown;
                copies.Amounts[name] = amounts;
            }

            amounts[index] = update.Amounts[i];
        }

        return copies;
    }

    /// <summary>
    /// Goes on with a turn-in or a donation that waited for the members once they answered or the wait ended. Not while
    /// the game is paused, which would open the board under the pause menu.
    /// </summary>
    private void UpdateWishCopyChecks() {
        if (global::GameManager.instance is { } gameManager && gameManager.IsGamePaused()) {
            return;
        }

        if (_boardOpenHold is { } open) {
            // The hero is held at the board meanwhile, with nothing on it to say no to yet, so the wait has a way out of
            // its own. It ends as well once a member who has yet to answer is gone
            open.TakenBack |= _modSettings.Keybinds.CoopLeave.WasPressed;
            if (open.TakenBack || open.IsDue || open.Members.Exists(
                    member => !open.IsAnswered(member.Id) && !_checkedMembers.Contains(member.Id)
                )) {
                EndBoardWait(open);
            }
        }

        if (_donationHold is { IsDue: true } donation) {
            _donationHold = null;

            // The board asks about the donation until it is answered, so a question that was answered, taken down or
            // went away with its room meanwhile has nothing left to go on with. The members whose boxes are still
            // open, or who said yes, hear when it didn't go through.
            if (donation.ItemBoard != null && IsBoardListOpen(donation.ItemBoard) &&
                BoardYesNoQuestField?.GetValue(donation.ItemBoard) as FullQuestBase == donation.Quest) {
                _resumedDonation = donation;
                try {
                    donation.Proceed();
                } finally {
                    _resumedDonation = null;
                    if (!donation.WentThrough) {
                        TellHoldIsOver(donation, WishConfirmDonate);
                    }
                }
            } else {
                Logger.Info($"The donation '{donation.Quest.name}' was no longer asked about when the members answered");
                TellHoldIsOver(donation, WishConfirmDonate);
            }
        }
    }

    /// <summary>
    /// Forgets the turn-ins and the donation that wait for the members, whose board went away with the room.
    /// </summary>
    private void ResetWishCopyChecks() {
        if (_boardOpenHold is { } open) {
            _boardOpenHold = null;
            Logger.Info($"No {open.What}: the board that waited for the members went away with the room");
            TellHoldIsOver(open, WishConfirmBoard);
        }

        DropDonationHold("its board went away with the room");
    }

    /// <summary>
    /// Ends the wait of the opening of a board for the members: the board opens, with or without the wishes, because the
    /// hero stands in its dialogue until it does. The members hear when nothing was turned in.
    /// </summary>
    private void EndBoardWait(BoardOpenHold open) {
        _boardOpenHold = null;

        // A player who ended the wait doesn't turn the wishes in now, so what this game agreed to for them is taken back
        // where a member still waits for others: nobody pays for what they didn't agree to
        if (open.TakenBack) {
            foreach (var (id, key) in open.AgreedTo) {
                SendConfirmAnswer(id, key, false);
            }
        }

        _resumedBoardOpen = open;
        try {
            open.Proceed();
        } finally {
            _resumedBoardOpen = null;
        }

        if (!open.WentThrough) {
            TellHoldIsOver(open, WishConfirmBoard);
        }
    }

    /// <summary>
    /// What the line on the screen says while the opening of a board waits for the members (see UpdateHoldPrompt).
    /// </summary>
    private string DescribeBoardWait(BoardOpenHold open) {
        var names = JoinNames(open.GetUnansweredNames());
        return Lang.Pick(
            $"Waiting for {names} to agree to turn in wishes together. Press {LeaveKeyName} to open the board without " +
            "turning them in",
            $"等 {names} 同意一起交愿望。按 {LeaveKeyName} 不等了，先看板子"
        );
    }

    /// <summary>
    /// Forgets the donation that waits for the members, if any, and tells them it is over.
    /// </summary>
    /// <param name="why">Why, for the log.</param>
    private void DropDonationHold(string why) {
        if (_donationHold is not { } donation) {
            return;
        }

        _donationHold = null;
        Logger.Info($"The donation '{donation.Quest.name}' stops waiting for the members: {why}");
        TellHoldIsOver(donation, WishConfirmDonate);
    }

    /// <summary>
    /// Asks the members in a box, wherever they are, to agree to turning in the wishes that are ready on a board as it
    /// opens, which waits for their answers: the opening runs again once they came (see
    /// <see cref="UpdateWishCopyChecks"/>). Nobody is asked while a member uses the board or isn't in the save, because
    /// then it opens without turning anything in (see <see cref="StartBoardTalk"/>).
    /// </summary>
    /// <returns>Whether the opening of the board waits for the answers.</returns>
    private bool AskBeforeBoardTurnIns(QuestBoardInteractable board, CoopSaveMarker marker, Action proceed) {
        var wishes = GetBoardQuests(board)
            .Where(quest => quest.GetIsReadyToTurnIn(true))
            .Select(quest => quest.name)
            .ToList();
        if (wishes.Count == 0 || GetMemberTalkingAt(board) != null || GetMissingMemberNames(marker).Count > 0) {
            return false;
        }

        var ask = CreateConfirm(WishConfirmBoard);
        ask.WishNames.AddRange(wishes);
        SendToMembers(ask);
        Logger.Info(
            $"The board '{board.name}' waits for {GetCheckedNames()} to agree to {wishes.Count} wishes, asked in a box " +
            $"wherever they are: {string.Join(", ", wishes)}"
        );

        // Last, so that nothing above throwing can leave the board both opened and waiting
        _boardOpenHold = new BoardOpenHold(ask.Key, GetCheckedMembers(), wishes, board, proceed);

        // The first thing that the board does as it opens, which it does again then: it takes the hero, whom the walk up
        // to it has just let go. Free, they could walk away from it, or talk to it again, which asked the members anew
        board.DisableInteraction();

        // A member who came to a board first and asked about the same, whose question waited here for a moment when it
        // can be shown as the hero walked up to this one, needs no box any more
        if (_pendingConfirmAsk is { } waiting &&
            AgreeToBoardWithoutAsking(waiting.PartnerId, waiting.PartnerName, waiting.Update)) {
            _pendingConfirmAsk = null;
        }

        return true;
    }

    /// <summary>
    /// Whether the members' answers let the opening of a board that waited for them turn its wishes in, telling the
    /// local player why not.
    /// </summary>
    private bool CanTurnInTogether(BoardOpenHold resumed) {
        if (resumed.TakenBack) {
            Logger.Info(
                $"The board '{resumed.Board.name}' opens without turning in, as the wait for the members ended here"
            );
            return false;
        }

        if (WhyNotAgreed(resumed, Lang.Pick("so the wishes stay on the board", "所以愿望先留在板子上")) is not { } why) {
            return true;
        }

        Chat(why);
        return false;
    }

    /// <summary>
    /// Why what waited at a board can't go through by the answers of the members, for the message to the local player,
    /// or null when every one of them agreed.
    /// </summary>
    /// <param name="hold">What waited.</param>
    /// <param name="so">What comes of it, for the message.</param>
    private string? WhyNotAgreed(BoardHold hold, string so) {
        // A member who came into the save while the others were asked would pay without having been asked
        var unasked = GetCheckedMembers().FindAll(member => !hold.IsAsked(member.Id));
        if (unasked.Count > 0) {
            var newNames = JoinNames(unasked.Select(member => member.Username));
            Logger.Info($"No {hold.What}, because {newNames} came in after the question");
            return Lang.Pick(
                $"{newNames} came in while the others were asked, {so}. Do it again to ask everyone.",
                $"{newNames} 是刚进来的，还没问过，{so}。再来一次就会问到所有人。"
            );
        }

        foreach (var (id, name) in hold.Members) {
            if (hold.Refusals.TryGetValue(id, out var no)) {
                Logger.Info($"No {hold.What}, because {name} answered {DescribeAnswerForLog(no)}");
                return DescribeNoNobodyGave(name, no.Part) ?? Lang.Pick(
                    $"{name} didn't agree, {so}.",
                    $"{name} 没有同意，{so}。"
                );
            }
        }

        var silent = hold.GetUnansweredNames();
        if (silent.Count == 0) {
            return null;
        }

        var names = JoinNames(silent);
        Logger.Info($"No {hold.What}, because the games of {names} didn't answer");
        return Lang.Pick(
            $"No answer came from the game of {names} (the connection may be lagging), {so}. Try again in a moment.",
            $"没及时收到 {names} 那边的回应（可能是网络卡了），{so}。过一会儿再试。"
        );
    }

    /// <summary>
    /// Finds the wishes ready on a board that any member is short of, by what came with their yes, which stay on the
    /// board this time, and tells the local player why. So do those that only became ready as the members were asked.
    /// </summary>
    /// <returns>The wishes that stay on the board, or null if none does.</returns>
    private HashSet<string>? GetBoardTurnInsLeftOut(List<FullQuestBase> ready, BoardOpenHold resumed) {
        var leftOut = new HashSet<string>(StringComparer.Ordinal);
        var notices = 0;
        foreach (var quest in ready) {
            if (!resumed.Wishes.Contains(quest.name)) {
                leftOut.Add(quest.name);
                continue;
            }

            if (!NeedsPartnerCopy(quest)) {
                continue;
            }

            foreach (var (id, name) in resumed.Members) {
                if (!resumed.Copies[id].Lacks(quest, out var amount, out var needed, out var counter)) {
                    continue;
                }

                leftOut.Add(quest.name);
                Logger.Info(
                    $"The wish '{quest.name}' stays on the board, because {name} has " +
                    (amount < 0 ? "an amount that their game didn't say" : $"{amount}") + $" of the {needed} it takes"
                );
                if (notices < MaxShortCopyNotices) {
                    notices++;
                    var wish = quest.GetPopupName();
                    Chat(DescribeShortCopy(name, amount, needed, counter) + (resumed.Members.Count == 1
                        ? Lang.Pick(
                            $" So \"{wish}\" stays on the board this time. Both of you pay one to hand it in.",
                            $"所以「{wish}」这次留在板子上没交。要交的话，你们两个各出一份。"
                        )
                        : Lang.Pick(
                            $" So \"{wish}\" stays on the board this time. Each of you pays one to hand it in.",
                            $"所以「{wish}」这次留在板子上没交。要交的话，每个人各出一份。"
                        )));
                }

                break;
            }
        }

        return leftOut.Count > 0 ? leftOut : null;
    }

    /// <summary>
    /// Whether a question of a member is about turning in wishes at a board.
    /// </summary>
    private static bool IsBoardAsk(CoopSaveUpdate ask) {
        return ask.Records.Count > 0 && ask.Records[0] == WishConfirmBoard;
    }

    /// <summary>
    /// The wishes that a member asks to turn in at a board that this save turns in with them: those that it hasn't
    /// completed and isn't short for, as its bag is right now.
    /// </summary>
    private List<FullQuestBase> GetWishesToTurnInWith(CoopSaveUpdate ask) {
        var wishes = new List<FullQuestBase>();
        if (PlayerData.instance is not { } playerData) {
            return wishes;
        }

        foreach (var name in ask.WishNames) {
            if (FindQuest(name) is not { IsCompleted: false } quest) {
                continue;
            }

            var amounts = GetLocalWishProgress(quest, playerData.QuestCompletionData.GetData(name));
            if (!NeedsPartnerCopy(quest) || !LacksCopy(quest, amounts, out _, out _, out _)) {
                wishes.Add(quest);
            }
        }

        return wishes;
    }

    /// <summary>
    /// Agrees to a turn-in of a member at a board without a box where there is nothing to ask the local player: they
    /// stand at a board waiting for this member to agree to the same themselves, or none of the wishes is turned in with
    /// this save, as it is short for them or has them done, in which case those that it is short for stay on the board.
    /// </summary>
    /// <returns>Whether it was answered.</returns>
    private bool AgreeToBoardWithoutAsking(ushort partnerId, string partnerName, CoopSaveUpdate update) {
        if (!IsBoardAsk(update)) {
            return false;
        }

        var sameHere = _boardOpenHold is { } mine && mine.IsAsked(partnerId) &&
                       mine.Wishes.Exists(update.WishNames.Contains)
            ? _boardOpenHold
            : null;
        if (sameHere == null && GetWishesToTurnInWith(update).Count > 0) {
            return false;
        }

        sameHere?.AgreedTo.Add((partnerId, update.Key));
        SendBoardYes(partnerId, update, YesWithoutBox);
        Logger.Info(
            $"Agreed to turn in wishes at the board of {partnerName} without asking, because " +
            (sameHere != null ? "the local player waits for the same here" : "this save turns none of them in with them")
        );
        return true;
    }

    /// <summary>
    /// Tells a member that the local player agreed to turn in wishes at a board with them, with what this save carries
    /// for each right now.
    /// </summary>
    /// <param name="partnerId">The member.</param>
    /// <param name="ask">Their question.</param>
    /// <param name="why">What the yes says with it when nobody gave it (<see cref="YesWithoutBox"/>), or 0.</param>
    private void SendBoardYes(ushort partnerId, CoopSaveUpdate ask, ushort why = 0) {
        var answer = new CoopSaveUpdate {
            TargetId = partnerId,
            Kind = CoopSaveUpdateKind.WishConfirm,
            PartCount = WishConfirmYes,
            Key = ask.Key,
            Part = why
        };
        if (PlayerData.instance is { } playerData) {
            foreach (var name in ask.WishNames) {
                // A wish that this game can't find is left out, which the partner's game reads as an amount it doesn't
                // know
                if (FindQuest(name) is { } quest) {
                    AddCopyEntries(answer, quest, playerData);
                }
            }
        }

        Send(answer);
    }

    /// <summary>
    /// What the box says that asks the local player to turn in wishes at a board with a member.
    /// </summary>
    private string DescribeBoardAsk(string partnerName, List<FullQuestBase> wishes) {
        var each = wishes.ConvertAll(quest => {
            var wish = quest.GetPopupName();
            var cost = DescribeCost(quest);
            return cost.Length == 0
                ? Lang.Pick($"\"{wish}\"", $"「{wish}」")
                : Lang.Pick($"\"{wish}\" (each of you pays {cost})", $"「{wish}」（每人出 {cost}）");
        });
        return _checkedMembers.Count <= 1
            ? Lang.Pick(
                $"{partnerName} wants to turn in {string.Join(", ", each)} with you. Agree?",
                $"{partnerName} 想和你一起交愿望：{string.Join("、", each)}。同意吗？"
            )
            : Lang.Pick(
                $"{partnerName} wants to turn in {string.Join(", ", each)} with all of you. Agree?",
                $"{partnerName} 想和大家一起交愿望：{string.Join("、", each)}。同意吗？"
            );
    }

    /// <summary>
    /// Asks the members in a box, wherever they are, to agree to a donation that the local player said yes to, which
    /// waits for their answers: the yes runs again once they came (see <see cref="UpdateWishCopyChecks"/>). The board
    /// keeps asking meanwhile, and answering no there takes the yes back. Each member's game looks at what it carries
    /// as it answers (CoopSave.WishConfirm).
    /// </summary>
    private void AskBeforeDonation(
        QuestItemBoard itemBoard,
        FullQuestBase quest,
        List<ClientPlayerData> members,
        Action proceed
    ) {
        var ask = CreateConfirm(WishConfirmDonate);
        ask.WishNames.Add(quest.name);
        SendToMembers(ask);

        var names = JoinNames(members.Select(member => member.Username));
        Chat(Lang.Pick(
            $"Waiting for {names} to agree to donate together.",
            $"正在等 {names} 同意一起捐。"
        ));
        Logger.Info($"The donation '{quest.name}' waits for {names} to agree, asked in a box wherever they are");

        // Last, so that nothing above throwing can leave the donation both declined and waiting
        _donationHold = new DonationHold(ask.Key, members, itemBoard, quest, proceed);
    }

    /// <summary>
    /// Whether the members' answers let a donation that waited for them go through, telling the local player why not.
    /// A member who said yes had their game look at what they carry as they said it.
    /// </summary>
    /// <param name="quest">The wish that the donation completes.</param>
    /// <param name="resumed">The donation that waited.</param>
    private bool CanPartnerPayDonation(FullQuestBase quest, DonationHold resumed) {
        // A member whose game found their own copy short said what it has
        foreach (var (id, name) in resumed.Members) {
            if (!resumed.Refusals.TryGetValue(id, out var no) || no.WishValues.Count == 0 ||
                !ReadCopies(no).Lacks(quest, out var amount, out var needed, out var counter)) {
                continue;
            }

            Chat(DescribeShortCopy(name, amount, needed, counter) + (resumed.Members.Count == 1
                ? Lang.Pick(
                    " So nothing was donated. Both of you pay the donation.",
                    "所以这次没捐。捐赠需要你们两个各出一份。"
                )
                : Lang.Pick(
                    " So nothing was donated. Each of you pays the donation.",
                    "所以这次没捐。捐赠需要每个人各出一份。"
                )));
            Logger.Info(
                $"The donation '{quest.name}' didn't go through, because {name} has " +
                (amount < 0 ? "an amount that their game didn't say" : $"{amount}") + $" of the {needed} it takes"
            );
            return false;
        }

        if (WhyNotAgreed(resumed, Lang.Pick("so nothing was donated", "所以这次没捐")) is not { } why) {
            return true;
        }

        Chat(why);
        return false;
    }

    /// <summary>
    /// Takes a member's answer to the box that asked them about what waits at a board here, a donation or a turn-in.
    /// </summary>
    /// <returns>Whether the answer was about it.</returns>
    private bool TakeBoardAnswer(ClientPlayerData player, CoopSaveUpdate update) {
        BoardHold? hold = _donationHold?.Key == update.Key ? _donationHold
            : _boardOpenHold?.Key == update.Key ? _boardOpenHold
            : null;
        if (hold == null) {
            return false;
        }

        // A no after a yes takes back one that a game gave by itself (see EndBoardWait)
        if (update.PartCount != WishConfirmYes) {
            hold.Agreed.Remove(player.Id);
        }

        if (!hold.IsAsked(player.Id) || hold.IsAnswered(player.Id)) {
            return true;
        }

        Logger.Info(
            $"{player.Username} answered {DescribeAnswerForLog(update)} about {hold.What}, " +
            $"{Time.unscaledTime - hold.Started:0.0} s after the question"
        );
        if (update.PartCount != WishConfirmYes) {
            hold.Refusals[player.Id] = update;
            return true;
        }

        if (hold is BoardOpenHold open) {
            var copies = ReadCopies(update);
            if (update.Part == YesSaveHasIt) {
                copies.Completed.UnionWith(open.Wishes);
            }

            open.Copies[player.Id] = copies;
        }

        hold.Agreed.Add(player.Id);
        if (update.Part is YesSaveHasIt or YesWithoutBox) {
            hold.AgreedWithoutBox.Add(player.Id);
        }

        var missing = hold.GetUnansweredNames();
        if (missing.Count > 0) {
            ChatStillWaiting(player.Username, missing);
        }

        return true;
    }

    /// <summary>
    /// Tells the members who were asked about a donation or a turn-in at a board that didn't go through that it is
    /// over, so that a box still open for it closes and a member who said yes hears that nothing was taken. A member who
    /// said no knows already, and one whose game said yes by itself saw no box to hear about.
    /// </summary>
    /// <param name="hold">What didn't go through.</param>
    /// <param name="kind">The kind of question that they were asked.</param>
    private void TellHoldIsOver(BoardHold hold, string kind) {
        foreach (var (id, _) in hold.Members) {
            if (hold.Refusals.ContainsKey(id) || hold.AgreedWithoutBox.Contains(id)) {
                continue;
            }

            var gone = new CoopSaveUpdate {
                TargetId = id,
                Kind = CoopSaveUpdateKind.WishConfirm,
                PartCount = WishConfirmGone,
                Key = hold.Key
            };
            gone.Records.Add(kind);
            Send(gone);
        }
    }

    /// <summary>
    /// What a turn-in or a donation of a wish takes from each player, for the box that asks a member about it, in the
    /// words of the game, or an empty string when it takes nothing.
    /// </summary>
    private static string DescribeCost(FullQuestBase quest) {
        var parts = new List<string>();
        foreach (var target in quest.Targets) {
            if (!IsTakenFromEach(target)) {
                continue;
            }

            parts.Add(target.Counter switch {
                QuestTargetCurrency { CurrencyType: CurrencyType.Money } => Lang.Pick(
                    $"{target.Count} rosaries", $"{target.Count} 枚念珠"
                ),
                QuestTargetCurrency { CurrencyType: CurrencyType.Shard } => Lang.Pick(
                    $"{target.Count} shell shards", $"{target.Count} 块甲壳碎片"
                ),
                _ => Lang.Pick(
                    $"{target.Count} {target.Counter.GetPopupName()}", $"{target.Count} 个{target.Counter.GetPopupName()}"
                )
            });
        }

        return string.Join(Lang.Pick(", ", "、"), parts);
    }

    /// <summary>
    /// The message to the local player when the partner's game refused a turn-in at a character because the partner is
    /// short of what it takes, or null when the refusal doesn't say so.
    /// </summary>
    private string? GetShortCopyRefusal(ClientPlayerData player, CoopSaveUpdate update) {
        if (update.WishNames.Count == 0 || FindQuest(update.WishNames[0]) is not { } quest ||
            !ReadCopies(update).Lacks(quest, out var amount, out var needed, out var counter)) {
            return null;
        }

        return DescribeShortCopy(player.Username, amount, needed, counter) + (_checkedMembers.Count <= 1
            ? Lang.Pick(
                " So nothing was taken. Both of you pay one to hand it in.",
                "所以什么都没拿走。要交的话，你们两个各出一份。"
            )
            : Lang.Pick(
                " So nothing was taken. Each of you pays one to hand it in.",
                "所以什么都没拿走。要交的话，每个人各出一份。"
            ));
    }

    /// <summary>
    /// What the partner's game said it carries for wishes.
    /// </summary>
    private sealed class PartnerCopies {
        /// <summary>
        /// How much the partner carries of each target, by wish. A target whose amount wasn't said is -1.
        /// </summary>
        public Dictionary<string, int[]> Amounts { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The wishes that the partner's save completed already, whose turn-in takes nothing from it.
        /// </summary>
        public HashSet<string> Completed { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Finds the first thing that a wish takes which the partner is short of. A wish that their save completed
        /// already takes nothing from them, and one that the answer left out counts as short.
        /// </summary>
        public bool Lacks(FullQuestBase quest, out int amount, out int needed, out QuestTargetCounter? counter) {
            if (Completed.Contains(quest.name)) {
                amount = 0;
                needed = 0;
                counter = null;
                return false;
            }

            Amounts.TryGetValue(quest.name, out var amounts);
            return LacksCopy(quest, amounts, out amount, out needed, out counter);
        }
    }

    /// <summary>
    /// What waits at a board here for the members to agree to it in their boxes.
    /// </summary>
    private abstract class BoardHold {
        protected BoardHold(ulong key, List<ClientPlayerData> members, Action proceed) {
            Key = key;
            Members = members.ConvertAll(member => (member.Id, member.Username));
            Proceed = proceed;
        }

        /// <summary>
        /// The key of the question, which the answers come back with.
        /// </summary>
        public ulong Key { get; }

        /// <summary>
        /// Who was asked, with their names. Only their answers count.
        /// </summary>
        public List<(ushort Id, string Name)> Members { get; }

        /// <summary>
        /// Runs what waited again, which then goes on with the answers.
        /// </summary>
        public Action Proceed { get; }

        /// <summary>
        /// When they were asked.
        /// </summary>
        public float Started { get; } = Time.unscaledTime;

        /// <summary>
        /// What they were asked about, for the log.
        /// </summary>
        public abstract string What { get; }

        /// <summary>
        /// The members who said yes.
        /// </summary>
        public HashSet<ushort> Agreed { get; } = [];

        /// <summary>
        /// The members whose games said yes without a box (<see cref="YesSaveHasIt"/>, <see cref="YesWithoutBox"/>).
        /// </summary>
        public HashSet<ushort> AgreedWithoutBox { get; } = [];

        /// <summary>
        /// The no of each member who gave one, which says why, or what their copy has when it is short.
        /// </summary>
        public Dictionary<ushort, CoopSaveUpdate> Refusals { get; } = new();

        /// <summary>
        /// Whether it went through when it ran again, so that the members pay with it.
        /// </summary>
        public bool WentThrough { get; set; }

        /// <summary>
        /// Whether a member was asked.
        /// </summary>
        public bool IsAsked(ushort id) => Members.Exists(member => member.Id == id);

        /// <summary>
        /// Whether a member answered.
        /// </summary>
        public bool IsAnswered(ushort id) => Agreed.Contains(id) || Refusals.ContainsKey(id);

        /// <summary>
        /// The names of the members who haven't answered.
        /// </summary>
        public List<string> GetUnansweredNames() =>
            Members.Where(member => !IsAnswered(member.Id)).Select(member => member.Name).ToList();

        /// <summary>
        /// Whether it goes on now: every member said yes, one said no, or the wait ran out. Read every frame while it
        /// waits, so it makes no garbage.
        /// </summary>
        public bool IsDue {
            get {
                if (Refusals.Count > 0 || Time.unscaledTime - Started > BoardAgreeTimeout) {
                    return true;
                }

                foreach (var (id, _) in Members) {
                    if (!Agreed.Contains(id)) {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    /// <summary>
    /// The opening of a board that waits for the members to agree before it turns wishes in.
    /// </summary>
    private sealed class BoardOpenHold : BoardHold {
        public BoardOpenHold(
            ulong key,
            List<ClientPlayerData> members,
            List<string> wishes,
            QuestBoardInteractable board,
            Action proceed
        ) : base(key, members, proceed) {
            Wishes = wishes;
            Board = board;
        }

        /// <summary>
        /// The board, whose dialogue the hero stands in until it opens.
        /// </summary>
        public QuestBoardInteractable Board { get; }

        /// <summary>
        /// The wishes that the members were asked about.
        /// </summary>
        public List<string> Wishes { get; }

        /// <summary>
        /// What each member who said yes carries for them, by member.
        /// </summary>
        public Dictionary<ushort, PartnerCopies> Copies { get; } = new();

        /// <summary>
        /// The questions of members who wait for the same at a board too that this game said yes to by itself, by the
        /// member and the key of the question (see AgreeToBoardWithoutAsking).
        /// </summary>
        public List<(ushort Id, ulong Key)> AgreedTo { get; } = [];

        /// <summary>
        /// Whether the wait ended here before the members answered, so that the board opens without turning in.
        /// </summary>
        public bool TakenBack { get; set; }

        /// <inheritdoc />
        public override string What => $"turn-in of {string.Join(", ", Wishes)}";
    }

    /// <summary>
    /// A donation that waits for the members to agree in their boxes.
    /// </summary>
    private sealed class DonationHold : BoardHold {
        public DonationHold(
            ulong key,
            List<ClientPlayerData> members,
            QuestItemBoard itemBoard,
            FullQuestBase quest,
            Action proceed
        ) : base(key, members, proceed) {
            ItemBoard = itemBoard;
            Quest = quest;
        }

        /// <summary>
        /// The list of the board, which asks whether to donate until it is answered.
        /// </summary>
        public QuestItemBoard ItemBoard { get; }

        /// <summary>
        /// The wish that the donation completes.
        /// </summary>
        public FullQuestBase Quest { get; }

        /// <inheritdoc />
        public override string What => $"donation '{Quest.name}'";
    }
}
