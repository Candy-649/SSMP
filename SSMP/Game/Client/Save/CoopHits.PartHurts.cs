using System;
using System.IO;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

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
/// which grab the player they hurt until the player is put back: they stay the game's of the player hurt. So do the
/// parts of a creature that every game runs by itself, whose answer to the hurt is the creature's (see
/// CoopSave.OwnHits). A machine that the hurt takes on from every state of it, as the floors of the fight, is told in
/// the state that theirs was in, or where it is on its way somewhere else, but not where it waits at rest for a word,
/// like a ball that broke already and lies in wait, nor where it is in the state that the hurt takes it to already.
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
    /// state machine answers the hurt where it is (see above).
    /// </summary>
    private void ReplayPartHurt(CoopHitUpdate update) {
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
        // one that blows its spikes out already breaks. A way of every state takes it on only from where theirs was,
        // or from where it is on its way somewhere else and not there already
        var fsm = machine.Fsm;
        var here = fsm.ActiveState;
        var wayHere = here != null ? TakenOn(fsm, here, eventName) : null;
        if (here == null || wayHere == null ||
            Array.IndexOf(fsm.GlobalTransitions, wayHere) >= 0 && here.Name != fromThere &&
            (here.Name == wayHere.ToState || !IsOnItsWay(here))) {
            NotReplayed(
                update, "hurt",
                $"its '{machine.FsmName}' is in '{here?.Name}' here, which does not answer the hurt as from " +
                $"'{fromThere}' there"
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
            $"got a hurt of the partner, replayed: its '{machine.FsmName}' went from '{here.Name}' to " +
            $"'{wayHere.ToState}', as from '{fromThere}' there"
        );
    }

    /// <summary>
    /// Whether a state machine in a state is on its way somewhere, which the state takes it on to by itself once it is
    /// done, rather than at rest, waiting for a word to set it going.
    /// </summary>
    private static bool IsOnItsWay(FsmState state) {
        return Array.Exists(state.Transitions, way => way.EventName == "FINISHED");
    }
}
