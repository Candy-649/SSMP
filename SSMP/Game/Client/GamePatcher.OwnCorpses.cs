using System;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using OpCodes = Mono.Cecil.Cil.OpCodes;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// The corpse that a creature that every game runs by itself leaves as it dies (see Entity.OwnCreatures). Struck dead
/// from below, it flies up, to either side of the straight way up, which the game rolls in its code
/// (EnemyDeathEffects.EmitCorpse). Each game rolled its own: the corpse of the bomber of the docks, which blows up
/// where it comes to lie, blew up 8.1 apart in the two games (the user's log of 11-29, 20:17:59.993). It rolls under
/// the creature's name, the same in every game (see Save.SharedDice.RollForCorpse).
///
/// The pieces of some corpses fly off it, as fast and to where the game rolls in its code as well
/// (FlingChildrenOnStart), and one of them can go off where it comes to lie: the cannon of a pirate of the bay did 3 to
/// 39 apart, 13 of 13 in one evening, and hurt a player out of nothing (both logs of 12-12, 20:24:51.336; USER 12-12
/// "有没有比如说两边飞的不一样的之类的"). They roll under the name of what they hang under, and bounce under their own
/// (CoopHits.OnObjectBounce), as a corpse is named with its creature, also one that the game makes later than that (see
/// Entity.OwnCreatures.TakeCorpse).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The hook on how the game lets go of a corpse.
    /// </summary>
    private ILHook? _emitCorpseHook;

    /// <summary>
    /// Has the corpse of a creature that every game runs by itself, and its pieces, fly the same way in every game.
    /// </summary>
    private void RegisterOwnCorpseHooks() {
        _emitCorpseHook = TryCreateILHook(typeof(EnemyDeathEffects), "EmitCorpse", ILEmitCorpse);
        AddHook(typeof(EnemyDeathEffects), "InitInstantiatedCorpse", OnMakeCorpse);
        AddHook(typeof(FlingChildrenOnStart), "DoFling", OnFlingPieces);
    }

    /// <summary>
    /// Disposes the hook on how the game lets go of a corpse.
    /// </summary>
    private void DisposeOwnCorpseHook() {
        _emitCorpseHook?.Dispose();
        _emitCorpseHook = null;
    }

    /// <summary>
    /// IL hook for how the game lets go of a corpse: the way up, between 75 and 105 degrees, comes through
    /// <see cref="RollCorpseWay"/>.
    /// </summary>
    private static void ILEmitCorpse(ILContext il) {
        try {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(
                    MoveType.Before,
                    i => i.MatchLdcR4(75f),
                    i => i.MatchLdcR4(105f),
                    i => i.MatchCall(typeof(Random), nameof(Random.Range))
                )) {
                Logger.Warn(
                    "EnemyDeathEffects#EmitCorpse no longer rolls where it was looked for, so a corpse flies up " +
                    "another way in each game"
                );
                return;
            }

            c.Index += 2;
            c.Remove();
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<float, float, EnemyDeathEffects, float>>(RollCorpseWay);
        } catch (Exception e) {
            Logger.Error($"Could not change EnemyDeathEffects#EmitCorpse IL:\n{e}");
        }
    }

    /// <summary>
    /// Rolls the way that a corpse flies up: under the creature's name if it is one that every game runs by itself,
    /// else with the game's own dice, as the game rolls it.
    /// </summary>
    private static float RollCorpseWay(float min, float max, EnemyDeathEffects effects) {
        var way = 0f;
        RollUnderPlace(effects, () => way = Random.Range(min, max));
        return way;
    }

    /// <summary>
    /// Rolls the way that a corpse or its pieces fly: under the name of what lets them fly if it is a creature that
    /// every game runs by itself or hung under one, else with the game's own dice, as the game rolls it.
    /// </summary>
    private static void RollUnderPlace(Component lets, Action roll) {
        if (Entity.OwnCreatures.HasPlace(lets.gameObject)) {
            Save.SharedDice.RollForCorpse(lets.gameObject, roll);
        } else {
            roll();
        }
    }

    /// <summary>
    /// Hook for the pieces of a corpse flying off it, as the game rolls it for all that hang under one object of it.
    /// </summary>
    private static void OnFlingPieces(Action<FlingChildrenOnStart> orig, FlingChildrenOnStart self) {
        RollUnderPlace(self, () => orig(self));
    }

    /// <summary>
    /// Hook for the game making the corpse of a creature ahead of time, under the creature.
    /// </summary>
    private static void OnMakeCorpse(
        Action<EnemyDeathEffects, GameObject> orig,
        EnemyDeathEffects self,
        GameObject corpse
    ) {
        orig(self, corpse);
        Entity.OwnCreatures.TakeCorpse(self.gameObject, corpse);
    }
}
