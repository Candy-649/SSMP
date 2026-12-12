using System;
using System.IO;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The parts of the room that answer a hurt of a player. The game tells a part that hurt its player of it, through the
/// state machine that the part names for that (DamageHero.HeroDamagedFSM), which goes on its way at once: a clump of
/// coral spikes breaks away for a moment, a row of spikes that a wire brought up goes down, a floor of a fight that
/// spiked up takes its spikes in, a barb that a hunter threw breaks, a snowflake breaks, a spiked ball of a fight
/// breaks. Only the game of the player hurt heard it, as the figure of another player is hurt by nothing, so the part
/// went on as it was in the others' games and could hurt their players there: a barb that hurt Luminary broke in her
/// game, and blew its spikes out two seconds later in the user's (both logs of 12-01, 20:41:49). The game of the player
/// hurt tells the others which part it was and the state that its machine went on from, and a twin of it whose machine
/// answers the hurt where it is here is told of it the same way, at once, and answers it as the game has it answer
/// there: a barb that still lies breaks small, one that blows its spikes out already breaks (USER 12-03 "按2做呗",
/// to "谁被扎，谁那边告诉别人'房间里哪个东西扎到我了、它当时在什么状态'；别人那边同一个东西如果还在那个状态，就照样收到'扎到人了'，
/// 自己演后面的反应"). It is one rule for all of them, as for the things that creatures throw (see ReplayHurt): the
/// clumps of coral had a row of their own in the traps that a player sets off before (2596e15), and the other kinds sit
/// in the fights, which that table leaves alone.
///
/// Only the state machine that the game tells is told again. What else heeds the hurt is about the player it hurt, like
/// the chutes of the understore that push them out (DamageHero.OnDamagedHero), and so are the tendrils of the zaps,
/// which grab the player they hurt until the player is put back: they stay the game's of the player hurt. So does an
/// answer that sets where the player hurt is put back next (SetHazardRespawn), as that of the platforms that drop on
/// the players in one fight: told, a hurt of one player moved that place of every other one. So do the parts of a
/// creature that every game runs by itself, whose answer to the hurt is the creature's (see CoopSave.OwnHits). A
/// machine that the hurt takes on from every state of it, as the floors of the fight, is told in the state that theirs
/// was in, or where it is on its way somewhere else, but not where it waits at rest for a word, like a ball that broke
/// already and lies in wait, nor where it is in the state that the hurt takes it to already.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The start of the name of the tendril of a zap, whose answer to a hurt grabs the player it hurt and holds them
    /// until they are put back where they stood last (HAZARD RESPAWN RESET), so it is the game's of that player alone.
    /// </summary>
    private const string ZapTendrilName = "Zap Hazard GrabTendril";

    /// <summary>
    /// Whether telling the others of a hurt by a part of the room failed, which is written to the log only once.
    /// </summary>
    private bool _partHurtFailed;

    /// <summary>
    /// Lets the game tell a part of the room that it hurt the local player, and tells the others which part it was and
    /// the state that its state machine went on from (see above). A part that the hurt takes nowhere is not told of.
    /// </summary>
    private void TellPartHurt(Action<DamageHero> orig, DamageHero self) {
        var machine = self.HeroDamagedFSM;
        var eventName = self.HeroDamagedFSMEvent;
        if (machine == null || string.IsNullOrEmpty(eventName) || !machine.isActiveAndEnabled ||
            machine.Fsm.ActiveState is not { } from || TakenOn(machine.Fsm, from, eventName) is not { } way ||
            !IsRoomObject(self) ||
            Entity.OwnCreatures.Owning(self.gameObject) != null ||
            machine.gameObject.name.StartsWith(ZapTendrilName, StringComparison.Ordinal) ||
            Array.Exists(
                machine.Fsm.GetState(way.ToState).Actions,
                action => action is HutongGames.PlayMaker.Actions.SetHazardRespawn
            ) ||
            !TryGetPlace(self.gameObject, out var scene, out var path)) {
            orig(self);
            return;
        }

        // Its place and the state as it hurt the player, before the answer takes it on
        var index = Array.IndexOf(self.GetComponents<DamageHero>(), self);
        orig(self);

        try {
            if (index is < 0 or > byte.MaxValue || !_netClient.IsConnected || !IsAnyMemberInRoom()) {
                return;
            }

            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(from.Name);
            }

            var update = new CoopHitUpdate {
                Kind = CoopHitKind.ObjectHurtPlayer,
                Scene = scene,
                Path = path,
                Responder = nameof(DamageHero),
                Index = (byte) index,
                Hit = stream.ToArray()
            };
            if (SendToRoomMembers(update)) {
                NoteTraffic(
                    scene, path,
                    $"sent a hurt of the player, by which its '{machine.FsmName}' went from '{from.Name}' to " +
                    $"'{way.ToState}'"
                );
            }
        } catch (Exception e) {
            if (!_partHurtFailed) {
                _partHurtFailed = true;
                Logger.Error($"Could not send a hurt of the player by a part of the room:\n{e}");
            }
        }
    }

    /// <summary>
    /// Tells the twin here of a part of the room that it hurt the player of another game, as that game told it, if its
    /// state machine answers the hurt where it is (see above). One that is a moment behind on its way to the state that
    /// theirs hurt the player from waits for it (see <see cref="ComesToTake"/>).
    /// </summary>
    /// <param name="update">The hurt.</param>
    /// <param name="waited">For one that waited, how long, in seconds; null for one that has just come.</param>
    private void ReplayPartHurt(CoopHitUpdate update, float? waited = null) {
        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "hurt", "the part is not here");
            return;
        }

        var damagers = target.GetComponents<DamageHero>();
        if (update.Index >= damagers.Length) {
            NotReplayed(update, "hurt", $"the part has only {damagers.Length} parts that hurt here");
            return;
        }

        var damager = damagers[update.Index];
        var machine = damager.HeroDamagedFSM;
        var eventName = damager.HeroDamagedFSMEvent;
        if (machine == null || string.IsNullOrEmpty(eventName) || !machine.isActiveAndEnabled) {
            NotReplayed(update, "hurt", "it tells no state machine that is on here of a hurt");
            return;
        }

        string fromThere;
        try {
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            fromThere = reader.ReadString();
        } catch (Exception e) when (e is IOException or FormatException) {
            Logger.Warn($"Could not read the hurt of the partner by {update.Path}: {e.Message}");
            return;
        }

        // It answers the hurt from where it is, as the game has it answer there: a barb that still lies breaks small,
        // one that blows its spikes out already breaks (see HurtWay). One a moment behind on its way there waits, and
        // so does one that comes while another for the same thing waits, behind it (review of dd88369: a later one
        // went in first, where the earlier one still waited)
        var fsm = machine.Fsm;
        if (waited == null &&
            (IsHeld(target) || ComesToTake(machine, fromThere, state => HurtWay(fsm, state, eventName, fromThere)))) {
            _heldReplays.Add((update, target, Time.unscaledTime));
            return;
        }

        var here = fsm.ActiveState;
        var wayHere = here != null ? HurtWay(fsm, here, eventName, fromThere) : null;
        if (here == null || wayHere == null) {
            NotReplayed(
                update, "hurt",
                $"its '{machine.FsmName}' is in '{here?.Name}' here, which does not answer the hurt as from " +
                $"'{fromThere}' there" + (waited is { } time ? $", after it waited {time:F2} s" : "")
            );
            return;
        }

        _isReplaying = true;
        try {
            _gamePatcher.RunAsRemoteHit(() => machine.SendEvent(eventName));
        } catch (Exception e) {
            Logger.Warn($"Could not replay a hurt of the partner by {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, "got a hurt of the partner, whose replay failed");
            return;
        } finally {
            _isReplaying = false;
        }

        NoteTraffic(
            update.Scene, update.Path,
            "got a hurt of the partner, replayed" + (waited is { } after ? $" after it waited {after:F2} s" : "") +
            $": its '{machine.FsmName}' went from '{here.Name}' to '{wayHere.ToState}', as from '{fromThere}' there"
        );
    }

    /// <summary>
    /// The way by which a state machine in a state answers a hurt that its twin in another game answered from a state
    /// there (see <see cref="ReplayPartHurt"/>), or null where it does not answer it. A way of every state takes it on
    /// only from where theirs was, or from where it is on its way somewhere else and not there already.
    /// </summary>
    private static FsmTransition? HurtWay(Fsm fsm, FsmState state, string eventName, string fromThere) {
        var way = TakenOn(fsm, state, eventName);
        return way != null && Array.IndexOf(fsm.GlobalTransitions, way) >= 0 && state.Name != fromThere &&
               (state.Name == way.ToState || !IsOnItsWay(state))
            ? null
            : way;
    }

    /// <summary>
    /// Whether a state machine of the room that the hurt or the tink of another player tells, which theirs answered
    /// from a state there, does not answer it where it is here, but comes to that state by itself, as each state on the
    /// way is done, and is not past it: it is a moment behind there, and the replay waits for it as one waits for a
    /// thing that counts hits (see HoldReplay), a second at most. A barb that hurt Luminary as it landed in her game was
    /// still flying in the user's, thrown a moment later, which no hurt takes on, and it never broke there: it came
    /// back to its line seconds after hers, and from the next throw on the boss threw other barbs in the two games (both
    /// logs of 12-05, 19:39:12.033); a tink of hers on a barb went the same way (the user's log of 12-01, 20:41:29.922;
    /// USER 12-07 "改啊"). One that comes to that state only after it answered the same there, as the floor of a fight
    /// that the local player's hurt took down here, which is on its way up, does not wait: it took it already. A catch
    /// of a thrown thing waits the same way (see CatchWaits).
    /// </summary>
    /// <param name="machine">The state machine.</param>
    /// <param name="fromThere">The state that theirs answered from.</param>
    /// <param name="wayFrom">The way by which the state machine answers it from a state, or null for none.</param>
    private static bool ComesToTake(PlayMakerFSM machine, string fromThere, Func<FsmState, FsmTransition?> wayFrom) {
        var fsm = machine.Fsm;
        if (fsm.ActiveState is not { } here || wayFrom(here) != null || fsm.GetState(fromThere) is not { } there ||
            wayFrom(there) is not { } answer || HitMachines.FindOnWay(machine, here, state => state == there) == null) {
            return false;
        }

        var after = answer.ToFsmState ?? fsm.GetState(answer.ToState);
        return after != here && (after == null || HitMachines.FindOnWay(machine, after, state => state == here) == null);
    }

    /// <summary>
    /// Whether a replay that waits for the state machine that it tells to come to the state that theirs answered it
    /// from (see <see cref="ComesToTake"/>) still waits: the hurt of a part of the room, the events of a tink, or the
    /// catch of a thrown thing.
    /// </summary>
    private static bool StillComesToTake(CoopHitUpdate update, GameObject target) {
        if (update.Kind == CoopHitKind.ObjectHurtPlayer) {
            var damagers = target.GetComponents<DamageHero>();
            if (update.Index >= damagers.Length || damagers[update.Index].HeroDamagedFSM is not { } machine) {
                return false;
            }

            var eventName = damagers[update.Index].HeroDamagedFSMEvent;
            using var reader = new BinaryReader(new MemoryStream(update.Hit));
            var fromThere = reader.ReadString();
            return ComesToTake(machine, fromThere, state => HurtWay(machine.Fsm, state, eventName, fromThere));
        }

        if (update.Kind == CoopHitKind.ObjectEvents) {
            if (MachineKeys.Find(target, update.Responder) is not { } told) {
                return false;
            }

            var (events, fromThere) = ReadEvents(update);
            return ComesToTake(told, fromThere, state => EventsWay(told.Fsm, state, events));
        }

        if (update.Kind == CoopHitKind.ThrownCatch) {
            var (_, catcherPath, fromThere) = ReadCatch(update);
            return MachineKeys.FindOn(target, update.Responder) is { } machine &&
                   CatchWaits(machine, update.Tag, catcherPath, fromThere);
        }

        return false;
    }

    /// <summary>
    /// Whether a state machine in a state is on its way somewhere, which the state takes it on to by itself once it is
    /// done, rather than at rest, waiting for a word to set it going.
    /// </summary>
    private static bool IsOnItsWay(FsmState state) {
        return Array.Exists(state.Transitions, way => way.EventName == "FINISHED");
    }
}
