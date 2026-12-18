using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using TeamCherry.Localization;
using Logger = SSMP.Logging.Logger;

// ReSharper disable NotAccessedField.Local

namespace SSMP.Hooks;

/// <summary>
/// Static class that exposes simple to subscribe to events by using MonoDetour for the underlying hooking
/// functionality.
/// </summary>
public static class EventHooks {
    /// <summary>
    /// The binding flags for obtaining certain types for hooking.
    /// </summary>
    private const BindingFlags BindingFlags = System.Reflection.BindingFlags.Public |
                                              System.Reflection.BindingFlags.NonPublic |
                                              System.Reflection.BindingFlags.Instance;

    /// <summary>
    /// Hook for UIManager.Awake.
    /// </summary>
    private static Hook? _uiManagerAwakeHook;
    /// <summary>
    /// Hook for UIManager.SetState.
    /// </summary>
    private static Hook? _uiManagerSetStateHook;
    /// <summary>
    /// Hook for UIManager.UIGoToMainMenu.
    /// </summary>
    private static Hook? _uiManagerUIGoToMainMenuHook;
    /// <summary>
    /// Hook for UIManager.ReturnToMainMenu.
    /// </summary>
    private static Hook? _uiManagerReturnToMainMenuHook;

    /// <summary>
    /// Hook for Language.Has.
    /// </summary>
    private static Hook? _languageHasHook;
    /// <summary>
    /// Hook for Language.Get.
    /// </summary>
    private static Hook? _languageGetHook;

    /// <summary>
    /// Hook for GameManager.StartNewGame.
    /// </summary>
    private static Hook? _gameManagerStartNewGameHook;
    /// <summary>
    /// Hook for GameManager.ContinueGame.
    /// </summary>
    private static Hook? _gameManagerContinueGameHook;
    /// <summary>
    /// Hook for GameManager.QuitGame.
    /// </summary>
    private static Hook? _gameManagerQuitGameHook;

    /// <summary>
    /// Hook for tk2dSpriteAnimator.Play.
    /// </summary>
    private static Hook? _spriteAnimatorPlayHook;
    /// <summary>
    /// Hook for tk2dSpriteAnimator.WarpClipToLocalTime.
    /// </summary>
    private static Hook? _spriteAnimatorWarpClipToLocalTimeHook;
    /// <summary>
    /// Hook for tk2dSpriteAnimator.ProcessEvents.
    /// </summary>
    private static Hook? _spriteAnimatorProcessEventsHook;

    /// <summary>
    /// Hook for HeroController.Update.
    /// </summary>
    private static Hook? _heroControllerUpdateHook;

    /// <summary>
    /// Hook for HeroController.Die
    /// </summary>
    private static Hook? _heroControllerDieHook;

    /// <summary>
    /// Hook for HeroControllerUseLavaBell
    /// </summary>
    private static Hook? _heroControllerUseLavaBellHook;

    /// <summary>
    /// Hook for GameMap.PositionCompassAndCorpseNoUpdate, which the quick map and the inventory both show the map by.
    /// </summary>
    private static Hook? _gameMapPositionCompassAndCorpseHook;
    /// <summary>
    /// Hook for GameMap.CloseQuickMap.
    /// </summary>
    private static Hook? _gameMapCloseQuickMapHook;

    /// <summary>
    /// Hook for ToolItemManager.SetEquippedCrest.
    /// </summary>
    private static Hook? _toolItemManagerSetEquippedCrestHook;

    /// <summary>
    /// Hook for <see cref="CameraLockArea"/>.<see cref="CameraLockArea.Awake"/>.
    /// </summary>
    private static Hook? _cameraLockAreaAwakeHook;

    /// <summary>
    /// Hooks for InteractableBase.AddInside.
    /// </summary>
    private static Dictionary<Action<ILContext>, ILHook> _interactableBaseAddInsideHooks = new();
    /// <summary>
    /// Hooks for InteractableBase.LocalAddInside.
    /// </summary>
    private static Dictionary<Action<ILContext>, ILHook> _interactableBaseLocalAddInsideHooks = new();
    
