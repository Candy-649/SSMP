using System;
using System.IO;
using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The needle that the hero throws with the harpoon, the thread behind it, the thread drawn to a ring, and the spark of
/// a needle that strikes a wall (USER 10-25: "那个飞针的特效，我这边看队友的样子好像简陋一点"). None of these is the
/// hero's own animation, nor a part that the game only switches on and off where it is (see
/// <see cref="HeroChildEffects"/>): the game puts the needle where the throw ends and leaves it there while the hero
/// dashes to it, plays clips of its own on it and starts its thread, and takes the thread to a ring and the spark from
/// its pool, so the other players saw the hero throw nothing. What the local needle shows and where it is is a look of
/// the player, said with every update of theirs while it shows (see <see cref="ILook"/>); the start of its thread and
/// the spark of its striking a wall go with the change of the look that they come with. A thread to a ring is said once,
/// in the update of the frame it starts in. The other players' games show a copy of the needle on that player's
/// character at that place, play the same clips on it, start the same threads and raise the same spark, without its
/// sound, which is for the player whose needle it is. The noise of the spark that creatures hear is made, as in that
/// player's game (see <see cref="HeroDust.MakeDust"/>).
/// </summary>
internal class HeroHarpoon : AnimationEffect, ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays and shows for every player.
    /// </summary>
    public static readonly HeroHarpoon Instance = new();

    /// <summary>
    /// What a message is about, as it goes over the network.
    /// </summary>
    private enum Kind : byte {
        RingThread,

        // What the ring that the needle struck shows of the hold (see HarpoonRingLook)
        RingLook
    }

    /// <summary>
    /// The name of the hero's harpoon FSM.
    /// </summary>
    private const string FsmName = "Harpoon Dash";

    /// <summary>
    /// The path of the needle under the hero until its first throw. The game puts it back under the hero itself after
    /// each throw, where it is looked for next.
    /// </summary>
    private const string NeedlePath = "Effects/Harpoon Needle";

    /// <summary>
    /// The name of the needle, which its copy has too.
    /// </summary>
    private const string NeedleName = "Harpoon Needle";

    /// <summary>
    /// The variable of the harpoon FSM that holds the needle, wherever the throw left it.
    /// </summary>
    private const string NeedleVariable = "Needle";

    /// <summary>
    /// The name of the needle's thread, under it.
    /// </summary>
    private const string ThreadName = "Thread";

    /// <summary>
    /// The state of the harpoon FSM that throws the thread to a ring.
    /// </summary>
    private const string RingThrowState = "Ring Throw";

    /// <summary>
    /// The variable of the harpoon FSM that holds the thread to a ring.
    /// </summary>
    private const string RingThreadVariable = "Harpoon Thread Ring";

    /// <summary>
    /// The state of the harpoon FSM that takes the thread to a ring from the pool.
    /// </summary>
    private const string RingThreadSpawnState = "Thread?";

    /// <summary>
    /// The state of the harpoon FSM where the needle strikes a wall, which takes the spark from the pool.
    /// </summary>
    private const string WallHitState = "Hit Wall";

    /// <summary>
    /// The clip that the needle plays as it strikes a wall.
    /// </summary>
    private const string WallHitClip = "Harpoon Needle Wall Hit";

    /// <summary>
    /// How far into the clip of a needle striking a wall the first look of it that arrives may be and still raise the
    /// spark, in seconds: when the updates that said it sooner were lost, the spark is lost with them, as the flash of a
    /// slash is with its clip change.
    /// </summary>
    private const float SparkLateBy = 0.3f;

    /// <summary>
    /// How long a spark or a thread to a ring raised for another player stays at most, in seconds.
    /// </summary>
    private const float CopyLasts = 2f;

    /// <summary>
    /// How often to look for a local needle that could not be found, in seconds.
    /// </summary>
    private const float LookAgainEvery = 0.5f;

    /// <summary>
    /// Sends the effect info of a thread to a ring to the other players, or null before the local hero is watched.
    /// </summary>
    private static Action<byte[]>? _send;

    /// <summary>
    /// Whether watching the local needle threw, which is logged once and stops it.
    /// </summary>
    private static bool _failed;

    /// <summary>
    /// When to look again for a local needle that could not be found, in unscaled time.
    /// </summary>
    private static float _lookAgainAt;

    /// <summary>
    /// Whether showing another player's hold of a ring threw, which is logged once.
    /// </summary>
    private static bool _ringLookFailed;

    /// <summary>
    /// The local hero, its needle, the needle's thread and the harpoon FSM.
    /// </summary>
    private static Transform? _hero;
    private static Transform? _needle;
    private static GameObject? _thread;
    private static PlayMakerFSM? _fsm;

    /// <summary>
    /// The animator of the local needle, whose clips <see cref="HeroPartClips"/> tells this.
    /// </summary>
    internal static tk2dSpriteAnimator? LocalAnimator { get; private set; }

    /// <summary>
    /// What the local needle played last: counted round, so that playing the same clip again counts, its clip, where in
    /// it the clip started and at what speed, and when, in game time.
    /// </summary>
    private static byte _playId;
    private static string _clip = "";
    private static float _clipStart;
    private static float _fps;
    private static float _playedAt;

    /// <summary>
    /// How many times the local needle's thread started, counted round, and whether it was on in the last frame.
    /// </summary>
    private static byte _threadId;
    private static bool _threadWasOn;

    /// <summary>
    /// Whether the harpoon FSM threw a thread to a ring in the last frame.
    /// </summary>
    private static bool _wasRingThrow;

    /// <summary>
    /// The game's own spark of a needle striking a wall and thread to a ring, from the local hero's harpoon FSM.
    /// </summary>
    private static GameObject? _sparkPrefab;
    private static GameObject? _ringThreadPrefab;

    /// <summary>
    /// Starts watching the local hero's needle, which may be a new hero or the same one again. This runs while the hero
    /// may still be being made, like <see cref="HeroChildEffects.Watch"/>.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    /// <param name="send">Sends the effect info of a thread to a ring to the other players.</param>
    public static void Watch(HeroController hero, Action<byte[]> send) {
        _send = send;

        _hero = hero.gameObject.transform;
        _fsm = null;
        foreach (var fsm in hero.GetComponents<PlayMakerFSM>()) {
            if (fsm.FsmName == FsmName) {
                _fsm = fsm;
                break;
            }
        }

        if (_fsm == null) {
            Logger.Warn($"The hero has no '{FsmName}' FSM, so its threads to rings don't show to other players");
        }

        _needle = null;
        _thread = null;
        LocalAnimator = null;
        _lookAgainAt = 0f;
        if (!FindNeedle()) {
            // Out in the room as this connected, or not made yet: it is looked for again while watching
            Logger.Info("The hero's harpoon needle isn't under the hero now; it is looked for again");
        } else if (_thread == null || LocalAnimator == null) {
            Logger.Warn("The hero's harpoon needle has no thread or no animator to show to other players");
        }

        HarpoonRingLook.Forget();
        _threadWasOn = false;
        _wasRingThrow = false;

        if (!hero.TryGetComponent<HeroHarpoonWatcher>(out _)) {
            hero.gameObject.AddComponent<HeroHarpoonWatcher>();
        }
    }

    /// <summary>
    /// Finds the local needle, its thread and its animator when they aren't known yet: under the hero, where the game
    /// keeps the needle until a throw lets go of it and puts it back after, or else where the harpoon FSM holds it.
    /// </summary>
    /// <returns>Whether the needle is known.</returns>
    private static bool FindNeedle() {
        if (_needle != null) {
            return true;
        }

        var hero = _hero;
        if (hero == null) {
            return false;
        }

        var needle = hero.Find(NeedlePath);
        if (needle == null) {
            needle = hero.Find(NeedleName);
        }

        if (needle == null && _fsm != null) {
            var held = _fsm.FsmVariables.GetFsmGameObject(NeedleVariable)?.Value;
            if (held != null) {
                needle = held.transform;
            }
        }

        if (needle == null) {
            return false;
        }

        _needle = needle;
        var thread = needle.Find(ThreadName);
        _thread = thread != null ? thread.gameObject : null;
        LocalAnimator = needle.GetComponent<tk2dSpriteAnimator>();
        return true;
    }

    /// <summary>
    /// Whether a transform is the local hero's needle, which the game lets go of into the room where a throw ends: what
    /// strikes from it there is the local player's own.
    /// </summary>
    internal static bool IsLocalNeedle(Transform transform) {
        return _needle != null && transform == _needle;
    }

    /// <summary>
    /// Whether a transform is the local hero's needle or a part of it, wherever the needle is. Its striker is the local
    /// player's own, although the game doesn't count its hits as the hero's: it sets the striker up the first time it
    /// strikes, which is out in the room where a throw ended, away from the hero.
    /// </summary>
    internal static bool IsLocalNeedlePart(Transform transform) {
        return _needle != null && transform.IsChildOf(_needle);
    }

    /// <summary>
    /// Notes a clip that the local needle plays, which goes with the next look of it.
    /// </summary>
    internal static void OnLocalClip(tk2dSpriteAnimationClip clip, float clipStartTime, float overrideFps) {
        _playId++;
        _clip = clip.name ?? "";
        _clipStart = clipStartTime;
        _fps = overrideFps;
        _playedAt = Time.time;
    }

    /// <summary>
    /// Watches the local needle and tells the other players of a thread to a ring, once a frame.
    /// </summary>
    internal static void WatchLocal() {
        if (_send == null || _failed || _hero == null) {
            return;
        }

        try {
            WatchNeedle();
            WatchRingThread();
            if (_fsm != null) {
                HarpoonRingLook.WatchLocal(_fsm, body => _send!(WithKind(Kind.RingLook, body)));
            }
        } catch (Exception e) {
            _failed = true;
            Logger.Error($"Watching the harpoon's needle to show it to other players threw, so it stops:\n{e}");
        }
    }

    /// <summary>
    /// Looks for the local needle while it is not known, and counts the starts of its thread.
    /// </summary>
    private static void WatchNeedle() {
        if (_needle == null) {
            var at = Time.unscaledTime;
            if (at < _lookAgainAt) {
                return;
            }

            _lookAgainAt = at + LookAgainEvery;
            if (!FindNeedle()) {
                return;
            }
        }

        var threadOn = _needle!.gameObject.activeInHierarchy && _thread != null && _thread.activeSelf;
        if (threadOn && !_threadWasOn) {
            _threadId++;
        }

        _threadWasOn = threadOn;
    }

    /// <inheritdoc/>
    public byte[]? LocalLook() {
        if (_failed || _hero == null || _needle == null || !_needle.gameObject.activeInHierarchy) {
            return null;
        }

        try {
            ReadPlace(out var attached, out var position, out var scale, out var angle);
            return WriteNeedle(attached, position, scale, angle, _thread != null && _thread.activeSelf);
        } catch (Exception e) {
            _failed = true;
            Logger.Error($"Watching the harpoon's needle to show it to other players threw, so it stops:\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Where the local needle is: within the hero while it hangs on the hero, which the game has it do until the throw
    /// lets go of it, or else in the room, with its height above the hero.
    /// </summary>
    private static void ReadPlace(out bool attached, out Vector3 position, out Vector2 scale, out float angle) {
        var hero = _hero!;
        var needle = _needle!;
        attached = needle.parent != null && needle.IsChildOf(hero);
        if (attached) {
            position = hero.InverseTransformPoint(needle.position);
            var heroScale = hero.lossyScale;
            var needleScale = needle.lossyScale;
            scale = new Vector2(Ratio(needleScale.x, heroScale.x), Ratio(needleScale.y, heroScale.y));
            angle = needle.eulerAngles.z - hero.eulerAngles.z;
            return;
        }

        var place = needle.position;
        position = new Vector3(place.x, place.y, place.z - hero.position.z);
        scale = needle.lossyScale;
        angle = needle.eulerAngles.z;
    }

    /// <summary>
    /// Tells the other players of a thread to a ring as the harpoon FSM throws it, once, in the update of that frame.
    /// </summary>
    private static void WatchRingThread() {
        if (_fsm == null) {
            return;
        }

        var ringThrow = _fsm.ActiveStateName == RingThrowState;
        if (ringThrow && !_wasRingThrow) {
            var ring = _fsm.FsmVariables.GetFsmGameObject(RingThreadVariable)?.Value;
            if (ring != null) {
                var place = ring.transform.position;
                _send!(WriteRingThread(
                    new Vector3(place.x, place.y, place.z - _hero!.position.z),
                    ring.transform.eulerAngles.z
                ));
            }
        }

        _wasRingThrow = ringThrow;
    }

    /// <summary>
    /// Writes what the local needle shows to its look.
    /// </summary>
    private static byte[] WriteNeedle(
        bool attached,
        Vector3 position,
        Vector2 scale,
        float angle,
        bool threadOn
    ) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) ((attached ? 1 : 0) | (threadOn ? 2 : 0)));
        writer.Write(position.x);
        writer.Write(position.y);
        writer.Write(position.z);
        writer.Write(scale.x);
        writer.Write(scale.y);
        writer.Write(angle);
        writer.Write(_playId);
        writer.Write(_clip);
        // How far into the clip the needle is now, so that a clip first heard late starts there
        writer.Write(_clipStart + Mathf.Max(0f, Time.time - _playedAt));
        writer.Write(_fps);
        writer.Write(_threadId);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Effect info of a kind, with what is said of it after.
    /// </summary>
    private static byte[] WithKind(Kind kind, byte[] body) {
        var info = new byte[body.Length + 1];
        info[0] = (byte) kind;
        body.CopyTo(info, 1);
        return info;
    }

    /// <summary>
    /// Writes a thread to a ring that the local hero threw to effect info: where it is in the room, with its height
    /// above the hero, and how it is turned.
    /// </summary>
    private static byte[] WriteRingThread(Vector3 position, float angle) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) Kind.RingThread);
        writer.Write(position.x);
        writer.Write(position.y);
        writer.Write(position.z);
        writer.Write(angle);
        writer.Flush();
        return stream.ToArray();
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo == null || effectInfo.Length == 0) {
            return;
        }

        try {
            using var reader = new BinaryReader(new MemoryStream(effectInfo));
            switch ((Kind) reader.ReadByte()) {
                case Kind.RingThread:
                    PlayRingThread(playerObject, reader);
                    break;
                case Kind.RingLook:
                    try {
                        HarpoonRingLook.Play(reader);
                    } catch (Exception e) when (e is not IOException) {
                        if (!_ringLookFailed) {
                            _ringLookFailed = true;
                            Logger.Warn($"Could not show another player's hold of a ring: {e}");
                        }
                    }

                    break;
            }
        } catch (IOException) {
            // A message cut short
        }
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        try {
            using var reader = new BinaryReader(new MemoryStream(info));
            ShowNeedle(playerObject, reader);
        } catch (IOException) {
            // A look cut short
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        Heard(playerObject).Heard = true;
        var copy = NeedleCopy(playerObject, false);
        if (copy != null) {
            copy.Hide();
        }
    }

    /// <summary>
    /// What was heard of the needle of another player, on their character, made the first time.
    /// </summary>
    private static HeroHarpoonHeard Heard(GameObject playerObject) {
        if (!playerObject.TryGetComponent<HeroHarpoonHeard>(out var heard)) {
            heard = playerObject.AddComponent<HeroHarpoonHeard>();
        }

        return heard;
    }

    /// <summary>
    /// Shows on the character of another player what their needle shows. The spark of a needle striking a wall and the
    /// start of the thread come with a change of the look between two updates of theirs heard here: not for a needle
    /// that was stuck, or whose thread was drawn, before the first update of theirs that was heard.
    /// </summary>
    private static void ShowNeedle(GameObject playerObject, BinaryReader reader) {
        var flags = reader.ReadByte();
        var attached = (flags & 1) != 0;
        var threadOn = (flags & 2) != 0;
        var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var scale = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var angle = reader.ReadSingle();
        var playId = reader.ReadByte();
        var clipName = reader.ReadString();
        var clipTime = reader.ReadSingle();
        var fps = reader.ReadSingle();
        var threadId = reader.ReadByte();

        var heard = Heard(playerObject);
        var changed = heard.Heard;
        heard.Heard = true;

        var copy = NeedleCopy(playerObject, true);
        if (copy == null) {
            return;
        }

        copy.Attached = attached;
        copy.Position = position;
        copy.Scale = scale;
        copy.Angle = angle;
        if (!copy.gameObject.activeSelf) {
            copy.gameObject.SetActive(true);
        }

        copy.Pin();

        if (playId != copy.PlayId) {
            copy.PlayId = playId;
            if (PlayClip(copy, clipName, clipTime, fps) && changed && clipName == WallHitClip &&
                clipTime <= SparkLateBy) {
                RaiseSpark(copy.transform.position);
            }
        }

        if (threadId != copy.ThreadId) {
            copy.ThreadId = threadId;
            if (changed && threadOn && copy.Thread != null) {
                // Its own end switches it off again, as on the local hero
                copy.Thread.SetActive(false);
                copy.Thread.SetActive(true);
            }
        }
    }

    /// <summary>
    /// Plays a clip of the needle on its copy, from where the other player's needle is in it.
    /// </summary>
    /// <returns>Whether the clip was started.</returns>
    private static bool PlayClip(HeroHarpoonNeedleCopy copy, string clipName, float clipTime, float fps) {
        if (clipName.Length == 0 || !copy.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
            return false;
        }

        var clip = animator.GetClipByName(clipName);
        if (clip == null) {
            Logger.Warn($"The harpoon's needle has no clip '{clipName}' to play for another player");
            return false;
        }

        animator.Play(clip, clipTime, fps);
        return true;
    }

    /// <summary>
    /// The copy of the needle on the character of another player, made from the local hero's needle when there is none
    /// yet. It goes with the copies of the hero's parts, which go when the character is used for someone else.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    /// <param name="make">Whether to make it when there is none.</param>
    private static HeroHarpoonNeedleCopy? NeedleCopy(GameObject playerObject, bool make) {
        var effects = playerObject.transform.Find("Effects");
        var holder = effects != null ? effects : playerObject.transform;
        var existing = holder.Find(NeedleName);
        if (existing != null) {
            return existing.GetComponent<HeroHarpoonNeedleCopy>();
        }

        if (!make || _needle == null) {
            return null;
        }

        // Made inside a holder that is switched off, so that nothing on it starts before it is ready
        var copyHolder = new GameObject("Harpoon Needle Holder");
        copyHolder.SetActive(false);
        try {
            var copyObject = Object.Instantiate(
                HeroCopies.CleanOriginal(_needle.gameObject), copyHolder.transform, false
            );
            copyObject.name = NeedleName;
            copyObject.SetActive(false);

            // In what the other player wears, rather than in what the local player wears (see HeroCopies)
            HeroCopies.DressCopy(playerObject, copyObject);

            // What could strike anything in the room goes: the needle's striker, which the game switches on as the
            // needle strikes what sends it back
            foreach (var damager in copyObject.GetComponentsInChildren<DamageEnemies>(true)) {
                if (damager.gameObject == copyObject) {
                    damager.enabled = false;
                    continue;
                }

                damager.gameObject.SetActive(false);
                Object.Destroy(damager.gameObject);
            }

            foreach (var collider in copyObject.GetComponentsInChildren<Collider2D>(true)) {
                collider.enabled = false;
            }

            // The clips come from the other player; the default clip at its first start would play over the first
            if (copyObject.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
                animator.playAutomatically = false;
            }

            var copy = copyObject.AddComponent<HeroHarpoonNeedleCopy>();
            copy.Character = playerObject.transform;
            var thread = copyObject.transform.Find(ThreadName);
            if (thread != null) {
                thread.gameObject.SetActive(false);
                copy.Thread = thread.gameObject;
            }

            copyObject.transform.SetParent(holder, false);
            return copy;
        } finally {
            Object.Destroy(copyHolder);
        }
    }

    /// <summary>
    /// Raises the game's spark of a needle striking a wall, for another player's needle.
    /// </summary>
    private static void RaiseSpark(Vector3 position) {
        if (_sparkPrefab == null) {
            _sparkPrefab = PoolPrefab(WallHitState);
        }

        var spark = HeroDust.MakeDust(_sparkPrefab, position);
        if (spark == null) {
            return;
        }

        spark.SetActive(true);
        Object.Destroy(spark, CopyLasts);
    }

    /// <summary>
    /// Draws the thread of another player to a ring, as the game draws the local hero's.
    /// </summary>
    private static void PlayRingThread(GameObject playerObject, BinaryReader reader) {
        var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var angle = reader.ReadSingle();

        if (_ringThreadPrefab == null) {
            _ringThreadPrefab = PoolPrefab(RingThreadSpawnState);
        }

        if (_ringThreadPrefab == null) {
            return;
        }

        var place = new Vector3(position.x, position.y, playerObject.transform.position.z + position.z);
        var ring = HeroCopies.Make(_ringThreadPrefab, playerObject, place, Quaternion.Euler(0f, 0f, angle));
        ring.SetActive(true);
        EffectUtils.SafelyRemoveAutoRecycle(ring);

        // As the game does as it throws the thread: what is under it switches on, and the thread plays and ends itself
        foreach (Transform child in ring.transform) {
            child.gameObject.SetActive(true);
        }

        Object.Destroy(ring, CopyLasts);
    }

    /// <summary>
    /// The game's own object that a state of the local hero's harpoon FSM takes from the pool, or null.
    /// </summary>
    private static GameObject? PoolPrefab(string stateName) {
        if (_fsm == null) {
            return null;
        }

        try {
            return _fsm.GetFirstAction<SpawnObjectFromGlobalPool>(stateName).gameObject.Value;
        } catch (ArgumentException) {
            return null;
        }
    }

    /// <summary>
    /// Hides the needle on the character of another player, for a character that leaves the room, and forgets what was
    /// heard of it: it may come back, or be used for another player.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    public static void Reset(GameObject playerObject) {
        var copy = NeedleCopy(playerObject, false);
        if (copy != null) {
            copy.Hide();
            copy.PlayId = -1;
            copy.ThreadId = -1;
        }

        if (playerObject.TryGetComponent<HeroHarpoonHeard>(out var heard)) {
            heard.Heard = false;
        }
    }

    /// <summary>
    /// The ratio of two scales, or the first one if the second is too small to divide by.
    /// </summary>
    internal static float Ratio(float value, float of) {
        return Mathf.Abs(of) < 0.0001f ? value : value / of;
    }
}

