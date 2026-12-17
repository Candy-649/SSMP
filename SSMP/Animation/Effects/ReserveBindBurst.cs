using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// The burst of a bind with the reserve bind, the bind kept for when the silk runs out: as the bind bursts out, the game
/// shatters the reserve at the hero, with a flash and a strike of the needle ("Reserve Bind Burst" of the hero's Bind
/// state machine, three things from the pool at the hero). The other players saw a bind like any other, which now shows
/// them as well (USER 12-17 "都加"), as copies at the character, without what is for the local player alone: what
/// shakes the camera and the controller, and the lines that the shatter throws over the whole screen (10-25 "不要周围
/// 那种射线").
/// </summary>
internal class ReserveBindBurst : AnimationEffect {
    /// <summary>
    /// The state of the hero's Bind state machine that spawns the burst.
    /// </summary>
    private const string BurstState = "Reserve Bind Burst";

    /// <summary>
    /// The name of the lines that the shatter throws over the whole screen.
    /// </summary>
    private const string ScreenLinesName = "black particle burst (2)";

    /// <summary>
    /// How long the copies are kept, in seconds.
    /// </summary>
    private const float KeptFor = 5f;

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var state = Bind.GetOrFindBindFsm().Fsm.GetState(BurstState);
        if (state == null) {
            Logger.Warn($"The hero's bind has no state '{BurstState}' to show the reserve bind of another player by");
            return;
        }

        foreach (var action in state.Actions) {
            if (action is SpawnObjectFromGlobalPool { gameObject.Value: { } prefab }) {
                EffectUtils.SpawnQuietCopy(prefab, playerObject.transform.position, playerObject, KeptFor, ScreenLinesName);
            }
        }
    }
}
