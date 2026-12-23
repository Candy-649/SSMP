using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace

/// <summary>
/// The parts of the room that a creature that every game runs by itself picks by where a player is and tells, like the
/// spike floor that the boss at the end of the second act lifts, the one nearest the player it goes after. Each game
/// picked by where it has that player, a little behind where they are in another game, and would lift another floor
/// where the player stood between two. What looks at a player is the scene host's move (USER 11-16 "看人的就房主传过来
/// 招式"; USER 11-17 "我现在很怀疑你丝线和手之类的怎么写的（"): the scene host's game picks the part and tells it, and
/// tells the others which part it told, with how many things its state machine had told before, so that the part
/// rolls under the same name there (see SharedDice.NextTellName). A game that follows it goes into the state that
/// picks as the scene host's step comes, right before which part comes (see CoopSave.OnOwnCreatureStep), tells none
/// of the parts it picks so itself, and tells the one that the scene host's game picked as it is told (review: it
/// went into the second pick of a move by itself, before or after the word came, and what it told until the word
/// came was named by one less).
///
/// A child of an object of the room that a creature picks at random and then tells something, like the wasp that the
/// hive takes out of those that lie in it to send it out, or goes to, like the place of the maze where the ghost cut
/// down comes back (see <see cref="ChildPicksIn"/>), every game picks by itself, by the same dice from all the
/// children of the object in the order of their numbers, as from a line (see <see cref="PickFromLine"/>; USER 12-08
/// "试试吧，改一下", of picking such a child by the same dice in every game, as the barbs of D152). So does the summoner of
/// the fights with the giant bone flyer, which every game runs by itself (see CoopSave.OwnSummoners).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells which part of the room the creature
    /// told in the scene host's game, which it picked by where a player is (see <see cref="TellOwnPick"/>).
    /// </summary>
    private const ushort OwnPickPart = 7;

    /// <summary>
    /// The fields of each kind of action through which it looks at an object or keeps one (see
    /// <see cref="PickedByPlayer"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> PickFields = new();

    /// <summary>
    /// The variable through which each action of a creature that every game runs by itself, or of a part of it, that
    /// this game looked at tells a part of the room which it picked by where a player is, or null for one that tells
    /// no such part (see <see cref="PickOf"/>).
    /// </summary>
    private readonly Dictionary<FsmStateAction, string?> _picks = new();

    /// <summary>
    /// How many things the state machine of the action that tells a part that its creature picked had told before it,
    /// in the scene host's game, from just before the action tells it to just after (see <see cref="OwnPickOf"/>).
    /// </summary>
    private int _pickTells;

    /// <summary>
    /// Whether each object that a creature that every game runs by itself picks a child of by a roll is a line (see
    /// <see cref="IsLine"/>): one whose children leave it and come back, each to the end of it, like the barbs that a
    /// boss throws out of their folder and takes back as each has burst. Each game had the line in an order of its own
    /// once two came back in another order than there, and the same roll picked another child: the 27th barb was
    /// another in the two games, and so was nearly each one after, which flew elsewhere (both logs of 12-06,
    /// 21:31:42.722). A roll picks from all the children of the line, out of it or in it, in the order of their
    /// numbers, and rolls again while the one it came to is out (see <see cref="PickFromLine"/>). In place of the line
    /// put in the order of the numbers of the children in it before each roll (ee5cfd22), where one more in it in one
    /// game moved the roll onto another child there, and before that of the order that the scene host's game told at
    /// each return there (e0c6954).
    /// </summary>
    private static readonly Dictionary<GameObject, bool> Lines = new();

    /// <summary>
    /// All the children of each line that a creature picked from by a roll here, out of it or in it, each with its whole
    /// name, its name without its number and the number (see <see cref="NumberOf"/>), in the order of their numbers, and
    /// the same children as a set: each one that left it, from before the first pick on (see
    /// <see cref="NoteLineMove"/>), those in it as it was first picked from, and each other one as it is first found in
    /// it (see <see cref="PickAmongAll"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, (List<(GameObject Child, string Whole, string Name, int Number)> All,
        HashSet<GameObject> Known)> LineMembers = new();

    /// <summary>
    /// When each child that left a line did, by the time of the game, to say how long it was out as it comes back (see
    /// <see cref="NoteLineMove"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, float> LeftLines = new();

    /// <summary>
    /// Whether an action of a creature that every game runs by itself, or of a part of it, tells a part of the room
    /// that it picked by where a player is (see ToldParts.OwnPick): true in a game that does not follow the scene
    /// host's, which tells it, false in one that does, which tells the part that the scene host's game picked instead,
    /// and null for any other action.
    /// </summary>
    private bool? OwnPickOf(FsmStateAction action) {
        if (OwnCreatures.Count == 0 || action.Fsm is not { } fsm || fsm.GameObject is not { } teller ||
            teller == null || !OwnCreatures.RollsUnderPlace(teller) || PickOf(action) == null) {
            return null;
        }

        if (OwnCreatures.FollowsSceneHost(teller)) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(teller)}' would tell a part that it picked by where a " +
                $"player is from '{action.State.Name}' of '{fsm.Name}' here, and tells the one that the scene host's " +
                "game picks"
            );
            return false;
        }

        SharedDice.NameOwn(teller);
        _pickTells = SharedDice.TellsOf(fsm);
        return true;
    }

    /// <summary>
    /// Tells the members in the room which part of the room a creature that every game runs by itself told just now in
    /// the scene host's game, which it picked by where a player is, and how many things its state machine had told
    /// before (see <see cref="OwnPickOf"/>), for theirs to tell the same part (see <see cref="TakeOwnPick"/>).
    /// </summary>
    private void TellOwnPick(FsmStateAction action) {
        var fsm = action.Fsm;
        var teller = fsm.GameObject;
        var variable = PickOf(action)!;
        if (fsm.Variables.GetFsmGameObject(variable).Value is not { } told || told == null) {
            return;
        }

        var place = OwnCreatures.PlaceOf(teller);
        var path = ScenePath.Get(told.transform);
        Logger.Info(
            $"[Own creatures] '{place}' told '{path}' from '{action.State.Name}' of '{fsm.Name}', a part that it " +
            "picked by where a player is, as the members in the room are told"
        );
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = teller.scene.name,
            ObjectPath = place,
            FsmName = MachineKeys.Of(fsm),
            StateName = action.State.Name,
            PartCount = OwnPickPart,
            Amounts = [_pickTells],
            Names = [path, variable],
            Values = [MachineKeys.PlaceOf(action)]
        });
    }

    /// <summary>
    /// Has a creature that every game runs by itself, or a part of it, tell the part of the room that theirs picked by
    /// where a player is and told in the scene host's game (see <see cref="TellOwnPick"/>), as the action that told it
    /// there does, after as many things told as there, so that the part rolls under the same name.
    /// </summary>
    private void TakeOwnPick(ClientPlayerData player, GameObject teller, CoopSaveUpdate update) {
        var fsm = MachineKeys.FindOn(teller, update.FsmName)!.Fsm;
        var action = fsm.GetState(update.StateName).Actions[(int) update.Values[0]];
        var (eventTarget, eventName, _) = TellOf(action);
        if (ScenePath.Find(update.Names[0], update.Scene) is not { } told) {
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' told '{update.Names[0]}' in {player.Username}'s game, which " +
                "is not here"
            );
            return;
        }

        fsm.Variables.GetFsmGameObject(update.Names[1]).Value = told;
        SharedDice.NameOwn(teller);
        SharedDice.SetTells(fsm, update.Amounts[0]);
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' tells '{update.Names[0]}' from '{update.StateName}' of " +
            $"'{fsm.Name}' here, the part that it picked by where a player is in {player.Username}'s game"
        );
        fsm.Event(eventTarget, eventName);
    }

    /// <summary>
    /// The variable through which an action tells a part of the room that its creature picked by where a player is
    /// (see <see cref="PickedVariable"/>, <see cref="PickedByPlayer"/>), or null for an action that tells no such part,
    /// found once for each action.
    /// </summary>
    private string? PickOf(FsmStateAction action) {
        if (!_picks.TryGetValue(action, out var variable)) {
            variable = PickedVariable(action) is { } held && PickedByPlayer(action, held) ? held : null;
            _picks[action] = variable;
        }

        return variable;
    }

    /// <summary>
    /// Whether a state of a creature that every game runs by itself, or of a part of it, tells a part of the room which
    /// it picked by where a player is (see <see cref="PickOf"/>).
    /// </summary>
    private bool PicksAPart(FsmState state) {
        foreach (var action in state.Actions) {
            if (PickOf(action) != null) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The numbers in a state of the actions that pick a child of an object at random into a variable through which a
    /// later action of the state tells it something, at once or a moment later, like the roar of the boss that sends
    /// out spears, or puts the creature at it, or moves it (see <see cref="PlacedVariable"/>), like the place of the
    /// maze where the ghost cut down comes back, which it takes out of the places left for the others. Each game had
    /// the children of such an object in an order of its own, and others than another game for a moment, as those that
    /// leave it and come back do so at other moments in each, and picked another from the same roll: the giant bone
    /// flyer of the second fight sent its own pick and the scene host's out of its pack in every game, and the hive
    /// sent out a wasp of those that lay in it here and another there (review of 81641bc and 11b3429). Every game picks
    /// such a child from all the children of the object in the order of their numbers, as from a line (see
    /// <see cref="PickFromLine"/>), in place of the child that the scene host's game picked, which the step told
    /// (b48cf5a until 12-08), and for which every game that follows waited.
    /// </summary>
    private static IEnumerable<int> ChildPicksIn(FsmState state) {
        var actions = state.Actions;
        for (var i = 0; i < actions.Length; i++) {
            if (actions[i] is not GetRandomChild {
                    Enabled: true, storeResult: { UseVariable: true, Name.Length: > 0 } kept
                }) {
                continue;
            }

            for (var j = i + 1; j < actions.Length; j++) {
                if (actions[j].Enabled &&
                    (PickedVariable(actions[j], true) == kept.Name || PlacedVariable(actions[j]) == kept.Name)) {
                    yield return i;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Whether an object is a line (see <see cref="Lines"/>): a child of it has a state machine that puts that child
    /// under another parent itself, out of the object or back into it. A state machine whose actions cannot be read yet,
    /// as its object never woke, is not read (see BossRoomCoop.IsReadable), and an object found no line while one is
    /// asked again later (review of bf533e2).
    /// </summary>
    private static bool IsLine(GameObject folder) {
        if (Lines.TryGetValue(folder, out var line)) {
            return line;
        }

        var unread = false;
        foreach (Transform child in folder.transform) {
            if (PutsItselfElsewhere(child.gameObject, ref unread)) {
                line = true;
                break;
            }
        }

        if (line || !unread) {
            Lines[folder] = line;
        }

        return line;
    }

    /// <summary>
    /// Whether a state machine of an object puts it under another parent itself (see <see cref="IsLine"/>).
    /// </summary>
    /// <param name="child">The object.</param>
    /// <param name="unread">Set where one of its state machines cannot be read yet.</param>
    private static bool PutsItselfElsewhere(GameObject child, ref bool unread) {
        foreach (var machine in child.GetComponents<PlayMakerFSM>()) {
            if (machine.Fsm.States is { Length: > 0 } states && !states[0].IsInitialized) {
                unread = true;
                continue;
            }

            if (machine.FsmStates.Any(state => state.Actions.Any(action => action is SetParent {
                    gameObject.OwnerOption: OwnerDefaultOption.UseOwner
                } or SetTransformParent { gameObject.OwnerOption: OwnerDefaultOption.UseOwner }))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The line that an action of a creature that every game runs by itself, or of a part of it, or of the summoner of
    /// the fights with the giant bone flyer, picks a child of by a roll (see <see cref="Lines"/>), or the object that
    /// it picks a child of to tell it something or go to it (see <see cref="ChildPicksIn"/>), which it picks from as
    /// from a line, or null for any other pick. So does what such a creature tells to go, which rolls the same dice in
    /// every game too (see <see cref="ToldParts"/>): each pin that a boss sends up takes one of the loose ones on the
    /// ground with it, and as two of those came back to the ground in another order in one game, each took another from
    /// then on, which flew from elsewhere (two test games, 12-23).
    /// </summary>
    private static GameObject? LineOf(GetRandomChild pick) {
        if (OwnCreatures.Count == 0 || pick.Fsm is not { } fsm || fsm.GameObject is not { } picker || picker == null ||
            !OwnCreatures.Has(picker) && !OwnCreatures.IsPart(picker) && !IsOwnSummoner(fsm) &&
            SharedDice.NameOf(picker) == null ||
            fsm.GetOwnerDefaultTarget(pick.gameObject) is not { } line || line == null ||
            !IsLine(line) && !ChildPicksIn(pick.State).Contains(MachineKeys.PlaceOf(pick))) {
            return null;
        }

        return line;
    }

    /// <summary>
    /// Picks a child of a line by a roll, or of an object whose child the state then tells something or goes to (see
    /// <see cref="ChildPicksIn"/>), as <see cref="PickAmongAll"/> does. As the game, it picks nothing where the object
    /// has no child.
    /// </summary>
    private static void PickFromLine(GetRandomChild pick, GameObject line) {
        var picker = pick.Fsm.GameObject;
        var pickerName = OwnCreatures.Has(picker) || OwnCreatures.IsPart(picker)
            ? OwnCreatures.PlaceOf(picker)
            : ScenePath.Get(picker.transform);
        var inIt = new List<GameObject>();
        foreach (Transform child in line.transform) {
            inIt.Add(child.gameObject);
        }

        if (PickAmongAll($"'{pickerName}' at '{pick.State.Name}' of '{pick.Fsm.Name}'", line, inIt) is { } picked) {
            pick.storeResult.Value = picked;
        }
    }

    /// <summary>
    /// Hook for the pick out of a list of children that takes what it picks off the list, until that comes back to the
    /// end of it (GetRandomFromChildList, ReturnToChildList), like the vines that a boss calls up, which picks as from
    /// a line (see <see cref="PickAmongAll"/>). Each game had them come back in an order of its own, as the boss broke
    /// one a moment sooner in one of them, and the same dice then picked another vine in each for good, whose bulbs a
    /// blow of one player missed in the other games.
    /// </summary>
    private static GameObject? OnPickFromChildList(Func<ChildList, GameObject> orig, ChildList self) {
        var picked = PickAmongAll(
            $"'{self.name}'", self.gameObject, self.children.ConvertAll(each => each.gameObject)
        );
        if (picked != null) {
            self.children.Remove(picked.transform);
            self.spawnedChildren.Add(picked.transform);
        }

        return picked;
    }

    /// <summary>
    /// Picks one of the children of a line, which leave it and come back, by a roll, alike in every game wherever the
    /// same children are in it (USER 12-08 "维护一张全部刺的列表，刺分成空闲和不空闲…在一招里面循环抽出足够数量的刺，最大程度
    /// 保证刺都一致", "也行"; "试试吧，改一下"): it rolls among all the children of the line, out of it or in it, in the
    /// order of their numbers (see <see cref="LineMembers"/>), and rolls again while the one it came to is out, so that
    /// each child in it is as likely as the game has it. The rolls come from the dice of this pick, which every game
    /// rolls alike (see SharedDice.RollByName: the creature, the action and how many times it rolled before, which the
    /// steps of the scene host's set), and not from dice of a move (USER "以第几招加招式编号为种子…下一招就用下一个种子"): a
    /// child in it here and out there parts the pick that comes to it, and no other pick. Says the pick, where it is in
    /// the whole line and those that the rolls came to that were out, in every game.
    /// </summary>
    /// <param name="picker">What picks it, for the log.</param>
    /// <param name="line">The line.</param>
    /// <param name="inIt">The children that are in it now.</param>
    /// <returns>The child, or null where all of them are out.</returns>
    private static GameObject? PickAmongAll(string picker, GameObject line, List<GameObject> inIt) {
        if (inIt.Count == 0) {
            Logger.Info($"[Own creatures] {picker} picks nothing by a roll, as all of '{line.name}' are out");
            return null;
        }

        foreach (var child in inIt) {
            KeepInLine(line, child);
        }

        var all = LineMembers[line].All;
        List<string>? passed = null;
        int drawn;
        while (true) {
            drawn = UnityEngine.Random.Range(0, all.Count);
            if (inIt.Contains(all[drawn].Child)) {
                break;
            }

            (passed ??= []).Add($"'{all[drawn].Whole}'");
        }

        Logger.Info(
            $"[Own creatures] {picker} picks '{all[drawn].Whole}' by a roll, number {drawn + 1} of all {all.Count} of " +
            $"'{line.name}', {inIt.Count} of them in it" +
            (passed != null ? $", after {string.Join(", ", passed)}, which were out" : "")
        );
        return all[drawn].Child;
    }

    /// <summary>
    /// Keeps a child of a line among all of its children, where it goes by its number (see <see cref="LineMembers"/>).
    /// </summary>
    private static void KeepInLine(GameObject line, GameObject child) {
        if (!LineMembers.TryGetValue(line, out var members)) {
            members = ([], []);
            LineMembers[line] = members;
        }

        if (!members.Known.Add(child)) {
            return;
        }

        var all = members.All;
        var whole = child.name;
        var (name, number) = NumberOf(whole);
        var at = all.FindIndex(each => string.CompareOrdinal(each.Name, name) > 0 ||
            each.Name == name && each.Number > number);
        all.Insert(at < 0 ? all.Count : at, (child, whole, name, number));
    }

    /// <summary>
    /// The name of a child without the number that the editor gives each copy, " (n)" at its end, and that number, 0
    /// for one without: by these, the name character by character as every computer has it whatever its language, the
    /// children of a line go in the order of their numbers (see <see cref="LineMembers"/>).
    /// </summary>
    private static (string Name, int Number) NumberOf(string name) {
        var open = name.LastIndexOf(" (", StringComparison.Ordinal);
        return open >= 0 && name.EndsWith(")", StringComparison.Ordinal) && int.TryParse(
            name.Substring(open + 2, name.Length - open - 3), NumberStyles.None, CultureInfo.InvariantCulture,
            out var number
        )
            ? (name.Substring(0, open), number)
            : (name, 0);
    }

    /// <summary>
    /// The variable that holds the object which an action puts something at, or puts under another object, or null
    /// for an action that does neither so (see <see cref="ChildPicksIn"/>).
    /// </summary>
    private static string? PlacedVariable(FsmStateAction action) {
        var held = action switch {
            SetPositionToObject put => put.targetObject,
            SetPositionToObject2D put => put.targetObject,
            SetParent { gameObject.OwnerOption: OwnerDefaultOption.SpecifyGameObject } put => put.gameObject.GameObject,
            _ => null
        };
        return held is { UseVariable: true, Name.Length: > 0 } ? held.Name : null;
    }

    /// <summary>
    /// Hook for an action that picks a child of an object at random. A thing that sends creatures out of a pool at the
    /// players in its ranges takes the one that this game sends next (see GamePatcher.PicksForSender). A pick from a
    /// line by a roll, and a pick of a child that the state then tells something or goes to (see
    /// <see cref="ChildPicksIn"/>), rolls among all the children of the object by the same dice in every game (see
    /// <see cref="PickFromLine"/>).
    /// </summary>
    private static void OnChildPick(Action<GetRandomChild> orig, GetRandomChild self) {
        if (GamePatcher.PicksForSender(self)) {
            return;
        }

        if (LineOf(self) is { } line) {
            PickFromLine(self, line);
        } else {
            orig(self);
        }
    }

    /// <summary>
    /// Notes a child that an action put under another parent (see GamePatcher.LineMoved): one that left a line (see
    /// <see cref="Lines"/>), and says one that came back to one, where it is in the line and how long after it left, in
    /// every game: when the barbs came back, by which a roll that comes to one takes it or rolls again, was not in the
    /// log (USER 12-07 "加日志，查不到就加日志"). One that puts itself out of an object makes that a line, which has
    /// that one among all its children, picked from here before or not: of the five corpses that a boss throws, the
    /// one thrown first in one game had left before the first pick in the other, whose picks went by four from then on
    /// (two test games, 12-23).
    /// </summary>
    /// <param name="moved">The child.</param>
    /// <param name="before">Its parent before.</param>
    private static void NoteLineMove(GameObject moved, Transform? before) {
        var now = moved.transform.parent;
        if (OwnCreatures.Count == 0 || now == before) {
            return;
        }

        var unread = false;
        if (before != null && (Lines.TryGetValue(before.gameObject, out var left) && left ||
                               PutsItselfElsewhere(moved, ref unread))) {
            Lines[before.gameObject] = true;
            KeepInLine(before.gameObject, moved);
            LeftLines[moved] = Time.time;
        }

        if (now == null || !Lines.TryGetValue(now.gameObject, out var back) || !back) {
            return;
        }

        Logger.Info(
            $"[Own creatures] '{moved.name}' came back under '{now.name}', number " +
            $"{moved.transform.GetSiblingIndex() + 1} of {now.childCount}" +
            (LeftLines.Remove(moved, out var at) ? $", {Time.time - at:F2} s after it left" : "")
        );
    }

    /// <summary>
    /// Where an action that tells something sends it, what it sends, and whether it sends it once and at once, or
    /// nothing for any other action.
    /// </summary>
    private static (FsmEventTarget? Target, string? Event, bool Once) TellOf(FsmStateAction action) {
        return action switch {
            SendEventByName send => (send.eventTarget, send.sendEvent?.Value,
                !send.everyFrame && (send.delay?.Value ?? 0f) < 0.001f),
            SendEventByNameV2 send => (send.eventTarget, send.sendEvent?.Value,
                !send.everyFrame && (send.delay?.Value ?? 0f) < 0.001f),
            _ => (null, null, false)
        };
    }

    /// <summary>
    /// The variable that holds the object which an action tells something once and at once, or, where it may tell it
    /// at any time, whenever it does, or null for an action that tells nothing so.
    /// </summary>
    private static string? PickedVariable(FsmStateAction action, bool anyTime = false) {
        return TellOf(action) is (
                   {
                       target: FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM,
                       gameObject: {
                           OwnerOption: OwnerDefaultOption.SpecifyGameObject,
                           GameObject: { UseVariable: true, Name.Length: > 0 } held
                       }
                   },
                   { Length: > 0 }, var once) && (once || anyTime)
            ? held.Name
            : null;
    }

    /// <summary>
    /// Whether an action that comes before one that tells something, in its state, puts what it tells into the
    /// variable that it tells through by looking at a player: an action that looks at the player that the creature
    /// goes after, where it looks at a player (see ActionRegistry.IsRetargeted), through a variable named for them (see
    /// GamePatcher.IsTargetVariableName), like the closest of a kind of object to them. It goes by how the state is
    /// made, the same in every game, rather than by what the variable holds as it is asked, which may be no one yet in
    /// one game and the player in another (review).
    /// </summary>
    private static bool PickedByPlayer(FsmStateAction tell, string variable) {
        foreach (var pick in tell.State.Actions) {
            if (pick == tell) {
                return false;
            }

            if (!ActionRegistry.IsRetargeted(pick.GetType().Name)) {
                continue;
            }

            var keeps = false;
            var looks = false;
            foreach (var field in FieldsOf(pick.GetType())) {
                var held = field.GetValue(pick) switch {
                    FsmGameObject gameObject => gameObject,
                    FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner => owner.GameObject,
                    _ => null
                };
                if (held is not { UseVariable: true }) {
                    continue;
                }

                if (field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)) {
                    keeps |= held.Name == variable;
                } else {
                    looks |= GamePatcher.IsTargetVariableName(held.Name);
                }
            }

            if (keeps && looks) {
                return true;
            }
        }

        return false;

        static FieldInfo[] FieldsOf(Type type) {
            if (!PickFields.TryGetValue(type, out var fields)) {
                fields = Array.FindAll(
                    type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                    field => field.FieldType == typeof(FsmGameObject) || field.FieldType == typeof(FsmOwnerDefault)
                );
                PickFields[type] = fields;
            }

            return fields;
        }
    }
}
