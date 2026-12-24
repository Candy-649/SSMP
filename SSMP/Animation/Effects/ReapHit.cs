using System;
using System.IO;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Hooks;
using SSMP.Internals;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// The tear of a blow of the reaper crest in its state, where the blow lands: the game spawns it at the enemy, turned
/// and flipped by the way of the blow, as it flings the silk bundles out (HealthManager.TakeDamage, Effects
/// .ReapHitEffectPrefab). Only a blow of the hero's own goes so far, as one replayed for another player makes no silk
/// (see CoopHits). The other players saw nothing of it, and now see it where it was, without the shake (the user,
/// 12-17); the bundles come to them each as a bundle of their own game's (see ToolCopyRules.WornSpawns).
/// </summary>
internal class ReapHit : AnimationEffect {
    /// <summary>
    /// How long the copy of a tear is kept, in seconds.
    /// </summary>
    private const float KeptFor = 2f;

    /// <summary>
    /// The hook that tells of each tear the local hero's blow makes.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the hook is set.
    /// </summary>
    private static bool _hooked;

    /// <summary>
    /// What is told of each tear.
    /// </summary>
    private static Action<byte[]>? _onTear;

    /// <summary>
    /// Has the tears of the local hero's blows told, from the moment the game has placed each. The hook is on the
    /// game's code, made once: what calls this runs again for every hero that the game makes, and each hook made again
    /// told each tear once more.
    /// </summary>
    public static void Hook(Action<byte[]> onTear) {
        _onTear = onTear;
        if (_hooked) {
            return;
        }

        _hooked = Hooks.Change(
            typeof(HealthManager).GetMethod(
                "TakeDamage",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(HitInstance)],
                null
            ),
            TellTear
        );
    }

    /// <summary>
    /// Stops telling of the tears.
    /// </summary>
    public static void Unhook() {
        Hooks.TakeOff();
        _hooked = false;
        _onTear = null;
    }

    /// <summary>
    /// Tells of the tear after the game has turned and flipped it.
    /// </summary>
    private static void TellTear(ILContext il) {
        var c = new ILCursor(il);
        var tear = -1;
        if (!c.TryGotoNext(i => i.MatchCall(typeof(GlobalSettings.Effects), "get_ReapHitEffectPrefab")) ||
            !c.TryGotoNext(
                i => i.MatchCall(typeof(ObjectPoolExtensions), nameof(ObjectPoolExtensions.Spawn)),
                i => i.MatchStloc(out tear)
            ) ||
            !c.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Transform>("set_localScale"))) {
            Logger.Warn("Could not find where a blow of the reaper crest places its tear");
            return;
        }

        c.Emit(OpCodes.Ldloc, tear);
        c.EmitDelegate<Action<GameObject>>(OnTear);
    }

    /// <summary>
    /// Tells where a tear of the local hero's blow is, how it is turned and how big.
    /// </summary>
    private static void OnTear(GameObject tear) {
        if (_onTear == null || tear == null) {
            return;
        }

        var place = tear.transform.position;
        var scale = tear.transform.localScale;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(place.x);
        writer.Write(place.y);
        writer.Write(place.z);
        writer.Write(tear.transform.eulerAngles.z);
        writer.Write(scale.x);
        writer.Write(scale.y);
        writer.Flush();
        _onTear(stream.ToArray());
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo == null || GlobalSettings.Effects.ReapHitEffectPrefab == null) {
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(effectInfo));
        var place = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var turn = reader.ReadSingle();
        var scale = new Vector2(reader.ReadSingle(), reader.ReadSingle());

        var tear = EffectUtils.SpawnQuietCopy(GlobalSettings.Effects.ReapHitEffectPrefab, place, playerObject, KeptFor);
        tear.transform.rotation = Quaternion.Euler(0f, 0f, turn);
        tear.transform.localScale = new Vector3(scale.x, scale.y, tear.transform.localScale.z);
    }
}
