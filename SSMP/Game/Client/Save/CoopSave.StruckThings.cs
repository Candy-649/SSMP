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
/// whatever it gives (USER 12-23 "会掉东西的为啥是完好的，会掉丝的丝轴？其实我们是同步的，所以规则应该是同步的东西都要看到的就是那个样子"), and one who was there sees
/// what the one who comes in has struck further, in a visit of their own. Before, they stood whole for whoever had been
/// away: a lantern that summons fireballs, which the partner had broken, took three more hits in the game of one who
/// had rested elsewhere (the friend's game on 11-13 at 21:24:39; USER 11-14 "火灯就按照小怪来"), and 13 barrels and lamps of
/// the bay's basement were whole again for one who went out and came back (both logs of 12-22, 21:53:26).
///
/// What comes back at the next rest is so in the saves of all members once the room was left (see CoopSave.UntilRest),
/// and a wall or a window that breaks for good at once (see CoopSave.WorldChanges). What stays as it is for good and
/// gives each player their own, like a string of rosaries, is only shown here as it stands: the save of the player
/// keeps it as they left it themselves, and it stands so again once they come back to it alone (see
/// <see cref="KeepOwnShare"/>).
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
            TakeOffBreakable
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
            }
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
            }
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
            }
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
        )
    ];

    /// <summary>
    /// How many blows a rock with money in it takes, all 33 of the game alike.
    /// </summary>
    private const int RockHits = 3;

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
        } else {
            breakable.hitsLeft = breakable.hitsToBreak - taken[1];
        }
    }

    /// <summary>
    /// Whether something was struck off an object, one of <see cref="StruckKinds"/>.
    /// </summary>
    internal static bool IsStruck(GameObject target) {
        return Array.Exists(
            StruckKinds,
            kind => target.TryGetComponent(kind.Type, out var thing) && kind.Taken(thing).Any(number => number > 0)
        );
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
    /// is told that of it.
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

        if (taken[0] != 0) {
            KeepOwnShare(thing);
        }

        kind.Take(thing, taken);
        Logger.Info($"{stands}: so here too");
    }

    /// <summary>
    /// Has the save of the local player keep a thing of which nothing is left to strike as it stood here, if it stays
    /// as it is for good and is no part of the world that the saves share: what it gives is each player's own.
    /// </summary>
    private void KeepOwnShare(Component thing) {
        foreach (var item in thing.GetComponents<PersistentBoolItem>()) {
            if (!item.GetIsSemiPersistent() && !IsSharedWorldItem(item, out _, out _)) {
                item.SetValueOverride(item.GetCurrentValue());
            }
        }

        foreach (var item in thing.GetComponents<PersistentIntItem>()) {
            if (!item.GetIsSemiPersistent()) {
                item.SetValueOverride(item.GetCurrentValue());
            }
        }

        // A rock writes how it stands into the save by itself
        if (thing is GeoRock rock) {
            global::GameManager.instance.SavePersistentObjects -= rock.SaveState;
        }
    }

    /// <summary>
    /// What was taken off a thing, for the log.
    /// </summary>
    private static string DescribeTaken(IList<int> taken) {
        return taken[0] != 0 ? "nothing left to strike" : $"{string.Join(" and ", taken.Skip(1))} struck off";
    }

    /// <summary>
    /// A kind of thing that takes blows and stays as they left it.
    /// </summary>
    /// <param name="Type">Its component.</param>
    /// <param name="Taken">What was taken off one, in numbers that only go up and are nothing as its room loads it
    /// whole: whether nothing is left of it to strike, then how far it is.</param>
    /// <param name="Take">Has one stand with so much taken off it, the way its room loads it so.</param>
    private sealed record StruckKind(Type Type, Func<Component, int[]> Taken, Action<Component, int[]> Take) {
        /// <summary>
        /// Makes the kind of a component.
        /// </summary>
        public static StruckKind Of<T>(Func<T, int[]> taken, Action<T, int[]> take) where T : MonoBehaviour {
            return new StruckKind(typeof(T), thing => taken((T) thing), (thing, to) => take((T) thing, to));
        }
    }
}
