using System;
using System.Collections.Generic;
using System.Reflection;
using EnvironmentTypes = GlobalEnums.EnvironmentTypes;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Fsm;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The dust that the game raises under the hero as they land, jump, run or dash back. It makes that dust anew where the
/// hero stands, rather than switching on a part of the hero (see <see cref="HeroChildEffects"/>), so other players never
/// saw it. Each time the local hero raises some, the other players are told which, and what the ground under the hero
/// is, and their games raise the same dust under that player's character. That dust makes no sound and doesn't shake
/// the screen or the controller: those are for the player who landed. It makes the noise that creatures hear, as the
/// dust of the player who landed makes it in their game (see <see cref="MakeDust"/>). The dust of a landing, a jump or
/// a dash back is said once, in the update of the frame it is raised in, with the move it goes with. The dust of
/// running is a look of the player, said with every update of theirs while it runs (see <see cref="ILook"/>), so it
/// stops with the first update that no longer says it runs. What some moves let out by themselves goes the same way
/// (see <see cref="LettingOut"/>).
/// </summary>
internal class HeroDust : AnimationEffect, ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays and shows for every player.
    /// </summary>
    public static readonly HeroDust Instance = new();

    /// <summary>
    /// The kinds of dust that is said once, as they go over the network.
    /// </summary>
    private enum Kind : byte {
        SoftLand,
        HardLand,
        Jump,
        BackDash,

        /// <summary>
        /// What a state of the hero lets out (see <see cref="LettingOut"/>).
        /// </summary>
        LetOut
    }

    /// <summary>
    /// The states of the hero's state machines that take an effect out of the game's pool themselves, of which nothing
    /// showed on the characters of others: the burst that the bind of the Shaman crest comes down with, what bursts as
    /// a super jump is charged, as its needle sticks in the roof and as the hero hits the roof, and the dust of the
    /// leap of a dash attack. The place of a state in this list is what it is known by over the network, and each game
    /// takes the effect from the state of its own hero.
    /// </summary>
    private static readonly (string Fsm, string State)[] LettingOut = [
        ("Bind", "Shaman Impact"),
        ("Superjump", "Ground Charged"),
        ("Superjump", "Position Stick Needle Pre"),
        ("Superjump", "Hit Roof Hard"),
        ("Sprint", "Warrior Leap"),
        ("Sprint", "Shaman Leap"),
        ("Sprint", "SF Leap")
    ];

    /// <summary>
    /// The light in the burst of a charged super jump that is larger than the whole view, which is for the screen of
    /// the player who charged it, as the white glow of a bind is (see <see cref="BindBurst"/>).
    /// </summary>
    private const string ViewLightName = "flash (1)";

    /// <summary>
    /// How many bytes the look of the dust of running takes for each dust that runs (see <see cref="LocalLook"/>).
    /// </summary>
    private const int RunLookSize = 5;

    /// <summary>
    /// How long the dust raised for another player stays at most, in seconds, for dust that doesn't end itself.
    /// </summary>
    private const float LongestDust = 3f;

    /// <summary>
    /// How long the dust of running stays after it stopped, in seconds, so that what it raised settles first.
    /// </summary>
    private const float RunDustSettles = 2f;

    /// <summary>
    /// The FSM of the camera that shakes the screen, which a hard landing tells to shake.
    /// </summary>
    private const string CameraShakeFsmName = "CameraShake";

    /// <summary>
    /// Sends the effect info of the dust to the other players, or null before the local hero is watched.
    /// </summary>
    private static Action<byte[]>? _send;

    /// <summary>
    /// The hooks that see the local hero raise dust, which stay for as long as the game runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the hooks were made, or tried to be.
    /// </summary>
    private static bool _hooked;

    /// <summary>
    /// How deep the switching on of dust for another player goes now, while which the screen doesn't shake.
    /// </summary>
    private static int _raisingForOther;

    /// <summary>
    /// The local hero's dust of running that runs now. The hero can have more than one at a time: their own, and the
    /// one that some moves raise.
    /// </summary>
    private static readonly HashSet<RunEffects> HeroRuns = [];

    /// <summary>
    /// Starts watching the local hero raise dust, which may be a new hero or the same one again. This can run while the
    /// hero is still being made, like <see cref="HeroChildEffects.Watch"/>.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    /// <param name="send">Sends the effect info of dust to the other players.</param>
    public static void Watch(HeroController hero, Action<byte[]> send) {
        _send = send;
        HeroRuns.Clear();

        if (_hooked) {
            return;
        }

        _hooked = true;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string without = "that dust will not show to other players";
        Hooks.Add(
            typeof(HeroController).GetMethod(nameof(HeroController.PlaySoftLandingEffect), flags, null, [], null),
            new Action<Action<HeroController>, HeroController>(OnSoftLanding),
            without
        );
        Hooks.Add(
            typeof(HeroController).GetMethod("SpawnSoftLandingPrefab", flags, null, [], null),
            new Action<Action<HeroController>, HeroController>(OnSoftLanding),
            without
        );
        Hooks.Add(
            typeof(HeroController).GetMethod(nameof(HeroController.DoHardLandingEffectNoHit), flags, null, [], null),
            new Action<Action<HeroController>, HeroController>(OnHardLanding),
            without
        );
        Hooks.Add(
            typeof(JumpEffects).GetMethod(
                nameof(JumpEffects.Play),
                flags,
                null,
                [typeof(GameObject), typeof(Vector2), typeof(Vector3)],
                null
            ),
            new Action<Action<JumpEffects, GameObject, Vector2, Vector3>, JumpEffects, GameObject, Vector2, Vector3>(
                OnJumpDust
            ),
            without
        );
        Hooks.Add(
            typeof(RunEffects).GetMethod(
                nameof(RunEffects.StartEffect),
                flags,
                null,
                [typeof(bool), typeof(bool)],
                null
            ),
            new Action<Action<RunEffects, bool, bool>, RunEffects, bool, bool>(OnRunDustStart),
            without
        );
        Hooks.Add(
            typeof(RunEffects).GetMethod(nameof(RunEffects.Stop), flags, null, [], null),
            new Action<Action<RunEffects>, RunEffects>(OnRunDustStop),
            without
        );
        Hooks.Add(
            typeof(DashEffect).GetMethod(nameof(DashEffect.Play), flags, null, [typeof(GameObject)], null),
            new Action<Action<DashEffect, GameObject>, DashEffect, GameObject>(OnBackDashDust),
            without
        );
        Hooks.Add(
            typeof(PlayMakerFSM).GetMethod(nameof(PlayMakerFSM.SendEvent), flags, null, [typeof(string)], null),
            new Action<Action<PlayMakerFSM, string>, PlayMakerFSM, string>(OnSendEvent),
            without
        );
        Hooks.Add(
            typeof(EnviroRegionListener).GetProperty(nameof(EnviroRegionListener.IsSprinting), flags)?.GetGetMethod(true),
            new Func<Func<EnviroRegionListener, bool>, EnviroRegionListener, bool>(OnIsSprinting),
            without
        );
    }

    /// <summary>
    /// Starts watching the states of the local hero that let something out (see <see cref="LettingOut"/>).
    /// </summary>
    public static void WatchStates(HeroController hero) {
        for (var number = 0; number < LettingOut.Length; number++) {
            var (state, index) = FindLetOut(hero, number);
            var spawn = LetOutBy(state.Actions[index])!.Value;
            var known = (byte) number;
            FsmStateActionInjector.Inject(
                state,
                _ => Tell(Kind.LetOut, PlaceOf(spawn.Point, spawn.Offset), known),
                index + 1,
                "Let out"
            );
        }
    }

    /// <summary>
    /// The local hero lands softly, which raises a little dust where they stand.
    /// </summary>
    private static void OnSoftLanding(Action<HeroController> orig, HeroController self) {
        orig(self);
        Tell(Kind.SoftLand, self.transform.position);
    }

    /// <summary>
    /// The local hero lands hard, which raises a lot of dust where they stand.
    /// </summary>
    private static void OnHardLanding(Action<HeroController> orig, HeroController self) {
        orig(self);
        Tell(Kind.HardLand, self.transform.position);
    }

    /// <summary>
    /// Tells the other players of dust or of something let out, with where in the room it is: a character is still on
    /// its way there as the word comes, and dust raised under it hung in the air above the ground.
    /// </summary>
    /// <param name="kind">What it is.</param>
    /// <param name="place">Where it is.</param>
    /// <param name="number">For something let out, the place of its state in <see cref="LettingOut"/>.</param>
    private static void Tell(Kind kind, Vector2 place, byte number = 0) {
        var info = new byte[11];
        info[0] = (byte) kind;
        info[1] = (byte) PlayerData.instance.environmentType;
        info[2] = number;
        BitConverter.GetBytes(place.x).CopyTo(info, 3);
        BitConverter.GetBytes(place.y).CopyTo(info, 7);
        Send(info);
    }

    /// <summary>
    /// A state that lets something out, by its place in <see cref="LettingOut"/>, and which of its actions does.
    /// </summary>
    private static (FsmState State, int Index) FindLetOut(HeroController hero, int number) {
        var (fsm, name) = LettingOut[number];
        var state = hero.gameObject.LocateMyFSM(fsm).GetState(name);
        return (state, Array.FindIndex(state.Actions, action => LetOutBy(action) != null));
    }

    /// <summary>
    /// What an action takes out of the game's pool, what it puts it at and how far from there, or null if it takes
    /// nothing.
    /// </summary>
    private static (FsmGameObject Prefab, FsmGameObject Point, FsmVector3 Offset)? LetOutBy(FsmStateAction action) =>
        action switch {
            SpawnObjectFromGlobalPool spawn => (spawn.gameObject, spawn.spawnPoint, spawn.position),
            SpawnObjectFromGlobalPoolV2 spawn => (spawn.gameObject, spawn.spawnPoint, spawn.position),
            _ => null
        };

    /// <summary>
    /// Where the game puts what comes out at an object, some way from it.
    /// </summary>
    private static Vector3 PlaceOf(FsmGameObject point, FsmVector3 offset) =>
        point.Value.transform.position + (offset.IsNone ? Vector3.zero : offset.Value);

    /// <summary>
    /// The Knight of the local player raises something: he lands with the dust that Hornet lands with, which the mod
    /// that he is of gave him (see <see cref="KnightLook"/>).
    /// </summary>
    /// <param name="prefab">What he raises.</param>
    public static void OnKnightRaises(GameObject prefab) {
        var hero = HeroController.instance;
        if (prefab == hero.softLandingEffectPrefab) {
            Tell(Kind.SoftLand, hero.transform.position);
        } else if (prefab == hero.hardLandingEffectPrefab) {
            Tell(Kind.HardLand, hero.transform.position);
        }
    }

    /// <summary>
    /// The dust of a jump starts, which is the local hero's when they are its owner. What it raises depends on how the
    /// hero moves.
    /// </summary>
    private static void OnJumpDust(
        Action<JumpEffects, GameObject, Vector2, Vector3> orig,
        JumpEffects self,
        GameObject owner,
        Vector2 velocity,
        Vector3 offset
    ) {
        orig(self, owner, velocity, offset);

        if (IsLocalHero(owner)) {
            var info = new byte[10];
            info[0] = (byte) Kind.Jump;
            info[1] = GetGround(owner);
            BitConverter.GetBytes(velocity.x).CopyTo(info, 2);
            BitConverter.GetBytes(velocity.y).CopyTo(info, 6);
            Send(info);
        }
    }

    /// <summary>
    /// Dust of running starts, which is the local hero's when the game starts it as the hero's and it runs with them,
    /// and is said with every update from then on (see <see cref="LocalLook"/>).
    /// </summary>
    private static void OnRunDustStart(
        Action<RunEffects, bool, bool> orig,
        RunEffects self,
        bool isHeroEffect,
        bool isHeroSprintmasterEffect
    ) {
        orig(self, isHeroEffect, isHeroSprintmasterEffect);

        var hero = HeroController.SilentInstance;
        if (isHeroEffect && hero != null && self.transform.IsChildOf(hero.transform)) {
            HeroRuns.Add(self);
        }
    }

    /// <summary>
    /// Dust of running stops, which is no longer said when it was the local hero's.
    /// </summary>
    private static void OnRunDustStop(Action<RunEffects> orig, RunEffects self) {
        HeroRuns.Remove(self);
        orig(self);
    }

    /// <summary>
    /// The dust of a dash back starts, which is the local hero's when they are its owner.
    /// </summary>
    private static void OnBackDashDust(Action<DashEffect, GameObject> orig, DashEffect self, GameObject owner) {
        orig(self, owner);

        if (IsLocalHero(owner)) {
            Send([(byte) Kind.BackDash, 0]);
        }
    }

    /// <summary>
    /// Sends an event to an FSM, except to the one that shakes the screen while dust is raised for another player.
    /// </summary>
    private static void OnSendEvent(Action<PlayMakerFSM, string> orig, PlayMakerFSM self, string eventName) {
        if (_raisingForOther > 0 && self.FsmName == CameraShakeFsmName) {
            return;
        }

        orig(self, eventName);
    }

    /// <summary>
    /// Whether what dust of running reads its ground from says that the one it runs with sprints. For the dust of
    /// another player, that is what the player said; the game would say that they always do.
    /// </summary>
    private static bool OnIsSprinting(Func<EnviroRegionListener, bool> orig, EnviroRegionListener self) {
        return self.TryGetComponent<OtherPlayerGround>(out var ground) ? ground.Sprinting : orig(self);
    }

    /// <summary>
    /// Which of the local hero's dust of running runs now, for the other players: for each, what it is known by, the
    /// ground it runs on and its kind, that of running or that of sprinting; or null while none runs. Dust that ended
    /// without being stopped, as when the room goes, runs no more.
    /// </summary>
    public byte[]? LocalLook() {
        if (HeroRuns.Count == 0) {
            return null;
        }

        HeroRuns.RemoveWhere(run => run == null || !run.isActive || !run.gameObject.activeInHierarchy);
        if (HeroRuns.Count == 0) {
            return null;
        }

        var info = new byte[HeroRuns.Count * RunLookSize];
        var at = 0;
        foreach (var run in HeroRuns) {
            var id = (ushort) run.GetInstanceID();
            info[at] = (byte) id;
            info[at + 1] = (byte) (id >> 8);
            info[at + 2] = GetGround(run.gameObject);
            info[at + 3] = (byte) run.currentRunType;
            info[at + 4] = (byte) (run.isSprintMasterEffectActive ? 1 : 0);
            at += RunLookSize;
        }

        return info;
    }

    /// <summary>
    /// Whether an object is the local hero.
    /// </summary>
    private static bool IsLocalHero(GameObject? gameObject) {
        var hero = HeroController.SilentInstance;
        return hero != null && gameObject == hero.gameObject;
    }

    /// <summary>
    /// What the ground under an object is, by what the game reads for its dust.
    /// </summary>
    private static byte GetGround(GameObject gameObject) {
        var listener = gameObject.GetComponentInParent<EnviroRegionListener>();
        return listener != null
            ? (byte) listener.CurrentEnvironmentType
            : (byte) PlayerData.instance.environmentType;
    }

    /// <summary>
    /// Sends effect info to the other players, if the local hero is watched; what throws here must not stop the game's
    /// own dust.
    /// </summary>
    private static void Send(byte[] info) {
        try {
            _send?.Invoke(info);
        } catch (Exception e) {
            Logger.Warn($"Could not tell other players about dust: {e.Message}");
        }
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: >= 2 } || HeroController.SilentInstance is not { } hero) {
            return;
        }

        var ground = (EnvironmentTypes) effectInfo[1];
        switch ((Kind) effectInfo[0]) {
            case Kind.SoftLand when effectInfo.Length >= 11:
                RaiseAt(hero.softLandingEffectPrefab, playerObject, ground, effectInfo);
                break;
            case Kind.HardLand when effectInfo.Length >= 11:
                RaiseAt(hero.hardLandingEffectPrefab, playerObject, ground, effectInfo);
                break;
            case Kind.LetOut when effectInfo.Length >= 11:
                var (state, index) = FindLetOut(hero, effectInfo[2]);
                RaiseAt(LetOutBy(state.Actions[index])!.Value.Prefab.Value, playerObject, ground, effectInfo);
                break;
            case Kind.Jump when effectInfo.Length >= 10:
                RaiseJump(
                    hero.jumpEffectPrefab != null ? hero.jumpEffectPrefab.gameObject : null,
                    playerObject,
                    ground,
                    new Vector2(BitConverter.ToSingle(effectInfo, 2), BitConverter.ToSingle(effectInfo, 6))
                );
                break;
            case Kind.BackDash:
                RaiseBackDash(hero.backDashPrefab != null ? hero.backDashPrefab.gameObject : null, playerObject);
                break;
        }
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (HeroController.SilentInstance is not { } hero) {
            return;
        }

        if (!playerObject.TryGetComponent<RunDustCopy>(out var copy)) {
            copy = playerObject.AddComponent<RunDustCopy>();
        }

        // What runs no more stops, and what runs starts or keeps running
        List<ushort>? stopped = null;
        foreach (var id in copy.Runs.Keys) {
            if (!RunsIn(info, id)) {
                (stopped ??= []).Add(id);
            }
        }

        if (stopped != null) {
            foreach (var id in stopped) {
                EndRun(copy, id);
            }
        }

        for (var at = 0; at + RunLookSize <= info.Length; at += RunLookSize) {
            KeepRun(
                hero.runEffectPrefab != null ? hero.runEffectPrefab.gameObject : null,
                playerObject,
                copy,
                (EnvironmentTypes) info[at + 2],
                ReadRunId(info, at),
                info[at + 3],
                info[at + 4] != 0
            );
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!playerObject.TryGetComponent<RunDustCopy>(out var copy)) {
            return;
        }

        foreach (var id in new List<ushort>(copy.Runs.Keys)) {
            EndRun(copy, id);
        }
    }

    /// <summary>
    /// What the other player knows a dust of running by, from its place in the look.
    /// </summary>
    private static ushort ReadRunId(byte[] info, int at) {
        return (ushort) (info[at] | info[at + 1] << 8);
    }

    /// <summary>
    /// Whether the look of the dust of running says that the dust that the other player knows by an ID runs.
    /// </summary>
    private static bool RunsIn(byte[] info, ushort id) {
        for (var at = 0; at + RunLookSize <= info.Length; at += RunLookSize) {
            if (ReadRunId(info, at) == id) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Raises the dust of a landing of another player, or what they let out, where it is in their game (see
    /// <see cref="Tell"/>), picked for their ground: the dust reads the ground from the local player's data, which is
    /// theirs for that moment.
    /// </summary>
    private static void RaiseAt(GameObject? prefab, GameObject playerObject, EnvironmentTypes ground, byte[] info) {
        var place = playerObject.transform.position;
        place.x = BitConverter.ToSingle(info, 3);
        place.y = BitConverter.ToSingle(info, 7);
        var dust = MakeDust(prefab, playerObject, place);
        if (dust == null) {
            return;
        }

        if (dust.transform.Find(ViewLightName) is { } light) {
            light.gameObject.SetActive(false);
        }

        var playerData = PlayerData.instance;
        var localGround = playerData.environmentType;
        playerData.environmentType = ground;
        try {
            SwitchOn(dust);
        } finally {
            playerData.environmentType = localGround;
        }

        Object.Destroy(dust, LongestDust);
    }

    /// <summary>
    /// Raises the dust of a jump under another player's character, which follows them as it goes, picked for their
    /// ground.
    /// </summary>
    private static void RaiseJump(
        GameObject? prefab,
        GameObject playerObject,
        EnvironmentTypes ground,
        Vector2 velocity
    ) {
        var dust = MakeDust(prefab, playerObject, playerObject.transform.position);
        if (dust == null || !dust.TryGetComponent<JumpEffects>(out var jump)) {
            DestroyDust(dust);
            return;
        }

        // It reads the ground from what it follows
        var jumpGround = OtherPlayerGround.ForJumps(playerObject.transform);
        jumpGround.Set(ground, false);
        SwitchOn(dust);
        jump.Play(jumpGround.gameObject, velocity, Vector3.zero);
        Object.Destroy(dust, LongestDust);
    }

    /// <summary>
    /// Starts dust of running under another player's character, which runs with them until it stops, or keeps it
    /// running if it runs already. Dust whose ground or kind changed starts anew, as the player's own changed, and so
    /// does dust whose strands of the silkspeed anklets came or went: the game plays them with the hero's own dust of a
    /// sprint while the anklets are on (RunEffects.Update, SprintmasterEffects; the user, 12-17).
    /// </summary>
    private static void KeepRun(
        GameObject? prefab,
        GameObject playerObject,
        RunDustCopy copy,
        EnvironmentTypes ground,
        ushort id,
        byte runType,
        bool strands
    ) {
        var sprinting = runType == 1;
        if (copy.Runs.TryGetValue(id, out var running)) {
            if (running.Dust != null && running.Dust.isActive && running.Ground != null &&
                running.Ground.Is(ground, sprinting) && running.Strands == strands) {
                return;
            }

            EndRun(copy, id);
        }

        var dust = MakeDust(prefab, playerObject, playerObject.transform.position);
        if (dust == null || !dust.TryGetComponent<RunEffects>(out var run)) {
            DestroyDust(dust);
            return;
        }

        // Each runs on a ground of its own, since what they read their kind from is where they run
        var runGround = OtherPlayerGround.Make(playerObject.transform, "Other Player Run Ground");
        runGround.Set(ground, sprinting);
        dust.transform.SetParent(runGround.transform, false);
        dust.transform.localPosition = Vector3.zero;
        SwitchOn(dust);

        // Not the hero's own, which would read the local hero's state and play the sounds of their sprint. Marked as
        // the dust of the anklets' strands where it shows them, which it then neither plays nor stops by itself
        run.StartEffect(false, strands);
        PlayHeroParts(run);
        if (strands) {
            PlayStrands(run);
        }

        copy.Runs[id] = new RunDustCopy.Run { Dust = run, Ground = runGround, Strands = strands };
    }

    /// <summary>
    /// Plays the parts of dust of running that the game plays only for the hero's own, which the copy isn't.
    /// </summary>
    private static void PlayHeroParts(RunEffects run) {
        var runTypes = run.runTypes;
        var runType = (int) run.currentRunType;
        if (runTypes == null || runType < 0 || runType >= runTypes.Length ||
            runTypes[runType]?.AllEffects is not { } heroParts) {
            return;
        }

        foreach (var particles in heroParts) {
            if (particles != null) {
                particles.Play(true);
            }
        }
    }

    /// <summary>
    /// Plays the strands of the silkspeed anklets of dust of running, as the game plays them for the hero's own.
    /// </summary>
    private static void PlayStrands(RunEffects run) {
        var runTypes = run.runTypes;
        var runType = (int) run.currentRunType;
        if (runTypes == null || runType < 0 || runType >= runTypes.Length ||
            runTypes[runType]?.SprintmasterEffects is not { } strands) {
            return;
        }

        foreach (var particles in strands) {
            if (particles != null) {
                particles.Play(true);
            }
        }
    }

    /// <summary>
    /// Stops dust of running of another player's character, which then settles and goes.
    /// </summary>
    private static void EndRun(RunDustCopy copy, ushort id) {
        if (!copy.Runs.Remove(id, out var run)) {
            return;
        }

        if (run.Dust != null) {
            // Stopping lets go of the ground it ran on, so the ground goes alone
            run.Dust.Stop();
            Object.Destroy(run.Dust.gameObject, RunDustSettles);
        }

        if (run.Ground != null) {
            Object.Destroy(run.Ground.gameObject);
        }
    }

    /// <summary>
    /// Raises the dust of a dash back under another player's character, turned the way the game turns it for the hero.
    /// </summary>
    private static void RaiseBackDash(GameObject? prefab, GameObject playerObject) {
        var dust = MakeDust(prefab, playerObject, playerObject.transform.position);
        if (dust == null || !dust.TryGetComponent<DashEffect>(out var dash)) {
            DestroyDust(dust);
            return;
        }

        var scale = playerObject.transform.localScale;
        dust.transform.localScale = new Vector3(-scale.x, scale.y, scale.z);
        SwitchOn(dust);
        dash.Play(playerObject);
        Object.Destroy(dust, LongestDust);
    }

    /// <summary>
    /// Makes dust from the game's own for the character of another player, switched off, at a place, made as every copy
    /// of what a player does is made (see <see cref="HeroCopies.Make(GameObject, Transform, GameObject)"/>: quiet,
    /// playing unseen and dressed as that character), and without what on it makes sound. The noise that creatures hear
    /// it makes, as the other player's own dust makes it in their game (the user, 12-05; see
    /// GamePatcher.OnNoiseCreated). It is made rather than taken from the game's pool, so that nothing goes missing
    /// from the local hero's own dust; its end, which would put it back in the pool, destroys it. The spark of another
    /// player's harpoon striking a wall (see <see cref="HeroHarpoon"/>) and the streak of a hit on another player (see
    /// <see cref="HeroHit"/>) are made this way too.
    /// </summary>
    /// <param name="prefab">The game's own dust.</param>
    /// <param name="playerObject">The character of the player whose dust it is.</param>
    /// <param name="position">Where it goes.</param>
    /// <returns>The dust, or null if there is no such dust.</returns>
    internal static GameObject? MakeDust(GameObject? prefab, GameObject playerObject, Vector3 position) {
        if (prefab == null) {
            return null;
        }

        // Made inside a holder that is switched off, so that nothing on it starts before it is ready
        var holder = new GameObject("Partner Dust Holder");
        holder.SetActive(false);
        var dust = HeroCopies.Make(prefab, holder.transform, playerObject);
        dust.SetActive(false);
        dust.transform.SetParent(null, false);
        Object.Destroy(holder);

        dust.name = prefab.name + " (Other Player)";
        dust.transform.position = position;
        foreach (var audio in dust.GetComponentsInChildren<AudioSource>(true)) {
            audio.mute = true;
        }

        foreach (var sound in dust.GetComponentsInChildren<PlayRandomAudioEvent>(true)) {
            sound.enabled = false;
        }

        return dust;
    }

    /// <summary>
    /// Switches dust raised for another player on, without shaking the screen.
    /// </summary>
    private static void SwitchOn(GameObject dust) {
        _raisingForOther++;
        try {
            dust.SetActive(true);
        } finally {
            _raisingForOther--;
        }
    }

    /// <summary>
    /// Destroys dust that could not be raised.
    /// </summary>
    private static void DestroyDust(GameObject? dust) {
        if (dust != null) {
            Object.Destroy(dust);
        }
    }
}

/// <summary>
/// The ground that dust of another player's character reads, for <see cref="HeroDust"/>: what the player said it is, and
/// whether they sprint. It is a part of the character, so that the dust that follows it reads it, and its listener is
/// never started: started, it would read the ground where it is, and tell everything in the room that the ground changed,
/// which starts the local hero's own dust of running anew.
/// </summary>
internal class OtherPlayerGround : MonoBehaviour {
    /// <summary>
    /// The name of the ground that the dust of jumps reads, of which a character has one.
    /// </summary>
    private const string JumpGroundName = "Other Player Jump Ground";

    /// <summary>
    /// What the dust reads the ground from.
    /// </summary>
    [NonSerialized]
    public EnviroRegionListener? Listener;

    /// <summary>
    /// Whether the player sprints, which dust of running reads for its kind.
    /// </summary>
    [NonSerialized]
    public bool Sprinting;

    /// <summary>
    /// Makes a ground on a character.
    /// </summary>
    public static OtherPlayerGround Make(Transform character, string name) {
        var groundObject = new GameObject(name);
        groundObject.transform.SetParent(character, false);

        var listener = groundObject.AddComponent<EnviroRegionListener>();
        listener.enabled = false;

        var ground = groundObject.AddComponent<OtherPlayerGround>();
        ground.Listener = listener;
        return ground;
    }

    /// <summary>
    /// The ground of a character that the dust of jumps reads, made the first time.
    /// </summary>
    public static OtherPlayerGround ForJumps(Transform character) {
        var existing = character.Find(JumpGroundName);
        if (existing != null && existing.TryGetComponent<OtherPlayerGround>(out var ground)) {
            return ground;
        }

        return Make(character, JumpGroundName);
    }

    /// <summary>
    /// Makes the ground what the player said it is: set on the listener directly, which tells nobody.
    /// </summary>
    public void Set(EnvironmentTypes ground, bool sprinting) {
        Sprinting = sprinting;
        if (Listener != null) {
            Listener.overrideEnvironment = true;
            Listener.overrideEnvironmentType = ground;
        }
    }

    /// <summary>
    /// Whether the ground is the one the player said, with them sprinting or not.
    /// </summary>
    public bool Is(EnvironmentTypes ground, bool sprinting) {
        return Sprinting == sprinting && Listener != null && Listener.overrideEnvironment &&
               Listener.overrideEnvironmentType == ground;
    }
}

/// <summary>
/// The dust of running that runs with another player's character, for <see cref="HeroDust"/>, by what the player knows
/// each by.
/// </summary>
internal class RunDustCopy : MonoBehaviour {
    /// <summary>
    /// One dust of running.
    /// </summary>
    internal class Run {
        /// <summary>
        /// The dust, which the game may destroy when it ends.
        /// </summary>
        public RunEffects? Dust;

        /// <summary>
        /// The ground it runs on.
        /// </summary>
        public OtherPlayerGround? Ground;

        /// <summary>
        /// Whether it shows the strands of the silkspeed anklets.
        /// </summary>
        public bool Strands;
    }

    /// <summary>
    /// The dust that runs, by what the player knows it by.
    /// </summary>
    [NonSerialized]
    public readonly Dictionary<ushort, Run> Runs = new();

    private void OnDestroy() {
        foreach (var run in Runs.Values) {
            if (run.Dust != null) {
                Destroy(run.Dust.gameObject);
            }
        }

        Runs.Clear();
    }
}
