using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The game out at sea in a checked two-player save, which no player starts alone. The character who runs it asks
/// whether to play it, and a yes takes the player to a room of its own for a round. Like the start of a race, that yes
/// is held until the partner has said yes to the character too, and then both set out; answering no takes it back.
///
/// The other games that each player plays on their own (see <see cref="MinigameCoop"/>), those of the festival and the
/// contest of throwing pins, each player starts as they like. They were held like this one, so that a player who had
/// won all there was to win still had to say yes each time that their partner wanted another round (the user, 12-28).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// A prompt that starts the game out at sea, which both players set out for together. Like a race, both of them say
    /// yes at their own prompt.
    /// </summary>
    private const string WishConfirmSeaGame = "seagame";

    /// <summary>
    /// The room that the character who runs the game takes a player to for a round of it, which the game begins to load
    /// as they say yes. Nothing else goes there.
    /// </summary>
    private const string SeaGameScene = "Bay_Open_Sea";

    /// <summary>
    /// Whether a prompt is the character of the game out at sea asking whether to play, and the box on screen is the
    /// one it opens.
    /// </summary>
    private static bool IsSeaGamePrompt(YesNoAction action, YesNoBox box) {
        return box is DialogueYesNoBox && action.Fsm is { } fsm &&
               fsm.States.Any(
                   state => state.Actions.Any(each => each is StartPreloadingScene { SceneName.Value: SeaGameScene })
               );
    }

    /// <summary>
    /// What to ask the partner about starting the game out at sea, which its character stands for.
    /// </summary>
    private static CoopSaveUpdate CreateSeaGameConfirm(YesNoAction action, ref string what) {
        var keeper = action.Fsm.GameObject;
        what = $"starting the game of '{keeper.name}'";
        var update = CreateConfirm(WishConfirmSeaGame);
        update.WishNames.Add(keeper.scene.name + "/" + ScenePath.Get(keeper.transform));
        return update;
    }
}
