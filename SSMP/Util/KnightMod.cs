using System.Collections.Generic;
using BepInEx.Bootstrap;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// KnightInSilksong, the mod that lets a player play the Knight beside Hornet: whether this game runs it, how a joining
/// game tells the host that it does, the rule of a room that only games that run it may join (the user, 12-19), and what
/// it draws the Knight with. The Knight of a player shows as he is in every game that runs the mod, which brings his
/// pictures along (see Animation.Effects.KnightLook); any other game shows Hornet in his place.
/// </summary>
internal static class KnightMod {
    /// <summary>
    /// The ID of the mod among the plugins of BepInEx, as its own plugin attribute gives it.
    /// </summary>
    private const string PluginGuid = "io.github.shownyoung.knightinsilksong";

    /// <summary>
    /// The name that the mod goes by among the names and versions that a joining game sends, within the 20 characters
    /// that every build of this mod allows a name there, as the version of this mod goes among them (see
    /// <see cref="ModVersion"/>).
    /// </summary>
    private const string Name = "KnightInSilksong";

    /// <summary>
    /// The name of the sheet of Hornet's head on the map, which the game has loaded at its main menu already.
    /// </summary>
    private const string HornetHeadSheet = "Compass Icon Cln";

    /// <summary>
    /// The sprite of Hornet's head on the map, standing still. The Knight's, which no mod brings into Silksong, comes
    /// with this one (TextureManager.KnightMapHead).
    /// </summary>
    private const string HornetHeadSprite = "Map_Knight_Pin_Compass_idle0000";

    /// <summary>
    /// Whether this game runs the mod.
    /// </summary>
    public static bool IsLoaded => Chainloader.PluginInfos.ContainsKey(PluginGuid);

    /// <summary>
    /// What the mod draws the Knight and all that he does with, by the names it loaded it by, or null in a game without
    /// the mod.
    /// </summary>
    public static Dictionary<string, GameObject>? Loaded =>
        Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info)
            ? info.Instance.GetType().GetField("loaded_gos")?.GetValue(null) as Dictionary<string, GameObject>
            : null;

    /// <summary>
    /// What a joining game sends to say that it runs the mod: the mod with its version, or nothing where the game
    /// doesn't run it.
    /// </summary>
    public static List<NamedVersion> AsNamedVersions() {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info)) {
            return [];
        }

        var version = info.Metadata.Version.ToString();
        if (version.Length > NamedVersion.MaxVersionLength) {
            version = version[..NamedVersion.MaxVersionLength];
        }

        return [new NamedVersion(Name, version)];
    }

    /// <summary>
    /// Takes the mod out of the names and versions that came from a joining game, and says whether it was among them.
    /// </summary>
    /// <param name="sent">The names and versions that came, or null for none.</param>
    public static bool TakeFrom(List<NamedVersion>? sent) =>
        sent != null && sent.RemoveAll(item => item.Identifier == Name) > 0;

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
}
