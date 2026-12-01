using HutongGames.PlayMaker.Actions;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things that count hits. Each count is kept in each game, which takes the hits of both players through the replay
/// of them (<see cref="CoopHits"/>): the gates of spikes that break after three strikes, the cages, the bells, the
/// thorns that a boss grows. The cocoon of a player waiting to be pulled back up is counted in the game of the player
/// inside alone (RescueHit in <see cref="CoopSave"/>).
/// </summary>
internal static class HitCounters {
    /// <summary>
    /// Whether a hit extracts from a creature rather than hurting it (HealthManager.TakeDamage).
    /// </summary>
    public static bool Extracts(HealthManager healthManager, HitInstance hit) {
        return hit.AttackType == AttackTypes.ExtractMoss && healthManager.isBluebloodExtractable;
    }

    /// <summary>
    /// The variable that an action adds to once as it starts, as a state that counts does, or null for an action that
    /// counts nothing. A number added to every frame is a timer, and a number worked out of others is an aim or a
    /// speed.
    /// </summary>
    internal static string? CountedBy(HutongGames.PlayMaker.FsmStateAction action) {
        return action switch {
            IntAdd { everyFrame: false } add => add.intVariable.Name,
            FloatAdd { everyFrame: false, perSecond: false } add => add.floatVariable.Name,
            _ => null
        };
    }
}
