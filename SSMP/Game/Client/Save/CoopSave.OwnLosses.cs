using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What the scene host's game tells the others of the health of the creatures that every game runs by itself, beside
/// the blows of its player and those by no player, which go as blows (see CoopHits.TakeByNoPlayer): what hurt one
/// without any player and without a blow (see CoopHits.Losses), that a step of a state machine gave one its health
/// anew (see OwnLosses), and that one healed by itself.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells what it lost
    /// there by no player and with no blow, living on: how much in <see cref="CoopSaveUpdate.Amounts"/>, and how many
    /// times it had been given its health anew in <see cref="CoopSaveUpdate.Key"/>.
    /// </summary>
    private const ushort OwnLossPart = 24;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells that a step of a
    /// state machine gave it its health anew there: how much in <see cref="CoopSaveUpdate.Amounts"/>, for which time in
    /// <see cref="CoopSaveUpdate.Key"/>, and the step in <see cref="CoopSaveUpdate.FsmName"/> and
    /// <see cref="CoopSaveUpdate.StateName"/>, or none, as a member who has come into the room is told of it (see
    /// <see cref="TellHealthTo"/>), with what it is full at behind how much it has.
    /// </summary>
    private const ushort OwnSetPart = 25;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells that it healed
    /// by itself there, as those full of lifeblood do: by how much in <see cref="CoopSaveUpdate.Amounts"/>, which is
    /// less than they heal by as it fills them up, and how many times it had been given its health anew in
    /// <see cref="CoopSaveUpdate.Key"/>.
    /// </summary>
    private const ushort OwnHealPart = 26;

    /// <summary>
    /// Whether what a creature lost in the scene host's game, as that told, comes off it here now.
    /// </summary>
    private bool _takingToldLoss;

    /// <summary>
    /// The binding flags of the methods of the health of a creature that are hooked, some of them its own.
    /// </summary>
    private const System.Reflection.BindingFlags HealthFlags = System.Reflection.BindingFlags.Instance |
                                                               System.Reflection.BindingFlags.Public |
                                                               System.Reflection.BindingFlags.NonPublic;

    /// <summary>
    /// How deep the game is in a heal of a creature to its full health (HealthManager.HealToMax) that the hook on it
    /// leaves alone: as it wakes the health of a creature up (HealthManager.OnAwake), which sets it up in every game
    /// alike, as no step gives it its health anew then, and as it heals a creature that stays as it is as a player is
    /// put back, which tells of that itself, by a name that is the same in every game (see HealHeld).
    /// </summary>
    private static int _healsLeftAlone;

    /// <summary>
    /// Watches the creatures that every game runs by itself be given their health anew, and heal.
    /// </summary>
    private void RegisterOwnLossHooks() {
        CoopHits.TellsLoss = TellOwnLoss;
        CoopHits.KeptAlive = health => AskWhereItIs(OwnCreatures.OwningHealth(health)!);
        CoopHits.LeadsMove = fsm => LeadsMove(fsm) ? true : _ledMoves.ContainsKey(fsm) ? false : null;
        _hooks.Add(
            typeof(SetHP).GetMethod(nameof(SetHP.OnEnter)),
            new Action<Action<SetHP>, SetHP>((orig, self) => {
                orig(self);

                // A companion of the Knight strikes by such a step (see CoopHits.OnSetHealth)
                if (!self.hp.IsNone && !KnightLook.IsOfHim(self.Fsm.GameObject.transform) &&
                    HealthOf(self.target, self) is { } health) {
                    GivenHealthAnew(health, self.Fsm, self.State.Name);
                }
            })
        );
        // The game heals a creature to its full health in one place, for a step that heals it so (AddHP) and for one
        // that sends it the message: a flyer that a boss summons died and was set back to wait in one frame, healed by
        // a message, which no game took as its health given anew, so the game of the partner, which took the blow after
        // the step, held it at -2 for 41 s (both logs of 12-01, 21:19:27). It heals each creature so as it wakes it up
        // as well, which is no step
        _hooks.Add(
            typeof(HealthManager).GetMethod("OnAwake", HealthFlags),
            new Func<Func<HealthManager, bool>, HealthManager, bool>((orig, self) => {
                _healsLeftAlone++;
                try {
                    return orig(self);
                } finally {
                    _healsLeftAlone--;
                }
            })
        );
        _hooks.Add(
            typeof(HealthManager).GetMethod(nameof(HealthManager.HealToMax), HealthFlags),
            new Action<Action<HealthManager>, HealthManager>((orig, self) => {
                orig(self);
                if (_healsLeftAlone == 0) {
                    GivenHealthAnew(self, FsmExecutionStack.ExecutingFsm, nameof(HealthManager.HealToMax));
                }
            })
        );
        _hooks.Add(
            typeof(HealthManager).GetMethod(nameof(HealthManager.RefillHP)),
            new Action<Action<HealthManager>, HealthManager>((orig, self) => {
                orig(self);
                GivenHealthAnew(self, FsmExecutionStack.ExecutingFsm, nameof(HealthManager.RefillHP));
            })
        );
        _hooks.Add(
            typeof(LifebloodState).GetMethod(
                "Update",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic
            ),
            new Action<Action<LifebloodState>, LifebloodState>(OnLifebloodHeals)
        );
    }

    /// <summary>
    /// The health that an action works on, or null for none.
    /// </summary>
    private static HealthManager? HealthOf(FsmOwnerDefault target, FsmStateAction action) {
        var thing = target.GetSafe(action);
        return thing != null ? thing.GetComponent<HealthManager>() : null;
    }

    /// <summary>
    /// Tells the members in the room what a creature that every game runs by itself lost here by no player and with no
    /// blow that goes to them as one (see CoopHits.TakeByNoPlayer), in the scene host's game, or in a move that this
    /// one leads (see CoopHits.TellsLoss).
    /// </summary>
    private void TellOwnLoss(HealthManager health, int amount) {
        TellOfHealth(health, OwnLossPart, OwnLosses.SetsOf(health), amount);
    }

    /// <summary>
    /// Notes that the game gave the health of a creature anew. Of one that every game runs by itself, the scene host's
    /// game tells the others, which have it so too (see OwnLosses), unless the state machine that did it is one that
    /// each game runs by itself for its own player.
    /// </summary>
    /// <param name="health">The health.</param>
    /// <param name="by">The state machine whose step did it, or null for none.</param>
    /// <param name="how">What did it, for none, and for one that is in no step by then, as its object went: one of two
    /// dancers, whose death filled up its health so, told of no step, and the others took the word for one of a member
    /// who comes in, which threw (two test games, 12-23).</param>
    private void GivenHealthAnew(HealthManager health, Fsm? by, string how) {
        if (OwnCreatures.OwningHealth(health) == null ||
            by?.FsmComponent is { } machine && OwnCreatures.RunsInEachGame(machine)) {
            return;
        }

        var (fsmName, stateName) = (by != null ? MachineKeys.Of(by) : "", by?.ActiveState?.Name ?? how);
        var leads = OwnCreatures.OwningHealth(health) is { } led && OwnCreatures.RunsHere(led);
        if (OwnLosses.SetAnew(health, StepName(fsmName, stateName), leads) is { } given) {
            TellOfHealth(health, OwnSetPart, OwnLosses.SetsOf(health), given, fsmName, stateName);
        }
    }

    /// <summary>
    /// Hook for a creature full of lifeblood that heals while no blow reaches it: one that every game runs by itself
    /// heals as it does in the scene host's game, which tells the others (see <see cref="TakeOwnHeal"/>). Each game's
    /// own timer, which every blow that it takes starts anew, let one heal in one game and not in the other where two
    /// players' blows came about that far apart (the user, 12-01).
    /// </summary>
    private void OnLifebloodHeals(Action<LifebloodState> orig, LifebloodState self) {
        var health = self.healthManager;
        if (OwnCreatures.OwningHealth(health) == null) {
            orig(self);
            return;
        }

        var role = OwnCreatures.RoleOf(OwnCreatures.OwningHealth(health)!);
        if (role == false) {
            return;
        }

        var had = health.hp;
        orig(self);
        if (role == true && health.hp > had) {
            TellOfHealth(health, OwnHealPart, OwnLosses.SetsOf(health), health.hp - had);
        }
    }

    /// <summary>
    /// The name of a step of a state machine.
    /// </summary>
    private static string StepName(string fsmName, string stateName) {
        return $"{fsmName}/{stateName}";
    }

    /// <summary>
    /// Tells the members in the room of the health of a creature that every game runs by itself, from the game that
    /// works it out.
    /// </summary>
    /// <param name="health">The health.</param>
    /// <param name="part">What of it is told.</param>
    /// <param name="sets">How many times it was given anew.</param>
    /// <param name="amount">How much of it.</param>
    /// <param name="fsmName">The state machine whose step it is of, if any.</param>
    /// <param name="stateName">The step.</param>
    private void TellOfHealth(
        HealthManager health,
        ushort part,
        ushort sets,
        int amount,
        string fsmName = "",
        string stateName = ""
    ) {
        if (!IsMemberInRoom()) {
            return;
        }

        var word = WordOfHealth(health, part, sets, amount);
        word.FsmName = fsmName;
        word.StateName = stateName;
        Logger.Info(
            $"[Own creatures] '{word.ObjectPath}' " + (part switch {
                OwnLossPart => $"lost {amount} here by no player's blow",
                OwnSetPart => $"was given {amount} health anew in '{StepName(fsmName, stateName)}' here, time {sets}",
                _ => $"healed by {amount} here"
            }) + ", as the members in the room are told"
        );
        SendToRoomMembers(word);
    }

    /// <summary>
    /// Tells a member who has come into the room the health of a creature that every game runs by itself, or of a part
    /// of one with health of its own, like the head of a golem, of which theirs has all, and how many times it was given
    /// anew here, which goes with every loss of it: of one that is not out here, if it was.
    /// </summary>
    private void TellHealthTo(ClientPlayerData player, HealthManager health) {
        var sets = OwnLosses.SetsOf(health);
        if (health.isDead || !health.gameObject.activeInHierarchy && sets == 0) {
            return;
        }

        var word = WordOfHealth(health, OwnSetPart, sets, health.hp);
        Logger.Info(
            $"[Own creatures] {player.Username} is told that '{word.ObjectPath}' has {health.hp} health here, given " +
            $"anew {sets} time(s)"
        );
        word.Amounts.Add(OwnLosses.FullOf(health));
        word.TargetId = player.Id;
        Send(word);
    }

    /// <summary>
    /// The word of the health of a creature that every game runs by itself (see <see cref="TellOfHealth"/>).
    /// </summary>
    private static CoopSaveUpdate WordOfHealth(HealthManager health, ushort part, ushort sets, int amount) {
        var (scene, path) = OwnCreatures.PathOf(health.gameObject)!.Value;
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = scene,
            ObjectPath = path,
            PartCount = part,
            Key = sets,
            Amounts = [amount]
        };
    }

    /// <summary>
    /// Takes the word of another game of the health of a creature that every game runs by itself (see
    /// <see cref="TellOfHealth"/>).
    /// </summary>
    private void TakeWordOfHealth(ClientPlayerData player, CoopSaveUpdate update) {
        var place = update.ObjectPath;
        var found = OwnCreatures.FindPath(update.Scene, place);
        if (found == null || !found.TryGetComponent<HealthManager>(out var health)) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game told of the health of '{place}', which is not here"
            );
            return;
        }

        var sets = (ushort) update.Key;
        var amount = update.Amounts[0];
        switch (update.PartCount) {
            case OwnLossPart:
                TakeOwnLoss(player, health, amount, sets);
                break;
            case OwnSetPart:
                var step = update.StateName.Length > 0 ? StepName(update.FsmName, update.StateName) : null;
                OwnLosses.TakeSet(health, sets, amount, step, step == null ? update.Amounts[1] : null);
                break;
            default:
                TakeOwnHeal(player, health, amount, sets);
                break;
        }
    }

    /// <summary>
    /// Has a creature full of lifeblood heal by as much as it did in the scene host's game, as that told, with the look
    /// of it. What it heals by goes as a loss the other way round: by what fills it up here it would heal by more where
    /// a blow of this game's player is still on its way there, and stay ahead by that (review of 74d457b). One that
    /// died here, as it heals there before it is told, heals no more.
    /// </summary>
    private static void TakeOwnHeal(ClientPlayerData player, HealthManager health, int amount, ushort sets) {
        Logger.Info($"[Own creatures] '{health.name}' healed by {amount} in {player.Username}'s game");
        if (health.isDead) {
            return;
        }

        OwnLosses.TakeOff(health, -amount, sets);
        if (health.TryGetComponent<LifebloodState>(out var lifeblood) && lifeblood.healEffect != null) {
            lifeblood.healEffect.SetActive(true);
            lifeblood.spriteFlash.flashHealBlue();
        }
    }

    /// <summary>
    /// Has a creature lose what it lost in another game by no player, as that told. One that has none left by
    /// it, as the blows of this game's player are still on their way there, dies of it, but for one whose own state
    /// machines play its death (see OnOwnCreatureDie).
    /// </summary>
    private void TakeOwnLoss(ClientPlayerData player, HealthManager health, int amount, ushort sets) {
        var had = health.hp;
        OwnLosses.TakeOff(health, amount, sets);
        Logger.Info(
            $"[Own creatures] '{health.name}' lost {amount} in {player.Username}'s game by no player's blow, and has " +
            $"{health.hp} here rather than {had}"
        );
        if (health.hp > 0 || health.isDead || health.hasSpecialDeath || !health.gameObject.activeInHierarchy) {
            return;
        }

        _takingToldLoss = true;
        try {
            health.Die(null, AttackTypes.Generic, true);
        } finally {
            _takingToldLoss = false;
        }
    }
}
