using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// TEMPORARY debug: the fights that /1 and /2 take the players to (see BossRoomCoop.DebugCommands), found in the
/// game's rooms by local/scripts/fight_places1129.py of the tools: every encounter (BattleScene), every boss room (the
/// outermost object named as a boss scene, with what its objects test or mark of the save) and every creature of a
/// room that marks as it dies that it was beaten, with the switches of the save that they mark as met or won, the door
/// nearest to them, and where an encounter starts or the camera of a boss room holds. After those, by room, the bosses
/// that show their title as they start in a room of no other fight of the lists, and the boss of Abyss_Cocoon, whose
/// title is of its own (USER 11-29 "哟，这也能漏，不会还有第二个这样的房间吧，加吧"), so that the numbers that the lists had
/// keep their fights.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// A fight to go to: the scene to load and the door of it to come in through, the room that holds the fight (the
    /// scene itself or one that it loads into itself), the path of its object there (the encounter, the outermost
    /// object of the boss's room, or the creature), the switches of the save that it marks as met or won, whether the
    /// player is put where it starts, and the point over the ground there.
    /// </summary>
    private sealed record DebugFight(
        string Scene,
        string Gate,
        string Room,
        string Path,
        string[] Records,
        bool Place,
        Vector2 StandOver
    );

    private static readonly DebugFight[] DebugBosses = [
        new(
            "Bone_01", "top2 extra", "Bone_01", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone01"], false,
            new Vector2(73.2f, 71.2f)
        ),
        new("Slab_10b", "left1", "Slab_10b", "Boss Scene", ["encounteredFirstWeaver"], true, new Vector2(52.0f, 27.1f)),
        new(
            "Bonegrave", "door1", "Bonegrave", "Pilgrim Groups/Rosary Pilgrim Scene/Rosary Pilgrim",
            ["bonegraveRosaryPilgrimDefeated"], false, new Vector2(219.4f, 7.9f)
        ),
        new(
            "Ward_02", "bot1", "Ward_02_boss", "Boss Scene", ["wardBossDefeated", "wardBossEncountered"], true,
            new Vector2(50.2f, 8.7f)
        ),
        new(
            "Bone_15", "bot1", "Bone_15", "Boss Scene", ["nuuEncountered_skullKing", "skullKingDefeated",
            "skullKingDefeatedBlackThreaded"], true, new Vector2(99.6f, 15.6f)
        ),
        new(
            "Song_Tower_01", "right1", "Song_Tower_01", "Boss Scene", ["defeatedLaceTower", "encounteredLaceTower"],
            true, new Vector2(54.0f, 104.8f)
        ),
        new(
            "Clover_19", "left1", "Clover_19", "Boss Scene", ["defeatedWhiteCloverstag", "encounteredWhiteCloverstag"],
            true, new Vector2(37.0f, 16.1f)
        ),
        new("Crawl_04", "left1", "Crawl_04", "Roof Crab", ["roofCrabDefeated"], false, new Vector2(90.7f, 14.9f)),
        new(
            "Bone_East_18b", "top1", "Bone_East_18b", "Boss Scene", ["defeatedAntTrapper", "encounteredAntTrapper"],
            true, new Vector2(155.7f, 4.9f)
        ),
        new(
            "Shellwood_22", "right1", "Shellwood_22", "Boss Scene", ["defeatedSeth", "encounteredSeth"], true,
            new Vector2(136.4f, 6.5f)
        ),
        new(
            "Coral_11", "left1", "Coral_11", "Black Thread States Thread Only Variant/Normal World/Boss Scene",
            ["defeatedCoralDrillerSolo", "defeatedCoralDrillers", "encounteredCoralDrillerSolo",
            "encounteredCoralDrillers", "nuuEncountered_coralDrillers"], true, new Vector2(57.8f, 25.5f)
        ),
        new(
            "Shellgrave", "bot1", "Shellgrave", "Event Control/Rosary Pilgrim Scene/Rosary Pilgrim",
            ["defeatedShellwoodRosaryPilgrim"], false, new Vector2(59.7f, 10.5f)
        ),
        new(
            "Greymoor_08", "left2", "Greymoor_08_boss", "Vampire Gnat Scene/Vampire Gnat", ["defeatedVampireGnatBoss"],
            false, new Vector2(33.3f, 31.5f)
        ),
        new(
            "Coral_Judge_Arena", "right1", "Coral_Judge_Arena", "Boss Scene", ["defeatedLastJudge",
            "encounteredLastJudge"], true, new Vector2(61.7f, 44.3f)
        ),
        new(
            "Bone_04", "bot2", "Bone_04", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone06"], false,
            new Vector2(171.8f, 18.5f)
        ),
        new(
            "Library_13", "right2", "Library_13", "Grand Stage Scene/Boss Scene TormentedTrobbio",
            ["defeatedTormentedTrobbio", "defeatedTrobbio", "encounteredTormentedTrobbio", "encounteredTrobbio"], true,
            new Vector2(74.0f, 17.2f)
        ),
        new(
            "Belltown_08", "right1", "Belltown_08", "Boss Scene", ["defeatedWispPyreEffigy"], true,
            new Vector2(75.4f, 28.1f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08_boss_beastfly", "Boss Scene Beastfly",
            ["defeatedBoneFlyerGiantGolemScene", "encounteredSongGolem"], true, new Vector2(83.2f, 17.8f)
        ),
        new(
            "Shellwood_11b_Memory", "door_wakeInMemory", "Shellwood_11b_Memory", "Boss Scene", ["defeatedFlowerQueen",
            "encounteredFlowerQueen"], true, new Vector2(18.3f, 102.2f)
        ),
        new(
            "Coral_29", "left1", "Coral_29", "Boss Scene", ["defeatedZapCoreEnemy", "nuuEncountered_zapNest"], true,
            new Vector2(171.5f, 26.4f)
        ),
        new(
            "Belltown_Shrine", "right1", "Belltown_Shrine",
            "Black Thread States Thread Only Variant/Normal World/Boss Scene", ["encounteredSpinner",
            "spinnerDefeated"], true, new Vector2(53.7f, 13.2f)
        ),
        new(
            "Clover_10", "left1", "Clover_10", "Boss Scene", ["encounteredCloverDancers"], true,
            new Vector2(85.8f, 46.0f)
        ),
        new("Organ_01", "left1", "Organ_01", "Boss Scene", ["defeatedPhantom"], true, new Vector2(84.7f, 113.7f)),
        new(
            "Ant_19", "left1", "Ant_19", "Boss Control/Boss Scene", ["defeatedBoneFlyerGiant"], true,
            new Vector2(54.1f, 40.1f)
        ),
        new(
            "Library_13", "right2", "Library_13", "Grand Stage Scene/Boss Scene Trobbio", ["defeatedTormentedTrobbio",
            "defeatedTrobbio", "encounteredTormentedTrobbio", "encounteredTrobbio"], true, new Vector2(74.0f, 17.2f)
        ),
        new(
            "Bone_East_12", "bot1", "Bone_East_12", "Boss Scene", ["defeatedLace1", "encounteredLace1",
            "encounteredLace1Grotto"], true, new Vector2(94.0f, 15.8f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08_boss_golem_rest", "Boss Scene", ["encounteredSongGolem"], false,
            new Vector2(82.3f, 13.2f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Boss Scene", ["defeatedCoralKing",
            "encounteredCoralKing"], true, new Vector2(54.0f, 583.2f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08", "Boss Scene", ["defeatedSongGolem", "encounteredSongGolem"], true,
            new Vector2(73.5f, 12.0f)
        ),
        new(
            "Hang_17b", "left1", "Hang_17b", "Boss Scene - To Additive Load", ["defeatedSongChevalierBoss",
            "encounteredSongChevalierBoss", "songChevalierEncounterCooldown"], true, new Vector2(40.4f, 11.0f)
        ),
        new(
            "Bone_07", "right1", "Bone_07", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone07"], false,
            new Vector2(76.5f, 29.6f)
        ),
        new(
            "Bone_East_25", "door1", "Bone_East_25", "Battle Scene/Wave 1/Bone Hunter Throw",
            ["defeatedGuardBoneEast25"], false, new Vector2(137.6f, 9.8f)
        ),
        new(
            "Bone_05", "bot1", "Bone_05_boss", "Boss Scene", ["defeatedBellBeast", "encounteredBellBeast"], true,
            new Vector2(85.4f, 6.8f)
        ),
        new(
            "Cog_07", "left1", "Cog_07", "Black Thread States/Normal World/Repairable Scene/Song Automaton Ball (1)",
            ["cog7_automaton_defeated"], false, new Vector2(27.6f, 55.7f)
        ),
        new(
            "Greymoor_05", "left1", "Greymoor_05_boss", "Vampire Gnat Boss Scene/Vampire Gnat",
            ["defeatedVampireGnatBoss"], false, new Vector2(50.7f, 41.6f)
        ),
        new(
            "Shellwood_18", "left1", "Shellwood_18", "Boss Scene Parent", ["defeatedSplinterQueen",
            "encounteredSplinterQueen", "nuuEncountered_splinterQueen"], true, new Vector2(43.8f, 12.6f)
        ),
        new(
            "Bone_06", "bot1", "Bone_06", "Rock Roller Scene/Rock Roller", ["rockRollerDefeated_bone06"], false,
            new Vector2(75.8f, 40.8f)
        ),
        new(
            "Bone_East_08", "right1", "Bone_East_08_boss_golem", "Boss Scene", ["defeatedSongGolem",
            "encounteredSongGolem"], true, new Vector2(81.3f, 12.3f)
        ),
        new(
            "Dock_09", "left1", "Dock_09", "Boss Scene", ["defeatedDockForemen", "encounteredDockForemen"], true,
            new Vector2(32.2f, 16.4f)
        ),
        new(
            "Cog_Dancers", "bot1", "Cog_Dancers", "Boss Scene", ["defeatedCogworkDancers", "encounteredCogworkDancers"],
            true, new Vector2(39.9f, 10.8f)
        ),
        new(
            "Bellway_Centipede_Arena", "top1", "Bellway_Centipede_Arena", "Boss Scene", [], true,
            new Vector2(95.9f, 14.2f)
        ),
        new(
            "Coral_33", "right1", "Coral_33",
            "Black Thread States/Black Thread World/Garmond Scenes/Garmond Black Threaded Scene/Garmond Black Threaded Fighter",
            ["garmondBlackThreadDefeated"], false, new Vector2(23.7f, 62.0f)
        ),
        new(
            "Bonetown", "right2", "Bonetown_boss", "Boss Scene", ["EncounteredBonetownBoss", "defeatedMossMother"],
            true, new Vector2(313.0f, 9.8f)
        ),
        new("Cradle_03", "left2", "Cradle_03", "Boss Scene", ["encounteredSilk"], true, new Vector2(40.3f, 139.7f)),
        new("Ward_02", "top1", "Ward_02", "Boss Scene Parent", ["wardBossDefeated"], true, new Vector2(50.8f, 65.9f)),
        new(
            "Abyss_Cocoon", "door_entry", "Abyss_Cocoon", "Boss Control", ["EncounteredLostLace"], false,
            new Vector2(31.7f, 11.6f)
        ),
        new(
            "Coral_39", "right1", "Coral_39", "Coral Warrior Grey", ["defeatedGreyWarrior"], false,
            new Vector2(126.1f, 7.6f)
        ),
        new(
            "Crawl_10", "right1", "Crawl_10", "Area_States/Infected/Blue Assistant", ["BlueAssistantEnemyEncountered"],
            false, new Vector2(16.8f, 8.0f)
        ),
        new(
            "Hang_07", "bot1", "Hang_07", "Song Reed Scene/Chevalier/Song Knight", ["defeatedSongChevalierBoss",
            "encounteredSongChevalierBoss", "songChevalierEncounterCooldown"], false, new Vector2(82.0f, 7.2f)
        ),
        new(
            "Song_02", "left2", "Song_02",
            "Black Thread States/Black Thread World/Song Knight Control/Song Knight Present/Song Knight BattleEncounter",
            ["encounteredSongChevalierBoss", "garmondEncounterCooldown", "songChevalierEncounterCooldown"], false,
            new Vector2(52.2f, 16.3f)
        ),
        new(
            "Song_25", "right1", "Song_25", "Song Knight Control/Song Knight Present/Song Knight BattleEncounter",
            ["encounteredSongChevalierBoss", "songChevalierEncounterCooldown"], false, new Vector2(176.7f, 7.4f)
        ),
        new(
            "Song_27", "right1", "Song_27", "Song Knight Control/Song Knight Present/Song Knight BattleEncounter",
            ["encounteredSongChevalierBoss", "songChevalierEncounterCooldown"], false, new Vector2(161.2f, 5.2f)
        ),
    ];

    private static readonly DebugFight[] DebugEncounters = [
        new("Slab_23", "right1", "Slab_23", "Battle Scene", ["visitedUpperSlab"], true, new Vector2(98.2f, 14.9f)),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 2", [],
            true, new Vector2(53.7f, 288.1f)
        ),
        new("Greymoor_20c", "left1", "Greymoor_20c", "Battle Scene", [], true, new Vector2(37.4f, 36.9f)),
        new(
            "Under_07", "right2", "Under_07", "Battle Scene", ["under07_battleCompleted"], true,
            new Vector2(42.2f, 6.2f)
        ),
        new(
            "Hang_04", "left1", "Hang_04", "Black Thread States/Black Thread World/Battle Scene Act3", [], true,
            new Vector2(20.8f, 8.7f)
        ),
        new("Dock_08", "left2", "Dock_08", "Battle Scene", [], true, new Vector2(29.2f, 28.5f)),
        new(
            "Ant_21", "right1", "Ant_21", "Battle Scene Control/Battle Scene Init", ["ant21_InitBattleCompleted"], true,
            new Vector2(73.8f, 76.1f)
        ),
        new(
            "Dust_11", "bot1", "Dust_11", "Steel Soul States/Regular/NPC Control/Act 3 Thread Cores/Battle Scene Act3",
            ["silkFarmAbyssCoresCleared"], true, new Vector2(102.6f, 10.4f)
        ),
        new(
            "Greymoor_04", "right2", "Greymoor_04", "Black Thread States Thread Only Variant/Normal World/Battle Scene",
            ["greymoor_04_battleCompleted"], true, new Vector2(20.3f, 13.3f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 3", [],
            true, new Vector2(53.7f, 340.1f)
        ),
        new(
            "Bone_18", "left1", "Bone_18", "Quest Scene/Final Encounter/Battle Scene", [], true,
            new Vector2(38.4f, 24.6f)
        ),
        new(
            "Clover_04b", "left2", "Clover_04b", "Battle Scene", ["aspid06_battleComplete"], true,
            new Vector2(23.6f, 24.5f)
        ),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 1", [],
            true, new Vector2(56.4f, 262.5f)
        ),
        new(
            "Dust_11", "bot1", "Dust_11", "Steel Soul States/Regular/NPC Control/Battle Scene 1",
            ["silkFarmBattle1_complete"], true, new Vector2(104.0f, 10.4f)
        ),
        new(
            "Bone_Steel_Servant", "right1", "Bone_Steel_Servant", "Steel Servant Scene/Battle Scene", [], true,
            new Vector2(28.3f, 10.5f)
        ),
        new(
            "Library_02", "right2", "Library_02", "GameObject/Battle Scene Control/Battle Scene",
            ["completedLibraryEntryBattle"], true, new Vector2(76.3f, 40.0f)
        ),
        new(
            "Library_02", "right2", "Library_02", "GameObject/Battle Scene Control/Battle Scene Acolyte",
            ["completedLibraryAcolyteBattle"], true, new Vector2(77.2f, 39.5f)
        ),
        new(
            "Dust_03", "top1", "Dust_03", "Battle Control/Battle Scene", ["dust03_battleCompleted"], true,
            new Vector2(98.6f, 52.5f)
        ),
        new(
            "Shellgrave", "bot1", "Shellgrave", "Event Control/Plinney Rescue Scene/Battle Scene", ["savedPlinney"],
            true, new Vector2(60.8f, 13.8f)
        ),
        new(
            "Song_04", "bot1", "Song_04", "Black Thread States/Normal World/Scene States/Battle Scene",
            ["song_04_battleCompleted"], true, new Vector2(53.8f, 10.9f)
        ),
        new(
            "Slab_16", "door1", "Slab_16", "Event Control/Battle Cloakless Scene", ["slab_cloak_battle_completed"],
            true, new Vector2(25.4f, 24.4f)
        ),
        new(
            "Ant_21", "right1", "Ant_21", "Battle Scene Control/Battle Scene Extra", [], true, new Vector2(73.8f, 76.1f)
        ),
        new("Weave_03", "right1", "Weave_03", "Boss Scene", [], true, new Vector2(8.6f, 19.6f)),
        new(
            "Memory_Ant_Queen", "door_wakeInMemory", "Memory_Ant_Queen", "Boss Scene/Battle Scene", [], true,
            new Vector2(147.9f, 20.9f)
        ),
        new(
            "Bone_18", "left1", "Bone_18", "Black Thread States/Black Thread World/Battle Scene", [], true,
            new Vector2(38.4f, 24.6f)
        ),
        new(
            "Ant_04_mid", "right1", "Ant_04_mid",
            "Black Thread States Thread Only Variant/Black Thread World/Battle Scene Black Thread", [], true,
            new Vector2(196.3f, 18.0f)
        ),
        new("Under_10", "right1", "Under_10", "Battle Scene", [], true, new Vector2(45.5f, 6.5f)),
        new("Arborium_07", "top1", "Arborium_07", "Battle Scene", [], true, new Vector2(151.9f, 12.9f)),
        new("Bone_01", "right2", "Bone_01", "Battle Scene", [], true, new Vector2(99.3f, 29.2f)),
        new("Cog_05", "top1", "Cog_05", "Battle Scene", [], true, new Vector2(58.1f, 22.6f)),
        new(
            "Ant_04_mid", "right1", "Ant_04_mid", "Black Thread States Thread Only Variant/Normal World/Battle Scene",
            ["ant04_battleCompleted"], true, new Vector2(195.3f, 18.0f)
        ),
        new(
            "Dust_Chef", "bot1", "Dust_Chef", "Battle Parent/Battle Scene", ["defeatedRoachkeeperChef"], true,
            new Vector2(52.1f, 37.9f)
        ),
        new(
            "Slab_16b", "left1", "Slab_16b", "Broodmother Scene Control/Broodmother Scene/Battle Scene Broodmother",
            ["defeatedBroodMother"], true, new Vector2(65.7f, 10.2f)
        ),
        new("Ant_02", "left1", "Ant_02", "Battle Scene", [], true, new Vector2(20.9f, 12.7f)),
        new("Dock_03c", "top1", "Dock_03c", "Battle Scene", [], true, new Vector2(48.6f, 42.2f)),
        new("Cog_07", "left1", "Cog_07", "Battle Scene Test/Battle Scene", [], true, new Vector2(28.5f, 80.2f)),
        new(
            "Bone_East_LavaChallenge", "left1", "Bone_East_LavaChallenge", "Battle Scene", [], true,
            new Vector2(14.5f, 8.0f)
        ),
        new(
            "Shadow_28", "right1", "Shadow_28", "Rosary Thief Control/Flea Rescue Scene/Battle Scene", [], true,
            new Vector2(30.5f, 24.7f)
        ),
        new("Ant_08", "top1", "Ant_08", "Battle Scene", [], true, new Vector2(64.8f, 46.5f)),
        new("Room_Forge", "top1", "Room_Forge", "Battle Scene", [], true, new Vector2(74.2f, 15.2f)),
        new(
            "Shadow_18", "door1", "Shadow_18", "Battle Scene", ["DefeatedSwampShaman"], true, new Vector2(61.0f, 17.6f)
        ),
        new(
            "Ward_09", "left1", "Ward_09", "Sherma Rescue Scene/Activation Folder/Battle Scene", [], true,
            new Vector2(40.0f, 7.8f)
        ),
        new(
            "Room_CrowCourt_02", "top1", "Room_CrowCourt_02", "Battle Scene", ["defeatedCrowCourt"], true,
            new Vector2(35.2f, 23.2f)
        ),
        new(
            "Greymoor_04", "right2", "Greymoor_04",
            "Black Thread States Thread Only Variant/Black Thread World/Black Thread Battle Scene", [], true,
            new Vector2(20.5f, 9.6f)
        ),
        new("Under_07c", "left2", "Under_07c", "Battle Scene", [], true, new Vector2(42.2f, 6.2f)),
        new(
            "Memory_Coral_Tower", "door_wakeInMemory", "Memory_Coral_Tower", "Battle Scenes/Battle Scene Chamber 4", [],
            true, new Vector2(53.7f, 363.1f)
        ),
        new(
            "Arborium_11", "right1", "Arborium_11", "Merchant Quest Parent/Quest Active/Battle Scene", [], true,
            new Vector2(128.0f, 36.8f)
        ),
        new(
            "Song_07", "right1", "Song_07", "City Merchant Scene/Scene/Battle Scene", [], true,
            new Vector2(41.4f, 12.8f)
        ),
        new(
            "Coral_27", "left1", "Coral_27", "Battle Scene", ["defeatedCoralDrillerSolo"], true,
            new Vector2(16.3f, 33.8f)
        ),
        new("Chapel_Wanderer", "left1", "Chapel_Wanderer", "Battle Scene", [], true, new Vector2(36.5f, 85.4f)),
        new(
            "Ant_05b", "bot1", "Ant_05b", "Black Thread States Thread Only Variant/Normal World/Battle Scene", [], true,
            new Vector2(47.1f, 11.3f)
        ),
        new("Shellwood_01b", "right2", "Shellwood_01b", "Battle Scene", [], true, new Vector2(30.7f, 5.4f)),
        new(
            "Tut_03", "top1", "Tut_03", "Black Thread States/Normal World/Battle Scene", [], true,
            new Vector2(41.7f, 26.6f)
        ),
        new("Room_CrowCourt", "left1", "Room_CrowCourt", "Battle Scene", [], true, new Vector2(23.8f, 52.0f)),
        new("Bone_East_25", "door1", "Bone_East_25", "Battle Scene", [], true, new Vector2(137.6f, 9.8f)),
        new(
            "Cog_10_Destroyed", "bot1", "Cog_10_Destroyed", "Battle Scene", ["completedCog10_abyssBattle"], true,
            new Vector2(12.3f, 77.4f)
        ),
        new("Hang_04", "left1", "Hang_04_boss", "Battle Scene", ["hang04Battle"], true, new Vector2(33.7f, 5.2f)),
        new(
            "Slab_16", "door1", "Slab_16", "Event Control/Battle Cloaked Scene", ["slab_cloak_battle_completed"], true,
            new Vector2(25.4f, 24.4f)
        ),
        new("Under_18", "top2", "Under_18", "Battle Scene", [], true, new Vector2(118.0f, 42.5f)),
    ];
}
