using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

#pragma warning disable CS0618 // Type or member is obsolete

namespace SSMP.Game.Client.Entity.Action;

// Which states and actions of a creature's state machines deal with the player
internal static partial class FsmReader {
    /// <summary>
    /// Actions that do something to the player character or check whether it can be hit or caught, or show on the
    /// player's silk that a creature drains it.
    /// </summary>
    private static readonly HashSet<string> PlayerActionNames = [
        "SetHeroCState", "SetHeroCStateDelay", "HeroControllerMethods", "ClearHeroEffects", "ClearHeroEffectsInstant",
        "ClearHeroEffectsLite", "DamageHeroDirectly", "DamageHeroDirectlyV2", "DamageHeroDirectlyV3",
        "CanHeroTakeDamage", "CanHeroTakeDamageIgnoreInvul", "CanHeroBeGrabbed", "CanHeroBeGrabbedV2", "SetHeroParent",
        "SetHeroStunned", "SetHeroMaggoted", "HeroRelinquishControlDynamic", "HeroInvulnerability", "HeroLockState",
        "HeroBoxControl", "HeroBoxForceAir", "SetHeroBlockDamage", "SetHeroSceneTransitionBlock", "DoHeroRecoil",
        "AddHeroInputBlocker", "SetHeroAffectedByGravity", "AddUsingSilk", "RemoveUsingSilk"
    ];

    /// <summary>
    /// The events that the player character's own FSM takes when a creature wounds, grabs, lets go of or spits it out.
    /// </summary>
    private static readonly HashSet<string> PlayerWoundEvents = [
        "WOUND START", "WOUND END", "HERO GRAB", "HERO GRAB BREAK", "HERO GRAB END", "HERO GRAB RELEASE",
        "HERO GRAB RELEASE FORCED", "HERO GRAB RELEASE SOFT", "HERO GRAB VULNERABLE", "HERO SPIT", "BONK BACK",
        "MULTI WOUND 3", "MULTI WOUND FORCED", "MULTI WOUND HAZARD", "MULTI WOUND HAZARD WEAK", "MULTI WOUND STEAM",
        "MULTI WOUND WEAK", "MULTI LAG HIT", "MULTI ZAP HIT", "MULTI ZAP HIT BLUE", "MULTI DOUBLE STRIKE",
        "MULTI POLLEN HIT", "MULTI SALT HIT", "MULTI HIT NO EFFECT", "MULTI HIT RELEASE"
    ];

    /// <summary>
    /// The events with which a creature lets go of the player character it holds, which end the hold in the player
    /// character's own FSM (see <see cref="LetsGoOfThePlayer"/>).
    /// </summary>
    private static readonly HashSet<string> PlayerReleaseEvents = [
        "HERO GRAB END", "HERO GRAB RELEASE", "HERO GRAB RELEASE FORCED", "HERO GRAB RELEASE SOFT", "HERO SPIT",
        "WOUND END", "MULTI HIT RELEASE"
    ];

    /// <summary>
    /// Events about the player that a creature has just dealt with, which it tells the whole room: the benches, lifts
    /// and camera locks react to the player being hit, grabbed or caught in a tendril, the followers and effects are
    /// cleared away, and the spawner of the maggot water sends nothing at the player for a moment as one of its
    /// creatures grabs them. Also a festival flea being tinked.
    /// </summary>
    private static readonly HashSet<string> PlayerEvents = [
        "HERO DAMAGED", "FSM CANCEL", "HORNET CAUGHT", "TENDRIL HORNET CAPTURED", "TENDRIL HORNET ESCAPED",
        "HORNET BONKED", "HORNET BONKED HEAVY", "REGOOPED", "END FOLLOWERS INSTANT", "CLEAR EFFECTS", "DID PARRY",
        "PARRY REMINDER", "FLEA TINKED", "POLLYWOG GRAB"
    ];

