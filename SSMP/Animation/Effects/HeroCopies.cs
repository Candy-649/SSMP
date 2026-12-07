using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The copies that show what other players do: their slashes, strikes, silk skills, binds, tools and the rest are
/// copies of the local hero's own objects, or of the game's own, as the game has each of those once. A copy drew from
/// the same sheets of sprites as its original, so it showed in the local player's skin and cloak colour (USER 10-23,
/// "攻击之类的不可以联机另一边也看得到变化嘛"). Each copy is now dressed as the character of the player it shows,
/// before anything on it wakes: it draws from that character's own copies of the sheets, which wear what that player
/// wears, as the character itself does. Before anything wakes, as Player Color decides once for each object, the first
/// time it is drawn, whether it is the local player's to colour.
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
    /// Whether dressing a copy threw, which is only logged once.
    /// </summary>
    private static bool _dressFailed;

    /// <summary>
    /// The parts of the local hero as the game made them, copied as the hero started and kept switched off, which every
    /// copy of a part of the hero is made from (see <see cref="CleanOriginal"/>). A copy was made from the hero as it
    /// was when the copy was first needed, and is kept on the character and shown again and again, so it showed what
    /// the local player's game had done to the part by then for good: the friend saw none of the user's thread storms
    /// that her game had first copied while she lay in her cocoon, even standing, and saw those that it had copied while
    /// she stood (USER 12-05 "灵丝风暴是很明显的一个白圈，但是她那边只有她炸开的，没有环绕在我周围的", "那场两次风暴她都没
    /// 看到", "就是很正常的风暴，她也没看到", "有没有更干净一点的做法").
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
    private static Transform? SameChild(Transform parent, Transform child) {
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
    /// Makes a copy of an object under a part of the world, dressed as the given character of another player, or else
    /// as the one that the part belongs to, and placed under it as <see cref="Object.Instantiate(Object, Transform)"/>
    /// places a copy. For no character, it is a plain copy. A part of the local hero is copied as the game made it (see
    /// <see cref="CleanOriginal"/>).
    /// </summary>
    /// <param name="original">The object of the local hero, or the game's own, to copy.</param>
    /// <param name="parent">Where the copy goes.</param>
    /// <param name="character">The character whose it is, for a copy under a part of the room.</param>
    /// <returns>The copy.</returns>
    public static GameObject Make(GameObject original, Transform parent, GameObject? character = null) {
        var copy = Object.Instantiate(CleanOriginal(original), Holder(), false);
        var dressedAs = character != null ? character : CharacterOf?.Invoke(parent);
        if (dressedAs != null) {
            DressCopy(dressedAs, copy);
        }

        copy.transform.SetParent(parent, false);
        return copy;
    }

    /// <summary>
    /// Makes a copy of an object for the character of another player that goes into the room by itself, at a place,
    /// dressed as that character, as <see cref="Object.Instantiate(Object, Vector3, Quaternion)"/> places a copy.
    /// </summary>
    /// <param name="original">The object of the local hero, or the game's own, to copy.</param>
    /// <param name="character">The character of the player whose it is.</param>
    /// <param name="position">Where it goes.</param>
    /// <param name="rotation">How it is turned.</param>
    /// <returns>The copy.</returns>
    public static GameObject Make(GameObject original, GameObject character, Vector3 position, Quaternion rotation) {
        var copy = Object.Instantiate(CleanOriginal(original), position, rotation, Holder());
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
            if (!_dressFailed) {
                _dressFailed = true;
                Logger.Error($"Could not dress '{copy.name}' as the character of another player:\n{e}");
            }
        }

        // The embers and their sound of the element of that player's needle, rather than of the local one's
        Tools.ImbuedNail.SetCopyParts(copy, character);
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
