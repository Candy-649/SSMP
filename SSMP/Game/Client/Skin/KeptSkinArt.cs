using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Skin;

/// <summary>
/// One copy of each picture that a skin mod dressed a sheet of sprites of the game with, kept and given to the sheet
/// each time the game loads it anew, before the skin mods see the room, so that none of them reads that picture again
/// (USER 12-06: "按乙做吧，做法尽量对所有换皮mod通用"). Customizer read the picture of a sheet from the skin's file again each time the
/// game loaded the sheet anew, and the copies of before stayed: each of three visits of one boss room in the user's
/// game of 12-05 took 192 MB more, the two pictures of the boss's sheet, and the pictures of the skin grew from 1.8 GB
/// at the first room to some 5.5 GB by the end of the day.
///
/// It goes by the game's sheets, not by any skin mod. A picture without a name that a mod puts on an atlas of one of
/// the game's sheets, which showed the game's own texture as a scene came, while the game and the mods see the scene,
/// is a skin's: the game's own textures have names, and so do those of this mod
/// (see <see cref="OwnSkin.IsGameTexture"/>), while Customizer and the mods like it put a new one there with none. It
/// is kept for the names of its sheet and of the game's own texture of that atlas, as a skin names the file of its
/// picture, and a sheet of that name that the game loads anew wears it as soon as the scene has loaded. A mod that
/// dresses an atlas only while it shows the game's own texture leaves it alone then: Customizer finds the file by the
/// name of the texture shown. A mod that writes its picture into the game's own texture, as CustomizerT2D does, keeps
/// a single copy, which goes as the game lets go of the texture, and nothing is kept of it.
///
/// A kept picture is drawn from the graphics card alone: the copy in memory that Unity keeps of a picture read from a
/// file, unless told not to, is let go, half of its size, as nothing reads the pixels of a skin's picture (a mod that
/// read the pixels of its own picture later would fail; Customizer doesn't). The pictures are kept for good, at most
/// one of each picture of the skins that are on, as the game lets go of what nothing uses only now and then: as a
/// player dies, travels far, starts a save or goes back to the menu (SceneLoadInfo.AlwaysUnloadUnusedAssets). A skin
/// chosen or switched on the page of skins starts them anew. A skin switched by hand while the game runs shows on a
/// sheet loaded anew only after a restart, as on any sheet that Customizer dressed already. The copies of sheets that
/// this mod makes for the characters of other players wear what their players wear (see <see cref="SkinManager"/>), and
/// are left alone.
/// </summary>
internal static class KeptSkinArt {
    /// <summary>
    /// The picture kept of each atlas, by the names of its sheet and of the game's own texture of it.
    /// </summary>
    private static readonly Dictionary<(string Sheet, string Texture), Texture> Kept = new();

    /// <summary>
    /// The atlases of the game's sheets that showed the game's own texture as the scene that loads came, with no
    /// picture kept of them: the material of each, with the names of its sheet and of that texture, until the game and
    /// the mods have seen the scene.
    /// </summary>
    private static readonly List<(Material Material, string Sheet, string Texture)> Watched = [];

    /// <summary>
    /// Whether the pictures are kept and given out.
    /// </summary>
    private static bool _started;

    /// <summary>
    /// Keeps the pictures of skins from now on, and gives each to its sheet as the game loads it anew.
    /// </summary>
    public static void Start() {
        if (_started) {
            return;
        }

        _started = true;
        SceneEventGuard.BeforeSceneLoaded += GiveKept;
        SceneEventGuard.AfterSceneLoaded += KeepNew;
    }

    /// <summary>
    /// Whether a texture is the picture of a skin kept here: an atlas that wears it wears what the skins that are on
    /// put on it already.
    /// </summary>
    public static bool IsKept(Texture? texture) => texture != null && Kept.ContainsValue(texture);

    /// <summary>
    /// A scene has loaded, before the game and the mods see it: each atlas of one of the game's sheets that shows the
    /// game's own texture wears the picture kept of it, if one is, and is watched otherwise
    /// (see <see cref="KeepNew"/>).
    /// </summary>
    private static void GiveKept(Scene scene) {
        Watched.Clear();
        List<string>? given = null;
        foreach (var sheet in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
            if (sheet == null || sheet.materials == null) {
                continue;
            }

            var sheetName = sheet.name;
            if (CopyUtil.IsSheetCopy(sheetName)) {
                continue;
            }

            foreach (var material in sheet.materials) {
                var shown = material != null ? material.mainTexture : null;
                if (!OwnSkin.IsGameTexture(shown)) {
                    continue;
                }

                var key = (Sheet: sheetName, Texture: shown!.name);
                if (Kept.TryGetValue(key, out var kept)) {
                    if (kept != null) {
                        material!.mainTexture = kept;
                        (given ??= []).Add($"{key.Sheet}/{key.Texture}");
                        continue;
                    }

                    // Destroyed meanwhile: the skin dresses the atlas anew
                    Kept.Remove(key);
                }

                Watched.Add((material!, key.Sheet, key.Texture));
            }
        }

        if (given != null) {
            Logger.Info(
                $"'{scene.name}' loaded {given.Count} atlas(es) anew, which wear the pictures of skins kept of them: " +
                string.Join(", ", given)
            );
        }
    }

    /// <summary>
    /// A scene has loaded, and the game and the mods have seen it: each picture that a skin put on a watched atlas
    /// meanwhile, one without a name, is kept from now on, drawn from the graphics card alone. Only these: a picture
    /// that an atlas wore already may be one of skins that were on before, as the sheets loaded wear it until the art
    /// of a skin chosen anew is in (see <see cref="OwnSkin.DressLoaded"/>).
    /// </summary>
    private static void KeepNew(Scene scene) {
        List<string>? kept = null;
        long letGo = 0;
        foreach (var (material, sheet, texture) in Watched) {
            var picture = material != null ? material.mainTexture : null;
            if (picture == null || picture.name.Length > 0) {
                continue;
            }

            Kept[(sheet, texture)] = picture;
            if (picture is Texture2D { isReadable: true } image) {
                letGo += image.GetRawTextureData<byte>().Length;
                image.Apply(false, true);
            }

            (kept ??= []).Add($"{sheet}/{texture}");
        }

        Watched.Clear();
        if (kept != null) {
            Logger.Info(
                $"Kept the pictures that skins put on {kept.Count} atlas(es) as '{scene.name}' loaded, the copies in " +
                $"memory of {letGo / (1024f * 1024f):0.0} MB let go: {string.Join(", ", kept)}"
            );
        }
    }

    /// <summary>
    /// A skin is chosen or switched on the page of skins: the pictures are kept anew from what the skins that are on
    /// then put on the sheets, and those of before go as the game frees them, once nothing draws with them. Not as the
    /// loaded sheets are dressed again with what is on already, as when the menu shows Hornet sitting.
    /// </summary>
    public static void Forget() {
        if (Kept.Count == 0) {
            return;
        }

        Logger.Info($"The skins that are on changed, so the {Kept.Count} picture(s) of skins kept are let go of");
        Kept.Clear();
    }
}
