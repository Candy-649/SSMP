using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Ui;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The events that are kept from a state machine until every player is there for what they start: the start of a room
/// by its trigger, an event that starts the fight of a boss room, a challenge at a spot, a call of a fight, the fight
/// or step of the story after a talk, and the water that rises after the players. Each of them says by itself what it
/// waits for (see <see cref="IsHeldBack"/>), which is asked as the event comes and again in every frame while it is
/// kept; once none of them holds it back, it is sent again.
///
/// A state machine has one event kept at most, whoever wants it kept. One that both the talk of its room and everyone
/// being in the room hold back, as the event that starts the boss of a shrine, which another player passes on while
/// this one still reads outside the room, waits for the talk first and then for the room, in one wait: the player stays
/// free and the creature still from the first to the last of it.
///
/// A story scene is kept in a way of its own, as it starts only for a player who stands at it (see HeldStory); a sign
/// of a player is refused rather than kept (D42, ruled 10-14). An act of the player's own that would start a fight, the
/// interact button, a strike, a hook, a turn to leave or a challenge, is kept like any start (code tidy 12-24): a
/// challenge and a call of a fight were refused too until then, and had to be made again.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The events that are kept until every player is there for them, by the state machine that waits for each.
    /// </summary>
    private readonly Dictionary<Fsm, HeldEvent> _heldEvents = new();

    /// <summary>
    /// The bodies of creatures that are kept still while an event of theirs is held (see HeldEvent.HoldStill): how each
    /// was going as it was stopped, and how many state machines of it wait. One that two waits held went on down out of
    /// the world as the first of them let it go (review of 766bb64).
    /// </summary>
    private static readonly Dictionary<Rigidbody2D, (Vector2 Velocity, int Holds)> StillBodies = new();

    /// <summary>
    /// The state machine that an event that was kept is sent to again right now (see <see cref="ReleaseHeldEvents"/>),
    /// or null. What goes with the event as it goes on, as telling the other players, was done as it was let go.
    /// </summary>
    private Fsm? _resentKept;

    /// <summary>
    /// Whether an event waits for other players, by what keeps one until they are there: the talk before it, the
    /// trigger of its room, everyone being in the room, the water, or for a challenge or a call of a fight, everyone
    /// being in the room. It is kept then (see <see cref="Hold"/>).
    /// </summary>
    private bool IsHeldBack(Fsm fsm, FsmState state, string eventName) {
        return TryHoldFightGate(fsm, state, eventName) || TryHoldStart(fsm, state, eventName) ||
               TryHoldEventStart(fsm, state, eventName) || TryHoldWater(fsm, state, eventName) ||
               TryHoldChallenge(fsm, state, eventName) || TryHoldFightCall(fsm, state, eventName);
    }

    /// <summary>
    /// Keeps an event until every player is there for it, in the place of any other that the state machine has kept.
    /// </summary>
    /// <param name="fsm">The state machine that waits.</param>
    /// <param name="state">The state that it waits in.</param>
    /// <param name="eventName">The event.</param>
    /// <param name="why">What it waits for, for the log.</param>
    /// <param name="isLocalThere">Whether the local player is there for it, and waits for the others.</param>
    /// <returns>What is kept, if it wasn't, or was for something else, or null if it goes on being kept as it is.
    /// </returns>
    private HeldEvent? Hold(Fsm fsm, FsmState state, string eventName, string why, bool isLocalThere) {
        if (!_heldEvents.TryGetValue(fsm, out var held) || held.StateName != state.Name) {
            held?.LetGo(false);
            held = new HeldEvent(state.Name);
            _heldEvents[fsm] = held;
        }

        held.IsLocalThere = isLocalThere;
        if (held.EventName == eventName && held.Why == why) {
            return null;
        }

        if (held.EventName != eventName) {
            held.EventName = eventName;
            held.IsAfterDialogue = false;
            held.StaysInTalk = false;
            held.Shape = null;
            held.Room = null;
        }

        held.Why = why;
        Logger.Info($"Holding back '{eventName}' of '{GetPath(fsm)}' in '{state.Name}' until {why}");
        return held;
    }

    /// <summary>
    /// What is kept of an event that comes to a state machine now, or null if it isn't kept. Nor is one with which it
    /// goes into a step of the scene host's creature: it started already where it came from.
    /// </summary>
    private HeldEvent? FindHeld(Fsm fsm, FsmState state, string eventName) {
        return _heldEvents.TryGetValue(fsm, out var held) && held.StateName == state.Name &&
               held.EventName == eventName && !Entity.OwnCreatures.PlaysSceneHostsStep(fsm)
            ? held
            : null;
    }

    /// <summary>
    /// Sends the events that were kept once every player is there for them, tells the players about those that still
    /// wait, and forgets those whose state machine went on without them, or whose fight turns out to be over (see
    /// <see cref="IsOverForSceneHost"/>).
    /// </summary>
    private void ReleaseHeldEvents() {
        if (_heldEvents.Count == 0) {
            return;
        }

        foreach (var pair in _heldEvents.ToList()) {
            var fsm = pair.Key;
            var held = pair.Value;
            if (fsm.GameObject == null || fsm.ActiveState is not { } state || state.Name != held.StateName ||
                IsOverForSceneHost(held.Room)) {
                _heldEvents.Remove(fsm);
                held.LetGo(false);
                continue;
            }

            if (IsHeldBack(fsm, state, held.EventName)) {
                // In a talk they can't even pause, and one who is in another room, or left the game, may be long
                if (held.StaysInTalk && !AreOthers(player => player.IsInLocalScene)) {
                    held.StaysInTalk = false;
                    FreeHero(held);
                }

                NotifyWaiting(held);
                continue;
            }

            EndHold(fsm, held);
            _resentKept = fsm;
            try {
                fsm.Event(held.EventName);
            } finally {
                _resentKept = null;
            }
        }
    }

    /// <summary>
    /// Takes it that an event that was kept goes on now: what its room gave back to the local player while it waited is
    /// taken again, the creature moves again, and the room waits no more.
    /// </summary>
    private void EndHold(Fsm fsm, HeldEvent held) {
        _heldEvents.Remove(fsm);
        RestoreHero(held);
        held.LetGo(true);
        if (held.Room is { } room) {
            EndRoomWait(room, true);
        }

        Logger.Info($"'{GetPath(fsm)}' goes on with '{held.EventName}' in '{held.StateName}': {held.Why}");
    }

    /// <summary>
    /// Tells the local player that they wait, and the others that someone does, if they weren't told recently. One who
    /// is out of the room that everyone has to be in is told that a teammate waits there; one who still reads words
    /// that they missed, or has yet to reach a trigger, hears it from the teammate's own game once that one waits. In a
    /// talk that all of them are in, all see it, as at a wish.
    /// </summary>
    private void NotifyWaiting(HeldEvent held) {
        if (held.StaysInTalk && _playerData.Keys.All(BusyPeople.ShareATalk)) {
            return;
        }

        if (!held.IsLocalThere) {
            if (held.Shape != null) {
                OnTeammateWaiting();
            }

            return;
        }

        NotifyLocalWaits(ref held.NextNoticeTime);
    }

    /// <summary>
    /// Tells the local player that they wait, and the others that someone does, if they weren't told recently.
    /// </summary>
    /// <param name="nextNoticeTime">When they hear it next, in unscaled seconds.</param>
    private void NotifyLocalWaits(ref float nextNoticeTime) {
        if (Time.unscaledTime < nextNoticeTime) {
            return;
        }

        nextNoticeTime = Time.unscaledTime + NoticeInterval;
        UiManager.InternalChatBox.AddMessage(WaitingMessage);
        TellTeammatesWaiting();
    }

    /// <summary>
    /// Forgets the events that were kept, as their room goes.
    /// </summary>
    private void ForgetHeldEvents() {
        foreach (var held in _heldEvents.Values) {
            held.LetGo(false);
        }

        _heldEvents.Clear();
    }

    /// <summary>
    /// Sends the events that were kept to the state machines that still wait for them, as this game is no longer
    /// connected: what waited goes on without the other players. The start of a room by its trigger and the water were
    /// only forgotten then, so the room stayed as it was unless its trigger set it off again.
    /// </summary>
    private void SendHeldEventsAlone() {
        var kept = _heldEvents.ToList();
        _heldEvents.Clear();
        foreach (var (fsm, held) in kept) {
            if (fsm.GameObject == null || fsm.ActiveState?.Name != held.StateName) {
                held.LetGo(false);
                continue;
            }

            Logger.Info(
                $"'{GetPath(fsm)}' goes on with '{held.EventName}' in '{held.StateName}' without the other players, " +
                "as this game is no longer connected"
            );
            RestoreHero(held);
            held.LetGo(true);
            fsm.Event(held.EventName);
        }
    }

    /// <summary>
    /// An event that is kept until every player is there for it, with what was given back to the local player and what
    /// was kept still while it waits.
    /// </summary>
    private sealed class HeldEvent : FreedHero {
        /// <summary>
        /// The state of the state machine that waits for the event.
        /// </summary>
        public readonly string StateName;

        /// <summary>
        /// The event.
        /// </summary>
        public string EventName = "";

        /// <summary>
        /// What it waits for now, for the log.
        /// </summary>
        public string Why = "";

        /// <summary>
        /// Whether it came of a talk of the local player, the end of which it waits for in every game. As it comes,
        /// that is told by what sends it (see <see cref="TryHoldFightGate"/>), but not once it is kept and asked about
        /// again.
        /// </summary>
        public bool IsAfterDialogue;

        /// <summary>
        /// Whether the local player stays in the talk that it came of as they wait (see SharedStep.StaysInTalk).
        /// </summary>
        public bool StaysInTalk;

        /// <summary>
        /// The part of its boss room that players must be in, for an event that waits for everyone to be in the room.
        /// </summary>
        public RoomShape? Shape;

        /// <summary>
        /// The room that waits for the other players with it, or null.
        /// </summary>
        public BossRoom? Room;

        /// <summary>
        /// Whether the local player is there for it, and waits for the others.
        /// </summary>
        public bool IsLocalThere;

        /// <summary>
        /// When the players hear next that the local player waits, in unscaled seconds.
        /// </summary>
        public float NextNoticeTime;

        /// <summary>
        /// The switch of a state machine of the local hero's by which what sent the event has them stand through the
        /// intro that it starts, which is let go of while the event is kept (see TryHoldFightCall), or null.
        /// </summary>
        public FsmBool? HeroHoldSwitch;

        /// <summary>
        /// The body of the creature that waits, kept still while it waits (see <see cref="HoldStill"/>), or null.
        /// </summary>
        private Rigidbody2D? _body;

        public HeldEvent(string stateName) {
            StateName = stateName;
        }

        /// <summary>
        /// Keeps the creature whose FSM waits where it is while it waits, if its room set it going: the room that
        /// shoots its boss up out of the ground and down into the arena tells it of its fight as it lands, and only the
        /// start of the fight stops it, so held there it went on down out of the world, where the game took it for dead
        /// and the fight for won before anybody fought it (the user, 11-07). Only a body that nothing but its scripts
        /// moves is stopped, by its speed alone: one that falls lands by itself, and everything of it is still there to
        /// hit and be hit while it waits. A creature that the wait of another state machine of it keeps still already
        /// stays so until both let it go (see <see cref="StillBodies"/>).
        /// </summary>
        /// <param name="gameObject">The object of the FSM that waits.</param>
        public void HoldStill(GameObject gameObject) {
            if (_body is not null || !gameObject.TryGetComponent<Rigidbody2D>(out var body)) {
                return;
            }

            if (StillBodies.TryGetValue(body, out var still)) {
                StillBodies[body] = (still.Velocity, still.Holds + 1);
            } else if (body.bodyType == RigidbodyType2D.Kinematic && body.linearVelocity != Vector2.zero) {
                StillBodies[body] = (body.linearVelocity, 1);
                body.linearVelocity = Vector2.zero;
            } else {
                return;
            }

            _body = body;
        }

        /// <summary>
        /// Lets the creature that waited move again once no other wait keeps it still (see <see cref="HoldStill"/>):
        /// going on as it was going when it goes on with what it waited for, or left as it is when its FSM went on
        /// without it, whose new state says how it goes.
        /// </summary>
        /// <param name="asItWasGoing">Whether it goes on as it was going.</param>
        public void LetGo(bool asItWasGoing) {
            // Not Unity's ==: a body gone with its room is still counted off
            if (_body is not { } body) {
                return;
            }

            _body = null;
            var still = StillBodies[body];
            if (still.Holds > 1) {
                StillBodies[body] = (still.Velocity, still.Holds - 1);
                return;
            }

            StillBodies.Remove(body);
            if (asItWasGoing) {
                body.linearVelocity = still.Velocity;
            }
        }
    }
}
