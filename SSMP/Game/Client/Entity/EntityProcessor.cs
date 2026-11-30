using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
// ReSharper disable NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Data processing class that receives a set of parameters and processing a given game object into an entity if
/// applicable. Will recursively process children of the game object as well and report success and the list of
/// entities created.
/// </summary>
internal class EntityProcessor {
    /// <summary>
    /// Reference to the dictionary of entities from the entity manager.
    /// </summary>
    private static Dictionary<ushort, Entity> _entities;

    /// <summary>
    /// The net client used to pass onto constructed entities.
    /// </summary>
    private static NetClient _netClient;

    /// <summary>
    /// The last used entity ID.
    /// </summary>
    private static ushort _lastId;

    /// <summary>
    /// How many objects were looked at since <see cref="StartCounting"/>, as entities of their own or not.
    /// </summary>
    private static int _looked;

    /// <summary>
    /// How many entities were made since <see cref="StartCounting"/>.
    /// </summary>
    private static int _made;

    /// <summary>
    /// How long making them took.
    /// </summary>
    private static readonly System.Diagnostics.Stopwatch Making = new();

    /// <summary>
    /// The game object to process.
    /// </summary>
    public GameObject GameObject { get; init; }

    /// <summary>
    /// Whether the local client is the scene host.
    /// </summary>
    public bool IsSceneHost { get; init; }

    /// <summary>
    /// Whether the scene host is determined for this scene locally.
    /// </summary>
    public bool IsSceneHostDetermined { get; init; }

    /// <summary>
    /// The count of who runs the scene, once that is determined (EntityManager.SceneHostEpoch).
    /// </summary>
    public uint SceneHostEpoch { get; init; }

    /// <summary>
    /// Whether the local client runs the scene, or expects to while the scene host is not determined yet, so that the
    /// host object is left running instead of being deactivated until it is.
    /// </summary>
    public bool KeepsRunning { get; init; }

    /// <summary>
    /// Whether the processing of this entity should happen under the assumption that was a late load of the
    /// game object.
    /// </summary>
    public bool LateLoad { get; init; }

    /// <summary>
    /// Whether IDs should be derived from stable scene object data instead of discovery order.
    /// </summary>
    public bool UseStableSceneId { get; init; }

    /// <summary>
    /// Whether the game object was spawned and should have the designated ID.
    /// </summary>
    public ushort? SpawnedId { get; init; }

    /// <summary>
    /// The list of entities that were created during the processing.
    /// </summary>
    public List<Entity> Entities { get; } = new();

    /// <summary>
    /// Whether the processing of the entity was a success.
    /// </summary>
    public bool Success => Entities.Count > 0;

    /// <summary>
    /// Initialize the entity processor with a reference to the entity dict and the net client.
    /// </summary>
    /// <param name="entities">A reference to the dictionary of entities from the entity manager.</param>
    /// <param name="netClient">The net client instance to pass onto constructed entities.</param>
    public static void Initialize(Dictionary<ushort, Entity> entities, NetClient netClient) {
        _entities = entities;
        _netClient = netClient;

        UnityEngine.SceneManagement.SceneManager.activeSceneChanged += (_, _) => { _lastId = 0; };
    }