/// <summary>
/// Watches the local hero's needle once a frame, for <see cref="HeroHarpoon"/>.
/// </summary>
internal class HeroHarpoonWatcher : MonoBehaviour {
    private void LateUpdate() {
        HeroHarpoon.WatchLocal();
    }
}

/// <summary>
/// The copy of another player's needle, kept where their needle is: within their character while it hangs on them,
/// or at its place in the room once the throw let go of it.
/// </summary>
internal class HeroHarpoonNeedleCopy : MonoBehaviour {
    /// <summary>
    /// The character of the player whose needle it is.
    /// </summary>
    [NonSerialized]
    public Transform? Character;

    /// <summary>
    /// The copy of the needle's thread.
    /// </summary>
    [NonSerialized]
    public GameObject? Thread;

    /// <summary>
    /// Whether the needle hangs on the character, and where it is: within the character then, or else in the room,
    /// with its height above the character; its scale, within the character or in the room; and how it is turned.
    /// </summary>
    [NonSerialized]
    public bool Attached;

    [NonSerialized]
    public Vector3 Position;

    [NonSerialized]
    public Vector2 Scale = Vector2.one;

    [NonSerialized]
    public float Angle;

    /// <summary>
    /// The last clip and thread of the other player's needle that this played, or -1 for none.
    /// </summary>
    [NonSerialized]
    public int PlayId = -1;

