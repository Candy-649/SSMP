using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The tells with a delay that a creature that every game runs by itself sends to a part of the room that looks at the
/// player that the creature goes after (see GamePatcher.NoteDelayedTell): the pin cast of the weaver tells the needles
/// a quarter of a second after it starts, the widow tells her second bell and the conductor one of its spears a fifth
/// of a second after. A part that the creature tells at once as it starts a step of the scene host's looks where that
/// game had the player (see OwnCreatures.TargetStood), but one told so late looked where its own game had the player by
/// then, in each game a little apart, as that stand-in was gone (review of 822fa36).
///
/// The scene host's game tells the members in the room where the player was as the tell reached the part there. A game
/// that follows notes where it has the player itself as the time of the tell is up here, and has the part look where
/// the scene host's game had them, if that word came already; if not, it holds the tell for up to
/// <see cref="DelayedLookWait"/> for the word, and has the part look where it noted, if none comes by then (USER 12-02
/// "那为什么不能闹钟响的时候再发", "可以闹钟响了先看人在哪，然后等一会儿，没消息到就自己摆了"). The word and the time of
/// the tell here come about together: the creature here takes the step that tells a moment after the scene host's, by
/// as long as the word takes.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells where the player that it goes after
    /// was as a tell of it with a delay reached a part of the room in the scene host's game (see
    /// <see cref="TellDelayedLook"/>): <see cref="CoopSaveUpdate.StateName"/> is the event, the first of
    /// <see cref="CoopSaveUpdate.Names"/> where the part is, and <see cref="CoopSaveUpdate.Values"/> where the player
    /// was.
    /// </summary>
    private const ushort OwnDelayedLookPart = 27;

    /// <summary>
    /// How long a game that follows holds a tell with a delay for the word of where the scene host's game had the
    /// player, in seconds (see <see cref="TakesDelayedTell"/>).
    /// </summary>
    private const float DelayedLookWait = 0.2f;

    /// <summary>
    /// How long a word of where the scene host's game had the player keeps for a tell that is still to go here, in
    /// seconds: the creature here may be a little behind the scene host's.
    /// </summary>
    private const float DelayedLookKept = 1f;

    /// <summary>
    /// The words of where the scene host's game had the player as a tell with a delay reached a part of the room there,
    /// which came before that tell went here, by the tell (see <see cref="DelayedLookKey"/>), the oldest first.
    /// </summary>
    private readonly Dictionary<string, List<(float CameAt, CoopSaveUpdate Word)>> _delayedLooks = new();

    /// <summary>
    /// The tells with a delay that wait here for the word of where the scene host's game had the player, the oldest
    /// first.
    /// </summary>
    private readonly List<HeldTell> _heldTells = [];

    /// <summary>
    /// A tell with a delay that waits here for the word of where the scene host's game had the player: how it goes on,
    /// the creature, where the part is, the player whom the creature goes after and where this game had them as the
    /// time of the tell was up, and when that was.
    /// </summary>
    private sealed record HeldTell(
        string Key,
        Action<Fsm, FsmEventTarget?, FsmEvent?> Orig,
        Fsm Sender,
        FsmEventTarget Target,
        FsmEvent? Event,
        FsmEventData? Data,
        GameObject Creature,
        string Told,
        GameObject Player,
        Vector3 Own,
        float Since
    );

    /// <summary>
    /// Takes a tell with a delay of a creature that every game runs by itself to a part of the room that looks at a
    /// player, as its time is up (see GamePatcher.TakeDelayedTell), returning whether it went or waits here: in the
    /// scene host's game it goes as it is, told to the others; in a game that follows, it goes where the scene host's
    /// game had the player, or waits for that word.
    /// </summary>
    /// <param name="orig">How the event goes.</param>
    /// <param name="self">The state machine that sends it.</param>
    /// <param name="eventTarget">Where it goes.</param>
    /// <param name="fsmEvent">The event.</param>
    private bool TakesDelayedTell(
        Action<Fsm, FsmEventTarget?, FsmEvent?> orig,
        Fsm self,
        FsmEventTarget? eventTarget,
        FsmEvent? fsmEvent
    ) {
        if (eventTarget == null || GamePatcher.TakeDelayedTell(eventTarget) is not { } tell ||
            AimedAtHere(tell.Creature) is not { } player) {
            return false;
        }

        var place = OwnCreatures.PlaceOf(tell.Creature);
        var told = ScenePath.Get(tell.Told.transform);
        var eventName = fsmEvent?.Name ?? "";
        if (OwnCreatures.RunsHere(tell.Creature)) {
            TellDelayedLook(tell.Creature, place, told, eventName, player);
            return false;
        }

        if (!OwnCreatures.FollowsSceneHost(tell.Creature)) {
            return false;
        }

        var key = DelayedLookKey(tell.Creature.scene.name, place, told, eventName);
        var own = player.transform.position;
        if (TakeDelayedLookWord(key) is { } word) {
            var there = new Vector3(word.Word.Values[0], word.Word.Values[1], own.z);
            Logger.Info(
                $"[Own creatures] '{told}', told {eventName} by '{place}' after a delay, looks at the player that it " +
                $"goes after where the scene host's game had them as it was told there, ({there.x:F1}, " +
                $"{there.y:F1}), {Vector2.Distance(own, there):F1} from where {GamePatcher.DescribePlayer(player)} is " +
                $"here; the word came {Time.unscaledTime - word.CameAt:F2}s before"
            );
            LookAsTold(tell.Creature, there, () => orig(self, eventTarget, fsmEvent));
            return true;
        }

        _heldTells.Add(new HeldTell(
            key, orig, self, eventTarget, fsmEvent, Fsm.EventData, tell.Creature, told, player, own, Time.unscaledTime
        ));
        Logger.Info(
            $"[Own creatures] '{told}', told {eventName} by '{place}' after a delay, waits up to " +
            $"{DelayedLookWait:F1}s for where the scene host's game had the player that it goes after as it was told " +
            $"there; {GamePatcher.DescribePlayer(player)} is at ({own.x:F1}, {own.y:F1}) here"
        );
        return true;
    }

    /// <summary>
    /// Tells the members in the room where the player that a creature goes after is as a tell of it with a delay
    /// reaches a part of the room here, in the scene host's game, where the part looks then.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="place">Its name in every game (see OwnCreatures.PlaceOf).</param>
    /// <param name="told">Where the part is.</param>
    /// <param name="eventName">The event that reaches it.</param>
    /// <param name="player">The player.</param>
    private void TellDelayedLook(GameObject creature, string place, string told, string eventName, GameObject player) {
        var at = player.transform.position;
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            PartCount = OwnDelayedLookPart,
            Scene = creature.scene.name,
            ObjectPath = place,
            StateName = eventName,
            Names = [told],
            Values = [at.x, at.y]
        });
        Logger.Info(
            $"[Own creatures] '{place}' tells '{told}' {eventName} after a delay, as " +
            $"{GamePatcher.DescribePlayer(player)}, whom it goes after, is at ({at.x:F1}, {at.y:F1}): told to the " +
            "members in the room"
        );
    }

    /// <summary>
    /// Takes the word of where the scene host's game had the player as a tell with a delay reached a part of the room
    /// there (see <see cref="TellDelayedLook"/>): the tell here that waits for it goes there, or, if none waits yet, the
    /// word keeps for the tell to come (see <see cref="DelayedLookKept"/>).
    /// </summary>
    /// <param name="update">The word.</param>
    private void OnDelayedLook(CoopSaveUpdate update) {
        var key = DelayedLookKey(update.Scene, update.ObjectPath, update.Names[0], update.StateName);
        var held = _heldTells.Find(tell => tell.Key == key);
        if (held == null) {
            if (!_delayedLooks.TryGetValue(key, out var words)) {
                _delayedLooks[key] = words = [];
            }

            words.Add((Time.unscaledTime, update));
            return;
        }

        _heldTells.Remove(held);
        var there = new Vector3(update.Values[0], update.Values[1], held.Own.z);
        Logger.Info(
            $"[Own creatures] '{held.Told}', told {update.StateName} by '{update.ObjectPath}' after a delay, has the " +
            $"word of the scene host's game {Time.unscaledTime - held.Since:F2}s after, and looks at the player that " +
            $"it goes after where that game had them, ({there.x:F1}, {there.y:F1}), " +
            $"{Vector2.Distance(held.Own, there):F1} from where {GamePatcher.DescribePlayer(held.Player)} was here"
        );
        LetHeldTellGo(held, there);
    }

    /// <summary>
    /// Has each tell with a delay that waited for <see cref="DelayedLookWait"/> with no word of the scene host's game go
    /// where this game had the player as its time was up, and lets go of the words that came for no tell here.
    /// </summary>
    private void UpdateHeldTells() {
        if (_heldTells.Count == 0 && _delayedLooks.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        foreach (var held in _heldTells.FindAll(tell => now - tell.Since >= DelayedLookWait)) {
            _heldTells.Remove(held);
            Logger.Info(
                $"[Own creatures] '{held.Told}', told {held.Event?.Name} by '{OwnCreatures.PlaceOf(held.Creature)}' " +
                $"after a delay, had no word of the scene host's game in {DelayedLookWait:F1}s, and looks at the " +
                $"player that it goes after where this game had them as it was told, ({held.Own.x:F1}, " +
                $"{held.Own.y:F1})"
            );
            LetHeldTellGo(held, held.Own);
        }

        foreach (var key in _delayedLooks.Keys.ToList()) {
            var words = _delayedLooks[key];
            foreach (var (_, word) in words.Where(entry => now - entry.CameAt > DelayedLookKept)) {
                Logger.Info(
                    $"[Own creatures] The word of where the scene host's game had the player as '{word.Names[0]}' " +
                    $"was told {word.StateName} by '{word.ObjectPath}' after a delay there found no such tell here " +
                    $"in {DelayedLookKept:F0}s"
                );
            }

            words.RemoveAll(entry => now - entry.CameAt > DelayedLookKept);
            if (words.Count == 0) {
                _delayedLooks.Remove(key);
            }
        }
    }

    /// <summary>
    /// The oldest word of where the scene host's game had the player as a tell with a delay reached a part of the room
    /// there that came for a tell here, which it takes, or null if none came.
    /// </summary>
    /// <param name="key">The tell (see <see cref="DelayedLookKey"/>).</param>
    private (float CameAt, CoopSaveUpdate Word)? TakeDelayedLookWord(string key) {
        if (!_delayedLooks.TryGetValue(key, out var words)) {
            return null;
        }

        var word = words[0];
        words.RemoveAt(0);
        if (words.Count == 0) {
            _delayedLooks.Remove(key);
        }

        return word;
    }

    /// <summary>
    /// Has a tell with a delay that waited here go on as it would have as its time was up, with what was told of it
    /// then (see Fsm.EventData), and the part look at the player that the creature goes after at a place.
    /// </summary>
    /// <param name="held">The tell.</param>
    /// <param name="place">Where the part looks for the player.</param>
    private static void LetHeldTellGo(HeldTell held, Vector3 place) {
        var data = Fsm.EventData;
        Fsm.EventData = held.Data;
        try {
            LookAsTold(held.Creature, place, () => held.Orig(held.Sender, held.Target, held.Event));
            held.Sender.UpdateStateChanges();
        } finally {
            Fsm.EventData = data;
        }
    }

    /// <summary>
    /// Tells a part of the room something while it looks for the player that a creature goes after at a place (see
    /// OwnCreatures.TargetStood), and then as it did before.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="place">The place.</param>
    /// <param name="tell">What tells the part.</param>
    private static void LookAsTold(GameObject creature, Vector3 place, Action tell) {
        var outer = OwnCreatures.TargetSeen;
        OwnCreatures.SeeTargetThere(creature, place, place);
        try {
            tell();
        } finally {
            OwnCreatures.SeeTargetHere(outer);
        }
    }

    /// <summary>
    /// What names a tell with a delay in every game alike: the room, the creature (see OwnCreatures.PlaceOf), where the
    /// part is and the event.
    /// </summary>
    private static string DelayedLookKey(string scene, string place, string told, string eventName) {
        return $"{scene}|{place}|{told}|{eventName}";
    }

    /// <summary>
    /// Lets go of the tells that wait here and of the words that came, as the room is left.
    /// </summary>
    private void ForgetDelayedTells() {
        _heldTells.Clear();
        _delayedLooks.Clear();
    }
}
