using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The copies that show what other players do: their slashes, strikes, silk skills, binds, tools and the rest are
/// copies of the local hero's own objects, or of the game's own, as the game has each of those once. A copy drew from
/// the same sheets of sprites as its original, so it showed in the local player's skin and cloak colour (the user,
/// 10-23). Each copy is now dressed as the character of the player it shows, before anything on it wakes: it draws from
/// that character's own copies of the sheets, which wear what that player wears, as the character itself does. Before
/// anything wakes, as Player Color decides once for each object, the first time it is drawn, whether it is the local
/// player's to colour.
/// </summary>
internal static class HeroCopies {
    /// <summary>
    /// Dresses a copy that is still switched off as the character of another player: the character, and the copy (see
    /// <see cref="Game.Client.PlayerManager.DressHeroCopy"/>).
    /// </summary>
    internal static Action<GameObject, GameObject>? Dress;

    /// <summary>
    /// The character of another player that a part of the world belongs to, or null for none (see
    /// <see cref="Game.Client.PlayerManager.CharacterOf"/>).
    /// </summary>
    internal static Func<Transform, GameObject?>? CharacterOf;

    /// <summary>
    /// Where copies are made, switched off, so that nothing on them wakes before they are dressed.
    /// </summary>
    private static GameObject? _holder;

    /// <summary>
    /// The parts of the local hero as the game made them, copied as the hero started and kept switched off, which every
    /// copy of a part of the hero is made from (see <see cref="CleanOriginal"/>). A copy was made from the hero as it
    /// was when the copy was first needed, and is kept on the character and shown again and again, so it showed what
    /// the local player's game had done to the part by then for good: the friend saw none of the user's thread storms
    /// that her game had first copied while she lay in her cocoon, even standing, and saw those that it had copied
    /// while she stood (the user, 12-05).
    /// </summary>
    private static GameObject? _cleanParts;

    /// <summary>
    /// The hero whose parts <see cref="_cleanParts"/> are.
    /// </summary>
    private static HeroController? _cleanPartsOf;

    /// <summary>
    /// Copies the parts of the local hero as it starts, before anything is done with them (see
    /// <see cref="_cleanParts"/>). The game's pool on the hero is left out: what it keeps is made during play, and
    /// nothing is copied from it.
    /// </summary>
    /// <param name="hero">The hero that starts.</param>
    internal static void KeepCleanParts(HeroController hero) {
        if (_cleanPartsOf == hero && _cleanParts != null) {
            return;
        }

        if (_cleanParts != null) {
            Object.Destroy(_cleanParts);
        }

        _cleanParts = new GameObject("Clean Hero Parts");
        _cleanParts.transform.SetParent(Holder(), false);
        _cleanPartsOf = hero;

        var parts = 0;
        foreach (Transform child in hero.transform) {
            if (child.GetComponent<PersonalObjectPool>() != null) {
                continue;
            }

            var part = Object.Instantiate(child.gameObject, _cleanParts.transform, false);
            part.name = child.name;
            parts += part.GetComponentsInChildren<Transform>(true).Length;
        }

        Logger.Info($"[Copies] Kept {parts} parts of the hero as the game made them, which copies are made from");
    }

    /// <summary>
    /// What a copy of an object is made from: for a part of the local hero, the part as the game made it (see
    /// <see cref="_cleanParts"/>), and otherwise the object itself. A part that the hero did not have as it started is
    /// copied as it is now.
    /// </summary>
    /// <param name="original">The object to copy.</param>
    internal static GameObject CleanOriginal(GameObject original) {
        var hero = _cleanPartsOf;
        if (_cleanParts == null || hero == null || original == hero.gameObject ||
            !original.transform.IsChildOf(hero.transform)) {
            return original;
        }

        var steps = new List<Transform>();
        for (var step = original.transform; step != hero.transform; step = step.parent) {
            steps.Add(step);
        }

        Transform? clean = _cleanParts.transform;
        for (var i = steps.Count - 1; i >= 0 && clean != null; i--) {
            clean = SameChild(clean, steps[i]);
        }

        if (clean == null) {
            Logger.Info($"[Copies] '{original.name}' was not on the hero as it started, so it is copied as it is now");
            return original;
        }

        return clean.gameObject;
    }

