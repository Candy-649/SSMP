using System;
using SSMP.Animation.Effects.Tools;
using SSMP.Hooks;
using SSMP.Util;

namespace SSMP.Game.Client;

/// <summary>
/// What is set right as the local player changes between Hornet and the Knight, which KnightInSilksong lets them do at
/// any time (see <see cref="LocalKnight"/>). That mod switches the one off and the other on, each as they were last.
/// </summary>
internal static class KnightChange {
    /// <summary>
    /// What tells all that goes about with the Knight for a charm of his to go, by the steps that each has for it: his
    /// hatchlings, his weaverlings, the child of the troupe and his shield.
    /// </summary>
    private const string CompanionsGoEvent = "ALL CHARMS END";

    /// <summary>
    /// The hook on the change.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Registers the hook, in a game that runs that mod.
    /// </summary>
    public static void RegisterHooks() {
        if (KnightMod.IsLoaded) {
            Hooks.Add(
                Type.GetType("KIS.KnightInSilksong, KIS"), "ToggleKnight", new Action<Action<object>, object>(OnChange)
            );
        }
    }

    /// <summary>
    /// Takes the hook off.
    /// </summary>
    public static void DeregisterHooks() {
        Hooks.TakeOff();
    }

    /// <summary>
    /// Hook for the change, which a player who lies down does not get: the two have one life between them, and the
    /// Knight walked on while Hornet lay waiting for a teammate (the user, 01-02). Before it the player comes off a
    /// line, as what its pull took from the Knight comes back to him only while they play him.
    /// </summary>
    private static void OnChange(Action<object> orig, object self) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            orig(self);
            return;
        }

        if (PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
            return;
        }

        LinecasterPull.EndForChange();

        var wasKnight = LocalKnight.Body != null;
        var facesRight = LocalKnight.BodyOf(hero).transform.lossyScale.x < 0f;
        orig(self);

        // The one who comes faces as the one who goes did. Hornet came back turned as she was drawn while the Knight was
        // out, but taken for turned as she had been before that, and ran backwards until a room turned her (the user,
        // 01-02)
        if (LocalKnight.Body != null) {
            LocalKnight.Face(facesRight);
        } else if (facesRight) {
            hero.FaceRight();
        } else {
            hero.FaceLeft();
        }

        // What goes about with him goes as he does: it stayed with Hornet until the next room, seen by nobody else
        if (wasKnight && LocalKnight.Body == null) {
            PlayMakerFSM.BroadcastEvent(CompanionsGoEvent);
        }
    }
}
