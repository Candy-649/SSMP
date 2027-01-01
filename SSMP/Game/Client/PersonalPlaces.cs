using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

/// <summary>
/// Parts of rooms that each player has to themselves. Nothing in them is shared between the two games: what moves there
/// runs in each game with nothing of it told, a hit or touch of the local player there stays in this game, and the
/// copies of the partner's attacks leave it alone. The places are the games that each player plays on their own, whose
/// rounds hide the players from each other (see <see cref="MinigameCoop"/>).
///
/// What is in a place is taken down once per loaded room, before anything in it has moved, since the things of a place
/// can leave it while they are in use: the festival's fleas fly about without a parent and go back when they are done.
/// Whatever is under something that was taken down counts too, like what those fleas make for themselves. Every part of
/// a place is numbered in the order it was taken down, which is the same in every game, since every game loads the same
/// room the same way: that is how one game tells another which part of a place it means. A room that is there for such
/// a game alone is a place as a whole (see <see cref="Rooms"/>).
///
/// The things of <see cref="Things"/> and the pods and balloons (see CoopHits.PersonalTypes) are what was made each
/// player's own so that playing together is not too hard, and nothing of what the partner does to theirs shows here
/// (the user, 10-30). A switch may share them all again later (the user, 10-30). A round of a place shows to a player
/// who watches it instead of playing (see <see cref="MinigameMirror"/>).
/// </summary>
internal static class PersonalPlaces {
    /// <summary>
    /// What stands on the boat that the game out at sea is played on, as the path from an object at the room's top.
    /// </summary>
    private static readonly string[] OnSeaBoat = [
        "Ocean Parent", "Ocean Set Parent", "bay_travel_boat", "scaleable folder", "art", "states", "catching"
    ];

    /// <summary>
    /// The places, each as the paths of the objects that all of it is under, from an object at the top of a room.
    /// </summary>
    private static readonly string[][][] Places = [
        // The festival's game of landing on fleas from above. Both players went for the same fleas, and one of them was
        // soon left with nothing to land on
        [["Caravan_States", "Flea Festival", "Flea Game - Bouncing"]],

        // The festival's games of keeping fleas up and of dodging them. Played with the same fleas, whose game the
        // scene host ran, until each player got a round of their own (2026-10-22, the user)
        [["Caravan_States", "Flea Festival", "Flea Game - Juggling"]],
        [["Caravan_States", "Flea Festival", "Flea Game - Dodging"]],

        // The contest of throwing pins at small targets, which each player enters, pays for and wins on their own. A hit
        // of one player on a target was sent to the other game, where it scored for whoever was playing there
        [["Black Thread States", "Normal World", "Pin Gallery States", "Here"]],

        // The game out at sea, whose room is each player's own as a whole (see Rooms): what runs it, and what of the
        // boat a round changes, the nets that fill and the character. A player who watches sees those of the one who
        // plays, on their own boat
        [["Catching Game Control"], [.. OnSeaBoat, "nets"], [.. OnSeaBoat, "Bay Boatbug Boat"]]
    ];

    /// <summary>
    /// The rooms that each player has to themselves as a whole: the one out at sea, where nothing but the game of
    /// hitting what leaps out of the water goes on. What leaps there is kept in none of the rooms, as the game keeps
    /// what it uses again and again, so that is each player's own too while they are in such a room.
    /// </summary>
    private static readonly HashSet<string> Rooms = new(StringComparer.OrdinalIgnoreCase) { "Bay_Open_Sea" };

    /// <summary>
    /// The name of the scene of what is kept in none of the rooms.
    /// </summary>
    private const string KeptSceneName = "DontDestroyOnLoad";

    /// <summary>
    /// The loaded rooms that are one of <see cref="Rooms"/>, by their handle.
    /// </summary>
    private static readonly HashSet<int> LoadedRooms = [];

