using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The scene that a machine of the room plays as a creature catches a player, like that of the boss that takes a player
/// off the screen (see EntityRegistryEntry.CatchScene). Every game plays it, whoever is caught (USER 12-14 "都切过去看"),
/// the way every game plays the catch of the boss at the end of the second act, whomever its strands caught (USER 12-14
/// "为啥不像丝母的丝线抓到人那样做，明明有现成的办法"), and it hurts only the player caught (USER 11-09
/// "至于扣不扣血看本机先前的判定"). It is as long whatever that player does, so each game plays all of it by itself, and the
/// creature, which stands aside meanwhile, goes on in each as the scene there lets go: no game waits for that of the
/// player caught, who may have left by then. Before, the scene played in the game of the player caught alone, which led
/// the creature through it as through a grab that the player struggles out of.
///
/// In the game of the player caught, the machine plays it as the game has it. In any other, it starts as the creature
/// goes into the catch there (see <see cref="ShowCatchScene"/>), its effect at the figure of the player caught. While
/// that effect plays, in the room still, this game's player stays free. As the scene takes the screen after it, their
/// camera goes along, and they are held where they are until it is over (see <see cref="HoldForCatchScene"/>): it does
/// nothing to them itself. With three or four players, every game but that of the player caught does so.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The scene of a catch of another player that plays here now (see <see cref="ShowCatchScene"/>), or null.
    /// </summary>
    private CatchScene? _catchScene;

    /// <summary>
    /// A scene of a catch of another player that plays here.
    /// </summary>
    /// <param name="fsm">The state machine of the room that plays it.</param>
    /// <param name="start">The first state of it, in which its effect plays in the room.</param>
    private sealed class CatchScene(Fsm fsm, FsmState start) {
        public readonly Fsm Fsm = fsm;
        public readonly FsmState Start = start;

        /// <summary>
        /// What the first state does to the player and to their camera, kept off as it starts.
        /// </summary>
        public readonly List<FsmStateAction> AtStart = [];

        /// <summary>
        /// What is done as the scene is over: each change made for it is taken back.
        /// </summary>
        public readonly List<Action> PutBack = [];

        /// <summary>
        /// Switches an action off until the scene is over.
        /// </summary>
        public void KeepOff(FsmStateAction action) {
            action.Enabled = false;
            PutBack.Add(() => action.Enabled = true);
        }
    }

    /// <summary>
    /// Starts the scene of a catch of another player here, as the creature goes into the catch, if a machine of the
    /// room plays one for it. The machine waits for the word by which the part that catches tells the room that it
    /// caught the player of this game: one that does not wait plays the scene already, of this game's player, who was
    /// caught first.
    /// </summary>
    /// <param name="catcher">The state machine of the creature.</param>
    private void ShowCatchScene(Fsm catcher) {
        if (EntityRegistry.CatchSceneOf(catcher.GameObject) is not { } name) {
            return;
        }

        var place = OwnCreatures.PlaceOf(catcher.GameObject);
        var machine = GameObject.Find(name);
        var fsm = machine.GetComponent<PlayMakerFSM>().Fsm;
        var way = Array.Find(fsm.ActiveState.Transitions, each => Catches.CatchEvents.Contains(each.EventName));
        if (way == null) {
            Logger.Info(
                $"[Own creatures] '{place}' caught another player, and '{name}' plays the scene of a catch here " +
                $"already, in '{fsm.ActiveStateName}'"
            );
            return;
        }

        var caught = GamePatcher.TargetOf(catcher.GameObject)!;
        var scene = new CatchScene(fsm, fsm.GetState(way.ToState));
        foreach (var action in FsmReader.PlayersOwnActionsOf(fsm)) {
            if (action is SetPositionToObject2D && FsmReader.PointAtFigure(action, caught) is { } pointed) {
                scene.PutBack.Add(() => FsmReader.PointBack(action, pointed.Field, pointed.Before));
            } else if (action.State == scene.Start) {
                scene.KeepOff(action);
                scene.AtStart.Add(action);
            } else if (FsmReader.ActsOnTheHero(action)) {
                scene.KeepOff(action);
            }
        }

        // The creature is in the catch here already
        foreach (var tells in scene.Start.Actions.OfType<SendEventByName>()) {
            if (IsCatchEvent(catcher, tells.sendEvent.Value)) {
                scene.KeepOff(tells);
            }
        }

        var hears = machine.GetComponent<EventRegister>();
        hears.ReceivedEvent += CaughtInCatchScene;
        scene.PutBack.Add(() => hears.ReceivedEvent -= CaughtInCatchScene);
        _catchScene = scene;
        Logger.Info(
            $"[Own creatures] '{place}' caught another player, and '{name}' plays the scene of it here too, with " +
            $"{scene.PutBack.Count} changes, of which {scene.AtStart.Count} keep '{scene.Start.Name}' off the player " +
            "and their camera"
        );
        fsm.DoAsItRuns(() => fsm.Event(way.FsmEvent));
    }

    /// <summary>
    /// Goes on with the scene of a catch of another player here, as its state machine goes to a state: out of its first
    /// one, it takes the screen, and back where the machine waits for the next catch, it is over.
    /// </summary>
    private void GoOnInCatchScene(CatchScene scene, FsmState toState) {
        if (scene.Fsm.ActiveState == scene.Start) {
            DoNow(scene, scene.AtStart.Where(action => !FsmReader.ActsOnTheHero(action)));
            HoldForCatchScene(scene);
        } else if (Array.Exists(toState.Transitions, way => way.ToState == scene.Start.Name)) {
            EndCatchScene(scene);
        }
    }

    /// <summary>
    /// Holds this game's player until the scene of a catch of another player is over, as the game does while their
    /// inventory is open: their keys do nothing, and a fall or a heal that they are in the middle of goes on to its
    /// end. Nothing hurts them meanwhile. What else of theirs reads the keys by itself, like a sprint, ends, as at a
    /// roar. One whom a hazard has just then comes back from it as ever, and is held too: they would have walked about
    /// for the rest of the scene unseen (review of cf1ed82c). One who lies down is left as they are.
    /// </summary>
    private static void HoldForCatchScene(CatchScene scene) {
        var hero = HeroController.instance;
        var holds = !hero.cState.dead && !PlayerTargetRegistry.IsPlayerDown(hero.gameObject);
        var heals = BindCoop.IsHealing(hero);
        var at = hero.transform.position;
        Logger.Info(
            "[Own creatures] The scene of the catch of another player takes the screen here, and the local player, " +
            $"at ({at.x:F1}, {at.y:F1}){(hero.cState.swimming ? ", swimming" : "")}{(heals ? ", healing" : "")}, is " +
            (holds ? "held" : "left as they are")
        );
        if (!holds) {
            return;
        }

        hero.AddInputBlocker(scene);

        // From hazards as well, like the platforms of that room that fall on whoever is under them
        HeroInvincibilitySource.Add(scene);

        // The water reads the keys of a swimmer by itself
        var water = hero.GetComponent<HeroWaterController>();
        water.StartRoarLock();
        scene.PutBack.Add(() => {
            hero.RemoveInputBlocker(scene);
            HeroInvincibilitySource.Remove(scene);
            if (hero.cState.swimming) {
                water.StopRoarLock();
            } else {
                water.isRoarLocked = false;
            }
        });
        if (!hero.cState.swimming && !heals) {
            EventRegister.SendEvent(EventRegisterEvents.FsmCancel, null);
        }
    }

    /// <summary>
    /// Has the scene of a catch of another player be this game's player's too, as the part that catches touches them
    /// here as well before it takes the screen: what its first state does to the player is done to them now, and the
    /// rest of it is theirs as the game has it (USER 12-04 "如果有两个人被抓，就都由游戏自己表演抓，mod不用去干涉这个").
    /// </summary>
    private void CaughtInCatchScene() {
        if (_catchScene is not { } scene || scene.Fsm.ActiveState != scene.Start) {
            return;
        }

        Logger.Info("[Own creatures] The local player is caught too, before the scene takes the screen");
        DoNow(scene, scene.AtStart);
        EndCatchScene(scene);
    }

    /// <summary>
    /// Runs actions of the first state of the scene of a catch, which were kept off as it started, once, now.
    /// </summary>
    private static void DoNow(CatchScene scene, IEnumerable<FsmStateAction> actions) {
        foreach (var action in actions) {
            action.Init(scene.Start);
            action.OnEnter();
        }
    }

    /// <summary>
    /// Takes back all that was changed for the scene of a catch of another player here: its state machine acts on this
    /// game's player again as the game has it, and they are let go of.
    /// </summary>
    private void EndCatchScene(CatchScene scene) {
        _catchScene = null;
        foreach (var putBack in scene.PutBack) {
            putBack();
        }

        Logger.Info("[Own creatures] The scene of the catch of another player leaves the local player to the game");
    }

    /// <summary>
    /// Lets go of this game's player as the room is left in the middle of the scene of a catch of another player.
    /// </summary>
    private void LeaveCatchScene() {
        if (_catchScene is { } scene) {
            EndCatchScene(scene);
        }
    }
}
