using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Skin;

internal static class KeptSkinArt {
    private static readonly Dictionary<AtlasKey, Picture> Kept = new();
    private static string[] _activeDirs = [];
    private static int _revision;

    internal static bool HasArt => Kept.Count != 0;

    internal static void Forget() {
        Kept.Clear();
        _revision++;
    }

    internal static void RunSceneHandler(UnityAction<Scene, LoadSceneMode> handler, Scene scene, LoadSceneMode mode) {
        List<Atlas>? watched = null;
        try {
            if (CustomizerPacks.OwnsSceneHandler(handler)) {
                watched = ReuseArt(handler.Method);
            }
        } catch (Exception e) {
            Forget();
            Logger.Warn($"Could not reuse Customizer atlases: {e.Message}");
        }

        var revision = _revision;
        handler(scene, mode);

        if (watched == null || revision != _revision) {
            return;
        }

        try {
            foreach (var atlas in watched) {
                KeepReplacement(atlas, handler.Method);
            }
        } catch (Exception e) {
            Forget();
            Logger.Warn($"Could not cache Customizer atlases: {e.Message}");
        }
    }

    internal static bool IsCurrent(tk2dSpriteCollectionData sheet, int index, Texture own, List<SkinPack> active) {
        var material = At(sheet.materials, index);
        var instance = SeparateInstance(sheet, index, material);
        var key = AtlasKey.For(sheet, index, own, instance != null);
        return material != null && Kept.TryGetValue(key, out var picture) && picture.Texture != null &&
               material.mainTexture == picture.Texture &&
               (instance == null || instance.mainTexture == (picture.DressInstance ? picture.Texture : own)) &&
               SourceFor(active, key) == picture.Source;
    }

    private static List<Atlas>? ReuseArt(MethodInfo handler) {
        var active = CustomizerPacks.FindCurrent()?.FindAll(pack => pack.IsActive);
        var dirs = active?.Select(pack => pack.Dir).ToArray() ?? [];
        if (active == null || !_activeDirs.SequenceEqual(dirs, StringComparer.Ordinal)) {
            Forget();
            _activeDirs = dirs;
        }

        if (active == null || active.Count == 0) {
            return null;
        }

        var skinnedSheets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pack in active) {
            skinnedSheets.UnionWith(pack.SheetNames());
        }

        var seen = new HashSet<Material>();
        var shared = new HashSet<Material>();
        var atlases = new List<Atlas>();
        foreach (var sheet in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
            if (sheet == null) {
                continue;
            }

            var sheetName = sheet.name;
            var eligible = skinnedSheets.Contains(sheetName) &&
                           !sheetName.Contains(CopyUtil.SheetCopyMark, StringComparison.Ordinal);
            var slots = System.Math.Max(sheet.materials?.Length ?? 0, sheet.materialInsts?.Length ?? 0);
            for (var index = 0; index < slots; index++) {
                var material = At(sheet.materials, index);
                var instance = SeparateInstance(sheet, index, material);
                if (material != null && !seen.Add(material)) {
                    shared.Add(material);
                }

                if (instance != null && !seen.Add(instance)) {
                    shared.Add(instance);
                }

                if (!eligible || material == null) {
                    continue;
                }

                var own = SkinManager.OwnTexture(sheet, index, allowMaterialFallback: false);
                if (!OwnSkin.IsGameTexture(own) || material.mainTexture != own ||
                    instance != null && instance.mainTexture != own) {
                    continue;
                }

                var key = AtlasKey.For(sheet, index, own!, instance != null);
                if (SourceFor(active, key) is { } source) {
                    atlases.Add(new Atlas(sheet, key, material, instance, own!, source));
                } else {
                    Kept.Remove(key);
                }
            }
        }

        atlases.RemoveAll(atlas => shared.Contains(atlas.Material) ||
                                   atlas.Instance != null && shared.Contains(atlas.Instance));
        var watched = new List<Atlas>();
        foreach (var atlas in atlases) {
            if (!Kept.TryGetValue(atlas.Key, out var picture) || picture.Texture == null || picture.Source != atlas.Source) {
                Kept.Remove(atlas.Key);
                watched.Add(atlas);
                continue;
            }

            if (picture.Handler != handler) {
                watched.Add(atlas);
                continue;
            }

            atlas.Material.mainTexture = picture.Texture;
            if (picture.DressInstance && atlas.Instance != null) {
                atlas.Instance.mainTexture = picture.Texture;
            }
        }

        return watched;
    }

    private static void KeepReplacement(Atlas atlas, MethodInfo handler) {
        if (atlas.Sheet == null || atlas.Material == null || atlas.Material != At(atlas.Sheet.materials, atlas.Key.Index) ||
            atlas.Instance != SeparateInstance(atlas.Sheet, atlas.Key.Index, atlas.Material)) {
            return;
        }

        var replacement = atlas.Material.mainTexture as Texture2D;
        var instanceTexture = atlas.Instance != null ? atlas.Instance.mainTexture : atlas.Own;
        if (replacement == null || replacement == atlas.Own || replacement.name.Length != 0 ||
            (instanceTexture != atlas.Own && instanceTexture != replacement) ||
            ReadSource(atlas.Source.Path) != atlas.Source) {
            return;
        }

        Kept[atlas.Key] = new Picture(replacement, atlas.Source, handler, instanceTexture == replacement);
    }

    private static Material? At(Material[]? materials, int index) =>
        materials != null && index < materials.Length ? materials[index] : null;

    private static Material? SeparateInstance(tk2dSpriteCollectionData sheet, int index, Material? material) {
        var instance = At(sheet.materialInsts, index);
        return instance != null && instance != material ? instance : null;
    }

    private static ArtSource? SourceFor(List<SkinPack> active, AtlasKey key) {
        string? source = null;
        foreach (var pack in active) {
            var path = pack.ArtFile(key.SheetName, key.TextureName);
            if (path == null) {
                continue;
            }

            if (source != null) {
                return null;
            }

            source = path;
        }

        return source == null ? null : ReadSource(source);
    }

    private static ArtSource? ReadSource(string path) {
        try {
            var file = new FileInfo(path);
            return file.Exists ? new ArtSource(path, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) : null;
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private readonly record struct AtlasKey(
        string SheetName, string CollectionGuid, int Index, string TextureName, int Width, int Height, bool HasInstance
    ) {
        public static AtlasKey For(tk2dSpriteCollectionData sheet, int index, Texture own, bool hasInstance) =>
            new(sheet.name, sheet.spriteCollectionGUID, index, own.name, own.width, own.height, hasInstance);
    }

    private readonly record struct ArtSource(string Path, long Length, DateTime Modified, DateTime Created);

    private readonly record struct Picture(Texture2D Texture, ArtSource Source, MethodInfo Handler, bool DressInstance);

    private readonly record struct Atlas(
        tk2dSpriteCollectionData Sheet, AtlasKey Key, Material Material, Material? Instance, Texture Own, ArtSource Source
    );
}
