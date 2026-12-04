using System;
using System.Globalization;
using System.Reflection;
using GlobalEnums;
using TeamCherry.Localization;

namespace SSMP.Game.Client.Save;

internal sealed class QuickSaveLocation(string scene, DateTime savedUtc) {
    private static readonly MethodInfo? FindZone = typeof(GameMap).GetMethod("GetMapZoneFromSceneName",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [typeof(string)], null);
    internal string Scene { get; } = scene;
    internal string UtcTicks => savedUtc.Ticks.ToString(CultureInfo.InvariantCulture);
    private GameMap? _map;
    private int _language = -1;
    private string? _label;

    internal string Label {
        get {
            var map = global::GameManager.UnsafeInstance?.gameMap;
            var language = (int) Language.CurrentLanguage();
            if (_label == null || _map != map || _language != language) {
                _map = map;
                _language = language;
                _label = Area(Scene) + " · " + savedUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            return _label;
        }
    }

    internal static string Area(string scene) {
        var gm = global::GameManager.UnsafeInstance;
        if (gm == null) return scene;
        try {
            var zone = gm.sceneName == scene ? gm.GetCurrentMapZoneEnum() : MapZone.NONE;
            if (zone == MapZone.NONE && gm.gameMap != null &&
                FindZone?.Invoke(gm.gameMap, [scene]) is MapZone mapped) {
                zone = mapped;
            }
            if (zone != MapZone.NONE) {
                var name = global::GameManager.GetFormattedMapZoneStringV2(zone);
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("#", StringComparison.Ordinal)) return name;
            }
        } catch (Exception ex) when (ex is TargetInvocationException or NullReferenceException) { }
        return scene;
    }

    internal static QuickSaveLocation? FromWire(string scene, string ticks) {
        if (scene.Length == 0 || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value < 0 || value > DateTime.MaxValue.Ticks) return null;
        return new QuickSaveLocation(scene, new DateTime(value, DateTimeKind.Utc));
    }
}