    /// <summary>
    /// The things that each player has to themselves wherever a room has them, or only in the rooms of
    /// <see cref="ThingRooms"/>, by how their names start, each with what is under it: the floors that crumble under a
    /// player, or under their attack, and come back a moment later, the flies that a player bounces off and kills,
    /// which come back a moment later too, the crystal creatures that burst as a player comes near and grow back, and
    /// the floating ice crystals that a player bounces off and shatters, which form again. Other small flies are shared
    /// like any creature. Both games used to break them together, so a floor that the partner stood on was gone under
    /// this player as well, who then had to wait for it to come back - or, where lava rises behind them, fell in - and
    /// a fly that the partner bounced off was gone for this player too, where lava rises behind them until one of them
    /// was put back (the user, 10-23). The partner's body sets none of them off here, nor does the partner coming near
    /// them (see GamePatcher.IsAboutTheLocalPlayer), so a floor stays whole here under a partner who is seen to fall
    /// through it. Floors that stay broken are still shared, since the save keeps them (see
    /// CoopSave.WorldTriggerKinds).
    /// </summary>
    private static readonly string[] Things = [
        "moss_crumble_plat",
        "lava_crumble_plat",
        "bone_plat_01_crumble",
        "bone_plat_02_crumble",
        "bone_plat_crumble",
        "crumble_plat_peak_",
        "memory_ground_plat",

        // The flies of the lava race (see ThingRooms), and the drifting flies of the snowy peaks, of 4 health, which
        // fly back in about 3 s after they die (the user, 10-24). The partner's killing theirs shows nothing here (the
        // user, 10-25, the look of it shown on this game's own was taken out)
        "Bone Goomba Bounce Fly",
        "Peaks Drifter",

        // The flies of the white palace in the red memory, which a player strikes from above to get over the spikes.
        // One that was struck can't be struck again for 1.5 s, which whoever came second over the spikes had to wait
        // for in the air (the user, 01-02)
        "White Palace Fly Red Memory",

        // The crystal creatures of the peaks, which burst into spikes as a player comes near or strikes them and grow
        // back a few seconds later (the user, 10-25). The partner's bursting theirs shows nothing here
        "Crystal Drifter",

        // The ice crystals that float on the icy water of the peaks, which a player can't stand on but strikes from
        // above to bounce off, and which form again a few seconds after they shatter (the user, 10-26). A strike of the
        // partner shattered them here too
        "Float Crystal",

        // The gates of coral that shut one after another behind whoever climbs up a shaft (see OnlyAtTheTop), and the
        // spears that drive the players up it, which start over for the one whom they strike (see CoopSave.CoralShaft).
        // Shut by the body of a partner who was faster, the gates struck the player behind and shut the way up for good
        // (the user, 12-31)
        "Battle Gate Coral",
        "End Scene",
        "End Spikes "
    ];

    /// <summary>
    /// What of <see cref="Things"/> is one only where nothing in the room is above it, by how the names start: gates of
    /// the same name shut the players in for the fights below that shaft, and those are shared.
    /// </summary>
    private static readonly string[] OnlyAtTheTop = ["Battle Gate Coral"];

    /// <summary>
    /// What starts like one of <see cref="Things"/> but is shared all the same: the giant crystal creatures, which
    /// shoot their spikes again and again and are fought, rather than burst once as a player passes.
    /// </summary>
    private static readonly string[] NotThings = ["Crystal Drifter Giant"];

    /// <summary>
    /// The one room that some of <see cref="Things"/> are things in, by how their names start; anywhere else they are
    /// shared like any creature. The flies of the lava race, where lava rises behind the players, are each player's own
    /// there alone: the same flies in another room, where they come back on their own 2.5 s after they die and have no
    /// lava behind them, are shared, like all the other small flies but the 4-health flies of the snowy peaks (the
    /// user, 10-25) and those of the red memory.
    /// </summary>
    private static readonly Dictionary<string, string> ThingRooms = new() {
        ["Bone Goomba Bounce Fly"] = "Abyss_09",
        ["Battle Gate Coral"] = "Memory_Coral_Tower",
        ["End Scene"] = "Memory_Coral_Tower",
        ["End Spikes "] = "Memory_Coral_Tower"
    };

    /// <summary>
    /// The loaded rooms that were looked through already, by their handle, each with the instance IDs of what was taken
    /// down in it.
    /// </summary>
    private static readonly Dictionary<int, List<int>> LookedThrough = [];

    /// <summary>
    /// What was in a place or a thing when its room was looked through, by instance ID.
    /// </summary>
    private static readonly HashSet<int> InPlace = [];

    /// <summary>
    /// What was in a thing when its room was looked through, by instance ID: the part of <see cref="InPlace"/> that
    /// came from <see cref="Things"/> rather than <see cref="Places"/>.
    /// </summary>
    private static readonly HashSet<int> InThing = [];

    /// <summary>
    /// One of <see cref="Places"/> in a loaded room, with nothing in it if the room does not have it.
    /// </summary>
    private sealed class LoadedPlace {
        /// <summary>
        /// What everything in it is under.
        /// </summary>
        public readonly List<Transform> Roots = [];

        /// <summary>
        /// Its parts, in the order they were taken down: each root and then everything under it.
        /// </summary>
        public readonly List<GameObject> Parts = [];
    }

    /// <summary>
    /// The places in the loaded rooms, by the handle of the room, one for each of <see cref="Places"/>.
    /// </summary>
    private static readonly Dictionary<int, LoadedPlace[]> LoadedPlaces = [];

    /// <summary>
    /// The objects of the room being looked through.
    /// </summary>
    private static readonly List<Transform> Parts = [];