    /// <summary>
    /// Hooks for TransitionPoint.OnTriggerEnter2D.
    /// </summary>
    private static Dictionary<Action<ILContext>, ILHook> _transitionPointOnTriggerEnter2DHooks = new();
    /// <summary>
    /// Hooks for TransitionPoint.OnTriggerStay2D.
    /// </summary>
    private static Dictionary<Action<ILContext>, ILHook> _transitionPointOnTriggerStay2DHooks = new();

    /// <summary>
    /// Event that is called after UIManager.SetState is called.
    /// </summary>
    public static event Action<UIManager, UIState>? UIManagerSetState;
    /// <summary>
    /// Event that is called after UIManager.UIGoToMainMenu is called.
    /// </summary>
    public static event Action? UIManagerUIGoToMainMenu;
    /// <summary>
    /// Event that is called after UIManager.ReturnToMainMenu is called.
    /// </summary>
    public static event Action? UIManagerReturnToMainMenu;

    /// <summary>
    /// Event that is called when Language.Has is called. Can be used to modify the return value of the call.
    /// </summary>
    public static event Func<string, string, bool?>? LanguageHas;
    /// <summary>
    /// Event that is called when Language.Get is called. Can be used to modify the return value of the call.
    /// </summary>
    public static event Func<string, string, string?>? LanguageGet;

    /// <summary>
    /// Event that is called when GameManager.StartNewGame is called.
    /// </summary>
    public static event Action? GameManagerStartNewGame;
    /// <summary>
    /// Event that is called when GameManager.ContinueGame is called.
    /// </summary>
    public static event Action? GameManagerContinueGame;
    /// <summary>
    /// Event that is called before GameManager.QuitGame is called.
    /// </summary>
    public static event Action? GameManagerQuitGame;

    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.Play is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float>? SpriteAnimatorPlay;
    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.WarpClipToLocalTime is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float>? SpriteAnimatorWarpClipToLocalTime;
    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.ProcessEvents is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, int, int, int>? SpriteAnimatorProcessEvents;

    /// <summary>
    /// Event that is called when HeroController.Update is called.
    ///
    /// The one event that everything waiting on something hangs off, so its listeners are called one at a time and
    /// one that throws does not take the rest of them down with it. Its list is kept rather than asked for, since
    /// asking builds an array and this runs every frame.
    /// </summary>
    public static event Action<HeroController>? HeroControllerUpdate {
        add {
            _heroControllerUpdate += value;
            KeepHeroControllerUpdateListeners();
        }
        remove {
            _heroControllerUpdate -= value;
            KeepHeroControllerUpdateListeners();
        }
    }

    /// <summary>
    /// Backing field for <see cref="HeroControllerUpdate"/>.
    /// </summary>
    private static Action<HeroController>? _heroControllerUpdate;

    /// <summary>
    /// The listeners of <see cref="HeroControllerUpdate"/>, kept apart so that calling them one at a time costs
    /// nothing per frame, each with the part of the mod's work of each frame that keeps the time it takes.
    /// </summary>
    private static (Delegate Listener, TimedPart Part)[] _heroControllerUpdateListeners = [];

    /// <summary>
    /// Keeps the listeners of <see cref="HeroControllerUpdate"/> apart, after one was added or removed.
    /// </summary>
    private static void KeepHeroControllerUpdateListeners() {
        _heroControllerUpdateListeners = (_heroControllerUpdate?.GetInvocationList() ?? [])
            .Select(listener => (listener, FrameWatch.Part(TimedEvent.Describe(listener))))
            .ToArray();
    }

    /// <summary>
    /// Which listeners of <see cref="HeroControllerUpdate"/> have thrown, so that one that throws every frame is
    /// said once rather than sixty times a second.
    /// </summary>
    private static readonly HashSet<string> FailedHeroControllerUpdates = [];

    /// <summary>
    /// Event that executes when HeroController.Die is called
    /// The first parameter is nonLethal, the second is frostDeath.
    /// </summary>
    public static event Action<bool, bool>? HeroControllerDie;

