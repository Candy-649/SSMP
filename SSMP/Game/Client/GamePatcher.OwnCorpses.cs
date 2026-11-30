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
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The hook on how the game lets go of a corpse.
    /// </summary>
    private ILHook? _emitCorpseHook;

    /// <summary>
    /// Has the corpse of a creature that every game runs by itself fly up the same way in every game.
    /// </summary>
    private void RegisterOwnCorpseHook() {
        _emitCorpseHook = TryCreateILHook(typeof(EnemyDeathEffects), "EmitCorpse", ILEmitCorpse);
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
        return Entity.OwnCreatures.Has(effects.gameObject)
            ? Save.SharedDice.RollForCorpse(effects.gameObject, () => Random.Range(min, max))
            : Random.Range(min, max);
    }
}
