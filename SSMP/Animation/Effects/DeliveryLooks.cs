using System;
using System.Collections.Generic;
using System.IO;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// What another player carries for a delivery, shown on their character.
///
/// A player who carries a delivery has its look on them - the gravy that drips off the meat of a courier's delivery -
/// which the game makes on the hero as they take the item (HeroController.SetupDeliveryItems) rather than switching on
/// a part of the hero, so the other players never saw it (USER 11-14 "拿到送餐要用的肉之后身上会有一个肉汁的特效，这个也
/// 没有同步"). Which deliveries the hero shows is a look of the player, said with every update of theirs while there is
/// any (see <see cref="ILook"/>), and their character shows the same.
/// </summary>
internal class DeliveryLooks : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly DeliveryLooks Instance = new();

    /// <summary>
    /// The deliveries whose looks the local hero showed when they were last asked for.
    /// </summary>
    private static readonly List<DeliveryQuestItem> Said = [];

    /// <summary>
    /// The look that says them, or null for none.
    /// </summary>
    private static byte[]? _look;

    /// <summary>
    /// The look that the character of each player with deliveries shows, and the copies of the looks of the deliveries
    /// by the name of the item, by the instance ID of the character.
    /// </summary>
    private static readonly Dictionary<int, (byte[] Info, Dictionary<string, GameObject> Looks)> Shown = new();

    /// <summary>
    /// The names of the deliveries whose looks the local hero shows. The game has four, whose names take less than 30
    /// bytes each: well within what a look carries.
    /// </summary>
    public byte[]? LocalLook() {
        var count = 0;
        var changed = false;
        if (HeroController.SilentInstance is { } hero) {
            foreach (var (item, shown) in hero.spawnedDeliveryEffects) {
                if (shown == null) {
                    continue;
                }

                changed |= count >= Said.Count || !ReferenceEquals(Said[count], item);
                count++;
            }
        }

        if (!changed && count == Said.Count) {
            return _look;
        }

        Said.Clear();
        _look = null;
        if (count > 0) {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            foreach (var (item, shown) in HeroController.SilentInstance.spawnedDeliveryEffects) {
                if (shown != null) {
                    Said.Add(item);
                    writer.Write(item.name);
                }
            }

            writer.Flush();
            _look = stream.ToArray();
        }

        Logger.Info(
            $"[Deliveries] The local player shows the looks of {NamesOrNone(Said.ConvertAll(item => item.name))}, " +
            "which the other players see"
        );
        return _look;
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        var id = playerObject.GetInstanceID();
        if (Shown.TryGetValue(id, out var shown) && shown.Info.AsSpan().SequenceEqual(info)) {
            return;
        }

        var names = new List<string>();
        using (var stream = new MemoryStream(info))
        using (var reader = new BinaryReader(stream)) {
            while (stream.Position < stream.Length) {
                names.Add(reader.ReadString());
            }
        }

        var looks = shown.Looks ?? new Dictionary<string, GameObject>();
        foreach (var name in new List<string>(looks.Keys)) {
            if (!names.Contains(name)) {
                Object.Destroy(looks[name]);
                looks.Remove(name);
            }
        }

        foreach (var name in names) {
            if (!looks.ContainsKey(name) && Make(playerObject, name) is { } look) {
                looks[name] = look;
            }
        }

        Shown[id] = (info, looks);
        Logger.Info(
            $"[Deliveries] '{playerObject.name}' carries {NamesOrNone(names)}, and shows the looks of " +
            NamesOrNone([..looks.Keys])
        );
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!Shown.Remove(playerObject.GetInstanceID(), out var shown)) {
            return;
        }

        foreach (var look in shown.Looks.Values) {
            Object.Destroy(look);
        }
    }

    /// <summary>
    /// Makes the look of a delivery on the character of another player, as the game makes it on the hero
    /// (HeroController.SpawnDeliveryItemEffect).
    /// </summary>
    /// <param name="playerObject">The character.</param>
    /// <param name="name">The name of the item.</param>
    /// <returns>The look, or null when there is none for the item.</returns>
    private static GameObject? Make(GameObject playerObject, string name) {
        // A delivery with no wish is of a kind of its own (DeliveryQuestItemStandalone)
        if ((CoopSave.FindSavedItem(typeof(DeliveryQuestItem).FullName!, name) ??
             CoopSave.FindSavedItem(typeof(DeliveryQuestItemStandalone).FullName!, name)) is not
                DeliveryQuestItem item || item.HeroLoopEffect == null) {
            Logger.Info($"[Deliveries] '{playerObject.name}' carries '{name}', which has no look known here");
            return null;
        }

        var look = EffectUtils.SpawnGlobalPoolObject(item.HeroLoopEffect, playerObject.transform, 0f, true);
        if (look != null) {
            look.transform.localRotation = Quaternion.identity;
        }

        return look;
    }

    /// <summary>
    /// The names of items for the log, or "none".
    /// </summary>
    private static string NamesOrNone(List<string> names) => names.Count > 0 ? string.Join(", ", names) : "none";
}
