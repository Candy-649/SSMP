using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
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
/// /0 with the key turns the commands on (see DebugFightCommand). /1 takes every player to the next boss fight (see
/// DebugBosses) and /2 to the next encounter (see DebugEncounters), each list in an order of its own that looks random,
/// or to the one of the number given after it. A fight need not be won to go on to the next (USER 11-29 "因为主要收集
/// 数据，而不是要打过，所以不要写成必须打败才可以去下一个那样"): the last wave of an encounter is told as it comes. Every
/// player's game carries it out for its own player: it sets the switches of its save that the fight marks as met or
/// won back to false, has what the room saves of the fight held as never done as the room loads, takes the player in
/// through the door nearest to the fight and puts them where it starts, but for a creature of a room. In a game that
/// went on such a trip, the win of a boss whose win leads to an ending takes every player back to the start of its
/// fight instead of on to the ending (see SkipsDebugEnd).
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
    /// and jumps, which another player cannot keep them from either.
    /// </summary>
    private static readonly (string Scene, string[] Sequences, string StartEvent)[] DebugEnds = [
        ("Cradle_03", ["Death Sequence", "Death Sequence Cursed"], "DEATH START"),
        ("Abyss_Cocoon", ["Superjump Sequence"], "LACE DEFEATED")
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
    /// The item that takes back what the cocoon of a death holds from anywhere, which a game that went on a trip of /1
    /// or /2 in this run always has one of (USER 11-29 "然后下个版本debug给一下无限噬丝虫"): the players die a lot on
    /// the trips, far from where their cocoon was left.
    /// </summary>
    private const string DebugSilkEaterName = "Silk Grub";

    /// <summary>
    /// How often, in seconds, a game that went on a trip looks whether its player has the item of
    /// <see cref="DebugSilkEaterName"/> still.
    /// </summary>
    private const float DebugSilkEaterCheckTime = 1f;

    /// <summary>
    /// The number of the debug chat command that gives every player shell shards, as it is sent (see
    /// <see cref="RunDebugShards"/>).
    /// </summary>
    public const string DebugShardsCommand = "3";

    /// <summary>
    /// The number in its list of the fight that /1 and /2 without a number take every player to next, by the command,
    /// in this run of the game: one past the last that any player went to.
    /// </summary>
    private readonly int[] _debugNext = new int[3];

    /// <summary>
    /// The fight that the local player is on their way to, or at.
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
    /// Whether this game went on a trip of /1 or /2 in this run, after which the win of a boss whose win leads to an
    /// ending leads back to the start of its fight (see SkipsDebugEnd) and the local player always has a silk eater
    /// (see KeepDebugSilkEater).
    /// </summary>
    private bool _wentOnDebugTrip;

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
    /// How many fights the list of a command has, 1 for the bosses and 2 for the encounters.
    /// </summary>
    public static int DebugFightCount(int command) => DebugFightsOf(command).Length;

    /// <summary>
    /// The fights of a command, 1 for the bosses and 2 for the encounters.
    /// </summary>
    private static DebugFight[] DebugFightsOf(int command) => command == 1 ? DebugBosses : DebugEncounters;

    /// <summary>
    /// Carries out the debug chat command /1 or /2 that the local player typed, in every player's game.
    /// </summary>
    /// <param name="command">1 for a boss fight, 2 for an encounter.</param>
    /// <param name="number">The number of the fight in its list, from 1, or null for the next.</param>
    public void RunDebugTrip(int command, int? number) {
        var index = number is { } given ? given - 1 : _debugNext[command] % DebugFightCount(command);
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
        if (add > 0) {
            HeroController.instance.AddShards(add);
        }

        Logger.Info(
            $"Debug: shell shards for every player, by {by ?? "the local player"}: {add} more here, " +
            $"{playerData.ShellShards} of {cap}"
        );
        UiManager.InternalChatBox.AddMessage(by == null
            ? Lang.Pick(
                $"Debug: shell shards for everyone; you have {playerData.ShellShards} of {cap}.",
                $"调试：给大家加了甲壳碎片，你现在有 {playerData.ShellShards} 个（最多 {cap} 个）。"
            )
            : Lang.Pick(
                $"{by} gave everyone shell shards (debug); you have {playerData.ShellShards} of {cap}.",
                $"{by} 用调试命令给大家加了甲壳碎片，你现在有 {playerData.ShellShards} 个（最多 {cap} 个）。"
            ));
    }

    /// <summary>
    /// Another player typed the debug chat command /1, /2 or /3, which this game carries out for its own player.
    /// </summary>
    private void OnDebugCommand(BossRoomUpdate update) {
        var name = _playerData.TryGetValue(update.PlayerId, out var sender) ? sender.Username : $"#{update.PlayerId}";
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
            } else if (Time.unscaledTime > _debugTravelUntil) {
                Logger.Info("Debug: the local player could not go to the fight in time: " + DescribeWhyNotFree());
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    "Debug: you couldn't be sent, as you were busy. Type the command again.",
                    "调试：你一直在忙，没能传送过去，再输一次命令。"
                ));
                _debugTravelling = false;
            } else if (IsLocalHeroFree()) {
                _debugTravelling = false;
                DebugTravelNow();
            }
        }

        if (!_debugPlacing || _debugFight is not { } fight) {
            return;
        }

        if (Time.unscaledTime > _debugPlaceUntil) {
            Logger.Info("Debug: the local player never came into the room of the fight");
            SceneManager.sceneLoaded -= ClearDebugFight;
            _debugPlacing = false;
            return;
        }

        if (!IsScene(SceneManager.GetActiveScene().name, fight.Scene) || !IsLocalHeroFree()) {
            return;
        }

        _debugPlacing = false;
        SceneManager.sceneLoaded -= ClearDebugFight;
        var thing = FindDebugFight(fight);
        if (fight.Place) {
            PlaceOnGround(HeroController.instance, fight.StandOver);
        } else if (thing != null && thing.GetComponentInChildren<HealthManager>() is { } creature) {
            PlaceBeside(HeroController.instance, creature);
        }

        if (thing == null || !thing.activeInHierarchy) {
            Logger.Info(
                $"Debug: '{fight.Path}' of '{fight.Room}' is {(thing == null ? "not there" : "switched off")} " +
                "in this save"
            );
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: this fight isn't on in this save now (the story may not be there or past it, or it comes " +
                $"on as you get close). Type /{_debugCommand} for the next.",
                $"调试：这一场在这个存档里现在没有出现（可能剧情还没到、已经过去，或者要走近才出来），可以输 /{_debugCommand} 去下一场。"
            ));
        }

        if (_debugCommand == 2 && thing != null) {
            _debugBattle = thing.GetComponent<BattleScene>();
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
    /// Gives the local player a silk eater whenever they have none, once a second, in a game that went on a trip of /1
    /// or /2 in this run (see <see cref="DebugSilkEaterName"/>), without the game's word of an item got.
    /// </summary>
    private void KeepDebugSilkEater() {
        if (!_wentOnDebugTrip || Time.unscaledTime < _debugSilkEaterCheckAt) {
            return;
        }

        _debugSilkEaterCheckAt = Time.unscaledTime + DebugSilkEaterCheckTime;
        var item = CollectableItemManager.GetItemByName(DebugSilkEaterName);
        if (item == null || item.CollectedAmount > 0) {
            return;
        }

        item.Collect(1, false);
        Logger.Info("Debug: the local player had no silk eater, and has one again");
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
    /// Sets the switches of the save that the fight marks as met or won back to false, and sends the local player to
    /// the room of the fight, whose own save of it is to hold it as never done as it loads.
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
            if (!playerData.GetBool(record)) {
                continue;
            }

            playerData.SetBool(record, false);
            Logger.Info($"Debug: '{record}' of the save is false again, for the fight anew");
        }

        var gameManager = global::GameManager.instance;
        HeroController.instance.RecordLeaveSceneCState();
        gameManager.BeginSceneTransition(new global::GameManager.SceneLoadInfo {
            SceneName = fight.Scene,
            EntryGateName = fight.Gate,
            WaitForSceneTransitionCameraFade = true
        });
        if (!gameManager.IsInSceneTransition) {
            Logger.Warn($"Debug: the game didn't start the move to '{fight.Scene}'");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: the game didn't let you go. Type the command again.",
                "调试：游戏没让你过去，再输一次命令。"
            ));
            return;
        }

        Logger.Info($"Debug: sending the local player to door '{fight.Gate}' of '{fight.Scene}', for the fight");
        SceneManager.sceneLoaded += ClearDebugFight;
        _debugPlacing = true;
        _debugPlaceUntil = Time.unscaledTime + DebugPlaceWaitTime;
    }

    /// <summary>
    /// Has the save hold what the room of the fight saves of it as never done, as that room loads for the trip, before
    /// its objects read what the save holds of them (in Start): its win, the creatures of its waves that stay dead
    /// until a rest, a floor that gives way as it starts. Not before the trip: a game that leaves that room has its
    /// objects write into the save what they are as it goes (GameManager.SaveLevelState).
    /// </summary>
    private void ClearDebugFight(Scene scene, LoadSceneMode mode) {
        if (_debugFight is not { } fight || !IsScene(scene.name, fight.Room)) {
            return;
        }

        SceneManager.sceneLoaded -= ClearDebugFight;
        if (FindIn(scene, fight.Path) is not { } thing) {
            Logger.Info($"Debug: '{fight.Path}' is not in '{scene.name}' as it loads");
            return;
        }

        var saved = SceneData.instance.PersistentBools;
        foreach (var item in thing.GetComponentsInChildren<PersistentBoolItem>(true)) {
            var data = item.ItemData;
            if (!saved.TryGetValue(data.SceneName, data.ID, out var was) || !was.Value) {
                continue;
            }

            saved.SetValue(new PersistentItemData<bool> {
                ID = data.ID,
                SceneName = data.SceneName,
                Value = false,
                IsSemiPersistent = was.IsSemiPersistent
            });
            Logger.Info($"Debug: '{data.ID}' in '{data.SceneName}' is no longer saved as done, for the fight anew");
        }

        OpenDebugGates(scene, thing);
    }

    /// <summary>
    /// Lets the fight through what its room would keep it off by in this save, as the room loads for the trip and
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
    /// Takes every player back to the start of the fight of a boss whose win leads to an ending (see DebugEnds) as it
    /// is won, in a game that went on a trip of /1 or /2 in this run, instead of on to the ending, which a player
    /// cannot keep the others from (USER 11-08 "…打完会进结局，调试能不能不进结局", "结局太长了"; 11-21; USER 11-29 "那你能不能把
    /// 打败丝母不进结局加回去（，我没办法控制我朋友打不打赢（", "加吧" for the boss of Abyss_Cocoon). Each game wins the fight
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
                "every player goes back to its start instead of on to the ending"
            );
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: won. The ending is skipped; back to the start of the fight.",
                "调试：打赢了，跳过结局，回到这一场开战的地方。"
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
        Vector2 middle = creature.TryGetComponent<Collider2D>(out var body)
            ? body.bounds.center
            : creature.transform.position;
        var side = hero.transform.position.x < middle.x ? -1f : 1f;
        var wall = Physics2D.Raycast(middle, new Vector2(side, 0f), DebugBesideDistance, GroundLayers);
        var reach = wall.collider != null ? Mathf.Max(wall.distance - 1f, 0f) : DebugBesideDistance;
        Logger.Info($"Debug: putting the local player beside '{creature.name}', {reach:0.0} from it");
        PlaceOnGround(hero, middle + new Vector2(side * reach, 0f));
    }

    /// <summary>
    /// Puts the hero on the ground under a point of the room.
    /// </summary>
    private static void PlaceOnGround(HeroController hero, Vector2 over) {
        var ground = hero.FindGroundPoint(over, true);
        var position = hero.transform.position;
        position.x = ground.x;
        position.y = ground.y;
        hero.transform.position = position;

        var body = hero.GetComponent<Rigidbody2D>();
        body.position = position;
        body.linearVelocity = Vector2.zero;
        GameCameras.instance.cameraController.PositionToHeroInstant(true);
        Logger.Info($"Debug: put the local player at ({position.x:0.0}, {position.y:0.0}), at the fight");
    }
}
