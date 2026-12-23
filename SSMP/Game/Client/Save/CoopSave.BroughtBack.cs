using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the game brings back in the room that its player is in, without the room loading anew:
/// - Creatures of the wide rooms with a bench in them, which come back alive as the player rests, where they started,
///   unless their corpse is on the screen (RespawnEnemyInScene).
/// - The flying ships that the players cross a room by, with the creatures on them, and the pods to bounce off above
///   rising water. As the game puts the player back after a fall, those beyond that place come back as they were, the
///   ships only once something was done to them: one that was shot down, or one whose creatures were struck or woke
///   (HazardRespawnRestore). The game destroys what was there and makes it anew.
///
/// The game does so for its own player alone, so a creature that came back as one player rested was dead for the
/// others, and a ship that came back as one player fell was gone for the others, who could not go on. The game of the
/// player who rested or fell does it now for every game, and tells the others what came back: each brings the same
/// back itself. A corpse on the screen of any player in the room keeps its creature from coming back, and a ship that
/// another player is on stays as it is, unless it is on its way down. The ships that were shot down come back the same
/// way as a player is pulled back up (see <see cref="BringSunkShipsBack"/>).
///
/// Every game counts how often each came back, so that a word that comes as this game has brought it back by itself
/// already does nothing, as for two players who rest or fall at once. A ship that came back is named by that number,
/// and so is all that is on it: what is told of a creature of the one before finds nothing here, and its creatures
/// roll their dice anew. A player who comes in later hears of every count before they hear of the creatures here.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What a member who comes in is told of a ship besides how often it came back: that something was done to it, so
    /// that it comes back at the next fall, or that it was shot down.
    /// </summary>
    private const int ShipIsTouched = 1, ShipIsDown = 2;

    /// <summary>
    /// How often each came back here (RespawnEnemyInScene, HazardRespawnRestore).
    /// </summary>
    private readonly Dictionary<Component, int> _broughtBack = new();

    /// <summary>
    /// The ships that were shot down here since they last came back.
    /// </summary>
    private readonly HashSet<HazardRespawnRestore> _shipsDown = [];

    /// <summary>
    /// What was told of ships that the room has not made here yet (see <see cref="ShipIsTouched"/>).
    /// </summary>
    private readonly Dictionary<HazardRespawnRestore, int> _shipsAsTold = new();

    /// <summary>
    /// What came back as the local player rested, fell or was pulled up in this frame, with how often it did, for the
    /// others to hear in one word.
    /// </summary>
    private readonly List<(string Name, int Times)> _backsToTell = [];

    /// <summary>
    /// The creature that comes back at the word of another game now, with how often it did there.
    /// </summary>
    private (RespawnEnemyInScene Creature, int Times)? _backAsTold;

    /// <summary>
    /// Registers the hooks on what the game brings back.
    /// </summary>
    private void RegisterBroughtBackHooks() {
        GamePatcher.TellsGoneOffScreen = TellGoneOffScreen;
        _hooks.Add(
            typeof(RespawnEnemyInScene).GetMethod("Respawn", HealthFlags),
            new Action<Action<RespawnEnemyInScene>, RespawnEnemyInScene>(OnRespawnInScene)
        );
        _hooks.Add(
            typeof(HazardRespawnRestore).GetMethod(nameof(HazardRespawnRestore.OnPrePosition)),
            new Action<Action<Vector2>, Vector2>(OnRestoreAfterFall)
        );
        _hooks.Add(
            typeof(HazardRespawnRestore).GetMethod("CloneActive", HealthFlags),
            new Action<Action<HazardRespawnRestore>, HazardRespawnRestore>(OnMadeAnew)
        );
        _hooks.Add(
            typeof(AirshipControl).GetMethod(nameof(AirshipControl.DoCrashOut)),
            new Action<Action<AirshipControl>, AirshipControl>(OnShipGoesDown)
        );
    }

    /// <summary>
    /// How often something came back here.
    /// </summary>
    private int TimesBack(Component thing) => _broughtBack.TryGetValue(thing, out var times) ? times : 0;

    /// <summary>
    /// Hook for a creature that comes back as the local player rests: one that every game runs by itself comes back in
    /// every game, unless its corpse is on the screen of another player in the room.
    /// </summary>
    private void OnRespawnInScene(Action<RespawnEnemyInScene> orig, RespawnEnemyInScene self) {
        var creature = self.gameObject;
        if (_backAsTold is { } told && told.Creature == self) {
            BringBack(orig, self, told.Times);
            return;
        }

        if (creature.activeInHierarchy || !OwnCreatures.Has(creature)) {
            orig(self);
            return;
        }

        if (self.corpseVisibility != null && self.corpseVisibility.IsVisible || self.emittedCorpse != null &&
            GamePatcher.IsOnAPartnersScreen(self.emittedCorpse.transform.position)) {
            return;
        }

        BringBack(orig, self, TimesBack(self) + 1);
        _backsToTell.Add((OwnCreatures.PlaceOf(creature), TimesBack(self)));
    }

    /// <summary>
    /// Brings a creature back to life where it started, and lets go of what is kept of its death. Its health given anew
    /// goes by the same name in every game, as of one that a put-back leaves where it is (see <see cref="HealHeld"/>).
    /// </summary>
    private void BringBack(Action<RespawnEnemyInScene> bringBack, RespawnEnemyInScene back, int times) {
        var creature = back.gameObject;
        _broughtBack[back] = times;
        _gone.Remove(creature);
        _deathsOwed.Remove(creature);
        ForgetWordsForComingOut(creature);
        ForgetAwaitedBlows(creature);
        OwnCreatures.MarkAlive(creature);

        // The game's own look at whether this player sees the corpse, which the game that it came back in first made
        back.corpseVisibility = null;
        _healsLeftAlone++;
        bringBack(back);
        _healsLeftAlone--;
        GivenHealthAnew(back.healthManager, null, nameof(HealthManager.HealToMax));
        Logger.Info($"[Brought back] '{OwnCreatures.PlaceOf(creature)}' came back for the {times}. time here");
    }

    /// <summary>
    /// Hook for what comes back as the game puts the local player back after a fall.
    /// </summary>
    private void OnRestoreAfterFall(Action<Vector2> orig, Vector2 respawnPos) {
        MonoBehaviourUtil.Instance.StartCoroutine(RestoreAfterFall(respawnPos));
    }

    /// <summary>
    /// Brings back what comes back as the local player is put back at a place: the same in every game, but for a ship
    /// that another player is on.
    ///
    /// It comes back at once, but a frame later where the player is put back right at a touch, as the game does at a
    /// second hurt within half a second of the last fall (HeroController.TakeDamage). Nothing can be taken off an object
    /// there: the copy that the game makes of a ship or a pod keeps the part that makes the copies, which makes one of
    /// its own, and so on until the game goes down (both of two test games, twice, 12-23).
    /// </summary>
    private IEnumerator RestoreAfterFall(Vector2 respawnPos) {
        if (Time.inFixedTimeStep) {
            yield return null;
        }

        foreach (var group in GroupsToRestore()) {
            if (!group.WillRestore(respawnPos)) {
                continue;
            }

            if (group.waitForCall && !_shipsDown.Contains(group) && FindMemberOn(group.activeObj) is { } on) {
                Logger.Info(
                    $"[Brought back] '{ScenePath.Get(group.transform)}' stays as it is: {on.Username} is on it"
                );
                continue;
            }

            MakeAnewForAll(group);
        }
    }

    /// <summary>
    /// Brings back the ships that were shot down, in every game, as the local player stands up after a rescue: those
    /// beyond where they stand, as if they had fallen and been put back there. A player who went down in the sea with a
    /// ship stood before open water until somebody fell once more (USER 12-14 "如果被救起来船也会回来就好了"). A ship that
    /// still flies stays as it is, and so do its creatures.
    /// </summary>
    /// <param name="place">Where the player stood up.</param>
    private void BringSunkShipsBack(Vector2 place) {
        foreach (var group in GroupsToRestore()) {
            if (_shipsDown.Contains(group) && group.WillRestore(place)) {
                MakeAnewForAll(group);
            }
        }
    }

    /// <summary>
    /// Makes a ship or a pod anew here, which the other games are to do as well (see <see cref="TellBroughtBack"/>).
    /// </summary>
    private void MakeAnewForAll(HazardRespawnRestore group) {
        MakeAnew(group, TimesBack(group) + 1);
        _backsToTell.Add((ScenePath.Get(group.transform), TimesBack(group)));
    }

    /// <summary>
    /// What comes back here as a player falls, as far as the room has made it.
    /// </summary>
    private static List<HazardRespawnRestore> GroupsToRestore() {
        return HazardRespawnRestore._restoreGroups is { } groups ? [..groups] : [];
    }

    /// <summary>
    /// The member who is on a ship or right above or below it, if any.
    /// </summary>
    private ClientPlayerData? FindMemberOn(GameObject ship) {
        var solid = ship.GetComponentsInChildren<Collider2D>().Where(part => !part.isTrigger).ToList();
        if (solid.Count == 0) {
            return null;
        }

        var (left, right) = (solid.Min(part => part.bounds.min.x), solid.Max(part => part.bounds.max.x));
        return GetRoomMemberBodies().Find(
            member => PlayerTargetRegistry.GetPlayerPlace(member.PlayerObject!).x is var x && x >= left && x <= right
        );
    }

    /// <summary>
    /// Makes a ship or a pod anew, as the game does.
    ///
    /// The game does so only once its player is off the ship. One who stands on a deck is held to the ship as a part of
    /// it (HeroPlatformStick), and would be destroyed with the one that is taken away, so its decks let go of them
    /// first, as the game has them do before a ship goes down (AirshipControl.CrashOutRoutine).
    /// </summary>
    private void MakeAnew(HazardRespawnRestore group, int times) {
        _broughtBack[group] = times;
        _shipsDown.Remove(group);

        var hero = HeroController.instance.transform;
        var heldTo = hero.parent;
        foreach (var deck in group.activeObj.GetComponentsInChildren<HeroPlatformStick>()) {
            deck.IsActive = false;
        }

        group.OnPrePositionInstance();
        Logger.Info(
            $"[Brought back] '{ScenePath.Get(group.transform)}' came back for the {times}. time here" +
            (hero.parent != heldTo ? ", with the local player on the deck of the one before" : "")
        );
    }

    /// <summary>
    /// Hook for a ship or a pod being made, as the part of the room that it is in comes out, or anew: what is on it is
    /// named after how often it came back, and its creatures are taken as ones that every game runs by itself, which
    /// those of a room that is still loading are as the room takes over (see EntityManager).
    /// </summary>
    private void OnMadeAnew(Action<HazardRespawnRestore> orig, HazardRespawnRestore self) {
        orig(self);
        var made = self.activeObj;
        if (TimesBack(self) is > 0 and var times) {
            made.name += $" ~{times}";
        }

        if (self.gameObject.scene == SceneManager.GetActiveScene()) {
            EntityManager.FindCreaturesUnder(made);
        }

        if (_shipsAsTold.Remove(self, out var state)) {
            PutShipAsTold(self, state);
        }
    }

    /// <summary>
    /// Hook for a ship going down, shot down by a player, whose blow every game plays. With another player here, the
    /// place that it keeps for a cocoon is none any more: the cocoon of a player who waits there to be pulled up stays
    /// where it hangs until the ship is back (see <see cref="HangAt"/>), where a member can still get to it, rather
    /// than go into the sea with the ship.
    /// </summary>
    private void OnShipGoesDown(Action<AirshipControl> orig, AirshipControl self) {
        orig(self);
        if (self.respawnRestore != null) {
            _shipsDown.Add(self.respawnRestore);
        }

        if (PlayerTargetRegistry.IsAnyoneElseHere) {
            foreach (var place in self.GetComponentsInChildren<HeroCorpseMarker>()) {
                place.enabled = false;
            }
        }
    }

    /// <summary>
    /// Tells the members in the room what came back here in this frame as the local player rested, fell or was pulled
    /// up.
    /// </summary>
    private void TellBroughtBack() {
        if (_backsToTell.Count == 0) {
            return;
        }

        var word = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.BroughtBack,
            Scene = SceneUtil.GetCurrentSceneName()
        };
        foreach (var (name, times) in _backsToTell) {
            word.Names.Add(name);
            word.Amounts.AddRange([times, 0]);
        }

        _backsToTell.Clear();
        SendToRoomMembers(word);
    }

    /// <summary>
    /// Tells a member who came into the room how often each creature, ship and pod here came back, and which ships
    /// something was done to or were shot down, in the scene host's game, before they hear of the creatures
    /// here (see <see cref="SendOwnCreaturesTo"/>).
    /// </summary>
    private void SendBroughtBackTo(ClientPlayerData player) {
        var word = new CoopSaveUpdate {
            TargetId = player.Id,
            Kind = CoopSaveUpdateKind.BroughtBack,
            Scene = SceneUtil.GetCurrentSceneName()
        };
        foreach (var group in GroupsToRestore()) {
            var state = _shipsDown.Contains(group) ? ShipIsDown :
                group.waitForCall && !group.isWaitingForCall ? ShipIsTouched : 0;
            if (TimesBack(group) > 0 || state > 0) {
                word.Names.Add(ScenePath.Get(group.transform));
                word.Amounts.AddRange([TimesBack(group), state]);
            }
        }

        foreach (var (thing, times) in _broughtBack) {
            if (thing is RespawnEnemyInScene && thing != null) {
                word.Names.Add(OwnCreatures.PlaceOf(thing.gameObject));
                word.Amounts.AddRange([times, 0]);
            }
        }

        if (word.Names.Count > 0) {
            Send(word);
        }
    }

    /// <summary>
    /// Brings back here what came back in the game of another player who rested, fell or was pulled up, or before the
    /// local player came in, unless this game has brought it back as often already.
    /// </summary>
    private void OnBroughtBack(ClientPlayerData player, CoopSaveUpdate update) {
        // Also from a member who is in the save while this game still finishes the round (see CoopSave.Newcomers)
        if (!IsFromMemberInSave(player) || update.Scene != SceneUtil.GetCurrentSceneName()) {
            return;
        }

        Logger.Info($"[Brought back] {update.Names.Count} thing(s) came back in {player.Username}'s game");
        for (var i = 0; i < update.Names.Count; i++) {
            var (times, state) = (update.Amounts[2 * i], update.Amounts[2 * i + 1]);
            if (OwnCreatures.Find(update.Scene, update.Names[i]) is { } creature &&
                creature.TryGetComponent<RespawnEnemyInScene>(out var back)) {
                if (TimesBack(back) >= times) {
                    continue;
                }

                if (creature.activeInHierarchy) {
                    _broughtBack[back] = times;
                    continue;
                }

                _backAsTold = (back, times);
                back.Respawn();
                _backAsTold = null;
            } else if (ScenePath.Find(update.Names[i], update.Scene) is { } thing &&
                       thing.TryGetComponent<HazardRespawnRestore>(out var group)) {
                TakeGroupAsTold(group, times, state);
            }
        }
    }

    /// <summary>
    /// Has a ship or a pod here come back as often as it did in another game, and be as it is there. One that the room
    /// has not made here yet, as the part of the room that it is in is not out, is made so as it is.
    /// </summary>
    private void TakeGroupAsTold(HazardRespawnRestore group, int times, int state) {
        var isMade = group.activeObj != null;
        if (TimesBack(group) < times) {
            if (isMade) {
                MakeAnew(group, times);
            } else {
                _broughtBack[group] = times;
            }
        }

        if (state > 0 && isMade) {
            PutShipAsTold(group, state);
        } else if (state > 0) {
            _shipsAsTold[group] = state;
        }
    }

    /// <summary>
    /// Has a ship here come back at the next fall, as one that something was done to in another game, and go down if it
    /// was shot down there.
    /// </summary>
    private void PutShipAsTold(HazardRespawnRestore group, int state) {
        group.EnableRestore();
        if (state == ShipIsDown && !_shipsDown.Contains(group) &&
            group.activeObj.TryGetComponent<AirshipControl>(out var ship)) {
            ship.DoCrashOut();
        }
    }

    /// <summary>
    /// Tells the members in the room that a creature here that every game runs by itself is gone, as it was far off
    /// every player's screen (see GamePatcher.FarOffScreen), at which their games take it away.
    /// </summary>
    private void TellGoneOffScreen(GameObject creature) {
        _gone.Add(creature);
        Logger.Info($"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' is far off every player's screen and is gone");
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(creature),
            PartCount = 1
        });
    }
}
