using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Who and what is out where, which the game rolls anew whenever time passes (GameManager.TimePasses): the crowds of
/// the towns, the groups of creatures and pilgrims in some fields, and where a few characters are. The members share
/// these flags, and the latest roll wins (see CoopSave.StoryFlags). A room goes by them as it loads, and time passes at
/// each ride of either player: of two who rode one after the other into the same town, the first had the seller of maps
/// sitting there, and in the game of the second, whose own ride had rolled anew, she was gone (both logs of 12-31,
/// 21:53:16).
///
/// The game itself rolls nothing that shows where its player stands, as with the crowd of a town. So a room that
/// anyone stands in goes on with what it was loaded with: the game whose player comes into an empty room tells the
/// members what the flags were as it loaded, with the word of the visit (see CoopSave.RoomVisits), and whoever comes in
/// after has them so again before the room starts, in every save (see <see cref="HaveTimeOf"/>). What was rolled
/// meanwhile is lost, and as good as what it goes back to.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The flags that the passing of time rolls and that a room shows: every one that GameManager.TimePasses gives a
    /// random value.
    /// </summary>
    private static readonly HashSet<string> RolledByTime = new(StringComparer.Ordinal) {
        nameof(PlayerData.belltownCrowd),
        nameof(PlayerData.bonetownCrowd),
        nameof(PlayerData.enemyGroupAnt04),
        nameof(PlayerData.grindleChestLocation),
        nameof(PlayerData.halfwayCrowd),
        nameof(PlayerData.halfwayCrowEnemyGroup),
        nameof(PlayerData.mapperAway),
        nameof(PlayerData.mapperFightGroup),
        nameof(PlayerData.mapperIsFightingAct3),
        nameof(PlayerData.mapperLocationAct3),
        nameof(PlayerData.nuuIsHome),
        nameof(PlayerData.pilgrimGroupBonegrave),
        nameof(PlayerData.pilgrimGroupGreymoorField),
        nameof(PlayerData.pilgrimGroupShellgrave),
        nameof(PlayerData.pilgrimRestCrowd),
        nameof(PlayerData.pinstressInsideSitting),
        nameof(PlayerData.shermaWoundedPilgrim),
        nameof(PlayerData.skullKingWillInvade),
        nameof(PlayerData.songChevalierActiveInHang_02),
        nameof(PlayerData.songChevalierActiveInSong_02),
        nameof(PlayerData.songChevalierActiveInSong_07),
        nameof(PlayerData.songChevalierActiveInSong_24),
        nameof(PlayerData.songChevalierActiveInSong_25),
        nameof(PlayerData.songChevalierActiveInSong_27)
    };

    /// <summary>
    /// What each of those flags was as the latest visit of each room started, by the scene of the room.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, int>> _visitFlags = new(StringComparer.Ordinal);

    /// <summary>
    /// What the passing of time made of each of those flags last, in the game of any member. One that has another value
    /// by now changed otherwise since, like the seller of maps called back by her pole.
    /// </summary>
    private readonly Dictionary<string, int> _madeByTime = new(StringComparer.Ordinal);

    /// <summary>
    /// What a flag is here.
    /// </summary>
    private static int FlagHere(string flag) => ReadStoryValue(GetPlayerDataField(flag)!, PlayerData.instance);

    /// <summary>
    /// Takes what the passing of time rolled in the game of a member at once, also on a ride, whose room at its end
    /// goes by it as it loads. All else that comes meanwhile waits for that room (see <see cref="OnCoopSaveUpdate"/>):
    /// of two who rode at the same time, each had rolled for both as they set out, and each arrived to its own roll.
    /// </summary>
    private void OnTimeRolls(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetLoadedMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player)) {
            return;
        }

        var older = new List<string>();
        var changed = ApplyInteractionFlags(update, older);
        for (var i = 0; i < update.FlagNames.Count; i++) {
            if (!older.Contains(update.FlagNames[i])) {
                _madeByTime[update.FlagNames[i]] = update.FlagValues[i];
            }
        }

        Logger.Info(
            $"Took {changed} flags that time rolled in {player.Username}'s game{DescribeFlags(update)}" +
            (older.Count > 0 ? $", but not those rolled again since: {string.Join(", ", older)}" : "")
        );
    }

    /// <summary>
    /// Has the next room start with the flags that it has in the games of those in it.
    /// </summary>
    private void OnTransitionBegan(SceneLoad load) {
        load.WillActivate += () => PartSteps.Run(
            "have a room as those in it have it", () => HaveTimeOf(load.TargetSceneName)
        );
    }

    /// <summary>
    /// Has the flags that time rolls as they were when a room was loaded that another member is in, right before it
    /// starts here, but for one that changed otherwise since. The members are told as of the passing of time.
    /// </summary>
    /// <param name="room">The scene of the room.</param>
    private void HaveTimeOf(string room) {
        if (!_visitFlags.TryGetValue(room, out var flags) || GetLoadedMarker() is not { } marker ||
            _playerData.Values.FirstOrDefault(
                player => player.Room == room && IsMember(player, marker) && IsFromMemberInSave(player)
            ) is not { } inIt) {
            return;
        }

        SendStoryFlags();
        var back = new List<string>();
        foreach (var (flag, had) in flags) {
            var now = FlagHere(flag);
            if (now == had || !_madeByTime.TryGetValue(flag, out var made) || made != now) {
                continue;
            }

            var field = GetPlayerDataField(flag)!;
            field.SetValue(PlayerData.instance, field.FieldType == typeof(bool) ? had != 0 : had);
            back.Add($"{flag}={had} rather than {now}");
        }

        if (back.Count > 0) {
            SendStoryFlags(asTimePassed: true);
            Logger.Info(
                $"[Room visits] '{room}' starts here with what it had as its visit started, which {inIt.Username} is " +
                $"in: {string.Join(", ", back)}"
            );
        }
    }
}
