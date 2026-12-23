using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The path of a creature to and fro, or round a block, that the game's own code walks outside its state machines
/// (Crawler, Climber, Walker, WalkerV2). It turns where its ground ends or a wall stands, at the same places in every
/// game, so each game has it walk by itself, and the game that runs it tells each turn: another finds by it how long it
/// is behind or ahead at the same one, and makes that up as it goes on, as a creature does that a state machine takes
/// round (see CoopSave.OwnRounds). It never jumps. Nothing told of such a path before: after a blow that knocked it
/// back or a frame that took long, a crawler was as far behind for good, 3 apart in the middle of two fights (four of
/// them, two test games of 12-23; USER 12-22 "不看人的步骤不等房主不代表不用房主发来的信息校准啊"). One that rests
/// on its way rests where that one does: from the same turn on, it walks as long until its next rest. As far behind on
/// its way, but resting at the same time, a guard of the docks made up its way, rested that much sooner for it, and was
/// as far ahead after it, up to 3 apart for 18 s (two test games, 12-23).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when the game that runs it tells a turn of its
    /// path: in <see cref="CoopSaveUpdate.Values"/>, where it turned, how it is turned from then on and how long it
    /// walks on until it rests, below 0 if it does not (see <see cref="PathTurn"/>).
    /// </summary>
    private const ushort OwnTurnPart = 31;

    /// <summary>
    /// How far from each other two games have a creature at the same turn at most: the fastest crawlers go 6 a second,
    /// 0.12 in a step of the physics, which is as far as one goes past the end of its ground before it turns, and 0.24
    /// in a frame of a slow game.
    /// </summary>
    private const float SameTurn = 0.5f;

    /// <summary>
    /// The creatures here that walk outside their state machines, each with how its path goes, and the others that were
    /// looked at, with null.
    /// </summary>
    private readonly Dictionary<GameObject, OwnPath?> _ownPaths = new();

    /// <summary>
    /// How the path of a creature goes that walks outside its state machines.
    /// </summary>
    private sealed class OwnPath {
        /// <summary>
        /// What walks it.
        /// </summary>
        public readonly Component Walker;

        /// <summary>
        /// How it was turned at the last look (see <see cref="TurnedOf"/>).
        /// </summary>
        public Vector2 Turned;

        /// <summary>
        /// Its last turn at each place, here and in the game that runs it.
        /// </summary>
        public readonly List<PathTurn> Here = [], There = [];

        /// <summary>
        /// The player whose game told the last of the turns there, by their ID.
        /// </summary>
        public ushort Teller;

        /// <summary>
        /// How long it is behind the one of that game, in seconds, or ahead of it, below 0.
        /// </summary>
        public float Off;

        /// <summary>
        /// Starts to follow the path of a creature.
        /// </summary>
        public OwnPath(Component walker) {
            Walker = walker;
            Turned = TurnedOf(walker.transform);
        }

        /// <summary>
        /// Forgets the turns, which tell nothing any more once it was put elsewhere or another game runs it.
        /// </summary>
        public void Forget() {
            Here.Clear();
            There.Clear();
            Off = 0f;
        }
    }

    /// <summary>
    /// A turn of the path of a creature.
    /// </summary>
    /// <param name="Place">Where it turned.</param>
    /// <param name="Turned">How it is turned from then on (see <see cref="TurnedOf"/>).</param>
    /// <param name="At">When it turned here, or when the word of it came.</param>
    /// <param name="RestsIn">How long it walks on from then until it rests, in seconds, or null if it does not (see
    /// GamePatcher.RestsIn).</param>
    private readonly record struct PathTurn(Vector2 Place, Vector2 Turned, float At, float? RestsIn) {
        /// <summary>
        /// Whether another turn is at the same place, the same way round.
        /// </summary>
        public bool IsAt(PathTurn other) {
            return Turned == other.Turned && Vector2.Distance(Place, other.Place) <= SameTurn;
        }
    }

    /// <summary>
    /// How a thing is turned: which way across, and by how many quarters of a circle.
    /// </summary>
    private static Vector2 TurnedOf(Transform transform) {
        return new Vector2(
            Mathf.Sign(transform.localScale.x), Mathf.RoundToInt(transform.eulerAngles.z / 90f) % 4
        );
    }

    /// <summary>
    /// Follows the paths of the creatures that walk outside their state machines, each frame: a turn of one that this
    /// game runs is told to the members in the room, one of another is compared with the turns of the game that runs
    /// it, and what one is behind or ahead it makes up as it walks.
    /// </summary>
    private void UpdateOwnPaths() {
        foreach (var (creature, _) in OwnCreatures.All) {
            if (creature == null) {
                continue;
            }

            if (!_ownPaths.TryGetValue(creature, out var path)) {
                path = WalkerOf(creature) is { } walker ? new OwnPath(walker) : null;
                _ownPaths[creature] = path;
            }

            if (path == null) {
                continue;
            }

            if (!creature.activeInHierarchy || OwnCreatures.IsMarkedDead(creature)) {
                path.Forget();
                continue;
            }

            var turned = TurnedOf(creature.transform);
            if (turned != path.Turned) {
                path.Turned = turned;
                TakeTurnHere(creature, path);
            }

            if (path.Off != 0f) {
                MakeUpPath(creature, path);
            }
        }
    }

    /// <summary>
    /// What walks a creature outside its state machines, or null.
    /// </summary>
    private static Component? WalkerOf(GameObject creature) {
        return creature.TryGetComponent<Crawler>(out var crawler) ? crawler
            : creature.TryGetComponent<Climber>(out var climber) ? climber
            : creature.TryGetComponent<Walker>(out var walker) ? walker
            : creature.TryGetComponent<WalkerV2>(out var walkerV2) ? walkerV2
            : null;
    }

    /// <summary>
    /// Whether what walks a creature takes it along now: not while it turns or stands, or while a state machine holds
    /// it in a move.
    /// </summary>
    private static bool Walks(Component walker) {
        return walker switch {
            Crawler crawler => crawler.IsCrawling && !crawler.IsTurning,
            Climber climber => climber.isActiveAndEnabled && !climber.IsTurning,
            Walker walk => walk.isActiveAndEnabled && walk.state == Walker.States.Walking,
            WalkerV2 walk => walk.isMoving,
            _ => false
        };
    }

    /// <summary>
    /// A creature turned on its path here: told to the members in the room if this game runs it, and else compared with
    /// the last such turn in the game that does.
    /// </summary>
    private void TakeTurnHere(GameObject creature, OwnPath path) {
        Vector2 place = creature.transform.position;
        var restsIn = GamePatcher.RestsIn(path.Walker);
        if (!OwnCreatures.RunsHere(creature)) {
            var turn = new PathTurn(place, path.Turned, Time.unscaledTime, restsIn);
            if (SameTurnIn(path.Here, path.There, turn) is { } there) {
                NoteOff(creature, path, turn, there);
            }

            return;
        }

        if (IsMemberInRoom()) {
            SendToRoomMembers(new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.OwnCreature,
                Scene = creature.scene.name,
                ObjectPath = OwnCreatures.PlaceOf(creature),
                PartCount = OwnTurnPart,
                Values = [place.x, place.y, path.Turned.x, path.Turned.y, restsIn ?? -1f]
            });
        }
    }

    /// <summary>
    /// Takes the word of the game that runs a creature of a turn of its path there (see <see cref="TakeTurnHere"/>),
    /// and compares it with the last such turn here.
    /// </summary>
    private void TakeTurnThere(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        if (OwnCreatures.RunsHere(creature) || !_ownPaths.TryGetValue(creature, out var path) || path == null) {
            return;
        }

        var turn = new PathTurn(
            new Vector2(update.Values[0], update.Values[1]), new Vector2(update.Values[2], update.Values[3]),
            update.CameAt, update.Values[4] >= 0f ? update.Values[4] : null
        );
        if (PutOnItsGround(player, creature, turn.Place, turn.Turned.x)) {
            return;
        }

        path.Teller = player.Id;
        if (SameTurnIn(path.There, path.Here, turn) is { } here) {
            NoteOff(creature, path, here, turn);
        }
    }

    /// <summary>
    /// Keeps a turn of a path as the last one at its place in one game, and gives the last one there in the other game,
    /// which it is to be compared with. Null where the other had none there yet, or where it is nearer to its next:
    /// that one says how far apart they are, as it comes. How long a round takes tells which it is nearer to, and at
    /// the first turn at a place, whether the other turned elsewhere since.
    /// </summary>
    /// <param name="own">The turns of the game that turned.</param>
    /// <param name="others">The turns of the other.</param>
    /// <param name="turn">The turn.</param>
    private static PathTurn? SameTurnIn(List<PathTurn> own, List<PathTurn> others, PathTurn turn) {
        float? round = null;
        var before = own.FindIndex(turn.IsAt);
        if (before >= 0) {
            round = turn.At - own[before].At;
            own[before] = turn;
        } else {
            own.Add(turn);
        }

        var same = others.FindIndex(turn.IsAt);
        if (same < 0) {
            return null;
        }

        var isNearer = round == null
            ? others.TrueForAll(other => other.At <= others[same].At)
            : turn.At - others[same].At <= round / 2f;
        return isNearer ? others[same] : null;
    }

    /// <summary>
    /// Notes how long a creature is behind on its path, to make up from now on, in the place of what it had left (see
    /// <see cref="TimeApart"/>), and has it rest where the one of the game that runs it does.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="path">Its path.</param>
    /// <param name="here">Its last turn at a place here.</param>
    /// <param name="there">The one there of the game that runs it, by when the word of it came.</param>
    private void NoteOff(GameObject creature, OwnPath path, PathTurn here, PathTurn there) {
        if (here.RestsIn - there.RestsIn is { } later) {
            GamePatcher.RunOnBy(path.Walker, later);
        }

        var off = TimeApart(path.Teller, path, here.At - there.At);
        if (path.Off == 0f && Mathf.Abs(off) >= RoundTimeTold) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' walks {Mathf.Abs(off):F2}s " +
                (off < 0f ? "ahead of" : "behind") + " the one of the game that runs it, by its last turn, and makes " +
                "that up as it goes on"
            );
        }

        path.Off = off;
    }

    /// <summary>
    /// Has a creature make up a frame's share of what it is behind or ahead on its path (see
    /// <see cref="MakeUpShare"/>): moved on by as much more or less at its speed, up to what it runs into.
    /// </summary>
    private void MakeUpPath(GameObject creature, OwnPath path) {
        if (OwnCreatures.RunsHere(creature) || !Walks(path.Walker) ||
            !OwnCreatures.BodyOf(creature).TryGetComponent<Rigidbody2D>(out var body) ||
            body.linearVelocity == Vector2.zero ||
            creature.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) {
            return;
        }

        // No further at once than for a step of the physics, at each of which the game looks for the end of its ground:
        // in the long frame of another stall one would be pushed on past the end, and go on through the air
        var most = MakeUpShare * Mathf.Min(Time.deltaTime, Time.fixedDeltaTime);
        var by = Mathf.Clamp(path.Off, -most, most);
        if (by == 0f || Shift(creature, body, by * body.linearVelocity) == null) {
            return;
        }

        GamePatcher.RunOnBy(path.Walker, by);

        // It would have made the turns that the word of that game is yet to come of as much sooner
        for (var i = 0; i < path.Here.Count; i++) {
            path.Here[i] = path.Here[i] with { At = path.Here[i].At - by };
        }

        path.Off -= by;
    }

    /// <summary>
    /// Forgets the path of a creature (see <see cref="OwnPath.Forget"/>).
    /// </summary>
    private void ForgetPath(GameObject creature) {
        if (_ownPaths.TryGetValue(creature, out var path)) {
            path?.Forget();
        }
    }
}
