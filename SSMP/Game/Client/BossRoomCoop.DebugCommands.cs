using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// TEMPORARY debug, to go through the fights of the game on a save kept for it and gather what every creature does in
/// them (USER 11-29 "或者你干脆写的潦草一点，/2直接随机打开并传送一个遭遇战（，我用另一个存档调试（，把所有遭遇战过一遍大概就能把
/// 所有怪都过完了", "还有boss战也是，/1传送boss战，/2传送遭遇战（确信"). It takes the place of /2 for the one encounter
/// (ae5ae80), and is to be taken out again once the fights are gone through.
///
/// /0 with the key turns the commands on for every player of the session (see <see cref="MayDebug"/>), and from then
/// on no player runs out of silk eaters in it (see KeepDebugSilkEater). /1 takes every player to the next boss fight
/// (see DebugBosses) and /2 to the next encounter (see DebugEncounters), each list in an order of its own that looks
/// random, or to the one of the number given after it. A fight need not be won to go on to the next (USER 11-29
/// "因为主要收集数据，而不是要打过，所以不要写成必须打败才可以去下一个那样"): the last wave of an encounter is told as it comes. Every
/// player's game carries it out for its own player: it sets the switches of its save that the fight goes by, like met
/// and won, back for it, has what the room saves of the fight held as never done and the room choose the fight as it
/// loads, takes the player in through the door nearest to the fight and puts them where it starts. In a game that went
/// on such a trip, the win of a boss whose win leads to an ending, or to a long end of its own, takes every player back
/// to the start of its fight instead of on to it (see SkipsDebugEnd).
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// How long, in seconds, a sent player waits to be able to go, like for a talk or a bench to end.
    /// </summary>
    private const float DebugTravelWaitTime = 20f;

    /// <summary>
    /// How long, in seconds, after the move the player is put at the fight once they are in its room.
    /// </summary>
    private const float DebugPlaceWaitTime = 30f;

    /// <summary>
    /// How long, in seconds, after the player was put at a fight that the trip starts itself (see DebugPlace.Start) it
    /// starts: an encounter that was off until then readies its waves first.
    /// </summary>
    private const float DebugStartTime = 2f;

    /// <summary>
    /// How far beside a creature of a fight of one the player is put, in units: in the ranges in which the creatures
    /// of the list wake, clear of their bodies.
    /// </summary>
    private const float DebugBesideDistance = 6f;

    /// <summary>
    /// The layers on which the game finds the ground under a point (HeroController.TryFindGroundPoint), the walls that
    /// stop the player beside a creature.
    /// </summary>
    private const int GroundLayers = 8448;

    /// <summary>
    /// The endings that follow the win of a boss, whose state machines are the only ones of the game that mark an
    /// ending as reached (SetEndingCompleted): the room of the boss, the objects of it whose state machines play the
    /// ending, one for each way the fight ends, and the event that the fight sends them as it is won. The ending of
    /// the silk boss plays at once; the one of the boss of Abyss_Cocoon once a player takes up what the fight leaves
    /// and jumps, which another player cannot keep them from either. And the end of the boss of Belltown_Shrine, which
    /// its own state machine plays as it has no health left: it takes the character, has the player bind three times,
    /// and goes on into a room of memory (USER 12-06 "黑寡妇后面这个敷丝环节能不能去了", "不想进回忆了").
    /// </summary>
    private static readonly (string Scene, string[] Sequences, string StartEvent)[] DebugEnds = [
        ("Cradle_03", ["Death Sequence", "Death Sequence Cursed"], "DEATH START"),
        ("Abyss_Cocoon", ["Superjump Sequence"], "LACE DEFEATED"),
        ("Belltown_Shrine", ["Spinner Boss"], "ZERO HP")
    ];

    /// <summary>
    /// The fields of an encounter of the game that it keeps to itself.
    /// </summary>
    private const BindingFlags BattleFieldFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>
    /// Whether an encounter has started (see UpdateDebugBattle).
    /// </summary>
    private static readonly FieldInfo? BattleStartedField = typeof(BattleScene).GetField("started", BattleFieldFlags);

    /// <summary>
    /// Where among its waves an encounter is, from 0 (see UpdateDebugBattle).
    /// </summary>
    private static readonly FieldInfo? BattleCurrentWaveField =
        typeof(BattleScene).GetField("currentWave", BattleFieldFlags);

    /// <summary>
    /// The waves of an encounter (see UpdateDebugBattle).
    /// </summary>
    private static readonly FieldInfo? BattleWavesField = typeof(BattleScene).GetField("waves", BattleFieldFlags);

    /// <summary>
    /// What a switch of the room switches on as its test is met, and off (see OpenDebugGates).
    /// </summary>
    private static readonly FieldInfo? ActivatorOnField =
        typeof(TestGameObjectActivator).GetField("activateGameObject", BattleFieldFlags);

    /// <summary>
    /// What a switch of the room switches off as its test is met, and on (see OpenDebugGates).
    /// </summary>
    private static readonly FieldInfo? ActivatorOffField =
        typeof(TestGameObjectActivator).GetField("deactivateGameObject", BattleFieldFlags);

    /// <summary>
    /// The room that a loader of the game loads into its scene as its test is met (see OnTryTestLoad).
    /// </summary>
    private static readonly FieldInfo? LoaderSceneField =
        typeof(SceneAdditiveLoadConditional).GetField("sceneNameToLoad", BattleFieldFlags);

    /// <summary>
    /// The room that a loader of the game loads into its scene otherwise (see OnTryTestLoad).
    /// </summary>
    private static readonly FieldInfo? LoaderOtherSceneField =
        typeof(SceneAdditiveLoadConditional).GetField("altSceneNameToLoad", BattleFieldFlags);

    /// <summary>
    /// Whether a loader of the game found its test not met, and loads the other room (see OnTryTestLoad).
    /// </summary>
    private static readonly FieldInfo? LoaderOtherField =
        typeof(SceneAdditiveLoadConditional).GetField("loadAlt", BattleFieldFlags);

    /// <summary>
    /// The loaders next to whose rooms a loader of the game loads nothing (see OnTryTestLoad).
    /// </summary>
    private static readonly FieldInfo? LoaderBlacklistField =
        typeof(SceneAdditiveLoadConditional).GetField("otherLoaderBlacklist", BattleFieldFlags);

    /// <summary>
    /// The item that takes back what the cocoon of a death holds from anywhere, of which every player has as many as
    /// they had, and at least one, while the debug commands are on (USER 11-29 "然后下个版本debug给一下无限噬丝虫"; with one
    /// alone given back once there were none left, USER 12-01 "调试模式无限噬丝虫忘记加了"): the players die a lot on the
    /// trips, far from where their cocoon was left.
    /// </summary>
    private const string DebugSilkEaterName = "Silk Grub";

    /// <summary>
    /// How often, in seconds, how many of the item of <see cref="DebugSilkEaterName"/> the local player has is looked
    /// at.
    /// </summary>
    private const float DebugSilkEaterCheckTime = 1f;

    /// <summary>
    /// The number of the debug chat command that turns the others on, as it is sent (see <see cref="TurnDebugOn"/>).
    /// </summary>
    private const string DebugOnCommand = "0";

    /// <summary>
    /// The number of the debug chat command that gives every player shell shards, as it is sent (see
    /// <see cref="RunDebugShards"/>).
    /// </summary>
    public const string DebugShardsCommand = "3";

    /// <summary>
    /// Hook for the look of a loader of the game at whether it loads its room into the scene that comes in.
    /// </summary>
    private Hook? _debugLoaderHook;

    /// <summary>
    /// Hook for how a creature that the third act changes makes itself ready for that as it starts.
    /// </summary>
    private Hook? _debugThreadHook;

    /// <summary>
    /// Whether the local player gave /0 the key in this run of the game.
    /// </summary>
    private bool _debugKeyGiven;

    /// <summary>
    /// Whether the debug commands were turned on in this session, by any player of it.
    /// </summary>
    private bool _debugOn;

    /// <summary>
    /// The number in its list of the fight that /1 and /2 without a number take every player to next, by the command,
    /// in this run of the game: one past the last that any player went to.
    /// </summary>
    private readonly int[] _debugNext = new int[3];

    /// <summary>
    /// The fight that the local player is on their way to or was taken to last, whose room is made ready for it each
    /// time they come in (see SetUpDebugFight), or null where the last trip never began.
    /// </summary>
    private DebugFight? _debugFight;

    /// <summary>
    /// The command of that fight, 1 or 2.
    /// </summary>
    private int _debugCommand;

    /// <summary>
    /// Whether the local player is to be sent to the fight once they can go.
    /// </summary>
    private bool _debugTravelling;

    /// <summary>
    /// The scene in which the trip was asked for, by its handle.
    /// </summary>
    private int _debugTravelScene;

    /// <summary>
    /// Until when, by Time.unscaledTime, the local player waits to be able to go.
    /// </summary>
    private float _debugTravelUntil;

    /// <summary>
    /// Whether the local player is on their way to the fight, to be put at it once in its room.
    /// </summary>
    private bool _debugPlacing;

    /// <summary>
    /// Until when, by Time.unscaledTime, the local player is put at the fight once in its room.
    /// </summary>
    private float _debugPlaceUntil;

    /// <summary>
    /// The encounter that the local player was taken to, whose last wave is told as it comes, until it is.
    /// </summary>
    private BattleScene? _debugBattle;

    /// <summary>
    /// Whether this game went on a trip of /1 or /2 in this session, after which the win of a boss whose win leads to
    /// an ending or a long end of its own leads back to the start of its fight (see SkipsDebugEnd).
    /// </summary>
    private bool _wentOnDebugTrip;

    /// <summary>
    /// How many silk eaters the local player has had in this session since the debug commands are on, at the most, and
    /// at least one (see KeepDebugSilkEater).
    /// </summary>
    private int _debugSilkEaters;

    /// <summary>
    /// When, by Time.unscaledTime, the local player's silk eater is looked at next (see KeepDebugSilkEater).
    /// </summary>
    private float _debugSilkEaterCheckAt;

    /// <summary>
    /// Whether the local player is on the trip and still in the room it was asked for in. From the room of the fight
    /// itself, the trip leads into a load of the same room anew, where a player who comes in before them has the fight
    /// fresh, which this game is not to tell what the room here has (see CoopSave.IsLeavingOnDebugTrip and
    /// ArenaCoop.IsLeavingOnDebugTrip).
    /// </summary>
    public bool IsLeavingOnDebugTrip =>
        (_debugTravelling || _debugPlacing) && SceneManager.GetActiveScene().handle == _debugTravelScene;

    /// <summary>
    /// Whether the local player can use the debug commands: in a session in which any player turned them on (USER 12-01
    /// "可是都进调试模式了就不能只要有人输过就可以吗"), and who gave /0 the key in any until their game is closed. In a session in
    /// which none of them was used, nothing of them is on.
    /// </summary>
    public bool MayDebug => _debugOn || _debugKeyGiven;

    /// <summary>
    /// Registers the hooks of the debug commands.
    /// </summary>
    private void RegisterDebugHooks() {
        _debugLoaderHook = CreateHook(
            typeof(SceneAdditiveLoadConditional).GetMethod("TryTestLoad", InstanceFlags, null, Type.EmptyTypes, null),
            new Func<Func<SceneAdditiveLoadConditional, bool>, SceneAdditiveLoadConditional, bool>(OnTryTestLoad)
        );
        _debugThreadHook = CreateHook(
            typeof(BlackThreadState).GetMethod(
                nameof(BlackThreadState.OnStart), InstanceFlags, null, Type.EmptyTypes, null
            ),
            new Func<Func<BlackThreadState, bool>, BlackThreadState, bool>(OnThreadStart)
        );
        SceneManager.sceneLoaded += SetUpDebugFight;
    }

    /// <summary>
    /// Disposes the hooks of the debug commands.
    /// </summary>
    private void DeregisterDebugHooks() {
        _debugLoaderHook?.Dispose();
        _debugLoaderHook = null;

        _debugThreadHook?.Dispose();
        _debugThreadHook = null;

        SceneManager.sceneLoaded -= SetUpDebugFight;
        _debugFight = null;
        _debugTravelling = false;
        _debugPlacing = false;
        _debugOn = false;
        _wentOnDebugTrip = false;
        _debugSilkEaters = 0;
    }

    /// <summary>
    /// How many fights the list of a command has, 1 for the bosses and 2 for the encounters.
    /// </summary>
    public static int DebugFightCount(int command) => DebugFightsOf(command).Length;

    /// <summary>
    /// The fights of a command, 1 for the bosses and 2 for the encounters.
    /// </summary>
    private static DebugFight[] DebugFightsOf(int command) => command == 1 ? DebugBosses : DebugEncounters;

    /// <summary>
    /// Turns the debug commands on for every player of the session, as the local player uses one of them.
    /// </summary>
    /// <param name="withKey">Whether it is /0 with the key.</param>
    public void TurnDebugOn(bool withKey) {
        _debugKeyGiven |= withKey;
        _debugOn = true;
        TellDebugIsOn();
    }

    /// <summary>
    /// Tells the other players that the debug commands are on, if they are: as they are turned on, and as a player
    /// comes into the session.
    /// </summary>
    public void TellDebugIsOn() {
        if (!_debugOn) {
            return;
        }

        Logger.Info("Debug: the other players are told that the debug commands are on");
        Send(BossRoomUpdateKind.DebugCommand, "", "", "", "", DebugOnCommand);
    }

    /// <summary>
    /// Carries out the debug chat command /1 or /2 that the local player typed, in every player's game.
    /// </summary>
    /// <param name="command">1 for a boss fight, 2 for an encounter.</param>
    /// <param name="number">The number of the fight in its list, from 1, or null for the next.</param>
    public void RunDebugTrip(int command, int? number) {
        var index = number is { } given ? given - 1 : _debugNext[command] % DebugFightCount(command);

        // Not while this game is still on its way to the last one, which would not carry it out: told to the others
        // alone, it took them on as the local player stayed where they were (USER 12-05 "这个/2 18，我传到了一个奇怪的地方
        // 后一直没法通过/2传到其他点…但是我朋友似乎都随着我的指令传了")
        if (_debugTravelling || _debugPlacing) {
            Logger.Info(
                $"Debug: the local player typed /{command} for fight {index + 1} while still on the way to the last " +
                "one, which no game carries out"
            );
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: you are still on your way to the last fight. Type the command again once you are there.",
                "调试：你这边还在去上一场的路上，到了以后再输一次命令。"
            ));
            return;
        }

        Logger.Info(
            $"Debug: the local player typed /{command} for fight {index + 1}, which every player's game carries out"
        );
        Send(
            BossRoomUpdateKind.DebugCommand, index.ToString(CultureInfo.InvariantCulture), "", "", "",
            command.ToString(CultureInfo.InvariantCulture)
        );
        CarryOutDebugTrip(null, command, index);
    }

    /// <summary>
    /// Carries out the debug chat command /3 that the local player typed, in every player's game: shell shards for
    /// each game's own player (USER 11-29 "然后加一下加甲壳碎片的指令").
    /// </summary>
    /// <param name="amount">How many to add, or null for as many as a player can carry.</param>
    public void RunDebugShards(int? amount) {
        var given = amount?.ToString(CultureInfo.InvariantCulture) ?? "";
        Logger.Info(
            $"Debug: the local player typed /{DebugShardsCommand} {given}, which every player's game carries out"
        );

        // The number of a fight stays empty, which a game of a build before /3 takes for a fight it has not
        Send(BossRoomUpdateKind.DebugCommand, "", given, "", "", DebugShardsCommand);
        GiveDebugShards(null, amount);
    }

    /// <summary>
    /// Gives the local player shell shards, as many as given or as many as they can carry, by the game's own adding of
    /// them, which shows the counter as a pickup does.
    /// </summary>
    /// <param name="by">The username of the player who typed it, or null for the local player.</param>
    /// <param name="amount">How many to add, or null for as many as a player can carry.</param>
    private static void GiveDebugShards(string? by, int? amount) {
        var playerData = PlayerData.instance;
        var cap = GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Shard);
        var add = System.Math.Min(amount ?? cap, cap - playerData.ShellShards);

        // The game adds them a moment later, after which the player has this many
        var has = playerData.ShellShards + System.Math.Max(add, 0);
        if (add > 0) {
            HeroController.instance.AddShards(add);
        }

        Logger.Info(
            $"Debug: shell shards for every player, by {by ?? "the local player"}: {add} more here, {has} of {cap}"
        );
        UiManager.InternalChatBox.AddMessage(by == null
            ? Lang.Pick(
                $"Debug: shell shards for everyone; you have {has} of {cap}.",
                $"调试：给大家加了甲壳碎片，你现在有 {has} 个（最多 {cap} 个）。"
            )
            : Lang.Pick(
                $"{by} gave everyone shell shards (debug); you have {has} of {cap}.",
                $"{by} 用调试命令给大家加了甲壳碎片，你现在有 {has} 个（最多 {cap} 个）。"
            ));
    }

    /// <summary>
    /// Another player typed the debug chat command /1, /2 or /3, which this game carries out for its own player, or
    /// turned these commands on.
    /// </summary>
    private void OnDebugCommand(BossRoomUpdate update) {
        var name = _playerData.TryGetValue(update.PlayerId, out var sender) ? sender.Username : $"#{update.PlayerId}";
        if (update.EventName == DebugOnCommand) {
            if (_debugOn) {
                return;
            }

            _debugOn = true;
            Logger.Info($"Debug: {name} turned the debug commands on, for this game's player too");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                $"{name} turned the debug commands on, for you too: /1 for a boss fight, /2 for an encounter, /3 for " +
                "shell shards.",
                $"{name} 打开了调试命令，你也能用：/1 去一场 boss 战，/2 去一场遭遇战，/3 把大家的甲壳碎片加满。"
            ));
            return;
        }

        if (update.EventName == DebugShardsCommand) {
            Logger.Info($"Debug: {name} typed /{DebugShardsCommand} {update.FsmName}, which this game carries out");
            GiveDebugShards(
                name,
                int.TryParse(update.FsmName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount)
                    ? amount
                    : null
            );
            return;
        }

        var command = update.EventName == "1" ? 1 : 2;

        // A game of another build may have other fights
        if (!int.TryParse(update.Path, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= DebugFightCount(command)) {
            Logger.Info($"Debug: {name} typed /{update.EventName} for fight '{update.Path}', which this game has not");
            return;
        }

        Logger.Info($"Debug: {name} typed /{command} for fight {index + 1}, which this game carries out");
        CarryOutDebugTrip(name, command, index);
    }

    /// <summary>
    /// Sends the local player to a fight once they can go.
    /// </summary>
    /// <param name="by">The username of the player who typed it, or null for the local player.</param>
    /// <param name="command">1 for a boss fight, 2 for an encounter.</param>
    /// <param name="index">Where the fight is in its list.</param>
    private void CarryOutDebugTrip(string? by, int command, int index) {
        _debugNext[command] = index + 1;
        _wentOnDebugTrip = true;

        // Both players typing it at once, each game hears the other's word while its own trip is on its way, which,
        // carried out, said once they were there that they had gone to another room first (review of ae5ae80)
        if (_debugTravelling || _debugPlacing) {
            Logger.Info("Debug: the local player is already on the way to a fight");
            if (by != null) {
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    $"Debug: {by} sent everyone to fight {index + 1}, but you are still on your way to the last one.",
                    $"调试：{by} 把大家送去第 {index + 1} 场，你这边还在去上一场的路上，没有跟过去。"
                ));
            }

            return;
        }

        var fights = DebugFightsOf(command);
        var fight = fights[index];
        var number = $"{index + 1}/{fights.Length}";
        var what = command == 1 ? "boss fight" : "encounter";
        var whatZh = command == 1 ? " boss 战" : "遭遇战";
        UiManager.InternalChatBox.AddMessage(by == null
            ? Lang.Pick(
                $"Debug: sending everyone to {what} {number}, which starts anew.",
                $"调试：正在把大家送到第 {number} 场{whatZh}，这一场重新开始。"
            )
            : Lang.Pick(
                $"{by} sent everyone to {what} {number} (debug), which starts anew.",
                $"{by} 用调试命令把大家送到第 {number} 场{whatZh}，这一场重新开始。"
            ));
        Logger.Info(
            $"Debug: fight {number} of /{command} is '{fight.Path}' of '{fight.Room}', through door " +
            $"'{fight.Gate}' of '{fight.Scene}'"
        );
        _debugFight = fight;
        _debugCommand = command;
        _debugBattle = null;
        _debugTravelling = true;
        _debugTravelScene = SceneManager.GetActiveScene().handle;
        _debugTravelUntil = Time.unscaledTime + DebugTravelWaitTime;
    }

    /// <summary>
    /// Sends the local player once they can go, puts them at the fight once they are in its room, tells the last
    /// wave of the encounter that they were taken to, and keeps them a silk eater.
    /// </summary>
    private void UpdateDebugCommands() {
        UpdateDebugBattle();
        KeepDebugSilkEater();
        if (_debugTravelling) {
            // Asked for while busy, a trip that ran once the player was free took them back from where they had gone
            // by then (USER 11-09 chat "怎么又松下来了")
            if (SceneManager.GetActiveScene().handle != _debugTravelScene) {
                Logger.Info("Debug: the local player left the room before going to the fight");
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    "Debug: you went to another room first, so you are not sent. Type the command again to go.",
                    "调试：你先去了别的房间，这次就不传送了，要去的话再输一次命令。"
                ));
                _debugTravelling = false;
                _debugFight = null;
            } else if (Time.unscaledTime > _debugTravelUntil) {
                Logger.Info("Debug: the local player could not go to the fight in time: " + DescribeWhyNotFree());
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    "Debug: you couldn't be sent, as you were busy. Type the command again.",
                    "调试：你一直在忙，没能传送过去，再输一次命令。"
                ));
                _debugTravelling = false;
                _debugFight = null;
            } else if (IsLocalHeroFree(true)) {
                _debugTravelling = false;
                DebugTravelNow();
            }
        }

        if (!_debugPlacing || _debugFight is not { } fight) {
            return;
        }

        if (Time.unscaledTime > _debugPlaceUntil) {
            Logger.Info("Debug: the local player never came into the room of the fight");
            _debugPlacing = false;
            return;
        }

        // Gone on from the room of the fight before they were put at it, as the hatch over the encounter of Under_18
        // sent them back up at once: they are not put at it any more, rather than kept on the way for the rest of the
        // wait, in which their next trips went without them (USER 12-05 "这个/2 18，我传到了一个奇怪的地方后一直没法通过/2
        // 传到其他点")
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != _debugTravelScene && !IsScene(scene.name, fight.Scene)) {
            Logger.Info($"Debug: the local player went on to '{scene.name}' before they were put at the fight");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: you left the room of the fight before you were put at it. Type the command again.",
                "调试：还没放到战斗位置你就离开了那个房间，可以再输一次命令。"
            ));
            _debugPlacing = false;
            return;
        }

        if (!IsScene(SceneManager.GetActiveScene().name, fight.Scene) || !IsLocalHeroFree()) {
            return;
        }

        _debugPlacing = false;
        var thing = FindDebugFight(fight);
        if (thing == null) {
            Logger.Info($"Debug: '{fight.Path}' of '{fight.Room}' is not there");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                $"Debug: this fight didn't come up. Type /{_debugCommand} for the next.",
                $"调试：这一场没有出来，可以输 /{_debugCommand} 去下一场。"
            ));
            return;
        }

        SwitchDebugFightOn(thing);
        if (fight.Place is DebugPlace.Point or DebugPlace.Start) {
            PlaceOnGround(HeroController.instance, fight.StandOver, StartRangeOf(thing));
        } else if (fight.Place == DebugPlace.Over) {
            PutAt(HeroController.instance, fight.StandOver);
        } else if (fight.Place == DebugPlace.Beside && thing.GetComponentInChildren<HealthManager>() is { } creature) {
            PlaceBeside(HeroController.instance, creature);
        }

        if (_debugCommand == 2) {
            _debugBattle = thing.GetComponent<BattleScene>();
        }

        if (fight.Place == DebugPlace.Start) {
            Logger.Info($"Debug: '{fight.Path}' starts in {DebugStartTime} s by the trip");
            thing.GetComponent<BattleScene>().Invoke(nameof(BattleScene.StartBattle), DebugStartTime);
        }
    }

    /// <summary>
    /// Switches the object of the fight on, and what is above it, where the room has it off still as the player is
    /// there, by a switch of another kind than <see cref="OpenDebugGates"/> knows.
    /// </summary>
    private static void SwitchDebugFightOn(GameObject thing) {
        for (var each = thing.transform; each != null; each = each.parent) {
            if (!each.gameObject.activeSelf) {
                each.gameObject.SetActive(true);
                Logger.Info($"Debug: '{ScenePath.Get(each)}' was off still, and is switched on for the fight");
            }
        }
    }

    /// <summary>
    /// Tells the local player that the last wave of the encounter that they were taken to came, as it does.
    /// </summary>
    private void UpdateDebugBattle() {
        if (_debugBattle == null) {
            return;
        }

        if (BattleStartedField?.GetValue(_debugBattle) is not true ||
            BattleCurrentWaveField?.GetValue(_debugBattle) is not int wave ||
            BattleWavesField?.GetValue(_debugBattle) is not System.Collections.ICollection waves ||
            wave < waves.Count - 1) {
            return;
        }

        Logger.Info($"Debug: the last wave of '{_debugBattle.name}' came, wave {wave + 1} of {waves.Count}");
        UiManager.InternalChatBox.AddMessage(Lang.Pick(
            $"Debug: the last wave of this encounter came ({waves.Count} waves).",
            $"调试：这场遭遇战的最后一波出来了（共 {waves.Count} 波）。"
        ));
        _debugBattle = null;
    }

    /// <summary>
    /// Gives the local player back the silk eaters that they used, once a second, while the debug commands are on (see
    /// <see cref="DebugSilkEaterName"/>), without the game's word of an item got.
    /// </summary>
    private void KeepDebugSilkEater() {
        if (!_debugOn || Time.unscaledTime < _debugSilkEaterCheckAt) {
            return;
        }

        _debugSilkEaterCheckAt = Time.unscaledTime + DebugSilkEaterCheckTime;
        var item = CollectableItemManager.GetItemByName(DebugSilkEaterName);
        if (item == null) {
            return;
        }

        var has = item.CollectedAmount;
        _debugSilkEaters = System.Math.Max(System.Math.Max(_debugSilkEaters, has), 1);
        if (has < _debugSilkEaters) {
            item.Collect(_debugSilkEaters - has, false);
            Logger.Info($"Debug: the local player had {has} silk eater(s), and has {item.CollectedAmount} again");
        }
    }

    /// <summary>
    /// What keeps the local player from being free to go (see IsLocalHeroFree), for the log.
    /// </summary>
    private static string DescribeWhyNotFree() {
        var hero = HeroController.instance;
        if (hero == null) {
            return "no hero";
        }

        var reasons = new List<string>();
        if (!hero.acceptingInput) {
            reasons.Add("not taking input");
        }

        if (hero.controlReqlinquished) {
            reasons.Add("control taken");
        }

        if (hero.cState.dead) {
            reasons.Add("dead");
        }

        if (PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
            reasons.Add("down");
        }

        var playerData = PlayerData.instance;
        if (playerData.disablePause) {
            reasons.Add("pausing switched off");
        }

        if (playerData.atBench) {
            reasons.Add("on a bench");
        }

        if (IsDialogueRunning() == true) {
            reasons.Add("in a talk");
        }

        if (global::GameManager.instance is { IsInSceneTransition: true }) {
            reasons.Add("changing rooms");
        }

        return reasons.Count > 0 ? string.Join(", ", reasons) : "free";
    }

    /// <summary>
    /// Sets the switches of the save that the fight goes by back for it, and sends the local player to the room of the
    /// fight, whose own save of it is to hold it as never done as it loads.
    /// </summary>
    private void DebugTravelNow() {
        var fight = _debugFight!;
        var playerData = PlayerData.instance;

        // The inventory that a room took away comes back with the trip, as the win of the silk boss takes it for the
        // ending, in a game that went on before its own death of the boss came (d39158a)
        if (playerData.disableInventory) {
            playerData.disableInventory = false;
            Logger.Info("Debug: the inventory, which the room took away, is back for the trip");
        }

        foreach (var record in fight.Records) {
            var wanted = record[0] == '+';
            var name = wanted ? record[1..] : record;
            if (playerData.GetBool(name) == wanted) {
                continue;
            }

            playerData.SetBool(name, wanted);
            Logger.Info($"Debug: '{name}' of the save is {(wanted ? "true" : "false again")}, for the fight anew");
        }

        var started = CoopSave.BeginMove(HeroController.instance, new global::GameManager.SceneLoadInfo {
            SceneName = fight.Scene,
            EntryGateName = fight.Gate,
            WaitForSceneTransitionCameraFade = true
        });
        if (!started) {
            Logger.Warn($"Debug: the game didn't start the move to '{fight.Scene}'");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: the game didn't let you go. Type the command again.",
                "调试：游戏没让你过去，再输一次命令。"
            ));
            _debugFight = null;
            return;
        }

        Logger.Info($"Debug: sending the local player to door '{fight.Gate}' of '{fight.Scene}', for the fight");
        _debugPlacing = true;
        _debugPlaceUntil = Time.unscaledTime + DebugPlaceWaitTime;
    }

    /// <summary>
    /// Makes the room of the fight ready for it as it loads, on the trip and each time that the local player comes in
    /// again after it, until the fight is won: what of the scene around that room the game has off for the fight is
    /// switched off, the state machine of it that chooses the fight is made to (that of Bay_01 is in the scene around
    /// its room), and the fight is let through what would keep it off (see <see cref="OpenDebugGates"/>). Made ready
    /// for the trip alone, the room of Bay_Island_Tavern had no boss any more for players who fell out of it and came
    /// back in by its door (USER 12-12 "打着打着掉到下面去之后进门…上去出来怪不见了").
    /// <para>
    /// On the trip itself, the save is also to hold what the room saves of the fight as never done, before its objects
    /// read what the save holds of them (in Start): its win, the creatures of its waves that stay dead until a rest, a
    /// floor that gives way as it starts. Not before the trip: a game that leaves that room has its objects write into
    /// the save what they are as it goes (GameManager.SaveLevelState). So has it the hatch of the scene around that
    /// room hold as shut, as that scene loads before the room.
    /// </para>
    /// </summary>
    private void SetUpDebugFight(Scene scene, LoadSceneMode mode) {
        if (_debugFight is not { } fight || IsDebugFightWon(fight)) {
            return;
        }

        if (_debugPlacing && fight.Hatch is { } path && IsScene(scene.name, fight.Scene) &&
            FindIn(scene, path) is { } hatch) {
            ForgetDebugSaves(hatch);
        }

        if (fight.Off is { } off && IsScene(scene.name, fight.Scene) && FindIn(scene, off) is { } part) {
            part.SetActive(false);
            Logger.Info($"Debug: '{off}' of '{scene.name}' is off for the fight");
        }

        if (fight.Director is { } director && IsScene(scene.name, fight.Scene)) {
            DirectDebugRoom(scene, director);
        }

        if (!IsScene(scene.name, fight.Room)) {
            return;
        }

        if (FindIn(scene, fight.Path) is not { } thing) {
            Logger.Info($"Debug: '{fight.Path}' is not in '{scene.name}' as it loads");
            return;
        }

        if (_debugPlacing) {
            ForgetDebugSaves(thing);
        }

        OpenDebugGates(scene, thing);
    }

    /// <summary>
    /// Whether the save has the fight as won since the trip to it, by the first of its records that the trip takes back
    /// and that tells of more than a meeting. The fights without such a record are made ready after their win too, of
    /// which an encounter is won by what the room saves of it.
    /// </summary>
    private static bool IsDebugFightWon(DebugFight fight) =>
        Array.Find(fight.Records, record => record[0] != '+' && !record.Contains("ncountered")) is { } win &&
        PlayerData.instance.GetBool(win);

    /// <summary>
    /// Has the save hold an object of the room and everything under it as never done, and an encounter among them as
    /// never won, of which the mod leaves a mark in the save where the game saves no win (see ArenaCoop.WonMarkPrefix):
    /// the end of such a fight was played instead of it.
    /// </summary>
    private static void ForgetDebugSaves(GameObject thing) {
        foreach (var item in thing.GetComponentsInChildren<PersistentBoolItem>(true)) {
            Forget(item.ItemData.SceneName, item.ItemData.ID);
        }

        foreach (var battle in thing.GetComponentsInChildren<BattleScene>(true)) {
            Forget(battle.gameObject.scene.name, ArenaCoop.WonMarkPrefix + battle.name);
        }

        return;

        static void Forget(string sceneName, string id) {
            var saved = SceneData.instance.PersistentBools;
            if (!saved.TryGetValue(sceneName, id, out var was) || !was.Value) {
                return;
            }

            saved.SetValue(new PersistentItemData<bool> {
                ID = id,
                SceneName = sceneName,
                Value = false,
                IsSemiPersistent = was.IsSemiPersistent
            });
            Logger.Info($"Debug: '{id}' in '{sceneName}' is no longer saved as done, for the fight anew");
        }
    }

    /// <summary>
    /// Hook for the look of a loader of the game at whether it loads its room into the scene that comes in. On the
    /// trip to a fight of such a room, and after it until the fight is won (see <see cref="SetUpDebugFight"/>), the
    /// loader of that room loads it, and one that it does not load next to loads nothing: by the save, the scene loaded
    /// another room or none (USER 11-29 "连着有挺多场打不了的": a boss in whose place the mapper was, one that comes with
    /// its wish, one that comes to the town).
    /// </summary>
    private bool OnTryTestLoad(Func<SceneAdditiveLoadConditional, bool> orig, SceneAdditiveLoadConditional self) {
        if (_debugFight is not { } fight || IsScene(fight.Scene, fight.Room) ||
            !IsScene(self.gameObject.scene.name, fight.Scene) || IsDebugFightWon(fight)) {
            return orig(self);
        }

        if (LoadsRoom(self, LoaderSceneField) || LoadsRoom(self, LoaderOtherSceneField)) {
            LoaderOtherField?.SetValue(self, !LoadsRoom(self, LoaderSceneField));
            Logger.Info($"Debug: '{self.name}' loads '{fight.Room}' for the fight");
            return true;
        }

        foreach (var loader in UnityEngine.Object.FindObjectsByType<SceneAdditiveLoadConditional>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (LoadsRoom(loader, LoaderSceneField) &&
                LoaderBlacklistField?.GetValue(loader) is SceneAdditiveLoadConditional[] blacklist &&
                Array.IndexOf(blacklist, self) >= 0) {
                Logger.Info($"Debug: '{self.name}' loads nothing next to '{fight.Room}'");
                return false;
            }
        }

        return orig(self);

        bool LoadsRoom(SceneAdditiveLoadConditional loader, FieldInfo? field) =>
            field?.GetValue(loader) is string room && IsScene(room, fight.Room);
    }

    /// <summary>
    /// Has a state machine of the scene that chooses what of it there is choose the fight, as the scene loads for it
    /// and before the machine starts (USER 11-29 "连着有挺多场打不了的"): the actions of its choosing state
    /// that send an event by what they find are switched off, and every way on from that state leads to the one for
    /// the fight. What starts the fight may be in another part of the machine's object, whose saves go as the fight's
    /// (see <see cref="SetUpDebugFight"/>).
    /// </summary>
    private void DirectDebugRoom(Scene scene, DebugDirector director) {
        if (FindIn(scene, director.Path) is not { } owner ||
            Array.Find(owner.GetComponents<PlayMakerFSM>(), each => each.FsmName == director.Fsm) is not { } machine ||
            machine.Fsm.GetState(director.State) is not { } state ||
            machine.Fsm.GetState(director.To) is not { } to) {
            Logger.Warn($"Debug: '{director.Fsm}' of '{director.Path}' has no '{director.State}' and '{director.To}'");
            return;
        }

        if (_debugPlacing) {
            ForgetDebugSaves(owner);
        }

        foreach (var action in state.Actions) {
            action.Enabled &= !Array.Exists(
                action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.GetValue(action) is FsmEvent or FsmEvent[]
            );
        }

        var transitions = new List<FsmTransition>(state.Transitions);
        if (!transitions.Exists(each => each.EventName == FsmEvent.Finished.Name)) {
            transitions.Add(new FsmTransition { FsmEvent = FsmEvent.Finished });
        }

        foreach (var transition in transitions) {
            transition.ToState = to.Name;
            transition.ToFsmState = to;
        }

        state.Transitions = transitions.ToArray();
        Logger.Info($"Debug: '{director.Fsm}' of '{director.Path}' goes from '{state.Name}' to '{to.Name}'");
    }

    /// <summary>
    /// Lets the fight through what its room would keep it off by in this save, as the room loads for the fight and
    /// before the room's switches look at the save in their Start (USER 11-29 "把挡着的都当已满足": a creature that comes
    /// out only while its wish is taken, a boss whose room shuts once its gift is had, a fight of the third act in a
    /// save of the second, whose room then has the third act's look). Every switch of the game in the room that
    /// switches the fight's object, one above it or a creature of the fight by the save, a wish or the door the player
    /// came in by (TestGameObjectActivator, DeactivateIfPlayerdataTrue/False, ActivateIfPlayerdataTrue/False) is
    /// switched off itself and leaves the fight's side switched on, the other side of it off. A creature of the fight
    /// is one with health under its object: the crows of the first wave of Room_CrowCourt go off once the switch of
    /// the court is hit, and the wave waited for one of them for good (USER 11-29 "第54场会卡在第一波怪"). Of the 111
    /// fights, 22 such switches are on their creatures, none of which the room has off itself. The save stays as it is.
    /// </summary>
    private static void OpenDebugGates(Scene scene, GameObject thing) {
        var chain = new HashSet<GameObject>();
        for (var each = thing.transform; each != null; each = each.parent) {
            chain.Add(each.gameObject);
        }

        bool IsFights(GameObject target) => chain.Contains(target) ||
            target.transform.IsChildOf(thing.transform) && target.GetComponent<HealthManager>() != null;

        foreach (var root in scene.GetRootGameObjects()) {
            foreach (var gate in root.GetComponentsInChildren<TestGameObjectActivator>(true)) {
                var on = (GameObject?) ActivatorOnField?.GetValue(gate);
                var off = (GameObject?) ActivatorOffField?.GetValue(gate);
                if (on != null && IsFights(on)) {
                    OpenDebugGate(gate, on, off);
                } else if (off != null && IsFights(off)) {
                    OpenDebugGate(gate, off, on);
                }
            }

            foreach (var gate in root.GetComponentsInChildren<DeactivateIfPlayerdataTrue>(true)) {
                var target = gate.objectToDeactivate != null ? gate.objectToDeactivate : gate.gameObject;
                if (IsFights(target)) {
                    OpenDebugGate(gate, target, null);
                }
            }

            foreach (var gate in root.GetComponentsInChildren<DeactivateIfPlayerdataFalse>(true)) {
                var target = gate.objectToDeactivate != null ? gate.objectToDeactivate : gate.gameObject;
                if (IsFights(target)) {
                    OpenDebugGate(gate, target, null);
                }
            }

            foreach (var gate in root.GetComponentsInChildren<ActivateIfPlayerdataTrue>(true)) {
                var target = gate.objectToActivate != null ? gate.objectToActivate : gate.gameObject;
                if (IsFights(target)) {
                    OpenDebugGate(gate, target, null);
                }
            }

            foreach (var gate in root.GetComponentsInChildren<ActivateIfPlayerdataFalse>(true)) {
                var target = gate.objectToActivate != null ? gate.objectToActivate : gate.gameObject;
                if (IsFights(target)) {
                    OpenDebugGate(gate, target, null);
                }
            }
        }
    }

    /// <summary>
    /// Switches off a switch of the room that goes by the save, with what it started already (a test that waits a
    /// frame), and leaves the fight's side of it switched on and the other side off.
    /// </summary>
    private static void OpenDebugGate(MonoBehaviour gate, GameObject on, GameObject? off) {
        gate.enabled = false;
        gate.StopAllCoroutines();
        on.SetActive(true);
        if (off != null) {
            off.SetActive(false);
        }

        Logger.Info(
            $"Debug: '{ScenePath.Get(gate.transform)}' ({gate.GetType().Name}) would switch the fight by this save, " +
            $"and leaves '{on.name}' on" + (off != null ? $" and '{off.name}' off" : "")
        );
    }

    /// <summary>
    /// Hook for how a creature that the third act changes makes itself ready for that as it starts (BlackThreadState),
    /// its look, its health and its attacks of that act, which it does only in a save of the third act. The creatures
    /// of a fight that a trip opened in the part of a room that is there in the third act alone do so as well (USER
    /// 12-01 "还有虚空侵蚀在我这里似乎怪没有变颜色？").
    /// </summary>
    private bool OnThreadStart(Func<BlackThreadState, bool> orig, BlackThreadState self) {
        var playerData = PlayerData.instance;
        if (self.hasStarted || playerData.blackThreadWorld || _debugFight is not { IsOfThirdAct: true } fight ||
            FindDebugFight(fight) is not { } thing || !self.transform.IsChildOf(thing.transform)) {
            return orig(self);
        }

        Logger.Info($"Debug: '{ScenePath.Get(self.transform)}' starts as in the third act");
        playerData.blackThreadWorld = true;
        try {
            return orig(self);
        } finally {
            playerData.blackThreadWorld = false;
        }
    }

    /// <summary>
    /// Takes every player back to the start of the fight of a boss whose win leads to an ending or a long end of its
    /// own (see DebugEnds) as it is won, in a game that went on a trip of /1 or /2 in this run, instead of on to it,
    /// which a player cannot keep the others from (USER 11-08 "…打完会进结局，调试能不能不进结局", "结局太长了"; 11-21; USER
    /// 11-29 "那你能不能把打败丝母不进结局加回去（，我没办法控制我朋友打不打赢（", "加吧" for the boss of Abyss_Cocoon). Each game wins the fight
    /// by itself: a game whose word of the win came first takes the others back, and their own wins on the way are
    /// let go of too.
    /// </summary>
    /// <returns>Whether the ending is skipped, so that its state machine is not to hear the event.</returns>
    private bool SkipsDebugEnd(HutongGames.PlayMaker.Fsm fsm, string eventName) {
        if (!_wentOnDebugTrip) {
            return false;
        }

        foreach (var end in DebugEnds) {
            if (eventName != end.StartEvent || fsm.GameObject is not { } owner ||
                Array.IndexOf(end.Sequences, owner.name) < 0 || !IsScene(owner.scene.name, end.Scene)) {
                continue;
            }

            Logger.Info(
                $"Debug: '{GetPath(fsm)}' does not hear '{eventName}': the boss fight of '{end.Scene}' is won, so " +
                "every player goes back to its start instead of on to what follows the win"
            );
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: won. What follows the win is skipped; back to the start of the fight.",
                "调试：打赢了，跳过后面的结局演出，回到这一场开战的地方。"
            ));
            if (!_debugTravelling && !_debugPlacing) {
                var index = Array.FindIndex(DebugBosses, each => IsScene(each.Scene, end.Scene));
                Send(
                    BossRoomUpdateKind.DebugCommand, index.ToString(CultureInfo.InvariantCulture), "", "", "",
                    "1"
                );
                CarryOutDebugTrip(null, 1, index);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// The object of a fight in the loaded rooms, or null.
    /// </summary>
    private static GameObject? FindDebugFight(DebugFight fight) {
        for (var i = 0; i < SceneManager.sceneCount; i++) {
            var scene = SceneManager.GetSceneAt(i);
            if (IsScene(scene.name, fight.Room) && FindIn(scene, fight.Path) is { } thing) {
                return thing;
            }
        }

        return null;
    }

    /// <summary>
    /// The object at a path of a room, switched on or off, or null.
    /// </summary>
    private static GameObject? FindIn(Scene scene, string path) {
        var slash = path.IndexOf('/');
        var rootName = slash < 0 ? path : path[..slash];
        foreach (var root in scene.GetRootGameObjects()) {
            if (root.name != rootName) {
                continue;
            }

            if (slash < 0) {
                return root;
            }

            if (root.transform.Find(path[(slash + 1)..]) is { } found) {
                return found.gameObject;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether two names of rooms are the same, whatever the case of their letters.
    /// </summary>
    private static bool IsScene(string name, string other) {
        return string.Equals(name, other, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Puts the hero on the ground beside a creature, <see cref="DebugBesideDistance"/> from the middle of its body
    /// toward the door they came in by, or short of a wall there (USER 11-29 "32给我送到蚁后跟前了", "34位置也不对",
    /// "35也不对": a fight of one creature took the players to the door nearest to it, out of its sight, and the door of
    /// the guard of the ants leads on to their queen).
    /// </summary>
    private static void PlaceBeside(HeroController hero, HealthManager creature) {
        // A body that is off, like that of the guard of Ant_02 as it lies in the ground, has no bounds where it is
        Vector2 middle = creature.TryGetComponent<Collider2D>(out var body) && body.enabled
            ? body.bounds.center
            : creature.transform.position;
        var side = hero.transform.position.x < middle.x ? -1f : 1f;
        var wall = Physics2D.Raycast(middle, new Vector2(side, 0f), DebugBesideDistance, GroundLayers);
        var reach = wall.collider != null ? Mathf.Max(wall.distance - 1f, 0f) : DebugBesideDistance;
        Logger.Info($"Debug: putting the local player beside '{creature.name}', {reach:0.0} from it");
        PlaceOnGround(hero, middle + new Vector2(side * reach, 0f));
    }

    /// <summary>
    /// Puts the hero on the ground under a point of the room. Where that ground is under the range that starts the
    /// fight, as the range spans the point, it is looked for again from the top of the range: the point of a fight,
    /// the middle of the range, can lie in its floor, under which the game finds the ground, out of the fight and of
    /// the camera's reach (USER 12-03 "44场也是错的", "56没有怪": 8 and 11 under the floors of the encounters of
    /// Greymoor_04 and Cog_10_Destroyed). Not where the range lies elsewhere in the room, as the one of the encounter
    /// of Bone_East_25 far to the left of its point, from whose top the players were put on the roof of the room
    /// (USER 12-05 "第55场位置不对").
    /// </summary>
    private static void PlaceOnGround(HeroController hero, Vector2 over, Rect? range = null) {
        var ground = hero.FindGroundPoint(over, true);
        if (range is { } start && start.xMin <= over.x && over.x <= start.xMax && ground.y < start.yMin) {
            var fromTop = hero.FindGroundPoint(new Vector2(over.x, start.yMax - 0.5f), true);
            if (fromTop.y >= start.yMin) {
                Logger.Info(
                    $"Debug: the ground under ({over.x:0.0}, {over.y:0.0}) is {start.yMin - ground.y:0.0} under the " +
                    "range that starts the fight, and is looked for from the top of the range"
                );
                ground = fromTop;
            }
        }

        PutAt(hero, ground);
    }

    /// <summary>
    /// Puts the hero at a place of the room, with the camera on them.
    /// </summary>
    private static void PutAt(HeroController hero, Vector2 place) {
        var position = hero.transform.position;
        position.x = place.x;
        position.y = place.y;
        hero.transform.position = position;

        var body = hero.GetComponent<Rigidbody2D>();
        body.position = position;
        body.linearVelocity = Vector2.zero;
        GameCameras.instance.cameraController.PositionToHeroInstant(true);
        Logger.Info($"Debug: put the local player at ({position.x:0.0}, {position.y:0.0}), at the fight");
    }

    /// <summary>
    /// Where the range that starts a fight lies in the room, by the box on the object of the fight, switched on or
    /// not, if it has one.
    /// </summary>
    private static Rect? StartRangeOf(GameObject thing) {
        if (!thing.TryGetComponent<BoxCollider2D>(out var box)) {
            return null;
        }

        Vector2 one = box.transform.TransformPoint(box.offset - box.size / 2f);
        Vector2 other = box.transform.TransformPoint(box.offset + box.size / 2f);
        return Rect.MinMaxRect(
            Mathf.Min(one.x, other.x), Mathf.Min(one.y, other.y), Mathf.Max(one.x, other.x), Mathf.Max(one.y, other.y)
        );
    }
}
