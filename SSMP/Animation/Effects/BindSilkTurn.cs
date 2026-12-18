using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// Which way the silk of each round of a bind faces, as the game turns it (the hero's 'Bind' FSM). The plain silk:
/// 'Bind Start' turns it one way or the other at random as each bind begins, 'Loop Bind Start' turns it round for each
/// round after the first, and 'Bind Ground' or 'Bind Air' gives it that way. The Seafarer crest's own silk: 'Seafarer
/// Silk?' turns it by whether the rounds left are even, so that it faces the other way every second round. Each round
/// goes through 'Bind Ground' or 'Bind Air', where both silks face the way of the round, and the player whose bind it
/// is tells it from there; the other players turn the copies of the silks on that player's character the same way.
/// The copies faced one way for good: the Seafarer crest's silk turned every second round only for the player who bound
/// (USER 12-18 "每段都是同一个朝向到底哪里差别小了！"), and the plain silk faced the way the game had turned it only half
/// the time. The first clip of a bind goes out before 'Bind Start' has turned the silk, and the round that follows on
/// the ground plays it on without its going out again, so the way could not come with the clips.
/// </summary>
internal class BindSilkTurn : Bind {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays for every player.
    /// </summary>
    public static readonly BindSilkTurn Instance = new();

    /// <summary>
    /// The states of the Bind FSM that give the silk of a round its way, just after which the way is told.
    /// </summary>
    public static readonly string[] TurningStates = ["Bind Ground", "Bind Air"];

    /// <summary>
    /// The silks, in the order of the effect info: the variables of the Bind FSM that hold the local hero's own, which
    /// are the names of the objects under 'Bind Effects' too.
    /// </summary>
    private static readonly string[] Silks = [BindSilkObjectName, SeafarerSilkObjectName];

    /// <summary>
    /// The effect info: for each silk, whether the local hero's faces the other way (1) or not (0).
    /// </summary>
    /// <returns>The effect info.</returns>
    public override byte[] GetEffectInfo() {
        var variables = GetOrFindBindFsm().FsmVariables;
        var info = new byte[Silks.Length];
        for (var i = 0; i < Silks.Length; i++) {
            info[i] = (byte) (variables.FindFsmGameObject(Silks[i]).Value.transform.localScale.x < 0f ? 1 : 0);
        }

        return info;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A silk not yet on the character is left be: the clip that starts the first round of a bind, which puts it there,
    /// goes out before the way of that round.
    /// </remarks>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (!CreateObjects(playerObject, out var bindEffects)) {
            return;
        }

        for (var i = 0; i < Silks.Length; i++) {
            var silk = bindEffects.FindGameObjectInChildren(Silks[i]);
            if (silk == null) {
                continue;
            }

            var scale = silk.transform.localScale;
            var size = Mathf.Abs(scale.x);
            silk.transform.localScale = new Vector3(effectInfo![i] == 1 ? -size : size, scale.y, scale.z);
        }
    }
}
