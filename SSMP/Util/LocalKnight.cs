using System;
using System.Reflection;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// The Knight of the local player while they play him with KnightInSilksong (see <see cref="KnightMod"/>). That mod has
/// him as an object of his own, with the code of the hero of the first game, and brings the switched-off Hornet along
/// to where he is every frame, so moving the player means moving him. Read by the names that mod gives things, as this
/// mod runs without it as well.
/// </summary>
internal static class LocalKnight {
    /// <summary>
    /// The name of his code, with that of the file it is in.
    /// </summary>
    private const string ControllerName = "Knight.HeroController, Knight";

    /// <summary>
    /// What <c>SetDamageMode</c> of his code takes for one who is hurt as usual, and for one whom nothing hurts.
    /// </summary>
    private const int HurtAsUsual = 0, HurtByNothing = 2;

    /// <summary>
    /// His code, or null in a game without that mod.
    /// </summary>
    public static readonly Type? ControllerType = KnightMod.IsLoaded ? Type.GetType(ControllerName) : null;

    /// <summary>
    /// The members of his code that are used here.
    /// </summary>
    private static readonly PropertyInfo? InstanceProperty = ControllerType?.GetProperty("UnsafeInstance");
    private static readonly FieldInfo? NoControlField = ControllerType?.GetField("controlReqlinquished");
    private static readonly MethodInfo? SetDamageModeMethod =
        ControllerType?.GetMethod("SetDamageMode", [typeof(int)]);
    private static readonly MethodInfo? FaceRightMethod = ControllerType?.GetMethod("FaceRight");
    private static readonly MethodInfo? FaceLeftMethod = ControllerType?.GetMethod("FaceLeft");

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
    /// Whether the player steers him, rather than a scene, a talk, a bench or a death having him.
    /// </summary>
    public static bool IsSteered =>
        Body != null && NoControlField?.GetValue(InstanceProperty!.GetValue(null)) is false;

    /// <summary>
    /// Has nothing hurt him, or things hurt him as usual again.
    /// </summary>
    public static void SetSafe(bool safe) {
        SetDamageModeMethod?.Invoke(InstanceProperty!.GetValue(null), [safe ? HurtByNothing : HurtAsUsual]);
    }

    /// <summary>
    /// Turns him to the right or to the left.
    /// </summary>
    public static void Face(bool right) {
        (right ? FaceRightMethod : FaceLeftMethod)?.Invoke(InstanceProperty!.GetValue(null), null);
    }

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