    /// <summary>
    /// A thing that a player strikes (one of <see cref="Things"/> with health: a fly or a crystal creature), with where
    /// it was as its room was looked through, before anything in the room had moved.
    /// </summary>
    public readonly struct StruckThing {
        /// <summary>
        /// The thing.
        /// </summary>
        public readonly GameObject Thing;

        /// <summary>
        /// Where it was as its room was looked through.
        /// </summary>
        public readonly Vector3 Start;

        public StruckThing(GameObject thing, Vector3 start) {
            Thing = thing;
            Start = start;
        }
    }

    /// <summary>
    /// The things of the loaded rooms that a player strikes, by the handle of the room (see <see cref="StruckThing"/>),
    /// for HarpoonWatch to say where they were.
    /// </summary>
    private static readonly Dictionary<int, List<StruckThing>> StruckThings = [];

    static PersonalPlaces() {
        // A room is looked through as it loads, before its things have started. One that was loaded before anything
        // was asked is looked through when one of its things is first asked about. What was in a room is forgotten
        // when the room is gone
        SceneManager.sceneLoaded += (scene, _) => LookThrough(scene);
        SceneManager.sceneUnloaded += Forget;
    }

    /// <summary>
    /// Looks through the rooms that are loaded now, and from here on every room as it loads (see the class), rather
    /// than when one of its things is first asked about, by which time they may have moved.
    /// </summary>
    public static void LookThroughLoaded() {
        for (var index = 0; index < SceneManager.sceneCount; index++) {
            LookThrough(SceneManager.GetSceneAt(index));
        }
    }

    /// <summary>
    /// Whether an object is in a place that each player has to themselves.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    public static bool Contains(GameObject gameObject) {
        LookThrough(gameObject.scene);
        if (LoadedRooms.Count > 0 && IsInOwnRoom(gameObject.scene)) {
            return true;
        }

        if (InPlace.Count == 0) {
            return false;
        }

