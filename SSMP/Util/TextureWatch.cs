using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Writes down in the log which textures the game holds more of than before, once it has taken a good deal more memory:
/// on the evening of 12-01 it had taken 17.3 GB of a computer with 16 as it died for a texture that it found no room
/// for (USER "第44场我死机了", "占这么多听起来并不正常"). The textures are counted only then, as the room that comes in is
/// about to be shown, and not at every change of room.
/// </summary>
internal static class TextureWatch {
    /// <summary>
    /// How much more memory, in MB, the game has taken than at the last count for the textures to be counted again.
    /// </summary>
    private const long GrowthToCount = 300;

    /// <summary>
    /// How many of the textures are named.
    /// </summary>
    private const int Named = 12;

    /// <summary>
    /// The memory that the game had taken at the last count, in MB, or -1 before the first.
    /// </summary>
    private static long _takenAtLast = -1;

    /// <summary>
    /// The textures of the last count, by name, size and kind.
    /// </summary>
    private static Dictionary<string, (int Count, long Bytes)> _last = new();

    /// <summary>
    /// Counts the textures if the game has taken a good deal more memory than at the last count, at the first change of
    /// room too.
    /// </summary>
    /// <param name="taken">The memory that the game has taken, in MB, or -1 if that can't be known.</param>
    public static void OnRoomLoaded(long taken) {
        if (taken < 0 || _takenAtLast >= 0 && taken - _takenAtLast < GrowthToCount) {
            return;
        }

        var now = new Dictionary<string, (int Count, long Bytes)>();
        foreach (var texture in Resources.FindObjectsOfTypeAll<Texture>()) {
            var name = $"'{texture.name}' {texture.width}x{texture.height} {texture.graphicsFormat}" +
                       (texture is RenderTexture ? " drawn into" : "") + (texture.isReadable ? " kept twice" : "");
            now.TryGetValue(name, out var had);
            now[name] = (had.Count + 1, had.Bytes + SizeOf(texture));
        }

        var more = now
            .Select(pair => (Name: pair.Key, pair.Value.Count, Bytes: pair.Value.Bytes -
                (_last.TryGetValue(pair.Key, out var had) ? had.Bytes : 0)))
            .Where(each => each.Bytes > 0)
            .OrderByDescending(each => each.Bytes)
            .ToList();
        Logger.Info(
            $"[Load] The game has taken {taken} MB" + (_takenAtLast >= 0 ? $", {_takenAtLast} MB at the last count" : "") +
            $": {now.Values.Sum(each => each.Count)} textures of {Mb(now.Values.Sum(each => each.Bytes))} MB, " +
            $"{Resources.FindObjectsOfTypeAll<Mesh>().Length} meshes, " +
            $"{Resources.FindObjectsOfTypeAll<AudioClip>().Length} sounds; {more.Count} kinds of textures of which it " +
            $"holds more, {Mb(more.Sum(each => each.Bytes))} MB: " + string.Join(
                ", ", more.Take(Named).Select(each => $"{each.Name} x{each.Count} +{Mb(each.Bytes)} MB")
            )
        );
        _takenAtLast = taken;
        _last = now;

        static string Mb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0");
    }

    /// <summary>
    /// About how much memory a texture takes, in bytes.
    /// </summary>
    private static long SizeOf(Texture texture) {
        var size = (long) GraphicsFormatUtility.GetBlockSize(texture.graphicsFormat) * texture.width * texture.height /
                   System.Math.Max(
                       GraphicsFormatUtility.GetBlockWidth(texture.graphicsFormat) *
                       GraphicsFormatUtility.GetBlockHeight(texture.graphicsFormat), 1
                   );
        if (texture.mipmapCount > 1) {
            size += size / 3;
        }

        return texture switch {
            RenderTexture { depth: > 0 } drawn => (size + 4L * drawn.width * drawn.height) * drawn.antiAliasing,
            RenderTexture drawn => size * drawn.antiAliasing,
            Texture2DArray array => size * array.depth,
            Cubemap => size * 6,
            _ => texture.isReadable ? size * 2 : size
        };
    }
}