    /// <summary>
    /// The child of a clean part that a child of the hero's part is: of the children with its name, the one at its place
    /// among those of its own parent.
    /// </summary>
    /// <param name="parent">The clean part.</param>
    /// <param name="child">The child of the hero's part.</param>
    internal static Transform? SameChild(Transform parent, Transform child) {
        var place = 0;
        var siblings = child.parent;
        for (var i = 0; i < siblings.childCount && siblings.GetChild(i) != child; i++) {
            if (siblings.GetChild(i).name == child.name) {
                place++;
            }
        }

        for (var i = 0; i < parent.childCount; i++) {
            var each = parent.GetChild(i);
            if (each.name == child.name && place-- == 0) {
                return each;
            }
        }

        return null;
    }

    /// <summary>
    /// The paths of the parts that the hero was found not to have, each said once in the log.
    /// </summary>
    private static readonly HashSet<string> Missing = [];

    /// <summary>
    /// The copy of a part of the hero on the character of another player, at the same place under it as the part is
    /// under the hero, made the first time from the part as the game made it (see <see cref="_cleanParts"/>), dressed
    /// as the character and switched off. The objects on the way to it are not copied, only their places are, so that
    /// nothing comes along with a part that is not of it. Whoever asks does with a new copy what it needs to show as
    /// theirs does, before switching it on.
    /// </summary>
    /// <param name="character">The character.</param>
    /// <param name="path">The path of the part under the hero, by which the copy is found again.</param>
    /// <param name="made">Whether the copy was made now.</param>
    /// <returns>The copy, or null when the hero has no such part.</returns>
    public static GameObject? PartOn(GameObject character, string path, out bool made) {
        made = false;
        var there = character.transform.Find(path);
        if (there != null) {
            return there.gameObject;
        }

        var original = PartOfTheHero(path);
        if (original == null) {
            if (Missing.Add(path)) {
                Logger.Warn($"[Copies] The hero has no part '{path}' to show on the character of another player");
            }

            return null;
        }

        var copy = Object.Instantiate(original.gameObject, Holder(), false);
        copy.name = original.name;
        copy.SetActive(false);
        Quiet(copy);
        PlayUnseen(copy);
        PutOutLight(copy);
        DressCopy(character, copy);

        // Some parts go by the way the hero faces, and name the local hero for it, which the copy would go by too
        foreach (var flip in copy.GetComponentsInChildren<DeactivateOnParentScaleFlip>(true)) {
            if (flip.parent != null && !flip.parent.IsChildOf(copy.transform)) {
                flip.parent = character.transform;
            }
        }

        foreach (var match in copy.GetComponentsInChildren<MatchXScaleSignOnEnable>(true)) {
            if (match.matchObject != null && !match.matchObject.IsChildOf(copy.transform)) {
                match.matchObject = character.transform;
            }
        }

        copy.transform.SetParent(PlaceOf(character.transform, original, path), false);
        made = true;
        return copy;
    }

    /// <summary>
    /// The name of the light that some parts of the hero and some of what is thrown give in a dark room: the hole that
    /// they make in the dark that the game draws over the view.
    /// </summary>
    private const string LightName = "Vignette Cutout";

    /// <summary>
    /// Takes the light from a copy that goes on the character of another player, around whom the user wanted none in the
    /// dark (09-22). What another player throws keeps its own: it lights the place in the room where it lies.
    /// </summary>
    /// <param name="copy">The copy, before anything on it wakes.</param>
    public static void PutOutLight(GameObject copy) {
        foreach (var part in copy.GetComponentsInChildren<Transform>(true)) {
            if (part != null && part.name == LightName) {
                Object.DestroyImmediate(part.gameObject);
            }
        }
    }

