using System;
using System.Collections;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the games of the members send about the lifts of a room that they are in (see CoopSave.Lifts): rides that they
/// started, calls for the game that decides, and the state of the lifts for a player who entered the room. Also finds
/// the lift that a player rides, which their character goes along with in the other games.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long after a lift arrived a player on it is still told by where they are on it, in seconds. The lifts of two
    /// games arrive a little apart, by as much as the time that the word of the ride took was misjudged: told by where
    /// in the room they are before the lift of another game is there too, their character would leave it for the rest
    /// of its way.
    /// </summary>
    private const float LiftSettleTime = 0.3f;

    /// <summary>
    /// Plays a ride that the game of a member started on the same lift.
    /// </summary>
    private void OnLiftMove(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !IsLiftRoom(update.Scene)) {
            return;
        }

        try {
            // Each game counts its own rides, so the newest is told apart for each member on their own
            if (FindLift(update) is not { } lift ||
                lift.MemberRides.TryGetValue(player.Id, out var newest) && update.Key <= newest) {
                return;
            }

            lift.MemberRides[player.Id] = update.Key;
            int stop = update.Part;
            if (!lift.HasStop(stop)) {
                return;
            }

            lift.Calls.RemoveAll(call => call.Stop == stop);

            // One that has not set itself up yet goes where the ride ends once it has, as for the state of the room
            if (lift is FsmLift { IsSetUp: false } waiting) {
                Logger.Info(
                    $"The lift '{lift.Path}' has not set itself up yet, and goes where the ride of " +
                    $"{player.Username} ends once it has"
                );
                waiting.PlaceWhenSetUp = stop;
                return;
            }

            if (lift.Stop == stop) {
                return;
            }

            var hero = HeroController.instance;
            var inside = hero != null && lift.ContainsHero(hero);
            bool moved;
            _liftReplaying = true;
            try {
                lift.Unlock();
                if (!lift.IsMoving && !inside) {
                    lift.SetHeight(update.Values[0]);
                }

                // The ride of the member started a moment ago, as long as the word took, which the wait before the
                // lift moves makes up for
                moved = lift.Move(stop, inside, WordAge(update.Values[1]));
                lift.WasMoving = lift.IsMoving;
                if (moved) {
                    // Their ride, which their game sent to every member in the room, so nobody is told about it
                    // again. Only once it was really taken: a ride that was refused would otherwise silence a later
                    // ride of ours that happens to go the same way.
                    lift.ToldStop = stop;
                }
            } finally {
                _liftReplaying = false;
            }

            // A ride that could not be played is the lifts parting company, and nothing here ever asked again: the
            // member sends a ride once, and from then on their lift is at one end and this one at the other, with no
            // way back but leaving the room. A lift refuses only while it is locked, starting up or already part way
            // through something, so it is worth asking again for a moment.
            if (!moved) {
                Logger.Info($"The lift '{update.ObjectPath}' could not take the ride of {player.Username} yet");
                MonoBehaviourUtil.Instance.StartCoroutine(RetryLiftMove(lift, stop, player.Username));
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Serves a call of a lift that the game of a member sent because the local game decides about the lift.
    /// </summary>
    private void OnLiftCall(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !IsLiftRoom(update.Scene)) {
            return;
        }

        try {
            int stop = update.Part;
            if (FindLift(update) is not { } lift || !lift.HasStop(stop) || !lift.IsUnlocked) {
                return;
            }

            var members = GetLiftMembers();
            var inside = update.PartCount == 1;
            if (!DecidesLifts(members)) {
                // Only the game that decides serves calls and corrects the other games. While the games wait for the
                // state of the room, the call waits for whichever of them decides
                if (IsWaitingForLiftState()) {
                    QueueLiftCall(lift, stop, player.Id, inside);
                }

                return;
            }

            if (lift.Stop == stop) {
                // The lift goes to that stop or stands there already, which the game of the member may not show
                if (!lift.IsMoving) {
                    SendLiftState(lift, player.Id, true);
                }

                return;
            }

            var hero = HeroController.instance;
            if (lift.IsMoving || IsLiftHeldForOther(lift, player.Id, members) ||
                !StartLiftRide(lift, stop, hero != null && lift.ContainsHero(hero), player)) {
                QueueLiftCall(lift, stop, player.Id, inside);
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Unlocks a lift that the game of a member unlocked, mostly with a plate that their player stood on. The plate
    /// here goes down for them as well, but tells the lift nothing (see <see cref="OnLiftPlateActivate"/>).
    /// </summary>
    private void OnLiftUnlock(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !IsLiftRoom(update.Scene)) {
            return;
        }

        try {
            if (FindLift(update) is not { IsUnlocked: false } lift) {
                return;
            }

            _liftReplaying = true;
            try {
                lift.Unlock();
            } finally {
                _liftReplaying = false;
            }

            Logger.Info($"{player.Username} unlocked the lift '{update.ObjectPath}'");
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Asks a lift again to take a ride of a member that it could not take at once, for a moment.
    /// </summary>
    /// <param name="lift">The lift.</param>
    /// <param name="stop">The stop the member rode to.</param>
    /// <param name="username">The name of the member, for the log.</param>
    private IEnumerator RetryLiftMove(SyncedLift lift, int stop, string username) {
        var until = Time.unscaledTime + LiftMoveRetryTime;

        while (Time.unscaledTime < until) {
            yield return null;

            if (lift.Stop == stop) {
                yield break;
            }

            var hero = HeroController.instance;
            var inside = hero != null && lift.ContainsHero(hero);
            bool moved;
            _liftReplaying = true;
            try {
                lift.Unlock();
                moved = lift.Move(stop, inside, 0f);
                lift.WasMoving = lift.IsMoving;
                if (moved) {
                    lift.ToldStop = stop;
                }
            } catch (Exception e) {
                LogLiftError(e);

                yield break;
            } finally {
                _liftReplaying = false;
            }

            if (moved) {
                Logger.Info($"The lift took the ride of {username} after all");

                yield break;
            }
        }

        Logger.Warn(
            $"A lift never took the ride of {username}, so the games have it at different stops until the room is left"
        );
    }

    /// <summary>
    /// Sends the state of the lifts of the current room to a member who entered it.
    /// </summary>
    private void OnLiftStateRequest(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || update.Scene != SceneManager.GetActiveScene().name) {
            return;
        }

        try {
            // The member entered the room, maybe after their game started again, so their counts start over
            foreach (var known in _lifts.Values) {
                known.MemberRides.Remove(player.Id);
                if (known is Carriage carriage) {
                    ForgetCarriageDriveOf(carriage, player.Id);
                }
            }

            foreach (var lift in FindRoomLifts()) {
                SendLiftState(lift, player.Id, false);

                // A drive of the local player that goes on, which they hear the next change of otherwise (D49)
                if (lift is Carriage carriage && (carriage.LocalDriving || !carriage.SentStopped)) {
                    SendCarriageDrive(carriage, player.Id);
                }
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Sends where a lift is and whether it moves.
    /// </summary>
    /// <param name="lift">The lift.</param>
    /// <param name="targetId">The ID of the member.</param>
    /// <param name="correction">Whether the state corrects the lift of the member, which they take even when they have
    /// been in the room longer.</param>
    private void SendLiftState(SyncedLift lift, ushort targetId, bool correction) {
        Send(new CoopSaveUpdate {
            TargetId = targetId,
            Kind = CoopSaveUpdateKind.LiftState,
            Scene = lift.Owner.gameObject.scene.name,
            ObjectPath = lift.Path,
            FsmName = lift.FsmName,
            Part = (ushort) Mathf.Max(0, lift.Stop),
            PartCount = (ushort) (lift.IsMoving ? 1 : 0),
            Key = _liftRideCount,
            PlayTime = correction ? float.MaxValue : Time.unscaledTime - _liftRoomStart,
            Values = [lift.StateValue]
        });
    }

    /// <summary>
    /// Takes the state of a lift from a member who has been in the room longer, unless the local hero is on the lift,
    /// in which case the lift of the member comes to the hero instead.
    /// </summary>
    private void OnLiftState(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !IsLiftRoom(update.Scene)) {
            return;
        }

        try {
            _liftStateReceived = true;
            var localTime = Time.unscaledTime - _liftRoomStart;
            if (update.PlayTime < localTime - LiftRoomTimeTie ||
                (update.PlayTime <= localTime + LiftRoomTimeTie && !MemberKeyWins(player))) {
                return;
            }

            int stop = update.Part;
            if (FindLift(update) is not { } lift || !lift.HasStop(stop)) {
                return;
            }

            lift.MemberRides[player.Id] = System.Math.Max(
                lift.MemberRides.TryGetValue(player.Id, out var newest) ? newest : 0, update.Key
            );
            lift.Calls.Clear();
            var moving = update.PartCount == 1;
            var hero = HeroController.instance;
            if (hero != null && lift.ContainsHero(hero)) {
                if (lift.CanCall && (moving || stop != lift.Stop) && !lift.IsMoving) {
                    Send(new CoopSaveUpdate {
                        TargetId = player.Id,
                        Kind = CoopSaveUpdateKind.LiftCall,
                        Scene = update.Scene,
                        ObjectPath = lift.Path,
                        FsmName = lift.FsmName,
                        Part = (ushort) lift.Stop,
                        PartCount = 1
                    });
                }

                return;
            }

            // A platform lift that has not set itself up yet is put where the member's is once it has. It stands only
            // where the room has it until then, and sets itself up at the end where this game's player is, seconds
            // after the state came, and there it stayed (USER 11-15: "还有她那边boss战的时候电梯在下面，我这边在上面，这是
            // 为啥")
            if (lift is FsmLift { IsSetUp: false } waiting) {
                Logger.Info(
                    $"The lift '{lift.Path}' has not set itself up yet, and goes where {player.Username}'s is " +
                    "once it has"
                );
                waiting.PlaceWhenSetUp = stop;
                return;
            }

            _liftReplaying = true;
            try {
                var value = update.Values.Count > 0 ? update.Values[0] : lift.StateValue;
                if (moving) {
                    // A lift that stands where the ride of the member ends already, like at the end of the ride,
                    // doesn't ride there again
                    if (lift.IsMoving
                            ? lift.Stop != stop
                            : lift.Stop != stop || Mathf.Abs(lift.StateValue - value) > lift.StateTolerance) {
                        lift.JoinRide(stop, value);
                    }

                    // Their lift is on its way there, so that much they know
                    lift.ToldStop = stop;
                } else {
                    if (lift.IsMoving || lift.Stop != stop ||
                        Mathf.Abs(lift.StateValue - value) > lift.StateTolerance) {
                        lift.PlaceAt(stop, value);
                    }

                    // Their lift stands still, so they know of no ride at all - and putting this one where theirs
                    // stands can set it off, because that runs the lift's own state machine as far as it will go.
                    // A ride that begins that way is this game's, and they have to be told.
                    lift.ToldStop = -1;
                }

                lift.WasMoving = lift.IsMoving;
            } finally {
                _liftReplaying = false;
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Finds the lift that carries the local player along, for telling the others where on it they are instead of where
    /// in the room: by the time that a place in the room arrives the lift has gone on, and their character trailed it
    /// by that much. This way it goes along with the lift of the game that shows it, and shows every step and jump on
    /// it (USER 11-01 "对方的角色被定在电梯上的某个位置，可实际上人是能跳的").
    ///
    /// Only while the lift is under way: a lift that stands may stand at another stop in another game, where the place
    /// in the room is right. A player rides it from when they are in or on it until it is no longer the ground below
    /// them, as a jump on it takes them higher than it reaches. They are told by their place in the room while anyone
    /// in it has lifts that go by themselves (see <see cref="AreLiftsAlikeHere"/>).
    /// </summary>
    /// <param name="hero">The local hero.</param>
    /// <returns>The number that every game has for the lift, and what moves of it, or null if none carries
    /// them.</returns>
    public (uint CarrierId, Transform Body)? FindLiftUnder(HeroController hero) {
        try {
            var alike = _lifts.Count > 0 && AreLiftsAlikeHere();
            SyncedLift? ridden = null;
            if (alike) {
                foreach (var lift in _lifts.Values) {
                    if (lift.Owner != null && lift.IsUnderWay &&
                        (lift.ContainsHero(hero) ||
                         lift == _riddenLift && TravelBoat.IsBelow(lift.Transform, hero.transform.position))) {
                        ridden = lift;
                        break;
                    }
                }
            }

            if (ridden != _riddenLift) {
                if (_riddenLift is { } left) {
                    var moves = left.Owner != null && left.IsUnderWay;
                    Logger.Info(
                        (!alike ? $"Who else is in the room changed on the ride of the lift '{left.Path}'" :
                            moves ? $"Stepped off the lift '{left.Path}' while it moves" :
                            $"Rode the lift '{left.Path}' to its stop") +
                        ", so the others are told where in the room this player is again"
                    );
                }

                if (ridden != null) {
                    Logger.Info(
                        $"Riding the lift '{ridden.Path}', so the others in the room are told where on it this " +
                        "player is"
                    );
                }

                _riddenLift = ridden;
            }

            return ridden != null ? (ridden.CarrierId, ridden.Transform) : null;
        } catch (Exception e) {
            LogLiftError(e);
            return null;
        }
    }

    /// <summary>
    /// Whether every other player in the room has its lifts where they are here, as the members of the save do, and
    /// anyone else is in it at all. A player outside the save has lifts that only their own player moves, and everyone
    /// in the room is told the same place. With nobody else in it, the server keeps the place for the next who comes
    /// in.
    /// </summary>
    private bool AreLiftsAlikeHere() {
        var someoneIsHere = false;
        foreach (var player in _playerData.Values) {
            if (!player.IsInLocalScene) {
                continue;
            }

            if (!_checkedMembers.Contains(player.Id)) {
                return false;
            }

            someoneIsHere = true;
        }

        return someoneIsHere;
    }

    /// <summary>
    /// Finds what moves of the lift that another player rides, by the number that every game has for it.
    /// </summary>
    /// <param name="carrierId">The number.</param>
    /// <returns>What moves, or null while the lifts of the room are not looked at yet or if it is not here.</returns>
    public Transform? FindLiftBody(uint carrierId) {
        foreach (var lift in _lifts.Values) {
            if (lift.CarrierId == carrierId && lift.Owner != null) {
                return lift.Transform;
            }
        }

        return null;
    }
}
