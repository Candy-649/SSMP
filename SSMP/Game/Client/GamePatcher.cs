using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Animation.Effects;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Registers and owns standalone multiplayer patches for player-only interactions, enemy target actions,
/// camera locks, damage feedback, and transition filtering.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// Binding flags used to access private instance members through reflection.
    /// </summary>
    private const BindingFlags InstanceNonPublicFlags = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// Binding flags used to access public instance members through reflection.
    /// </summary>
    private const BindingFlags InstancePublicFlags = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// Binding flags used to access private, public, and static members through reflection.
    /// </summary>
    private const BindingFlags StaticNonPublicPublicFlags =
        BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    /// <summary>
    /// Hook for retargeting <see cref="ChaseObject"/> movement before the original buzz chase logic runs.
    /// </summary>
    private Hook? _chaseObjectDoBuzzHook;

    /// <summary>
    /// Hook for retargeting <see cref="ChaseObjectV2"/> movement before the original chase logic runs.
    /// </summary>
    private Hook? _chaseObjectV2DoChaseHook;

    /// <summary>
    /// IL hook for suppressing local-only tink feedback and correcting remote-hit tink effects.
    /// </summary>
    private ILHook? _tinkEffectOnTriggerEnter2DHook;

    /// <summary>
    /// Hook for a tink or hit response telling what listens in which direction it was struck, which hands it to
    /// <see cref="HitInDirectionDetour"/>. Put in place before <see cref="_tinkEffectOnTriggerEnter2DHook"/>, whose
    /// rewritten method calls it: the method is short enough to be copied into a method compiled while nothing hooks
    /// it, and a hook put in place after that would never hear the calls from there.
    /// </summary>
    private Hook? _sendHitInDirectionHook;

    /// <summary>
    /// What a tink or hit response telling what listens in which direction it was struck goes through, or null for
    /// nothing (CoopHits.OnSendHitInDirection).
    /// </summary>
    internal static Action<Action<HitResponseBase, GameObject, HitInstance.HitDirection>, HitResponseBase, GameObject,
        HitInstance.HitDirection>? HitInDirectionDetour { get; set; }

    /// <summary>
    /// IL hook for suppressing local-only invincibility feedback caused by remote player hits.
    /// </summary>
    private ILHook? _healthManagerInvincibleHook;

    /// <summary>
    /// IL hook for preventing remote player hits from granting local-only rewards or side effects.
    /// </summary>
    private ILHook? _healthManagerTakeDamageHook;

    /// <summary>
    /// Hook for filtering local-only PlayMaker method calls such as hero recoil and bounce feedback.
    /// </summary>
    private Hook? _callMethodProperDoMethodCallHook;

    /// <summary>
    /// Hook for allowing camera lock checks to remain valid while connected and paused.
    /// </summary>
    private Hook? _cameraLockAreaIsInApplicableGameStateHook;

    /// <summary>
    /// Hook for guarding <see cref="Crawler.StopCrawling"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _crawlerStopCrawlingHook;

    /// <summary>
    /// Hook that repairs SetParticleScale's cached parent state when a death effect is reparented or detached.
    /// </summary>
    private Hook? _setParticleScaleParentChangedHook;

    /// <summary>
    /// Hook for guarding <see cref="WalkerV2.StopWalking"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _walkerV2StopWalkingHook;

    /// <summary>
    /// Hook for guarding <see cref="Walker.Stop"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _walkerStopHook;

    /// <summary>
    /// The NetClient instance to check if we are connected to a server.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The hooks that are registered while connected to a server.
    /// </summary>
    private readonly List<Hook> _hooks = [];

    /// <summary>
    /// Whether knockback of the local player is currently suppressed because a remote player's attack is being
    /// processed. See <see cref="DamageEnemiesOnLateFixedUpdate"/>.
    /// </summary>
    private bool _suppressHeroKnockback;

    public GamePatcher(NetClient netClient) {
        _netClient = netClient;
    }

    /// <summary>
    /// Registers all gameplay hooks owned by this patcher.
    /// </summary>
    public void RegisterHooks() {
        _sendHitInDirectionHook = TryCreateHook(
            typeof(HitResponseBase),
            "SendHitInDirection",
            new Action<Action<HitResponseBase, GameObject, HitInstance.HitDirection>, HitResponseBase, GameObject,
                HitInstance.HitDirection>(OnSendHitInDirection),
            parameterTypes: [typeof(GameObject), typeof(HitInstance.HitDirection)]
        );

        _tinkEffectOnTriggerEnter2DHook = TryCreateILHook(
            typeof(TinkEffect),
            "TryDoTinkReactionNoDamager",
            TinkEffectOnTriggerEnter2D,
            parameterTypes: [
                typeof(GameObject), typeof(bool), typeof(bool), typeof(bool), typeof(Vector2).MakeByRefType()
            ]
        );

        _healthManagerInvincibleHook = TryCreateILHook(
            typeof(HealthManager), "Invincible", HealthManagerOnInvincible
        );

        _healthManagerTakeDamageHook = TryCreateILHook(
            typeof(HealthManager), "TakeDamage", HealthManagerOnTakeDamage
        );

        _callMethodProperDoMethodCallHook = TryCreateHook(
            typeof(CallMethodProper), "DoMethodCall", CallMethodProperOnDoMethodCall
        );

        _cameraLockAreaIsInApplicableGameStateHook = TryCreateHook(
            typeof(CameraLockArea),
            "IsInApplicableGameState",
            CameraLockAreaOnIsInApplicableGameState,
            StaticNonPublicPublicFlags
        );

        EventHooks.InteractableBaseAddInsideIL += ILInteractableBaseAddInside;
        EventHooks.InteractableBaseLocalAddInsideIL += ILInteractableBaseAddInside;

        EventHooks.TransitionPointOnTriggerEnter2DIL += ILTransitionPointOnTrigger2D;
        EventHooks.TransitionPointOnTriggerStay2DIL += ILTransitionPointOnTrigger2D;

        EventHooks.CameraLockAreaAwake += OnCameraLockAreaAwake;

        _chaseObjectDoBuzzHook = TryCreateHook(
            typeof(ChaseObject), "DoBuzz", OnChaseObjectDoBuzz, InstanceNonPublicFlags
        );

        _chaseObjectV2DoChaseHook = TryCreateHook(
            typeof(ChaseObjectV2), "DoChase", OnChaseObjectV2DoChase, InstanceNonPublicFlags
        );

        RegisterDetectionHooks();
        RegisterNeedolinHooks();
        RegisterCameraCheckHooks();
        RegisterBlackThreadHooks();
        RegisterOwnWalkHooks();
        RegisterOwnCorpseHooks();
        RegisterTakeOffHooks();
        RegisterFollowMoveHooks();

        _crawlerStopCrawlingHook = TryCreateHook(
            typeof(Crawler),
            "StopCrawling",
            OnCrawlerStopCrawling
        );

        _setParticleScaleParentChangedHook = TryCreateHook(
            typeof(EnemyDeathEffects).Assembly.GetType("SetParticleScale"),
            "OnTransformParentChanged",
            OnSetParticleScaleParentChanged
        );

        _walkerV2StopWalkingHook = TryCreateHook(
            typeof(WalkerV2),
            "StopWalking",
            OnWalkerV2StopWalking
        );

        _walkerStopHook = TryCreateHook(
            typeof(Walker),
            "Stop",
            OnWalkerStop,
            parameterTypes: typeof(Walker.StopReasons)
        );

        RegisterAggressionHooks();

        // Remote players' attacks must not knock back the local player
        AddHook(typeof(DamageEnemies), nameof(DamageEnemies.LateFixedUpdate), DamageEnemiesOnLateFixedUpdate);
        AddHook(typeof(HeroController), nameof(HeroController.CanRecoil), HeroControllerOnCanRecoil);
        AddHook(typeof(HeroController), nameof(HeroController.RecoilDown), HeroControllerOnRecoilDown);
        AddHook(typeof(BouncePod), nameof(BouncePod.Hit), IgnoreRemoteHit<BouncePod>);
        AddHook(typeof(BounceBalloon), nameof(BounceBalloon.Hit), IgnoreRemoteHit<BounceBalloon>);
        foreach (var bounce in new[] {
                     nameof(HeroBouncer.DoHitBounceLeft), nameof(HeroBouncer.DoHitBounceRight),
                     nameof(HeroBouncer.DoHitBounceDown), nameof(HeroBouncer.DoHitBounceFacing)
                 }) {
            AddHook(typeof(HeroBouncer), bounce, HeroBouncerOnHitBounce);
        }

        AddHook(
            typeof(NailSlashTerrainThunk),
            nameof(NailSlashTerrainThunk.OnCollisionEnter2D),
            NailSlashTerrainThunkOnCollisionEnter2D
        );

        AddHook(typeof(CollectableItem), nameof(CollectableItem.IsAtMax), CollectableItemOnIsAtMax);

        RegisterPooledEffectHooks();
        RegisterNpcZoneHooks();
        RegisterCreatureZoneHooks();
        RegisterCreatureRangeHooks();
        RegisterPlainCreatureHooks();
        RegisterBoxPassageHooks();
        RegisterFigureReadHooks();
        RegisterPlayerReadHooks();
        RegisterRoomTimedHooks();
        RegisterTimedPickHooks();
        RegisterRoomDiceHooks();
        RegisterEscapeWallHooks();
        RegisterFarOffScreenHooks();
    }

    /// <summary>
    /// Creates a runtime detour for an instance or static method when that method exists in the current game version.
    /// </summary>
    /// <param name="type">The type that declares the target method.</param>
    /// <param name="methodName">The name of the target method.</param>
    /// <param name="detour">The delegate that replaces the target method.</param>
    /// <param name="flags">Binding flags used to resolve the target method.</param>
    /// <param name="parameterTypes">The target method's parameter types when overload resolution is required.</param>
    /// <returns>The registered hook, or <see langword="null"/> when registration fails.</returns>
    private static Hook? TryCreateHook(
        Type? type,
        string methodName,
        Delegate detour,
        BindingFlags flags = InstancePublicFlags | InstanceNonPublicFlags,
        params Type[] parameterTypes
    ) {
        if (type == null) {
            Logger.Error($"Could not find type for #{methodName}; hook was not registered");
            return null;
        }

        var method = parameterTypes.Length == 0
            ? type.GetMethod(methodName, flags)
            : type.GetMethod(methodName, flags, null, parameterTypes, null);

        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName}; hook was not registered");
            return null;
        }

        try {
            return new Hook(method, detour);
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName}:\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Creates a runtime IL detour for an instance or static method when that method exists in the current game version.
    /// </summary>
    /// <param name="type">The type that declares the target method.</param>
    /// <param name="methodName">The name of the target method.</param>
    /// <param name="manipulator">The IL manipulator that patches the target method body.</param>
    /// <param name="flags">Binding flags used to resolve the target method.</param>
    /// <param name="parameterTypes">The target method's parameter types when overload resolution is required.</param>
    /// <returns>The registered IL hook, or <see langword="null"/> when registration fails.</returns>
    private static ILHook? TryCreateILHook(
        Type type,
        string methodName,
        ILContext.Manipulator manipulator,
        BindingFlags flags = InstancePublicFlags | InstanceNonPublicFlags,
        params Type[] parameterTypes
    ) {
        var method = parameterTypes.Length == 0
            ? type.GetMethod(methodName, flags)
            : type.GetMethod(methodName, flags, null, parameterTypes, null);

        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName}; hook was not registered");
            return null;
        }

        try {
            return new ILHook(method, manipulator);
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName}:\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Creates a hook for the method with the given name on the given type and stores it, so it is disposed when the
    /// hooks are deregistered.
    /// </summary>
    /// <param name="type">The type that declares the method to hook.</param>
    /// <param name="methodName">The name of the method to hook.</param>
    /// <param name="detour">The delegate that replaces the method.</param>
    private void AddHook(Type type, string methodName, Delegate detour) {
        if (TryCreateHook(type, methodName, detour) is { } hook) {
            _hooks.Add(hook);
        }
    }

    /// <summary>
    /// Hands a tink or hit response telling what listens in which direction it was struck to
    /// <see cref="HitInDirectionDetour"/>.
    /// </summary>
    private static void OnSendHitInDirection(
        Action<HitResponseBase, GameObject, HitInstance.HitDirection> orig,
        HitResponseBase self,
        GameObject source,
        HitInstance.HitDirection direction
    ) {
        if (HitInDirectionDetour is { } detour) {
            detour(orig, self, source, direction);
        } else {
            orig(self, source, direction);
        }
    }

    /// <summary>
    /// Runs the given action as a hit of a remote player, so that what it hits doesn't knock back the local player.
    /// </summary>
    /// <param name="action">The action that hits something for a remote player.</param>
    public void RunAsRemoteHit(Action action) {
        var lastSuppress = _suppressHeroKnockback;
        _suppressHeroKnockback = true;

        try {
            action();
        } finally {
            _suppressHeroKnockback = lastSuppress;
        }
    }

    /// <summary>
    /// Deregisters and disposes all gameplay hooks owned by this patcher.
    /// </summary>
    public void DeregisterHooks() {
        _tinkEffectOnTriggerEnter2DHook?.Dispose();
        _tinkEffectOnTriggerEnter2DHook = null;

        _sendHitInDirectionHook?.Dispose();
        _sendHitInDirectionHook = null;

        _healthManagerInvincibleHook?.Dispose();
        _healthManagerInvincibleHook = null;

        _healthManagerTakeDamageHook?.Dispose();
        _healthManagerTakeDamageHook = null;

        _callMethodProperDoMethodCallHook?.Dispose();
        _callMethodProperDoMethodCallHook = null;

        _cameraLockAreaIsInApplicableGameStateHook?.Dispose();
        _cameraLockAreaIsInApplicableGameStateHook = null;

        EventHooks.InteractableBaseAddInsideIL -= ILInteractableBaseAddInside;
        EventHooks.InteractableBaseLocalAddInsideIL -= ILInteractableBaseAddInside;

        EventHooks.TransitionPointOnTriggerEnter2DIL -= ILTransitionPointOnTrigger2D;
        EventHooks.TransitionPointOnTriggerStay2DIL -= ILTransitionPointOnTrigger2D;

        EventHooks.CameraLockAreaAwake -= OnCameraLockAreaAwake;

        _chaseObjectDoBuzzHook?.Dispose();
        _chaseObjectDoBuzzHook = null;

        _chaseObjectV2DoChaseHook?.Dispose();
        _chaseObjectV2DoChaseHook = null;

        DisposeDetectionHooks();
        DisposeNeedolinHooks();
        DisposeCameraCheckHooks();
        DisposeBlackThreadHooks();
        DisposeOwnWalkHooks();
        DisposeOwnCorpseHook();
        DisposeTakeOffHooks();
        DisposeFollowMoveHooks();
        DisposeAggressionHooks();
        DisposeNpcZoneHooks();
        DisposeCreatureZoneHooks();
        DisposeCreatureRangeHooks();
        DisposePlainCreatureHooks();
        DisposeBoxPassageHooks();
        DisposeFigureReadHooks();
        DisposePlayerReadHooks();
        DisposeTimedPickHooks();
        DisposeRoomDiceHooks();
        DisposeSwayHooks();
        DisposeEscapeWallHooks();

        _crawlerStopCrawlingHook?.Dispose();
        _crawlerStopCrawlingHook = null;

        _setParticleScaleParentChangedHook?.Dispose();
        _setParticleScaleParentChangedHook = null;

        _walkerV2StopWalkingHook?.Dispose();
        _walkerV2StopWalkingHook = null;

        _walkerStopHook?.Dispose();
        _walkerStopHook = null;

        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
        _suppressHeroKnockback = false;
        StuckEffects.Clear();
    }

    /// <summary>
    /// Forces <see cref="ChaseObject"/> to consume the enemy-approved multiplayer target before running chase logic.
    /// </summary>
    /// <param name="orig">The original chase method.</param>
    /// <param name="self">The chase action instance.</param>
    private static void OnChaseObjectDoBuzz(Action<ChaseObject> orig, ChaseObject self) {
        ForceApprovedTargetOnFsmAction(self);

        if (self.target?.Value == null) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Forces <see cref="ChaseObjectV2"/> to consume the enemy-approved multiplayer target before running chase logic.
    /// </summary>
    /// <param name="orig">The original chase method.</param>
    /// <param name="self">The chase action instance.</param>
    private static void OnChaseObjectV2DoChase(Action<ChaseObjectV2> orig, ChaseObjectV2 self) {
        ForceApprovedTargetOnFsmAction(self);

        if (self.target?.Value == null) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Guards <see cref="Crawler.StopCrawling"/> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <see cref="Crawler.StopCrawling"/> method.</param>
    /// <param name="self">The crawler instance.</param>
    private static void OnCrawlerStopCrawling(Action<Crawler> orig, Crawler self) {
        try {
            orig(self);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in Crawler.StopCrawling");
        }
    }

    /// <summary>
    /// Clears SetParticleScale's stale body cache after a death effect is detached.
    /// The native method leaves <c>hasParentBody</c> true, so the global callback dereferences the destroyed body.
    /// </summary>
    /// <param name="orig">The original SetParticleScale parent-change method.</param>
    /// <param name="self">The SetParticleScale component instance.</param>
    private static void OnSetParticleScaleParentChanged(Action<MonoBehaviour> orig, MonoBehaviour self) {
        orig(self);

        if (self.transform.parent != null) {
            return;
        }

        SetSetParticleScaleField(self, "parent", null);
        SetSetParticleScaleField(self, "hasParent", false);
        SetSetParticleScaleField(self, "parentBody", null);
        SetSetParticleScaleField(self, "hasParentBody", false);
        SetSetParticleScaleField(self, "unparented", true);
        SetSetParticleScaleField(self, "updated", false);
    }

    /// <summary>
    /// Writes one SetParticleScale lifecycle field when it exists in the current game version.
    /// </summary>
    /// <param name="component">The SetParticleScale instance.</param>
    /// <param name="fieldName">The private field name.</param>
    /// <param name="value">The replacement field value.</param>
    private static void SetSetParticleScaleField(MonoBehaviour component, string fieldName, object? value) {
        var field = component.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        field?.SetValue(component, value);
    }

    /// <summary>
    /// Guards <c>WalkerV2.StopWalking</c> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <c>WalkerV2.StopWalking</c> method.</param>
    /// <param name="self">The walker instance.</param>
    private static void OnWalkerV2StopWalking(Action<WalkerV2> orig, WalkerV2 self) {
        try {
            orig(self);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in WalkerV2.StopWalking");
        }
    }

    /// <summary>
    /// Guards <see cref="Walker.Stop"/> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <see cref="Walker.Stop"/> method.</param>
    /// <param name="self">The walker instance.</param>
    /// <param name="reason">The reason movement is being stopped.</param>
    private static void OnWalkerStop(
        Action<Walker, Walker.StopReasons> orig,
        Walker self,
        Walker.StopReasons reason
    ) {
        try {
            orig(self, reason);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in Walker.Stop");
        }
    }

    /// <summary>
    /// Determines whether a hit source belongs to the local player.
    /// </summary>
    /// <param name="source">The source object stored on a hit or attack object.</param>
    /// <returns>True when the source is local or unknown; otherwise false.</returns>
    private static bool IsLocalHitSource(GameObject? source) {
        var root = source.GetHitSourceRoot();
        if (root == null) {
            return true;
        }

        // The local hero's harpoon needle too, which the game lets go of into the room where a throw ends and which
        // strikes from there, as when it bounces off what it can't pierce
        var rootObject = root.gameObject;
        return rootObject.CompareTag("Player") || HeroHarpoon.IsLocalNeedle(root);
    }

    /// <summary>
    /// Determines whether the provided hit instance belongs to the local player.
    /// </summary>
    /// <param name="hitInstance">The hit instance to inspect.</param>
    /// <returns>True when the hit is local or unknown; otherwise false.</returns>
    private static bool IsLocalHitSource(HitInstance hitInstance) {
        return IsLocalHitSource(hitInstance.Source);
    }

    /// <summary>
    /// Gets the best available world position for a hit source.
    /// </summary>
    /// <param name="source">The source object stored on a hit or attack object.</param>
    /// <returns>The root transform position when available, otherwise the source position or zero.</returns>
    private static Vector3 GetHitSourcePosition(GameObject? source) {
        var root = source.GetHitSourceRoot();
        if (root != null) {
            return root.position;
        }

        return source != null ? source.transform.position : Vector3.zero;
    }

    /// <summary>
    /// IL hook to change the behaviour of the <see cref="InteractableBase"/> to add a check for whether it is dealing
    /// with the local player.
    /// </summary>
    private void ILInteractableBaseAddInside(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            var beforeFirstReturnLabel = c.DefineLabel();

            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(1),
                i => i.MatchCallvirt(typeof(Component), "get_gameObject"),
                i => i.MatchCallvirt(typeof(GameObject), "get_layer"),
                i => i.MatchLdcI4(9),
                i => i.MatchBeq(out _)
            );

            c.Emit(OpCodes.Ldarg_1);
            // Emit a delegate that pops the collider argument off the stack and pushes a boolean onto the stack
            // that indicates whether the collider is the local player's: it has the tag "Player" and is no body of
            // another player (D137)
            c.EmitDelegate<Func<Collider2D, bool>>(col => col.gameObject.tag == "Player" && !FigureBody.IsBody(col));

            // Branch if the tag is not "Player" to the pre-defined label, which is before the return
            // In other words, we return if it is not the local player
            c.Emit(OpCodes.Brfalse, beforeFirstReturnLabel);

            // Goto before the next return to mark our label there, so we can branch to it
            c.GotoNext(
                MoveType.Before,
                i => i.MatchRet()
            );

            c.MarkLabel(beforeFirstReturnLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change InteractableBase#AddInside IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook to change the behaviour of the <see cref="TransitionPoint"/> to add a check for whether it is dealing
    /// with the local player.
    /// </summary>
    private void ILTransitionPointOnTrigger2D(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            ILLabel? returnLabel = null;

            c.GotoNext(
                MoveType.After,
                i => i.MatchLdarg(1),
                i => i.MatchCallvirt(typeof(Component), "get_gameObject"),
                i => i.MatchCallvirt(typeof(GameObject), "get_layer"),
                i => i.MatchLdcI4(9),
                i => i.MatchBneUn(out returnLabel)
            );

            if (returnLabel == null) {
                Logger.Error($"Could not change TransitionPoint#OnTrigger{{Enter,Stay}}2D IL:\nCould not find label");
                return;
            }

            c.Emit(OpCodes.Ldarg_1);
            // Emit a delegate that pops the collider argument off the stack and pushes a boolean onto the stack
            // that indicates whether the collider is the local player's: it has the tag "Player" and is no body of
            // another player (D137)
            c.EmitDelegate<Func<Collider2D, bool>>(
                movingObj => movingObj.gameObject.tag == "Player" && !FigureBody.IsBody(movingObj)
            );

            // Branch if the tag is not "Player" to the pre-defined label, which is before the return
            // In other words, we return if it is not the local player
            c.Emit(OpCodes.Brfalse, returnLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change TransitionPoint#OnTrigger{{Enter,Stay}}2D IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook to change the tink reaction flow so remote player hits do not trigger local-only feedback.
    /// </summary>
    private void TinkEffectOnTriggerEnter2D(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.Emit(OpCodes.Ldarg_1);

            var isLocalPlayer = true;
            c.EmitDelegate<Action<GameObject>>(source => { isLocalPlayer = IsLocalHitSource(source); });

            // Replace the local-hero position with the remote player's root position for spawned tink effects.
            var heroPosition = 0;
            c.GotoNext(
                MoveType.After,
                i => i.MatchLdloc(4),
                i => i.MatchCallvirt(typeof(Component), "get_transform"),
                i => i.MatchCallvirt(typeof(Transform), "get_position"),
                i => i.MatchStloc(out heroPosition)
            );

            var afterRemotePositionLabel = c.DefineLabel();
            c.EmitDelegate(() => isLocalPlayer);
            c.Emit(OpCodes.Brtrue, afterRemotePositionLabel);
            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<GameObject, Vector3>>(GetHitSourcePosition);
            c.Emit(OpCodes.Stloc, heroPosition);
            c.MarkLabel(afterRemotePositionLabel);

            // Skip the camera shake block for remote hits.
            ILLabel? afterCameraShakeLabel = null;
            c.GotoNext(
                MoveType.After,
                i => i.MatchLdarg(2),
                i => i.MatchLdloc(1),
                i => i.MatchAnd(),
                i => i.MatchBrfalse(out afterCameraShakeLabel)
            );

            c.EmitDelegate(() => isLocalPlayer);
            c.Emit(OpCodes.Brfalse, afterCameraShakeLabel);

            // Skip local recoil feedback for remote hits.
            foreach (var recoilMethod in new[] { "RecoilLeft", "RecoilDown", "RecoilRight" }) {
                c.GotoNext(
                    MoveType.Before,
                    inst => inst.MatchLdloc(4),
                    inst => inst.MatchCallvirt(typeof(HeroController), recoilMethod)
                );

                var afterRecoilLabel = c.DefineLabel();
                c.EmitDelegate(() => isLocalPlayer);
                c.Emit(OpCodes.Brfalse, afterRecoilLabel);
                c.GotoNext(
                    MoveType.After,
                    inst => inst.MatchLdloc(4),
                    inst => inst.MatchCallvirt(typeof(HeroController), recoilMethod)
                );
                c.MarkLabel(afterRecoilLabel);
            }

            // Skip the optional FSM event for remote hits.
            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(TinkEffect), "sendFSMEvent"),
                i => i.MatchBrfalse(out _),
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(TinkEffect), "fsm"),
                i => i.MatchCall(typeof(UnityEngine.Object), "op_Implicit"),
                i => i.MatchBrfalse(out _)
            );

            var afterSendEventLabel = c.DefineLabel();
            c.EmitDelegate(() => isLocalPlayer);
            c.Emit(OpCodes.Brfalse, afterSendEventLabel);
            c.GotoNext(
                MoveType.After,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(TinkEffect), "fsm"),
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(TinkEffect), "FSMEvent"),
                i => i.MatchCallvirt(typeof(PlayMakerFSM), "SendEvent")
            );
            c.MarkLabel(afterSendEventLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change TinkEffect#OnTriggerEnter2D IL:\n{e}");
        }
    }

    private void HealthManagerOnInvincible(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.Emit(OpCodes.Ldarg_1);

            var isLocalPlayer = true;
            c.EmitDelegate<Action<HitInstance>>(hitInstance => { isLocalPlayer = IsLocalHitSource(hitInstance); });

            // Skip the local recoil and blocked-hit shake for remote hits.
            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "preventInvincibleShake"),
                i => i.MatchBrtrue(out _)
            );

            var afterLocalFeedbackLabel = c.DefineLabel();
            c.EmitDelegate(() => isLocalPlayer);
            c.Emit(OpCodes.Brfalse, afterLocalFeedbackLabel);

            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "boxCollider"),
                i => i.MatchStloc(6)
            );

            c.MarkLabel(afterLocalFeedbackLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change HealthManager#OnInvincible IL:\n{e}");
        }
    }

    /// <summary>
    /// IL Hook to modify the behaviour of the TakeDamage method in HealthManager. This modification adds a
    /// conditional branch in case the nail swing from the HitInstance was from a remote player to ensure that
    /// silk is not gained for remote hits.
    /// </summary>
    private void HealthManagerOnTakeDamage(ILContext il) {
        try {
            var c = new ILCursor(il);

            // Remote hits must not grant the local player silk or reaper payouts.
            ILLabel? targetLabel = null;
            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "enemyType"),
                i => i.MatchLdcI4(3),
                i => i.MatchBeq(out targetLabel)
            );

            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<HitInstance, bool>>(hitInstance => !IsLocalHitSource(hitInstance));
            c.Emit(OpCodes.Brtrue, targetLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change HealthManager#TakeDamage IL:\n{e}");
        }
    }

    /// <summary>
    /// Hook for the 'DoMethodCall' method in the 'CallMethodProper' FSM action. This is used for the objects that
    /// push the hero back when a slash hits them, to ensure that knockback is not applied to the local player if a
    /// remote player hits the object.
    /// </summary>
    private void CallMethodProperOnDoMethodCall(
        Action<CallMethodProper> orig,
        CallMethodProper self
    ) {
        // Whatever an object calls on the player character in answer to a remote player's hit is for the player who
        // struck - a bounce off a boulder or a platform, the silk of a vine - and here it would be the local player's
        // character that bounced or was paid
        if (_suppressHeroKnockback && self.behaviour.Value == "HeroController") {
            return;
        }

        // If the 'behaviour' and 'methodName' strings do not match, we execute the original method and return
        if (self.behaviour.Value != "HeroController" ||
            self.methodName.Value != "RecoilLeft" &&
            self.methodName.Value != "RecoilRight" &&
            self.methodName.Value != "RecoilDown" &&
            self.methodName.Value != "Bounce"
           ) {
            orig(self);
            return;
        }

        // If the state does not match, we return as well
        if (!self.State.Name.StartsWith("No Box ") && !self.State.Name.StartsWith("Blocked ")) {
            orig(self);
            return;
        }

        // What struck the object is in its 'Damager' or 'Collider' variable. A swing copy of a remote player striking
        // it here pushes nobody back, and anything else does as in the game: the local player's own strike, also of
        // a tool they threw
        var damager = self.Fsm.Variables.FindFsmGameObject("Damager");
        var collider = self.Fsm.Variables.FindFsmGameObject("Collider");
        var striker = damager is { Value: not null } ? damager.Value : collider?.Value;
        if (!RemoteAttackComponent.IsRemoteAttack(striker)) {
            orig(self);
        }
    }

    /// <summary>
    /// Hook for the 'IsInApplicableGameState' method in 'CameraLockArea'. This is used to add a check
    /// for being in the pause menu and connected to a server. Otherwise, the camera will sometimes not lock while
    /// in the pause menu during host transfers.
    /// </summary>
    private bool CameraLockAreaOnIsInApplicableGameState(Func<bool> orig) {
        try {
            if (_netClient.IsConnected && PauseManager.IsMultiplayerPauseMenuOpen) {
                return true;
            }

            return orig();
        } catch (Exception e) {
            Logger.Error($"Could not change CameraLockArea#IsInApplicableGameState hook: \n{e}");
            return orig();
        }
    }

    /// <summary>
    /// Hook to add a tag include to the <see cref="TrackTriggerObjects"/> of <see cref="CameraLockArea"/> to ensure
    /// that it only triggers on the local player.
    /// </summary>
    private void OnCameraLockAreaAwake(CameraLockArea cameraLockArea) {
        cameraLockArea.tagIncludeList ??= [];
        cameraLockArea.tagIncludeList.Add("Player");
    }

    /// <summary>
    /// Hook for <see cref="DamageEnemies"/>.<see cref="DamageEnemies.LateFixedUpdate"/>, which is where a damager
    /// evaluates its collisions and calls <see cref="IHitResponder.Hit"/> on everything it hit.
    /// <para>
    /// Interactable objects that knock the player back when hit (such as the bounce pods in Greymoor, levers and
    /// anything with a <see cref="TinkEffect"/>) do so by calling into <see cref="HeroController.instance"/>
    /// directly, because in a single player game the only thing that can hit them is the local player. Remote
    /// players' attacks are replicated locally, so without this patch a remote player hitting such an object knocks
    /// the local player back as well. While a remote player's damager is being processed, we therefore suppress the
    /// knockback that would be applied to the local player.
    /// </para>
    /// </summary>
    private void DamageEnemiesOnLateFixedUpdate(Action<DamageEnemies> orig, DamageEnemies self) {
        if (!RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            orig(self);
            return;
        }

        // Store the previous value instead of resetting to false, since damagers can be processed nested
        var lastSuppress = _suppressHeroKnockback;
        _suppressHeroKnockback = true;

        try {
            orig(self);
        } finally {
            _suppressHeroKnockback = lastSuppress;
        }
    }

    /// <summary>
    /// Hook for <see cref="HeroController"/>.<see cref="HeroController.CanRecoil"/> to prevent the local player from
    /// recoiling horizontally while a remote player's attack is being processed. This is the single check that all
    /// horizontal recoil methods of <see cref="HeroController"/> go through, so patching it here also prevents the
    /// side effects of those methods, such as cancelling the local player's attack.
    /// </summary>
    private bool HeroControllerOnCanRecoil(Func<HeroController, bool> orig, HeroController self) {
        if (_suppressHeroKnockback) {
            return false;
        }

        return orig(self);
    }

    /// <summary>
    /// Hook for <see cref="HeroController"/>.<see cref="HeroController.RecoilDown"/> to prevent the local player from
    /// being pushed down while a remote player's attack is being processed. Downwards recoil does not go through
    /// <see cref="HeroController.CanRecoil"/>, so it needs its own patch.
    /// </summary>
    private void HeroControllerOnRecoilDown(Action<HeroController> orig, HeroController self) {
        if (_suppressHeroKnockback) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Hook for the bounces with which a thing throws off the player who struck it, the balloon of a flying ship
    /// (<see cref="HeroBouncer"/>), to leave the local player be while a remote player's attack is being processed. The
    /// bounce lifts and turns them and ends their harpoon dash, none of which goes through
    /// <see cref="HeroController.CanRecoil"/>.
    /// </summary>
    private void HeroBouncerOnHitBounce(Action<HeroBouncer> orig, HeroBouncer self) {
        if (!_suppressHeroKnockback) {
            orig(self);
        }
    }

    /// <summary>
    /// Hook for the <see cref="IHitResponder.Hit"/> implementation of <see cref="BouncePod"/> and
    /// <see cref="BounceBalloon"/> to ignore hits from remote players entirely. Both of these fling the local player
    /// away from a downwards hit after a delay: the pod through a static queue that is handled in a later frame and
    /// the balloon through a coroutine. That happens outside the scope in which
    /// <see cref="DamageEnemiesOnLateFixedUpdate"/> suppresses knockback, so it has to be prevented here instead.
    /// </summary>
    private IHitResponder.HitResponse IgnoreRemoteHit<T>(
        Func<T, HitInstance, IHitResponder.HitResponse> orig,
        T self,
        HitInstance damageInstance
    ) where T : IHitResponder {
        if (RemoteAttackComponent.IsRemoteAttack(damageInstance.Source)) {
            return IHitResponder.Response.None;
        }

        return orig(self, damageInstance);
    }

    /// <summary>
    /// Hook for <see cref="NailSlashTerrainThunk"/>.<see cref="NailSlashTerrainThunk.OnCollisionEnter2D"/> to ignore
    /// terrain collisions of remote players' nail slashes. The terrain thunk recoils the local player when a slash
    /// hits a wall with a <see cref="TinkEffect"/>. It also dereferences the <see cref="HeroController"/> of the
    /// player that the slash belongs to, which does not exist for a remote player.
    /// </summary>
    private void NailSlashTerrainThunkOnCollisionEnter2D(
        Action<NailSlashTerrainThunk, Collision2D> orig,
        NailSlashTerrainThunk self,
        Collision2D collision
    ) {
        if (RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Hook for <see cref="CollectableItem"/>.<see cref="CollectableItem.IsAtMax"/> to let a player carry 99 of each
    /// kind of rosary string, and 99 shard pouches, rather than 20. Every item that is used up is held to the one cap
    /// of the game unless it has one of its own, and the strings and the pouch have none; nothing else changes. Shops,
    /// pickups and the inventory all ask here.
    /// </summary>
    private static bool CollectableItemOnIsAtMax(Func<CollectableItem, bool> orig, CollectableItem self) {
        if (!self.name.StartsWith("Rosary_Set_") && self.name != "Shard Pouch") {
            return orig(self);
        }

        return self.CollectedAmount >= 99;
    }
}