    /// <summary>
    /// Keeps a copy that shows what another player does from shaking the local player's screen, rumbling their
    /// controller, standing their game still for a moment and blooming their view, which are for the player whose it
    /// is, and from showing the rune of the shaman's crest by the local player's crest. The streak of a hit that took
    /// two masks stood the whole game still about 0.08 s, as the hurt player's own streak does in their game, at each
    /// such hit of another player: 21 of 21 in the logs of 12-12, where a hit of one mask stood nothing still (the
    /// user, 12-15).
    ///
    /// The copy is one that was made and not taken from the game's pool, so nothing goes missing from what the local
    /// player's own game shows next: put back into the pool as it ends, it is destroyed, as the pool does not know it.
    /// Its sounds stay, for whoever makes the copy to choose which are heard.
    /// </summary>
    /// <param name="copy">The copy, before anything on it wakes.</param>
    public static void Quiet(GameObject copy) {
        foreach (var freezer in copy.GetComponentsInChildren<FreezeMomentOnEnable>(true)) {
            Object.DestroyImmediate(freezer);
        }

        // Taken out, as one that is switched off still rumbles when a state machine calls it, which looks for it first
        foreach (var vibration in copy.GetComponentsInChildren<VibrationPlayer>(true)) {
            Object.DestroyImmediate(vibration);
        }

        // Switched off rather than taken out: switched off they do nothing, and the animation events that call them
        // still find them
        foreach (var shaker in copy.GetComponentsInChildren<CameraControlAnimationEvents>(true)) {
            shaker.enabled = false;
        }

        foreach (var shaker in copy.GetComponentsInChildren<CameraShakeOnEnable>(true)) {
            shaker.enabled = false;
        }

        // The rune of the shaman's crest switches itself by the local player's crest, and its bloom is drawn over this
        // player's whole view; whoever makes the copy switches the rune by the crest of the player whose it is. From
        // those switched off too: the runes stayed on four copies whose strips skipped them (seen in the review of
        // 12-22)
        copy.GetComponentsInChildren(true, Runes);
        foreach (var rune in Runes) {
            Object.DestroyImmediate(rune);
        }

        Runes.Clear();
        copy.GetComponentsInChildren(true, Parts);
        foreach (var part in Parts) {
            if (part != null && part.name == RuneBloomName) {
                Object.DestroyImmediate(part.gameObject);
            }
        }

        Parts.Clear();
    }

    /// <summary>
    /// The name of the bloom that the rune of the shaman's crest lets out over the view.
    /// </summary>
    private const string RuneBloomName = "Shaman Rune Camera Bloom";

    /// <summary>
    /// The runes and the parts found on a copy, kept from one to the next.
    /// </summary>
    private static readonly List<HeroShamanRuneEffect> Runes = [];
    private static readonly List<Transform> Parts = [];

    /// <summary>
    /// Has the animations of a copy go on while nobody sees it. Many of the game's effects stand still off the screen,
    /// where the hero whose they are never is, but another player's character often is: the copy of one that they set
    /// off there stood still at its start until they came into sight, and played then. Their sawtooth circlet spun as
    /// they came in without having used it there; their charged slashes stand still the same way (the user, 12-22).
    /// </summary>
    /// <param name="copy">The copy, before anything on it wakes.</param>
    public static void PlayUnseen(GameObject copy) {
        foreach (var animator in copy.GetComponentsInChildren<Animator>(true)) {
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }
    }

