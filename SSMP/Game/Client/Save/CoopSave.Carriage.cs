using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Carriages (<see cref="ManualLift"/>) in a checked save (see CoopSave.Lifts), which move sideways while a player holds
/// one of their buttons, or come to a call plate. The player who holds a button or steps on a plate first drives the
/// carriage: their game tells the members in the room where it is and how it moves as that changes - a button pressed
/// or let go, the carriage setting off after its wait, stopping at an end or standing still after they let go - and the
/// other games move it from there the way the game moves it, and ignore the buttons of their players until a short time
/// after the driver let go (D49). A driver who holds the carriage too long can be taken over by another player.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The name that updates about carriages carry in place of the name of an FSM.
    /// </summary>
    private const string CarriageKind = "ManualLift";

    /// <summary>
    /// How long the buttons of a carriage stay ignored after the member who drove it let go of it, in seconds.
    /// </summary>
    private const float CarriageReleaseTime = 0.5f;

    /// <summary>
    /// How long a member can drive a carriage, in seconds, before the local player can take it over.
    /// </summary>
    private const float CarriageMaxHold = 10f;

    /// <summary>
    /// The count of the updates of the drives of carriages that the local game sent, which tells newer ones from older
    /// ones in the games of the members, also across rooms.
    /// </summary>
    private ulong _carriageDriveCount;

    private static readonly FieldInfo? CarriageLeftPressedField = typeof(ManualLift).GetField("isLeftPressed", InstanceFlags);
    private static readonly FieldInfo? CarriageRightPressedField = typeof(ManualLift).GetField("isRightPressed", InstanceFlags);
    private static readonly FieldInfo? CarriageCalledField = typeof(ManualLift).GetField("calledDirection", InstanceFlags);
    private static readonly FieldInfo? CarriageDelayField = typeof(ManualLift).GetField("moveDelayLeft", InstanceFlags);
    private static readonly FieldInfo? CarriageVelocityField = typeof(ManualLift).GetField("currentVelocity", InstanceFlags);
    private static readonly FieldInfo? CarriagePosField = typeof(ManualLift).GetField("currentPosT", InstanceFlags);
    private static readonly FieldInfo? CarriageDirectionField = typeof(ManualLift).GetField("targetTDirection", InstanceFlags);
    private static readonly FieldInfo? CarriageSpeedFactorField = typeof(ManualLift).GetField("speedFactor", InstanceFlags);
    private static readonly FieldInfo? CarriageUnlockedField = typeof(ManualLift).GetField("isUnlocked", InstanceFlags);
    private static readonly FieldInfo? CarriageTransformField = typeof(ManualLift).GetField("moveTransform", InstanceFlags);
    private static readonly FieldInfo? CarriageLeftField = typeof(ManualLift).GetField("leftTargetPos", InstanceFlags);
    private static readonly FieldInfo? CarriageRightField = typeof(ManualLift).GetField("rightTargetPos", InstanceFlags);

    private static readonly MethodInfo? CarriageUpdateDirectionMethod =
        typeof(ManualLift).GetMethod("UpdateDirection", InstanceFlags, null, [typeof(bool)], null);

    private static readonly MethodInfo? CarriageUpdatePositionMethod =
        typeof(ManualLift).GetMethod("UpdatePosition", InstanceFlags, null, Type.EmptyTypes, null);

    private static readonly MethodInfo? CarriageUpdatePlatesMethod =
        typeof(ManualLift).GetMethod("UpdatePlates", InstanceFlags, null, Type.EmptyTypes, null);

    /// <summary>
    /// A carriage that moves sideways between its two ends, at stop 0 on the left and stop 1 on the right.
    /// </summary>
    private class Carriage : SyncedLift {
        /// <summary>
        /// The carriage.
        /// </summary>
        public required ManualLift Lift { get; init; }

        /// <summary>
        /// The object that moves.
        /// </summary>
        public required Transform Body { get; init; }

        /// <summary>
        /// The space in and on the carriage, relative to the position of the object that moves.
        /// </summary>
        public required Rect Inside { get; init; }

        /// <summary>
        /// Whether the local player drives the carriage.
        /// </summary>
        public bool LocalDriving { get; set; }

        /// <summary>
        /// The number of the drive of the local player, which is newer than every drive that it saw.
        /// </summary>
        public int LocalClaim { get; set; }

        /// <summary>
        /// The highest number of a drive that the game saw.
        /// </summary>
        public int SeenClaim { get; set; }

        /// <summary>
        /// The member whose drive the carriage follows, while it follows one or did a moment ago, or null.
        /// </summary>
        public ushort? DriverId { get; set; }

        /// <summary>
        /// The number of the drive of that member.
        /// </summary>
        public int DriverClaim { get; set; }

        /// <summary>
        /// Whether that member drives the carriage.
        /// </summary>
        public bool PartnerDriving { get; set; }

        /// <summary>
        /// When that member started to drive the carriage.
        /// </summary>
        public float PartnerDriveStart { get; set; }

        /// <summary>
        /// When that member let go of the carriage.
        /// </summary>
        public float PartnerReleasedAt { get; set; } = float.NegativeInfinity;

        /// <summary>
        /// Whether the buttons of the local player were ignored in the last frame.
        /// </summary>
        public bool WasFollowing { get; set; }

        /// <summary>
        /// The direction of the drive of the member in which the carriage already reached its end in the local game, or
        /// 0. The carriage waits there instead of stopping at the end again every frame.
        /// </summary>
        public float ArrivedDirection { get; set; }

        /// <summary>
        /// The count of the newest update of a drive of each member, by member: each game counts its own.
        /// </summary>
        public Dictionary<ushort, ulong> DriveKeys { get; } = new();

        /// <summary>
        /// Whether the game sent that the carriage stood still after the local player let go of it.
        /// </summary>
        public bool SentStopped { get; set; } = true;

        /// <summary>
        /// Whether the carriage moved since the game last sent the drive of the local player.
        /// </summary>
        public bool MovedSinceSent { get; set; }

        /// <summary>
        /// Whether the drive of the member whose drive the carriage follows is over: they let go of it and it stood
        /// still in their game, or they left.
        /// </summary>
        public bool PartnerSettled { get; set; } = true;

        /// <summary>
        /// The direction that the member who drives the carriage drives it in, as their last word said.
        /// </summary>
        public float PartnerDirection { get; set; }

        /// <summary>
        /// The part of the way from the left end to the right end where the carriage is.
        /// </summary>
        public float Part {
            get => CarriagePosField?.GetValue(Lift) is float value ? value : 0f;
            set => CarriagePosField?.SetValue(Lift, value);
        }

        /// <summary>
        /// The speed of the carriage, negative to the left.
        /// </summary>
        public float Velocity {
            get => CarriageVelocityField?.GetValue(Lift) is float value ? value : 0f;
            set => CarriageVelocityField?.SetValue(Lift, value);
        }

        /// <summary>
        /// The direction that the carriage speeds up to: -1, 0 or 1.
        /// </summary>
        public float Direction {
            get => CarriageDirectionField?.GetValue(Lift) is float value ? value : 0f;
            set => CarriageDirectionField?.SetValue(Lift, value);
        }

        /// <summary>
        /// How much of the way the carriage moves per unit of speed and second.
        /// </summary>
        public float SpeedFactor => CarriageSpeedFactorField?.GetValue(Lift) is float value ? value : 0f;

        /// <summary>
        /// Whether the local player holds a button of the carriage or called it with a plate.
        /// </summary>
        public bool IsPressed => CarriageLeftPressedField?.GetValue(Lift) is true ||
                                 CarriageRightPressedField?.GetValue(Lift) is true ||
                                 CarriageCalledField?.GetValue(Lift) is int and not 0;

        /// <summary>
        /// Whether the buttons of the local player are ignored because a member drives, or let go a moment ago.
        /// </summary>
        public bool IsFollowing => PartnerDriving || Time.unscaledTime - PartnerReleasedAt < CarriageReleaseTime;

        /// <inheritdoc />
        public override MonoBehaviour Owner => Lift;

        /// <inheritdoc />
        public override string FsmName => CarriageKind;

        /// <inheritdoc />
        public override Transform Transform => Body;

        /// <inheritdoc />
        public override bool IsMoving => Mathf.Abs(Velocity) > 0.001f;

        /// <inheritdoc />
        public override bool IsUnlocked => CarriageUnlockedField?.GetValue(Lift) is true;

        /// <inheritdoc />
        public override int Stop => Part >= 0.5f ? 1 : 0;

        /// <inheritdoc />
        public override float StateValue => Part;

        /// <inheritdoc />
        public override float StateTolerance => 0.01f;

        /// <inheritdoc />
        public override bool CanCall => false;

        /// <inheritdoc />
        public override bool MovesSideways => true;

        /// <inheritdoc />
        public override bool HasStop(int stop) => stop is 0 or 1;

        /// <inheritdoc />
        public override bool Contains(Vector3 position) {
            var origin = Body.position;
            return Inside.Contains(new Vector2(position.x - origin.x, position.y - origin.y));
        }

        /// <inheritdoc />
        public override bool IsAtStop(int stop, Vector3 position) => false;

        /// <inheritdoc />
        public override bool Move(int stop, bool camera, float skippedDelay) => false;

        /// <inheritdoc />
        public override void PlaceAt(int stop, float value) {
            Velocity = 0f;
            Direction = 0f;
            Part = Mathf.Clamp01(value);
            UpdatePosition();
            CarriageUpdatePlatesMethod?.Invoke(Lift, null);
        }

        /// <inheritdoc />
        public override void JoinRide(int stop, float value) {
            Part = Mathf.Clamp01(value);
            UpdatePosition();
        }

        /// <inheritdoc />
        public override void Unlock() => Lift.OnUnlockPlateActivated();

        /// <inheritdoc />
        public override bool HasPlate(TempPressurePlate plate) {
            return plate == Lift.callPlateLeft || plate == Lift.callPlateRight;
        }

        /// <summary>
        /// Moves the carriage to its part of the way.
        /// </summary>
        public void UpdatePosition() => CarriageUpdatePositionMethod?.Invoke(Lift, null);
    }

    /// <summary>
    /// Registers the hooks of carriages.
    /// </summary>
    private void RegisterCarriageHooks() {
        AddLiftHook(
            CarriageUpdateDirectionMethod,
            new Action<Action<ManualLift, bool>, ManualLift, bool>(OnCarriageUpdateDirection)
        );
        AddLiftHook(
            typeof(ManualLift).GetMethod("Update", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ManualLift>, ManualLift>(OnCarriageUpdate)
        );

        // The plate at the end that it is locked from unlocks it
        AddLiftHook(
            typeof(ManualLift).GetMethod("OnUnlockPlateActivated", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ManualLift>, ManualLift>((orig, self) => UnlockLift(GetCarriage(self), () => orig(self)))
        );
    }

    /// <summary>
    /// Hook for the method of <see cref="ManualLift"/> that the buttons and call plates of a carriage call, which ignores
    /// them while a member drives, and otherwise makes the local player the driver.
    /// </summary>
    private void OnCarriageUpdateDirection(Action<ManualLift, bool> orig, ManualLift self, bool overrideCall) {
        if (_liftReplaying || GetLiftMembers().Count == 0) {
            orig(self, overrideCall);
            return;
        }

        Carriage carriage;
        try {
            carriage = GetCarriage(self);
            if (carriage.IsFollowing) {
                return;
            }
        } catch (Exception e) {
            LogLiftError(e);
            orig(self, overrideCall);
            return;
        }

        orig(self, overrideCall);
        try {
            var wasDriving = carriage.LocalDriving;
            var pressed = carriage.IsPressed;
            if (pressed && !carriage.LocalDriving) {
                carriage.LocalDriving = true;
                carriage.LocalClaim = ++carriage.SeenClaim;
            } else if (!pressed) {
                carriage.LocalDriving = false;
            }

            // Only a drive of the local player's is told: the buttons counted again after another's drive, with none
            // held, change nothing, and a word of that had the other games follow this one (review of 3e1a5ef)
            if (wasDriving || carriage.LocalDriving) {
                SendCarriageDrive(carriage);
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Hook for the update of <see cref="ManualLift"/>, which plays the drive of a member, lets the local player take
    /// over a carriage that a member held too long, and sends the drive of the local player.
    /// </summary>
    private void OnCarriageUpdate(Action<ManualLift> orig, ManualLift self) {
        if (!_lifts.TryGetValue(self, out var found) || found is not Carriage carriage) {
            orig(self);
            return;
        }

        // A member who left in the middle of a drive doesn't drive the carriage on to its end
        var members = GetLiftMembers();
        if (carriage.DriverId is { } driver && !members.Exists(member => member.Id == driver) ||
            members.Count == 0) {
            // Their drive is held for nobody who could let go of it any more
            carriage.DriverId = null;
            carriage.PartnerDriving = false;
            if (!carriage.PartnerSettled) {
                carriage.PartnerSettled = true;
                if (!carriage.IsPressed) {
                    carriage.Direction = 0f;
                }
            }
        }

        if (members.Count == 0) {
            orig(self);
            return;
        }

        var follow = false;
        try {
            var following = carriage.IsFollowing;
            if (following && carriage.PartnerDriving && carriage.IsPressed &&
                Time.unscaledTime - carriage.PartnerDriveStart >= CarriageMaxHold) {
                // The member held the carriage too long, so the held button of the local player takes it over, and
                // their drive is over here (review of 3e1a5ef)
                carriage.PartnerDriving = false;
                carriage.PartnerReleasedAt = float.NegativeInfinity;
                carriage.PartnerSettled = true;
                carriage.ArrivedDirection = 0f;
                following = false;
            }

            if (carriage.WasFollowing && !following) {
                // The buttons that the local player still holds count again
                CarriageUpdateDirectionMethod?.Invoke(self, [true]);
            }

            carriage.WasFollowing = following;
            follow = !carriage.LocalDriving && !carriage.PartnerSettled;
            if (follow) {
                if (carriage.ArrivedDirection != 0f && carriage.PartnerDirection != carriage.ArrivedDirection) {
                    carriage.ArrivedDirection = 0f;
                }

                CarriageCalledField?.SetValue(self, 0);
                if (carriage.ArrivedDirection != 0f || IsAtCarriageEnd(carriage.Part, carriage.PartnerDirection)) {
                    // The carriage reached the end that the member drives to before the member did
                    carriage.ArrivedDirection = carriage.PartnerDirection;
                    carriage.Direction = 0f;
                    carriage.Velocity = 0f;
                } else {
                    // The game moves it the way it moves it for the member's buttons, from where their word put it
                    carriage.Direction = carriage.PartnerDirection;
                }
            }
        } catch (Exception e) {
            LogLiftError(e);
        }

        orig(self);

        try {
            if (follow && carriage.ArrivedDirection == 0f && IsAtCarriageEnd(carriage.Part, carriage.PartnerDirection)) {
                carriage.ArrivedDirection = carriage.PartnerDirection;
            }

            if (!follow) {
                if (carriage.LocalDriving && !carriage.IsPressed) {
                    // A call plate drives the carriage without a button, and its end clears the call without telling
                    carriage.LocalDriving = false;
                    SendCarriageDrive(carriage);
                } else if (carriage.LocalDriving || !carriage.SentStopped) {
                    if (carriage.IsMoving) {
                        carriage.MovedSinceSent = true;
                    } else if (carriage.MovedSinceSent) {
                        // It stopped at an end, or stood still after they let go. Not as it sets off: the word of the
                        // buttons said when it would, and a word then held the other games back (review of 3e1a5ef)
                        SendCarriageDrive(carriage);
                    }
                }
            }
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Sends the drive of the local player as it changes, to the members in the room or to one who walked in while it
    /// goes on: where the carriage is, how fast it moves, the way it is driven, what is left of the wait of the buttons
    /// before the way they press takes, and the time of this game to the server and back, for how long the word took
    /// (D49).
    /// </summary>
    /// <param name="carriage">The carriage.</param>
    /// <param name="to">The member who walked in, or null for the members in the room.</param>
    private void SendCarriageDrive(Carriage carriage, ushort? to = null) {
        carriage.MovedSinceSent = false;
        carriage.SentStopped = !carriage.LocalDriving && !carriage.IsMoving;
        var update = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.LiftDrive,
            Scene = carriage.Lift.gameObject.scene.name,
            ObjectPath = carriage.Path,
            FsmName = CarriageKind,
            PartCount = (ushort) (carriage.LocalDriving ? 1 : 0),
            Key = ++_carriageDriveCount,
            Amounts = [carriage.LocalClaim],
            Values = [
                carriage.Part,
                carriage.Velocity,
                carriage.Direction,
                CarriageDelayField?.GetValue(carriage.Lift) is float delay ? delay : 0f,
                _netClient.UpdateManager.AverageRtt
            ]
        };

        if (to is { } id) {
            update.TargetId = id;
            Send(update);
        } else {
            SendToRoomMembers(update);
        }
    }

    /// <summary>
    /// Puts a carriage where the word of the member who drives it has it by now, and sets it going the way they drive
    /// it, from where the game moves it by itself until their next word: as far on at its speed, and as far along the
    /// wait of the buttons before the way they press takes, as the word took to arrive - it slides on during the wait
    /// too. A word that it stands still after they let go puts it where it stands and ends their drive here; one that it
    /// stopped at the end they drive to leaves it to get there by itself, as the game stops it there with its own
    /// sounds and plates (review of 3e1a5ef).
    /// </summary>
    private void TakeCarriageDrive(Carriage carriage, CoopSaveUpdate update) {
        var part = update.Values[0];
        var velocity = update.Values[1];
        var direction = update.Values[2];
        var age = WordAge(update.Values[4]);
        carriage.PartnerDirection = direction;
        carriage.PartnerSettled = update.PartCount == 0 && Mathf.Abs(velocity) <= 0.001f;
        carriage.ArrivedDirection = 0f;
        CarriageDelayField?.SetValue(carriage.Lift, Mathf.Max(0f, update.Values[3] - age));
        if (carriage.PartnerSettled) {
            carriage.PlaceAt(part >= 0.5f ? 1 : 0, part);
            return;
        }

        carriage.Direction = direction;
        if (Mathf.Abs(velocity) <= 0.001f && IsAtCarriageEnd(part, direction)) {
            return;
        }

        carriage.Velocity = velocity;
        carriage.Part = Mathf.Clamp01(part + carriage.SpeedFactor * velocity * age);
        carriage.UpdatePosition();
    }

    /// <summary>
    /// Takes a drive of a carriage from a member. A drive with a higher number wins over the drive of the local player
    /// and over the drive of another member, and the save key decides between drives with the same number, which
    /// players started at once.
    /// </summary>
    private void OnLiftDrive(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || !IsLiftRoom(update.Scene) || update.Values.Count < 5) {
            return;
        }

        try {
            if (FindLift(update) is not Carriage carriage ||
                carriage.DriveKeys.TryGetValue(player.Id, out var newest) && update.Key <= newest) {
                return;
            }

            carriage.DriveKeys[player.Id] = update.Key;
            var claim = update.Amounts.Count > 0 ? update.Amounts[0] : 0;
            carriage.SeenClaim = System.Math.Max(carriage.SeenClaim, claim);

            // Another member whose drive the carriage follows
            var other = carriage.DriverId is { } driverId && driverId != player.Id &&
                        _playerData.TryGetValue(driverId, out var driver)
                ? driver
                : null;
            if (update.PartCount == 1) {
                if (carriage.LocalDriving) {
                    if (claim < carriage.LocalClaim || claim == carriage.LocalClaim && !MemberKeyWins(player)) {
                        return;
                    }

                    carriage.LocalDriving = false;
                    carriage.SentStopped = true;
                }

                if (other != null && carriage.PartnerDriving &&
                    (claim < carriage.DriverClaim || claim == carriage.DriverClaim && !MemberKeyWins(player, other))) {
                    return;
                }

                if (!carriage.PartnerDriving || other != null) {
                    carriage.PartnerDriveStart = Time.unscaledTime;
                }

                carriage.PartnerDriving = true;
                carriage.DriverClaim = claim;
            } else {
                if (carriage.LocalDriving) {
                    return;
                }

                // Another member drives it, or their drive goes on, and what this one does after letting go isn't
                // followed
                if (other != null && (carriage.PartnerDriving || !carriage.PartnerSettled)) {
                    return;
                }

                if (carriage.PartnerDriving) {
                    carriage.PartnerDriving = false;
                    carriage.PartnerReleasedAt = Time.unscaledTime;
                }
            }

            carriage.DriverId = player.Id;
            TakeCarriageDrive(carriage, update);
        } catch (Exception e) {
            LogLiftError(e);
        }
    }

    /// <summary>
    /// Forgets the drives of a member who entered the room again, maybe after their game started again, so that their
    /// counts start over. A drive that nobody is known to hold any more goes too.
    /// </summary>
    private static void ForgetCarriageDriveOf(Carriage carriage, ushort playerId) {
        carriage.DriveKeys.Remove(playerId);
        if (carriage.DriverId == playerId || carriage.DriverId == null) {
            carriage.DriverId = null;
            carriage.PartnerDriving = false;
            carriage.PartnerSettled = true;
        }

        carriage.SeenClaim = carriage.LocalDriving ? carriage.LocalClaim :
            carriage.PartnerDriving ? carriage.DriverClaim : 0;
    }

    /// <summary>
    /// Whether a part of the way of a carriage is the end of it in a direction.
    /// </summary>
    private static bool IsAtCarriageEnd(float part, float direction) {
        return direction > 0f ? part >= 1f : direction < 0f && part <= 0f;
    }

    /// <summary>
    /// Gets the sync of a carriage, looking at it the first time.
    /// </summary>
    private Carriage GetCarriage(ManualLift lift) {
        if (_lifts.TryGetValue(lift, out var existing) && existing is Carriage known) {
            return known;
        }

        var body = CarriageTransformField?.GetValue(lift) as Transform;
        if (body == null) {
            body = lift.transform;
        }

        var carriage = new Carriage {
            Path = ScenePath.Get(lift.transform),
            Lift = lift,
            Body = body,
            Inside = GetCarriageSpace(body)
        };

        // The speed factor is only set once a button was used, which the follower never does
        if (carriage.SpeedFactor <= 0f && CarriageLeftField?.GetValue(lift) is Vector2 left &&
            CarriageRightField?.GetValue(lift) is Vector2 right && Vector2.Distance(left, right) > 0f) {
            CarriageSpeedFactorField?.SetValue(lift, 1f / Vector2.Distance(left, right));
        }

        carriage.WasMoving = carriage.IsMoving;
        _lifts[lift] = carriage;
        return carriage;
    }

    /// <summary>
    /// Adds the carriages of the current room.
    /// </summary>
    private void AddRoomCarriages(List<SyncedLift> lifts) {
        foreach (var lift in Object.FindObjectsByType<ManualLift>(FindObjectsInactive.Exclude,
                     FindObjectsSortMode.None)) {
            lifts.Add(GetCarriage(lift));
        }
    }

    /// <summary>
    /// Finds the space in and on a carriage from its colliders, relative to the position of the object that moves.
    /// </summary>
    private static Rect GetCarriageSpace(Transform body) {
        Bounds? bounds = null;
        foreach (var collider in body.GetComponentsInChildren<Collider2D>()) {
            if (!collider.isTrigger) {
                bounds = Encapsulate(bounds, collider.bounds);
            }
        }

        if (bounds is not { } found) {
            return new Rect(-3f, -1f, 6f, 5f);
        }

        var origin = body.position;
        return new Rect(
            found.min.x - origin.x - 0.5f, found.min.y - origin.y - 0.5f, found.size.x + 1f, found.size.y + 3f
        );
    }
}
