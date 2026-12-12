using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Creatures that are made while the room runs: the summons of a creature, and those that the room makes rather than a
/// creature, as a nest that lets out its flyers does, the controller of a room that places the creatures haunting it,
/// and the shell a creature leaves behind that lets out what lived inside it. What makes them runs in every game, and
/// every game makes its own, alike, under the visit of the room (see OwnCreatures.MakesSummon,
/// OwnCreatures.MakesRoomCreature, OwnCreatures.LetsOutRoomCreature).
/// </summary>
internal class RoomCreatures {
    /// <summary>
    /// What the room makes creatures from.
    /// </summary>
    private readonly HashSet<GameObject> _prefabs = [];

    /// <summary>
    /// Detour hook for the FSM action that makes an object from a prefab.
    /// </summary>
    private Hook? _createObjectHook;

    /// <summary>
    /// Detour hook for the FSM action that takes an object out of a pool.
    /// </summary>
    private Hook? _takeFromPoolHook;

    /// <summary>
    /// Detour hook for the FSM action that lets out what an object made ahead of time.
    /// </summary>
    private Hook? _letOutHook;

    /// <summary>
    /// Register the hooks of the actions that make the creatures.
    /// </summary>
    public void RegisterHooks() {
        _createObjectHook = new Hook(
            typeof(CreateObject).GetMethod(
                nameof(CreateObject.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnCreateObject
        );

        _takeFromPoolHook = new Hook(
            typeof(SpawnObjectFromGlobalPool).GetMethod(
                nameof(SpawnObjectFromGlobalPool.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnTakeFromPool
        );

        _letOutHook = new Hook(
            typeof(GetPreInstantiatedGameObject).GetMethod(
                nameof(GetPreInstantiatedGameObject.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnLetOut
        );
    }

    /// <summary>
    /// Deregister the hooks of the actions that make the creatures.
    /// </summary>
    public void DeregisterHooks() {
        _createObjectHook?.Dispose();
        _createObjectHook = null;

        _takeFromPoolHook?.Dispose();
        _takeFromPoolHook = null;

        _letOutHook?.Dispose();
        _letOutHook = null;
    }

    /// <summary>
    /// Forgets what the room makes.
    /// </summary>
    public void Clear() {
        _prefabs.Clear();
    }

    /// <summary>
    /// Finds what the room makes in the given scene: every creature that an FSM of the room, rather than of a creature,
    /// makes from a prefab the action names itself, and every creature that a shell makes ahead of time to let out when
    /// it breaks. Every game loads the same room, so every game finds the same.
    /// </summary>
    /// <param name="scene">The scene of the room, or a part of it that was loaded later.</param>
    public void FindMakers(Scene scene) {
        var fsms = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var fsm in fsms) {
            // An FSM on something that was never switched on is not set up yet, and PlayMaker complains about every
            // state it is asked for
            if (fsm.gameObject.scene != scene || fsm.Fsm is not { Initialized: true }) {
                continue;
            }

            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action is CreateObject { gameObject: { UseVariable: false } prefab }) {
                        Find(prefab.Value, fsm);
                    }
                }
            }
        }

        // The shell that a creature leaves behind when it dies, which lets out what lived inside it. A creature's
        // death is played out in both games, and so is its shell: each game's shell let out a creature of its own.
        // Each shell is made along with its creature, as the room starts, and makes what it lets out there and then
        var shells = Object.FindObjectsByType<PreInstantiateGameObject>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None
        );
        foreach (var shell in shells) {
            if (shell.gameObject.scene == scene) {
                Find(shell.prefab, shell);
            }
        }

        // What a creature makes is its summon, and so is what its shell lets out (see OwnCreatures.MakesSummon,
        // OwnCreatures.LetsOutSummon)
        void Find(GameObject? prefab, UnityEngine.Component maker) {
            if (prefab == null ||
                !EntityRegistry.TryGetEntry(prefab, out var entry) ||
                prefab.GetComponent<HealthManager>() == null ||
                OwnCreatures.Owning(maker.gameObject) != null) {
                return;
            }

            OwnCreatures.NoteRoomMaker(maker.gameObject);
            if (_prefabs.Add(prefab)) {
                Logger.Info($"'{maker.gameObject.name}' makes '{prefab.name}' ({entry.Type}) in this room");
            }
        }
    }

    /// <summary>
    /// Makes an object from a prefab: for a summon of a creature, or a creature that the room makes, as every game
    /// makes it (see OwnCreatures.MakesSummon, OwnCreatures.MakesRoomCreature).
    /// </summary>
    private static void OnCreateObject(Action<CreateObject> orig, CreateObject self) {
        if (!OwnCreatures.MakesSummon(self) && !OwnCreatures.MakesRoomCreature(self)) {
            orig(self);
        }
    }

    /// <summary>
    /// Takes an object out of a pool: a summon as every game takes it (see OwnCreatures.TakesPooledSummon).
    /// </summary>
    private static void OnTakeFromPool(Action<SpawnObjectFromGlobalPool> orig, SpawnObjectFromGlobalPool self) {
        if (!OwnCreatures.TakesPooledSummon(orig, self)) {
            orig(self);
        }
    }

    /// <summary>
    /// Lets out what a shell made ahead of time: for a creature of a creature's shell, or of a shell of the room, as
    /// every game lets it out (see OwnCreatures.LetsOutSummon, OwnCreatures.LetsOutRoomCreature).
    /// </summary>
    private void OnLetOut(Action<GetPreInstantiatedGameObject> orig, GetPreInstantiatedGameObject self) {
        if (OwnCreatures.LetsOutSummon(orig, self)) {
            return;
        }

        var prefab = OwnCreatures.ShellOf(self.Fsm, self) is { } shell ? shell.prefab : null;
        if (prefab == null || !_prefabs.Contains(prefab) || !OwnCreatures.LetsOutRoomCreature(orig, self)) {
            orig(self);
        }
    }
}
