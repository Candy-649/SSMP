using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command that takes the names and everything else that is drawn over the room out of sight for a picture, or brings it
/// back (see <see cref="PhotoMode"/>).
/// </summary>
internal class PhotoCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/photo";

    /// <inheritdoc />
    public string[] Aliases => ["/拍照"];

    /// <inheritdoc />
    public string Description => "Hide the names and everything on the screen for a picture, or show them again.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (HeroController.SilentInstance == null) {
            UiManager.InternalChatBox.AddMessage(QuitCommand.NotInAGameMessage);
            return;
        }

        PhotoMode.Toggle();
        if (PhotoMode.IsOn) {
            // Seen only once the player opens the chat again
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "The names and the displays are out of sight. /photo brings them back.",
                "名字和界面都藏起来了，再打一次 /photo 就回来。"
            ));
        }
    }
}