    /// <summary>
    /// Whether the given object is the room's own object or the shown copy of a registered entity.
    /// </summary>
    /// <param name="gameObject">The object to look for.</param>
    public static bool IsRegistered(GameObject gameObject) {
        foreach (var entity in _entities.Values) {
            if (entity.Object.Host == gameObject || entity.Object.Client == gameObject) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action is one that this game sends to the other games for a creature that it runs, whose copies there
    /// do it too.
    /// </summary>
    /// <param name="action">The action.</param>
    public static bool IsSentForACreature(FsmStateAction action) {
        foreach (var entity in _entities.Values) {
            if (entity.Sends(action)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the given object is the room's own object of a registered entity, as opposed to its shown copy.
    /// </summary>
    /// <param name="gameObject">The object to look for.</param>
    public static bool IsRoomObject(GameObject gameObject) {
        foreach (var entity in _entities.Values) {
            if (entity.Object.Host == gameObject) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the registered entity that an object is, or is a part of: its ID, the object of the entity that the object
    /// is under, which is the room's own object or its shown copy, and the room's own object.
    /// </summary>
    /// <param name="gameObject">The object to look for.</param>
    /// <param name="id">The ID of the entity, which is the same in every game.</param>
    /// <param name="root">The object of the entity that the object is, or is under.</param>
    /// <param name="roomObject">The room's own object of that entity.</param>
    /// <returns>Whether the object is, or is a part of, a registered entity whose room's own object is still there.
    /// </returns>
    public static bool TryGetEntityObject(
        GameObject gameObject,
        out ushort id,
        out GameObject root,
        out GameObject roomObject
    ) {
        for (var current = gameObject.transform; current != null; current = current.parent) {
            foreach (var pair in _entities) {
                var entity = pair.Value;
                if ((ReferenceEquals(entity.Object.Host, current.gameObject) ||
                     ReferenceEquals(entity.Object.Client, current.gameObject)) && entity.Object.Host != null) {
                    id = pair.Key;
                    root = current.gameObject;
                    roomObject = entity.Object.Host;
                    return true;
                }
            }
        }

        id = 0;
        root = null!;
        roomObject = null!;
        return false;
    }

    /// <summary>
    /// Process the game object set in this instance with the parameter set in this instance.
    /// </summary>
    /// <returns>The instance of this class for convenience.</returns>
    public EntityProcessor Process() {
        _looked++;
        Process(GameObject);
        return this;
    }

    /// <summary>
    /// Starts counting the objects looked at and the entities made, for the log of a room change.
    /// </summary>
    public static void StartCounting() {
        _looked = 0;
        _made = 0;
        Making.Reset();
    }

    /// <summary>
    /// Says how many objects were looked at and entities made since <see cref="StartCounting"/>, and how long making
    /// them took.
    /// </summary>
    public static string DescribeCount() =>
        $"{_looked} object(s) looked at, {_made} entities made in {Making.Elapsed.TotalMilliseconds:F1} ms";

    /// <summary>
    /// Process the given game object to (potentially) become an entity. Check for child objects as well and will
    /// recursively process those.
    /// </summary>
    /// <param name="gameObject">The game object to process.</param>
    /// <param name="entries">Entity registry entries to check against for the entity or null to use all
    /// top-level entries.</param>
    /// <param name="parentClientObject">The client object of the parent entity for this entity or null if no such
    /// parent exists.</param>
    /// <param name="parentHostObject">The host object of the parent entity, when there is one.</param>
    private void Process(
        GameObject gameObject,
        IEnumerable<EntityRegistryEntry> entries = null,
        GameObject parentClientObject = null,
        GameObject parentHostObject = null
    ) {
        // What is in a place that each player has to themselves runs in each game on its own (see PersonalPlaces)
        if (PersonalPlaces.Contains(gameObject)) {
            return;
        }

        // Nullable, so that the NotNullWhen of TryGetEntry is what decides it is there, rather than the declaration
        // saying it always is and the assignment having to be taken on trust
        EntityRegistryEntry? foundEntry;

        // If the given entries are null, query the entity registry for all top-level entries
        // Otherwise only use the given entries (used for child entities)
        if (entries == null) {
            if (!EntityRegistry.TryGetEntry(gameObject, out foundEntry)) {
                return;
            }
        } else {
            if (!EntityRegistry.TryGetEntry(entries, gameObject, out foundEntry)) {
                return;
            }
        }

        // A character of the room that only talks is not the creature its name is taken from (see IsTalkOnly). One
        // that a creature leaves behind, a body that still speaks, is what that creature became, and stays one.
        if (!(SpawnedId.HasValue && gameObject == GameObject) && IsTalkOnly(gameObject, foundEntry)) {
            Logger.Info(
                $"Left '{gameObject.name}' to each game: it only talks, though its name reads as ({foundEntry.Type})"
            );
            return;
        }

        // A part of the room that each game runs by itself is left to the game, with nothing told of it
        if (foundEntry.EachGameAlone && entries == null && !SpawnedId.HasValue) {
            OwnCreatures.TakeAlone(gameObject);
            return;
        }

        // A creature of a kind that every game runs by itself is left to the game, with no copy (see OwnCreatures)
        if (foundEntry.OwnInEachGame && entries == null && !SpawnedId.HasValue) {
            OwnCreatures.Take(gameObject, foundEntry.Type);
            return;
        }

        ushort id;

        // If a spawned ID is defined we check whether an entity with the given ID already exists
        // Otherwise we find a new ID that isn't used yet
        if (SpawnedId.HasValue && gameObject == GameObject) {
            id = SpawnedId.Value;

            if (_entities.ContainsKey(id)) {
                Logger.Warn(
                    $"Tried registering entity with forced ID ({id}), but an entity with the ID already exists"
                );
                return;
            }
        } else if (UseStableSceneId) {
            id = GetStableSceneId(gameObject);

            if (_entities.TryGetValue(id, out var existingEntity)) {
                if (existingEntity.Object.Host != gameObject) {
                    Logger.Error(
                        $"Stable entity ID collision ({id}) between '{existingEntity.Object.Host.name}' and '{gameObject.name}'"
                    );
                }

                return;
            }
        } else {
            if (_entities.Count >= ushort.MaxValue) {
                Logger.Error("Could not register entity because ID space is full!");
                return;
            }

            // First find a usable ID that is not registered to an entity already
            while (_entities.ContainsKey(_lastId)) {
                _lastId++;
            }

            id = _lastId;
            _lastId++;
        }

        // Get the array of component types for the entity or create an empty one if it is null
        var componentTypes = foundEntry.ComponentTypes ?? [];

        // Depending on whether a parent object was given we create the entity with this parent object
        Entity entity;
        if (parentClientObject == null) {
            Logger.Info($"Registering entity ({foundEntry.Type}) '{gameObject.name}' with ID '{id}'");

            Making.Start();
            entity = new Entity(
                _netClient,
                id,
                foundEntry.Type,
                gameObject,
                KeepsRunning,
                types: componentTypes
            );
            Making.Stop();
        } else {
            Logger.Info(
                $"Registering entity ({foundEntry.Type}) '{gameObject.name}' with ID '{id}' with parent: {parentClientObject.name}"
            );

            // The part of the parent's copy that stands where this object stands in the parent. A part can sit deep
            // in its parent, like a head on the torso of a body, so it is found by the whole way down to it
            var clientObject = FindSamePart(parentHostObject, gameObject, parentClientObject);
            if (clientObject == null ||
                Entities.Any(processedEntity => processedEntity.Object.Client == clientObject)) {
                Logger.Warn("Could not find child of client object of parent entity");
                return;
            }

            Logger.Debug(
                $"Found child of client object of parent entity: {clientObject.name}, {clientObject.GetInstanceID()}"
            );

            Making.Start();
            entity = new Entity(
                _netClient,
                id,
                foundEntry.Type,
                gameObject,
                KeepsRunning,
                clientObject,
                componentTypes
            );
            Making.Stop();
        }

        _made++;
        _entities[id] = entity;

        Entities.Add(entity);

        if (foundEntry.TouchEvents is { Count: > 0 } touchEvents) {
            entity.ListenForTouches(touchEvents);
        }

        if (foundEntry.CatchEvents is { Count: > 0 } catchEvents) {
            entity.ListenForCatches(catchEvents);
        }

        // If this entry has child entries, the parts of the object are checked for them, however deep they sit
        if (foundEntry.Children != null) {
            foreach (var part in gameObject.GetComponentsInChildren<Transform>(true)) {
                if (part.gameObject != gameObject) {
                    Process(part.gameObject, foundEntry.Children, entity.Object.Client, gameObject);
                }
            }
        }

        if (LateLoad && IsSceneHostDetermined) {
            if (IsSceneHost) {
                // Since this is a late load it needs to be initialized as host if we are the scene host
                entity.InitializeHost(SceneHostEpoch);
            } else {
                // Since this is a late load we need to update the 'active' state of the entity
                entity.UpdateIsActive(true);

                // The rest of a copy's setup it has from being made, but not the count of who runs the room, which its
                // health is told in: made later than the room's other creatures, it had none
                entity.SetSceneHostEpoch(SceneHostEpoch);
            }
        }
    }

    /// <summary>
    /// Whether an object of the room is a character that only talks, which matched the entry of a creature by its name
    /// alone: it cannot be hurt, and a talk with it goes to an FSM of its own that the entry would have only the scene
    /// host's game run. The entries match every object whose name contains the creature's, so a knight resting
    /// between fights (one talk FSM, nothing to hit) became the knight who fights. Taken for the creature, its talk ran
    /// in the scene host's game alone and the other player could not talk to it at all. Left alone, each game runs it,
    /// as it runs every other character that only talks.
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
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic
        )?.GetValue(npc) as PlayMakerFSM;
    }

    /// <summary>
    /// Finds the object in a copy that stands where a part stands in the original: the same names all the way down,
    /// and the same place among siblings of the same name.
    /// </summary>
    /// <param name="hostRoot">The original, which the part is in.</param>
    /// <param name="part">The part of the original.</param>
    /// <param name="clientRoot">The copy of the original.</param>
    /// <returns>The same part of the copy, or null if the copy has no such part.</returns>
    private static GameObject? FindSamePart(GameObject? hostRoot, GameObject part, GameObject clientRoot) {
        if (hostRoot == null) {
            return null;
        }

        var steps = new Stack<(string Name, int Index)>();
        for (var current = part.transform; current != hostRoot.transform; current = current.parent) {
            if (current == null) {
                return null;
            }

            var index = 0;
            for (var i = 0; i < current.GetSiblingIndex(); i++) {
                if (current.parent.GetChild(i).name == current.name) {
                    index++;
                }
            }

            steps.Push((current.name, index));
        }

        var found = clientRoot.transform;
        while (steps.Count > 0) {
            var (name, index) = steps.Pop();
            Transform? next = null;
            for (var i = 0; i < found.childCount; i++) {
                var child = found.GetChild(i);
                if (child.name == name && index-- == 0) {
                    next = child;
                    break;
                }
            }

            if (next == null) {
                return null;
            }

            found = next;
        }

        return found.gameObject;
    }

    /// <summary>
    /// Creates the same ID for a static scene object even when another client has a different set or discovery order.
    /// The depth of the object and of everything it sits under is left out. A room may give an object a depth at random
    /// as it is switched on (SetZRandom), which for one that is on as the room loads happens before it is numbered here,
    /// so it got another ID in each game and nothing the scene host said about it ever reached the other game's copy: a
    /// flyer that was to come with a wave of an arena never came for the other player, and others like it never
    /// showed (USER 10-09). The depth only orders what is drawn in front; the names and the rest of the position tell
    /// the objects apart. Of the room objects that the registry takes, none come to the same ID without the depth,
    /// while with it two pairs in one room did, the second of each never registered (FsmScan --stableids).
    /// </summary>
    private static ushort GetStableSceneId(GameObject gameObject) {
        var hash = StableHash.Start;
        var hierarchy = new Stack<Transform>();

        for (var current = gameObject.transform; current != null; current = current.parent) {
            hierarchy.Push(current);
        }

        hash = StableHash.Add(hash, gameObject.scene.name);
        while (hierarchy.Count > 0) {
            var current = hierarchy.Pop();
            hash = StableHash.Add(hash, current.name);
            var position = current.localPosition;
            AddInt(BitConverter.SingleToInt32Bits(position.x));
            AddInt(BitConverter.SingleToInt32Bits(position.y));
        }

        return (ushort) (hash ^ hash >> 16);

        void AddInt(int value) {
            unchecked {
                hash = StableHash.Add(hash, (byte) value);
                hash = StableHash.Add(hash, (byte) (value >> 8));
                hash = StableHash.Add(hash, (byte) (value >> 16));
                hash = StableHash.Add(hash, (byte) (value >> 24));
            }
        }
    }
}
