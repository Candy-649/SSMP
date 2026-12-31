using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Save;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The values of variables of a state machine that go along with what another game is told of it: what the state that a
/// creature leaves worked out, with the step of the scene host's creature (see CoopSave.OwnCreatures); what a part of a
/// creature set on one of its state machines along with the event that it told it, like where the thing it caught was,
/// which a tendril puts on the creature before it tells the creature to reel the thing in (see <see cref="SetBy"/>); an
/// object placed in the room that it picked, like the platform nearest the player that a creature comes up out of, by
/// its path there (see <see cref="RoomObject"/>); the creature that an ally fights (see
/// <see cref="FoughtCreature"/>); how long it is until a time of the game's own clock (see
/// <see cref="TimesHeldBy"/>); and where a piece of a creature that it let go into the room stands (see
/// <see cref="PlacedAt"/>).
/// </summary>
internal sealed class ToldValues {
    /// <summary>
    /// No values.
    /// </summary>
    public static readonly ToldValues None = new([]);

    /// <summary>
    /// The most values that are sent.
    /// </summary>
    private const int MaxValues = byte.MaxValue;

    /// <summary>
    /// The fields of the actions that set a variable of another FSM, by the type of the action, or null for a type
    /// without them.
    /// </summary>
    private static readonly Dictionary<Type, (FieldInfo Target, FieldInfo FsmName, FieldInfo VariableName)?>
        SetterFields = new();

    /// <summary>
    /// The fields of each kind of action in which it stores an object that it found, by type (see
    /// <see cref="ObjectsStoredBy"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ObjectStoreFields = new();

    /// <summary>
    /// The fields of each kind of action in which it is given an object, by type (see <see cref="OwnPiecesHeldBy"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ObjectFields = new();

    /// <summary>
    /// The variables of each state machine that hold a time of the game's own clock (see <see cref="TimesHeldBy"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<string>> TimesHeld = new();

    /// <summary>
    /// The numbers, points, switches and texts that each state machine of a creature held as the room loaded it, by the
    /// name of their variable (see <see cref="NoteLoaded"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, Dictionary<string, object>> Loaded = new();

    /// <summary>
    /// The names of the variables of each state machine in which it keeps what it found of this game's own player (see
    /// <see cref="FoundOfPlayer"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<string>> OfPlayer = new();

    /// <summary>
    /// The names of the variables by which each state machine picks an object by counting (see
    /// <see cref="PickedByCount"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<string>> CountedPicks = new();

    /// <summary>
    /// The values, by the name of their variable.
    /// </summary>
    private readonly List<(string Name, object Value)> _values;

    private ToldValues(List<(string Name, object Value)> values) {
        _values = values;
    }

    /// <summary>
    /// The names of the variables that the values are of.
    /// </summary>
    public IEnumerable<string> Names => _values.Select(value => value.Name);

    /// <summary>
    /// The names of the variables of an FSM that a part set on it in the state from which it told that FSM an event:
    /// those that the actions of that state which set variables of the FSM set.
    /// </summary>
    /// <param name="sender">The FSM of the part.</param>
    /// <param name="target">The object of the FSM that was told.</param>
    /// <param name="told">The FSM that was told.</param>
    public static IEnumerable<string> SetBy(HutongGames.PlayMaker.Fsm sender, GameObject target, PlayMakerFSM told) {
        if (sender.ActiveState is not { } state) {
            yield break;
        }

        foreach (var action in state.Actions) {
            // The actions that read a variable of another FSM have the same fields
            if (action == null || !action.GetType().Name.StartsWith("SetFsm", StringComparison.Ordinal) ||
                GetSetterFields(action.GetType()) is not { } fields ||
                fields.Target.GetValue(action) is not FsmOwnerDefault owner ||
                sender.GetOwnerDefaultTarget(owner) != target) {
                continue;
            }

            // An action without the name of an FSM sets the first FSM of the object
            var fsmName = (fields.FsmName.GetValue(action) as FsmString)?.Value;
            if (string.IsNullOrEmpty(fsmName) ? target.GetComponent<PlayMakerFSM>() != told : fsmName != told.FsmName) {
                continue;
            }

            if ((fields.VariableName.GetValue(action) as FsmString)?.Value is { Length: > 0 } name) {
                yield return name;
            }
        }
    }

