using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command that saves and goes back to the main menu from wherever the player is, as the quit of the pause menu does,
/// for a player whom the game holds where the pause menu does not open (see <see cref="UiManager.QuitToMainMenu"/>).
/// </summary>
internal class QuitCommand : IClientCommand, ICommandWithDescription {
    /// <summary>
    /// The UI manager, which goes back to the main menu.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The message for a player who has no save loaded.
    /// </summary>
    private static string NotInAGameMessage => Lang.Pick(
        "You are not in a save.",
        "你现在不在存档里。"
    );

    /// <summary>
    /// The message for a player on their way back.
    /// </summary>
    private static string QuittingMessage => Lang.Pick(
        "Saving and going back to the main menu.",
        "正在保存，回主菜单。"
    );

    public QuitCommand(UiManager uiManager) {
        _uiManager = uiManager;
    }

    /// <inheritdoc />
    public string Trigger => "/quit";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Save and go back to the main menu from wherever you are, as the pause menu's quit does.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        UiManager.InternalChatBox.AddMessage(_uiManager.QuitToMainMenu() ? QuittingMessage : NotInAGameMessage);
    }
}
