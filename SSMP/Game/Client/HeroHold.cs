using System.Collections.Generic;
using SSMP.Util;

namespace SSMP.Game.Client;

/// <summary>
/// A hold of the mod on the local player's hero, who stands still for something of the mod that is theirs to do or to
/// wait for: the box of a teammate's question, watching a round, being moved to a delivery, words that they missed, or
/// a save that waits for a member. Each of these has one of its own.
///
/// Several can want the hero at once: a delivery moves a player who then gets words to read, and a member drops out
/// while a box is open. The hero is given back once, as the last of them lets go, and only if it is still the mod that
/// has them. The game counts every time that anyone takes control, so a count that moved on says that something of the
/// game took them since, and gives them back in its own time: a save that waited gave them back in the middle of such a
/// scene once the member was in again.
/// </summary>
/// <param name="isSafe">Whether the hero takes no damage meanwhile, where they are stopped out in the open.</param>
internal sealed class HeroHold(bool isSafe) {
    /// <summary>
    /// The holds that want the hero now.
    /// </summary>
    private static readonly HashSet<HeroHold> Wanting = [];

    /// <summary>
    /// The game's count of the taking of control as of when the mod took the hero last, or null when it doesn't have
    /// them.
    /// </summary>
    private static int? _version;

    /// <summary>
    /// Whether the mod itself takes control from the hero or gives it back now, which isn't the game's doing: a room
    /// that waits for the other players takes no notice of it (see BossRoomCoop.ForgetTakenControl).
    /// </summary>
    public static bool IsChangingHero { get; set; }

    /// <summary>
    /// Whether this holds the hero now, rather than something of the game that had them before or took them since.
    /// </summary>
    public bool Held => Wanting.Contains(this) && HasHero(HeroController.instance);

    /// <summary>
    /// Holds the hero still. One whom something of the game has is left to it, and is held only if this is called again
    /// once they are free, or if what has them hands them over (see <see cref="GiveBack"/>).
    /// </summary>
    public void Take(HeroController hero) {
        if (Wanting.Add(this) && isSafe) {
            hero.AddInvulnerabilitySource(this);
        }

        if (hero.controlReqlinquished || IsTakenByGame(hero)) {
            return;
        }

        IsChangingHero = true;
        try {
            hero.RelinquishControl();
        } finally {
            IsChangingHero = false;
        }

        _version = HeroController.ControlVersion;
    }

    /// <summary>
    /// Lets go of the hero, who is given back unless another hold still wants them, the game has them, or the bench
    /// that they sit on keeps them.
    /// </summary>
    public void LetGo() {
        if (!Wanting.Remove(this)) {
            return;
        }

        var hero = HeroController.instance;
        if (hero == null) {
            return;
        }

        if (isSafe) {
            hero.RemoveInvulnerabilitySource(this);
        }

        if (Wanting.Count == 0 && HasHero(hero) && !IsTakenByGame(hero) && PlayerData.instance?.atBench != true) {
            GiveBack(hero);
        }
    }

    /// <summary>
    /// Gives back a hero whom the mod had, or leaves them to a hold that still wants them, like that of words which
    /// opened while the player lay down waiting to be pulled up.
    /// </summary>
    public static void GiveBack(HeroController hero) {
        if (Wanting.Count > 0) {
            _version = HeroController.ControlVersion;
            return;
        }

        _version = null;
        IsChangingHero = true;
        try {
            Free(hero);
        } finally {
            IsChangingHero = false;
        }
    }

    /// <summary>
    /// Gives control back to a hero, with no press from before left to be a move of theirs: the one that closed a box,
    /// turned a page or ended watching made them jump. The game keeps what is pressed while they are held until they
    /// are free, but for its own talks, which it also ends like this (InteractableBase.EnableInteraction).
    /// </summary>
    public static void Free(HeroController hero) {
        hero.ResetInputQueues();
        hero.ClearActionsInputState();
        hero.RegainControl(allowInput: false);
    }

    /// <summary>
    /// Whether the game has the hero, or the Knight whom the player plays, to itself right now, like during a death, a
    /// hazard or a scene change, after which it gives control back itself, or the hero is lying down waiting to be
    /// pulled up.
    /// </summary>
    public static bool IsTakenByGame(HeroController hero) {
        return hero.cState.dead || PlayerTargetRegistry.IsPlayerDown(hero.gameObject) || hero.cState.hazardDeath ||
               hero.cState.hazardRespawning || hero.cState.transitioning || LocalKnight.IsTakenByGame ||
               (global::GameManager.instance != null && global::GameManager.instance.IsInSceneTransition);
    }

    /// <summary>
    /// Whether the hero is still held by what the mod took them with last.
    /// </summary>
    private static bool HasHero(HeroController hero) {
        return hero.controlReqlinquished && HeroController.ControlVersion == _version;
    }
}
