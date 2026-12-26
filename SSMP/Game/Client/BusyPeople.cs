using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Save;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The people of the room who are in a talk with a player, who are busy until it ends (the user, 12-20): no blow of
/// anyone moves them, a player's or a thing's, in any game, and nothing startles them, a noise or the body of another
/// player. Another player may still start a talk with them. In a game of one player nobody can strike a person they
/// talk to; with others in the room, the partner's blow, played in the talker's game, knocked the wounded flea of the
/// caravan out of its talk, whose end, which gives the talker their controls back, then never came (the user's log of
/// 12-20, 20:32:40.651: "Talk -> In Air").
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
    /// The players in a talk now, by the object of the character that each talk is with.
    /// </summary>
    private static readonly MemberHolds<GameObject> Talkers = new();

    /// <summary>
    /// The parts of each person in a talk besides the character's object and what is under it.
    /// </summary>
    private static readonly Dictionary<GameObject, HashSet<GameObject>> Parts = new();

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
    /// Whether another player is in a talk with a character that this game's own player is in a talk with too, each in
    /// their own game. What waits for one of them there needs no word in the chat (the user, 12-26): both see it.
    /// </summary>
    /// <param name="player">The number of the other player.</param>
    internal static bool ShareATalk(ushort player) {
        return Talkers.Things.Any(
            person => Talkers.IsHeldBy(person, player) && Talkers.IsHeldBy(person, LocalPlayer)
        );
    }

    /// <summary>
    /// Whether anyone is in a talk now.
    /// </summary>
    internal static bool Any => Parts.Count > 0;

    /// <summary>
    /// The other players who are in a talk now.
    /// </summary>
    internal static IEnumerable<ushort> Members => Talkers.Members.Where(player => player != LocalPlayer);

    /// <summary>
    /// Notes that a player started a talk with a character.
    /// </summary>
    /// <param name="person">The object of the character.</param>
    /// <param name="npc">The character, if this game has it there.</param>
    /// <param name="player">The number of the player, or <see cref="LocalPlayer"/>.</param>
    internal static void Start(GameObject person, NPCControlBase? npc, ushort player) {
        Talkers.Hold(person, player);
        Parts.TryAdd(person, []);
        if (npc != null) {
            AddPartsOf(npc, Parts[person]);
        }
    }

    /// <summary>
    /// Adds the parts that a talk came to have as it went on: a state machine elsewhere that runs a talk begun at a
    /// character is named only as it begins.
    /// </summary>
    internal static void AddParts(GameObject person, NPCControlBase npc) {
        if (Parts.TryGetValue(person, out var parts)) {
            AddPartsOf(npc, parts);
        }
    }

    /// <summary>
    /// Notes that a player's talk with a character ended, returning whether it is free now.
    /// </summary>
    /// <param name="person">The object of the character, which may be gone.</param>
    /// <param name="player">The number of the player, or <see cref="LocalPlayer"/>.</param>
    internal static bool End(GameObject person, ushort player) {
        Talkers.Release(person, player);
        if (Talkers.IsHeld(person)) {
            return false;
        }

        Parts.Remove(person);
        return true;
    }

    /// <summary>
    /// Ends every talk of a player, as they leave the room or the game, returning the objects of the characters that are
    /// free now.
    /// </summary>
    internal static List<GameObject> EndAllOf(ushort player) {
        var freed = Talkers.Forget(player);
        foreach (var person in freed) {
            Parts.Remove(person);
        }

        return freed;
    }

    /// <summary>
    /// Forgets every talk, as the room goes.
    /// </summary>
    internal static void Clear() {
        Talkers.Clear();
        Parts.Clear();
    }

    /// <summary>
    /// Whether a part of the room is of a person in a talk (see the summary above): one that takes blows or hears
    /// noises for a state machine of theirs is too.
    /// </summary>
    internal static bool IsBusy(Component part) {
        if (!Any || part == null) {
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
        if (!Any || thing == null) {
            return false;
        }

        foreach (var pair in Parts) {
            if (pair.Key != null && (thing.transform.IsChildOf(pair.Key.transform) || pair.Value.Contains(thing))) {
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
