using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The Knight, whom a player plays with KnightInSilksong, jumps out of the submarine at the flying ships as he does
/// everywhere else. The game has the hero jump out of its hatch there by a machine of that room, and at every other
/// place by one of the submarine, the only one that KnightInSilksong hands him to (its SubArrival). At the ships the
/// machine threw out Hornet, whom nobody sees while he is played and who is brought to where he is every frame, while
/// he fell out of the room, was put back into the hatch and stayed in the submarine, out of sight behind its hull (a
/// test game, 12-25; the user). The machine of the ships moves him now as that mod has the other one do: he is held in
/// the hatch, unseen, until it opens, and thrown out onto the deck.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The scene of the flying ships, and the object there whose machine has the hero come out of the submarine.
    /// </summary>
    private const string ShipsScene = "Bay_Armada", ShipsArrivalName = "Armada Scene State Control";

    /// <summary>
    /// The states of that machine that put the hero into the hatch, and that throw them out of it.
    /// </summary>
    private const string InHatchState = "Position", ThrownOutState = "Hero Fling Out";

    /// <summary>
    /// Has the machine of the flying ships, as their room is entered, move the one whom the local player plays by the
    /// time they come out of the submarine.
    /// </summary>
    private static void OnKnightArrivalSceneChanged(Scene oldScene, Scene newScene) {
        if (newScene.name != ShipsScene || LocalKnight.ControllerType == null) {
            return;
        }

        var machine = ScenePath.Find(ShipsArrivalName, ShipsScene)!.GetComponent<PlayMakerFSM>();
        var played = new FsmGameObject();
        MoveInsteadOfHornet(machine, played);

        Rigidbody2D? held = null;
        var constraints = RigidbodyConstraints2D.None;
        machine.InsertMethod(InHatchState, 0, () => {
            played.Value = LocalKnight.BodyOf(HeroController.instance);
            if (LocalKnight.Body is not { } knight) {
                return;
            }

            // His own code gives him his weight back as he has entered the room, with the hatch still closed
            held = knight.GetComponent<Rigidbody2D>();
            constraints = held.constraints;
            held.constraints = RigidbodyConstraints2D.FreezeAll;
            Logger.Info("[Submarine] The Knight is in the hatch at the flying ships, and comes out as it opens");
        });
        machine.InsertMethod(ThrownOutState, 0, () => {
            // Let go even if the player went over to Hornet in the hatch meanwhile, for when they come back to him
            if (held != null) {
                held.constraints = constraints;
                held.GetComponent<MeshRenderer>().enabled = true;
            }

            played.Value = LocalKnight.BodyOf(HeroController.instance);
            if (LocalKnight.Body is { } knight) {
                // His code would stop him in the air for a player who presses nothing, and shows him flying and landing
                knight.SendMessage("IgnoreInput");
                knight.SendMessage("StartAnimationControl");
            }
        });
    }

    /// <summary>
    /// Hands another body than Hornet's to all that a machine does to the body of the hero itself. What it asks of the
    /// hero's code stays with Hornet's, which KnightInSilksong passes on to the Knight's.
    /// </summary>
    private static void MoveInsteadOfHornet(PlayMakerFSM machine, FsmGameObject body) {
        var hornet = machine.FsmVariables.GetFsmGameObject("Hero");
        foreach (var state in machine.FsmStates) {
            foreach (var action in state.Actions) {
                var target = action switch {
                    SetMeshRenderer shown => shown.gameObject,
                    SetCollider solid => solid.gameObject,
                    SetColliderV2 solid => solid.Target,
                    SetVelocity2d thrown => thrown.gameObject,
                    GetVelocity2d flying => flying.gameObject,
                    CalculateProjectileVelocity aimed => aimed.Target,
                    CheckIsCharacterGrounded landed => landed.Target,
                    _ => null
                };
                if (target?.GameObject == hornet) {
                    target.GameObject = body;
                }
            }
        }
    }
}