    /// <summary>
    /// Whether an action lets go of the player character that a creature holds: it sends one of the events that end
    /// the hold (see <see cref="PlayerReleaseEvents"/>), itself or in a template it runs, like the one with which a
    /// creature throws the player off at the end.
    /// </summary>
    private static bool LetsGoOfThePlayer(FsmStateAction action) {
        if (SentEventName(action) is { } sent && PlayerReleaseEvents.Contains(sent)) {
            return true;
        }

        if (SubFsmOf(action) is not { States: { } states }) {
            return false;
        }

        foreach (var state in states) {
            foreach (var inner in state.Actions) {
                if (SentEventName(inner) is { } innerSent && PlayerReleaseEvents.Contains(innerSent)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The states of each FSM of a creature that deal with the player character, found the first time they are asked
    /// for (see <see cref="IsAboutThePlayer"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<FsmState>> PlayerStates = new();

    /// <summary>
    /// Whether a creature's state deals with the player character: catches, stabs, wounds or lets go of them, tells
    /// the room they were hit or caught, or goes on from such states and from no other - the slashes after a catch, the
    /// pull after a stab. A shake of the camera or a flash of the screen there is part of what the game shows the
    /// player it happened to, like the rest of being hit, and is not shown to another player. The rest - blows on the
    /// ground, landings, roars - every player sees.
    /// </summary>
    /// <param name="state">The state of the creature.</param>
    private static bool IsAboutThePlayer(FsmState state) {
        return PlayerStatesOf(state.Fsm).Contains(state);
    }

    /// <summary>
    /// The states of an FSM of a creature that deal with the player character (see <see cref="IsAboutThePlayer"/>),
    /// found the first time they are asked for.
    /// </summary>
    private static HashSet<FsmState> PlayerStatesOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!PlayerStates.TryGetValue(fsm, out var states)) {
            states = FindPlayerStates(fsm);
            PlayerStates.Add(fsm, states);
        }

        return states;
    }

    /// <summary>
    /// Finds the states of an FSM that deal with the player character (see <see cref="IsAboutThePlayer"/>): the ones
    /// that do something to them, the ones in which the creature holds them (see <see cref="HoldStatesOf"/>), and the
    /// ones entered from all those alone. Counted only as far as the states entered from them alone, a loop in a hold
    /// was left out, and what a tendril played in it - the shaking, the grunts of the player, the music muffled and put
    /// back - the other player saw and heard too (USER 11-07). A loop is counted inside a hold alone: counted from
    /// every state that does something to the player, it took in the whole fight of a creature that does something to
    /// the player as it wakes.
    /// </summary>
    private static HashSet<FsmState> FindPlayerStates(HutongGames.PlayMaker.Fsm fsm) {
        var found = new HashSet<FsmState>();
        foreach (var state in fsm.States) {
            if (DealsWithThePlayer(state)) {
                found.Add(state);
            }
        }

        found.UnionWith(HoldStatesOf(fsm));
        AddStatesEnteredOnlyFrom(fsm, found);
        return found;
    }

    /// <summary>
    /// The states of each FSM of a creature in which it holds the player character (see <see cref="HoldStatesOf"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<FsmState>> HoldStates = new();

    /// <summary>
    /// The states of an FSM of a creature in which it holds the player character: the ones that take hold of them, and
    /// the ones the FSM only gets to through those and before it lets go, loops among them too, like a tendril chewing
    /// on the player it pulled up, back and forth with their struggling. Found the first time they are asked for, which
    /// is at the latest as the states that deal with the player are found, before any action is switched off.
    /// </summary>
    private static HashSet<FsmState> HoldStatesOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!HoldStates.TryGetValue(fsm, out var states)) {
            states = new HashSet<FsmState>();
            foreach (var state in fsm.States) {
                if (Catches.GrabsThePlayerIn(state)) {
                    states.UnionWith(StatesOnlyThrough(fsm, [state], LetsGoOfThePlayerIn));
                }
            }

            HoldStates.Add(fsm, states);
        }

        return states;
    }