    /// <summary>
    /// Takes the values that the given variables of an FSM hold, of those of a kind that is sent.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="names">The names of the variables.</param>
    /// <param name="fought">The names of those in which it keeps the creature that it fights (see
    /// <see cref="FoughtCreature"/>).</param>
    /// <param name="placed">The names of those that hold an object that goes where it stands here (see
    /// <see cref="PlacedAt"/>).</param>
    public static ToldValues Of(
        HutongGames.PlayMaker.Fsm fsm,
        IEnumerable<string> names,
        ICollection<string>? fought = null,
        IEnumerable<string>? placed = null
    ) {
        var values = new List<(string Name, object Value)>();
        foreach (var name in names) {
            if (values.Count >= MaxValues) {
                break;
            }

            var variable = fsm.Variables.GetVariable(name);
            var value = fought?.Contains(name) == true && variable is FsmGameObject creature
                ? FoughtCreature.Of(creature.Value)
                : variable is FsmFloat time && TimesHeldBy(fsm).Contains(name)
                    ? new TimeLeft(time.Value - Time.time)
                    : ValueOf(variable);
            if (value != null) {
                values.Add((name, value));
            }
        }

        // After what each variable holds, which the other game sets first
        foreach (var name in placed ?? []) {
            if (values.Count >= MaxValues) {
                break;
            }

            if (fsm.Variables.FindFsmGameObject(name) is { Value: { } thing } && thing != null) {
                values.Add((name, new PlacedAt(thing.transform.position)));
            }
        }

        return values.Count == 0 ? None : new ToldValues(values);
    }

    /// <summary>
    /// Sets the values on the FSM of the same creature in this game, on the variables of the same name and kind.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="only">The names of the variables to set, or null for all.</param>
    public void ApplyTo(HutongGames.PlayMaker.Fsm fsm, ICollection<string>? only = null) {
        var variables = fsm.Variables;
        foreach (var (name, value) in _values) {
            if (only != null && !only.Contains(name)) {
                continue;
            }

            switch (value) {
                case float number when variables.FindFsmFloat(name) is { } variable:
                    variable.Value = number;
                    break;
                case TimeLeft time when variables.FindFsmFloat(name) is { } variable:
                    variable.Value = Time.time + time.Seconds;
                    break;
                case int number when variables.FindFsmInt(name) is { } variable:
                    variable.Value = number;
                    break;
                case bool flag when variables.FindFsmBool(name) is { } variable:
                    variable.Value = flag;
                    break;
                case string text when variables.FindFsmString(name) is { } variable:
                    variable.Value = text;
                    break;
                case Vector2 vector when variables.FindFsmVector2(name) is { } variable:
                    variable.Value = vector;
                    break;
                case Vector3 vector when variables.FindFsmVector3(name) is { } variable:
                    variable.Value = vector;
                    break;
                case RoomObject thing when variables.FindFsmGameObject(name) is { } variable &&
                                           OwnCreatures.FindTold(thing.Scene, thing.Path) is { } found:
                    if (variable.Value != found) {
                        Logger.Info(
                            $"[Told values] '{fsm.GameObject.name}' '{fsm.Name}' holds '{found.name}' in '{name}' as " +
                            $"told, rather than '{(variable.Value != null ? variable.Value.name : "nothing")}'"
                        );
                    }

                    variable.Value = found;
                    break;
                case FoughtCreature creature when variables.FindFsmGameObject(name) is { } variable:
                    var here = creature.Find();
                    if (here != variable.Value) {
                        Logger.Info(
                            $"[Own creatures] '{fsm.GameObject.name}' fights " + (
                                here != null ? $"'{here.name}' as in the scene host's game"
                                : creature.Place.Length == 0 ? "nothing, as in the scene host's game"
                                : $"nothing: what it fights in the scene host's game, '{creature.Place}', is not here"
                            )
                        );
                    }

                    variable.Value = here;
                    break;
                case PlacedAt placed when variables.FindFsmGameObject(name) is { Value: { } thing } && thing != null:
                    var away = Vector3.Distance(thing.transform.position, placed.Position);
                    if (away >= 0.05f) {
                        Logger.Info(
                            $"[Told values] '{fsm.GameObject.name}' '{fsm.Name}' puts '{thing.name}', which it holds " +
                            $"in '{name}', where it was told it stands, {away:F1} from where it stood here"
                        );
                    }

                    thing.transform.position = placed.Position;
                    break;
            }
        }
    }

