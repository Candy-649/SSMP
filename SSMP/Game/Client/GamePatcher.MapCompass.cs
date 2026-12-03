using System;
using GlobalSettings;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

internal partial class GamePatcher {
    private ILHook? _quickMapCompassHook;
    private ILHook? _wideMapCompassHook;

    private void RegisterMapCompassHooks() {
        _quickMapCompassHook = TryCreateILHook(
            typeof(GameMap), nameof(GameMap.PositionCompassAndCorpse), EnableMapCompass
        );
        _wideMapCompassHook = TryCreateILHook(
            typeof(InventoryWideMap), nameof(InventoryWideMap.UpdatePositions), EnableMapCompass
        );
    }

    private static void EnableMapCompass(ILContext il) {
        var cursor = new ILCursor(il);
        var compass = -1;
        if (!cursor.TryGotoNext(MoveType.After,
                i => i.MatchCall(typeof(Gameplay), "get_CompassTool"),
                i => i.MatchStloc(out compass)) ||
            !cursor.TryGotoNext(MoveType.After,
                i => i.MatchLdloc(compass),
                i => i.MatchCallvirt<ToolBase>("get_IsEquipped"))) {
            throw new InvalidOperationException($"Could not find the compass equipment check in {il.Method.FullName}");
        }

        cursor.Emit(OpCodes.Pop);
        cursor.Emit(OpCodes.Ldc_I4_1);
    }

    private void DeregisterMapCompassHooks() {
        _quickMapCompassHook?.Dispose();
        _quickMapCompassHook = null;
        _wideMapCompassHook?.Dispose();
        _wideMapCompassHook = null;

        if (!HeroController.instance || (Gameplay.CompassTool && Gameplay.CompassTool.IsEquipped)) {
            return;
        }

        foreach (var map in Object.FindObjectsByType<GameMap>(FindObjectsSortMode.None)) {
            if (map.displayingCompass && map.compassIcon) {
                map.displayingCompass = false;
                map.compassIcon.SetActive(false);
            }
        }

        foreach (var map in Object.FindObjectsByType<InventoryWideMap>(FindObjectsSortMode.None)) {
            if (map.compassIcon) {
                map.compassIcon.gameObject.SetActive(false);
            }
        }
    }
}
