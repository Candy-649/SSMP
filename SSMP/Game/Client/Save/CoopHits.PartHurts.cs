using System;
using System.IO;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal partial class CoopHits {
    private const string ZapTendrilName = "Zap Hazard GrabTendril";

    private bool _partHurtFailed;

    private void TellPartHurt(Action<DamageHero> orig, DamageHero self) {
        var machine = self.HeroDamagedFSM;
        var eventName = self.HeroDamagedFSMEvent;
        if (machine == null || string.IsNullOrEmpty(eventName) || !machine.isActiveAndEnabled ||
            machine.Fsm.ActiveState is not { } from || TakenOn(machine.Fsm, from, eventName) is not { } way ||
            !IsSharedRoomDamager(self, machine) ||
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

    private void ReplayPartHurt(CoopHitUpdate update) {
        if (update.Responder != nameof(DamageHero) || update.Hit.Length == 0) {
            return;
        }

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
        if (machine == null || string.IsNullOrEmpty(eventName) || !machine.isActiveAndEnabled ||
            !IsSharedRoomDamager(damager, machine)) {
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

        var wasReplaying = _isReplaying;
        _isReplaying = true;
        try {
            _gamePatcher.RunAsRemoteHit(() => machine.SendEvent(eventName));
        } catch (Exception e) {
            Logger.Warn($"Could not replay a hurt of the partner by {update.Path}:\n{e}");
            NoteTraffic(update.Scene, update.Path, "got a hurt of the partner, whose replay failed");
            return;
        } finally {
            _isReplaying = wasReplaying;
        }

        NoteTraffic(
            update.Scene, update.Path,
            $"got a hurt of the partner, replayed: its '{machine.FsmName}' went from '{here.Name}' to " +
            $"'{wayHere.ToState}', as from '{fromThere}' there"
        );
    }

    private static bool IsSharedRoomDamager(DamageHero damager, PlayMakerFSM machine) =>
        IsRoomObject(damager) && Entity.OwnCreatures.Owning(damager.gameObject) == null &&
        !machine.gameObject.name.StartsWith(ZapTendrilName, StringComparison.Ordinal);

    private static bool IsOnItsWay(FsmState state) {
        return Array.Exists(state.Transitions, way => way.EventName == "FINISHED");
    }
}
