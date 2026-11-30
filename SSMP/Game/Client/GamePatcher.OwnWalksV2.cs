using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using OpCodes = Mono.Cecil.Cil.OpCodes;

namespace SSMP.Game.Client;

/// <summary>
/// The walk of a creature that every game runs by itself whose WalkerV2 walks it in the game's code, as the Walker
/// walks others (see GamePatcher.OwnWalks): it walks a while and rests a while, rolling how long each goes on and how
/// long it holds off a player after it turned, and while a player stands in its range it turns to face them, startles
/// and runs at them (WalkerV2.Walking, IsInAggro, SetFacing). Each game rolled its walk with its own dice and looked at
/// the players by itself, so that the creature rested, turned and ran at a player at other times in each game, and was
/// set where the scene host's was at its next move, as the keeper of the roaches was before 06b0a8e: nine kinds walk
/// so (USER 11-29 "你这一版0.5.24修的bug，别的怪身上有吗"). Now it rolls under the creature's name, the same in every
/// game (see Save.SharedDice.RollForWalk), and the scene host's game alone looks at the players (USER 11-16 "总之不看人的
/// 优先采用两边同种子掷骰子然后轻微矫正的方式，看人的就房主传过来招式"): it tells the members in the room as the creature comes
/// to have one in its range or no longer does, and as it turns to face one (see <see cref="AggroAsTold"/>,
/// <see cref="FaceAsTold"/>), which every other game takes (see <see cref="TakeWalkWord"/>).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The state machine of the walk of the WalkerV2 (the coroutine WalkerV2.Walking), whose steps roll, look at its
    /// range and turn it to face the player it goes after.
    /// </summary>
    private static readonly Type? WalkingV2 = typeof(WalkerV2).GetNestedTypes(BindingFlags.NonPublic)
        .FirstOrDefault(type => type.Name.StartsWith("<Walking>", StringComparison.Ordinal));

    /// <summary>
    /// The side on which the player that the WalkerV2 of a creature that every game runs by itself goes after stands
    /// from it in the scene host's game, -1 or 1, as that game told this one by a word of the walk, or as this one, the
    /// scene host's, told the members in the room last by one that went (see <see cref="FaceAsTold"/>). A step of the
    /// scene host's tells none: one written while the creature there stood in its turn or its startle, which work out
    /// no side, had the side of a player who jumped over it and back, which that game then never told again, and the
    /// creature here ran the other way (review of 5471e9d).
    /// </summary>
    private static readonly Dictionary<WalkerV2, float> FacingsTold = [];

    /// <summary>
    /// Has the WalkerV2 of a creature that every game runs by itself roll under the creature's name, and look at the
    /// players in the scene host's game alone.
    /// </summary>
    private void RegisterOwnWalkV2Hooks() {
        if (WalkingV2 == null) {
            Logger.Warn("WalkerV2 no longer walks by a coroutine where it was looked for, so its walk is not the same");
            return;
        }

        if (TryCreateILHook(WalkingV2, "MoveNext", ILOwnWalkV2) is { } walk) {
            _ownWalkHooks.Add(walk);
        }

        if (TryCreateILHook(typeof(WalkerV2), "SetFacing", ILOwnWalkV2Facing) is { } facing) {
            _ownWalkHooks.Add(facing);
        }
    }

    /// <summary>
    /// IL hook for the walk of the WalkerV2: how long it walks before it rests and how long it rests come through
    /// <see cref="RollWalkV2"/>, each look at its range through <see cref="AggroAsTold"/>, and the side of the player
    /// that it turns to face through <see cref="FaceAsTold"/>.
    /// </summary>
    private static void ILOwnWalkV2(ILContext il) {
        try {
            var self = WalkingV2!.GetField("<>4__this", InstancePublicFlags | InstanceNonPublicFlags)!;
            var c = new ILCursor(il);
            var rolls = RollAsNamed(c, "RestCooldownTime") + RollAsNamed(c, "RestPauseTime");
            c.Index = 0;
            var looks = 0;
            while (c.TryGotoNext(MoveType.After, i => i.MatchCall(typeof(WalkerV2), "IsInAggro"))) {
                c.Emit(OpCodes.Ldarg_0);
                c.Emit(OpCodes.Ldfld, self);
                c.EmitDelegate<Func<bool, WalkerV2, bool>>(AggroAsTold);
                looks++;
            }

            c.Index = 0;
            var faces = 0;
            while (c.TryGotoNext(MoveType.After, i => i.MatchCall(typeof(Mathf), nameof(Mathf.Sign)))) {
                c.Emit(OpCodes.Ldarg_0);
                c.Emit(OpCodes.Ldfld, self);
                c.EmitDelegate<Func<float, WalkerV2, float>>(FaceAsTold);
                faces++;
            }

            if (rolls != 2 || looks == 0 || faces != 1) {
                Logger.Warn(
                    $"WalkerV2#Walking no longer rolls, looks at its range or turns to the player where they were " +
                    $"looked for ({rolls} rolls, {looks} looks, {faces} turns), so its walk is not the same"
                );
            }
        } catch (Exception e) {
            Logger.Error($"Could not change WalkerV2#Walking IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook for the turn of the WalkerV2: how long it holds off a player after it turned comes through
    /// <see cref="RollWalkV2"/>.
    /// </summary>
    private static void ILOwnWalkV2Facing(ILContext il) {
        try {
            if (RollAsNamed(new ILCursor(il), "TurnAggroCooldown") != 1) {
                Logger.Warn("WalkerV2#SetFacing no longer rolls where it was looked for, so its walk is not the same");
            }
        } catch (Exception e) {
            Logger.Error($"Could not change WalkerV2#SetFacing IL:\n{e}");
        }
    }

    /// <summary>
    /// Has each roll of a range of the WalkerV2 (MinMaxFloat.GetRandomValue of the field of the given name) in a method
    /// come through <see cref="RollWalkV2"/>, given the field's name. How many it found.
    /// </summary>
    private static int RollAsNamed(ILCursor c, string field) {
        c.Index = 0;
        var rolled = 0;
        while (c.TryGotoNext(
                   MoveType.Before,
                   i => i.MatchLdflda(typeof(WalkerV2), field),
                   i => i.MatchCall(typeof(TeamCherry.SharedUtils.MinMaxFloat), "GetRandomValue")
               )) {
            c.RemoveRange(2);
            c.Emit(OpCodes.Ldstr, field);
            c.EmitDelegate<Func<WalkerV2, string, float>>(RollWalkV2);
            rolled++;
        }

        return rolled;
    }

    /// <summary>
    /// Rolls a range of the walk of a creature, for its WalkerV2, given the name of the field of the range: under the
    /// creature's name if it is one that every game runs by itself, else with the game's own dice, as the game rolls
    /// it.
    /// </summary>
    private static float RollWalkV2(WalkerV2 walker, string field) {
        var range = field switch {
            "RestCooldownTime" => walker.RestCooldownTime,
            "RestPauseTime" => walker.RestPauseTime,
            _ => walker.TurnAggroCooldown
        };
        return Entity.OwnCreatures.Owning(walker.gameObject) is { } creature
            ? Save.SharedDice.RollForWalk(creature, () => range.GetRandomValue())
            : range.GetRandomValue();
    }

    /// <summary>
    /// Whether a player stands in the range of a WalkerV2 by which it runs at them, as the game looked at it. In a game
    /// that follows the scene host's, for a creature that every game runs by itself, whether the scene host's creature
    /// has one in its range there, as that game told (see <see cref="TakeWalkWord"/>); in the scene host's game, it is
    /// told to the members in the room as it changes (see <see cref="NoteSight"/>).
    /// </summary>
    private static bool AggroAsTold(bool inRange, WalkerV2 walker) {
        if (Entity.OwnCreatures.Owning(walker.gameObject) == null) {
            return inRange;
        }

        if (Entity.OwnCreatures.FollowsSceneHost(walker.gameObject)) {
            return SeenThere.Contains(walker);
        }

        NoteSight(walker, inRange);
        return inRange;
    }

    /// <summary>
    /// The side on which the player that a WalkerV2 runs at stands from it, by which it turns to face them, as the game
    /// worked it out for its own player. In a game that follows the scene host's, for a creature that every game runs
    /// by itself, the side that the scene host's game told (see <see cref="FacingsTold"/>), which had the player a
    /// moment earlier and a little elsewhere; in the scene host's game, that of the player whom the creature goes after
    /// by the one rule for every creature (see <see cref="MoverTarget"/>), which is told to the members in the room as
    /// it changes, and turns the creature there. By its own player, it ran at the scene host's, whichever player stood
    /// in its range.
    /// </summary>
    private static float FaceAsTold(float side, WalkerV2 walker) {
        if (Entity.OwnCreatures.Owning(walker.gameObject) is not { } creature) {
            return side;
        }

        if (Entity.OwnCreatures.FollowsSceneHost(walker.gameObject)) {
            return FacingsTold.TryGetValue(walker, out var told) && told != 0f ? told : side;
        }

        MoverTarget(walker.gameObject, "as it ran at a player");
        side = PlayerSide(walker);

        // Noted as told only as the word goes, as the sight is (see NoteSight): with no member checked in the room yet,
        // none goes, and the side noted so was never told (review of 5471e9d)
        if ((!FacingsTold.TryGetValue(walker, out var was) || !Mathf.Approximately(was, side)) &&
            TellsWalk?.Invoke(creature, true, true) == true) {
            FacingsTold[walker] = side;
        }

        return side;
    }

    /// <summary>
    /// The side on which the player that a WalkerV2 goes after stands from it, -1 or 1, or 0 for one that has no player
    /// yet: for a creature that goes after no one in particular, the game gives it its own as it starts, and the state
    /// machine of the creature may take a step before that.
    /// </summary>
    private static float PlayerSide(WalkerV2 walker) {
        var target = GetApprovedEnemyTarget(walker.gameObject);
        var player = target != null ? target.transform : walker.hero;
        return player ? Mathf.Sign(player.position.x - walker.transform.position.x) : 0f;
    }

    /// <summary>
    /// Takes the word of the scene host's game of where the walk of a creature that every game runs by itself is there,
    /// for its WalkerV2 (see <see cref="TakeWalkWord"/>): whether it has a player in its range and on which side, kept
    /// whether it walks here or not, as nothing of it changes the walk itself, which takes them as it goes on: one that
    /// came while the state machine here held the walk in a move was left, and the walk faced the old side here as it
    /// went on, which the scene host's game, which had told it, never told again (review of 5471e9d). A word that comes
    /// once this game runs the room, from the game that ran it before, is left too: the side that it told would stand
    /// for what this game told the others.
    /// </summary>
    private static void TakeWalkV2Word(
        WalkerV2 walker,
        GameObject creature,
        bool sees,
        bool turned,
        BinaryReader reader,
        string from
    ) {
        var place = Entity.OwnCreatures.PlaceOf(creature);
        if (!Entity.OwnCreatures.FollowsSceneHost(creature)) {
            Logger.Info(
                $"[Own creatures] '{place}' is told of its walk in {from}'s game, which no longer runs the room: left"
            );
            return;
        }

        if (sees) {
            SeenThere.Add(walker);
        } else {
            SeenThere.Remove(walker);
        }

        FacingsTold[walker] = reader.ReadSByte();
        var walksThere = reader.ReadInt32();
        var walks = walker.isActiveAndEnabled && walker.walkRoutine != null;
        var what = turned ? "turns to face a player"
            : sees ? "has a player in its range"
            : "no longer has a player in its range";
        Logger.Info(
            $"[Own creatures] '{place}' {what} in {from}'s game as it walks there" +
            (walks ? "" : ", and does not walk here")
        );
        if (walks) {
            GoOnFromWalk(creature, walksThere);
        }
    }

    /// <summary>
    /// Writes where the walk of a creature that every game runs by itself is, for its WalkerV2 (see
    /// <see cref="WriteWalk"/>): the side of the player that it goes after, and how many numbers of its walk it rolled.
    /// A step carries the side too, as the words of the walk and the steps write the walk alike, but only a word of the
    /// walk tells it (see <see cref="FacingsTold"/>).
    /// </summary>
    private static void WriteWalkV2(BinaryWriter writer, WalkerV2 walker, GameObject creature) {
        writer.Write((sbyte) PlayerSide(walker));
        writer.Write(Save.SharedDice.WalksOf(creature));
    }

    /// <summary>
    /// Puts the walk of a creature that every game runs by itself where the scene host's was at a step, for its
    /// WalkerV2 (see <see cref="WriteWalkV2"/>): it rolls on from where the scene host's rolled. The side of the player
    /// that the step carries is left, as only the words of the walk tell it (see <see cref="FacingsTold"/>).
    /// </summary>
    private static void PutWalkV2(BinaryReader reader, GameObject creature) {
        reader.ReadSByte();
        GoOnFromWalk(creature, reader.ReadInt32());
    }

    /// <summary>
    /// Has the WalkerV2 of a creature that every game runs by itself roll on from how many numbers of its walk the
    /// scene host's rolled.
    /// </summary>
    private static void GoOnFromWalk(GameObject creature, int walks) {
        if (Save.SharedDice.WalksOf(creature) != walks) {
            Logger.Info(
                $"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' walks on as its walk goes in the scene " +
                $"host's game, from number {walks} of its walk"
            );
        }

        Save.SharedDice.SetWalks(creature, walks);
    }
}
