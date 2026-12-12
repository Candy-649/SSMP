using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// TEMPORARY debug: the fights that /1 and /2 take the players to (see BossRoomCoop.DebugCommands), found in the
/// game's rooms by local/scripts/fight_places1129.py of the tools: every encounter (BattleScene), every boss room (the
/// outermost object named as a boss scene, with what its objects test or mark of the save) and every creature of a
/// room that marks as it dies that it was beaten, with the switches of the save that they mark as met or won, the door
/// nearest to them, and where an encounter starts or the camera of a boss room holds, or its own trigger that starts
/// it. After those, by room, the bosses that show their title as they start in a room of no other fight of the lists,
/// and the boss of Abyss_Cocoon, whose title is of its own (USER 11-29 "哟，这也能漏，不会还有第二个这样的房间吧，加吧"), so
/// that the numbers that the lists had keep their fights. A boss room that is a part of the fight of another, of the
/// same room and the rooms loaded into it, is left out, and the last of the list takes its number (USER 11-29
/// "38重复了"): the golem's camera and its rest, and the hatch of the conductor of the ward with the husks it calls. So
/// are two encounters of the game that nobody can fight: one that nothing switches on (Dust_03), and one whose four
/// waves hold no creature (Under_07c). And a boss that another room has the same fight of, or that only helps the
/// players there or lies there for nothing (USER 12-01 "boss 35重复了", "45打不了", "这个次席怎么哪都能打"): the flying one
/// of Greymoor_05, which Greymoor_08 has, the knights of Song_27, Song_25, Song_02 and Hang_07, whose fight is that of
/// Hang_17b, and the encounter of Bone_18 of its third act, which is the one of its quest. What keeps a fight from its
/// place in a save that went past it, and how it starts, was read room by room for those that were not fought on 11-29
/// (USER 11-30 "昨天的log我们没打成的你都改过了吗？"). After the trips of 12-03: the hidden encounter of Bone_01 is come
/// into from above, through the floor that gives way, as the game lets one in, which uncovers it (USER 12-03
/// "29打的就不正常，黑的…是不是这是个隐藏房间之类的"; from its side door its cover stayed on); that of Ant_02 starts as
/// its guard wakes, beside whom the players are put now (USER "34场位置有问题": its point, in the range that starts
/// it, is far from the guard, who never woke); and that of the third act of Greymoor_04 from its door, whose point
/// lay in its floor, which put the players under it (USER "44场也是错的"). The boss of Bone_15 goes by three more
/// switches of the save, as its state machine picks its way in: one that had come in by its invasion once took that
/// way again, to its place far to the right of the room, fell out of it and died at once at full health in the scene
/// host's game (USER 12-03 "第5场boss有bug，找不到在哪了"). After the trips of 12-05: the encounter of Under_18 is come
/// into by its right door, as its upper one lies over the hatch that its fight shuts, which sent the players back up
/// at once (USER 12-05 "第18场打不了"); and that of Shadow_18 from its door, as its range lies over maggot water all
/// through, of which the players were kept out (USER 12-03 "41能不能不要给我放蛆水里") onto the roof of the room (USER
/// 12-05 "41遭遇战给我放到遭遇战房间上面去了"). After the trips of 12-06, the encounter of Bone_Steel_Servant is left out too,
/// and the last of the list takes its number: the door of its room opens only by a wish, and its fight only after a
/// talk in it, and none of its creatures came out on its trip (USER 12-06 "15场遭遇战没有怪，这个要么删了吧，那个好像是钢魂特有的").
/// The fights that game 1.1 added (USER 12-12 "还有那个调试模式能不能把海悲丝的boss和遭遇战也放进去") stand at the end of both lists,
/// so that the numbers that the lists had keep their fights; each was read in its room, and the ground under its point
/// found by the colliders there (local/scripts/ground_under.py). The islands have no door but those of the boats, and
/// the players come in out of the submersible, as in the game: it is there only once a save has it, so the trip gives
/// it to the save, and without it they would fall into the sea, where the game never ends an entry from below. Its
/// other door, the one for a fast travel, leaves the screen black without one. After the trips of 12-12, the players
/// are put over the water of the boss room of Bay_Island_Basement, which has no ground in it, and on the airship before
/// the first deck of Bay_Armada, which comes up only as a player is there: the ground that was looked for under the
/// points of both was that far below the room, which killed them (USER 12-12 "第48场不在boss房里").
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// Where the player is put at a fight.
    /// </summary>
    private enum DebugPlace {
        /// <summary>
        /// On the ground under the point of the fight, in the range that starts it, or at what a player reaches for
        /// to start it (Bay_Raft, Bay_Island_Test, the first deck of Bay_Armada).
        /// </summary>
        Point,

        /// <summary>
        /// At the point of the fight itself, over the water of a room that the game lets a player fall into through
        /// floors that give way, and that has no ground in it.
        /// </summary>
        Over,

        /// <summary>
        /// On the ground under the point of the fight, which the trip starts itself a moment later (see
        /// DebugStartTime): in the game it starts as a player has taken the crest of the room (Bay_Fort_08), or as they
        /// gave away what a wish asks for (Bay_Fort_12), which a trip can do neither of.
        /// </summary>
        Start,

        /// <summary>
        /// Beside the one creature that the fight is of, where it is in the room (see PlaceBeside).
        /// </summary>
        Beside,

        /// <summary>
        /// Where the door lets them in: the fight starts there, or, where its range has nothing to stand on but maggot
        /// water (Shadow_18), as they go on into it.
        /// </summary>
        Door
    }

    /// <summary>
    /// A fight to go to: the scene to load and the door of it to come in through, the room that holds the fight (the
    /// scene itself or one that it loads into itself), the path of its object there (the encounter, the outermost
    /// object of the boss's room, or the creature), the switches of the save that it goes by, which are set to false
    /// as it is to be met and won anew, and to true with a '+' before them, as it is met for the first time, as
    /// another one is fought before it, or as what the players come in by is there only with it (the first that is set
    /// to false and is no meeting tells that the fight is won, see IsDebugFightWon), where the player is
    /// put, and the point over the ground there. And where a state machine of the scene chooses what of it there is,
    /// the one that is to choose the fight, and where a hatch of the scene around the fight's room is shut until the
    /// fight is won, that hatch, whose save is to hold it as shut too (USER 11-30 "还有失敷怨魂也没关门"). And what of that
    /// scene the game has off for the fight, which this save has on: the husks that come to the ward once its boss is
    /// dead (USER 12-01 "场上一直出小怪"), and the floor of the room's other fight, in the same place as this one's, of
    /// which one stayed as the other broke (USER 12-01 "地板不会没掉").
    /// </summary>
    private sealed record DebugFight(
        string Scene,
        string Gate,
        string Room,
        string Path,
        string[] Records,
        DebugPlace Place,
        Vector2 StandOver,
        DebugDirector? Director = null,
        string? Hatch = null,
        string? Off = null
    ) {
        /// <summary>
        /// Whether the fight is in the part of its room that is there in the third act alone.
        /// </summary>
        public bool IsOfThirdAct => Path.Contains("Black Thread World") || Path.Contains("Act 3 ");
    }

    /// <summary>
    /// A state machine of a scene that chooses by the save, the wishes or the door what of the room there is (see
    /// DirectDebugRoom): the path of its object, its name, the state that chooses, and the state that it goes on to
    /// from there for the fight.
    /// </summary>
    private sealed record DebugDirector(string Path, string Fsm, string State, string To);

    private static readonly DebugFight[] DebugBosses = [
        new(
            "Bone_01", "top2 extra", "Bone_01", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone01"],
            DebugPlace.Point, new Vector2(76.0f, 72.0f)
        ),
        new(
            "Slab_10b", "left1", "Slab_10b", "Boss Scene", ["encounteredFirstWeaver"], DebugPlace.Point,
            new Vector2(42.0f, 12.0f), new("Shrine First Weaver", "Inspection", "Init", "Idle")
        ),
        new(
            "Bonegrave", "door1", "Bonegrave", "Pilgrim Groups/Rosary Pilgrim Scene/Rosary Pilgrim",
            ["bonegraveRosaryPilgrimDefeated"], DebugPlace.Beside, new Vector2(219.4f, 7.9f),
            new("Pilgrim Groups", "Control", "Init", "Rosary Pilgrim")
        ),
        new(
            "Ward_02", "bot1", "Ward_02_boss", "Boss Scene", ["wardBossDefeated", "wardBossEncountered",
            "wardBossHatchOpened"], DebugPlace.Point, new Vector2(50.2f, 8.7f), null,
            "Boss Scene Parent/Pipe_Vent_Hatch", "Boss Scene Parent/Respawn Scene"
        ),
        new(
            "Bone_15", "bot1", "Bone_15", "Boss Scene", ["nuuEncountered_skullKing", "skullKingDefeated",
            "skullKingDefeatedBlackThreaded", "skullKingAwake", "skullKingWillInvade", "skullKingInvaded"],
            DebugPlace.Point, new Vector2(99.6f, 15.6f)
        ),
        new(
            "Song_Tower_01", "door_cutsceneEndLaceTower", "Song_Tower_01", "Boss Scene", ["defeatedLaceTower",
            "+encounteredLaceTower", "laceTowerDoorOpened"], DebugPlace.Door, new Vector2(54.0f, 104.8f)
        ),
        new(
            "Clover_19", "left1", "Clover_19", "Boss Scene", ["defeatedWhiteCloverstag", "encounteredWhiteCloverstag"],
            DebugPlace.Point, new Vector2(37.0f, 16.1f)
        ),
        new(
            "Crawl_04", "left1", "Crawl_04", "Roof Crab", ["roofCrabDefeated"], DebugPlace.Beside,
            new Vector2(90.7f, 14.9f)
        ),
        new(
            "Bone_East_18b", "top1", "Bone_East_18b", "Boss Scene", ["defeatedAntTrapper", "+encounteredAntTrapper"],
            DebugPlace.Point, new Vector2(170.2f, 10.8f)
        ),
        new(
            "Shellwood_22", "right1", "Shellwood_22", "Boss Scene", ["defeatedSeth", "encounteredSeth"],
            DebugPlace.Point, new Vector2(136.4f, 6.5f)
        ),
        new(
            "Coral_11", "left1", "Coral_11", "Black Thread States Thread Only Variant/Normal World/Boss Scene",
            ["+defeatedCoralDrillerSolo", "defeatedCoralDrillers", "encounteredCoralDrillers",
            "nuuEncountered_coralDrillers"], DebugPlace.Point, new Vector2(57.8f, 25.5f)
        ),
        new(
            "Shellgrave", "bot1", "Shellgrave", "Event Control/Rosary Pilgrim Scene/Rosary Pilgrim",
            ["defeatedShellwoodRosaryPilgrim"], DebugPlace.Beside, new Vector2(59.7f, 10.5f),
            new("Event Control", "Control", "Plinney?", "Rosary Pilgrim")
        ),
        new(
            "Greymoor_08", "left2", "Greymoor_08_boss", "Vampire Gnat Scene/Vampire Gnat", ["defeatedVampireGnatBoss"],
            DebugPlace.Point, new Vector2(33.0f, 10.0f)
        ),
        new(
            "Coral_Judge_Arena", "right1", "Coral_Judge_Arena", "Boss Scene", ["defeatedLastJudge",
            "+encounteredLastJudge"], DebugPlace.Point, new Vector2(52.0f, 36.0f)
        ),
        new(
            "Bone_04", "bot2", "Bone_04", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone06"],
            DebugPlace.Point, new Vector2(164.0f, 14.9f)
        ),
        new(
            "Library_13", "right2", "Library_13", "Grand Stage Scene/Boss Scene TormentedTrobbio",
            ["defeatedTormentedTrobbio", "defeatedTrobbio", "encounteredTormentedTrobbio", "encounteredTrobbio"],
            DebugPlace.Point, new Vector2(74.0f, 17.2f),
            new("Grand Stage Scene", "Control", "Act Check", "Trobbio Ready 2")
        ),
        new(
            "Belltown_08", "right1", "Belltown_08", "Boss Scene", ["defeatedWispPyreEffigy"], DebugPlace.Point,
            new Vector2(55.5f, 14.6f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08_boss_beastfly", "Boss Scene Beastfly",
            ["defeatedBoneFlyerGiantGolemScene", "encounteredSongGolem"], DebugPlace.Point, new Vector2(83.2f, 17.8f),
            Off: "Boss Scene/Lava Plats"
        ),
        new(
            "Shellwood_11b_Memory", "door_wakeInMemory", "Shellwood_11b_Memory", "Boss Scene", ["defeatedFlowerQueen",
            "encounteredFlowerQueen"], DebugPlace.Point, new Vector2(18.5f, 113.7f)
        ),
        new(
            "Coral_29", "left1", "Coral_29", "Boss Scene", ["defeatedZapCoreEnemy", "nuuEncountered_zapNest"],
            DebugPlace.Point, new Vector2(171.5f, 26.4f)
        ),
        new(
            "Belltown_Shrine", "right1", "Belltown_Shrine",
            "Black Thread States Thread Only Variant/Normal World/Boss Scene", ["encounteredSpinner",
            "spinnerDefeated"], DebugPlace.Point, new Vector2(53.7f, 13.2f)
        ),
        new(
            "Clover_10", "left1", "Clover_10", "Boss Scene", ["encounteredCloverDancers"], DebugPlace.Point,
            new Vector2(85.8f, 46.0f)
        ),
        new(
            "Organ_01", "left1", "Organ_01", "Boss Scene", ["defeatedPhantom"], DebugPlace.Point,
            new Vector2(84.4f, 112.9f)
        ),
        new(
            "Ant_19", "left1", "Ant_19", "Boss Control/Boss Scene", ["defeatedBoneFlyerGiant"], DebugPlace.Point,
            new Vector2(54.1f, 40.1f)
        ),
        new(
            "Library_13", "right2", "Library_13", "Grand Stage Scene/Boss Scene Trobbio", ["defeatedTrobbio",
            "defeatedTormentedTrobbio", "encounteredTormentedTrobbio", "encounteredTrobbio"], DebugPlace.Point,
            new Vector2(74.0f, 17.2f), new("Grand Stage Scene", "Control", "Act Check", "Act 2")
        ),
        new(
            "Bone_East_12", "bot1", "Bone_East_12", "Boss Scene", ["defeatedLace1", "encounteredLace1",
            "encounteredLace1Grotto"], DebugPlace.Point, new Vector2(94.0f, 15.8f)
        ),
        new(
            "Crawl_10", "right1", "Crawl_10", "Area_States/Infected/Blue Assistant", ["BlueAssistantEnemyEncountered"],
            DebugPlace.Beside, new Vector2(16.8f, 8.0f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Boss Scene", ["defeatedCoralKing",
            "encounteredCoralKing"], DebugPlace.Point, new Vector2(50.6f, 558.2f)
        ),
        new(
            "Abyss_Cocoon", "door_entry", "Abyss_Cocoon", "Boss Control", ["EncounteredLostLace"], DebugPlace.Door,
            new Vector2(31.7f, 11.6f)
        ),
        new(
            "Hang_17b", "left1", "Hang_17b", "Boss Scene - To Additive Load", ["defeatedSongChevalierBoss",
            "encounteredSongChevalierBoss", "songChevalierEncounterCooldown"], DebugPlace.Point,
            new Vector2(40.4f, 11.0f)
        ),
        new(
            "Bone_07", "right1", "Bone_07", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone07"],
            DebugPlace.Point, new Vector2(64.0f, 24.9f)
        ),
        new(
            "Bone_East_25", "door1", "Bone_East_25", "Battle Scene/Wave 1/Bone Hunter Throw",
            ["defeatedGuardBoneEast25"], DebugPlace.Beside, new Vector2(137.6f, 9.8f)
        ),
        new(
            "Bone_05", "bot1", "Bone_05_boss", "Boss Scene", ["defeatedBellBeast", "encounteredBellBeast"],
            DebugPlace.Point, new Vector2(85.4f, 6.8f)
        ),
        new(
            "Cog_07", "left1", "Cog_07", "Black Thread States/Normal World/Repairable Scene/Song Automaton Ball (1)",
            ["cog7_automaton_defeated", "cog7_automatonDestroyed", "cog7_automatonRepairing"], DebugPlace.Beside,
            new Vector2(27.6f, 55.7f)
        ),
        new(
            "Coral_39", "right1", "Coral_39", "Coral Warrior Grey", ["defeatedGreyWarrior", "+wokeGreyWarrior"],
            DebugPlace.Beside, new Vector2(126.1f, 7.6f)
        ),
        new(
            "Shellwood_18", "left1", "Shellwood_18", "Boss Scene Parent", ["defeatedSplinterQueen",
            "encounteredSplinterQueen", "nuuEncountered_splinterQueen"], DebugPlace.Point, new Vector2(43.8f, 12.6f)
        ),
        new(
            "Bone_06", "bot1", "Bone_06", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone06"],
            DebugPlace.Point, new Vector2(80.5f, 35.6f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08_boss_golem", "Boss Scene", ["defeatedSongGolem",
            "encounteredSongGolem"], DebugPlace.Point, new Vector2(81.3f, 12.3f)
        ),
        new(
            "Dock_09", "left1", "Dock_09", "Boss Scene", ["defeatedDockForemen", "encounteredDockForemen"],
            DebugPlace.Point, new Vector2(32.2f, 16.4f)
        ),
        new(
            "Cog_Dancers", "bot1", "Cog_Dancers", "Boss Scene", ["defeatedCogworkDancers", "encounteredCogworkDancers"],
            DebugPlace.Point, new Vector2(39.9f, 10.8f)
        ),
        new(
            "Bellway_Centipede_Arena", "top1", "Bellway_Centipede_Arena", "Boss Scene", [], DebugPlace.Point,
            new Vector2(95.9f, 14.2f)
        ),
        new(
            "Coral_33", "right1", "Coral_33",
            "Black Thread States/Black Thread World/Garmond Scenes/Garmond Black Threaded Scene/Garmond Black Threaded Fighter",
            ["garmondBlackThreadDefeated"], DebugPlace.Beside, new Vector2(23.7f, 62.0f)
        ),
        new(
            "Bonetown", "right2", "Bonetown_boss", "Boss Scene", ["skullKingKilled", "+skullKingInvaded"],
            DebugPlace.Point, new Vector2(272.0f, 12.0f)
        ),
        new(
            "Cradle_03", "left2", "Cradle_03", "Boss Scene", ["encounteredSilk"], DebugPlace.Point,
            new Vector2(40.3f, 139.7f)
        ),
        new(
            "Bay_Island_Tavern", "door1", "Bay_Island_Tavern", "Gull Attack Control/Gull Attacking",
            ["bayHugeGullChasedFromTavern", "bayTavernUpperGuardrailBroken", "bayTavernLowerPlatBroken",
            "bayTavernMiddlePlatBroken", "bayTavernUpperPlatBroken"], DebugPlace.Point, new Vector2(280.5f, 31.0f),
            new("Gull Attack Control", "Control", "Check", "Attack Start")
        ),
        new(
            "Bay_Island_Pillars", "bot_sub", "Bay_Island_Pillars", "Boss Scene",
            ["defeatedBayGull", "+UnlockedBaySubmersible"], DebugPlace.Point, new Vector2(102.0f, 178.0f)
        ),
        new(
            "Bay_Cave_10", "right1", "Bay_Cave_10", "Boss Scene", ["defeatedBlueAngel", "+encounteredBlueAngel"],
            DebugPlace.Point, new Vector2(44.5f, 14.0f)
        ),
        new(
            "Bay_Island_Basement", "left2", "Bay_Island_Basement_boss", "Boss Scene", ["blueWhale_encountered"],
            DebugPlace.Over, new Vector2(303.0f, 13.0f)
        ),
        new(
            "Bay_Treasure_Island", "bot_sub", "Bay_Treasure_Island", "Boss Scene Control/Boss Scene",
            ["bayPirateBossFinalEncountered", "upgradedSeafarerCrest"], DebugPlace.Point, new Vector2(304.5f, 30.0f)
        ),
    ];

    private static readonly DebugFight[] DebugEncounters = [
        new(
            "Slab_23", "right1", "Slab_23", "Battle Scene", ["visitedUpperSlab"], DebugPlace.Point,
            new Vector2(98.2f, 14.9f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 2", [],
            DebugPlace.Point, new Vector2(53.7f, 288.1f)
        ),
        new("Greymoor_20c", "left1", "Greymoor_20c", "Battle Scene", [], DebugPlace.Point, new Vector2(37.4f, 36.9f)),
        new(
            "Under_07", "right2", "Under_07", "Battle Scene", ["under07_battleCompleted"], DebugPlace.Point,
            new Vector2(42.2f, 6.2f)
        ),
        new(
            "Hang_04", "left1", "Hang_04", "Black Thread States/Black Thread World/Battle Scene Act3", [],
            DebugPlace.Point, new Vector2(20.8f, 8.7f)
        ),
        new("Dock_08", "left2", "Dock_08", "Battle Scene", [], DebugPlace.Point, new Vector2(29.2f, 28.5f)),
        new(
            "Ant_21", "right1", "Ant_21", "Battle Scene Control/Battle Scene Init", ["ant21_InitBattleCompleted"],
            DebugPlace.Point, new Vector2(73.8f, 76.1f)
        ),
        new(
            "Dust_11", "bot1", "Dust_11", "Steel Soul States/Regular/NPC Control/Act 3 Thread Cores/Battle Scene Act3",
            ["silkFarmAbyssCoresCleared"], DebugPlace.Point, new Vector2(102.6f, 10.4f)
        ),
        new(
            "Greymoor_04", "right2", "Greymoor_04", "Black Thread States Thread Only Variant/Normal World/Battle Scene",
            ["greymoor_04_battleCompleted"], DebugPlace.Point, new Vector2(20.3f, 13.3f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 3", [],
            DebugPlace.Point, new Vector2(53.7f, 340.1f)
        ),
        new(
            "Bone_18", "left1", "Bone_18", "Quest Scene/Final Encounter/Battle Scene", [], DebugPlace.Point,
            new Vector2(38.4f, 24.6f)
        ),
        new(
            "Clover_04b", "left2", "Clover_04b", "Battle Scene", ["aspid06_battleComplete"], DebugPlace.Point,
            new Vector2(23.6f, 24.5f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 1", [],
            DebugPlace.Point, new Vector2(56.4f, 262.5f)
        ),
        new(
            "Dust_11", "bot1", "Dust_11", "Steel Soul States/Regular/NPC Control/Battle Scene 1",
            ["silkFarmBattle1_complete"], DebugPlace.Point, new Vector2(104.0f, 10.4f)
        ),
        new(
            "Cog_10_Destroyed", "bot1", "Cog_10_Destroyed", "Battle Scene", ["completedCog10_abyssBattle"],
            DebugPlace.Point, new Vector2(12.3f, 77.4f)
        ),
        new(
            "Library_02", "right2", "Library_02", "GameObject/Battle Scene Control/Battle Scene",
            ["completedLibraryEntryBattle"], DebugPlace.Point, new Vector2(76.3f, 40.0f),
            new("GameObject/Battle Scene Control", "Control", "Check", "First Battle")
        ),
        new(
            "Library_02", "right2", "Library_02", "GameObject/Battle Scene Control/Battle Scene Acolyte",
            ["completedLibraryAcolyteBattle"], DebugPlace.Point, new Vector2(77.2f, 39.5f),
            new("GameObject/Battle Scene Control", "Control", "Check", "Second Battle")
        ),
        new("Under_18", "right1", "Under_18", "Battle Scene", [], DebugPlace.Point, new Vector2(118.0f, 42.5f)),
        new(
            "Shellgrave", "bot1", "Shellgrave", "Event Control/Plinney Rescue Scene/Battle Scene", ["savedPlinney"],
            DebugPlace.Point, new Vector2(60.8f, 13.8f), new("Event Control", "Control", "Plinney?", "Plinney")
        ),
        new(
            "Song_04", "bot1", "Song_04", "Black Thread States/Normal World/Scene States/Battle Scene",
            ["song_04_battleCompleted"], DebugPlace.Point, new Vector2(53.8f, 10.9f)
        ),
        new(
            "Slab_16", "door1", "Slab_16", "Event Control/Battle Cloakless Scene", ["slab_cloak_battle_completed"],
            DebugPlace.Point, new Vector2(25.4f, 33.0f), new("Event Control", "Control", "Idle", "Battle Cloakless")
        ),
        new(
            "Ant_21", "right1", "Ant_21", "Battle Scene Control/Battle Scene Extra", [], DebugPlace.Point,
            new Vector2(73.8f, 76.1f)
        ),
        new("Weave_03", "right1", "Weave_03", "Boss Scene", [], DebugPlace.Point, new Vector2(8.6f, 19.6f)),
        new(
            "Memory_Ant_Queen", "door_wakeInMemory", "Memory_Ant_Queen", "Boss Scene/Battle Scene", [],
            DebugPlace.Point, new Vector2(147.9f, 20.9f)
        ),
        new(
            "Hang_04", "left1", "Hang_04_boss", "Battle Scene", ["hang04Battle"], DebugPlace.Point,
            new Vector2(33.7f, 5.2f)
        ),
        new(
            "Ant_04_mid", "right1", "Ant_04_mid",
            "Black Thread States Thread Only Variant/Black Thread World/Battle Scene Black Thread", [],
            DebugPlace.Point, new Vector2(196.3f, 18.0f)
        ),
        new("Under_10", "right1", "Under_10", "Battle Scene", [], DebugPlace.Point, new Vector2(45.5f, 6.5f)),
        new("Arborium_07", "top1", "Arborium_07", "Battle Scene", [], DebugPlace.Point, new Vector2(151.9f, 12.9f)),
        new("Bone_01", "left2", "Bone_01", "Battle Scene", [], DebugPlace.Point, new Vector2(106.0f, 51.5f)),
        new("Cog_05", "top1", "Cog_05", "Battle Scene", [], DebugPlace.Point, new Vector2(58.1f, 22.6f)),
        new(
            "Ant_04_mid", "right1", "Ant_04_mid", "Black Thread States Thread Only Variant/Normal World/Battle Scene",
            ["ant04_battleCompleted"], DebugPlace.Point, new Vector2(195.3f, 18.0f)
        ),
        new(
            "Dust_Chef", "bot1", "Dust_Chef", "Battle Parent/Battle Scene", ["defeatedRoachkeeperChef"],
            DebugPlace.Point, new Vector2(52.1f, 37.9f)
        ),
        new(
            "Slab_16b", "left1", "Slab_16b", "Broodmother Scene Control/Broodmother Scene/Battle Scene Broodmother",
            ["defeatedBroodMother"], DebugPlace.Point, new Vector2(65.7f, 10.2f)
        ),
        new("Ant_02", "left1", "Ant_02", "Battle Scene", [], DebugPlace.Beside, new Vector2(55.4f, 6.8f)),
        new("Dock_03c", "top1", "Dock_03c", "Battle Scene", [], DebugPlace.Point, new Vector2(48.6f, 42.2f)),
        new(
            "Cog_07", "left1", "Cog_07", "Battle Scene Test/Battle Scene", [], DebugPlace.Point,
            new Vector2(28.5f, 80.2f)
        ),
        new(
            "Bone_East_LavaChallenge", "left1", "Bone_East_LavaChallenge", "Battle Scene", ["completedLavaChallenge"],
            DebugPlace.Point, new Vector2(14.5f, 8.0f)
        ),
        new(
            "Shadow_28", "right1", "Shadow_28", "Rosary Thief Control/Flea Rescue Scene/Battle Scene", [],
            DebugPlace.Point, new Vector2(30.5f, 24.7f)
        ),
        new("Ant_08", "top1", "Ant_08", "Battle Scene", [], DebugPlace.Point, new Vector2(45.0f, 27.0f)),
        new("Room_Forge", "top1", "Room_Forge", "Battle Scene", [], DebugPlace.Point, new Vector2(74.2f, 15.2f)),
        new(
            "Shadow_18", "door1", "Shadow_18", "Battle Scene", ["DefeatedSwampShaman"], DebugPlace.Door,
            new Vector2(61.0f, 17.6f)
        ),
        new(
            "Ward_09", "left1", "Ward_09", "Sherma Rescue Scene/Activation Folder/Battle Scene", [], DebugPlace.Point,
            new Vector2(56.0f, 8.0f)
        ),
        new(
            "Room_CrowCourt_02", "top1", "Room_CrowCourt_02", "Battle Scene", ["defeatedCrowCourt"], DebugPlace.Point,
            new Vector2(35.2f, 23.2f)
        ),
        new(
            "Greymoor_04", "right2", "Greymoor_04",
            "Black Thread States Thread Only Variant/Black Thread World/Black Thread Battle Scene", [],
            DebugPlace.Door, new Vector2(20.5f, 9.6f)
        ),
        new(
            "Slab_16", "door1", "Slab_16", "Event Control/Battle Cloaked Scene", ["slab_cloak_battle_completed"],
            DebugPlace.Point, new Vector2(25.4f, 33.0f), new("Event Control", "Control", "Idle", "Battle Cloaked")
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 4", [],
            DebugPlace.Point, new Vector2(53.7f, 363.1f)
        ),
        new(
            "Arborium_11", "right1", "Arborium_11", "Merchant Quest Parent/Quest Active/Battle Scene", [],
            DebugPlace.Point, new Vector2(128.0f, 36.8f)
        ),
        new(
            "Song_07", "right1", "Song_07", "City Merchant Scene/Scene/Battle Scene", [], DebugPlace.Point,
            new Vector2(41.4f, 12.8f)
        ),
        new(
            "Coral_27", "left1", "Coral_27", "Battle Scene", ["defeatedCoralDrillerSolo"], DebugPlace.Point,
            new Vector2(16.3f, 33.8f)
        ),
        new(
            "Chapel_Wanderer", "left1", "Chapel_Wanderer", "Battle Scene", [], DebugPlace.Point,
            new Vector2(36.5f, 85.4f)
        ),
        new(
            "Ant_05b", "bot1", "Ant_05b", "Black Thread States Thread Only Variant/Normal World/Battle Scene", [],
            DebugPlace.Point, new Vector2(47.1f, 11.3f)
        ),
        new("Shellwood_01b", "right2", "Shellwood_01b", "Battle Scene", [], DebugPlace.Point, new Vector2(30.7f, 5.4f)),
        new(
            "Tut_03", "top1", "Tut_03", "Black Thread States/Normal World/Battle Scene", [], DebugPlace.Point,
            new Vector2(51.0f, 20.0f)
        ),
        new(
            "Room_CrowCourt", "left1", "Room_CrowCourt", "Battle Scene", [], DebugPlace.Point, new Vector2(23.8f, 52.0f)
        ),
        new("Bone_East_25", "door1", "Bone_East_25", "Battle Scene", [], DebugPlace.Point, new Vector2(137.6f, 9.8f)),
        new(
            "Bay_Raft", "bot_sub", "Bay_Raft", "Quest Folder/Battle Scene", ["+UnlockedBaySubmersible"],
            DebugPlace.Point, new Vector2(370.5f, 10.0f)
        ),
        new(
            "Bay_Island_Test", "bot_sub", "Bay_Island_Test", "airship states/present/Battle Scene",
            ["bayCrashedAirshipBattleCompleted", "+UnlockedBaySubmersible"], DebugPlace.Point,
            new Vector2(703.5f, 11.0f)
        ),
        new(
            "Bay_Cave_11", "left1", "Bay_Cave_11", "Battle Scene", ["defeatedKelpPirateCrew",
            "+encounteredKelpPirateCrew"], DebugPlace.Point, new Vector2(175.0f, 55.0f)
        ),
        new(
            "Bay_Fort_04", "left1", "Bay_Fort_04", "Battle Scene", ["Bay_Fort_04_completedBattle",
            "Bay_Fort_04_enemiesReturned"], DebugPlace.Point, new Vector2(31.0f, 8.0f)
        ),
        new(
            "Bay_Fort_08", "bot1", "Bay_Fort_08", "Battle Scene", ["bayFort08_battleCompleted"], DebugPlace.Start,
            new Vector2(52.0f, 5.5f)
        ),
        new(
            "Bay_Fort_12", "left1", "Bay_Fort_12", "Bay Smeebug Scene/Alive/Battle Scene", [], DebugPlace.Start,
            new Vector2(40.0f, 57.0f), new("Bay Smeebug Scene", "State Control", "Check", "Alive")
        ),
        new(
            "Bay_01", "door2", "Bay_01_boss", "Battle Scene", ["defeatedBayTownAssault"], DebugPlace.Point,
            new Vector2(120.0f, 13.0f), new("pirate states", "FSM", "Check", "Invasion")
        ),
        new(
            "Bay_Armada", "bot_sub", "Bay_Armada", "Battle Scene A", ["+UnlockedBaySubmersible"], DebugPlace.Point,
            new Vector2(143.0f, 19.5f)
        ),
        new(
            "Bay_Armada", "bot_sub", "Bay_Armada", "Battle Scene B", ["+UnlockedBaySubmersible"], DebugPlace.Point,
            new Vector2(458.5f, 23.0f)
        ),
        new("Bay_Ship_06", "right1", "Bay_Ship_06", "Battle Scene", [], DebugPlace.Point, new Vector2(284.0f, 80.0f)),
        new(
            "Bay_Ship_08", "bot1", "Bay_Ship_08", "Scene Control/Initial/Battle Scene", ["destroyedBayGalleonEngine"],
            DebugPlace.Point, new Vector2(104.5f, 72.0f)
        ),
    ];
}
