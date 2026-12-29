using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using TeamCherry.Localization;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The achievements of what the members of a co-op save do for one another. A wish that one of them hands in, a station
/// that one opens and a flea that one frees are done in the save of every member, but the game gives the achievement as
/// a step of the deed itself, which runs in the game of the player who does it alone: the others had the wish handed in
/// and never got its achievement (the user, 12-29). Each game gives it now as the word of a member's deed comes in.
///
/// What was missed before that, or done before a player came, is given only when they ask for it themselves, with the
/// chat command "/achievements": a save that joins a host takes much that its player had no part in (see
/// CoopHostSync), and an achievement can't be handed back.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The counters of the game that have an achievement, like the one of the fleas.
    /// </summary>
    private static IEnumerable<QuestTargetPlayerDataBools> AchievementCounters =>
        QuestManager.GetAllFullQuests()
            .SelectMany(quest => quest.Targets)
            .Select(target => target.Counter as QuestTargetPlayerDataBools)
            .Where(counter => counter != null && !string.IsNullOrWhiteSpace(counter.linkedAchievementHalf))
            .Select(counter => counter!)
            .Distinct();

    /// <summary>
    /// Gives the achievements of a wish that is done in this save, as the game does at the end of its own hand-in
    /// (FullQuestBase.TryEndQuest).
    /// </summary>
    private void GiveWishAchievements(string name) {
        if (FindQuest(name) is not { } quest) {
            return;
        }

        var gameManager = global::GameManager.instance;
        if (quest is not MainQuest) {
            gameManager.AwardAchievement("FIRST_WISH");
        }

        if (!string.IsNullOrWhiteSpace(quest.awardAchievementOnComplete)) {
            gameManager.AwardAchievement(quest.awardAchievementOnComplete);
        }
    }

    /// <summary>
    /// Has the game count again what has an achievement and goes by flags that a member's deed just set here: the
    /// stations of the beast, those of the tubes, and the fleas.
    /// </summary>
    private static void GiveFlagAchievements(List<string> flags) {
        var gameManager = global::GameManager.instance;
        if (flags.Any(flag => flag.StartsWith("Unlocked") && flag.EndsWith("Station"))) {
            gameManager.CheckBellwayAchievements();
        }

        if (flags.Any(flag => flag.StartsWith("Unlocked") && flag.EndsWith("Tube"))) {
            gameManager.CheckTubeAchievements();
        }

        foreach (var counter in AchievementCounters) {
            if (flags.Any(
                    flag => flag.StartsWith(counter.pdFieldTemplate) || counter.pdBools.Any(one => one.BoolName == flag)
                )) {
                counter.CheckAchievements();
            }
        }
    }

    /// <summary>
    /// Gives the achievements of what this save has done and its player does not have, for the chat command
    /// "/achievements": those of its wishes, and what the game itself counts out of a save.
    /// </summary>
    public void GiveMissedAchievements() {
        if (!IsInGame()) {
            Chat(Lang.Pick("You are not in a save.", "你现在不在存档里。"));
            return;
        }

        var gameManager = global::GameManager.instance;
        var missing = gameManager.achievementHandler.AchievementsList.Achievements
            .Where(achievement => !gameManager.IsAchievementAwarded(achievement.PlatformKey))
            .ToList();
        foreach (var wish in PlayerData.instance.QuestCompletionData.Enumerate()) {
            if (wish.Value.IsCompleted || wish.Value.WasEverCompleted) {
                GiveWishAchievements(wish.Key);
            }
        }

        gameManager.CheckBellwayAchievements();
        gameManager.CheckTubeAchievements();
        gameManager.CheckMapAchievements();
        gameManager.CheckSubQuestAchievements();
        gameManager.CheckHeartAchievements();
        gameManager.CheckSilkSpoolAchievements();
        foreach (var counter in AchievementCounters) {
            counter.CheckAchievements();
        }

        gameManager.AwardQueuedAchievements();

        var given = missing.Where(achievement => gameManager.IsAchievementAwarded(achievement.PlatformKey)).ToList();
        var names = given.Select(achievement => Language.Get(achievement.TitleCell, "Achievements")).ToList();
        Chat(given.Count == 0
            ? Lang.Pick("No achievement of this save is missing.", "这个存档没有漏掉的成就。")
            : Lang.Pick($"Got what you missed: {string.Join(", ", names)}.", $"补上了成就：{string.Join("、", names)}。")
        );
        Logger.Info(
            $"[Achievements] Asked for the missed ones: {given.Count} given" +
            string.Concat(given.Select(achievement => " " + achievement.PlatformKey))
        );
    }
}
