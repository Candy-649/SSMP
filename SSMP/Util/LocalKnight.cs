using System;
using System.Reflection;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// The Knight of the local player while they play him with KnightInSilksong (see <see cref="KnightMod"/>). That mod has
/// him as an object of his own, with the code of the hero of the first game, and brings the switched-off Hornet along
/// to where he is every frame. Read by the names that mod gives things, as this mod runs without it as well.
/// </summary>
internal static class LocalKnight {
    /// <summary>
    /// The name of his code, with that of the file it is in.
    /// </summary>
    private const string ControllerName = "Knight.HeroController, Knight";

    /// <summary>
    /// His code, or null in a game without that mod.
    /// </summary>
    public static readonly Type? ControllerType = KnightMod.IsLoaded ? Type.GetType(ControllerName) : null;

    /// <summary>
    /// The member of his code that says who he is.
    /// </summary>
    private static readonly PropertyInfo? InstanceProperty = ControllerType?.GetProperty("UnsafeInstance");

    /// <summary>
    /// His object, or null while the local player plays Hornet.
    /// </summary>
    public static GameObject? Body =>
        InstanceProperty?.GetValue(null) is MonoBehaviour knight && knight != null && knight.isActiveAndEnabled
            ? knight.gameObject
            : null;

    /// <summary>
    /// The object that the local player is seen as: his while they play him, and Hornet's otherwise.
    /// </summary>
    /// <param name="hero">Hornet.</param>
    public static GameObject BodyOf(HeroController hero) => Body is { } knight ? knight : hero.gameObject;

    /// <summary>
    /// Whether something is the character of the local player or a part of it: Hornet, or, beside her, the Knight while
    /// they play him. Not by the topmost object above both: a player riding a lift sits under the lift, and so does
    /// what is in the room on it.
    /// </summary>
    public static bool IsPlayerPart(Transform part) {
        return HeroController.SilentInstance is { } hero && part.IsChildOf(hero.transform) ||
               Body is { } knight && part.IsChildOf(knight.transform);
    }
}