    /// <summary>
    /// Puts the values on a state machine of a creature of a player who has just come in, and the rest of its numbers,
    /// points and switches back to what the room loaded them with, which they are in the game that told it: its own may
    /// have changed them in the moment that it ran here by itself (see <see cref="KeptBy"/>).
    /// </summary>
    public void ApplyAtJoin(HutongGames.PlayMaker.Fsm fsm) {
        if (Loaded.TryGetValue(fsm, out var loaded)) {
            var told = Names.ToHashSet();
            foreach (var variable in KeptIn(fsm)) {
                if (!told.Contains(variable.Name) && loaded.TryGetValue(variable.Name, out var was)) {
                    variable.RawValue = was;
                }
            }
        }

        ApplyTo(fsm);
    }

    /// <summary>
    /// The names of the variables of an FSM that hold a time of the game's own clock, how long that game has run, like
    /// from when on a pilgrim may leap at a player again: those that an action sets to some time from now, and another
    /// checks (TimeLimitCheck). They go as how long it is until then. Sent as they are, the clock of one game was read
    /// by that of another, which had run for longer or shorter: a creature could strike at once there, or not for as
    /// long as the two were apart (two test games, 12-23, where a pilgrim leapt at every look in the game that
    /// followed, and was put back each time).
    /// </summary>
    public static HashSet<string> TimesHeldBy(HutongGames.PlayMaker.Fsm fsm) {
        return TimesHeld.GetValue(fsm, each => each.States.SelectMany(state => state.Actions).Select(
            action => action switch {
                TimeLimitSet set => set.storeValue,
                TimeLimitSetV2 set => set.StoreValue,
                TimeLimitSetRandom set => set.StoreValue,
                _ => null
            }
        ).OfType<FsmFloat>().Select(time => time.Name).ToHashSet());
    }

    /// <summary>
    /// The names of the variables of a state machine in which it keeps what it picks by counting on from one pick to
    /// the next, like the point of its round that a flyer makes for (GetChildNum, ArrayGetNext), and of the numbers and
    /// switches that it counts by, like which way round it goes. They go with every step of the creature, and the game
    /// that takes the step, or got to it by itself, goes on from them: each game counts by itself, and one that had
    /// gone a round more than the other made for another point than there at each pick from then on, through the same
    /// states. A dragonfly of the clover woods was up to 10.6 from where it was in the other game for 20 s that way
    /// (two test games, 2027-01-01).
    /// </summary>
    public static HashSet<string> PickedByCount(HutongGames.PlayMaker.Fsm fsm) {
        return CountedPicks.GetValue(fsm, each => {
            var actions = each.States.SelectMany(state => state.Actions).ToList();
            var names = new HashSet<string>();
            foreach (var pick in actions.Where(
                         action => action is HutongGames.PlayMaker.Actions.GetChildNum or
                             HutongGames.PlayMaker.Actions.ArrayGetNext
                     )) {
                names.UnionWith(Action.FsmReader.ValueVariablesOf(pick));
                names.UnionWith(Action.FsmReader.ValueVariablesStoredBy(pick));
                names.UnionWith(ObjectsStoredBy(pick));
            }

            // What works one of those numbers out works with others that go on from pick to pick as well
            for (var known = -1; known != names.Count;) {
                known = names.Count;
                foreach (var action in actions) {
                    if (Action.FsmReader.ValueVariablesStoredBy(action).Any(names.Contains)) {
                        names.UnionWith(Action.FsmReader.ValueVariablesOf(action));
                    }
                }
            }

            return names;
        });
    }

    /// <summary>
    /// Notes what the variables of a state machine of a creature hold as the room loaded it, before it runs (see
    /// <see cref="KeptBy"/>).
    /// </summary>
    public static void NoteLoaded(HutongGames.PlayMaker.Fsm fsm) {
        var loaded = new Dictionary<string, object>();
        foreach (var variable in NumbersOf(fsm)) {
            loaded[variable.Name] = ValueOf(variable)!;
        }

        Loaded.Remove(fsm);
        Loaded.Add(fsm, loaded);
    }

