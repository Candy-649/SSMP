using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The people of the room who are in a talk with a player, who are busy until it ends (USER 12-20 "你最好是可以让npc在对话
/// 中不会被打飞，类似于一个繁忙状态，这时候只能进对话不能做别的惊吓之类的动作"): no blow of anyone moves them, a player's or a
/// thing's, in any game, and nothing startles them, a noise or the body of another player. Another player may still start
/// a talk with them. In a game of one player nobody can strike a person they talk to; with others in the room, the
/// partner's blow, played in the talker's game, knocked the wounded flea of the caravan out of its talk, whose end, which
/// gives the talker their controls back, then never came (the user's log of 12-20, 20:32:40.651: "Talk -> In Air").
///
/// A person is the object of the character that the talk is with (an NPCControlBase) with everything under it, like the
/// part that takes their blows, and the object of each state machine that runs the talk; and a part elsewhere that takes
/// blows or hears noises for one of those state machines. A talk goes by the object of the character, which stays when a
/// character made for the talk alone goes as it ends, and which other games find where they have no such character. The game of each player tells the others in the room as a talk
/// of its player starts and ends (see CoopSave.NpcTalks), and a member who comes in is told the talks there are.
/// </summary>
internal static class BusyPeople {
    /// <summary>
    /// The number that stands for this game's own player among the players in a talk.
    /// </summary>
    internal const ushort LocalPlayer = ushort.MaxValue;

    /// <summary>
    /// A talk of one or more players with a person, with the parts of the person besides the character's object and
    /// what is under it.
    /// </summary>
    private sealed class Talk {
        public readonly HashSet<ushort> Players = [];
        public readonly HashSet<GameObject> Parts = [];
    }

    /// <summary>
    /// The talks there are now, by the object of the character that each is with.
    /// </summary>
    private static readonly Dictionary<GameObject, Talk> Talks = new();

    /// <summary>
    /// The state machine that a part that takes blows tells of them, which is private.
    /// </summary>
    private static readonly FieldInfo? HitTargetField =
        typeof(HitResponse).GetField("fsmTarget", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The state machine that a part that hears noises tells of them, which is private.
    /// </summary>
    private static readonly FieldInfo? NoiseTargetField =
        typeof(NoiseResponder).GetField("eventTarget", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The state machines through which a character of a state machine talks, which are private.
    /// </summary>
    private static readonly FieldInfo? DialogueFsmField =
        typeof(PlayMakerNPC).GetField("dialogueFsm", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <inheritdoc cref="DialogueFsmField"/>
    private static readonly FieldInfo? SecondaryFsmsField =
        typeof(PlayMakerNPC).GetField("secondaryFsms", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Whether anyone is in a talk now.
    /// </summary>
    internal static bool Any => Talks.Count > 0;

    /// <summary>
    /// Notes that a player started a talk with a character, returning whether it was free before.
    /// </summary>
    /// <param name="person">The object of the character.</param>
    /// <param name="npc">The character, if this game has it there.</param>
    /// <param name="player">The number of the player, or <see cref="LocalPlayer"/>.</param>
    internal static bool Start(GameObject person, NPCControlBase? npc, ushort player) {
        if (!Talks.TryGetValue(person, out var talk)) {
            talk = new Talk();
            Talks[person] = talk;
        }

        if (npc != null) {
            AddPartsOf(npc, talk.Parts);
        }

        var wasFree = talk.Players.Count == 0;
        talk.Players.Add(player);
        return wasFree;
    }

    /// <summary>
    /// Adds the parts that a talk came to have as it went on: a state machine elsewhere that runs a talk begun at a
    /// character is named only as it begins.
    /// </summary>
    internal static void AddParts(GameObject person, NPCControlBase npc) {
        if (Talks.TryGetValue(person, out var talk)) {
            AddPartsOf(npc, talk.Parts);
        }
    }

    /// <summary>
    /// Notes that a player's talk with a character ended, returning whether it is free now.
    /// </summary>
    /// <param name="person">The object of the character, which may be gone.</param>
    /// <param name="player">The number of the player, or <see cref="LocalPlayer"/>.</param>
    internal static bool End(GameObject person, ushort player) {
        if (!Talks.TryGetValue(person, out var talk)) {
            return false;
        }

        talk.Players.Remove(player);
        if (talk.Players.Count > 0) {
            return false;
        }

        Talks.Remove(person);
        return true;
    }

    /// <summary>
    /// Ends every talk of a player, as they leave the room or the game, returning the objects of the characters that are
    /// free now.
    /// </summary>
    internal static List<GameObject> EndAllOf(ushort player) {
        var freed = new List<GameObject>();
        foreach (var pair in Talks) {
            if (pair.Value.Players.Remove(player) && pair.Value.Players.Count == 0) {
                freed.Add(pair.Key);
            }
        }

        foreach (var person in freed) {
            Talks.Remove(person);
        }

        return freed;
    }

    /// <summary>
    /// Forgets every talk, as the room goes.
    /// </summary>
    internal static void Clear() {
        Talks.Clear();
    }

    /// <summary>
    /// Whether a part of the room is of a person in a talk (see the summary above): one that takes blows or hears
    /// noises for a state machine of theirs is too.
    /// </summary>
    internal static bool IsBusy(Component part) {
        if (Talks.Count == 0 || part == null) {
            return false;
        }

        if (IsBusy(part.gameObject)) {
            return true;
        }

        var told = part switch {
            HitResponse => HitTargetField?.GetValue(part) as PlayMakerFSM,
            NoiseResponder => NoiseTargetField?.GetValue(part) as PlayMakerFSM,
            _ => null
        };
        return told != null && IsBusy(told.gameObject);
    }

    /// <summary>
    /// Whether an object is of a person in a talk: the object of the character or something under it, or the object of
    /// a state machine that runs the talk.
    /// </summary>
    internal static bool IsBusy(GameObject thing) {
        if (Talks.Count == 0 || thing == null) {
            return false;
        }

        foreach (var pair in Talks) {
            if (pair.Key != null && (thing.transform.IsChildOf(pair.Key.transform) || pair.Value.Parts.Contains(thing))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adds the objects of the state machines that run the talks of a character to the parts of the person: the one
    /// that it talks through, the one that it tells of a talk, and the others that it tells.
    /// </summary>
    private static void AddPartsOf(NPCControlBase npc, HashSet<GameObject> parts) {
        if (npc is not PlayMakerNPC machineNpc) {
            return;
        }

        if (DialogueFsmField?.GetValue(machineNpc) is PlayMakerFSM dialogue && dialogue != null) {
            parts.Add(dialogue.gameObject);
        }

        if (machineNpc.CustomEventTarget != null) {
            parts.Add(machineNpc.CustomEventTarget.gameObject);
        }

        if (SecondaryFsmsField?.GetValue(machineNpc) is PlayMakerFSM[] others) {
            foreach (var other in others) {
                if (other != null) {
                    parts.Add(other.gameObject);
                }
            }
        }
    }
}
