using System;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What is done to a thing of the room now, for as long as it is being done here: a blow or a touch of this game's
/// player, a blow by no player that this game takes for every game (see CoopHits.TakeByNoPlayer), or what another game
/// told, which plays here as it came (see CoopHits.Replay). Each game numbers the ones that it makes, and the number
/// goes with one and with all that it sets off there, so that every game knows the steps at one blow (see
/// CoopSave.OwnBlows). One made within another is the one of the moment, and the other is again once it is through.
/// </summary>
internal sealed class Blow : IDisposable {
    /// <summary>
    /// The one that is made or played here now, or null.
    /// </summary>
    public static Blow? Now { get; private set; }

    /// <summary>
    /// Whether one of this game's player is made here now, or what goes to the others with it is being written. A piece
    /// of the world that asks then whether a player is near asks about the player who struck, as in a game with one
    /// player (see GamePatcher.OnAlertRangeIsHeroInRange), and the partner's replay goes by what it said there.
    /// </summary>
    public static bool IsLocalPlayers => Now is { Told: null, ByNoPlayer: false };

    /// <summary>
    /// Whether what another game told plays here now: what its player did to a thing of the room, a blow by no player
    /// that it took for every game, or what a thing of the room did to its player.
    /// </summary>
    public static bool IsReplayed => Now is { Told: not null };

    /// <summary>
    /// The number of the last one that this game made.
    /// </summary>
    private static uint _lastNumber;

    /// <summary>
    /// The one that this one is made within, or null.
    /// </summary>
    private readonly Blow? _within = Now;

    /// <summary>
    /// The word of one that another game told, or null for one that is made here.
    /// </summary>
    public readonly CoopHitUpdate? Told;

    /// <summary>
    /// Its number in the game that made it, or 0 for what another game told that is no blow, like a hurt of its player:
    /// what that sets off is no answer to a blow. The hurts kept the player and the number of the last blow that was
    /// played before them at first, and a creature's step at one was let go of here, or told, as one at that blow.
    /// </summary>
    public readonly uint Number;

    /// <summary>
    /// Whether it is by no player: nobody struck, and nothing in it goes by the one who did.
    /// </summary>
    public readonly bool ByNoPlayer;

    /// <summary>
    /// Whether one that another game told was a critical hit there, which stands every game still (see
    /// CoopHits.IsEveryonesMoment).
    /// </summary>
    public bool Critical;

    /// <summary>
    /// Whether one that another game told comes as no blow like it reaches the creature here any more, which went into
    /// the lava or flashed away since it was struck there (see CoopHits.Reaches): it wounds the creature all the same,
    /// and counts for its stun, but does not stun it (see EnemyHealthCoop.OnApplyStunDamage). So a strike told through
    /// a tink on a part of it that nothing can strike here sets the part off into nothing (see
    /// CoopHits.ReplayObjectEvents), as on a thing of the room.
    /// </summary>
    public bool TooLate;

    /// <summary>
    /// The creature that every game runs by itself that it is done to (see CoopHits.CreatureStruck), or null for none.
    /// </summary>
    public readonly GameObject? Creature;

    /// <summary>
    /// What it set off of that creature here so far, in the game that runs the creature, as the others are told with it
    /// (see <see cref="CoopHitUpdate.SetOff"/>, CoopSave.NoteSetOff), or null for nothing.
    /// </summary>
    public Dictionary<uint, bool>? SetOff;

    private Blow(CoopHitUpdate? told, uint number, bool byNoPlayer, GameObject? creature) {
        Told = told;
        Number = number;
        ByNoPlayer = byNoPlayer;
        Creature = creature;
        Now = this;
    }

    /// <summary>
    /// Marks a blow or touch of this game's player, or a blow by no player, on a creature or on anything else as being
    /// made here until it is disposed.
    /// </summary>
    public static Blow Make(GameObject? creature, bool byNoPlayer = false) =>
        new(null, ++_lastNumber, byNoPlayer, creature);

    /// <summary>
    /// Marks what another game told of a creature or of anything else as playing here until it is disposed.
    /// </summary>
    public static Blow Replay(CoopHitUpdate told, GameObject? creature) =>
        new(told, told.Strike, told.ByNoPlayer, creature);

    /// <summary>
    /// The player in whose game it was made, which numbers it, as the words of the creatures name one: this game's (see
    /// <see cref="ThrownThings.ThrowersPlayer"/>), or the ID of another.
    /// </summary>
    public ushort Player => Told?.PlayerId ?? ThrownThings.ThrowersPlayer;

    /// <inheritdoc />
    public void Dispose() => Now = _within;
}