    /// <summary>
    /// The names of the variables of a state machine of a creature in which it keeps what it did so far, which one who
    /// comes in later never saw it do: the numbers, points, switches and texts that are others than as the room loaded
    /// it, like that a boss is in its second phase, but for what it found of this game's own player, the pieces of the
    /// creature that it changes for others, like the point that it flies to next, and the objects that it picked at
    /// random or as the nearest. The state that it is in works with some of them alone: a flyer that slowed down at one
    /// end of its round flew back to that end for one who came in then, up to 6.6 from the one in the room (two test
    /// games, 12-23), and a boss that goes after them, whose game runs it from then on, would have none of its phases
    /// behind it.
    /// </summary>
    public static IEnumerable<string> KeptBy(HutongGames.PlayMaker.Fsm fsm) {
        Loaded.TryGetValue(fsm, out var loaded);
        foreach (var variable in KeptIn(fsm)) {
            if (loaded == null || !loaded.TryGetValue(variable.Name, out var was) || !ValueOf(variable)!.Equals(was)) {
                yield return variable.Name;
            }
        }

        foreach (var action in fsm.States.SelectMany(state => state.Actions)) {
            var picked = SharedDice.Rolls(action) || action is HutongGames.PlayMaker.Actions.FindClosest
                ? ObjectsStoredBy(action)
                : [];
            foreach (var name in OwnPiecesHeldBy(action, true).Concat(picked)) {
                yield return name;
            }
        }
    }

    /// <summary>
    /// The variables of a state machine that hold a number, a point, a switch or a text.
    /// </summary>
    private static IEnumerable<NamedVariable> NumbersOf(HutongGames.PlayMaker.Fsm fsm) {
        return fsm.Variables.GetAllNamedVariables().Where(
            variable => variable is FsmFloat or FsmInt or FsmBool or FsmString or FsmVector2 or FsmVector3
        );
    }

    /// <summary>
    /// The variables of a state machine that a player who comes in takes from the game in the room (see
    /// <see cref="KeptBy"/>): all of <see cref="NumbersOf"/> but those that hold what it found of a game's own player.
    /// </summary>
    private static IEnumerable<NamedVariable> KeptIn(HutongGames.PlayMaker.Fsm fsm) {
        return NumbersOf(fsm).Where(variable => !FoundOfPlayer(fsm).Contains(variable.Name));
    }

    /// <summary>
    /// The names of the variables of a state machine in which it keeps what it found of this game's own player, like
    /// how many rosaries a thief may take or whether they have a tool on (GetPlayerDataInt, CheckIfToolEquipped).
    /// </summary>
    private static HashSet<string> FoundOfPlayer(HutongGames.PlayMaker.Fsm fsm) {
        return OfPlayer.GetValue(fsm, each => each.States.SelectMany(state => state.Actions).Where(
            action => action.GetType().Name is { } kind &&
                      (kind.StartsWith("GetPlayerData", StringComparison.Ordinal) ||
                       kind.StartsWith("CheckIfTool", StringComparison.Ordinal))
        ).SelectMany(Action.FsmReader.ValueVariablesStoredBy).ToHashSet());
    }

