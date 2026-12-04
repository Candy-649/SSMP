using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Save;

using Fsm = HutongGames.PlayMaker.Fsm;

internal partial class CoopSave {
    private const ushort OwnPartLookPart = 27;
    private const float PartLookTimeout = 0.1f;
    private const float PartLookRetention = 1f;
    private const int PartLookQueueLimit = 128;

    private readonly List<PartLookWord> _partLookWords = [];
    private readonly List<PartLookWait> _partLookWaits = [];
    private GameObject? _startingCreatureStep;
    private Fsm? _partLookRun;
    private bool _partLookRunStarted;

    private readonly record struct PartLookKey(string Scene, string Path, string Machine, string State);
    private readonly record struct PartLookWord(PartLookKey Key, Vector2 Position, float At);

    private sealed record PartLookWait(
        PartLookKey Key, Fsm Machine, FsmState? From, FsmState Into, GameObject Creature, Vector3 LocalPosition
    ) {
        public float At { get; set; }
        public bool Played { get; set; }
    }

    private bool HoldsPartLook(Fsm fsm, FsmState next) {
        var sameRun = _partLookRun == fsm;
        if (sameRun && !_partLookRunStarted) {
            _partLookRunStarted = true;
            return false;
        }

        var now = Time.unscaledTime;
        var held = _partLookWaits.Find(wait => wait.Machine == fsm && !wait.Played);
        if (held != null) {
            if (held.Into == next) {
                MachineSwitchToStateField?.SetValue(fsm, null);
                return true;
            }

            held.Played = true;
            held.At = now;
        }

        var part = fsm.GameObject;
        if (part == null || OwnCreatures.Owning(part) != null ||
            GamePatcher.CreatureThatSetOffPart(part) is not { } creature || creature == _startingCreatureStep ||
            !GamePatcher.StartsWithPlayerLook(next) || GamePatcher.TargetOf(creature) is not { } player ||
            player == null ||
            part.GetComponentInChildren<DamageHero>(true) == null) {
            return false;
        }

        var key = new PartLookKey(part.scene.name, ScenePath.Get(part.transform), fsm.Name, next.Name);
        var position = player.transform.position;
        if (!_netClient.IsConnected || !IsMemberInRoom()) {
            return false;
        }

        if (OwnCreatures.RunsHere(creature)) {
            SendToRoomMembers(new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.OwnCreature,
                PartCount = OwnPartLookPart,
                Scene = key.Scene,
                ObjectPath = key.Path,
                FsmName = key.Machine,
                StateName = key.State,
                Values = [position.x, position.y]
            });
            return false;
        }

        if (!OwnCreatures.FollowsSceneHost(creature)) {
            return false;
        }

        if (TryTakePartLookWord(key, now, out var hostPosition)) {
            if (sameRun) {
                return false;
            }

            MachineSwitchToStateField?.SetValue(fsm, null);
            EnterPartLook(fsm, next, creature, new Vector3(hostPosition.x, hostPosition.y, position.z));
            return true;
        }

        if (_partLookWaits.Count == PartLookQueueLimit) {
            return false;
        }

        _partLookWaits.Add(new PartLookWait(key, fsm, fsm.ActiveState, next, creature, position) {
            At = now,
            Played = sameRun
        });
        if (!sameRun) {
            MachineSwitchToStateField?.SetValue(fsm, null);
        }

        return !sameRun;
    }

    private void OnPartLook(ClientPlayerData player, CoopSaveUpdate update) {
        if (!player.IsInLocalScene || !_checkedMembers.Contains(player.Id) || IsSceneHost?.Invoke() != false ||
            update.Scene != _activeSceneName || update.Values.Count != 2 ||
            !float.IsFinite(update.Values[0]) || !float.IsFinite(update.Values[1])) {
            return;
        }

        var key = new PartLookKey(update.Scene, update.ObjectPath, update.FsmName, update.StateName);
        var position = new Vector2(update.Values[0], update.Values[1]);
        var now = Time.unscaledTime;
        var index = _partLookWaits.FindIndex(wait => wait.Key == key && now - wait.At <= PartLookRetention);
        if (index >= 0) {
            var wait = _partLookWaits[index];
            _partLookWaits.RemoveAt(index);
            if (!wait.Played) {
                var aim = now - wait.At <= PartLookTimeout
                    ? new Vector3(position.x, position.y, wait.LocalPosition.z)
                    : wait.LocalPosition;
                ReleasePartLook(wait, aim);
            }

            return;
        }

        if (_partLookWords.Count == PartLookQueueLimit) {
            _partLookWords.RemoveAt(0);
        }

        _partLookWords.Add(new PartLookWord(key, position, now));
    }

    private bool TryTakePartLookWord(PartLookKey key, float now, out Vector2 position) {
        var index = _partLookWords.FindIndex(word => word.Key == key && now - word.At <= PartLookRetention);
        if (index < 0) {
            position = default;
            return false;
        }

        position = _partLookWords[index].Position;
        _partLookWords.RemoveAt(index);
        return true;
    }

    private void UpdateHeldPartLooks() {
        if (_partLookWaits.Count == 0 && _partLookWords.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        foreach (var wait in _partLookWaits.FindAll(wait => !wait.Played && now - wait.At >= PartLookTimeout)) {
            if (wait.Played || !_partLookWaits.Contains(wait)) {
                continue;
            }

            wait.Played = true;
            wait.At = now;
            ReleasePartLook(wait, wait.LocalPosition);
        }

        _partLookWaits.RemoveAll(wait => wait.Played && now - wait.At > PartLookRetention);
        _partLookWords.RemoveAll(word => now - word.At > PartLookRetention);
    }

    private void ReleasePartLook(PartLookWait wait, Vector3 position) {
        if (wait.Machine.ActiveState == wait.From &&
            wait.Machine.FsmComponent is { isActiveAndEnabled: true } && wait.Creature != null &&
            GamePatcher.CreatureThatSetOffPart(wait.Machine.GameObject) == wait.Creature) {
            EnterPartLook(wait.Machine, wait.Into, wait.Creature, position);
        }
    }

    private void EnterPartLook(Fsm fsm, FsmState next, GameObject creature, Vector3 position) {
        var (outerRun, outerStarted) = (_partLookRun, _partLookRunStarted);
        var outerTarget = OwnCreatures.TargetSeen;
        _partLookRun = fsm;
        _partLookRunStarted = false;
        OwnCreatures.SeeTargetThere(creature, position, position);
        try {
            fsm.SetStateAsItRuns(next.Name);
        } finally {
            OwnCreatures.SeeTargetHere(outerTarget);
            (_partLookRun, _partLookRunStarted) = (outerRun, outerStarted);
        }
    }

    private void ForgetPartLooks(bool finishLocally = false) {
        var pending = finishLocally ? _partLookWaits.FindAll(wait => !wait.Played) : null;
        _partLookWaits.Clear();
        _partLookWords.Clear();
        if (pending == null) {
            return;
        }

        foreach (var wait in pending) {
            try {
                ReleasePartLook(wait, wait.LocalPosition);
            } catch (Exception e) {
                LogInteractionError(e);
            }
        }
    }
}
