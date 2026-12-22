using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The noises of the local player's own moves that no copy on their figure makes in the other games: the hero's state
/// machines make a noise as the player sprints into a wall, hits the ceiling hard, uses a silk skill or a tool, and the
/// spark of a strike on a wall makes one. The figure of the player in the other games runs none of these, so a
/// creature by the figure heard nothing there while it woke in the player's own game (USER 12-05 "乙"). The game where
/// such a noise is made tells the members in the room, whose games make it as far from the figure of that player as it
/// was from the hero, and nothing more: a noise is heard by the creatures alone, so nothing of it reaches the local
/// player's own hero there (USER 12-05 "注意区分两个大黄蜂，作用不要误传到另一个大黄蜂那边"). What a copy on the figure
/// makes by itself, like the dust of a hard landing, a tool or a charged slash, it makes there already (D132).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The fields of a noise maker that say where and how its noise is made, which are private.
    /// </summary>
    private static readonly FieldInfo? NoiseOffsetField = typeof(NoiseMaker).GetField("originOffset", InstanceFlags);

    /// <inheritdoc cref="NoiseOffsetField"/>
    private static readonly FieldInfo? NoiseRadiusField = typeof(NoiseMaker).GetField("radius", InstanceFlags);

    /// <inheritdoc cref="NoiseOffsetField"/>
    private static readonly FieldInfo? NoiseIntensityField = typeof(NoiseMaker).GetField("intensity", InstanceFlags);

    /// <inheritdoc cref="NoiseOffsetField"/>
    private static readonly FieldInfo? NoiseOffScreenField = typeof(NoiseMaker).GetField("allowOffScreen", InstanceFlags);

    /// <inheritdoc cref="NoiseOffsetField"/>
    private static readonly FieldInfo? NoiseOnEnableField = typeof(NoiseMaker).GetField(
        "createNoiseOnEnable", InstanceFlags
    );

    /// <summary>
    /// The state machine and the state of the action of the local hero that is about to make its noise, which goes to
    /// the others; null while none is. Only the noise that the action makes itself is the hero's, not what that noise
    /// sets off as it is heard, like a state machine that a noise wakes and that makes a noise of its own (review).
    /// </summary>
    private string? _heroNoiseFrom;

    /// <summary>
    /// The noises of the local player's moves of this frame, which go to the members in the room at its end, each with
    /// what the log says of it: told from within the action that made it, a word that could not go would leave the
    /// hero's state machine in that state, its action never finished (review).
    /// </summary>
    private readonly List<(CoopHitUpdate Update, string Said)> _toldNoises = [];

    /// <summary>
    /// The sparks of strikes on walls that were out as a strike of the local player's met a wall, and those out after
    /// it: the new ones are its own.
    /// </summary>
    private readonly List<GameObject> _sparksBefore = [];

    /// <inheritdoc cref="_sparksBefore"/>
    private readonly List<GameObject> _sparksAfter = [];

    /// <summary>
    /// Registers the hooks that tell the others of the noises of the local player's moves.
    /// </summary>
    private void RegisterNoiseHooks() {
        var noiseAction = new Action<Action<FsmStateAction>, FsmStateAction>(OnHeroNoiseAction);
        _hooks.Add(typeof(CreateNoise).GetMethod("OnEnter", InstanceFlags, null, Type.EmptyTypes, null), noiseAction);
        _hooks.Add(typeof(CreateNoiseV2).GetMethod("OnEnter", InstanceFlags, null, Type.EmptyTypes, null), noiseAction);
        _hooks.Add(
            typeof(CreateNoiseRect).GetMethod("OnEnter", InstanceFlags, null, Type.EmptyTypes, null), noiseAction
        );
        _hooks.Add(
            typeof(CreateNoiseContinuous).GetMethod("Noise", InstanceFlags, null, Type.EmptyTypes, null),
            noiseAction
        );
        _hooks.Add(
            typeof(NoiseMaker).GetMethod(
                nameof(NoiseMaker.CreateNoise), StaticFlags, null,
                [typeof(Vector2), typeof(float), typeof(NoiseMaker.Intensities), typeof(bool)], null
            ),
            new Action<Action<Vector2, float, NoiseMaker.Intensities, bool>, Vector2, float, NoiseMaker.Intensities,
                bool>(OnCreateNoise)
        );
        _hooks.Add(
            typeof(NoiseMaker).GetMethod(
                nameof(NoiseMaker.CreateNoise), StaticFlags, null,
                [typeof(Vector2), typeof(Vector2), typeof(NoiseMaker.Intensities), typeof(bool)], null
            ),
            new Action<Action<Vector2, Vector2, NoiseMaker.Intensities, bool>, Vector2, Vector2,
                NoiseMaker.Intensities, bool>(OnCreateRectNoise)
        );
        _hooks.Add(
            typeof(NailSlashTerrainThunk).GetMethod(
                "HandleCollision", InstanceFlags, null, [typeof(Collision2D)], null
            ),
            new Action<Action<NailSlashTerrainThunk, Collision2D>, NailSlashTerrainThunk, Collision2D>(OnStrikeWall)
        );
        _hooks.Add(
            typeof(NailSlashTerrainThunk).GetMethod("HandleQueuedCollision", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<NailSlashTerrainThunk>, NailSlashTerrainThunk>(OnQueuedStrikeWall)
        );
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += SendToldNoises;
    }

    /// <summary>
    /// Stops telling the others of the noises of the local player's moves.
    /// </summary>
    private void ForgetToldNoises() {
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= SendToldNoises;
        _toldNoises.Clear();
        _heroNoiseFrom = null;
    }

    /// <summary>
    /// Hook on the actions that make a noise: the noise of one of the local hero's state machines, while a member is in
    /// the room, goes to them (see <see cref="OnCreateNoise"/>); that of any other is not the hero's.
    /// </summary>
    private void OnHeroNoiseAction(Action<FsmStateAction> orig, FsmStateAction self) {
        var outer = _heroNoiseFrom;
        _heroNoiseFrom = HeroController.SilentInstance is { } hero && self.Owner == hero.gameObject &&
                         IsAnyMemberInRoom()
            ? $"'{self.Fsm.Name}' '{self.State.Name}'"
            : null;
        try {
            orig(self);
        } finally {
            _heroNoiseFrom = outer;
        }
    }

    /// <summary>
    /// Hook on the making of a round noise, which a noise action of the local hero's makes go to the others too.
    /// </summary>
    private void OnCreateNoise(
        Action<Vector2, float, NoiseMaker.Intensities, bool> orig,
        Vector2 worldPosition,
        float radius,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        var from = _heroNoiseFrom;
        _heroNoiseFrom = null;
        orig(worldPosition, radius, intensity, allowOffScreen);

        // The game makes none right after a room loads
        if (from != null && NoiseMaker.CanCreateNoise) {
            TellNoise(from, worldPosition, false, new Vector2(radius, 0f), intensity, allowOffScreen);
        }
    }

    /// <summary>
    /// Hook on the making of a noise that fills a box, which a noise action of the local hero's makes go to the others
    /// too.
    /// </summary>
    private void OnCreateRectNoise(
        Action<Vector2, Vector2, NoiseMaker.Intensities, bool> orig,
        Vector2 worldPosition,
        Vector2 size,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        var from = _heroNoiseFrom;
        _heroNoiseFrom = null;
        orig(worldPosition, size, intensity, allowOffScreen);
        if (from != null && NoiseMaker.CanCreateNoise) {
            TellNoise(from, worldPosition, true, size, intensity, allowOffScreen);
        }
    }

    /// <summary>
    /// Hook on a strike of a player that meets a wall, which only those of the local player's do: the figures' are
    /// left out as they meet it (GamePatcher.NailSlashTerrainThunkOnCollisionEnter2D). The spark that it struck there
    /// makes a noise, which goes to the members in the room (see <see cref="TellSparks"/>).
    /// </summary>
    private void OnStrikeWall(
        Action<NailSlashTerrainThunk, Collision2D> orig,
        NailSlashTerrainThunk self,
        Collision2D collision
    ) {
        if (!IsAnyMemberInRoom()) {
            orig(self, collision);
            return;
        }

        var spark = GlobalSettings.Effects.EnemyNailTerrainThunk;
        ObjectPool.GetSpawned(spark, _sparksBefore, false);
        orig(self, collision);
        TellSparks(spark);
    }

    /// <summary>
    /// Hook on a strike of the local player's that meets a wall a step later, as the game has some wait for the step
    /// of the physics after they meet (see <see cref="OnStrikeWall"/>).
    /// </summary>
    private void OnQueuedStrikeWall(Action<NailSlashTerrainThunk> orig, NailSlashTerrainThunk self) {
        if (!IsAnyMemberInRoom()) {
            orig(self);
            return;
        }

        var spark = GlobalSettings.Effects.EnemyNailTerrainThunk;
        ObjectPool.GetSpawned(spark, _sparksBefore, false);
        orig(self);
        TellSparks(spark);
    }

    /// <summary>
    /// Tells the members in the room of the noise of each spark that a strike of the local player's on a wall struck
    /// just now, as its noise maker makes it here, as it comes out or a moment later.
    /// </summary>
    private void TellSparks(GameObject spark) {
        ObjectPool.GetSpawned(spark, _sparksAfter, false);
        foreach (var struck in _sparksAfter) {
            if (_sparksBefore.Contains(struck) || struck.GetComponent<NoiseMaker>() is not { } maker ||
                !(bool) NoiseOnEnableField!.GetValue(maker)) {
                continue;
            }

            TellNoise(
                "strike on a wall",
                struck.transform.TransformPoint((Vector2) NoiseOffsetField!.GetValue(maker)),
                false,
                new Vector2((float) NoiseRadiusField!.GetValue(maker), 0f),
                (NoiseMaker.Intensities) NoiseIntensityField!.GetValue(maker),
                (bool) NoiseOffScreenField!.GetValue(maker)
            );
        }

        _sparksBefore.Clear();
        _sparksAfter.Clear();
    }

    /// <summary>
    /// Tells the members in the room of a noise that a move of the local player's made, by where it was from the hero
    /// (see <see cref="NoiseAsTold"/>), at the end of the frame (see <see cref="_toldNoises"/>).
    /// </summary>
    /// <param name="from">What made it.</param>
    /// <param name="worldPosition">Where it was made: its middle.</param>
    /// <param name="box">Whether it fills a box rather than a circle.</param>
    /// <param name="size">The size of the box, or the radius of the circle in x.</param>
    /// <param name="intensity">How loud it is.</param>
    /// <param name="allowOffScreen">Whether a creature off the screen hears it.</param>
    private void TellNoise(
        string from,
        Vector2 worldPosition,
        bool box,
        Vector2 size,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        var offset = worldPosition - (Vector2) HeroController.instance.transform.position;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            writer.Write(box);
            writer.Write((byte) intensity);
            writer.Write(allowOffScreen);
            writer.Write(offset.x);
            writer.Write(offset.y);
            writer.Write(size.x);
            if (box) {
                writer.Write(size.y);
            }
        }

        var scene = SceneManager.GetActiveScene().name;
        _toldNoises.Add((
            new CoopHitUpdate { Kind = CoopHitKind.Noise, Scene = scene, Responder = from, Hit = stream.ToArray() },
            $"[Noises] {scene}: the {from} of the local player makes a noise " +
            $"{DescribeNoise(box, size, intensity, allowOffScreen)} at ({offset.x:F1}, {offset.y:F1}) from the hero, " +
            "as told to the room"
        ));
    }

    /// <summary>
    /// Tells the members in the room of the noises of the local player's moves of this frame (see
    /// <see cref="_toldNoises"/>).
    /// </summary>
    private void SendToldNoises() {
        if (_toldNoises.Count == 0) {
            return;
        }

        foreach (var (update, said) in _toldNoises) {
            if (SendToRoomMembers(update)) {
                Logger.Info(said);
            }
        }

        _toldNoises.Clear();
    }

    /// <summary>
    /// Makes a noise that a move of another member's player in this room made in their game, as far from their figure
    /// here as it was from their hero there (see <see cref="TellNoise"/>). Only the creatures that hear it take it.
    /// </summary>
    private void NoiseAsTold(CoopHitUpdate update) {
        if (FigureOf(update.PlayerId) is not { } figure) {
            Logger.Info(
                $"[Noises] {update.Scene}: the {update.Responder} of player {update.PlayerId} made a noise, which is " +
                "not made here, as their figure is not here"
            );
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(update.Hit));
        var box = reader.ReadBoolean();
        var intensity = (NoiseMaker.Intensities) reader.ReadByte();
        var allowOffScreen = reader.ReadBoolean();
        var at = (Vector2) figure.transform.position + new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var size = new Vector2(reader.ReadSingle(), box ? reader.ReadSingle() : 0f);
        if (box) {
            NoiseMaker.CreateNoise(at, size, intensity, allowOffScreen);
        } else {
            NoiseMaker.CreateNoise(at, size.x, intensity, allowOffScreen);
        }

        Logger.Info(
            $"[Noises] {update.Scene}: the {update.Responder} of player {update.PlayerId} makes a noise " +
            $"{DescribeNoise(box, size, intensity, allowOffScreen)} at ({at.x:F1}, {at.y:F1}) here, by their figure"
        );
    }

    /// <summary>
    /// How big and how loud a noise is, for the log.
    /// </summary>
    private static string DescribeNoise(
        bool box,
        Vector2 size,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        var shape = box ? $"in a box of {size.x:F1} by {size.y:F1}" : $"of radius {size.x:F1}";
        return $"{shape} ({intensity}{(allowOffScreen ? ", heard off the screen" : "")})";
    }
}
