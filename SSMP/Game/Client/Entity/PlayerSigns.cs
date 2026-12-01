using System.Collections.Generic;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The signs of a player: events that one of their own state machines tells everything in the game that listens for it
/// (SendEventToRegister) - the harpoon thrown, a taunt, a bind. In a game of one, all that hears a sign hears it of the
/// one player there is, and a creature that it sets off goes after that player. Here each game hears its own player's
/// signs: a creature hears them of this player and plays what they lead to at once, and every other game is told of it
/// (see CoopSave.OwnTells); what a sign moves of the room goes the same way in the others' games (see
/// CoopHits.SignWalks).
///
/// The boss of a room hears no sign before every player is in its room: a taunt would have started the fight while
/// the other player was not there yet, and a taunt held until they were would have started it when nobody taunted
/// (USER 10-14, "只要两人不到齐，boss就收不到这些消息"; see BossRoomCoop.ShutsOutSign).
/// </summary>
internal static class PlayerSigns {
    /// <summary>
    /// The signs of a player that creatures listen for: the harpoon thrown, a taunt, a taunt with the ring, the start
    /// of a bind and a bind done. What else the player's own state machines tell everything - that they were hurt, came
    /// into a room, opened the map - says how the player is rather than tells anyone something, and is heard as it
    /// was. A few bosses turn on a player who starts to bind, unless the crest they wear binds another way: any
    /// player's bind counts, judged by the crest of the player who binds (USER 10-15, "改成有人治疗就改吧"; see
    /// SharedDice.JudgingActionTypes).
    /// </summary>
    private static readonly HashSet<string> Names =
        ["THROWING HARPOON", "DID TAUNT", "DID TAUNT POSHANKA", "STARTED BIND", "DID BIND"];

    /// <summary>
    /// Whether the local player gives a sign right now (see <see cref="Give"/>). What hears it in the same breath hears
    /// it of them, and whatever looks at a player for it looks at them (GamePatcher.GetFsmActionTarget).
    /// </summary>
    public static bool IsGivingOne { get; private set; }

    /// <summary>
    /// Whether an event is a sign of a player.
    /// </summary>
    public static bool Contains(string eventName) => Names.Contains(eventName);

    /// <summary>
    /// Has all that listens for a sign of the local player hear it of them.
    /// </summary>
    /// <param name="tell">What tells it to all that is registered for it (the game's own SendEventToRegister).</param>
    public static void Give(System.Action tell) {
        var outer = IsGivingOne;
        IsGivingOne = true;
        try {
            tell();
        } finally {
            IsGivingOne = outer;
        }
    }
}