    /// <summary>
    /// Whether a state of a creature's FSM lets go of the player character it holds (see
    /// <see cref="LetsGoOfThePlayer"/>).
    /// </summary>
    private static bool LetsGoOfThePlayerIn(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && LetsGoOfThePlayer(action));
    }

    /// <summary>
    /// Whether an action of a state does something to the player character (see <see cref="DealsWithThePlayer"/>),
    /// for what points a creature's actions at the player it goes after (GamePatcher.CanRetargetFsmGameObjectField).
    /// </summary>
    internal static bool DealsWithThePlayerIn(FsmState state) {
        return DealsWithThePlayer(state);
    }

    /// <summary>
    /// Whether an action of a state does something to the player character, checks whether it can be hit or caught,
    /// sends it the event of being wounded or caught, or tells the room about it.
    /// </summary>
    private static bool DealsWithThePlayer(FsmState state) {
        foreach (var action in state.Actions) {
            if (!action.Enabled) {
                continue;
            }

            if (PlayerActionNames.Contains(action.GetType().Name) || TellsTheRoomAboutThePlayer(action)) {
                return true;
            }

            var sent = SentEventName(action);
            if (sent != null && PlayerWoundEvents.Contains(sent)) {
                return true;
            }

            // Anything else done to the player character, apart from holding them in place for a roar, which every
            // player in the room feels
            if (sent?.StartsWith("ROAR") != true && WorksOnThePlayerCharacter(action)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action tells the whole room one of the events about the player that a creature has just dealt with
    /// (see <see cref="PlayerEvents"/>): the player was hurt, caught in a tendril, let go.
    /// </summary>
    private static bool TellsTheRoomAboutThePlayer(FsmStateAction action) {
        return BroadcastOf(action) is { } broadcast && PlayerEvents.Contains(broadcast);
    }

    /// <summary>
    /// The kinds of action that shake the camera or flash the screen.
    /// </summary>
    private static readonly HashSet<string> ShakeAndFlashNames = [
        "ScreenFlash", "ScreenFlashTrobbio", "DoCameraShake", "DoCameraShakeV2", "DoCameraShakeV3", "DoCameraShakeV4",
        "DoCameraShakeRepeating", "DoCameraShakeRepeatingV2"
    ];

    /// <summary>
    /// The kinds of action that change how the whole game sounds, like the music muffled while a creature chews on the
    /// player, which in a state that deals with the player is theirs the way a shake there is.
    /// </summary>
    private static readonly HashSet<string> PlayerMoodNames = ["TransitionToAudioSnapshot"];

    /// <summary>
    /// The kinds of action that act on the game of the player as a whole: they fade or blur its screen, hold its camera
    /// still, take its player to another room, save it, set where its player comes back after a death, or call into
    /// the game's own code, like the capture that takes away what the prison takes and breaks what the player carries
    /// for a delivery. In a state that deals with the player they are that player's, the way a shake there is: played
    /// for the partner's catch, the creature that drops its cage on the partner and takes them to the prison would take
    /// this game's player there too, darken their screen first and give them a new place to come back to.
    /// </summary>
    private static readonly HashSet<string> PlayerGameNames = [
        "ScreenFader", "CameraBlurPlaneFade", "CameraBlurPlaneFadeTo", "CameraBlurPlaneFadeToV2",
        "CameraBlurPlaneFadeToV3", "CameraFreezeInPlace", "CameraStopFreeze", "BeginSceneTransition",
        "BeginSceneTransitionV2", "SaveGame", "SaveGameV2", "QueueSaveGame", "QueueSaveGameV2",
        "SetDeathRespawnMarker", "CallStaticMethod", "SetStaticVariable"
    ];

    /// <summary>
    /// The kinds of action that do nothing but wait, which a state that does nothing else but act on the player has
    /// besides (see <see cref="StartsSomethingOnThePlayer"/>).
    /// </summary>
    private static readonly HashSet<string> WaitNames = ["Wait", "WaitRandom", "NextFrameEvent"];

    /// <summary>
    /// What the names of the game's tables of the player character's own voice have in them, the ones that the hero
    /// plays from as they are wounded, grunt, talk or call out ("Wound Hornet Voice", "Grunt Hornet Voice"), which a
    /// creature that holds them plays from too.
    /// </summary>
    private const string PlayerVoiceTableName = "Hornet Voice";

    /// <summary>
    /// Whether an action plays a sound from one of the tables of the player character's own voice (see
    /// <see cref="PlayerVoiceTableName"/>).
    /// </summary>
    private static bool IsInThePlayersVoice(FsmStateAction action) {
        var table = action switch {
            PlayRandomAudioClipTable play => play.Table.Value,
            PlayRandomAudioClipTableV2 play => play.Table.Value,
            PlayRandomAudioClipTableV3 play => play.Table.Value,
            _ => null
        };
        return table != null && table.name.Contains(PlayerVoiceTableName);
    }

    /// <summary>
    /// The actions of an FSM of a creature that are this game's player's own (see <see cref="IsThePlayersOwn"/>) and
    /// switched on.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    internal static List<FsmStateAction> PlayersOwnActionsOf(HutongGames.PlayMaker.Fsm fsm) {
        // Which states deal with the player is found once, from the actions that are switched on, so it is found
        // before any of these is switched off
        PlayerStatesOf(fsm);

        var found = new List<FsmStateAction>();
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (action.Enabled && IsThePlayersOwn(action)) {
                    found.Add(action);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Whether an action of a creature's FSM is this game's player's own: it does something to the player character -
    /// moves, holds or turns them, tells them or their FSMs something, plays or spawns something at them, looks at
    /// them - or to the camera that follows them, it runs a template that does any of that, like the one that grabs
    /// and hides them, or it tells the room that the player was caught or hurt. So is a shake of the camera, a flash
    /// of the screen, a change of how the game sounds or a sound in the player's own voice in a state that deals with
    /// them (see <see cref="IsAboutThePlayer"/>, <see cref="IsInThePlayersVoice"/>): the scene host, playing a catch of
    /// the partner, played the partner's grunts as they struggled. An action that may send its FSM on to another state
    /// is never counted, so that an FSM without these actions still goes where it would have gone - except one that
    /// listens for what the player presses: whether they struggle is theirs to say, and nobody else's buttons.
    ///
    /// The game of the player whom a creature caught runs these; a game that plays a catch of another player leaves
    /// them out, as its own player was not the one caught (see CoopSave.KeepOffLocalPlayer).
    ///
    /// So is, in a state that deals with the player, what acts on their game as a whole (see
    /// <see cref="PlayerGameNames"/>), and what the creature writes of their state into the player data - whether they
    /// can pause, open the inventory, use their skills or be hurt (see <see cref="HeroStateWrittenBy"/>) - and so is
    /// telling another FSM of the creature something that only acts on the player (see
    /// <see cref="StartsSomethingOnThePlayer"/>). Played for the partner's catch, this game would otherwise keep its
    /// own player from the pause menu and from harm, drain their silk, darken their screen and take them to the prison
    /// the moment the partner's catch did, wherever they were and whatever they did.
    /// </summary>
    private static bool IsThePlayersOwn(FsmStateAction action) {
        return CountsAsThePlayersOwn(action, true);
    }

    /// <summary>
    /// Whether an action of a creature's FSM is this game's player's own (see <see cref="IsThePlayersOwn"/>).
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="followTells">Whether telling another FSM of the creature something counts by what that FSM does
    /// with it, which is not followed any further from there.</param>
    private static bool CountsAsThePlayersOwn(FsmStateAction action, bool followTells) {
        var name = action.GetType().Name;
        if (name.StartsWith("ListenFor", StringComparison.Ordinal)) {
            return true;
        }

        // A festival flea being tinked is not the player's
        var own = ShakeAndFlashNames.Contains(name) || PlayerMoodNames.Contains(name) ||
                  PlayerGameNames.Contains(name) || HeroStateWrittenBy(action) != null
            ? action.State != null && IsAboutThePlayer(action.State)
            : PlayerActionNames.Contains(name) || NamesThePlayer(action) ||
              TellsTheRoomAboutThePlayer(action) && BroadcastOf(action) != "FLEA TINKED" ||
              RunsSomethingOnThePlayer(action) || followTells && StartsSomethingOnThePlayer(action) ||
              IsInThePlayersVoice(action) && action.State != null && IsAboutThePlayer(action.State);
        return own && !DecidesWhereItGoes(action);
    }

    /// <summary>
    /// The field of the player data that an action writes, if it is one that holds the state of the player rather than
    /// progress - whether they can pause, open the inventory, use their skills or be hurt (see
    /// BossRoomCoop.IsHeroStateName) - as a creature writes for the player it holds; null for any other action.
    /// </summary>
    /// <param name="action">The action.</param>
    private static string? HeroStateWrittenBy(FsmStateAction action) {
        var name = action switch {
            HutongGames.PlayMaker.Actions.SetPlayerDataBool set => set.boolName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataVariable set => set.VariableName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataInt set => set.intName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataFloat set => set.floatName?.Value,
            _ => null
        };
        return !string.IsNullOrEmpty(name) && BossRoomCoop.IsHeroStateName(name!) ? name : null;
    }

    /// <summary>
    /// Whether an action tells another FSM of the creature's own object something that takes it into a state that does
    /// nothing but act on the player and wait, like the rune of a creature that has caged the player telling the FSM
    /// that drains their silk to start.
    /// </summary>
    /// <param name="action">The action.</param>
    private static bool StartsSomethingOnThePlayer(FsmStateAction action) {
        foreach (var (_, to) in StatesToldBy(action)) {
            if (DoesNothingButActOnThePlayer(to)) {
                return true;
            }
        }

        return false;

        static bool DoesNothingButActOnThePlayer(FsmState state) {
            var acts = false;
            foreach (var inner in state.Actions) {
                if (!inner.Enabled || WaitNames.Contains(inner.GetType().Name)) {
                    continue;
                }

                if (!CountsAsThePlayersOwn(inner, false)) {
                    return false;
                }

                acts = true;
            }

            return acts;
        }
    }

    /// <summary>
    /// Whether an action runs a template of an FSM that deals with the player character (see
    /// <see cref="DealsWithThePlayer"/>), like the one with which a creature grabs the player, hides them and takes
    /// a mask.
    /// </summary>
    internal static bool RunsSomethingOnThePlayer(FsmStateAction action) {
        if (SubFsmOf(action) is not { States: { } states }) {
            return false;
        }

        foreach (var state in states) {
            if (DealsWithThePlayer(state)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether any object that an action is given, under any name, is this game's player character or something they
    /// carry, or the camera that follows them, which a creature tells to rise with a player it reels up.
    /// </summary>
    private static bool NamesThePlayer(FsmStateAction action) {
        if (NamesTheHero(action)) {
            return true;
        }

        var cameras = GameCameras.instance;
        return cameras != null && action.Fsm != null && Array.Exists(
            FieldsOf(action.GetType(), ObjectFields, IsObjectField),
            field => ObjectIn(action, field) is { } target && target.transform.IsChildOf(cameras.transform)
        );
    }

    /// <summary>
    /// Whether any object that an action is given, under any name, is this game's player character or something they
    /// carry.
    /// </summary>
    private static bool NamesTheHero(FsmStateAction action) {
        var hero = HeroController.instance;
        return hero != null && action.Fsm != null && Array.Exists(
            FieldsOf(action.GetType(), ObjectFields, IsObjectField), field => IsOnThePlayer(action, field, hero)
        );
    }

    /// <summary>
    /// Whether an action that is this game's player's own (see <see cref="IsThePlayersOwn"/>) does something to the
    /// player character themselves, rather than to their screen or the camera that follows them, which a scene takes
    /// for a player too who lies down meanwhile (see CoopSave.OwnCatchScenes).
    /// </summary>
    internal static bool ActsOnTheHero(FsmStateAction action) {
        return PlayerActionNames.Contains(action.GetType().Name) || HeroStateWrittenBy(action) != null ||
               NamesTheHero(action);
    }

    /// <summary>
    /// The actions with which a creature puts one of its own things at the player character, turns it the way the
    /// player faces, or takes where the player is, or the angle and the distance of one of its things to them, by the
    /// name of their type: the field that names the player, and the field that names the thing that goes there or
    /// turns, if any. The silk sucker turns and stretches its threads to the player whose silk it sucks by the angle
    /// and the distance: switched off in the game of another player than the one sucked, they reached nobody there,
    /// and Luminary saw it suck the air (her log of 11-29, 14:48:05.374; USER "我朋友说它那边这个怪在吸空气").
    /// </summary>
    private static readonly Dictionary<string, (string Player, string? Thing)> PlayerReferences = new() {
        ["SetPositionToObject"] = ("targetObject", "gameObject"),
        ["SetPositionToObject2D"] = ("targetObject", "gameObject"),
        ["MatchScaleSign"] = ("MatchTo", "Target"),
        ["GetPosition"] = ("gameObject", null),
        ["GetPosition2D"] = ("gameObject", null),
        ["GetPosition2d"] = ("gameObject", null),
        ["GetAngleToTarget2D"] = ("target", "gameObject"),
        ["GetDistanceV2"] = ("target", "gameObject")
    };

    /// <summary>
    /// Points an action at another figure instead of this game's player character, when with it a creature puts one of
    /// its own things at the player - the creature itself, the stand-in of the player that it carries, a point it
    /// flies to - turns one the way the player faces, or takes where the player is for its own things to go by: the
    /// stand-in of a player it caught slides to the height it took. Nothing of the camera's is pointed elsewhere: the
    /// camera follows this game's player, whatever the creature does. Nor is one that puts the player somewhere: what a
    /// catch plays for the partner is the game's stand-in of the player, not the partner's figure, which goes only by
    /// where the partner's own game puts them. Put where a catch put the player, the figure was left there for good,
    /// 7.5 away from the partner, and the creature went after that spot (USER 11-09 "一直挪7格，这也太草台班子了",
    /// "虽然但是，演被抓似乎不需要挪人", "因为那是游戏的替换大黄蜂 而不是本来的大黄蜂（").
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="figure">The figure.</param>
    /// <returns>The field that named the player, with what it held, to point the action back with (see
    /// <see cref="PointBack"/>); null for any other action, which is left as it is.</returns>
    internal static (FieldInfo Field, object? Before)? PointAtFigure(
        FsmStateAction action,
        UnityEngine.GameObject figure
    ) {
        var type = action.GetType();
        var hero = HeroController.instance;
        if (!PlayerReferences.TryGetValue(type.Name, out var names) || hero == null || action.Fsm == null) {
            return null;
        }

        var heroObject = hero.gameObject;
        var field = type.GetField(names.Player, BindingFlags.Instance | BindingFlags.Public);
        if (field == null || ObjectIn(action, field) != heroObject) {
            return null;
        }

        if (names.Thing != null) {
            var thingField = type.GetField(names.Thing, BindingFlags.Instance | BindingFlags.Public);
            var thing = thingField != null ? ObjectIn(action, thingField) : null;
            var cameras = GameCameras.instance;
            if (thing == null || thing.transform.IsChildOf(heroObject.transform) ||
                cameras != null && thing.transform.IsChildOf(cameras.transform)) {
                return null;
            }
        }

        object? pointed = field.FieldType == typeof(FsmGameObject)
            ? new FsmGameObject { Value = figure }
            : field.FieldType == typeof(FsmOwnerDefault)
                ? new FsmOwnerDefault {
                    OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                    GameObject = new FsmGameObject { Value = figure }
                }
                : null;
        if (pointed == null) {
            return null;
        }

        var before = field.GetValue(action);
        field.SetValue(action, pointed);
        return (field, before);
    }

    /// <summary>
    /// Points an action that <see cref="PointAtFigure"/> pointed at another figure back at what it named before.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="field">The field that named the player.</param>
    /// <param name="before">What the field held before.</param>
    internal static void PointBack(FsmStateAction action, FieldInfo field, object? before) {
        field.SetValue(action, before);
    }
}
