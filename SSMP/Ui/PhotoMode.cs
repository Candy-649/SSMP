using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Ui;

/// <summary>
/// The room with nothing drawn over it, for a picture of it: from one "/photo" in the chat to the next, or until the
/// player goes back to the main menu. Out of sight then are the names over the heads of the players, the outline of the
/// own hero, the bars and numbers of creatures, the lines and the chat of this mod, and the game's own display of
/// health, silk and tools. The chat shows while the player types into it, as the way back goes through it. What the
/// game says or asks in a box of its own stays, and so do its menus.
/// </summary>
internal static class PhotoMode {
    /// <summary>
    /// The choice of the game's settings that has its display switched off.
    /// </summary>
    private const int DisplayOffSetting = 2;

    /// <summary>
    /// Whether it is on.
    /// </summary>
    public static bool IsOn { get; private set; }

    /// <summary>
    /// Switches it on, or off again.
    /// </summary>
    public static void Toggle() {
        if (IsOn) {
            End();
            HudGlobalHide.IsHidden = GameManager.instance.gameSettings.hudScaleSetting == DisplayOffSetting;
            return;
        }

        IsOn = true;
        MonoBehaviourUtil.Instance.OnUpdateEvent += KeepOutOfSight;
        Logger.Info("[Photo] The names and the displays are out of sight");
    }

    private static void End() {
        IsOn = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= KeepOutOfSight;
        ShowModCanvas(true);
        Logger.Info("[Photo] The names and the displays are back");
    }

    /// <summary>
    /// Keeps the lines and the chat of this mod and the game's own display out of sight. The bars, the names and the
    /// outline ask for it themselves.
    /// </summary>
    private static void KeepOutOfSight() {
        if (HeroController.SilentInstance == null) {
            // Back in the main menu, where the game has made its display anew by its settings
            End();
            return;
        }

        ShowModCanvas(UiManager.InternalChatBox.IsOpen);

        // The game forgets it as all of its display is switched off, as for a film
        if (!HudGlobalHide.IsHidden) {
            HudGlobalHide.IsHidden = true;
        }
    }

    private static void ShowModCanvas(bool isShown) {
        UiManager.UiGameObject!.GetComponent<Canvas>().enabled = isShown;
    }
}
