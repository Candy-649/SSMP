using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Wishes that a member completes together with the local player. The game shows a completed wish on the whole screen,
/// waits for its player to press on, and gives the reward after that. Where a member's game shows it, this one shows it
/// too, at the same moment for one turned in at a board, and then gives its own player the reward. That used to come
/// without a word, once the member was through with the board and 6 s more: 20 s after the local player had agreed to it
/// (the user's log of 01-02, 00:27:31.272).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The value of <see cref="CoopSaveUpdate.PartCount"/> for what dialogue about wishes changed whose game showed a
    /// wish of it completed.
    /// </summary>
    private const ushort CompletionShown = 1;

    /// <summary>
    /// How long, in seconds, the reward of one wish is seen before the next one is shown completed, as at a board
    /// (QuestBoardInteractable.ProcessQueuedCompletions).
    /// </summary>
    private const float CompletionGap = 1f;

    /// <summary>
    /// The wishes that members completed with this player and that are still to be shown so, in the order they came.
    /// </summary>
    private readonly Queue<Completion> _completions = new();

    /// <summary>
    /// The one of them that is on the screen, or null.
    /// </summary>
    private Completion? _shownCompletion;

    /// <summary>
    /// When the next one can be shown at the earliest.
    /// </summary>
    private float _nextCompletionTime;

    /// <summary>
    /// Keeps the hero still and safe while a wish is shown completed.
    /// </summary>
    private readonly HeroHold _completionHold = new(isSafe: true);

    /// <summary>
    /// A wish that a member completed with this player.
    /// </summary>
    private sealed record Completion(FullQuestBase Wish, string Username) {
        /// <summary>
        /// What its player gets once it was shown, as <see cref="ApplyTalkItem"/> takes it.
        /// </summary>
        public List<(string Change, int Amount)> Reward { get; } = [];

        /// <summary>
        /// Whether the log says that it waits.
        /// </summary>
        public bool IsSaid { get; set; }
    }

    /// <summary>
    /// Shows the next wish completed, at a moment when a question of a member's could be shown too, as it holds the
    /// player until they press on.
    /// </summary>
    private void UpdateCompletions() {
        if (_completions.Count == 0 || _shownCompletion != null || Time.time < _nextCompletionTime) {
            return;
        }

        var next = _completions.Peek();
        if (WhyConfirmCantShowNow() is { } why) {
            if (!next.IsSaid) {
                next.IsSaid = true;
                Logger.Info(
                    $"'{next.Wish.name}', which {next.Username} completed, waits to be shown so, because {why} " +
                    $"({DescribeHeroForConfirmLog()})"
                );
            }

            return;
        }

        _shownCompletion = _completions.Dequeue();
        Logger.Info($"Shows '{next.Wish.name}' completed, as the game of {next.Username} did");
        _completionHold.Take(HeroController.instance);
        next.Wish.ShowQuestCompleted(EndCompletion);
    }

    /// <summary>
    /// Lets the hero go once the player pressed on, and gives them the reward of the wish that was shown.
    /// </summary>
    private void EndCompletion() {
        if (_shownCompletion is not { } shown) {
            return;
        }

        _shownCompletion = null;
        _nextCompletionTime = Time.time + CompletionGap;

        // Before the reward, which may take the hero itself, like a piece of a mask
        _completionHold.LetGo();
        GiveReward(shown);
    }

    /// <summary>
    /// Gives the rewards of the wishes that weren't shown to the end, before the save that they are for is left.
    /// </summary>
    private void GiveWaitingRewards() {
        if (_shownCompletion is { } shown) {
            _shownCompletion = null;
            _completionHold.LetGo();
            GiveReward(shown, isLeaving: true);
        }

        while (_completions.Count > 0) {
            GiveReward(_completions.Dequeue(), isLeaving: true);
        }
    }

    /// <summary>
    /// Gives the reward of a wish that a member completed.
    /// </summary>
    /// <param name="completion">The wish.</param>
    /// <param name="isLeaving">Whether the save is being left, which shows nothing more.</param>
    private void GiveReward(Completion completion, bool isLeaving = false) {
        PartSteps.Run("give the reward of a wish that a member completed", () => {
            _applyingPartnerTalk = true;
            try {
                foreach (var (change, amount) in completion.Reward) {
                    if (!isLeaving || !CountPiece(change)) {
                        ApplyTalkItem(change, amount);
                    }
                }
            } finally {
                _applyingPartnerTalk = false;
            }
        });
        Logger.Info($"Gave the reward of '{completion.Wish.name}', {completion.Reward.Count} thing(s)");
    }

    /// <summary>
    /// Counts a piece of a mask or of a spool at once. The game counts one only as its picture plays (the state
    /// machines 'Heart Container UI' and 'Silk Spool UI'), some seconds after the player got it.
    /// </summary>
    /// <returns>Whether the change gives one.</returns>
    private static bool CountPiece(string change) {
        var playerData = PlayerData.instance;
        switch (change.Split('\n')[^1]) {
            case "Heart Piece" when playerData.heartPieces < 3:
                playerData.heartPieces++;
                return true;
            case "Heart Piece":
                playerData.heartPieces = 0;
                HeroController.instance.AddToMaxHealth(1);
                return true;
            case "Silk Spool" when playerData.silkSpoolParts < 1:
                playerData.silkSpoolParts++;
                return true;
            case "Silk Spool":
                playerData.silkSpoolParts = 0;
                HeroController.instance.AddToMaxSilk(1);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a change of dialogue gave the player something, rather than took it from them or counted something.
    /// </summary>
    private static bool IsGain(string change, int amount) {
        return change.Split('\n')[0] switch {
            GetItemChange or CollectItemChange or ToolUnlockChange => true,
            CurrencyChange => amount > 0,
            _ => false
        };
    }
}
