using System;
using System.Linq;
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
    private static readonly FieldInfo? StatesField = ControllerType?.GetField("cState");
    private static readonly FieldInfo[] TakenStates = [
        .. new[] { "dead", "hazardDeath", "hazardRespawning", "transitioning" }
            .Select(name => StatesField?.FieldType.GetField(name)).OfType<FieldInfo>()
    ];

    /// <summary>
    /// The one that takes the kind of damage by name, as the one that takes a number leaves out what keeps him whole
    /// while he still blinks from a hit.
    /// </summary>
    private static readonly MethodInfo? SetDamageModeMethod = ControllerType?.GetMethods()
        .First(method => method.Name == "SetDamageMode" && method.GetParameters()[0].ParameterType.IsEnum);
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
    /// Whether the player steers him, rather than a scene, a talk, a bench, a death or the way to another room having
    /// him.
    /// </summary>
    public static bool IsSteered =>
        Body != null && NoControlField?.GetValue(InstanceProperty!.GetValue(null)) is false && !IsTakenByGame;

    /// <summary>
    /// Whether the player plays him and the game has him to itself: in a death, a hazard or on the way to another room,
    /// none of which takes his control as a scene does.
    /// </summary>
    public static bool IsTakenByGame =>
        Body != null && StatesField!.GetValue(InstanceProperty!.GetValue(null)) is { } states &&
        TakenStates.Any(state => state.GetValue(states) is true);

    /// <summary>
    /// Has nothing hurt him, or things hurt him as usual again.
    /// </summary>
    public static void SetSafe(bool safe) {
        SetDamageModeMethod?.Invoke(
            InstanceProperty!.GetValue(null),
            [Enum.ToObject(SetDamageModeMethod.GetParameters()[0].ParameterType, safe ? HurtByNothing : HurtAsUsual)]
        );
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