    [NonSerialized]
    public int ThreadId = -1;

    private void LateUpdate() {
        Pin();
    }

    /// <summary>
    /// Puts the copy where the other player's needle is.
    /// </summary>
    public void Pin() {
        if (Character == null) {
            return;
        }

        Vector3 world;
        Vector2 worldScale;
        float worldAngle;
        if (Attached) {
            world = Character.TransformPoint(Position);
            var characterScale = Character.lossyScale;
            worldScale = new Vector2(Scale.x * characterScale.x, Scale.y * characterScale.y);
            worldAngle = Character.eulerAngles.z + Angle;
        } else {
            world = new Vector3(Position.x, Position.y, Character.position.z + Position.z);
            worldScale = Scale;
            worldAngle = Angle;
        }

        transform.position = world;
        transform.rotation = Quaternion.Euler(0f, 0f, worldAngle);
        var parent = transform.parent;
        var parentScale = parent != null ? parent.lossyScale : Vector3.one;
        transform.localScale = new Vector3(
            HeroHarpoon.Ratio(worldScale.x, parentScale.x),
            HeroHarpoon.Ratio(worldScale.y, parentScale.y),
            transform.localScale.z
        );
    }

    /// <summary>
    /// Hides the copy and its thread.
    /// </summary>
    public void Hide() {
        if (Thread != null) {
            Thread.SetActive(false);
        }

        if (gameObject.activeSelf) {
            gameObject.SetActive(false);
        }
    }
}

/// <summary>
/// What was heard of another player's needle, on their character.
/// </summary>
internal class HeroHarpoonHeard : MonoBehaviour {
    /// <summary>
    /// Whether an update of theirs was heard that said what their needle shows, or that it shows nothing: a change of
    /// the look after it brings the spark of a needle striking a wall and the start of its thread.
    /// </summary>
    [NonSerialized]
    public bool Heard;
}
