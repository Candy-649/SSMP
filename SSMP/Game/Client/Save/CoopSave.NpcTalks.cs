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
    /// A talk of the local player with a character: the character, its object, and where that is as the talk starts,
    /// which the end is told by too, as a character made for the talk alone goes as it ends.
    /// </summary>
    private sealed record LocalTalk(NPCControlBase Npc, GameObject Person, string Scene, string Path);

    /// <summary>
    /// The talks of the local player now, with characters that they talk to or walk up to for a talk.
    /// </summary>
    private readonly List<LocalTalk> _localTalks = [];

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
            if (_playerData.Count == 0 || _localTalks.Exists(talk => talk.Npc == self)) {
                return;
            }

            var talk = new LocalTalk(self, self.gameObject, self.gameObject.scene.name, ScenePath.Get(self.transform));
            _localTalks.Add(talk);
            BusyPeople.Start(talk.Person, self, BusyPeople.LocalPlayer);
            Logger.Info($"[Busy] The local player starts a talk with '{talk.Path}', who is busy");
            SendToRoomMembers(NpcTalkUpdate(talk, true));
        } catch (Exception e) {
            Logger.Error($"Could not note the start of a talk:\n{e}");
        }
    }

    /// <summary>
    /// Ends each talk of the local player with a character that is over, each frame, whether the save is a co-op save
    /// or not: the person is free again unless another player talks to them, and the others in the room are told. A
    /// talk whose character went is over too, and one whose walk up to the character something cut (see IsTalking).
    /// </summary>
    private void UpdateNpcTalks() {
        for (var i = _localTalks.Count - 1; i >= 0; i--) {
            var talk = _localTalks[i];
            if (talk.Npc != null && IsTalking(talk.Npc)) {
                BusyPeople.AddParts(talk.Person, talk.Npc);
                continue;
            }

            _localTalks.RemoveAt(i);
            var free = BusyPeople.End(talk.Person, BusyPeople.LocalPlayer);
            Logger.Info(
                $"[Busy] The local player's talk with '{talk.Path}' ended" +
                (talk.Npc == null ? " as the character went" : "") +
                (free ? "" : ", and another player still talks to them")
            );
            SendToRoomMembers(NpcTalkUpdate(talk, false));
        }
    }

    /// <summary>
    /// Takes the word of another player's game that a talk of its player with a character started or ended there.
    /// </summary>
    private void OnNpcTalk(ClientPlayerData player, CoopSaveUpdate update) {
        var started = update.Part != 0;
        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } found) {
            Logger.Info(
                $"[Busy] {player.Username} {(started ? "started" : "ended")} a talk with '{update.ObjectPath}', who is " +
                "not here"
            );
            return;
        }

        if (started) {
            BusyPeople.Start(found, found.GetComponent<NPCControlBase>(), player.Id);
            Logger.Info($"[Busy] {player.Username} started a talk with '{update.ObjectPath}', who is busy here too");
            return;
        }

        var free = BusyPeople.End(found, player.Id);
        Logger.Info(
            $"[Busy] {player.Username}'s talk with '{update.ObjectPath}' ended" +
            (free ? ", and they are free here" : ", and another player still talks to them")
        );
    }

    /// <summary>
    /// Tells a member who came into the room the talks that the local player has there.
    /// </summary>
    private void SendNpcTalksTo(ClientPlayerData player) {
        foreach (var talk in _localTalks) {
            if (talk.Npc != null) {
                SendToMember(player.Id, NpcTalkUpdate(talk, true));
            }
        }
    }

    /// <summary>
    /// Ends the talks of a player who left the room or the game.
    /// </summary>
    private void EndNpcTalksOf(ushort id, string username) {
        foreach (var person in BusyPeople.EndAllOf(id)) {
            if (person != null) {
                Logger.Info($"[Busy] '{ScenePath.Get(person.transform)}' is free, as {username}, who talked to them, left");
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
    private static CoopSaveUpdate NpcTalkUpdate(LocalTalk talk, bool started) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.NpcTalk,
            Scene = talk.Scene,
            ObjectPath = talk.Path,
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