    /// <summary>
    /// Wraps the coroutine that plays out a death of the local player, for the one consumer that needs to hold a death
    /// rather than only hear about it. The wrapper is given the coroutine of the game, and whatever it returns is run
    /// in its place, so it can let the death run to a point and stop there.
    ///
    /// This is deliberately not an event: only one thing can decide how a death plays out, and everyone who only wants
    /// to know that a death happened uses <see cref="HeroControllerDie"/> instead and is left alone by this.
    /// </summary>
    public static Func<IEnumerator, bool, HeroController.DeathTypes, IEnumerator>? HeroControllerDieWrapper;

    /// <summary>
    /// Event that is called when HeroController.UseLavaBell is called.
    /// </summary>
    public static event Action? UseLavaBell;

    /// <summary>
    /// Event that is called when GameMap.PositionCompassAndCorpseNoUpdate is called, as the map is shown.
    /// </summary>
    public static event Action<GameMap>? GameMapPositionCompassAndCorpse;
    /// <summary>
    /// Event that is called when GameMap.CloseQuickMap is called.
    /// </summary>
    public static event Action<GameMap>? GameMapCloseQuickMap;

    /// <summary>
    /// Event that is called when ToolItemManager.SetEquippedCrest is called.
    /// </summary>
    public static event Action<Action<string>, string>? ToolItemManagerSetEquippedCrest;

    /// <summary>
    /// Event that is called when <see cref="CameraLockArea"/>.<see cref="CameraLockArea.Awake"/> is called.
    /// </summary>
    public static event Action<CameraLockArea>? CameraLockAreaAwake;

    /// <summary>
    /// Event that is called when the IL for InteractableBase.AddInside is generated.
    /// </summary>
    public static event Action<ILContext>? InteractableBaseAddInsideIL {
        add => AddIlHookEvent(
            value, 
            typeof(InteractableBase).GetMethod(nameof(InteractableBase.AddInside), BindingFlags),
            _interactableBaseAddInsideHooks
        );
        remove => RemoveIlHookEvent(value, _interactableBaseAddInsideHooks);
    }
    /// <summary>
    /// Event that is called when the IL for InteractableBase.LocalAddInside is generated.
    /// </summary>
    public static event Action<ILContext>? InteractableBaseLocalAddInsideIL {
        add => AddIlHookEvent(
            value,
            typeof(InteractableBase).GetMethod(nameof(InteractableBase.LocalAddInside), BindingFlags),
            _interactableBaseLocalAddInsideHooks
        );
        remove => RemoveIlHookEvent(value, _interactableBaseLocalAddInsideHooks);
    }
    
