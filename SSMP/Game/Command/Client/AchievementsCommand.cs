using SSMP.Game.Client.Save;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command that gives the player the achievements of what their save has done already and they don't have, like that of
/// a wish that a teammate handed in.
/// </summary>
internal class AchievementsCommand : IClientCommand, ICommandWithDescription {
    /// <summary>
    /// The saves, which know what is done.
    /// </summary>
    private readonly CoopSave _coopSave;

    public AchievementsCommand(CoopSave coopSave) {
        _coopSave = coopSave;
    }

    /// <inheritdoc />
    public string Trigger => "/achievements";

    /// <inheritdoc />
    public string[] Aliases => ["/成就"];

    /// <inheritdoc />
    public string Description => "Get the achievements that you missed for what your save has done, like wishes.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        _coopSave.GiveMissedAchievements();
    }
}
