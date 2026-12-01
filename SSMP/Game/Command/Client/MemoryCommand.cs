using System;
using HutongGames.PlayMaker.Actions;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client;
using SSMP.Game.Client.Save;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command for a player who missed the memory that the boss of a room sends the players to once it is beaten, like one
/// who lay in their cocoon while their teammate finished the boss. It takes them into it from the room.
/// </summary>
internal class MemoryCommand : IClientCommand, ICommandWithDescription {
    /// <summary>
    /// The prefix of the names of the memory scenes that some bosses send the player to once they are defeated.
    /// </summary>
    private const string MemorySceneNamePrefix = "Memory";

    /// <inheritdoc />
    public string Trigger => "/memory";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Go into the memory of the boss of this room, if your save has it beaten.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (!GoIntoMemoryOfBeatenBoss()) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "There is no memory here of a boss you have beaten, or you can't go anywhere right now.",
                "这里没有你打败过的首领的记忆，或者你现在没法离开。"
            ));
        }
    }

    /// <summary>
    /// Takes the local player into the memory that the boss of the room sends the player to once it is beaten, if
    /// their save has it beaten: a player who could not go along when it fell, like one lying in their cocoon, never
    /// saw it. The FSM of such a boss both writes the record of its defeat and sends the player into its memory.
    /// </summary>
    /// <returns>Whether the player was taken into a memory.</returns>
    private static bool GoIntoMemoryOfBeatenBoss() {
        var beaten = CoopSave.GetDefeatRecords();
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            BeginSceneTransition? memory = null;
            var isBeaten = false;
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    switch (action) {
                        case BeginSceneTransition transition when transition.sceneName.Value?.StartsWith(
                            MemorySceneNamePrefix, StringComparison.OrdinalIgnoreCase
                        ) == true:
                            memory = transition;
                            break;
                        case HutongGames.PlayMaker.Actions.SetPlayerDataBool record
                            when record.value.Value && beaten.Contains(record.boolName.Value):
                            isBeaten = true;
                            break;
                    }
                }
            }

            if (memory != null && isBeaten) {
                var went = GoIntoMemory(memory);
                Logger.Info(
                    $"{(went ? "Taking" : "Not taking")} the local player into memory scene " +
                    $"'{memory.sceneName.Value}' of a boss their save has beaten"
                );
                return went;
            }
        }

        return false;
    }

    /// <summary>
    /// Sends the local player into the memory of a boss the way the boss does, unless they can't be sent anywhere (see
    /// <see cref="IsLocalPlayerFree"/>).
    /// </summary>
    /// <param name="action">The action of the boss that sends the player into its memory.</param>
    /// <returns>Whether the player was sent.</returns>
    private static bool GoIntoMemory(BeginSceneTransition action) {
        if (!IsLocalPlayerFree()) {
            return false;
        }

        action.OnEnter();
        return true;
    }

    /// <summary>
    /// Whether the local player can be taken into what a boss does with the player once it falls: not dying, lying
    /// down waiting to be pulled up or already changing scenes.
    /// </summary>
    private static bool IsLocalPlayerFree() {
        var heroController = HeroController.instance;
        var gameManager = global::GameManager.instance;
        return heroController != null && gameManager != null && !heroController.cState.dead &&
               !PlayerTargetRegistry.IsPlayerDown(heroController.gameObject) && !gameManager.IsInSceneTransition;
    }
}
