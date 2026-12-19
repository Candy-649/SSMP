using System.Collections.Generic;
using BepInEx.Bootstrap;
using SSMP.Api.Addon;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// KnightInSilksong, the mod that lets a player play the Knight beside Hornet: whether this game runs it, how a joining
/// game tells the host that it does, and the rule of a room that only games that run it may join (USER 12-19: "打开就代
/// 表以我为房主的时候，加入房间的玩家必须加载这个mod才可以加入，这样就可以做后面的同步了"). A player's Knight is not shown to the
/// others yet: such a room, whose players all run the mod, is what that will stand on.
/// </summary>
internal static class KnightMod {
    /// <summary>
    /// The ID of the mod among the plugins of BepInEx, as its own plugin attribute gives it.
    /// </summary>
    private const string PluginGuid = "io.github.shownyoung.knightinsilksong";

    /// <summary>
    /// The name that the mod goes by among the addons of a joining game, within the 20 characters that every version of
    /// this mod allows the name of an addon, as the version of this mod goes among them (see <see cref="ModVersion"/>).
    /// </summary>
    private const string AddonName = "KnightInSilksong";

    /// <summary>
    /// The name of the sheet of Hornet's head on the map, which the game has loaded at its main menu already.
    /// </summary>
    private const string HornetHeadSheet = "Compass Icon Cln";

    /// <summary>
    /// The sprite of Hornet's head on the map, standing still.
    /// </summary>
    private const string HornetHeadSprite = "Map_Knight_Pin_Compass_idle0000";

    /// <summary>
    /// The clip of the Knight standing still, as the mod's Knight plays it.
    /// </summary>
    private const string KnightIdleClip = "Idle";

    /// <summary>
    /// Whether this game runs the mod.
    /// </summary>
    public static bool IsLoaded => Chainloader.PluginInfos.ContainsKey(PluginGuid);

    /// <summary>
    /// The addons that a joining game sends to say that it runs the mod: the mod with its version, or none where the
    /// game doesn't run it.
    /// </summary>
    public static List<AddonData> AsAddons() {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info)) {
            return [];
        }

        var version = info.Metadata.Version.ToString();
        if (version.Length > Addon.MaxVersionLength) {
            version = version[..Addon.MaxVersionLength];
        }

        return [new AddonData(AddonName, version)];
    }

    /// <summary>
    /// Takes the mod out of a list of addons that came from a joining game, so that the list holds only its addons,
    /// and says whether it was among them.
    /// </summary>
    /// <param name="addons">The addons that came, or null for none.</param>
    public static bool TakeFrom(List<AddonData>? addons) =>
        addons != null && addons.RemoveAll(addon => addon.Identifier == AddonName) > 0;

    /// <summary>
    /// What a host whose room asks for the mod tells a player whose game doesn't run it, in both languages, as the
    /// host's game doesn't know which one the player reads (see <see cref="ModVersion.InReadersLanguage"/>).
    /// </summary>
    public static string RejectionForJoining() =>
        "这个房间要装 KnightInSilksong 才能进：装上它再连。\n" +
        "This room needs KnightInSilksong: install it, then join.";

    /// <summary>
    /// The sprite of Hornet's head on the map, as this game has it at its main menu, or null where it has none.
    /// </summary>
    public static tk2dSpriteDefinition? HornetIcon() {
        foreach (var sheet in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
            if (sheet == null || sheet.name != HornetHeadSheet) {
                continue;
            }

            var id = sheet.GetSpriteIdByName(HornetHeadSprite, -1);
            if (id != -1) {
                return sheet.spriteDefinitions[id];
            }
        }

        return null;
    }

    /// <summary>
    /// The first sprite of the Knight standing still, from the Knight of the mod, which loads it as the game starts;
    /// null where this game doesn't run the mod or the Knight has no such clip.
    /// </summary>
    public static tk2dSpriteDefinition? KnightIcon() {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info.Instance == null) {
            return null;
        }

        // The mod's own field of its Knight, which it takes from its art as it starts
        var knight = info.Instance.GetType().GetField("knight")?.GetValue(info.Instance) as GameObject;
        if (knight == null) {
            return null;
        }

        var animator = knight.GetComponent<tk2dSpriteAnimator>();
        var clip = animator != null && animator.Library != null ? animator.Library.GetClipByName(KnightIdleClip) : null;
        if (clip == null || clip.frames.Length == 0) {
            return null;
        }

        var frame = clip.frames[0];
        return frame.spriteCollection.spriteDefinitions[frame.spriteId];
    }
}
