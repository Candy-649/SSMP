using System;
using System.Collections.Generic;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The talks of the players with the people of the room, which make a person busy in every game until they end (see
/// BusyPeople; USER 12-20 "你最好是可以让npc在对话中不会被打飞，类似于一个繁忙状态，这时候只能进对话不能做别的惊吓之类的动
/// 作"): the game of each player tells the others in the room as a talk of its player starts and as it ends, and a member
/// who comes in is told the talks there are. A person who is busy takes no blow and hears no noise; another player may
/// still talk to them. With three or four players, a person is busy while any of them talks to them.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The hooks of the talks with the people of the room.
    /// </summary>
    private readonly List<Hook> _npcTalkHooks = [];

    /// <summary>
    /// The characters that the local player talks to now, or walks up to for a talk.
    /// </summary>
    private readonly List<NPCControlBase> _localTalks = [];

    /// <summary>
    /// The parts that hear noises of the people who are busy whose letting a noise be was written down, each once in a
    /// room: a noise that goes on is heard many times a second.
    /// </summary>
    private readonly HashSet<NoiseResponder> _busyNoisesSaid = [];

    /// <summary>
    /// Registers the hooks of the talks with the people of the room.
    /// </summary>
    private void RegisterNpcTalkHooks() {
        if (CreateHook(
                typeof(NPCControlBase).GetMethod("SendStartingDialogue", InstanceFlags, null, Type.EmptyTypes, null),
                new Action<Action<NPCControlBase>, NPCControlBase>(OnNpcStartingDialogue)
            ) is { } start) {
            _npcTalkHooks.Add(start);
        }

        if (CreateHook(
                typeof(NoiseResponder).GetMethod(
                    "OnNoiseCreated", InstanceFlags, null,
                    [typeof(Vector2), typeof(NoiseMaker.NoiseEventCheck), typeof(NoiseMaker.Intensities), typeof(bool)],
                    null
                ),
                new Action<Action<NoiseResponder, Vector2, NoiseMaker.NoiseEventCheck, NoiseMaker.Intensities, bool>,
                    NoiseResponder, Vector2, NoiseMaker.NoiseEventCheck, NoiseMaker.Intensities, bool>(OnNoiseHeard)
            ) is { } noise) {
            _npcTalkHooks.Add(noise);
        }
    }

    /// <summary>
    /// Hook for the start of a talk of the local player with a character, as the game walks them up to it or starts it at
    /// once: the person is busy until it ends, and the others in the room are told.
    /// </summary>
    private void OnNpcStartingDialogue(Action<NPCControlBase> orig, NPCControlBase self) {
        orig(self);
        try {
            if (_playerData.Count == 0 || _localTalks.Contains(self)) {
                return;
            }

            _localTalks.Add(self);
            BusyPeople.Start(self, BusyPeople.LocalPlayer);
            Logger.Info($"[Busy] The local player starts a talk with '{ScenePath.Get(self.transform)}', who is busy");
            SendToRoomMembers(NpcTalkUpdate(self, true));
        } catch (Exception e) {
            Logger.Error($"Could not note the start of a talk:\n{e}");
        }
    }

    /// <summary>
    /// Ends each talk of the local player with a character that is over, each frame: the person is free again unless
    /// another player talks to them, and the others in the room are told.
    /// </summary>
    private void UpdateNpcTalks() {
        for (var i = _localTalks.Count - 1; i >= 0; i--) {
            var npc = _localTalks[i];
            if (npc != null && IsTalking(npc)) {
                continue;
            }

            _localTalks.RemoveAt(i);
            if (npc == null) {
                continue;
            }

            var free = BusyPeople.End(npc, BusyPeople.LocalPlayer);
            Logger.Info(
                $"[Busy] The local player's talk with '{ScenePath.Get(npc.transform)}' ended" +
                (free ? "" : ", and another player still talks to them")
            );
            SendToRoomMembers(NpcTalkUpdate(npc, false));
        }
    }

    /// <summary>
    /// Takes the word of another player's game that a talk of its player with a character started or ended there.
    /// </summary>
    private void OnNpcTalk(ClientPlayerData player, CoopSaveUpdate update) {
        var started = update.Part != 0;
        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } found ||
            !found.TryGetComponent<NPCControlBase>(out var npc)) {
            Logger.Info(
                $"[Busy] {player.Username} {(started ? "started" : "ended")} a talk with '{update.ObjectPath}', who is " +
                "not here"
            );
            return;
        }

        if (started) {
            BusyPeople.Start(npc, player.Id);
            Logger.Info($"[Busy] {player.Username} started a talk with '{update.ObjectPath}', who is busy here too");
            return;
        }

        var free = BusyPeople.End(npc, player.Id);
        Logger.Info(
            $"[Busy] {player.Username}'s talk with '{update.ObjectPath}' ended" +
            (free ? ", and they are free here" : ", and another player still talks to them")
        );
    }

    /// <summary>
    /// Tells a member who came into the room the talks that the local player has there.
    /// </summary>
    private void SendNpcTalksTo(ClientPlayerData player) {
        foreach (var npc in _localTalks) {
            if (npc != null) {
                SendToMember(player.Id, NpcTalkUpdate(npc, true));
            }
        }
    }

    /// <summary>
    /// Ends the talks of a player who left the room or the game.
    /// </summary>
    private void EndNpcTalksOf(ushort id, string username) {
        foreach (var npc in BusyPeople.EndAllOf(id)) {
            if (npc != null) {
                Logger.Info($"[Busy] '{ScenePath.Get(npc.transform)}' is free, as {username}, who talked to them, left");
            }
        }
    }

    /// <summary>
    /// Forgets the talks, as the room goes.
    /// </summary>
    private void ForgetNpcTalks() {
        _localTalks.Clear();
        _busyNoisesSaid.Clear();
        BusyPeople.Clear();
    }

    /// <summary>
    /// The word of a talk of the local player with a character, as it starts or ends.
    /// </summary>
    private static CoopSaveUpdate NpcTalkUpdate(NPCControlBase npc, bool started) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.NpcTalk,
            Scene = npc.gameObject.scene.name,
            ObjectPath = ScenePath.Get(npc.transform),
            Part = (ushort) (started ? 1 : 0)
        };
    }

    /// <summary>
    /// Hook for a part that hears noises: one of a person in a talk lets it be (see BusyPeople).
    /// </summary>
    private void OnNoiseHeard(
        Action<NoiseResponder, Vector2, NoiseMaker.NoiseEventCheck, NoiseMaker.Intensities, bool> orig,
        NoiseResponder self,
        Vector2 source,
        NoiseMaker.NoiseEventCheck isInReach,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        if (!BusyPeople.IsBusy(self)) {
            orig(self, source, isInReach, intensity, allowOffScreen);
            return;
        }

        if (_busyNoisesSaid.Add(self)) {
            Logger.Info($"[Busy] '{ScenePath.Get(self.transform)}' lets a noise be: they are in a talk with a player");
        }
    }
}
