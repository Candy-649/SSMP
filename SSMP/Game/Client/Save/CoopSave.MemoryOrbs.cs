using System;
using System.Collections.Generic;
using GenericVariableExtension;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The stars of a memory (<see cref="MemoryOrb"/>), in a checked save of several players: a blow lays the stars of a
/// trail out one after another, to be touched in turn before their time is up, and others hang in the air once a fight
/// is won, each for itself. A star that any player touches is taken in every game that has the room, so that all of
/// them go for one trail together, and what a touch puts into the save, a trail touched to its end or a star that hangs
/// for itself, goes into that of every member, wherever they are: the way on opens by how many of them there are
/// (PlayerData.CloverMemoryOrbsCollectedTarget). A blow laid the trail out in every game before as well, but each game
/// had its own player touch it alone, and it was done for the one who touched the last of it and for nobody else (the
/// user, 12-31).
///
/// The characters of the other players touch none of them here (see FigureBodyRules): the next star of a trail lights
/// up as the one before it is taken, and a character that is shown past one in a step, or comes to the last a moment
/// after its time, would end the trail in this game alone.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The name of the object that lays a trail out, beside what holds the stars of it, and of the variable of its
    /// state machine that holds the name of the flag that the trail sets.
    /// </summary>
    private const string OrbCloudName = "Silkfly Cloud", OrbFlagVariableName = "PD Bool";

    /// <summary>
    /// The event by which a trail is done, from wherever that state machine is.
    /// </summary>
    private const string OrbTrailDoneEvent = "COMPLETED";

    /// <summary>
    /// The states of that state machine in which stars of the trail are still to come out.
    /// </summary>
    private static readonly HashSet<string> OrbLayingStateNames = new(StringComparer.Ordinal) {
        "Rise Up", "Start Travel", "Get Next Orb", "Fly To Next Orb", "Activate Orb", "Activate First Orb"
    };

    /// <summary>
    /// The stars that other players touched, with the words of it, until they are out and lit here too, in the order
    /// that they were touched in.
    /// </summary>
    private readonly List<(MemoryOrb Orb, CoopSaveUpdate Word)> _orbsTouched = [];

    /// <summary>
    /// Whether a star is taken here as another player touched it.
    /// </summary>
    private bool _takesOrbAsTold;

    /// <summary>
    /// Registers the hook on the local player touching a star.
    /// </summary>
    private void RegisterMemoryOrbHook() {
        _hooks.Add(
            typeof(MemoryOrb).GetMethod(nameof(MemoryOrb.Collect), InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<MemoryOrb>, MemoryOrb>((orig, self) => {
                var before = self.collected;
                orig(self);
                if (self.collected && !before && !_takesOrbAsTold) {
                    TellOrbTouched(self);
                }
            })
        );
    }

    /// <summary>
    /// Tells the members in the room of a star that the local player touched, or every member where it puts something
    /// into the save: a star that hangs for itself its number, and the last of a trail the flag of the trail.
    /// </summary>
    private void TellOrbTouched(MemoryOrb orb) {
        if (_checkedMembers.Count == 0) {
            return;
        }

        var word = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.MemoryOrb,
            Scene = orb.gameObject.scene.name,
            ObjectPath = ScenePath.Get(orb.transform)
        };
        if (orb.InstantOrb) {
            word.Names = [orb.orbGroup.PdBitmask];
            word.Amounts = [orb.orbIndex];
        } else if (orb.nextOrb == null && CloudOf(orb.transform) is { } cloud) {
            word.Names = [cloud.FsmVariables.FindFsmString(OrbFlagVariableName).Value];
        }

        if (word.Names.Count > 0) {
            SendToMembers(word);
        } else {
            SendToRoomMembers(word);
        }

        Logger.Info($"[Stars] This player touched '{word.ObjectPath}'{DescribeOrb(word)}: told {GetCheckedNames()}");
    }

    /// <summary>
    /// Another player touched a star in their game: it is taken here too, or what it put into the save goes into this
    /// one where this game does not have it.
    /// </summary>
    private void OnMemoryOrb(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player)) {
            return;
        }

        Logger.Info($"[Stars] {player.Username} touched '{update.ObjectPath}'{DescribeOrb(update)}");
        if (ScenePath.Find(update.ObjectPath, update.Scene) is { } found &&
            found.TryGetComponent<MemoryOrb>(out var orb)) {
            _orbsTouched.Add((orb, update));
            UpdateOrbsTouched();
        } else {
            KeepOrb(update);
        }
    }

    /// <summary>
    /// What a touch of a star puts into the save, for the log: nothing for one on the way of a trail.
    /// </summary>
    private static string DescribeOrb(CoopSaveUpdate word) {
        return word.Names.Count == 0 ? "" : $" ({word.Names[0]}{(word.Amounts is [var at] ? $", number {at}" : "")})";
    }

    /// <summary>
    /// Takes the stars that other players touched as they are out and lit here.
    /// </summary>
    private void UpdateOrbsTouched() {
        for (var i = 0; i < _orbsTouched.Count;) {
            var (orb, word) = _orbsTouched[i];
            if (TakeOrbAsTold(orb) is not { } taken) {
                i++;
                continue;
            }

            _orbsTouched.RemoveAt(i);
            if (!taken) {
                KeepOrb(word);
            }
        }
    }

    /// <summary>
    /// Takes a star that another player touched, by the game's own way: with its light, its sound and the next one of
    /// the trail lit up, but for the flash over the screen, which is for the one who touched it.
    /// </summary>
    /// <returns>Whether it is taken here, or null while it is still to come out or to light up.</returns>
    private bool? TakeOrbAsTold(MemoryOrb orb) {
        if (orb == null) {
            return false;
        }

        if (!orb.isActiveAndEnabled) {
            return IsOrbToCome(orb) ? null : false;
        }

        // Taken here already as well, or fading, as its time is up
        if (orb.collected || !orb.circleCollider.enabled) {
            return orb.collected;
        }

        var flash = orb.flashColour;
        orb.flashColour = Color.clear;
        _takesOrbAsTold = true;
        try {
            orb.Collect();
        } finally {
            _takesOrbAsTold = false;
            orb.flashColour = flash;
        }

        return orb.collected ? true : null;
    }

    /// <summary>
    /// Whether a star that is not out is one that its trail has yet to lay out here, as this game stood still for a
    /// moment.
    /// </summary>
    private static bool IsOrbToCome(MemoryOrb orb) {
        return CloudOf(orb.transform) is { } cloud && OrbLayingStateNames.Contains(cloud.ActiveStateName) &&
               cloud.TryGetComponent<SilkflyCloud>(out var trail) && orb.orbIndex >= trail.appearingOrbIndex - 1;
    }

    /// <summary>
    /// Puts into the save of the local player what the touch of a star put into that of another where no star is taken
    /// here for it: in another room, or as the trail is not out here, or no more. The trail is done here then too.
    /// </summary>
    private static void KeepOrb(CoopSaveUpdate word) {
        if (word.Names is not [var name]) {
            return;
        }

        var playerData = PlayerData.instance;
        if (word.Amounts is [var at]) {
            playerData.SetVariable(name, playerData.GetVariable<ulong>(name).SetBitAtIndex(at));
        } else {
            playerData.SetBool(name, true);
            if (ScenePath.Find(word.ObjectPath, word.Scene) is { } orb && CloudOf(orb.transform) is { } cloud) {
                cloud.SendEvent(OrbTrailDoneEvent);
            }
        }

        Logger.Info($"[Stars] '{word.ObjectPath}' is not here to be taken, and goes into the save{DescribeOrb(word)}");
    }

    /// <summary>
    /// The state machine of what lays out the trail that a star is of, or null for a star of none.
    /// </summary>
    private static PlayMakerFSM? CloudOf(Transform orb) {
        return orb.parent.parent.Find(OrbCloudName) is { } cloud ? cloud.GetComponent<PlayMakerFSM>() : null;
    }
}
