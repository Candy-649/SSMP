using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Util;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Static class that manages loading and storing of action data: which actions are pointed at the player that a
/// creature goes after.
/// </summary>
internal static class ActionRegistry {
    /// <summary>
    /// The file path of the embedded resource file for the action registry.
    /// </summary>
    private const string ActionRegistryFilePath = "SSMP.Resource.action-registry.json";

    /// <summary>
    /// Set of FSM action types that consume an enemy target and should be forced to use the approved multiplayer target.
    /// </summary>
    public static readonly HashSet<string> TargetedFsmActionTypes;

    /// <summary>
    /// Set of FSM action types that look at a player only now and then, among all else they are used for, like finding
    /// the thing nearest to an object or keeping an object in a variable: pointed at the approved multiplayer target
    /// only where they look at a player, and not taken for aiming at one otherwise (see
    /// <see cref="TargetedFsmActionTypes"/>).
    /// </summary>
    public static readonly HashSet<string> TargetedWherePlayerActionTypes;

    static ActionRegistry() {
        var entries = FileUtil.LoadObjectFromEmbeddedJson<List<ActionRegistryEntry>>(ActionRegistryFilePath) ??
                      throw new InvalidDataException("Could not deserialize entries from embedded JSON");

        TargetedFsmActionTypes = new HashSet<string>(
            entries.Where(entry => entry.TargetedFsm).Select(entry => entry.Type)
        );

        TargetedWherePlayerActionTypes = new HashSet<string>(
            entries.Where(entry => entry.TargetedWherePlayer).Select(entry => entry.Type)
        );
    }

    /// <summary>
    /// Whether an FSM action type is pointed at the approved multiplayer target, everywhere or where it looks at a
    /// player (see <see cref="TargetedFsmActionTypes"/> and <see cref="TargetedWherePlayerActionTypes"/>).
    /// </summary>
    /// <param name="typeName">The name of the action type.</param>
    public static bool IsRetargeted(string typeName) {
        return TargetedFsmActionTypes.Contains(typeName) || TargetedWherePlayerActionTypes.Contains(typeName);
    }
}

/// <summary>
/// Class representing a single entry in the action registry that contains the relevant data for an action.
/// </summary>
internal class ActionRegistryEntry {
    /// <summary>
    /// The type of the action.
    /// </summary>
    [JsonProperty("type")]
    public string Type { get; set; }

    /// <summary>
    /// Whether the action is a targeted FSM action.
    /// </summary>
    [JsonProperty("targeted_fsm")]
    public bool TargetedFsm { get; set; }

    /// <summary>
    /// Whether the action is pointed at the approved target only where it looks at a player (see
    /// <see cref="ActionRegistry.TargetedWherePlayerActionTypes"/>).
    /// </summary>
    [JsonProperty("targeted_where_player")]
    public bool TargetedWherePlayer { get; set; }
}
