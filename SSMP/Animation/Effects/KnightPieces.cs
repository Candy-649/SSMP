using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// All that KnightInSilksong shows the Knight with: himself, his slashes, spells and dust, and what he lets out into
/// the room. Every game that runs the mod has loaded the same of it, so each picture, each particle system and each
/// sound that lasts, a piece here, goes over the network as its place among all of them (see <see cref="KnightLook"/>).
/// </summary>
internal static class KnightPieces {
    /// <summary>
    /// The name that the mod loaded the Knight by, whose first piece is his own body.
    /// </summary>
    private const string KnightName = "Knight_0";

    /// <summary>
    /// The layer of what is drawn over the room, like the messages and the charms of the first game.
    /// </summary>
    private const int ScreenLayer = 5;

    /// <summary>
    /// The name of what covers half of the screen as he is hurt at low health, which is for his own player alone, as
    /// that of Hornet is (see <see cref="HeroChildEffects"/>).
    /// </summary>
    private const string LowHealthHitName = "low health hit effect";

    /// <summary>
    /// The sounds of getting about, being hit and picking up money, by the names of what they come from. The others do
    /// not hear those of Hornet either, but her blows and skills alone.
    /// </summary>
    private static readonly HashSet<string> OwnSounds = [
        "FootstepsRun", "FootstepsWalk", "SlugWalk", "Swim", "Jump", "Walljump", "Wallslide", "Dash", "BackDash",
        "Falling", "Landing", "HardLanding", "TakeHit", "Geo Get"
    ];

    /// <summary>
    /// The pieces as the mod loaded them, or null while they were not asked for yet, or in a game without the mod.
    /// </summary>
    private static Component[]? _originals;

    /// <summary>
    /// The place of the first piece of each thing that the mod loaded.
    /// </summary>
    private static readonly Dictionary<GameObject, int> Firsts = new();

    /// <summary>
    /// The place of the Knight's own body among the pieces.
    /// </summary>
    public static int BodyPlace { get; private set; }

    /// <summary>
    /// A number that comes out alike in two games whose versions of the mod have the same pieces in the same places:
    /// the place of a piece, and of a clip of it, says something only between those.
    /// </summary>
    public static uint Edition { get; private set; }

    /// <summary>
    /// The pieces as the mod loaded them, or null in a game without the mod.
    /// </summary>
    public static Component[]? Originals {
        get {
            if (_originals != null || KnightMod.Loaded is not { } loaded) {
                return _originals;
            }

            var names = new List<string>(loaded.Keys);
            names.Sort(StringComparer.Ordinal);
            var pieces = new List<Component>();
            foreach (var name in names) {
                Firsts[loaded[name]] = pieces.Count;
                pieces.AddRange(loaded[name].GetComponentsInChildren<Renderer>(true));
                pieces.AddRange(Array.FindAll(
                    loaded[name].GetComponentsInChildren<AudioSource>(true),
                    sound => sound.clip != null && !OwnSounds.Contains(sound.name)
                ));
            }

            Edition = StableHash.Start;
            foreach (var piece in pieces) {
                Edition = StableHash.Add(StableHash.Add(Edition, piece.name), piece.GetType().Name);
                if (piece.TryGetComponent<tk2dSpriteAnimator>(out var animator) && animator.Library is { } library) {
                    Edition = StableHash.Add(Edition, (uint) library.clips.Length);
                }
            }

            BodyPlace = Firsts[loaded[KnightName]];
            return _originals = pieces.ToArray();
        }
    }

    /// <summary>
    /// What the Knight himself was made of.
    /// </summary>
    public static GameObject KnightOriginal => KnightMod.Loaded![KnightName];

    /// <summary>
    /// The pieces of a thing that the game made of one that the mod loaded, each with its place, without those that are
    /// only for the one whose thing it is; none for a thing that was made of anything else.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="original">What it was made of.</param>
    public static List<(int Place, Component Piece)> Of(GameObject thing, GameObject original) {
        var found = new List<(int, Component)>();
        if (Originals is not { } originals || !Firsts.TryGetValue(original, out var first)) {
            return found;
        }

        for (var place = first; place < originals.Length; place++) {
            var at = originals[place].transform;
            if (at.root != original.transform) {
                break;
            }

            var kind = originals[place] is AudioSource ? typeof(AudioSource) : typeof(Renderer);
            if (!IsForHisPlayerAlone(at) && Counterpart(at, original.transform, thing.transform) is { } part &&
                part.TryGetComponent(kind, out var piece)) {
                found.Add((place, piece));
            }
        }

        return found;
    }

    /// <summary>
    /// Whether a piece is only for the player whose Knight it is of.
    /// </summary>
    private static bool IsForHisPlayerAlone(Transform? part) {
        if (part!.gameObject.layer == ScreenLayer) {
            return true;
        }

        for (; part != null; part = part.parent) {
            if (part.name == LowHealthHitName) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The part of a thing that is where a part of its original is, or null when it has none there.
    /// </summary>
    private static Transform? Counterpart(Transform part, Transform original, Transform thing) {
        if (part == original) {
            return thing;
        }

        return Counterpart(part.parent, original, thing) is { } parent ? HeroCopies.SameChild(parent, part) : null;
    }
}
