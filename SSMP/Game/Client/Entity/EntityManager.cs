using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Networking.Client;
using SSMP.Util;
using MonoMod.RuntimeDetour;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

#pragma warning disable CS0618 // Type or member is obsolete

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Knows who runs the room that this game is in, and finds the creatures of the room, which every game runs by itself
/// (see <see cref="OwnCreatures"/>).
/// </summary>
internal class EntityManager {
    /// <summary>
    /// The net client, to know whether this game is connected.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// Detour hook for a room picking which one of a group of its creatures comes out (<see cref="OnPickRandomChild"/>).
    /// </summary>
    private Hook? _pickRandomChildHook;

    /// <summary>
    /// Has the pick of a group of the room that holds a creature that every game runs by itself made as the scene
    /// host's game makes it, which tells the others which of the group are out (see CoopSave.RoomPicks): whether it
    /// took the pick, made here or not. Given by the code of the two-player save.
    /// </summary>
    public static Func<Action<ActivateRandomChild>, ActivateRandomChild, bool>? PicksOwnGroup { get; set; }

    /// <summary>
    /// The creatures that the creatures of the room and the room itself make.
    /// </summary>
    private readonly RoomCreatures _roomCreatures = new();

    // Both flags are set together in InitializeSceneHost / InitializeSceneClient.
    public bool IsSceneHost { get; private set; }

    /// <summary>
    /// Whether the client's role (host vs client) has been determined for the current scene.
    /// </summary>
    private bool _sceneRoleDetermined;

    /// <summary>
    /// Whether another player walked into the scene before the role of this game in it was determined, when nothing
    /// was sent again for them (see <see cref="OnPlayerEnterScene"/>); cleared as the role is determined.
    /// </summary>
    private bool _enteredBeforeRoleDetermined;

    /// <summary>
    /// Whether the server told the client if it is the scene host of the current scene.
    /// </summary>
    public bool IsSceneRoleDetermined => _sceneRoleDetermined;

    /// <summary>
    /// Called once this game is settled as the one that runs the room it is in, after other players walked into it
    /// while that was not settled yet: what the scene host's game tells a player who walks in, which their walking in
    /// did not, goes to them now (see <see cref="InitializeSceneHost"/>).
    /// </summary>
    public event System.Action? SettledAsHostWithOthersIn;

    public EntityManager(NetClient netClient) {
        _netClient = netClient;
    }

    /// <summary>
    /// Register the hooks by which the creatures of the room are found.
    /// </summary>
    public void RegisterHooks() {
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.activeSceneChanged += OnSceneChanged;

        _pickRandomChildHook = new Hook(
            typeof(ActivateRandomChild).GetMethod(
                "DoActivateRandomChildren",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnPickRandomChild
        );

        _roomCreatures.RegisterHooks();
    }

    /// <summary>
    /// Deregister the hooks by which the creatures of the room are found.
    /// </summary>
    public void DeregisterHooks() {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.activeSceneChanged -= OnSceneChanged;

        _pickRandomChildHook?.Dispose();
        _pickRandomChildHook = null;

        _roomCreatures.DeregisterHooks();
        _roomCreatures.Clear();
    }

    /// <summary>
    /// Initializes the entity manager if we are the scene host.
    /// </summary>
    public void InitializeSceneHost() {
        Logger.Info("We are scene host");
        IsSceneHost = true;

        // A player who walked in while it was being settled who runs the room was heard of before this game ran it,
        // when nothing was sent again for them (OnPlayerEnterScene)
        var someoneIsHere = _enteredBeforeRoleDetermined;
        _enteredBeforeRoleDetermined = false;
        _sceneRoleDetermined = true;
        OwnThreads.OnRoleSettled();
        if (someoneIsHere) {
            SettledAsHostWithOthersIn?.Invoke();
        }
    }

    /// <summary>
    /// Initializes the entity manager if we are a scene client.
    /// </summary>
    public void InitializeSceneClient() {
        Logger.Info("We are scene client");
        _enteredBeforeRoleDetermined = false;
        IsSceneHost = false;
        _sceneRoleDetermined = true;
        OwnThreads.OnRoleSettled();
    }

    /// <summary>
    /// Called when another player walks into the scene of this game: one who does before this game's role in it is
    /// determined is noted (see <see cref="SettledAsHostWithOthersIn"/>).
    /// </summary>
    public void OnPlayerEnterScene() {
        if (!_sceneRoleDetermined) {
            _enteredBeforeRoleDetermined = true;
        }
    }

    /// <summary>
    /// Updates the entity manager if we become the scene host.
    /// </summary>
    public void BecomeSceneHost() {
        Logger.Info("Becoming scene host");
        IsSceneHost = true;
        OwnThreads.OnRoleSettled();
        GamePatcher.RetellOwnWalks();
    }

    /// <summary>
    /// Callback method for when the scene changes. Forgets the creatures of the room that is left and finds those of
    /// the new one.
    /// </summary>
    /// <param name="oldScene">The old scene.</param>
    /// <param name="newScene">The new scene.</param>
    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        _roomCreatures.Clear();
        OwnCreatures.Clear();

        if (!_netClient.IsConnected) return;

        _sceneRoleDetermined = false;
        _enteredBeforeRoleDetermined = false;

        // How long each part took, for the log of the room change (see Util.LoadWatch)
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var looked = FindCreatures(newScene);
        var found = watch.Elapsed.TotalMilliseconds;
        _roomCreatures.FindMakers(newScene);
        var makers = watch.Elapsed.TotalMilliseconds - found;
        Logger.Info(
            $"[Load] Finding the creatures of '{newScene.name}' took {found:F1} ms ({looked} object(s) looked at), " +
            $"finding what makes creatures {makers:F1} ms"
        );
    }

