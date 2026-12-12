using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The looks of their own of the parts of the room that a creature that every game runs by itself set off, at the
/// player that the creature goes after. What such a part looks at as the creature starts a step goes where the game
/// that took the step had the player stand (see OwnCreatures.TargetStood), but a part goes into looks of its own later
/// too, which each game took where it had the player then, in each a little apart: the needles of the weaver, which
/// the weaver tells a quarter of a second after it starts its cast, and their second pattern half a second after the
/// first; the turn of a spear of the conductor to the player after it flew up, its aim once more a frame later, and
/// the spear that goes by itself every two seconds; the boulders of two fights, which aim once more a frame later
/// (FsmScan over every room: the looks of 8 machines of 4 fights with something under them that hurts; the 77 others,
/// of crows, fleas, flies, a pilgrim and the like, which hurt nobody, stay as they are).
///
/// The scene host's game tells the members in the room where it had the player as such a part goes into such a look
/// there. A game that follows has its part go into it where the scene host's game had them, if that word came already;
/// if not, it notes where it has the player itself, holds the part back for up to <see cref="PartLookWait"/> for the
/// word, and has it go in where it noted, if none comes by then (USER 12-02 "那为什么不能闹钟响的时候再发",
/// "可以闹钟响了先看人在哪，然后等一会儿，没消息到就自己摆了", "为啥第二阵又按照各自看到的位置摆", "扫吧",
/// "补吧，但是0.2秒是不是太长了，可以先试试短一点，看看够不够"). Each game gets to the look by itself, and the word and
/// the look here come about together: the creature here took the step that set the part off a moment after the scene
/// host's, by about as long as the word takes. What the part goes on into in the same run, in the same frame, looks
/// where that look did, with no word of its own.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells where the player that it goes after
    /// was as a part of the room that it set off went into a look of its own in the scene host's game (see
    /// <see cref="TellPartLook"/>): <see cref="CoopSaveUpdate.ObjectPath"/> is where the part is,
    /// <see cref="CoopSaveUpdate.FsmName"/> and <see cref="CoopSaveUpdate.StateName"/> its state machine and the state
    /// of the look, and <see cref="CoopSaveUpdate.Values"/> where the player was.
    /// </summary>
    private const ushort OwnPartLookPart = 27;

    /// <summary>
    /// How long a game that follows holds a part back from a look of its own for the word of where the scene host's
    /// game had the player, in seconds (USER 12-02 "0.2秒是不是太长了，可以先试试短一点").
    /// </summary>
    private const float PartLookWait = 0.1f;

    /// <summary>
    /// How long a word of where the scene host's game had the player keeps for a look that is still to come here, in
    /// seconds: the part here may get to it a little after the scene host's.
    /// </summary>
    private const float PartLookKept = 1f;

    /// <summary>
    /// The words of where the scene host's game had the player as a part went into a look of its own there, which came
    /// before the part got to that look here, by the look (see <see cref="PartLookKey"/>), the oldest first.
    /// </summary>
    private readonly Dictionary<string, List<(float CameAt, CoopSaveUpdate Word)>> _partLooks = new();

    /// <summary>
    /// The parts held back here from a look of their own for the word of the scene host's game, the oldest first.
    /// </summary>
    private readonly List<HeldLook> _heldLooks = [];

    /// <summary>
    /// The state machine of a part that went into a look of its own last, told of or as told, and the frame: what it
    /// goes on into in that frame looks where that look did, with no word of its own.
    /// </summary>
    private (Fsm Fsm, int Frame)? _lookRun;

    /// <summary>
    /// The creature that every game runs by itself whose state starts now (see EnterOwnState): what it sets off of the
    /// room as it starts the step looks where the game that took the step had the player stand (see
    /// OwnCreatures.TargetStood), and not as a look of its own.
    /// </summary>
    private GameObject? _stepOf;

    /// <summary>
    /// A part held back here from a look of its own: the look, its state machine, the state that it goes into and the
    /// one that it waits in, the creature that set it off, where the part and the creature are, the player whom the
    /// creature goes after and where this game had them as the part was to go in, and when that was.
    /// </summary>
    private sealed record HeldLook(
        string Key,
        Fsm Fsm,
        FsmState Into,
        FsmState From,
        GameObject Creature,
        string Part,
        string Place,
        string Player,
        Vector3 Own,
        float Since
    );

    /// <summary>
    /// Takes a part of the room as it goes by itself into a state where it looks at the player that a creature that
    /// every game runs by itself goes after (see GamePatcher.LooksOnceAtAPlayer), when that creature set it off (see
    /// GamePatcher.SetOffCreatureOf) and something under it hurts, returning whether it went in or waits here: in the
    /// scene host's game it goes in as it is, told to the others; in a game that follows, it goes in where the scene
    /// host's game had the player, or waits for that word. Not where the creature starts a step now (see
    /// <see cref="_stepOf"/>), nor while the creature goes after no one, as then each game's part looks at that game's
    /// own player.
    /// </summary>
    /// <param name="orig">How the switch goes.</param>
    /// <param name="self">The state machine of the part.</param>
    /// <param name="toState">The state that it goes into.</param>
    private bool HoldsPartLook(Action<Fsm, FsmState> orig, Fsm self, FsmState toState) {
        if (_lookRun is { } run && run.Fsm == self && run.Frame == Time.frameCount) {
            return false;
        }

        // Held back already: the same look again waits on, and a switch into another state leaves the look behind
        if (_heldLooks.Count > 0 && _heldLooks.Find(look => look.Fsm == self) is { } held) {
            if (held.Into == toState) {
                MachineSwitchToStateField?.SetValue(self, null);
                return true;
            }

            _heldLooks.Remove(held);
            Logger.Info(
                $"[Own creatures] '{held.Part}' goes into '{toState.Name}' of '{self.Name}' as it waits for the word " +
                $"of '{held.Into.Name}', which it goes into no more"
            );
        }

        var part = self.GameObject;
        if (!GamePatcher.LooksOnceAtAPlayer(toState) || GamePatcher.SetOffCreatureOf(part) is not { } creature ||
            creature == _stepOf || OwnCreatures.Owning(part) != null ||
            GamePatcher.TargetOf(creature) is not { } player || part.GetComponentInChildren<DamageHero>(true) == null) {
            return false;
        }

        var partPath = ScenePath.Get(part.transform);
        var place = OwnCreatures.PlaceOf(creature);
        var who = GamePatcher.DescribePlayer(player);
        if (OwnCreatures.RunsHere(creature)) {
            TellPartLook(part, partPath, MachineKeys.Of(self), toState.Name, place, player, who);
            _lookRun = (self, Time.frameCount);
            EnterQuietOnTheWay(orig, self, toState);
            return true;
        }

        if (!OwnCreatures.FollowsSceneHost(creature)) {
            return false;
        }

        var key = PartLookKey(part.scene.name, partPath, MachineKeys.Of(self), toState.Name);
        var own = player.transform.position;
        MachineSwitchToStateField?.SetValue(self, null);
        if (TakePartLookWord(key) is { } word) {
            var there = new Vector3(word.Word.Values[0], word.Word.Values[1], own.z);
            Logger.Info(
                $"[Own creatures] '{partPath}', set off by '{place}', goes into '{toState.Name}' of '{self.Name}' " +
                "and looks at the player that the creature goes after where the scene host's game had them as it " +
                $"went into it there, ({there.x:F1}, {there.y:F1}), {Vector2.Distance(own, there):F1} from where " +
                $"{who} is here; the word came {Time.unscaledTime - word.CameAt:F2}s before"
            );
            GoIntoLook(self, toState, creature, there);
            return true;
        }

        _heldLooks.Add(new HeldLook(
            key, self, toState, self.ActiveState, creature, partPath, place, who, own, Time.unscaledTime
        ));
        Logger.Info(
            $"[Own creatures] '{partPath}', set off by '{place}', waits up to {PartLookWait:F1}s before " +
            $"'{toState.Name}' of '{self.Name}', where it looks at the player that the creature goes after, for " +
            "where the scene host's game had them as it went into it there; " +
            $"{who} is at ({own.x:F1}, {own.y:F1}) here"
        );
        return true;
    }

    /// <summary>
    /// Tells the members in the room where the player that a creature goes after is as a part of the room that it set
    /// off goes into a look of its own here, in the scene host's game, where the part looks then.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="partPath">Where the part is.</param>
    /// <param name="fsmName">The name by which every game knows its state machine (see MachineKeys).</param>
    /// <param name="stateName">The state of the look.</param>
    /// <param name="place">The creature's name in every game (see OwnCreatures.PlaceOf).</param>
    /// <param name="player">The player.</param>
    /// <param name="who">Who the player is, for the log.</param>
    private void TellPartLook(
        GameObject part,
        string partPath,
        string fsmName,
        string stateName,
        string place,
        GameObject player,
        string who
    ) {
        var at = player.transform.position;
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            PartCount = OwnPartLookPart,
            Scene = part.scene.name,
            ObjectPath = partPath,
            FsmName = fsmName,
            StateName = stateName,
            Values = [at.x, at.y]
        });
        Logger.Info(
            $"[Own creatures] '{partPath}', set off by '{place}', goes into '{stateName}' of '{fsmName}', where it " +
            $"looks at the player that the creature goes after, as {who} is at ({at.x:F1}, {at.y:F1}): told to the " +
            "members in the room"
        );
    }

    /// <summary>
    /// Takes the word of where the scene host's game had the player as a part of the room went into a look of its own
    /// there (see <see cref="TellPartLook"/>): the part here that waits for it goes in there, or, if none waits yet,
    /// the word keeps for the look to come (see <see cref="PartLookKept"/>).
    /// </summary>
    /// <param name="update">The word.</param>
    private void OnPartLook(CoopSaveUpdate update) {
        var key = PartLookKey(update.Scene, update.ObjectPath, update.FsmName, update.StateName);
        var held = _heldLooks.Find(look => look.Key == key);
        if (held == null) {
            if (!_partLooks.TryGetValue(key, out var words)) {
                _partLooks[key] = words = [];
            }

            words.Add((Time.unscaledTime, update));
            return;
        }

        _heldLooks.Remove(held);
        var there = new Vector3(update.Values[0], update.Values[1], held.Own.z);
        Logger.Info(
            $"[Own creatures] '{held.Part}' has the word of the scene host's game " +
            $"{Time.unscaledTime - held.Since:F2}s after it was to go into '{held.Into.Name}' of '{held.Fsm.Name}', " +
            "and looks at the player that the creature goes after where that game had them, " +
            $"({there.x:F1}, {there.y:F1}), {Vector2.Distance(held.Own, there):F1} from where {held.Player} was here"
        );
        LetHeldLookGo(held, there);
    }

    /// <summary>
    /// Has each part that waited for <see cref="PartLookWait"/> with no word of the scene host's game go into its look
    /// where this game had the player as it was to go in, and lets go of the words that came for no look here.
    /// </summary>
    private void UpdateHeldLooks() {
        if (_heldLooks.Count == 0 && _partLooks.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        foreach (var held in _heldLooks.FindAll(look => now - look.Since >= PartLookWait)) {
            _heldLooks.Remove(held);
            Logger.Info(
                $"[Own creatures] '{held.Part}', set off by '{held.Place}', had no word of the scene host's game in " +
                $"{PartLookWait:F1}s, and goes into '{held.Into.Name}' of '{held.Fsm.Name}' looking at the player " +
                "that the creature goes after where this game had them as it was to go in, " +
                $"({held.Own.x:F1}, {held.Own.y:F1})"
            );
            LetHeldLookGo(held, held.Own);
        }

        foreach (var key in _partLooks.Keys.ToList()) {
            var words = _partLooks[key];
            foreach (var (_, word) in words.Where(entry => now - entry.CameAt > PartLookKept)) {
                Logger.Info(
                    $"[Own creatures] The word of where the scene host's game had the player as '{word.ObjectPath}' " +
                    $"went into '{word.StateName}' of '{word.FsmName}' there found no such look here in " +
                    $"{PartLookKept:F0}s"
                );
            }

            words.RemoveAll(entry => now - entry.CameAt > PartLookKept);
            if (words.Count == 0) {
                _partLooks.Remove(key);
            }
        }
    }

    /// <summary>
    /// The oldest word of where the scene host's game had the player as a part went into a look of its own there that
    /// came for a look here, which it takes, or null if none came.
    /// </summary>
    /// <param name="key">The look (see <see cref="PartLookKey"/>).</param>
    private (float CameAt, CoopSaveUpdate Word)? TakePartLookWord(string key) {
        if (!_partLooks.TryGetValue(key, out var words)) {
            return null;
        }

        var word = words[0];
        words.RemoveAt(0);
        if (words.Count == 0) {
            _partLooks.Remove(key);
        }

        return word;
    }

    /// <summary>
    /// Has a part that waited here go into its look, while it is still where it waited and is on: one that went on
    /// elsewhere by now, or was switched off, as at the end of the fight, goes into it no more.
    /// </summary>
    /// <param name="held">The part.</param>
    /// <param name="place">Where it looks for the player.</param>
    private void LetHeldLookGo(HeldLook held, Vector3 place) {
        if (held.Fsm.ActiveState != held.From || held.Fsm.FsmComponent is not { isActiveAndEnabled: true }) {
            Logger.Info(
                $"[Own creatures] '{held.Part}' is in '{held.Fsm.ActiveStateName}' of '{held.Fsm.Name}' now, not in " +
                $"'{held.From.Name}' where it waited, or is off, and goes into '{held.Into.Name}' no more"
            );
            return;
        }

        GoIntoLook(held.Fsm, held.Into, held.Creature, place);
    }

    /// <summary>
    /// Has a part go into a look of its own as it runs, looking for the player that the creature that set it off goes
    /// after at a place, and so what it goes on into in that run too (see OwnCreatures.TargetStood).
    /// </summary>
    /// <param name="fsm">The state machine of the part.</param>
    /// <param name="into">The state of the look.</param>
    /// <param name="creature">The creature.</param>
    /// <param name="place">The place.</param>
    private void GoIntoLook(Fsm fsm, FsmState into, GameObject creature, Vector3 place) {
        _lookRun = (fsm, Time.frameCount);
        var outer = OwnCreatures.TargetSeen;
        OwnCreatures.SeeTargetThere(creature, place, place);
        try {
            fsm.SetStateAsItRuns(into.Name);
        } finally {
            OwnCreatures.SeeTargetHere(outer);
        }
    }

    /// <summary>
    /// What names a look of a part in every game alike: the room, where the part is, its state machine and the state.
    /// </summary>
    private static string PartLookKey(string scene, string partPath, string fsmName, string stateName) {
        return $"{scene}|{partPath}|{fsmName}|{stateName}";
    }

    /// <summary>
    /// Lets go of the parts that wait here and of the words that came, as the room is left.
    /// </summary>
    private void ForgetPartLooks() {
        _heldLooks.Clear();
        _partLooks.Clear();
        _lookRun = null;
    }
}
