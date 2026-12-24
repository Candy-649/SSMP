using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

#pragma warning disable CS0618 // Type or member is obsolete

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Reads from the states and actions of the game's state machines what they do: what an action works on, which states
/// deal with the player, which states make up a move and which variables an action reads or stores.
/// </summary>
internal static partial class FsmReader {
    /// <summary>
    /// The kinds of action that name the object they work on in a field "Target", "GameObject" or "flungObject" (see
    /// <see cref="IsNewerSubjectField"/>).
    /// </summary>
    private static readonly HashSet<Type> NewerSubjectKinds = [
        typeof(ActivateInteractible), typeof(AnimatePositionToV2), typeof(AnimateXPositionTo),
        typeof(AnimateYPositionTo), typeof(AnimateZPositionTo), typeof(CharacterAmbientLightLerp),
        typeof(DoCameraShakeRepeating), typeof(DoCameraShakeRepeatingV2), typeof(DoCameraShakeV2),
        typeof(DoCameraShakeV4), typeof(DoSpriteFlash), typeof(EnemyDeathEffectsRegular.SimulateDeathNoCorpse),
        typeof(EnemyDeathEffectsRegular.SimulateDeathV2), typeof(FaceAngleV3), typeof(FadeAudioV2),
        typeof(FadeNestedFadeGroup), typeof(FlingObject), typeof(MatchScaleSign), typeof(MatchScaleSignV2),
        typeof(SetPosition2D)
    ];

    /// <summary>
    /// The types that only read the object they are given - look something up in it, take its position or its speed,
    /// test where it is, aim at it or store it in a variable - so that being given the player character does nothing to
    /// it. A state with one that is not among these counts as one that does something to this game's player (see
    /// <see cref="DealsWithThePlayerIn"/>), whom no other game waits for the step out of it for: the pirates that jump
    /// in by where the player is came in up to 14.0 apart, and one threw its hook at the ring in one game and at the
    /// player in the other, where it then hung 12.6 away (both logs of 12-12, 20:31:44 and 20:39:54; the user).
    /// </summary>
    private static readonly HashSet<string> ReadsWithoutActing = [
        "FindChild", "FindNamedChild", "GetChild", "GetParent", "GetRandomChild", "GetOwner", "GetHero",
        "FindGameObject", "FindAlertRange", "FindClosest", "GetPosition", "GetPosition2d", "GetPosition2D", "GetScale",
        "GetRotation", "GetVelocity2d", "GetSpeed2d", "GetDistance", "GetXDistance", "GetAngleToTarget2D",
        "GetFsmBool", "GetFsmFloat", "GetFsmGameObject", "CheckXPosition", "CheckYPosition", "CheckYPositionV2",
        "CheckTargetDirection", "GameObjectIsNull", "SendEventByScale", "SetBoolByXScale", "Tk2dSpriteGetId",
        "SetGameObject", "SetGameObjectDelay", "SpawnObjectFromGlobalPool", "FireAtTarget"
    ];

    /// <summary>
    /// The parameters of each action type that name the object it works on, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> SubjectFields = new();

