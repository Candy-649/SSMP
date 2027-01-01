using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Races against the racer of a room in a checked save, which the members run together and win together.
///
/// Each game has its own racer, its own track and its own count of laps, and only its own hero can cross a line in it,
/// so each runs the race itself. What makes it one race:
/// - A race starts only once every member said yes at their own prompt, which the prompts that need every member see
///   to. They then wait at the start line, in the dark the game puts them in there, until every member in the room is
///   there too, and leave it at the same moment, which each game works out alike from when each of them got there.
/// - They race one racer, which goes by the player in front, as it goes by the one player of a game alone: the game of
///   the member who comes first in the order of their save keys runs it, and says where it is a few times a second, and
///   the racers of the others go as that one does (see <see cref="OnRacerGoes"/>). Each used to go by its own player,
///   so that one who was behind had a slower one, and could have beaten it behind one who had lost (the user, 12-31).
/// - All of them win as soon as any of them beats the racer. Without that the race goes on for as long as any of them
///   runs, and ends for all of them at once as the last of them came second to the racer or is out (the user, 01-02).
///   Who is done before is held where the game would tell them that they lost, and sees the racer as the others do.
/// Who did not start with the others, as they came to the line too late, runs by themselves to the end, whatever comes
/// of the others (the user, 12-31).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long a player waits at the start line for the other members before running without them. They may still be
    /// reading what the racer says after the yes, so it is long.
    /// </summary>
    private const float RaceStartTimeout = 60f;

    /// <summary>
    /// How long after the last of the players got to the start line all of them leave it, in seconds, by when every
    /// game has heard of it: a word takes half the ping, which was 101 to 642 ms in the user's log of 12-31.
    /// </summary>
    private const float RaceStartLead = 0.25f;

    /// <summary>
    /// How long a player waits for the others, at the start line or once they are out, before the chat says why, in
    /// seconds.
    /// </summary>
    private const float RaceWaitToldAfter = 1f;

    /// <summary>
    /// How often the game that runs the racer says where it is, in seconds, as that of a lava that chases does (see
    /// <see cref="LavaSampleInterval"/>).
    /// </summary>
    private const float RacerTellInterval = LavaSampleInterval;

    /// <summary>
    /// How much of the way that a racer is behind where it is in the game that runs it, or ahead, it makes up in a
    /// second, and by which part of its speed it goes faster or slower for that at most.
    /// </summary>
    private const float RacerMakesUp = 2f, RacerMakesUpAtMost = 0.5f;

    /// <summary>
    /// The sender is at the start line of the track that <see cref="CoopSaveUpdate.ObjectPath"/> names.
    /// </summary>
    private const ushort RaceReady = 0;

    /// <summary>
    /// The sender beat the racer, which wins the race for every member who runs it with them.
    /// </summary>
    private const ushort RaceWon = 1;

    /// <summary>
    /// The sender is done without a win: they came second to the racer, crossed a line in the wrong order or gave up.
    /// </summary>
    private const ushort RaceOut = 2;

    /// <summary>
    /// The sender runs already, without the one who is at the start line now.
    /// </summary>
    private const ushort RaceRunsAlready = 3;

    /// <summary>
    /// The sender finished a lap: <see cref="CoopSaveUpdate.Part"/> says how many they have.
    /// </summary>
    private const ushort RaceLap = 4;

    /// <summary>
    /// How the racer goes in the game of the sender, which runs it.
    /// </summary>
    private const ushort RaceRacer = 5;

    /// <summary>
    /// The state of the racer that picks the track, which every try of a race goes through.
    /// </summary>
    private const string RaceSetTrackState = "Set Track";

    /// <summary>
    /// The state that puts the hero on the start line in the dark, and finishes into the countdown.
    /// </summary>
    private const string RaceStartLineState = "Start Line";

    /// <summary>
    /// The state of a race that runs, before the racer or the hero finished.
    /// </summary>
    private const string RaceRunningState = "Go!";

    /// <summary>
    /// The state after the racer finished first, which waits for the hero to finish too.
    /// </summary>
    private const string RaceRunnerEndState = "Runner End";

    /// <summary>
    /// The state that starts everything a won race gives.
    /// </summary>
    private const string RaceHeroWinState = "Hero Win";

    /// <summary>
    /// The state that every race goes to once the game told how it went, before the racer talks about it.
    /// </summary>
    private const string RaceOverState = "Fade Down 2";

    /// <summary>
    /// The state that the racer takes when the player gives a race up.
    /// </summary>
    private const string RaceResetState = "Reset";

    /// <summary>
    /// The state in which the racer waits to be talked to, after the last try.
    /// </summary>
    private const string RaceIdleState = "Idle";

    private const string RaceFinishedEvent = "FINISHED";

    /// <summary>
    /// The event the racer is sent when the hero finished their laps.
    /// </summary>
    private const string RaceHeroEndEvent = "HERO END";

    /// <summary>
    /// The event the racer is sent when the hero crossed a line in the wrong order.
    /// </summary>
    private const string RaceDisqualifiedEvent = "DISQUALIFIED";

    /// <summary>
    /// The FSM of the racer that the local player races, from the first try until it waits to be talked to again, or
    /// null.
    /// </summary>
    private Fsm? _raceFsm;

    /// <summary>
    /// The wishes of that racer. Their changes don't go to the members until it waits to be talked to again, because
    /// the game of a member decides what a win gives by whether the wish is complete, and a completion of this game
    /// that arrived before that would take the rewards of the last track away from them.
    /// </summary>
    private readonly HashSet<string> _raceWishes = new(StringComparer.Ordinal);

    /// <summary>
    /// The try of a race that the local player is in, from the pick of the track until the game told them how it went,
    /// or null. What the talk of the racer after it says is no part of it: a member who was at the start line of the
    /// next try by then was told that this game runs already, and started 1.1 s ahead of it (the user's log of 12-31,
    /// 22:31:11.696).
    /// </summary>
    private RaceTry? _race;

    /// <summary>
    /// Whether an event that waited is being sent on, which is let through.
    /// </summary>
    private bool _releasingRaceEvent;

    /// <summary>
    /// When each member got to the start line, in unscaled seconds of this game, and of which track, kept from before
    /// the local player got there. It counts for as long as they wait there.
    /// </summary>
    private readonly Dictionary<ushort, (float At, string Track)> _atRaceStart = new();

    /// <summary>
    /// Has the racer of a race that the members run together go alike in every game.
    /// </summary>
    private void RegisterRaceHooks() {
        _hooks.Add(
            typeof(SplineRunner).GetMethod("UpdateRunner", InstanceFlags),
            new Action<Action<SplineRunner>, SplineRunner>(OnRacerGoes)
        );
        _hooks.Add(
            typeof(SplineRunner).GetMethod("DashForward", InstanceFlags),
            new Action<Action<SplineRunner>, SplineRunner>((orig, self) => {
                if (_race is { } race && race.Racer == self) {
                    race.Dashes++;
                }

                orig(self);
            })
        );
        _hooks.Add(
            typeof(SprintRaceLapMarker).GetMethod("OnTriggerEntered", InstanceFlags),
            new Action<Action<SprintRaceLapMarker, Collider2D, GameObject>, SprintRaceLapMarker, Collider2D,
                GameObject>((orig, self, body, sender) => {
                // For a player who is out the lines are there for the racer alone (see HoldRaceLoss)
                if (_race?.Hold is not { IsStart: false } || body.GetComponent<HeroController>() == null) {
                    orig(self, body, sender);
                }
            })
        );
    }

    /// <summary>
    /// Whether a prompt is a racer asking whether to start a race, and the box on screen is the one it opens.
    /// </summary>
    private static bool IsRacePrompt(YesNoAction action, YesNoBox box) {
        var isBoxOfPrompt = action is QuestYesNo or QuestYesNoV2 ? box is QuestYesNoBox : box is DialogueYesNoBox;
        return isBoxOfPrompt && action.Fsm is { } fsm && IsRacerFsm(fsm);
    }

    /// <summary>
    /// Whether an FSM is the one of a racer: one of its states picks a track.
    /// </summary>
    private static bool IsRacerFsm(Fsm fsm) {
        foreach (var state in fsm.States ?? []) {
            if (state != null && IsRaceStart(state)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state picks the track of a race.
    /// </summary>
    private static bool IsRaceStart(FsmState state) {
        foreach (var action in state.Actions ?? []) {
            if (action is HutongGames.PlayMaker.Actions.SetCurrentRaceTrack) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What to ask the members about starting a race. It names the racer rather than the prompt, because the first
    /// race asks in the box that accepts the wish and every later one in a plain box, and the players need not be at
    /// the same one.
    /// </summary>
    private static CoopSaveUpdate? CreateRaceConfirm(YesNoAction action, ref string what) {
        var racer = action.Fsm?.GameObject;
        if (racer == null) {
            return null;
        }

        what = "starting a race";
        var update = CreateConfirm(WishConfirmRace);
        update.WishNames.Add(racer.scene.name + "/" + ScenePath.Get(racer.transform));
        return update;
    }

    /// <summary>
    /// Whether a wish of the local wish log belongs to the racer that the local player races, and waits for it to be
    /// done with them before it goes to the members.
    /// </summary>
    private bool IsHeldByRace(string name) {
        return _raceWishes.Contains(name);
    }

    /// <summary>
    /// Follows the racer of the local player through a race: the try that starts, the win, giving up and the end.
    /// Called before the FSM switches.
    /// </summary>
    private void OnRaceSwitch(Fsm fsm, FsmState toState) {
        // Also for another try of the same racer, after a race that was lost
        if (toState.Name == RaceSetTrackState && IsRaceStart(toState)) {
            StartRaceTry(fsm);
            return;
        }

        if (fsm != _raceFsm) {
            return;
        }

        if (_race is { } race) {
            switch (toState.Name) {
                case RaceRunnerEndState:
                    // The racer is through, and who still runs runs on. One who is out goes on waiting
                    if (race.Hold is { } waits) {
                        waits.State = toState.Name;
                    }

                    if (GetMembersOfRace(race).Count > 0) {
                        Chat(Lang.Pick("The racer got there first.", "对手先到终点了。"));
                    }

                    break;
                case RaceHeroWinState:
                    OnLocalRaceWon(race);
                    break;
                case RaceResetState:
                    // The player gave the race up, which the game treats like losing it
                    SendRaceResult(race, RaceOut);
                    _race = null;
                    break;
                case RaceOverState:
                    race.WriteDown();
                    _race = null;
                    break;
            }
        }

        if (toState.Name == RaceIdleState) {
            LeaveRacer();
        }
    }

    /// <summary>
    /// Starts following a try of a race, before the FSM of the racer picks its track.
    /// </summary>
    private void StartRaceTry(Fsm fsm) {
        _raceFsm = fsm;
        _race = new RaceTry(fsm, fsm.GameObject.GetComponent<SplineRunner>());
        _raceWishes.Clear();
        foreach (var action in GetWishActions(fsm)) {
            if (action.Quest.Value is FullQuestBase quest && quest != null) {
                _raceWishes.Add(quest.name);
            }
        }

        Logger.Info($"[Race] A race against '{fsm.GameObjectName}' starts");
    }

    /// <summary>
    /// Stops following the racer of the local player, which is back to waiting to be talked to, or gone.
    /// </summary>
    private void LeaveRacer() {
        _raceFsm = null;
        _race = null;
        _raceWishes.Clear();
        Logger.Info("[Race] The local player is done with the racer");
    }

    /// <summary>
    /// Forgets the race, for a new scene or session.
    /// </summary>
    private void ResetRaces() {
        _raceFsm = null;
        _race = null;
        _raceWishes.Clear();
        _atRaceStart.Clear();
    }

    /// <summary>
    /// Whether an event of the racer waits for the members rather than going on: leaving the start line, and hearing
    /// that the race was lost.
    /// </summary>
    private bool HoldsRaceEvent(Fsm fsm, FsmEvent fsmEvent) {
        if (_releasingRaceEvent || _race is not { } race || fsm != race.Fsm) {
            return false;
        }

        var state = fsm.ActiveStateName;
        var name = fsmEvent.Name;
        if (race.Hold is { } held && held.State == state) {
            // The wait at the start line sends its event and then finishes, which sends it again. In a lost race the
            // racer alone sends any more, as it gets to the end.
            return held.IsStart && name == RaceFinishedEvent;
        }

        if (state == RaceStartLineState && name == RaceFinishedEvent && !race.Started) {
            return HoldRaceStart(race);
        }

        if ((state == RaceRunnerEndState && name == RaceHeroEndEvent) ||
            (name == RaceDisqualifiedEvent && state is RaceRunningState or RaceRunnerEndState)) {
            return HoldRaceLoss(race, state!, name);
        }

        return false;
    }

    /// <summary>
    /// Keeps the local player at the start line until every member in the room is there too, or runs already.
    /// </summary>
    /// <returns>Whether the start waits.</returns>
    private bool HoldRaceStart(RaceTry race) {
        var members = GetCheckedMembers();
        if (!members.Exists(member => member.IsInLocalScene)) {
            race.Started = true;
            if (members.Count > 0) {
                var away = JoinNames(members.Select(member => member.Username));
                Chat(Lang.Pick($"You race without {away}.", $"{away} 不在，你自己跑。"));
            }

            return false;
        }

        race.Hold = new RaceHold(RaceStartLineState, RaceFinishedEvent, true);
        SendRace(null, RaceReady, race);
        return true;
    }

    /// <summary>
    /// Whether a member said that they are at the start line, and still waits there.
    /// </summary>
    private bool IsAtRaceStart(ClientPlayerData member) {
        return _atRaceStart.TryGetValue(member.Id, out var there) &&
               Time.unscaledTime - there.At <= RaceStartTimeout + RaceStartLead;
    }

    /// <summary>
    /// The members who started this race with the local player and are in the room, out or not.
    /// </summary>
    private List<ClientPlayerData> GetMembersOfRace(RaceTry race) {
        return GetCheckedMembers().FindAll(member => race.Together.ContainsKey(member.Id) && member.IsInLocalScene);
    }

    /// <summary>
    /// Those of them who still run.
    /// </summary>
    private List<ClientPlayerData> GetMembersStillRacing(RaceTry race) {
        return GetMembersOfRace(race).FindAll(member => !race.Out.Contains(member.Id));
    }

    /// <summary>
    /// Keeps the racer from telling the local player that they lost while another member still runs. The track goes on
    /// counting the laps of the racer meanwhile: the game has it count none from a line crossed in the wrong order on,
    /// as the race is over for it, and the racer then stopped at the start as it ended the lap that it was in, while it
    /// ran on for the one who was still racing (the log of a member of 01-01, 23:23:50).
    /// </summary>
    /// <returns>Whether the loss waits.</returns>
    private bool HoldRaceLoss(RaceTry race, string state, string eventName) {
        if (race.WonBy.Count == 0) {
            SendRaceResult(race, RaceOut);
            if (GetMembersStillRacing(race).Count == 0) {
                return false;
            }
        }

        race.Hold = new RaceHold(state, eventName, false);
        race.Track.IsTracking = true;
        return true;
    }

    /// <summary>
    /// Lets a race go on once the members decided it: at the start line, when they got there or stopped coming, and
    /// after a loss, when one of them won for everyone or none of them runs any more. Tells the members how it goes
    /// here.
    /// </summary>
    private void UpdateRaces() {
        if (_raceFsm is not { } fsm) {
            return;
        }

        try {
            if (fsm.GameObject == null) {
                LeaveRacer();
                return;
            }

            if (_race is not { } race) {
                return;
            }

            var state = fsm.ActiveStateName;
            if (race.Hold is { } held) {
                if (held.State != state) {
                    // Something else moved the racer on, which leaves nothing waiting
                    race.Hold = null;
                } else if (held.IsStart) {
                    LeaveRaceStart(race, held);
                } else {
                    LeaveRaceLoss(race, held);
                }

                return;
            }

            if (race.WonBy.Count > 0 && !race.Won && state is RaceRunningState or RaceRunnerEndState) {
                WinRaceWithPartner(race);
                return;
            }

            TellRace(race);
        } catch (Exception e) {
            LogRaceError(e);
        }
    }

    /// <summary>
    /// Has the local player leave the start line with every member who is there at the same moment as they do: a moment
    /// after the last of them got there, or, without those who never came, once the first of them has waited for long
    /// enough. Every game works both out from the same times. Those who run already are not waited for.
    /// </summary>
    private void LeaveRaceStart(RaceTry race, RaceHold held) {
        var members = GetCheckedMembers();
        var room = members.FindAll(member => member.IsInLocalScene && !race.RunAlready.Contains(member.Id));
        var there = room.FindAll(IsAtRaceStart);
        var missing = room.Except(there).ToList();
        var since = there.Select(member => _atRaceStart[member.Id].At).Append(held.Since).ToList();
        if (Time.unscaledTime < (missing.Count == 0 ? since.Max() + RaceStartLead : since.Min() + RaceStartTimeout)) {
            if (missing.Count > 0 && held.IsToSayWhy()) {
                var awaited = JoinNames(missing.Select(member => member.Username));
                Chat(Lang.Pick($"Waiting for {awaited} at the start line...", $"等 {awaited} 也到起跑线……"));
            }

            return;
        }

        race.Started = true;
        race.OwnOrder = OrderOf(HeroController.instance.gameObject);
        foreach (var member in there) {
            var sameTrack = _atRaceStart[member.Id].Track == race.TrackName;
            race.Together[member.Id] = (OrderOf(member.PlayerObject!), sameTrack);
            _atRaceStart.Remove(member.Id);
        }

        var with = there.Count == 0 ? "alone" : $"with {JoinNames(there.Select(member => member.Username))}";
        var waited = Time.unscaledTime - held.Since;
        Logger.Info($"[Race] The local player leaves the start line {with}, {waited:F2}s after they got there");
        var without = there.Count == 0 ? members : missing;
        var names = JoinNames(without.Select(member => member.Username));
        ReleaseRaceHold(race, without.Count == 0 ? null : RacesAloneNote(names));
    }

    /// <summary>
    /// What the local player is told of members who don't run with them.
    /// </summary>
    private static string RacesAloneNote(string names) =>
        Lang.Pick($"You race without {names}.", $"{names} 没和你一起跑，各跑各的。");

    /// <summary>
    /// Has the game tell the local player that they lost once no member who started with them runs any more, or gives
    /// them the win of one who won.
    /// </summary>
    private void LeaveRaceLoss(RaceTry race, RaceHold held) {
        if (race.WonBy.Count > 0) {
            WinRaceWithPartner(race);
            return;
        }

        var racing = GetMembersStillRacing(race);
        if (racing.Count == 0) {
            ReleaseRaceHold(race, held.WhyTold ? Lang.Pick("This race is lost.", "这一轮输了。") : null);
        } else if (held.IsToSayWhy()) {
            var names = JoinNames(racing.Select(member => member.Username));
            Chat(held.State == RaceRunnerEndState
                ? Lang.Pick($"Waiting for {names} to finish.", $"等 {names} 跑完。")
                : Lang.Pick($"You are out. It's up to {names} now!", $"你出局了，就看 {names} 的了！"));
        }
    }

    /// <summary>
    /// Sends on the event that waited.
    /// </summary>
    /// <param name="race">The race.</param>
    /// <param name="message">What to tell the local player, or null to tell them nothing.</param>
    private void ReleaseRaceHold(RaceTry race, string? message) {
        if (race.Hold is not { } held) {
            return;
        }

        race.Hold = null;
        if (message != null) {
            Chat(message);
        }

        _releasingRaceEvent = true;
        try {
            race.Fsm.Event(held.EventName);
        } finally {
            _releasingRaceEvent = false;
        }
    }

    /// <summary>
    /// Makes the race of the local player won, because a member beat the racer.
    /// </summary>
    private void WinRaceWithPartner(RaceTry race) {
        race.Won = true;
        var held = race.Hold;
        race.Hold = null;

        // In the middle of a race the game is told that the hero finished their laps, which is exactly what it hears
        // when the local player wins, so everything that listens for the end of a race hears it as well
        if (held == null && race.Fsm.ActiveStateName == RaceRunningState) {
            Logger.Info("[Race] A member won, so the laps of the local player are finished for them");
            race.Track.heroLapsCompleted = race.Track.lapCount;
            race.Track.CheckCompletion(true);
            return;
        }

        // After the racer finished, finishing the laps would tell the racer that the hero came second. So the win is
        // started directly, and it sets for itself everything a lost race had set on the way.
        Logger.Info($"[Race] A member won, so it is won here too from '{race.Fsm.ActiveStateName}'");
        race.Fsm.SetStateAsItRuns(RaceHeroWinState);
    }

    /// <summary>
    /// The local player beat the racer, which wins the race for the members who run it with them too.
    /// </summary>
    private void OnLocalRaceWon(RaceTry race) {
        // Won with a member, who knows
        if (race.Won) {
            return;
        }

        race.Won = true;
        SendRaceResult(race, RaceWon);
        var with = GetMembersOfRace(race);
        if (with.Count > 0) {
            var names = JoinNames(with.Select(member => member.Username));
            Chat(Lang.Pick($"You won, and so did {names}!", $"你赢了，{names} 也算赢！"));
        }
    }

    /// <summary>
    /// Has the racer go as fast as the player in front makes it in the game that runs it, and in the others as it goes
    /// there: at the speed that it has there, faster or slower by what it is behind or ahead, and dashing forward as it
    /// does there. How it runs the track, its jumps, turns and dashes down, comes from the track, alike in each game.
    /// One that no other player races along goes as the game has it.
    /// </summary>
    private void OnRacerGoes(Action<SplineRunner> orig, SplineRunner self) {
        if (_race is not { } race || race.Racer != self || GetMembersOnTrack(race) is not { Count: > 0 } others) {
            orig(self);
            return;
        }

        var hero = self.hero;
        var laps = race.Track.heroLapsCompleted;
        if (RunsRacer(race, others)) {
            foreach (var other in others) {
                var body = other.PlayerObject!.transform;
                var lapsOfOther = race.Laps.GetValueOrDefault(other.Id);
                if (AlongTrack(race, lapsOfOther, body) > AlongTrack(race, race.Track.heroLapsCompleted, self.hero)) {
                    self.hero = body;
                    race.Track.heroLapsCompleted = lapsOfOther;
                }
            }
        } else {
            // Nobody is ahead of it, and its next pick of a speed never comes: the game that runs it has both
            race.Track.heroLapsCompleted = -1;
            self.speedChangeDelayLeft = 1f;
            if (race.There is { } there) {
                if (there.Dashes > race.Dashes) {
                    self.nextDashTime = 0;
                    if (self.CanDashForward()) {
                        self.DashForward();
                    }

                    race.Dashes = there.Dashes;
                }

                var since = there.Stands ? 0f : there.Speed * (Time.unscaledTime - there.At);
                var behind = there.Along + since - race.RacerAlong;
                race.NoteApart(behind);
                var most = RacerMakesUpAtMost * there.Speed;
                self.currentTargetSpeed = there.Speed + Mathf.Clamp(behind * RacerMakesUp, -most, most);
                self.currentSpeed = self.currentTargetSpeed;
            }
        }

        // One that has just started to dash is moved by that from the next frame on
        if (self.dashTimeLeft <= 0f) {
            orig(self);
        }

        self.hero = hero;
        race.Track.heroLapsCompleted = laps;
    }

    /// <summary>
    /// The members who may still beat the racer of the local player, on the same track: in the room, not out, and with
    /// a body here.
    /// </summary>
    private List<ClientPlayerData> GetMembersOnTrack(RaceTry race) {
        return GetMembersStillRacing(race).FindAll(
            member => race.Together[member.Id].SameTrack && member.PlayerObject != null
        );
    }

    /// <summary>
    /// Whether this game runs the racer: that of the first of those who may still beat it, in the order of their save
    /// keys.
    /// </summary>
    private static bool RunsRacer(RaceTry race, List<ClientPlayerData> others) {
        return race.Hold == null && others.TrueForAll(other => race.Together[other.Id].Order > race.OwnOrder);
    }

    /// <summary>
    /// How far along the race a player is.
    /// </summary>
    private static float AlongTrack(RaceTry race, int laps, Transform body) {
        return laps * race.Track.TotalPathDistance + race.Track.GetDistanceAlongSpline(body.position);
    }

    /// <summary>
    /// Tells the members of the race how many laps the local player has as they finish one, and, in the game that runs
    /// the racer, how it goes, a few times a second and as it dashes forward, stops or goes on: also those who are out,
    /// who see it run on.
    /// </summary>
    private void TellRace(RaceTry race) {
        if (!race.Started || GetMembersOfRace(race).Count == 0) {
            return;
        }

        if (race.Track.heroLapsCompleted != race.LapsTold) {
            race.LapsTold = race.Track.heroLapsCompleted;
            SendRace(null, RaceLap, race);
        }

        var stands = race.Racer.isInCustomAnim;
        if (!race.Racer.isFollowingPath || !RunsRacer(race, GetMembersOnTrack(race)) ||
            Time.unscaledTime < race.TellRacerAt && stands == race.StandsTold && race.Dashes == race.DashesTold) {
            return;
        }

        race.TellRacerAt = Time.unscaledTime + RacerTellInterval;
        race.StandsTold = stands;
        race.DashesTold = race.Dashes;
        SendRace(null, RaceRacer, race);
    }

    /// <summary>
    /// A word of a member about the race.
    /// </summary>
    private void OnRace(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || update.Scene != SceneUtil.GetCurrentSceneName()) {
            return;
        }

        try {
            var at = Time.unscaledTime - WordAge(update.Values[0]);
            if (update.PartCount == RaceReady) {
                Logger.Info($"[Race] {player.Username} is at the start line of '{update.ObjectPath}'");
                if (_race is { Started: true } running) {
                    // They leave the line by themselves as they hear it
                    SendRace(player.Id, RaceRunsAlready, running);
                } else {
                    _atRaceStart[player.Id] = (at, update.ObjectPath);
                }

                return;
            }

            if (_race is not { } race) {
                return;
            }

            if (update.PartCount == RaceRunsAlready) {
                race.RunAlready.Add(player.Id);
                // An answer that comes once the local player has left the line with them parts the two all the same
                if (race.Together.Remove(player.Id)) {
                    Chat(RacesAloneNote(player.Username));
                }

                return;
            }

            // Nothing is taken of one who runs by themselves (the user, 12-31)
            if (!race.Together.ContainsKey(player.Id)) {
                return;
            }

            switch (update.PartCount) {
                case RaceWon when !race.Won:
                    if (race.WonBy.Count == 0) {
                        Chat(Lang.Pick(
                            $"{player.Username} won, and so did you!", $"{player.Username} 赢了，你也算赢！"
                        ));
                    }

                    race.WonBy.Add(player.Id);
                    Logger.Info($"[Race] {player.Username} won");
                    break;
                case RaceOut:
                    race.Out.Add(player.Id);
                    Logger.Info($"[Race] {player.Username} is done without a win");
                    break;
                case RaceLap:
                    race.Laps[player.Id] = update.Part;
                    break;
                case RaceRacer when race.Together[player.Id].SameTrack:
                    race.There = (update.Values[1], update.Values[2], update.Values[3] > 0f, update.Part, at);
                    break;
            }
        } catch (Exception e) {
            LogRaceError(e);
        }
    }

    /// <summary>
    /// Tells the members how the race ended for the local player, once.
    /// </summary>
    private void SendRaceResult(RaceTry race, ushort result) {
        if (race.ResultSent) {
            return;
        }

        race.ResultSent = true;
        SendRace(null, result, race);
    }

    /// <summary>
    /// Sends a word about the race to one member, or to every member when no member is given; a game takes it only in
    /// the room of the race.
    /// </summary>
    private void SendRace(ushort? targetId, ushort what, RaceTry race) {
        var update = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.Race,
            PartCount = what,
            Scene = SceneUtil.GetCurrentSceneName(),
            Values = [_netClient.UpdateManager.AverageRtt]
        };
        switch (what) {
            case RaceReady:
                update.ObjectPath = race.TrackName;
                break;
            case RaceLap:
                update.Part = (ushort) race.LapsTold;
                break;
            case RaceRacer:
                update.Part = (ushort) race.Dashes;
                update.Values.AddRange([race.RacerAlong, race.Racer.currentSpeed, race.StandsTold ? 1f : 0f]);
                break;
        }

        if (targetId is { } id) {
            update.TargetId = id;
            Send(update);
        } else {
            SendToMembers(update);
        }
    }

    private void LogRaceError(Exception e) {
        PartSteps.Tell("sync a race of the co-op save", e);
    }

    /// <summary>
    /// A try of a race of the local player.
    /// </summary>
    private sealed class RaceTry(Fsm fsm, SplineRunner racer) {
        /// <summary>
        /// The FSM of the racer.
        /// </summary>
        public Fsm Fsm { get; } = fsm;

        /// <summary>
        /// What moves the racer along the track.
        /// </summary>
        public SplineRunner Racer { get; } = racer;

        /// <summary>
        /// The track, which the racer has once the FSM has picked it.
        /// </summary>
        public SprintRaceController Track => Racer.raceController;

        /// <summary>
        /// The name of the track, which differs between two saves that have not won the same ones.
        /// </summary>
        public string TrackName => Track.name;

        /// <summary>
        /// How far along the race the racer is.
        /// </summary>
        public float RacerAlong => Track.runnerLapsCompleted * Track.TotalPathDistance + Racer.splineDistance;

        /// <summary>
        /// Whether the local player left the start line.
        /// </summary>
        public bool Started { get; set; }

        /// <summary>
        /// The event of the racer that waits for the members, or null.
        /// </summary>
        public RaceHold? Hold { get; set; }

        /// <summary>
        /// Whether the local player won, by beating the racer or with a member.
        /// </summary>
        public bool Won { get; set; }

        /// <summary>
        /// Whether the members were told how the race ended for the local player.
        /// </summary>
        public bool ResultSent { get; set; }

        /// <summary>
        /// The members who said that they run already, as the local player got to the start line.
        /// </summary>
        public HashSet<ushort> RunAlready { get; } = [];

        /// <summary>
        /// The members who left the start line with the local player, each with their place in the order of the save
        /// keys (see <see cref="OrderOf(GameObject)"/>) and whether they run the same track.
        /// </summary>
        public Dictionary<ushort, (int Order, bool SameTrack)> Together { get; } = new();

        /// <summary>
        /// The place of the local player in the order of the save keys.
        /// </summary>
        public int OwnOrder { get; set; }

        /// <summary>
        /// Those of them who beat the racer, any one of whom wins the race for everyone.
        /// </summary>
        public HashSet<ushort> WonBy { get; } = [];

        /// <summary>
        /// Those of them who are done without a win.
        /// </summary>
        public HashSet<ushort> Out { get; } = [];

        /// <summary>
        /// How many laps each of them has.
        /// </summary>
        public Dictionary<ushort, int> Laps { get; } = new();

        /// <summary>
        /// How many laps of the local player, and what of the racer, the members were told last, and when they are told
        /// of the racer next, in unscaled seconds.
        /// </summary>
        public int LapsTold { get; set; }

        public int DashesTold { get; set; }

        public bool StandsTold { get; set; }

        public float TellRacerAt { get; set; }

        /// <summary>
        /// How often the racer dashed forward here.
        /// </summary>
        public int Dashes { get; set; }

        /// <summary>
        /// How the racer went in the game that runs it as it last told: how far along the race it was, how fast it
        /// went, whether it stood, as for a jump, how often it had dashed forward, and when that was, in unscaled
        /// seconds of this game.
        /// </summary>
        public (float Along, float Speed, bool Stands, int Dashes, float At)? There { get; set; }

        /// <summary>
        /// How far the racer was from where it is in the game that runs it: last, at most, and in how many looks.
        /// </summary>
        private (float Last, float Most, int Looks) _apart;

        /// <summary>
        /// Notes how far the racer is from where it is in the game that runs it.
        /// </summary>
        public void NoteApart(float apart) {
            _apart = (apart, Mathf.Max(_apart.Most, Mathf.Abs(apart)), _apart.Looks + 1);
        }

        /// <summary>
        /// Writes down how the race went.
        /// </summary>
        public void WriteDown() {
            var apart = _apart.Looks == 0
                ? ""
                : $", which was {_apart.Last:F1} behind where the game that runs it had it at last, and " +
                  $"{_apart.Most:F1} off at most";
            Logger.Info(
                $"[Race] Over: {(Won ? "won" : "lost")}, {Track.heroLapsCompleted} lap(s) of the player and " +
                $"{Track.runnerLapsCompleted} of the racer{apart}"
            );
        }
    }

    /// <summary>
    /// An event of the racer that waits for the members.
    /// </summary>
    /// <param name="state">The state the racer waits in. Leaving it ends the wait, except as the racer gets to the end
    /// while a player who is out waits.</param>
    /// <param name="eventName">The event that is sent on once the wait is over.</param>
    /// <param name="isStart">Whether it is the start line rather than a lost race.</param>
    private sealed class RaceHold(string state, string eventName, bool isStart) {
        public string State { get; set; } = state;

        public string EventName { get; } = eventName;

        public bool IsStart { get; } = isStart;

        /// <summary>
        /// When the wait started, in unscaled seconds.
        /// </summary>
        public float Since { get; } = Time.unscaledTime;

        /// <summary>
        /// Whether the local player was told why they wait.
        /// </summary>
        public bool WhyTold { get; private set; }

        /// <summary>
        /// Whether the local player is to be told why they wait now, which is once, after a while.
        /// </summary>
        public bool IsToSayWhy() {
            if (WhyTold || Time.unscaledTime - Since < RaceWaitToldAfter) {
                return false;
            }

            return WhyTold = true;
        }
    }
}
