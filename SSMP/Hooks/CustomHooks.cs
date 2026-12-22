using System;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Logging;

namespace SSMP.Hooks;

// TODO: create method for de-registering the hooks
/// <summary>
/// Static class that manages and exposes custom hooks that are not possible with On hooks or ModHooks. Uses IL modification
/// to embed event calls in certain methods.
/// </summary>
public static class CustomHooks {
    /// <summary>
    /// The hooks, which stay for as long as the game runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// The instruction match set for matching the instructions below. This is the call to
    /// HeroController.SendHeroInPosition.
    /// </summary>
    // IL_00c5: ldarg.0      // this
    // IL_00c6: ldc.i4.0
    // IL_00c7: call         instance void HeroController::SendHeroInPosition(bool)
    private static readonly Func<Instruction, bool>[] HeroInPositionInstructions = [
        i => i.MatchLdarg(0) || i.MatchLdloc(1),
        i => i.MatchLdcI4(out _),
        i => i.MatchCall(typeof(HeroController), "SendHeroInPosition")
    ];

    /// <summary>
    /// Event for when the player object is done being transformed (changed position, scale) after entering a scene.
    /// </summary>
    public static event Action? AfterEnterSceneHeroTransformed;

    /// <summary>
    /// Internal event for <see cref="HeroControllerStartAction"/>.
    /// </summary>
    private static event Action? HeroControllerStartActionInternal;
    
    /// <summary>
    /// Event that executes when the HeroController starts or executes its subscriber immediately if the HeroController
    /// is already active.
    /// </summary>
    public static event Action HeroControllerStartAction {
        add {
            if (HeroController.UnsafeInstance) {
                value.Invoke();
            }
            
            HeroControllerStartActionInternal += value;
        }

        remove => HeroControllerStartActionInternal -= value;
    }

    /// <summary>
    /// Initialize the class by registering the IL/On hooks, each on its own, so that one that cannot be made, as for a
    /// method that an update of the game changed, leaves the others made (see <see cref="HookSet"/>).
    /// </summary>
    public static void Initialize() {
        Hooks.Change(
            typeof(HeroController), nameof(HeroController.EnterSceneDreamGate), HeroControllerOnEnterSceneDreamGate
        );
        Hooks.ChangeRoutine(typeof(HeroController), nameof(HeroController.EnterScene), HeroControllerOnEnterScene);
        Hooks.ChangeRoutine(
            typeof(HeroController),
            nameof(HeroController.EnterHeroSubHorizontal),
            HeroControllerOnEnterHeroSubHorizontal
        );
        Hooks.ChangeRoutine(typeof(HeroController), nameof(HeroController.Respawn), HeroControllerOnRespawn);
        Hooks.Add(typeof(HeroController), nameof(HeroController.Start), HeroControllerOnStart);
    }

    /// <summary>
    /// IL Hook for the HeroController EnterSceneDreamGate method. Calls an event within the method.
    /// </summary>
    private static void HeroControllerOnEnterSceneDreamGate(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            EmitAfterEnterSceneEventHeroInPosition(c);
        } catch (Exception e) {
            Logger.Error($"Could not change HeroControllerOnEnterSceneDreamGate IL: \n{e}");
        }
    }

    /// <summary>
    /// IL Hook for the HeroController EnterScene method. Calls an event multiple times within the method.
    /// </summary>
    private static void HeroControllerOnEnterScene(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            for (var i = 0; i < 3; i++) {
                EmitAfterEnterSceneEventHeroInPosition(c);
            }
        } catch (Exception e) {
            Logger.Error($"Could not change HeroController#EnterScene IL: \n{e}");
        }
    }
    
    /// <summary>
    /// IL Hook for the HeroController EnterHeroSubHorizontal method. Calls an event multiple times within the method.
    /// </summary>
    private static void HeroControllerOnEnterHeroSubHorizontal(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            c.GotoNext(
                MoveType.After,
                HeroInPositionInstructions
            );
            
            // IL_0634: ldloc.1      // V_1
            // IL_0635: callvirt     instance void HeroController::FaceRight()
            Func<Instruction, bool>[] faceDirectionInstructions = [
                i => i.MatchLdloc(1),
                i => 
                    i.MatchCall(typeof(HeroController), "FaceRight") || 
                    i.MatchCall(typeof(HeroController), "FaceLeft")
            ];

            for (var i = 0; i < 2; i++) {
                c.GotoNext(
                    MoveType.After,
                    faceDirectionInstructions
                );
                
                c.EmitDelegate(() => { AfterEnterSceneHeroTransformed?.Invoke(); });
            }
        } catch (Exception e) {
            Logger.Error($"Could not change HeroController#EnterHeroSubHorizontal IL: \n{e}");
        }
    }

    /// <summary>
    /// IL Hook for the HeroController Respawn method. Calls an event multiple times within the method.
    /// </summary>
    private static void HeroControllerOnRespawn(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            for (var i = 0; i < 2; i++) {
                EmitAfterEnterSceneEventHeroInPosition(c);
            }
        } catch (Exception e) {
            Logger.Error($"Could not change HeroController#Respawn IL: \n{e}");
        }
    }

    /// <summary>
    /// Emit the delegate for calling the <see cref="AfterEnterSceneHeroTransformed"/> event after the
    /// 'HeroInPosition' instructions.
    /// </summary>
    /// <param name="c">The IL cursor on which to match the instructions and emit the delegate.</param>
    private static void EmitAfterEnterSceneEventHeroInPosition(ILCursor c) {
        c.GotoNext(
            MoveType.After,
            HeroInPositionInstructions
        );

        c.EmitDelegate(() => { AfterEnterSceneHeroTransformed?.Invoke(); });
    }
    
    /// <summary>
    /// On hook for when the HeroController starts, so we can invoke our custom event.
    /// </summary>
    private static void HeroControllerOnStart(Action<HeroController> orig, HeroController self) {
        orig(self);

        HeroControllerStartActionInternal?.Invoke();
    }
}