    /// <summary>
    /// Whether an action works on this game's player character, or on something the character carries: the object it
    /// acts on, the parent it puts something under, the object it sends an event to or where it spawns or plays
    /// something, but not the object it aims at, chases or faces.
    /// </summary>
    internal static bool WorksOnThePlayerCharacter(FsmStateAction action) {
        if (action.Fsm == null || ReadsWithoutActing.Contains(action.GetType().Name)) {
            return false;
        }

        var hero = HeroController.instance;
        if (hero == null) {
            return false;
        }

        foreach (var field in GetSubjectFields(action.GetType())) {
            if (field.Name != "target" && IsOnThePlayer(action, field, hero)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the object that an action is given in a field - as the object itself, as the owner or as where an event
    /// goes - is the given player character or something they carry.
    /// </summary>
    private static bool IsOnThePlayer(FsmStateAction action, FieldInfo field, HeroController hero) {
        var target = ObjectIn(action, field);
        return target != null && target.transform.IsChildOf(hero.transform);
    }

    /// <summary>
    /// The object that an action is given in a field - as the object itself, as the owner or as where an event goes -
    /// or null.
    /// </summary>
    private static GameObject? ObjectIn(FsmStateAction action, FieldInfo field) {
        var target = field.GetValue(action) switch {
            FsmOwnerDefault owner => action.Fsm.GetOwnerDefaultTarget(owner),
            FsmGameObject gameObject => gameObject.Value,
            FsmEventTarget {
                target: FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM
            } eventTarget => action.Fsm.GetOwnerDefaultTarget(eventTarget.gameObject),
            _ => null
        };

        return target != null ? target : null;
    }

    /// <summary>
    /// The fields of an action type that name the object it works on: the object it acts on, the parent it puts
    /// something under, the object it sends an event to, the object it aims at, and where it spawns something - an
    /// attack spawned at the player is about that player.
    /// </summary>
    private static FieldInfo[] GetSubjectFields(Type type) {
        if (SubjectFields.TryGetValue(type, out var fields)) {
            return fields;
        }

        var found = new List<FieldInfo>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            if (field.Name is not ("gameObject" or "parent" or "target" or "eventTarget" or "spawnPoint" or
                "SpawnPoint") && !IsNewerSubjectField(type, field)) {
                continue;
            }

            // Where a sound is played does nothing to the player: a roar is played at the player to be loud
            if (field.Name is "spawnPoint" or "SpawnPoint" && type.Name.Contains("Audio")) {
                continue;
            }

            if (field.FieldType == typeof(FsmOwnerDefault) || field.FieldType == typeof(FsmGameObject) ||
                field.FieldType == typeof(FsmEventTarget)) {
                found.Add(field);
            }
        }

        fields = found.ToArray();
        SubjectFields[type] = fields;
        return fields;
    }

    /// <summary>
    /// Whether a field names the object an action works on the way newer kinds of action name it: "Target",
    /// "GameObject" or "flungObject", given as the object or the owner, like "gameObject". Many kinds that only look
    /// at an object name it the same way - whether a character stands on the ground, where a body is - so these
    /// names are only taken for some kinds (<see cref="NewerSubjectKinds"/>), each of which works on what it names, or
    /// names the creature itself.
    /// </summary>
    private static bool IsNewerSubjectField(Type type, FieldInfo field) {
        return field.Name is "Target" or "GameObject" or "flungObject" && field.FieldType == typeof(FsmOwnerDefault) &&
               NewerSubjectKinds.Contains(type);
    }

    /// <summary>
    /// The fields of each kind of action that hold an object, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ObjectFields = new();

    /// <summary>
    /// Whether a field of an action holds an object: as the object itself, as the owner or as where an event goes.
    /// </summary>
    private static bool IsObjectField(FieldInfo field) {
        return field.FieldType == typeof(FsmOwnerDefault) || field.FieldType == typeof(FsmGameObject) ||
               field.FieldType == typeof(FsmEventTarget);
    }

    /// <summary>
    /// Whether every object that an action is given, under any name, is the creature that every game runs by itself
    /// whose FSM runs it, or a part of that creature (see OwnCreatures.Owning). A needle of the boss at the end of the
    /// second act reads where it is itself as it flies to where it strikes from, and where its hand is as it flies
    /// back, with the kind of action by which a creature reads where a player is, and looks at no player either way.
    /// One that is given no object, or a name that holds none, is not, nor is one that is given a part that stands
    /// where a creature is that this one fights beside the players (see CoopSave.StandsForFought).
    /// </summary>
    internal static bool LooksOnlyAtItsCreature(FsmStateAction action) {
        if (action.Fsm?.GameObject is not { } owner || OwnCreatures.Owning(owner) is not { } creature) {
            return false;
        }

        var looks = false;
        foreach (var field in FieldsOf(action.GetType(), ObjectFields, IsObjectField)) {
            // A field that the action leaves unused, or where it keeps what it found
            if (field.GetValue(action) is FsmGameObject { IsNone: true } ||
                field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            if (ObjectIn(action, field) is not { } thing || OwnCreatures.Owning(thing) != creature ||
                Save.CoopSave.StandsForFought(thing)) {
                return false;
            }

            looks = true;
        }

        return looks;
    }

    /// <summary>
    /// Whether an object is a player's character, or something on one: this game's own, or the figure of a partner.
    /// </summary>
    internal static bool IsAPlayer(GameObject gameObject) {
        var hero = HeroController.instance;
        if (hero != null && gameObject.transform.IsChildOf(hero.transform)) {
            return true;
        }

        return gameObject.transform.root.name.StartsWith(PlayerManager.PlayerContainerName, StringComparison.Ordinal);
    }

    /// <summary>
    /// The field of an action that runs a template of an FSM which holds the FSM it runs.
    /// </summary>
    private static readonly FieldInfo? RunFsmField = typeof(RunFSMAction).GetField(
        "runFsm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    /// <summary>
    /// The FSM that an action runs from a template, for the actions that do, or null.
    /// </summary>
    internal static HutongGames.PlayMaker.Fsm? SubFsmOf(FsmStateAction action) {
        return action is RunFSMAction ? RunFsmField?.GetValue(action) as HutongGames.PlayMaker.Fsm : null;
    }

    /// <summary>
    /// The FSM of a template, with the actions of its states there to be read. A template is an asset that the game
    /// never starts: a state of it has no FSM of its own until the game first builds an FSM from the template, which
    /// gives each state the template's as the first thing of its copy (Fsm(Fsm, FsmVariables)). Asked for its actions
    /// before that, a state writes an error into the game's own log every time (FsmState.Actions), and loads them
    /// broken the first time, with an error and an exception for each field of them that reads a variable: 2,444 and
    /// 165 lines as a test game came into its first room, for the two templates of the pooled things that nothing was
    /// built from yet (the game's log of two test games, 12-24). So each state is given it here, the same way.
    /// </summary>
    internal static HutongGames.PlayMaker.Fsm ReadableFsmOf(FsmTemplate template) {
        var fsm = template.fsm;
        foreach (var state in fsm.States) {
            if (!state.IsInitialized) {
                state.Fsm = fsm;
            }
        }

        return fsm;
    }

    /// <summary>
    /// The name of the event an action sends, for the actions that send one by its name or as an event.
    /// </summary>
    private static string? SentEventName(FsmStateAction action) {
        return action.GetType().GetField("sendEvent", BindingFlags.Public | BindingFlags.Instance)?.GetValue(action)
            switch {
                FsmString name => name.Value,
                FsmEvent fsmEvent => fsmEvent.Name,
                _ => null
            };
    }

    /// <summary>
    /// The event that an action tells the whole room, for the actions that do, or null.
    /// </summary>
    internal static string? BroadcastOf(FsmStateAction action) {
        return action switch {
            SendEventToRegister register => register.eventName.Value,
            SendEventToRegisterV2 register => register.EventName.Value,
            SendEventToRegisterDelay register => register.EventName.Value,
            _ => null
        };
    }

    /// <summary>
    /// The states that an action tells the other FSMs of the creature's own object to go to, with those FSMs: one for
    /// each state of theirs that the event it sends takes them on from.
    /// </summary>
    /// <param name="action">The action.</param>
    internal static IEnumerable<(HutongGames.PlayMaker.Fsm Fsm, FsmState State)> StatesToldBy(FsmStateAction action) {
        var (target, eventName) = action switch {
            SendEventByName send => (send.eventTarget, send.sendEvent?.Value),
            SendEventByNameV2 send => (send.eventTarget, send.sendEvent?.Value),
            _ => (null, null)
        };
        var fsm = action.Fsm;
        if (target == null || string.IsNullOrEmpty(eventName) || fsm?.GameObject is not { } owner ||
            target.target is not (FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM) ||
            fsm.GetOwnerDefaultTarget(target.gameObject) != owner) {
            yield break;
        }

        foreach (var other in owner.GetComponents<PlayMakerFSM>()) {
            if (other.Fsm == fsm || target.target == FsmEventTarget.EventTarget.GameObjectFSM &&
                other.FsmName != target.fsmName?.Value) {
                continue;
            }

            foreach (var state in other.FsmStates) {
                if (FindTransition(other.Fsm, state, eventName!) is { } to) {
                    yield return (other.Fsm, to);
                }
            }
        }
    }

    /// <summary>
    /// Finds the state an event takes an FSM to from the given state, looking at the transitions of the whole FSM
    /// first, as the game does.
    /// </summary>
    internal static FsmState? FindTransition(HutongGames.PlayMaker.Fsm fsm, FsmState state, string eventName) {
        foreach (var transition in fsm.GlobalTransitions) {
            if (transition.EventName == eventName) {
                return transition.ToFsmState;
            }
        }

        foreach (var transition in state.Transitions) {
            if (transition.EventName == eventName) {
                return transition.ToFsmState;
            }
        }

        return null;
    }

    /// <summary>
    /// The public fields of a kind of action that the given test picks, found once for each kind.
    /// </summary>
    private static FieldInfo[] FieldsOf(Type type, Dictionary<Type, FieldInfo[]> found, Func<FieldInfo, bool> picks) {
        if (!found.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(type.GetFields(BindingFlags.Public | BindingFlags.Instance), field => picks(field));
            found[type] = fields;
        }

        return fields;
    }
}