        for (var current = gameObject.transform; current != null; current = current.parent) {
            if (InPlace.Contains(current.gameObject.GetInstanceID())) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether what is in a scene is in a room that each player has to themselves (see <see cref="Rooms"/>): in the
    /// room itself, or kept in none while the local player is in such a room.
    /// </summary>
    private static bool IsInOwnRoom(Scene scene) {
        return LoadedRooms.Contains(scene.handle) || scene.name == KeptSceneName && IsHeroInOwnRoom();
    }

    /// <summary>
    /// Whether an object is kept in none of the rooms, as the hero is and all that comes out of the pools of the game.
    /// </summary>
    public static bool IsKeptInNoRoom(GameObject gameObject) => gameObject.scene.name == KeptSceneName;

    /// <summary>
    /// Whether the local player is in a room that each player has to themselves (see <see cref="Rooms"/>).
    /// </summary>
    public static bool IsHeroInOwnRoom() => LoadedRooms.Contains(SceneManager.GetActiveScene().handle);

    /// <summary>
    /// Whether an object is in one of the things that each player has to themselves (see <see cref="Things"/>), the
    /// floors, flies and creatures of their own, rather than in a place of a game each plays on their own, whose keepers
    /// and the like may still hear both players.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    public static bool IsThingPart(GameObject gameObject) {
        LookThrough(gameObject.scene);
        if (InThing.Count == 0) {
            return false;
        }

        for (var current = gameObject.transform; current != null; current = current.parent) {
            if (InThing.Contains(current.gameObject.GetInstanceID())) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a name is that of one of the things that each player has to themselves (see <see cref="Things"/>), or
    /// starts like one, in a room: what such a thing spawns is called after it.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="scene">The room of the object with the name.</param>
    public static bool IsThingName(string name, Scene scene) {
        return IsThing(name, scene.name);
    }

    /// <summary>
    /// Finds the place that an object is under, as it stands now: an object that left its place while in use is not
    /// found in it. Meant for the objects that run a place, which stay where they are.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="place">The number of the place, which <see cref="GetParts"/> takes.</param>
    /// <returns>Whether the object is under a place.</returns>
    public static bool TryFindPlace(GameObject gameObject, out int place) {
        place = -1;
        var scene = gameObject.scene;
        LookThrough(scene);
        if (!LoadedPlaces.TryGetValue(scene.handle, out var places)) {
            return false;
        }

        for (var index = 0; index < places.Length; index++) {
            foreach (var root in places[index].Roots) {
                if (root != null && gameObject.transform.IsChildOf(root)) {
                    place = index;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the parts of a place in a loaded room, by the number each part has in every game (see
    /// <see cref="LoadedPlace.Parts"/>). A part that is gone since is null in it.
    /// </summary>
    /// <param name="scene">The room.</param>
    /// <param name="place">The number of the place (see <see cref="TryFindPlace"/>).</param>
    /// <returns>The parts, or null if the room has no such place.</returns>
    public static IReadOnlyList<GameObject>? GetParts(Scene scene, int place) {
        LookThrough(scene);
        return LoadedPlaces.TryGetValue(scene.handle, out var places) && place >= 0 && place < places.Length &&
               places[place].Parts.Count > 0
            ? places[place].Parts
            : null;
    }

    /// <summary>
    /// Finds the things of the loaded rooms that a player strikes (see <see cref="StruckThing"/>) that are near a point
    /// now, or were as their room loaded: one that died is put far away until it comes back.
    /// </summary>
    /// <param name="at">The point.</param>
    /// <param name="distance">How near.</param>
    /// <param name="into">The list to fill, emptied first.</param>
    public static void FindStruckThingsNear(Vector2 at, float distance, List<StruckThing> into) {
        into.Clear();
        var most = distance * distance;
        foreach (var things in StruckThings.Values) {
            foreach (var thing in things) {
                if (thing.Thing == null) {
                    continue;
                }

                if (((Vector2) thing.Thing.transform.position - at).sqrMagnitude <= most ||
                    ((Vector2) thing.Start - at).sqrMagnitude <= most) {
                    into.Add(thing);
                }
            }
        }
    }

    /// <summary>
    /// Takes down what is in the places and things of a room, once per loaded room.
    /// </summary>
    private static void LookThrough(Scene scene) {
        if (!scene.IsValid() || !scene.isLoaded || LookedThrough.ContainsKey(scene.handle)) {
            return;
        }

        var takenDown = new List<int>();
        LookedThrough[scene.handle] = takenDown;

        // What is kept across rooms is in none of them
        var room = scene.name;
        if (room == KeptSceneName) {
            return;
        }

        if (Rooms.Contains(room)) {
            LoadedRooms.Add(scene.handle);
        }

        LoadedPlace[]? places = null;
        foreach (var top in scene.GetRootGameObjects()) {
            for (var index = 0; index < Places.Length; index++) {
                foreach (var path in Places[index]) {
                    if (top.name != path[0]) {
                        continue;
                    }

                    var root = top.transform;
                    for (var step = 1; step < path.Length && root != null; step++) {
                        root = root.Find(path[step]);
                    }

                    if (root == null) {
                        continue;
                    }

                    places ??= Places.Select(_ => new LoadedPlace()).ToArray();
                    places[index].Roots.Add(root);
                    TakeDown(root, takenDown, places[index].Parts, false);
                }
            }

            top.GetComponentsInChildren(true, Parts);
            foreach (var part in Parts) {
                if (!IsThing(part.name, room) || part.parent != null && Array.Exists(
                        OnlyAtTheTop, start => part.name.StartsWith(start, StringComparison.Ordinal)
                    )) {
                    continue;
                }

                TakeDown(part, takenDown, null, true);
                if (part.TryGetComponent<HealthManager>(out _)) {
                    if (!StruckThings.TryGetValue(scene.handle, out var struck)) {
                        StruckThings[scene.handle] = struck = [];
                    }

                    struck.Add(new StruckThing(part.gameObject, part.position));
                }
            }
        }

        Parts.Clear();
        if (places != null) {
            LoadedPlaces[scene.handle] = places;
        }
    }

    /// <summary>
    /// Takes down an object and everything under it, numbering them as parts of a place when it is one.
    /// </summary>
    private static void TakeDown(Transform root, List<int> takenDown, List<GameObject>? placeParts, bool thing) {
        foreach (var part in root.GetComponentsInChildren<Transform>(true)) {
            var id = part.gameObject.GetInstanceID();
            if (InPlace.Add(id)) {
                takenDown.Add(id);
            }

            if (thing) {
                InThing.Add(id);
            }

            placeParts?.Add(part.gameObject);
        }
    }

    /// <summary>
    /// Whether an object of this name in this room is one of <see cref="Things"/>.
    /// </summary>
    private static bool IsThing(string name, string room) {
        foreach (var start in NotThings) {
            if (name.StartsWith(start, StringComparison.Ordinal)) {
                return false;
            }
        }

        foreach (var start in Things) {
            if (name.StartsWith(start, StringComparison.Ordinal)) {
                return !ThingRooms.TryGetValue(start, out var onlyRoom) || onlyRoom == room;
            }
        }

        return false;
    }

    /// <summary>
    /// Forgets what was taken down in a room that is gone.
    /// </summary>
    private static void Forget(Scene scene) {
        LoadedRooms.Remove(scene.handle);
        LoadedPlaces.Remove(scene.handle);
        StruckThings.Remove(scene.handle);
        if (!LookedThrough.TryGetValue(scene.handle, out var takenDown)) {
            return;
        }

        LookedThrough.Remove(scene.handle);
        foreach (var id in takenDown) {
            InPlace.Remove(id);
            InThing.Remove(id);
        }
    }
}