    /// <summary>
    /// Event that is called when the IL for TransitionPoint.OnTriggerEnter2D is generated.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public static event Action<ILContext>? TransitionPointOnTriggerEnter2DIL {
        add => AddIlHookEvent(
            value, 
            typeof(TransitionPoint).GetMethod(nameof(TransitionPoint.OnTriggerEnter2D), BindingFlags),
            _transitionPointOnTriggerEnter2DHooks
        );
        remove => RemoveIlHookEvent(value, _transitionPointOnTriggerEnter2DHooks);
    }
    /// <summary>
    /// Event that is called when the IL for TransitionPoint.OnTriggerStay2D is generated.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public static event Action<ILContext>? TransitionPointOnTriggerStay2DIL {
        add => AddIlHookEvent(
            value, 
            typeof(TransitionPoint).GetMethod(nameof(TransitionPoint.OnTriggerStay2D), BindingFlags),
            _transitionPointOnTriggerStay2DHooks
        );
        remove => RemoveIlHookEvent(value, _transitionPointOnTriggerStay2DHooks);
    }

    /// <summary>
    /// Initializes all the hooks, each on its own, so that one that cannot be made, as for a method that an update of
    /// the game changed, leaves the others made (see <see cref="PartSteps"/>).
    /// </summary>
    internal static void Initialize() {
        PartSteps.Run("hook UIManager.Awake", () => _uiManagerAwakeHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.Awake), BindingFlags),
            OnUIManagerAwake
        ));

        PartSteps.Run("hook UIManager.SetState", () => _uiManagerSetStateHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.SetState)),
            OnUIManagerSetState
        ));
        PartSteps.Run("hook UIManager.UIGoToMainMenu", () => _uiManagerUIGoToMainMenuHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.UIGoToMainMenu)),
            OnUIManagerUIGoToMainMenu
        ));
        PartSteps.Run("hook UIManager.ReturnToMainMenu", () => _uiManagerReturnToMainMenuHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.ReturnToMainMenu)),
            OnUIManagerReturnToMainMenu
        ));

        PartSteps.Run("hook GameManager.StartNewGame", () => _gameManagerStartNewGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.StartNewGame)),
            OnGameManagerStartNewGame
        ));
        PartSteps.Run("hook GameManager.ContinueGame", () => _gameManagerContinueGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.ContinueGame)),
            OnGameManagerContinueGame
        ));
        PartSteps.Run("hook GameManager.QuitGame", () => _gameManagerQuitGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.QuitGame)),
            OnGameManagerQuitGame
        ));

        PartSteps.Run("hook tk2dSpriteAnimator.Play", () => _spriteAnimatorPlayHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.Play),
                [typeof(tk2dSpriteAnimationClip), typeof(float), typeof(float)]
            ),
            OnSpriteAnimatorPlay
        ));
        PartSteps.Run(
            "hook tk2dSpriteAnimator.WarpClipToLocalTime",
            () => _spriteAnimatorWarpClipToLocalTimeHook = new Hook(
                typeof(tk2dSpriteAnimator).GetMethod(
                    nameof(tk2dSpriteAnimator.WarpClipToLocalTime),
                    BindingFlags
                ),
                OnSpriteAnimatorWarpClipToLocalTime
            )
        );
        PartSteps.Run("hook tk2dSpriteAnimator.ProcessEvents", () => _spriteAnimatorProcessEventsHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.ProcessEvents),
                BindingFlags
            ),
            OnSpriteAnimatorProcessEvents
        ));

        PartSteps.Run("hook HeroController.Update", () => _heroControllerUpdateHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.Update), BindingFlags),
            OnHeroControllerUpdate
        ));

        PartSteps.Run("hook HeroController.Die", () => _heroControllerDieHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.Die), BindingFlags),
            OnHeroControllerDie
        ));

        // The calls in which the character may be moved, for what moved it (see MoveWatch)
        PartSteps.Run("set up the watch of moves", Game.Client.MoveWatch.Initialize);

        // The states that the creatures go through, and where they go in them (see CreatureMoves)
        PartSteps.Run("set up the moves of the creatures", Game.Client.CreatureMoves.Initialize);

        PartSteps.Run("hook HeroController.UseLavaBell", () => _heroControllerUseLavaBellHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.UseLavaBell), BindingFlags),
            OnUseLavaBell
        ));

        PartSteps.Run(
            "hook GameMap.PositionCompassAndCorpseNoUpdate",
            () => _gameMapPositionCompassAndCorpseHook = new Hook(
                typeof(GameMap).GetMethod(nameof(GameMap.PositionCompassAndCorpseNoUpdate), BindingFlags),
                OnGameMapPositionCompassAndCorpse
            )
        );
        PartSteps.Run("hook GameMap.CloseQuickMap", () => _gameMapCloseQuickMapHook = new Hook(
            typeof(GameMap).GetMethod(nameof(GameMap.CloseQuickMap)),
            OnGameMapCloseQuickMap
        ));

        PartSteps.Run("hook ToolItemManager.SetEquippedCrest", () => _toolItemManagerSetEquippedCrestHook = new Hook(
            typeof(ToolItemManager).GetMethod(nameof(ToolItemManager.SetEquippedCrest)),
            OnToolItemManagerSetEquippedCrest
        ));

        PartSteps.Run("hook CameraLockArea.Awake", () => _cameraLockAreaAwakeHook = new Hook(
            typeof(CameraLockArea).GetMethod(nameof(CameraLockArea.Awake), BindingFlags),
            OnCameraLockAreaAwake
        ));
    }

    /// <summary>
    /// Add a subscriber to an IL Hook event with the given value for the event subscription and the given dictionary
    /// that backs the subscriptions.
    /// </summary>
    /// <param name="value">The action to invoke for modifying the IL.</param>
    /// <param name="methodBase">The method base to IL hook.</param>
    /// <param name="backingDict">The dictionary containing subscriptions for this event.</param>
    private static void AddIlHookEvent(
        Action<ILContext>? value, 
        MethodBase? methodBase, 
        Dictionary<Action<ILContext>, ILHook> backingDict
    ) {
        if (value == null || methodBase == null) {
            return;
        }
            
        if (backingDict.TryGetValue(value, out var hook)) {
            hook.Dispose();
        }

        backingDict[value] = new ILHook(
            methodBase, 
            value.Invoke
        );
    }

    /// <summary>
    /// Remove a subscriber from an IL Hook event with the given value for the event subscription and the given
    /// dictionary that backs the subscriptions.
    /// </summary>
    /// <param name="value">The action that was used for modifying the IL.</param>
    /// <param name="backingDict">The dictionary containing subscriptions for this event.</param>
    private static void RemoveIlHookEvent(
        Action<ILContext>? value,
        Dictionary<Action<ILContext>, ILHook> backingDict
    ) {
        if (value == null) {
            return;
        }

        if (backingDict.TryGetValue(value, out var hook)) {
            hook.Dispose();
            backingDict.Remove(value);
        }
    }

    private static void OnUIManagerAwake(Action<UIManager> orig, UIManager self) {
        orig(self);

        PartSteps.Run("hook Language.Has", () => _languageHasHook = new Hook(
            typeof(Language).GetMethod("Has", [typeof(string), typeof(string)]),
            OnLanguageHas
        ));
        PartSteps.Run("hook Language.Get", () => _languageGetHook = new Hook(
            typeof(Language).GetMethod("Get", [typeof(string), typeof(string)]),
            OnLanguageGet
        ));
    }

    private static void OnUIManagerSetState(Action<UIManager, UIState> orig, UIManager self, UIState state) {
        orig(self, state);

        UIManagerSetState?.Invoke(self, state);
    }

    private static void OnUIManagerUIGoToMainMenu(Action<UIManager> orig, UIManager self) {
        orig(self);

        UIManagerUIGoToMainMenu?.Invoke();
    }

    private static IEnumerator OnUIManagerReturnToMainMenu(Func<UIManager, IEnumerator> orig, UIManager self) {
        UIManagerReturnToMainMenu?.Invoke();

        return orig(self);
    }
    
    private static bool OnLanguageHas(Func<string, string, bool> orig, string key, string sheet) {
        // Each handler is asked in turn, because invoking an event only returns what its last handler returned
        foreach (var handler in LanguageHas?.GetInvocationList() ?? []) {
            if (((Func<string, string, bool?>) handler)(key, sheet) is { } result) {
                return result;
            }
        }

        return orig(key, sheet);
    }

    private static string OnLanguageGet(Func<string, string, string> orig, string key, string sheet) {
        foreach (var handler in LanguageGet?.GetInvocationList() ?? []) {
            if (((Func<string, string, string?>) handler)(key, sheet) is { } result) {
                return result;
            }
        }

        return orig(key, sheet);
    }

    private static void OnGameManagerStartNewGame(Action<GameManager, bool, bool> orig, GameManager self,
        bool permaDeathMode, bool bossRushMode) {
        orig(self, permaDeathMode, bossRushMode);

        GameManagerStartNewGame?.Invoke();
    }

    private static void OnGameManagerContinueGame(Action<GameManager> orig, GameManager self) {
        orig(self);

        GameManagerContinueGame?.Invoke();
    }

    private static IEnumerator OnGameManagerQuitGame(Func<GameManager, IEnumerator> orig, GameManager self) {
        GameManagerQuitGame?.Invoke();

        return orig(self);
    }

    private static void OnSpriteAnimatorPlay(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        orig(self, clip, clipStartTime, overrideFps);
        
        SpriteAnimatorPlay?.Invoke(self, clip, clipStartTime, overrideFps);
    }
    
    private static void OnSpriteAnimatorWarpClipToLocalTime(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float time
    ) {
        orig(self, clip, time);
        
        SpriteAnimatorWarpClipToLocalTime?.Invoke(self, clip, time);
    }
    
    private static void OnSpriteAnimatorProcessEvents(
        Action<tk2dSpriteAnimator, int, int, int> orig,
        tk2dSpriteAnimator self,
        int start,
        int last,
        int direction
    ) {
        orig(self, start, last, direction);
        
        SpriteAnimatorProcessEvents?.Invoke(self, start, last, direction);
    }

    private static void OnHeroControllerUpdate(Action<HeroController> orig, HeroController self) {
        // Where the character is as each frame begins, and what moves it from there: its own code here, and each part
        // of the mod's work below (see MoveWatch)
        Game.Client.MoveWatch.FrameStart(self);
        var own = Game.Client.MoveWatch.Begin();
        try {
            orig(self);
        } finally {
            Game.Client.MoveWatch.End(own, Game.Client.MoveWatch.HeroUpdate);
        }

        // One at a time, because this is the heartbeat of the whole mod. Nearly everything that ever has to let a
        // player go again hangs off this event - the end of a wait for the other player, the end of a line of
        // dialogue nobody can close, the end of a ride - and calling them the ordinary way hands an exception in any
        // one of them straight out to the game. Every listener after that one would then never run again, so a fault
        // in the first of them could leave a player standing still for the rest of the session with nothing in the
        // log to say why.
        var last = Stopwatch.GetTimestamp();
        foreach (var (listener, part) in _heroControllerUpdateListeners) {
            FrameWatch.Running = part.Name;
            var call = Game.Client.MoveWatch.Begin();
            try {
                ((Action<HeroController>) listener)(self);
            } catch (Exception e) {
                var what = $"{listener.Method.DeclaringType?.Name}#{listener.Method.Name}";
                if (FailedHeroControllerUpdates.Add(what)) {
                    Logger.Error($"'{what}' threw on a frame, and the rest of the mod went on without it:\n{e}");
                }
            }

            Game.Client.MoveWatch.End(call, part.MoveCause);

            var now = Stopwatch.GetTimestamp();
            part.FrameTicks += now - last;
            last = now;
        }

        FrameWatch.Running = null;
    }

    private static IEnumerator OnHeroControllerDie(
        Func<HeroController, bool, HeroController.DeathTypes, IEnumerator> orig,
        HeroController self,
        bool nonLethal,
        HeroController.DeathTypes deathType
        ) {
        HeroControllerDie?.Invoke(nonLethal, deathType == HeroController.DeathTypes.Frost);

        var death = orig(self, nonLethal, deathType);
        var wrapper = HeroControllerDieWrapper;

        return wrapper == null ? death : wrapper(death, nonLethal, deathType);
    }

    private static void OnUseLavaBell(Action<HeroController> orig, HeroController self) {
        orig(self);

        UseLavaBell?.Invoke();
    }

    private static void OnGameMapPositionCompassAndCorpse(Action<GameMap> orig, GameMap self) {
        orig(self);

        GameMapPositionCompassAndCorpse?.Invoke(self);
    }

    private static void OnGameMapCloseQuickMap(Action<GameMap> orig, GameMap self) {
        orig(self);

        GameMapCloseQuickMap?.Invoke(self);
    }

    private static void OnToolItemManagerSetEquippedCrest(Action<string> orig, string crestId) {
        if (ToolItemManagerSetEquippedCrest == null) {
            orig(crestId);
            return;
        }

        ToolItemManagerSetEquippedCrest.Invoke(orig, crestId);
    }

    private static void OnCameraLockAreaAwake(Action<CameraLockArea> orig, CameraLockArea self) {
        orig(self);
        
        CameraLockAreaAwake?.Invoke(self);
    }
}