    /// <summary>
    /// A part of the local hero by its path, as the game made it, or as it is now for one that the hero did not have as
    /// it started (see <see cref="CleanOriginal"/>). A part that the game has taken off the hero for now, as the needle
    /// of a harpoon while it flies, is still found.
    /// </summary>
    internal static Transform? PartOfTheHero(string path) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return null;
        }

        var clean = _cleanParts != null && _cleanPartsOf == hero ? _cleanParts.transform.Find(path) : null;
        if (clean != null) {
            return clean;
        }

        var part = hero.transform.Find(path);
        return part != null ? CleanOriginal(part.gameObject).transform : null;
    }

    /// <summary>
    /// What a copied part goes under on a character: the object at the place of the one that the part is under on the
    /// hero, made empty the first time.
    /// </summary>
    /// <param name="character">The character.</param>
    /// <param name="original">The part of the hero.</param>
    /// <param name="path">The path of the part under the hero.</param>
    private static Transform PlaceOf(Transform character, Transform original, string path) {
        var end = path.LastIndexOf('/');
        if (end < 0) {
            return character;
        }

        var above = path.Substring(0, end);
        var there = character.Find(above);
        if (there != null) {
            return there;
        }

        var from = original.parent;
        var place = new GameObject(from.name).transform;
        place.SetParent(PlaceOf(character, from, above), false);
        place.localPosition = from.localPosition;
        place.localRotation = from.localRotation;
        place.localScale = from.localScale;
        return place;
    }

    /// <summary>
    /// Makes a copy of an object under a part of the world, dressed as the given character of another player, or else
    /// as the one that the part belongs to, and placed under it as <see cref="Object.Instantiate(Object, Transform)"/>
    /// places a copy. A part of the local hero is copied as the game made it (see <see cref="CleanOriginal"/>), and
    /// the copy is quiet (see <see cref="Quiet"/>).
    /// </summary>
    /// <param name="original">The object of the local hero, or the game's own, to copy.</param>
    /// <param name="parent">Where the copy goes.</param>
    /// <param name="character">The character whose it is, for a copy under a part of the room.</param>
    /// <returns>The copy.</returns>
    public static GameObject Make(GameObject original, Transform parent, GameObject? character = null) {
        var copy = Object.Instantiate(CleanOriginal(original), Holder(), false);
        Quiet(copy);
        PlayUnseen(copy);
        var dressedAs = character != null ? character : CharacterOf?.Invoke(parent);
        if (dressedAs != null) {
            DressCopy(dressedAs, copy);
        }

        copy.transform.SetParent(parent, false);
        return copy;
    }

    /// <summary>
    /// Makes a copy of an object for the character of another player that goes into the room by itself, at a place,
    /// dressed as that character, as <see cref="Object.Instantiate(Object, Vector3, Quaternion)"/> places a copy. It
    /// is as its original is: what comes this way is quiet already (see <see cref="Tools.ToolCopies"/>), has nothing to
    /// quiet, or is this game's own of what every game has as its own and is kept whole.
    /// </summary>
    /// <param name="original">The object of the local hero, or the game's own, to copy.</param>
    /// <param name="character">The character of the player whose it is.</param>
    /// <param name="position">Where it goes.</param>
    /// <param name="rotation">How it is turned.</param>
    /// <returns>The copy.</returns>
    public static GameObject Make(GameObject original, GameObject character, Vector3 position, Quaternion rotation) {
        var copy = Object.Instantiate(CleanOriginal(original), position, rotation, Holder());
        PlayUnseen(copy);
        DressCopy(character, copy);

        // Into the room that is loaded, where a copy made without a parent goes, before anything on it wakes
        var switchedOn = copy.activeSelf;
        copy.SetActive(false);
        copy.transform.SetParent(null, true);
        SceneManager.MoveGameObjectToScene(copy, SceneManager.GetActiveScene());
        copy.SetActive(switchedOn);
        return copy;
    }

    /// <summary>
    /// Dresses a copy that is still switched off as the character of another player.
    /// </summary>
    /// <param name="character">The character.</param>
    /// <param name="copy">The copy.</param>
    public static void DressCopy(GameObject character, GameObject copy) {
        try {
            Dress?.Invoke(character, copy);
            Game.Client.Skin.AtlasSlashes.Track(copy, character);
        } catch (Exception e) {
            PartSteps.Tell($"dress '{copy.name}' as the character of another player", e);
        }

        // The embers and their sound of the element of that player's needle, rather than of the local one's
        Tools.ImbuedNail.SetCopyParts(copy, character);
    }

    /// <summary>
    /// The part of a thing that is where a part of its original is, or null when it has none there.
    /// </summary>
    /// <param name="part">The part of the original.</param>
    /// <param name="original">The original.</param>
    /// <param name="thing">The thing that was made of it.</param>
    public static Transform? SamePart(Transform part, Transform original, Transform thing) {
        if (part == original) {
            return thing;
        }

        return SamePart(part.parent, original, thing) is { } parent ? SameChild(parent, part) : null;
    }

    /// <summary>
    /// Makes a copy of one picture, or one particle system, of an object that only shows: without what is under it, and
    /// without all that does something. It plays as it is told to, and not by itself as it comes.
    /// </summary>
    /// <param name="original">The picture.</param>
    /// <returns>The copy, switched off and in the holder.</returns>
    public static GameObject PictureOf(Renderer original) {
        var copy = Object.Instantiate(original.gameObject, Holder(), false);
        copy.name = original.name;
        copy.SetActive(false);
        for (var i = copy.transform.childCount - 1; i >= 0; i--) {
            Object.DestroyImmediate(copy.transform.GetChild(i).gameObject);
        }

        // From the last on, as what needs another part comes after it
        var parts = copy.GetComponents<Component>();
        for (var i = parts.Length - 1; i >= 0; i--) {
            if (parts[i] is not (null or Transform or Renderer or MeshFilter or tk2dBaseSprite or tk2dSpriteAnimator
                or ParticleSystem or Animator)) {
                Object.DestroyImmediate(parts[i]);
            }
        }

        PlayUnseen(copy);
        if (copy.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
            animator.playAutomatically = false;
        }

        if (copy.TryGetComponent<ParticleSystem>(out var particles)) {
            var main = particles.main;
            main.playOnAwake = false;
            main.stopAction = ParticleSystemStopAction.None;
            var emission = particles.emission;
            emission.enabled = true;
        }

        return copy;
    }

    /// <summary>
    /// The holder that copies are made in, switched off and kept from room to room.
    /// </summary>
    private static Transform Holder() {
        if (_holder == null) {
            _holder = new GameObject("Partner Effect Copies");
            _holder.SetActive(false);
            Object.DontDestroyOnLoad(_holder);
        }

        return _holder.transform;
    }
}
