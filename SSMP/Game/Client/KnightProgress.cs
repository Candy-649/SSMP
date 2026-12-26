using System;
using System.Reflection;
using BepInEx.Configuration;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Whether the Knight of a player gets what he can do bit by bit, as that player's Hornet gets hers, or has all of it
/// from the start. KnightInSilksong has that as a switch of each save, which it reads as the save loads. In a room that
/// asks every game for that mod, the host chooses it for everyone as they open the room (see
/// <see cref="IServerSettings.KnightByProgress"/>; the user, 12-26). What he has in a save is from the switch as it
/// was, so where the room has it the other way he starts anew there, by the steps with which that mod starts him in a
/// new save.
/// </summary>
internal sealed class KnightProgress(IServerSettings serverSettings) {
    /// <summary>
    /// What that mod keeps of him in a save, or null in a game without the mod.
    /// </summary>
    private static readonly Type? SaveType = KnightMod.IsLoaded ? Type.GetType("SlotData, KIS") : null;

    /// <summary>
    /// The binding flags of the members of <see cref="SaveType"/>.
    /// </summary>
    private const BindingFlags AnyFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                          BindingFlags.NonPublic;

    /// <summary>
    /// The hook on the loading of what that mod keeps of him.
    /// </summary>
    private readonly HookSet _hooks = new();

    /// <summary>
    /// Registers the hook, in a game that runs the mod.
    /// </summary>
    public void RegisterHooks() {
        if (SaveType != null) {
            _hooks.Add(SaveType, "LoadSave", new Action<Action<object>, object>(OnLoadSave));
        }
    }

    /// <summary>
    /// Takes the hook off again.
    /// </summary>
    public void DeregisterHooks() {
        _hooks.TakeOff();
    }

    /// <summary>
    /// Hook for that mod loading what it keeps of him in a save, before which its switch goes as the room has it.
    /// </summary>
    private void OnLoadSave(Action<object> orig, object self) {
        if (serverSettings.RequireKnightMod) {
            PartSteps.Run("have the Knight of the save as the room has him", () => HaveAsInRoom(self));
        }

        orig(self);
    }

    /// <summary>
    /// Has the switch of a save as the room has it, where he starts anew if it was the other way.
    /// </summary>
    /// <param name="save">What that mod keeps of him in the save.</param>
    private void HaveAsInRoom(object save) {
        var byProgress = serverSettings.KnightByProgress;
        var ofSave = (ConfigEntry<bool>) SaveType!.GetField("sync", AnyFlags)!.GetValue(save);
        if (ofSave.Value == byProgress) {
            return;
        }

        var slot = SaveType.GetField("slot", AnyFlags)!.GetValue(save);
        SaveType.GetMethod("CreateSave", AnyFlags)!.Invoke(null, [slot, byProgress]);
        ofSave.Value = byProgress;
        Logger.Info(
            $"The Knight starts anew in save slot {slot}: in this room he " +
            (byProgress ? "gets what he can do as Hornet gets hers" : "has all that he can do from the start")
        );
    }
}
