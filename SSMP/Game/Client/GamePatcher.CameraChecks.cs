using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Whether a creature is on screen. Some creatures do what they do only while the player can see them
/// (CheckOutOfCamera): mechanical ones sleep until they come on screen and fall asleep again once they are well off it,
/// others stop moving, fall silent or vanish while off it. The game asks the camera of its own player, so the creatures
/// woke and slept by the scene host's screen alone, whose steps every game takes: one near the partner but off the
/// scene host's screen slept on while the partner walked up to it and struck it. That is one of the ways a creature
/// ignored the partner (USER 10-17, "我走到它的攻击范围了都不动，打它也不动", "这样的情况不止这个虫子会有"). For a
/// creature that this game leads, the screen of any player in the room counts, each partner's screen worked out
/// from where their figure is (see <see cref="EstimateCameraPosition"/>); what is on none of them is left to the
/// game's own check. So goes how far such a creature is from the camera (GetDistance): the lily pads of the clover
/// woods drift, and feel a player land on them, only while the camera is near, and those of the scene host's game,
/// whose steps every game takes, stood still as the partner landed on one far from the scene host. So goes whether
/// such a creature hears a noise that is heard on screen only (see <see cref="OnNoiseCreated"/>).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// How far from the middle of the screen across and up something still counts as on it, before the margin of the
    /// check, as the game measures it (CheckOutOfCamera.DoCheck).
    /// </summary>
    private const float CameraCheckHalfWidth = 15f;

    /// <inheritdoc cref="CameraCheckHalfWidth"/>
    private const float CameraCheckHalfHeight = 9f;

    /// <summary>
    /// How far from the middle of the screen up, and across before the aspect of the screen, a creature still hears a
    /// noise that is heard on screen only, with <see cref="NoiseCheckMargin"/> more each way, as the game measures it
    /// (CheckHeroPerformanceRegionBase.OnNoiseCreated).
    /// </summary>
    private const float NoiseCheckHalfHeight = 8.3f;

    /// <inheritdoc cref="NoiseCheckHalfHeight"/>
    private const float NoiseCheckMargin = 6f;

    /// <summary>
    /// The hook on whether a creature hears a noise.
    /// </summary>
    private Hook? _noiseCreatedHook;

    /// <summary>
    /// The hook on the check of whether something is on screen.
    /// </summary>
    private Hook? _checkOutOfCameraHook;

    /// <summary>
    /// The hook on how far something is from something else.
    /// </summary>
    private Hook? _getDistanceHook;

    /// <summary>
    /// Registers the hook on the check of whether something is on screen.
    /// </summary>
    private void RegisterCameraCheckHooks() {
        _checkOutOfCameraHook = TryCreateHook(
            typeof(CheckOutOfCamera), "DoCheck", OnCheckOutOfCameraDoCheck, InstanceNonPublicFlags | InstancePublicFlags
        );
        _getDistanceHook = TryCreateHook(
            typeof(GetDistance), "DoGetDistance", OnGetDistance, InstanceNonPublicFlags | InstancePublicFlags
        );
        _noiseCreatedHook = TryCreateHook(
            typeof(CheckHeroPerformanceRegionBase),
            "OnNoiseCreated",
            OnNoiseCreated,
            InstanceNonPublicFlags | InstancePublicFlags
        );
    }

    /// <summary>
    /// Disposes the hook on the check of whether something is on screen.
    /// </summary>
    private void DisposeCameraCheckHooks() {
        _checkOutOfCameraHook?.Dispose();
        _checkOutOfCameraHook = null;
        _getDistanceHook?.Dispose();
        _getDistanceHook = null;
        _noiseCreatedHook?.Dispose();
        _noiseCreatedHook = null;
    }

    /// <summary>
    /// Has a creature that this game runs for every game count as on screen while it is on the screen of a partner in
    /// the room, doing what the game does for one on its own screen; otherwise the game checks its own screen.
    /// </summary>
    /// <param name="orig">The game's own check.</param>
    /// <param name="self">The action.</param>
    private static void OnCheckOutOfCameraDoCheck(Action<CheckOutOfCamera> orig, CheckOutOfCamera self) {
        if (!IsOnAPartnersScreen(self)) {
            orig(self);
            return;
        }

        if (self.insideEvent != null) {
            self.Fsm.Event(self.insideEvent);
        }

        self.outsideBool?.Value = false;
        self.insideBool?.Value = true;
    }

    /// <summary>
    /// Has how far a creature that this game runs for every game is from the camera be how far it is from the nearest
    /// screen of a player in the room, each partner's worked out from where their figure is, at the depth of the
    /// camera, which the distance counts.
    /// </summary>
    /// <param name="orig">The game's own look at the distance.</param>
    /// <param name="self">The action.</param>
    private static void OnGetDistance(Action<GetDistance> orig, GetDistance self) {
        orig(self);
        _mainCameraVariable ??= FsmVariables.GlobalVariables.FindFsmGameObject("MainCamera");
        var camera = self.target.Value;
        if (camera == null || camera != _mainCameraVariable?.Value || self.storeResult == null ||
            self.Fsm?.FsmComponent is not { } fsm || !Entity.OwnCreatures.RunsHere(fsm.gameObject) ||
            self.Fsm.GetOwnerDefaultTarget(self.gameObject) is not { } measured || measured == null) {
            return;
        }

        var hero = HeroController.instance;
        var position = measured.transform.position;
        var nearest = self.storeResult.Value;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || hero != null && player == hero.gameObject) {
                continue;
            }

            var screen = EstimateCameraPosition(player.transform.position, camera.transform.position.z);
            nearest = Mathf.Min(nearest, Vector3.Distance(position, screen));
        }

        self.storeResult.Value = nearest;
    }

    /// <summary>
    /// Has a creature that every game runs by itself hear a noise that is heard on screen only while it is on the
    /// screen of any player in the room, as it counts as on screen in the scene host's game (see
    /// <see cref="OnCheckOutOfCameraDoCheck"/>). That is so in every game, which each takes the way on that the noise
    /// sends by itself (see <see cref="ReactsToANoise"/>), and so hears it as every other game does.
    /// The game lets a creature hear only on the screen of its own player. A noise of the partner is made in this game
    /// too, by the game's own effects of the partner's moves played here, like the spark of a strike on a creature that
    /// can't be hurt, or by the word of the partner's game where nothing here plays it (see CoopHits.Noises). On 12-03
    /// the partner struck a caged roach in Dust_11 under its cage,
    /// the spark woke it in the partner's game, and in the scene host's game, whose player was 57 away, it slept on:
    /// the partner's game held it at its waking step for 11.4 s, waiting for the step of the scene host's game. Each
    /// noise a creature is within reach of is logged, with the screen it is on.
    /// </summary>
    private static void OnNoiseCreated(
        Action<CheckHeroPerformanceRegionBase, Vector2, NoiseMaker.NoiseEventCheck, NoiseMaker.Intensities, bool> orig,
        CheckHeroPerformanceRegionBase self,
        Vector2 source,
        NoiseMaker.NoiseEventCheck isInReach,
        NoiseMaker.Intensities intensity,
        bool allowOffScreen
    ) {
        if (self.Fsm?.FsmComponent is not { } fsm || Entity.OwnCreatures.Owning(fsm.gameObject) == null ||
            !self.IsActive || self.TargetTransform is not { } target || target == null) {
            orig(self, source, isInReach, intensity, allowOffScreen);
            return;
        }

        // Where the creature hears from, as the game takes it
        var listener = self.TargetRadius > Mathf.Epsilon
            ? HeroPerformanceRegion.GetPosInRadius(source, target.position, self.TargetRadius)
            : (Vector2) target.position;
        if (!isInReach(listener)) {
            orig(self, source, isInReach, intensity, allowOffScreen);
            return;
        }

        var halfWidth = NoiseCheckHalfHeight * ForceCameraAspect.CurrentViewportAspect + NoiseCheckMargin;
        var halfHeight = NoiseCheckHalfHeight + NoiseCheckMargin;
        var camera = (Vector2) GameCameras.instance.mainCamera.transform.position;
        var onThisScreen = Mathf.Abs(listener.x - camera.x) <= halfWidth &&
                           Mathf.Abs(listener.y - camera.y) <= halfHeight;
        var onAPartnersScreen = IsOnAPartnersScreen(listener, halfWidth, halfHeight);
        var screen = allowOffScreen ? "a noise heard off screen too" :
            onThisScreen ? "on this player's screen" :
            onAPartnersScreen ? "on another player's screen only" : "on no player's screen, so it does not hear it";
        Logger.Info(
            $"[Noises] '{fsm.gameObject.name}' '{self.Fsm.Name}' is within reach of a noise from " +
            $"({source.x:F1}, {source.y:F1}): {screen}"
        );
        orig(self, source, isInReach, intensity, allowOffScreen || onAPartnersScreen);
    }

    /// <summary>
    /// Whether what a check of a creature that this game runs for every game asks about is on the screen of another
    /// player in the room, with the margin of the check.
    /// </summary>
    private static bool IsOnAPartnersScreen(CheckOutOfCamera check) {
        if (check.Fsm?.FsmComponent is not { } fsm || !Entity.OwnCreatures.RunsHere(fsm.gameObject) ||
            check.Fsm.GetOwnerDefaultTarget(check.gameObject) is not { } target || target == null) {
            return false;
        }

        var margin = check.margin?.Value ?? 0f;
        return IsOnAPartnersScreen(
            target.transform.position, CameraCheckHalfWidth + margin, CameraCheckHalfHeight + margin
        );
    }

    /// <summary>
    /// Whether a place is on the screen of another player in the room.
    /// </summary>
    public static bool IsOnAPartnersScreen(Vector2 position) {
        return IsOnAPartnersScreen(position, CameraHalfWidth, CameraHalfHeight);
    }

    /// <summary>
    /// Whether a place is on the screen of another player in the room, standing and not between two rooms
    /// (PlayerTargetRegistry), worked out from where their figure is: no further from its middle than the given
    /// distances across and up.
    /// </summary>
    private static bool IsOnAPartnersScreen(Vector2 position, float halfWidth, float halfHeight) {
        var hero = HeroController.instance;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || hero != null && player == hero.gameObject) {
                continue;
            }

            var screen = EstimateCameraPosition(player.transform.position, 0f);
            if (Mathf.Abs(position.x - screen.x) <= halfWidth && Mathf.Abs(position.y - screen.y) <= halfHeight) {
                return true;
            }
        }

        return false;
    }
}