    /// <summary>
    /// The names of the variables of its FSM in which an action stores an object that it found, like the nearest of a
    /// kind (see CoopSave.OwnCreatures).
    /// </summary>
    public static IEnumerable<string> ObjectsStoredBy(FsmStateAction action) {
        var type = action.GetType();
        if (!ObjectStoreFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.FieldType == typeof(FsmGameObject) &&
                         field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)
            );
            ObjectStoreFields[type] = fields;
        }

        foreach (var field in fields) {
            if (field.GetValue(action) is FsmGameObject { UseVariable: true, Name.Length: > 0 } variable) {
                yield return variable.Name;
            }
        }
    }

    /// <summary>
    /// The names of the variables of its FSM that an action is given an object in, which hold something of a creature
    /// that every game runs by itself, like the point that a flying creature makes for on its round, which it changes
    /// for the other at each end of it (see OwnCreatures.PieceOf). A step of the scene host's that set a member's
    /// creature where that one was, at the far end of its round, left its point as it was: the two flew to opposite
    /// ends, and swapped at each end, the member's put 8 units back at each (the user's log of 11-28, 16:40:28 to
    /// 16:40:34, the flying feeders of Dust_02). So are those given it through a slot of any kind, by which an action
    /// hands out what it picked, like the next point of the round that ArrayGetNext picks by a count that it keeps
    /// inside itself, which each game counts by itself: the flyer of the bone town that patrols up high flew to its
    /// own next point in a game that had come in on it at another point of its round, and was put back 18.0 at its next
    /// point (the user's log of 12-01, 20:10:40.937 and 20:10:43.582).
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="changed">Whether only the variables count that the action puts another object into.</param>
    public static IEnumerable<string> OwnPiecesHeldBy(FsmStateAction action, bool changed = false) {
        var type = action.GetType();
        if (!ObjectFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.FieldType == typeof(FsmGameObject) || field.FieldType == typeof(FsmVar)
            );
            ObjectFields[type] = fields;
        }

        foreach (var field in fields) {
            var held = field.GetValue(action) switch {
                FsmGameObject given when changed && !(action is HutongGames.PlayMaker.Actions.SetGameObject set &&
                                                      ReferenceEquals(set.variable, given)) => null,
                FsmGameObject { UseVariable: true, Name.Length: > 0 } variable => variable,
                FsmVar { useVariable: true, variableName.Length: > 0 } slot =>
                    action.Fsm.Variables.FindFsmGameObject(slot.variableName),
                _ => null
            };
            if (held is { Value: { } thing } && thing != null && OwnCreatures.PieceOf(thing) != null) {
                yield return held.Name;
            }
        }
    }

    /// <summary>
    /// Writes the values.
    /// </summary>
    public void Write(BinaryWriter writer) {
        writer.Write((byte) _values.Count);
        foreach (var (name, value) in _values) {
            writer.Write(name);
            switch (value) {
                case float number:
                    writer.Write((byte) VariableType.Float);
                    writer.Write(number);
                    break;
                case int number:
                    writer.Write((byte) VariableType.Int);
                    writer.Write(number);
                    break;
                case bool flag:
                    writer.Write((byte) VariableType.Bool);
                    writer.Write(flag);
                    break;
                case string text:
                    writer.Write((byte) VariableType.String);
                    writer.Write(text);
                    break;
                case Vector2 vector:
                    writer.Write((byte) VariableType.Vector2);
                    writer.Write(vector.x);
                    writer.Write(vector.y);
                    break;
                case Vector3 vector:
                    writer.Write((byte) VariableType.Vector3);
                    writer.Write(vector.x);
                    writer.Write(vector.y);
                    writer.Write(vector.z);
                    break;
                case RoomObject thing:
                    writer.Write((byte) VariableType.GameObject);
                    writer.Write(thing.Scene);
                    writer.Write(thing.Path);
                    break;
                // Under the kind of a variable of a colour, which no other value is sent as
                case TimeLeft time:
                    writer.Write((byte) VariableType.Color);
                    writer.Write(time.Seconds);
                    break;
                // Under the kind of a variable of any object, which no other value is sent as
                case FoughtCreature creature:
                    writer.Write((byte) VariableType.Object);
                    writer.Write(creature.Scene);
                    writer.Write(creature.Place);
                    break;
                // Under the kind of a variable of a rectangle, which no other value is sent as
                case PlacedAt placed:
                    writer.Write((byte) VariableType.Rect);
                    writer.Write(placed.Position.x);
                    writer.Write(placed.Position.y);
                    writer.Write(placed.Position.z);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads values that <see cref="Write"/> wrote.
    /// </summary>
    /// <exception cref="IOException">The values are cut short or of a kind that is never written.</exception>
    public static ToldValues Read(BinaryReader reader) {
        var count = reader.ReadByte();
        var values = new List<(string Name, object Value)>(count);
        for (var i = 0; i < count; i++) {
            var name = reader.ReadString();
            object value = (VariableType) reader.ReadByte() switch {
                VariableType.Float => reader.ReadSingle(),
                VariableType.Int => reader.ReadInt32(),
                VariableType.Bool => reader.ReadBoolean(),
                VariableType.String => reader.ReadString(),
                VariableType.Vector2 => new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                VariableType.Vector3 => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                VariableType.GameObject => new RoomObject(reader.ReadString(), reader.ReadString()),
                VariableType.Color => new TimeLeft(reader.ReadSingle()),
                VariableType.Object => new FoughtCreature(reader.ReadString(), reader.ReadString()),
                VariableType.Rect => new PlacedAt(
                    new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())
                ),
                var kind => throw new IOException($"A told value of the kind {kind} is never written")
            };
            values.Add((name, value));
        }

        return values.Count == 0 ? None : new ToldValues(values);
    }

    /// <summary>
    /// The value of a variable of a kind that is sent, or null.
    /// </summary>
    private static object? ValueOf(NamedVariable? variable) {
        return variable switch {
            FsmFloat number => number.Value,
            FsmInt number => number.Value,
            FsmBool flag => flag.Value,
            FsmString text => text.Value ?? "",
            FsmVector2 vector => vector.Value,
            FsmVector3 vector => vector.Value,
            FsmGameObject { Value: { } thing } when thing != null => RoomObject.Of(thing),
            _ => null
        };
    }

    /// <summary>
    /// How long it is until a time of the game's own clock, below nothing for one that is past (see
    /// <see cref="TimesHeldBy"/>).
    /// </summary>
    private sealed record TimeLeft(float Seconds);

    /// <summary>
    /// An object placed in the room, by its scene and its path there (see ScenePath), which finds the same object in
    /// every game.
    /// </summary>
    private sealed record RoomObject(string Scene, string Path) {
        /// <summary>
        /// The object as one placed in the room, or null for one that is not: a player, kept across rooms, or one made
        /// as the room went on, which each game makes by itself. A creature that every game runs by itself, and what
        /// hung under one as the room loaded it, goes by its place then, wherever it hangs now (see
        /// OwnCreatures.PathOf).
        /// </summary>
        public static RoomObject? Of(GameObject thing) {
            if (!thing.scene.IsValid() || thing.scene.name == "DontDestroyOnLoad") {
                return null;
            }

            var (scene, path) = OwnCreatures.PathOf(thing) ?? (thing.scene.name, ScenePath.Get(thing.transform));
            return path.Contains("(Clone)") ? null : new RoomObject(scene, path);
        }
    }

    /// <summary>
    /// Where a piece of a creature that every game runs by itself stood that it let go into the room, which the state
    /// that its state machine left put somewhere, under the name of the variable that holds it (see CoopSave's
    /// PiecesPutBy). Each game holds its own of it in that variable, and the other game puts its own there. The
    /// grasshopper of the clover woods casts rays from a mark that it puts on the player it goes after, and pushes the
    /// mark out only once they hit nothing: the user's game had its rays hit where those of the partner's game did not,
    /// stopped there for the scene host's step, which went on, and teleported onto the mark where it lay, on the
    /// partner, beside whom the user stood and was hurt, 8.4 from where it came out in her game (both logs of 12-01,
    /// 22:13:43.476 and 22:13:44.007; the user, 12-03).
    /// </summary>
    private sealed record PlacedAt(Vector3 Position);

    /// <summary>
    /// The creature that a creature that fights the room's creatures beside the players picked to fight (see
    /// CoopSave.OwnFighters), by its scene and a name that finds it in every game: that of a creature that every game
    /// runs by itself (see OwnCreatures.PathOf), or its path in the room; an empty one for no creature.
    /// </summary>
    private sealed record FoughtCreature(string Scene, string Place) {
        /// <summary>
        /// The creature as one fought, an empty one for none, or null for one that has no such name: kept across rooms,
        /// or made as the room went on by one game alone, which leaves the creature that this game's picked.
        /// </summary>
        public static FoughtCreature? Of(GameObject? thing) {
            if (thing == null) {
                return new FoughtCreature("", "");
            }

            if (OwnCreatures.PathOf(thing) is { } own) {
                return new FoughtCreature(own.Scene, own.Path);
            }

            return RoomObject.Of(thing) is { } placed ? new FoughtCreature(placed.Scene, placed.Path) : null;
        }

        /// <summary>
        /// The creature here, or null for none, or for one that is not here.
        /// </summary>
        public GameObject? Find() {
            return Place.Length == 0 ? null
                : OwnCreatures.FindTold(Scene, Place);
        }
    }

    /// <summary>
    /// The fields of an action that sets a variable of another FSM: the object of that FSM, its name and the name of the
    /// variable, or null for an action without them.
    /// </summary>
    private static (FieldInfo Target, FieldInfo FsmName, FieldInfo VariableName)? GetSetterFields(Type type) {
        if (SetterFields.TryGetValue(type, out var fields)) {
            return fields;
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var target = type.GetField("gameObject", flags);
        var fsmName = type.GetField("fsmName", flags);
        var variableName = type.GetField("variableName", flags);
        fields = target?.FieldType == typeof(FsmOwnerDefault) && fsmName?.FieldType == typeof(FsmString) &&
                 variableName?.FieldType == typeof(FsmString)
            ? (target, fsmName, variableName)
            : null;
        SetterFields[type] = fields;
        return fields;
    }
}
