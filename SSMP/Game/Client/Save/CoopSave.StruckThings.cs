using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things of a room that take the blows of every player in every game and stay as those left them (see CoopHits):
/// barrels, lamps and lanterns, plants, spools of silk, cocoons, rocks, shelves and strings with something on them,
/// drapes, vines and chains, and the grass, which the slash of each player's character cuts in every game. A player who
/// walks into a room that others are in sees each of them as it stands there now, broken or with the blows it took,
/// whatever it gives (the user, 12-23), and one who was there sees what the one who comes in has struck further, in a
/// visit of their own. Before, they stood whole for whoever had been away: a lantern that summons fireballs, which the
/// partner had broken, took three more hits in the game of one who had rested elsewhere (the friend's game on 11-13 at
/// 21:24:39; the user, 11-14), and 13 barrels and lamps of the bay's basement were whole again for one who went out and
/// came back (both logs of 12-22, 21:53:26).
///
/// What comes back at the next rest is so in the saves of all members once the room was left (see CoopSave.UntilRest),
/// and a wall or a window that breaks for good at once (see CoopSave.WorldChanges). What stays as it is for good and
/// gives each player their own, like a string of rosaries, is only shown here as it stands: the save of the player
/// keeps it with none of the blows that others gave it while they were away, and it stands so again once they come back
/// to it alone (see <see cref="TakeButKeepOwnShare"/>).
///
/// The submarines that come up out of the sea as a player gets near them, whose decks are fought on, go the same way:
/// up for one who comes in where they are up here.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The kinds of these things.
    /// </summary>
    private static readonly StruckKind[] StruckKinds = [
        StruckKind.Of<Breakable>(
            thing => [
                thing.isBroken ? 1 : 0, thing.hitsToBreak - thing.hitsLeft, thing.startSilkHits - thing.silkHits
            ],
            TakeOffBreakable,
            // A spool of silk is saved with its silk alone
            thing => thing.persistent != null ? thing.persistent : thing.silkDropsPersistent
        ),
        StruckKind.Of<BreakableHolder>(
            holder => [holder.isBroken ? 1 : 0, holder.totalHits - holder.hitsLeft],
            (holder, taken) => {
                holder.hitsLeft = holder.totalHits - taken[1];
                if (taken[0] != 0) {
                    holder.SetBroken();
                    holder.StartedBroken.Invoke();
                    if (holder.forwardToBreakable != null) {
                        holder.forwardToBreakable.SetAlreadyBroken();
                    }
                }
            },
            holder => holder.persistent
        ),
        StruckKind.Of<RosaryCache>(
            cache => [
                cache.State > cache.startState && cache.IsCompleted ? 1 : 0, cache.State - cache.startState
            ],
            (cache, taken) => {
                cache.State = cache.startState + taken[1];
                cache.IsReactivating = true;
                foreach (var state in cache.hitStates.Take(cache.State + 1)) {
                    state.Activate();
                }

                cache.IsReactivating = false;
                if (taken[0] != 0) {
                    cache.SetCompletedReturning();
                    if (cache.breaker != null) {
                        cache.breaker.SetAlreadyBroken();
                    }
                }
            },
            cache => cache.persistent
        ),
        StruckKind.Of<ThreadSpinner>(
            // The last two blows, which give nothing any more, knock it loose and send it flying
            spinner => [spinner.hits > spinner.hitStageScales.Length + 2 ? 1 : 0, spinner.hits],
            (spinner, taken) => {
                spinner.hits = taken[1];
                if (spinner.threadSpool != null) {
                    var spool = spinner.threadSpool.transform;
                    var hasSilk = spinner.hits <= spinner.hitStageScales.Length;
                    spool.gameObject.SetActive(hasSilk);
                    if (hasSilk) {
                        spool.localScale = new Vector3(
                            spinner.hitStageScales[spinner.hits - 1].Scale, spool.localScale.y, spool.localScale.z
                        );
                    }
                }

                if (taken[0] != 0) {
                    spinner.transform.position = new Vector3(-2000f, -2000f, spinner.transform.position.z);
                }
            },
            spinner => spinner.persistent
        ),
        StruckKind.Of<SilkcatcherPlant>(
            plant => [plant.destroyed ? 1 : 0], (plant, _) => plant.Destroy(giveSilk: false, doEffects: false)
        ),
        StruckKind.Of<HealthCocoon>(
            cocoon => [cocoon.activated ? 1 : 0],
            (cocoon, _) => {
                cocoon.activated = true;
                cocoon.SetBroken();
            }
        ),
        StruckKind.Of<TouchBreak>(
            thing => [thing.isBroken ? 1 : 0],
            (thing, _) => {
                thing.isBroken = true;
                thing.OnBreak?.Invoke();
            }
        ),
        StruckKind.Of<BreakablePoleSimple>(
            pole => [pole.activated ? 1 : 0],
            (pole, _) => {
                pole.activated = true;
                if (pole.TryGetComponent<SpriteRenderer>(out var sprite)) {
                    sprite.enabled = false;
                }

                if (pole.bottom != null) {
                    pole.bottom.SetActive(true);
                }
            }
        ),
        StruckKind.Of<ChainInteraction>(
            // A drape, a vine, a rope or a chain: cut, it makes room for what is left of it, if anything is
            chain => [
                chain.canBreak && !chain.gameObject.activeSelf &&
                (chain.brokenObject == null || chain.brokenObject.activeSelf)
                    ? 1
                    : 0
            ],
            (chain, _) => {
                if (chain.brokenObject != null) {
                    chain.brokenObject.SetActive(true);
                }

                chain.gameObject.SetActive(false);
            }
        ),
        StruckKind.Of<GeoRock>(
            rock => [rock.hitsInt.Value < 1 ? 1 : 0, RockHits - rock.hitsInt.Value],
            (rock, taken) => {
                rock.hitsInt.Value = RockHits - taken[1];
                if (taken[0] != 0) {
                    rock.fsm.SetState("Broken");
                }
            }
        ),
        StruckKind.Of<PirateSubControl>(
            // One that came up and has not left again
            sub => [sub.hasArrived && !sub.animator.GetCurrentAnimatorStateInfo(0).IsName("Leave") ? 1 : 0],
            (sub, _) => {
                sub.hasArrived = true;
                sub.doesEmerge = false;
                sub.Start();

                // As the game leaves it once it came up: it goes down again by this
                sub.animator.enabled = true;
            }
        )
    ];

    /// <summary>
    /// How many blows a rock with money in it takes, all 33 of the game alike.
    /// </summary>
    private const int RockHits = 3;

    /// <summary>
    /// What an update of how a thing stands holds in <see cref="CoopSaveUpdate.Key"/> if it stands so from before the
    /// last rest, which brought it back in the saves.
    /// </summary>
    private const ulong ResetInSavesKey = 1;

    /// <summary>
    /// How much more, or less, the save of the local player keeps of a thing that gives each player their own than it
    /// stands with in the loaded rooms, by what saves it: the blows that it was only shown with here (see
    /// <see cref="TakeButKeepOwnShare"/>).
    /// </summary>
    private readonly Dictionary<Component, int> _shownStruck = [];

    /// <summary>
    /// The pieces of grass that were cut in the loaded rooms, by whichever player.
    /// </summary>
    private readonly HashSet<GameObject> _cutGrass = [];

    /// <summary>
    /// Registers the hook on grass being cut, which leaves nothing on it to tell it by.
    /// </summary>
    private void RegisterGrassHook() {
        _hooks.Add(
            typeof(GrassCut).GetMethod("DoCut", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<GrassCut, Collider2D?>, GrassCut, Collider2D?>((orig, self, collision) => {
                _cutGrass.Add(self.gameObject);
                orig(self, collision);
            })
        );
    }

    /// <summary>
    /// Tells a member which pieces of grass are cut here, as they come into the room.
    /// </summary>
    /// <param name="player">The member.</param>
    private void SendCutGrassTo(ClientPlayerData player) {
        foreach (var room in _cutGrass.Where(grass => grass != null).GroupBy(grass => grass.scene.name)) {
            var paths = room.Select(grass => ScenePath.Get(grass.transform)).ToList();
            Send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.CutGrass,
                Scene = room.Key,
                Names = GamePatcher.SharedPathParts(paths)
            });
            Logger.Info($"[Breaks] {player.Username} is told of {paths.Count} piece(s) of grass cut in '{room.Key}'");
        }
    }

    /// <summary>
    /// Cuts the grass that is cut in the game of another member, as the local player came into their room, with none of
    /// the show of it.
    /// </summary>
    private static void OnCutGrass(ClientPlayerData player, CoopSaveUpdate update) {
        var paths = GamePatcher.PathsFromShared(update.Names);
        var cut = 0;
        foreach (var path in paths) {
            if (ScenePath.Find(path, update.Scene) is { } found && found.TryGetComponent<GrassCut>(out var grass)) {
                grass.cutEffectPrefab = null;
                grass.particles = null;
                grass.DoCut(null);
                cut++;
            }
        }

        Logger.Info(
            $"[Breaks] {paths.Count} piece(s) of grass are cut in '{update.Scene}' in the game of {player.Username}: " +
            $"{cut} stood here, and are cut too"
        );
    }

    /// <summary>
    /// Has a thing that breaks stand with so much taken off it: broken, the way its room loads it when it is
    /// (Breakable.Awake), or with as few hits left. The silk on it goes as the hits of the others took it
    /// (Breakable.Hit).
    /// </summary>
    private static void TakeOffBreakable(Breakable breakable, int[] taken) {
        breakable.silkHits = taken[0] != 0 ? 0 : breakable.startSilkHits - taken[2];
        if (breakable.silkHits < breakable.startSilkHits && breakable.silkDropsCondition != null) {
            breakable.silkDropsCondition.SetActive(false);
        }

        if (breakable.threadThinObject != null) {
            breakable.threadThinObject.SetActive(breakable.silkHits == 1);
        }

        if (taken[0] != 0) {
            breakable.isBroken = true;
            breakable.SetAlreadyBroken();

            // What is left of it that answers blows from then on comes on with the pieces that fly off, as the post of a
            // sign does, whose lamp is what breaks: without it the sign neither rang nor swung at a blow here any more
            foreach (var part in breakable.debrisParts) {
                if (part != null && part.TryGetComponent<IHitResponder>(out _) &&
                    !part.TryGetComponent<Rigidbody2D>(out _)) {
                    part.SetActive(true);
                }
            }
        } else {
            breakable.hitsLeft = breakable.hitsToBreak - taken[1];
        }
    }

    /// <summary>
    /// Whether an item saves how one of <see cref="StruckKinds"/> stands, and something was struck off that: the item
    /// may be on what holds the thing, like that of a spool of silk under a weaver.
    /// </summary>
    internal static bool IsStruck(PersistentIntItem item) {
        return Array.Exists(
            StruckKinds,
            kind => Array.Exists(
                item.GetComponentsInChildren(kind.Type, true),
                thing => kind.Item(thing) == item && kind.Taken(thing).Any(number => number > 0)
            )
        );
    }

    /// <summary>
    /// Whether an item saves nothing any more, as what it saves stands in the room as it was before the last rest (see
    /// BenchCoop).
    /// </summary>
    private static bool IsResetInSave(Component? item) {
        return item switch {
            PersistentBoolItem set => set.dontSave,
            PersistentIntItem number => number.dontSave,
            _ => false
        };
    }

    /// <summary>
    /// Has an item save nothing any more (see <see cref="IsResetInSave"/>).
    /// </summary>
    internal static void LeaveOutOfSave(Component? item) {
        if (item is PersistentBoolItem set) {
            set.dontSave = true;
        } else if (item is PersistentIntItem number) {
            number.dontSave = true;
        }
    }

    /// <summary>
    /// Tells a member how each thing here stands that something was struck off, as they come into the room or the local
    /// player does to them: broken, which switches some of them off, or with the blows and the silk taken.
    /// </summary>
    /// <param name="player">The member.</param>
    private void SendStruckThingsTo(ClientPlayerData player) {
        for (var i = 0; i < StruckKinds.Length; i++) {
            var kind = StruckKinds[i];
            foreach (var found in Object.FindObjectsByType(
                         kind.Type, FindObjectsInactive.Include, FindObjectsSortMode.None
                     )) {
                var thing = (MonoBehaviour) found;
                var taken = kind.Taken(thing);
                if (!thing.didAwake || !taken.Any(number => number > 0) ||
                    taken[0] == 0 && !thing.isActiveAndEnabled || !CoopHits.IsOneForAll(thing)) {
                    continue;
                }

                var path = ScenePath.Get(thing.transform);
                Send(new CoopSaveUpdate {
                    TargetId = player.Id,
                    Kind = CoopSaveUpdateKind.StruckThing,
                    Scene = thing.gameObject.scene.name,
                    ObjectPath = path,
                    Part = (ushort) Array.IndexOf(thing.GetComponents(kind.Type), thing),
                    PartCount = (ushort) i,
                    Key = IsResetInSave(kind.Item(thing)) ? ResetInSavesKey : 0,
                    Amounts = [..taken]
                });
                Logger.Info(
                    $"[Breaks] {player.Username} is told how '{path}' ({kind.Type.Name}) stands here: " +
                    DescribeTaken(taken)
                );
            }
        }
    }

    /// <summary>
    /// Has a thing that takes blows stand as it does in the game of another member, as one of the two came into the
    /// room of the other: with as much taken off it as there. What was struck further here stays so, and the other game
    /// is told that of it. What a rest brought back since, but for the room that it stands in, goes into no save here
    /// either: told of after the rest, it was saved as broken again, for all of them, as the player left the room.
    /// </summary>
    /// <param name="player">The member.</param>
    /// <param name="update">How the thing stands in their game.</param>
    private void OnStruckThing(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player)) {
            return;
        }

        var kind = StruckKinds[update.PartCount];
        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } found ||
            found.GetComponents(kind.Type) is not { } parts || update.Part >= parts.Length) {
            Logger.Info($"[Breaks] '{update.ObjectPath}' of the room of {player.Username} is not here");
            return;
        }

        var thing = parts[update.Part];
        var here = kind.Taken(thing);
        var taken = here.Zip(update.Amounts, Mathf.Max).ToArray();
        var stands = $"[Breaks] '{update.ObjectPath}' ({kind.Type.Name}) stands with " +
                     $"{DescribeTaken(update.Amounts)} in the game of {player.Username}, and here with " +
                     DescribeTaken(here);
        if (here[0] != 0 || taken.SequenceEqual(here)) {
            Logger.Info($"{stands}: kept");
            return;
        }

        TakeButKeepOwnShare(kind, thing, taken);
        var isReset = update.Key == ResetInSavesKey;
        if (isReset) {
            LeaveOutOfSave(kind.Item(thing));
        }

        Logger.Info($"{stands}: so here too" + (isReset ? ", but in no save, as it was so before a rest" : ""));
    }

    /// <summary>
    /// Has a thing stand with so much taken off it, and the save of the local player keep it as it stood, if it stays as
    /// it is for good and is no part of the world that the saves share: what it gives is each player's own. Of one that
    /// counts the blows on it, the save keeps none of those that it is shown with, and all that it takes here from now
    /// on, each of which gives this player its share: a rock that had taken two of its three blows from another player
    /// had two less for this one for good, who had only walked by.
    /// </summary>
    private void TakeButKeepOwnShare(StruckKind kind, Component thing, int[] taken) {
        var item = kind.Item(thing);
        if (taken[0] != 0 && item is PersistentBoolItem set && !set.GetIsSemiPersistent() &&
            !IsSharedWorldItem(set, out _, out _)) {
            set.SetValueOverride(set.GetCurrentValue());
        }

        var before = SavedNumber(thing, item);
        kind.Take(thing, taken);
        var shown = before - SavedNumber(thing, item);
        if (shown != 0) {
            var saves = item != null ? item : thing;
            _shownStruck[saves] = _shownStruck.GetValueOrDefault(saves) + shown;
        }
    }

    /// <summary>
    /// The number that the save keeps for good of how a thing stands here, or 0 for one that it keeps none of.
    /// </summary>
    private static int SavedNumber(Component thing, Component? item) {
        return thing is GeoRock rock ? rock.hitsInt.Value
            : item is PersistentIntItem number && !number.GetIsSemiPersistent() ? number.GetCurrentValue()
            : 0;
    }

    /// <summary>
    /// Registers the hook on a rock with money in it reading how it stands for the save, which it writes by itself.
    /// </summary>
    private void RegisterRockHook() {
        _hooks.Add(
            typeof(GeoRock).GetMethod("UpdateHitsLeftFromFsm", InstanceFlags),
            new Action<Action<GeoRock>, GeoRock>((orig, self) => {
                orig(self);
                self.geoRockData.hitsLeft += _shownStruck.GetValueOrDefault(self);
            })
        );
    }

    /// <summary>
    /// What was taken off a thing, for the log.
    /// </summary>
    private static string DescribeTaken(IList<int> taken) {
        return taken[0] != 0 ? "all of it"
            : taken.Count == 1 ? "none of it" : $"{string.Join(" and ", taken.Skip(1))} struck off";
    }

    /// <summary>
    /// A kind of thing that takes blows, or comes up as a player gets near it, and stays as that left it.
    /// </summary>
    /// <param name="Type">Its component.</param>
    /// <param name="Taken">What was taken off one, in numbers that only go up and are nothing as its room loads it
    /// whole: whether nothing is left of it to strike, or it came up, then how far it is.</param>
    /// <param name="Take">Has one stand with so much taken off it, the way its room loads it so.</param>
    /// <param name="Item">What saves how one stands, or null for one that is whole again as its room loads.</param>
    private sealed record StruckKind(
        Type Type,
        Func<Component, int[]> Taken,
        Action<Component, int[]> Take,
        Func<Component, Component?> Item
    ) {
        /// <summary>
        /// Makes the kind of a component, which something else beside it saves unless the item is given.
        /// </summary>
        public static StruckKind Of<T>(
            Func<T, int[]> taken,
            Action<T, int[]> take,
            Func<T, Component?>? item = null
        ) where T : MonoBehaviour {
            return new StruckKind(
                typeof(T), thing => taken((T) thing), (thing, to) => take((T) thing, to),
                thing => item != null ? item((T) thing) : thing.GetComponent<PersistentBoolItem>()
            );
        }
    }
}