    /// <summary>
    /// Callback method for when a scene is loaded.
    /// </summary>
    /// <param name="scene">The scene that is loaded.</param>
    /// <param name="mode">The load scene mode.</param>
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        var activeScene = SceneManager.GetActiveScene().name;

        // Boss/boss-defeated scenes share a name prefix with the base scene; skip unrelated additively-loaded scenes.
        if (!scene.name.StartsWith(activeScene) || scene.name.Equals(activeScene)) return;

        // The room the player is walking into is loaded beside this one before it takes over, and many rooms are
        // named after the room next to them with a letter added. Taken for a part of this room, its creatures were
        // found here first. They are found when the room takes over.
        var gameManager = global::GameManager.instance;
        if (gameManager != null && scene.name == gameManager.nextSceneName) {
            Logger.Info($"Scene loaded ({scene.name}) is the room being entered, not a part of this one");
            return;
        }

        Logger.Info($"Additional scene loaded ({scene.name}), looking for creatures");
        FindCreatures(scene);
        _roomCreatures.FindMakers(scene);
    }

    /// <summary>
    /// Finds the creatures of the given scene, which every game runs by itself.
    /// </summary>
    /// <param name="scene">The scene to find creatures in.</param>
    /// <returns>How many objects it looked at.</returns>
    private static int FindCreatures(Scene scene) {
        // Before any creature is taken, so that every game takes the same ones
        GamePatcher.GrowSenderPools(scene);

        var looked = 0;
        foreach (var obj in CollectCandidates(scene)) {
            looked++;

            // One creature that cannot be taken leaves the others of the room to be taken all the same. What it threw
            // went out of the handler of the room's change, into the game's own log, which this game does not write
            // (BepInEx could not start its writer), and the rest of the room went untaken
            try {
                Take(obj);
            } catch (Exception e) {
                var name = obj == null ? "?" : obj.name;
                Logger.Error($"Could not take the creature '{name}' in '{scene.name}':\n{e}");
            }
        }

        return looked;
    }

    /// <summary>
    /// Takes the creatures on something that the room made while the player is in it, like a ship that comes out with a
    /// part of the room or comes back (see CoopSave.BroughtBack), as those of a room are taken as it loads.
    /// </summary>
    /// <param name="made">What it made.</param>
    public static void FindCreaturesUnder(GameObject made) {
        foreach (var deathEffects in made.GetComponentsInChildren<EnemyDeathEffects>(true)) {
            var creature = PreInstantiated(deathEffects);
            foreach (var thing in creature.GetChildren().Prepend(creature)) {
                if (!IsCorpseObject(thing)) {
                    Take(thing);
                }
            }
        }
    }

    /// <summary>
    /// Takes an object of the room as a creature that every game runs by itself, if it is one.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    private static void Take(GameObject gameObject) {
        // What is in a place that each player has to themselves is each player's own (see PersonalPlaces)
        if (PersonalPlaces.Contains(gameObject) || !EntityRegistry.TryGetEntry(gameObject, out var entry)) {
            return;
        }

        if (IsTalkOnly(gameObject, entry)) {
            Logger.Info(
                $"Left '{gameObject.name}' to each game: it only talks, though its name reads as ({entry.Type})"
            );
        } else if (entry.EachGameAlone) {
            OwnCreatures.TakeAlone(gameObject);
        } else {
            OwnCreatures.Take(gameObject, entry.Type);
        }
    }

    /// <summary>
    /// Whether an object of the room is a character that only talks, which matched the entry of a creature by its name
    /// alone: it cannot be hurt, and a talk with it goes to an FSM of its own that the entry names. The entries match
    /// every object whose name contains the creature's, so a knight resting between fights (one talk FSM, nothing to
    /// hit) became the knight who fights. Taken for the creature, its talk ran in the scene host's game alone and the
    /// other player could not talk to it at all. Left alone, each game runs it, as it runs every other character that
    /// only talks.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="entry">The entry it matched.</param>
    private static bool IsTalkOnly(GameObject gameObject, EntityRegistryEntry entry) {
        if (gameObject.GetComponent<HealthManager>() != null) {
            return false;
        }

        foreach (var npc in gameObject.GetComponentsInChildren<PlayMakerNPC>(true)) {
            var target = npc.CustomEventTarget != null ? npc.CustomEventTarget : GetDialogueFsm(npc);
            if (target != null && target.gameObject == gameObject && entry.ContainsFsmName(target.FsmName) &&
                !EntityRegistry.IsEachGameFsm(entry.Type, target.FsmName)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The FSM that a talking character tells about its talk when nothing else is set to hear it.
    /// </summary>
    private static PlayMakerFSM? GetDialogueFsm(PlayMakerNPC npc) {
        return typeof(PlayMakerNPC).GetField(
            "dialogueFsm",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        )?.GetValue(npc) as PlayMakerFSM;
    }

    /// <summary>
    /// Gathers all GameObjects in the scene that may be creatures.
    /// Handles EnemyDeathEffects owners and several component-driven object types
    /// (Climber, Walker, BigCentipede, CameraLockArea, DreamPlatform, FlockFlyer).
    /// </summary>
    private static IEnumerable<GameObject> CollectCandidates(Scene scene) {
        var fromDeathEffects = Object.FindObjectsOfType<EnemyDeathEffects>()
                                     .Where(e => e.gameObject.scene == scene)
                                     .Select(PreInstantiated);

        var fromFsms = Object.FindObjectsOfType<PlayMakerFSM>(true)
                             .Where(fsm => fsm.gameObject.scene == scene)
                             .Select(fsm => fsm.gameObject);

        var fromComponents = new[] {
            Object.FindObjectsOfType<Climber>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<Walker>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<BigCentipede>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<CameraLockArea>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<DreamPlatform>(true).Select(c => c.gameObject),
            // Also the ones not out yet: many wait in a part of the room that is only switched on after this
            Object.FindObjectsOfType<FlockFlyer>(true).Select(c => c.gameObject),
        }.SelectMany(x => x);

        // What the shell of a creature makes ahead of time to let out when the creature dies is not in the room until
        // then, and it is taken when it is let out (RoomCreatures). Taken as the room starts, the ones in a room were
        // taken for a single creature: they wait alike where the game makes them
        var madeAhead = Object.FindObjectsOfType<PreInstantiateGameObject>(true)
                              .Select(shell => shell.InstantiatedGameObject)
                              .ToHashSet();

        return fromDeathEffects
               // Expand each object to itself and all children
               .Concat(fromFsms)
               .SelectMany(obj => obj == null ? [] : obj.GetChildren().Prepend(obj))
               .Concat(fromComponents)
               .Where(obj => obj.scene == scene && !IsCorpseObject(obj) && !madeAhead.Contains(obj))
               .Distinct();
    }

    private static bool IsCorpseObject(GameObject gameObject) {
        return gameObject.name.StartsWith("corpse", StringComparison.OrdinalIgnoreCase) ||
               gameObject.GetComponent<Corpse>()               != null ||
               gameObject.GetComponent<ActiveCorpse>()         != null ||
               gameObject.GetComponent<CorpseItems>()          != null ||
               gameObject.GetComponentInParent<Corpse>()       != null ||
               gameObject.GetComponentInParent<ActiveCorpse>() != null ||
               gameObject.GetComponentInParent<CorpseItems>()  != null;
    }

    /// <summary>
    /// The object of given death effects, with what they make ahead of time made.
    /// </summary>
    private static GameObject PreInstantiated(EnemyDeathEffects deathEffects) {
        try {
            deathEffects.PreInstantiate();
        } catch (Exception) {
            // PersonalObjectPool objects cannot be pre-instantiated this early.
        }

        return deathEffects.gameObject;
    }

    /// <summary>
    /// Has the pick of which one of a group of creatures of the room comes out made as the scene host's game tells, for
    /// a group that holds a creature that every game runs by itself (see <see cref="PicksOwnGroup"/>).
    ///
    /// Some rooms keep a few of the same creature under one object that lets one of them out at random, and has one
    /// picked again each time a creature has dug back into the ground. The creature asks for that itself, in every
    /// game, and each game rolled for itself.
    /// </summary>
    private static void OnPickRandomChild(Action<ActivateRandomChild> orig, ActivateRandomChild self) {
        if (PicksOwnGroup?.Invoke(orig, self) != true) {
            orig(self);
        }
    }
}
