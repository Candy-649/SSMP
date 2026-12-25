using System;
using GlobalSettings;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What tells a player that a strike got them silk: a flash over the whole screen, a sound and a shake of the
/// controller, one effect that the whole game shares (Silk_Get_Effect), which each thing that pays silk takes out of
/// the pool as it is struck. The strike of another player pays nobody here (see <see cref="PaysNobodyHere"/>), so none
/// of them gets it for one (see <see cref="InPlaceOfSilkGot"/>). The thing takes the strike as ever, breaks and lets
/// its threads out, and the one who struck sees the flash in their own game (the user, 12-25: the pods in the kelp).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Whether what is struck now is struck by another player, whose hit is replayed or made by the copy of their
    /// swing: it pays this game's player nothing.
    /// </summary>
    private bool PaysNobodyHere => Blow.IsReplayed || _isMakingRemoteHit;

    /// <summary>
    /// What a thing that is struck now gets out of the pool in place of the effect of silk got, where the strike pays
    /// nobody here: something empty that is gone with the frame, as things place or turn what they get at once. Null
    /// for anything else, which comes out of the pool as ever.
    /// </summary>
    private GameObject? InPlaceOfSilkGot(GameObject? prefab) {
        if (!PaysNobodyHere || prefab == null || prefab != Effects.RageHitHealthEffectPrefab) {
            return null;
        }

        var nothing = new GameObject("Silk Got By Another");
        UnityEngine.Object.Destroy(nothing);
        return nothing;
    }

    /// <summary>
    /// Registers the hook on the pods of silk, which have the flash on themselves and go without it, as the game has
    /// them do where something else than a nail breaks them.
    /// </summary>
    private void RegisterSilkGotHooks() {
        _hooks.Add(
            typeof(SilkcatcherPlant),
            "Destroy",
            new Action<Action<SilkcatcherPlant, bool, bool>, SilkcatcherPlant, bool, bool>(
                (orig, self, giveSilk, doEffects) => orig(self, giveSilk && !PaysNobodyHere, doEffects)
            )
        );
    }
}
