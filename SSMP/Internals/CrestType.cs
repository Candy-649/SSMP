using System;

namespace SSMP.Internals;

/// <summary>
/// Enumeration of Crest types.
/// </summary>
public enum CrestType : byte {
    /// <summary>The starting crest, known to the game as "Hunter".</summary>
    Hunter = 0,

    /// <summary>The second form of the starting crest, known to the game as "Hunter_v2".</summary>
    HunterV2,

    /// <summary>The third form of the starting crest, known to the game as "Hunter_v3".</summary>
    HunterV3,

    /// <summary>Known to the game as "Reaper".</summary>
    Reaper,

    /// <summary>Known to the game as "Wanderer".</summary>
    Wanderer,

    /// <summary>Known to the game as "Warrior", which is not what it is called here.</summary>
    Beast,

    /// <summary>Known to the game as "Witch".</summary>
    Witch,

    /// <summary>Known to the game as "Toolmaster", which is not what it is called here.</summary>
    Architect,

    /// <summary>Known to the game as "Spell", which is not what it is called here.</summary>
    Shaman,

    /// <summary>Known to the game as "Cursed".</summary>
    Cursed,

    /// <summary>Known to the game as "Cloakless".</summary>
    Cloakless,

    /// <summary>Known to the game as "Seafarer".</summary>
    Seafarer,

    /// <summary>The second form of that crest, known to the game as "Seafarer_v2".</summary>
    SeafarerV2
}

/// <summary>
/// Extension methods for the CrestType enumeration to go from internal name to enum and vice versa.
/// </summary>
public static class CrestTypeExt {
    /// <summary>
    /// Get the internal crest ID from the crest type.
    /// </summary>
    /// <param name="crestType">The crest type.</param>
    /// <returns>The internal crest ID as a string as used in Silksong's code.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the given crest type does not have an associated
    /// internal name.</exception>
    public static string ToInternal(this CrestType crestType) {
        switch (crestType) {
            case CrestType.Hunter:
                return "Hunter";
            case CrestType.HunterV2:
                return "Hunter_v2";
            case CrestType.HunterV3:
                return "Hunter_v3";
            case CrestType.Reaper:
                return "Reaper";
            case CrestType.Wanderer:
                return "Wanderer";
            case CrestType.Beast:
                return "Warrior";
            case CrestType.Witch:
                return "Witch";
            case CrestType.Architect:
                return "Toolmaster";
            case CrestType.Shaman:
                return "Spell";
            case CrestType.Cursed:
                return "Cursed";
            case CrestType.Cloakless:
                return "Cloakless";
            case CrestType.Seafarer:
                return "Seafarer";
            case CrestType.SeafarerV2:
                return "Seafarer_v2";
            default:
                throw new InvalidOperationException("Supplied CrestType does not exist!");
        }
    }

    /// <summary>
    /// Get the crest type from the given internal name.
    /// </summary>
    /// <param name="crestId">The internal crest ID as a string.</param>
    /// <returns>The corresponding crest type.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the given crest ID does not have an associated crest
    /// type.</exception>
    public static CrestType FromInternal(string crestId) {
        switch (crestId) {
            case "Hunter":
                return CrestType.Hunter;
            case "Hunter_v2":
                return CrestType.HunterV2;
            case "Hunter_v3":
                return CrestType.HunterV3;
            case "Reaper":
                return CrestType.Reaper;
            case "Wanderer":
                return CrestType.Wanderer;
            case "Warrior":
                return CrestType.Beast;
            case "Witch":
                return CrestType.Witch;
            case "Toolmaster":
                return CrestType.Architect;
            case "Spell":
                return CrestType.Shaman;
            case "Cursed":
                return CrestType.Cursed;
            case "Cloakless":
                return CrestType.Cloakless;
            case "Seafarer":
                return CrestType.Seafarer;
            case "Seafarer_v2":
                return CrestType.SeafarerV2;
            default:
                throw new InvalidOperationException($"Supplied crestType (\"{crestId}\") does not exist!");
        }
    }

    /// <summary>
    /// Check whether the crest type is a form of the Hunter crest. For example, one of the upgraded Hunter crest
    /// types.
    /// </summary>
    /// <param name="crestType">The crest type.</param>
    /// <returns>True if the crest type is a Hunter crest, otherwise false.</returns>
    public static bool IsHunter(this CrestType crestType) {
        return crestType is CrestType.Hunter or CrestType.HunterV2 or CrestType.HunterV3;
    }

    /// <summary>
    /// Check whether the crest type is a form of the Seafarer crest, whose two forms slash and heal alike.
    /// </summary>
    /// <param name="crestType">The crest type.</param>
    /// <returns>True if the crest type is a Seafarer crest, otherwise false.</returns>
    public static bool IsSeafarer(this CrestType crestType) {
        return crestType is CrestType.Seafarer or CrestType.SeafarerV2;
    }
}
