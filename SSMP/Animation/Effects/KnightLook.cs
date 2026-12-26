using System;
using System.Collections.Generic;
using System.IO;
using HutongGames.PlayMaker.Actions;
using SSMP.Hooks;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// The Knight of a player who plays him with KnightInSilksong, as the others see him. That mod has him as a hero of his
/// own beside the switched-off Hornet, whose clips and parts are all that the others hear of a player, so they saw her
/// stand still and slide about in his place. As long as a player plays him, each update of theirs says what is drawn of
/// him now: what his body plays, and each picture, each particle system and each lasting sound that is out, of him or
/// of a thing that he let out into the room (see <see cref="KnightPieces"/>), with where it is and what it plays. The
/// games of the others show just that on the character of the player, by pictures alone (see
/// <see cref="KnightShown"/>), so that every move of his is seen without any of them being known here; nothing of it
/// touches anything there. What sounds once is said apart (see <see cref="KnightSounds"/>). A game without the mod has
/// nothing to draw him with and shows Hornet, as does one whose version of it has other pieces.
/// </summary>
internal class KnightLook : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly KnightLook Instance = new();

    /// <summary>
    /// What a shader of the game lets a picture flash up with: how strongly, and in which colour.
    /// </summary>
    internal static readonly int FlashAmountId = Shader.PropertyToID("_FlashAmount"),
        FlashColourId = Shader.PropertyToID("_FlashColor");

    /// <summary>
    /// What a material multiplies its picture with.
    /// </summary>
    internal static readonly int TintId = Shader.PropertyToID("_Color");

    /// <summary>
    /// What is said of his body beside the clip that it plays.
    /// </summary>
    [Flags]
    internal enum BodySays : byte {
        IsDrawn = 1,
        Flashes = 2,
        HasColour = 4
    }

    /// <summary>
    /// What is said of a piece, in the bits above its place among all pieces.
    /// </summary>
    [Flags]
    internal enum PieceSays : ushort {
        /// <summary>
        /// All bits of the place.
        /// </summary>
        Place = 0x0FFF,

        /// <summary>
        /// It is in the room, and doesn't go along with him.
        /// </summary>
        InTheRoom = 0x1000,

        /// <summary>
        /// It is elsewhere than the mod made it, or of another size, or turned another way.
        /// </summary>
        IsMoved = 0x2000,

        /// <summary>
        /// It has another colour than the mod gave it.
        /// </summary>
        HasColour = 0x4000,

        /// <summary>
        /// It is of a thing that he let out, which has a number, as he can let out several of one.
        /// </summary>
        IsOfAThing = 0x8000
    }

    /// <summary>
    /// The number of a clip that says that none plays.
    /// </summary>
    internal const byte NoClip = byte.MaxValue;

    /// <summary>
    /// The hooks that see him let out things, which stay for as long as the game runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the Knight of the local player is watched for.
    /// </summary>
    private static bool _watching;

    /// <summary>
    /// The Knight of the local player, or null while they play Hornet.
    /// </summary>
    private static LocalThing? _knight;

    /// <summary>
    /// The things that he let out and that are there still.
    /// </summary>
    private static readonly List<LocalThing> Things = [];

    /// <summary>
    /// The pieces of him and of the things that play clips, by what plays them.
    /// </summary>
    private static readonly Dictionary<tk2dSpriteAnimator, LocalPiece> Playing = new();

    /// <summary>
    /// The number of the last thing that he let out, counted round, past the 0 that is the Knight himself.
    /// </summary>
    private static ushort _lastNumber;

    /// <summary>
    /// The other sets of pieces that players here were heard to play him from (see <see cref="KnightPieces.Edition"/>).
    /// </summary>
    private static readonly HashSet<uint> OtherEditions = [];

    /// <summary>
    /// What is set on one renderer alone.
    /// </summary>
    private static MaterialPropertyBlock? _block;

    /// <summary>
    /// Starts watching for the Knight of the local player, once, in a game that runs the mod.
    /// </summary>
    public static void Watch() {
        if (LocalKnight.ControllerType == null || _watching) {
            return;
        }

        _watching = true;
        EventHooks.SpriteAnimatorWarpClipToLocalTime += OnClipStart;
        Hooks.Add(
            typeof(CreateObject), nameof(CreateObject.OnEnter),
            new Action<Action<CreateObject>, CreateObject>(OnCreateObject)
        );
    }

    /// <summary>
    /// Whether the character of another player shows the Knight now.
    /// </summary>
    public static bool Shows(GameObject? playerObject) {
        return playerObject != null && playerObject.TryGetComponent<KnightShown>(out var shown) && shown.IsOn;
    }

    /// <summary>
    /// Called as an animator starts a clip: counts it for the piece that plays it.
    /// </summary>
    private static void OnClipStart(tk2dSpriteAnimator animator, tk2dSpriteAnimationClip clip, float time) {
        if (Playing.TryGetValue(animator, out var piece)) {
            piece.Starts++;
        }
    }

    /// <summary>
    /// Called as a state machine makes an object of its own, which may be the Knight's, like the waves of his scream.
    /// </summary>
    private static void OnCreateObject(Action<CreateObject> orig, CreateObject self) {
        orig(self);
        if (self.storeObject.Value is { } made && self.gameObject.Value is { } original) {
            OnSpawn(original, made);
        }
    }

    /// <summary>
    /// Called as the game lets out a thing, from its pool or not: one of the Knight's is said with him for as long as
    /// it is there.
    /// </summary>
    /// <param name="original">What the thing is made of.</param>
    /// <param name="thing">The thing.</param>
    public static void OnSpawn(GameObject original, GameObject thing) {
        if (LocalKnight.Body == null) {
            return;
        }

        // The mod gave him Hornet's own dust of a landing
        HeroDust.OnKnightRaises(original);
        KnightSounds.OnSpawn(original, thing);

        // The pool can hand out one that is still out
        Forget(Things.Find(known => known.Object == thing));
        var let = new LocalThing(thing, original);
        if (let.Pieces.Count > 0) {
            _lastNumber = _lastNumber == ushort.MaxValue ? (ushort) 1 : (ushort) (_lastNumber + 1);
            let.Number = _lastNumber;
            Things.Add(let);
        }
    }

    /// <summary>
    /// Whether an object is the Knight of the local player, or a thing that he let out.
    /// </summary>
    public static bool IsHis(GameObject thing) {
        return thing == LocalKnight.Body || Things.Exists(known => known.Object == thing);
    }

    /// <summary>
    /// Whether something is a part of the Knight of the local player, or of a thing that he let out, like a fireball.
    /// </summary>
    public static bool IsOfHim(Transform part) {
        return LocalKnight.Body is { } knight && part.IsChildOf(knight.transform) ||
               Things.Exists(known => known.Object != null && part.IsChildOf(known.Object.transform));
    }

    /// <summary>
    /// Stops saying a thing.
    /// </summary>
    private static void Forget(LocalThing? thing) {
        if (thing == null) {
            return;
        }

        Things.Remove(thing);
        foreach (var piece in thing.Pieces) {
            if (piece.Animator is { } animator) {
                Playing.Remove(animator);
            }
        }
    }

    /// <inheritdoc/>
    public byte[]? LocalLook() {
        if (LocalKnight.Body is not { } body) {
            for (var i = Things.Count - 1; i >= 0; i--) {
                Forget(Things[i]);
            }

            return null;
        }

        if (_knight?.Object != body) {
            Forget(_knight);
            _knight = new LocalThing(body, KnightPieces.KnightOriginal);
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(KnightPieces.Edition);
        WriteBody(writer, _knight.Pieces[0]);
        for (var i = 1; i < _knight.Pieces.Count; i++) {
            WritePiece(writer, _knight.Pieces[i], 0, body.transform);
        }

        for (var i = Things.Count - 1; i >= 0; i--) {
            var thing = Things[i];
            if (thing.Object == null || !thing.Object.activeInHierarchy) {
                Forget(thing);
                continue;
            }

            foreach (var piece in thing.Pieces) {
                WritePiece(writer, piece, thing.Number, body.transform);
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Says his body: whether it is drawn, the clip that it plays, a flash of it, and its colour.
    /// </summary>
    private static void WriteBody(BinaryWriter writer, LocalPiece body) {
        _block ??= new MaterialPropertyBlock();
        var renderer = body.Renderer!;
        renderer.GetPropertyBlock(_block);
        var flash = _block.isEmpty ? 0f : _block.GetFloat(FlashAmountId);
        var colour = ColourOf(renderer);

        var says = renderer.enabled && !renderer.forceRenderingOff ? BodySays.IsDrawn : 0;
        says |= flash > 0f ? BodySays.Flashes : 0;
        says |= colour.Equals(body.AsMade.Colour) ? 0 : BodySays.HasColour;
        writer.Write((byte) says);
        WriteClip(writer, body);
        if ((says & BodySays.Flashes) != 0) {
            var flashColour = _block.GetColor(FlashColourId);
            flashColour.a = flash;
            WriteColour(writer, flashColour);
        }

        if ((says & BodySays.HasColour) != 0) {
            WriteColour(writer, colour);
        }
    }

    /// <summary>
    /// Says a piece, if it is out now. A sound is heard from where he is, so nothing is said of its place.
    /// </summary>
    private static void WritePiece(BinaryWriter writer, LocalPiece piece, ushort number, Transform knight) {
        if (!piece.IsOut(out var strength)) {
            return;
        }

        var says = (PieceSays) piece.Place;
        says |= number == 0 ? 0 : PieceSays.IsOfAThing;
        PiecePlace at = default;
        Color32 colour = default;
        if (piece.Renderer is { } renderer) {
            var goesAlong = renderer.transform.IsChildOf(knight);
            at = PiecePlace.Of(renderer.transform, goesAlong ? knight : null);
            colour = ColourOf(renderer);
            says |= goesAlong ? 0 : PieceSays.InTheRoom;
            says |= goesAlong && number == 0 && at.IsAbout(piece.AsMade.At) ? 0 : PieceSays.IsMoved;
            says |= colour.Equals(piece.AsMade.Colour) ? 0 : PieceSays.HasColour;
        }

        writer.Write((ushort) says);
        if (number != 0) {
            writer.Write(number);
        }

        if (piece.Animator is not null) {
            WriteClip(writer, piece);
        } else if (piece.Particles is not null || piece.Sound is not null) {
            writer.Write(piece.Starts);
            writer.Write(Mathf.FloatToHalf(strength));
        }

        if ((says & PieceSays.IsMoved) != 0) {
            at.Write(writer);
        }

        if ((says & PieceSays.HasColour) != 0) {
            WriteColour(writer, colour);
        }
    }

    /// <summary>
    /// Says what a piece plays: how many clips it started so far, counted round, the clip by its number in the library
    /// that the piece plays from, and the frame that it is at.
    /// </summary>
    private static void WriteClip(BinaryWriter writer, LocalPiece piece) {
        var animator = piece.Animator!;
        var clip = animator.CurrentClip == null ? -1 : Array.IndexOf(animator.Library.clips, animator.CurrentClip);
        writer.Write(piece.Starts);
        writer.Write(clip < 0 ? NoClip : (byte) clip);
        writer.Write(clip < 0 ? (byte) 0 : (byte) animator.CurrentFrame);
    }

    /// <summary>
    /// Writes a colour.
    /// </summary>
    private static void WriteColour(BinaryWriter writer, Color32 colour) {
        writer.Write(colour.r);
        writer.Write(colour.g);
        writer.Write(colour.b);
        writer.Write(colour.a);
    }

    /// <summary>
    /// Reads a colour.
    /// </summary>
    internal static Color32 ReadColour(BinaryReader reader) {
        return new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (KnightPieces.Originals == null) {
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(info));
        var edition = reader.ReadUInt32();
        if (edition == KnightPieces.Edition) {
            playerObject.AddComponentIfNotPresent<KnightShown>().Show(reader);
        } else if (OtherEditions.Add(edition)) {
            Logger.Info($"[Looks] The Knight of a player is of the pieces {edition:x8}, not {KnightPieces.Edition:x8}");
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "A teammate plays the Knight with another version of KnightInSilksong than yours, so you see Hornet.",
                "队友的小骑士 mod 和你的不是同一个版本，所以你看到的是大黄蜂。"
            ));
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (playerObject.TryGetComponent<KnightShown>(out var shown) && shown.IsOn) {
            shown.End();
        }
    }

    /// <summary>
    /// The colour that a picture is drawn in: its own, times what its material multiplies it with, which is what many
    /// of the Knight's glows fade in and out by. White for particles, which have their own each.
    /// </summary>
    private static Color32 ColourOf(Renderer renderer) {
        return renderer switch {
            SpriteRenderer picture => picture.color * TintOf(renderer),
            MeshRenderer when renderer.TryGetComponent<tk2dBaseSprite>(out var sprite) =>
                sprite.color * TintOf(renderer),
            _ => Color.white
        };
    }

    /// <summary>
    /// What the material of a picture multiplies it with.
    /// </summary>
    internal static Color TintOf(Renderer renderer) {
        var material = renderer.sharedMaterial;
        return material != null && material.HasProperty(TintId) ? material.GetColor(TintId) : Color.white;
    }

    /// <summary>
    /// How a piece is as the mod made it.
    /// </summary>
    internal readonly struct PieceAsMade(Renderer original, Transform? under) {
        /// <summary>
        /// Where it is from the thing that it is of.
        /// </summary>
        public readonly PiecePlace At = PiecePlace.Of(original.transform, under);

        /// <summary>
        /// Its colour.
        /// </summary>
        public readonly Color32 Colour = ColourOf(original);
    }

    /// <summary>
    /// The Knight of the local player, or a thing that he let out.
    /// </summary>
    private sealed class LocalThing {
        /// <summary>
        /// The object.
        /// </summary>
        public readonly GameObject Object;

        /// <summary>
        /// Its number among the things that he let out, counted round, or 0 for the Knight.
        /// </summary>
        public ushort Number;

        /// <summary>
        /// Its pieces.
        /// </summary>
        public readonly List<LocalPiece> Pieces = [];

        public LocalThing(GameObject thing, GameObject original) {
            Object = thing;
            foreach (var (place, part) in KnightPieces.Of(thing, original)) {
                var piece = new LocalPiece((ushort) place, part, original.transform);
                Pieces.Add(piece);
                if (piece.Animator is { } animator) {
                    Playing[animator] = piece;
                }
            }
        }
    }

    /// <summary>
    /// A piece of the local player's Knight, or of a thing that he let out.
    /// </summary>
    private sealed class LocalPiece {
        /// <summary>
        /// Its place among all pieces.
        /// </summary>
        public readonly ushort Place;

        /// <summary>
        /// What draws it, or null for a sound.
        /// </summary>
        public readonly Renderer? Renderer;

        /// <summary>
        /// What plays its clips, or null for one without any.
        /// </summary>
        public readonly tk2dSpriteAnimator? Animator;

        /// <summary>
        /// Its particles, or null for one without any.
        /// </summary>
        public readonly ParticleSystem? Particles;

        /// <summary>
        /// The sound, or null for one that is drawn.
        /// </summary>
        public readonly AudioSource? Sound;

        /// <summary>
        /// How it was made, for one that is drawn.
        /// </summary>
        public readonly PieceAsMade AsMade;

        /// <summary>
        /// How many clips it started so far, or how many times its particles or its sound started, counted round.
        /// </summary>
        public byte Starts;

        /// <summary>
        /// How far in its particles or its sound were as it was last asked.
        /// </summary>
        private float _time;

        public LocalPiece(ushort place, Component part, Transform original) {
            Place = place;
            if (part is AudioSource sound) {
                Sound = sound;
                return;
            }

            Renderer = (Renderer) part;
            var asMade = (Renderer) KnightPieces.Originals![place];
            AsMade = new PieceAsMade(asMade, original);
            Animator = asMade.GetComponent<tk2dSpriteAnimator>() ? part.GetComponent<tk2dSpriteAnimator>() : null;
            Particles = asMade.GetComponent<ParticleSystem>() ? part.GetComponent<ParticleSystem>() : null;
        }

        /// <summary>
        /// Whether it is out now: a picture that is drawn, particles that give off, or a sound that plays. Particles
        /// that come once are out until the last of them is gone, as they give off for a moment alone, whose word can
        /// get lost.
        /// </summary>
        /// <param name="strength">How many particles it gives off in a second, for one that gives off steadily, or how
        /// loud it sounds.</param>
        public bool IsOut(out float strength) {
            strength = 0f;
            if (Sound is not null) {
                if (Sound == null || !Sound.isPlaying) {
                    return false;
                }

                CountStart(Sound.loop, Sound.time);
                strength = Sound.volume;
                return true;
            }

            if (Renderer == null || !Renderer.enabled || Renderer.forceRenderingOff ||
                !Renderer.gameObject.activeInHierarchy) {
                return false;
            }

            if (Particles is not { } particles) {
                return true;
            }

            var goesRound = particles.main.loop;
            CountStart(goesRound, particles.time);
            var emission = particles.emission;
            strength = emission.rateOverTimeMultiplier;
            return emission.enabled && (goesRound ? particles.isEmitting : particles.IsAlive(false)) &&
                   (strength > 0f || emission.rateOverDistanceMultiplier > 0f || emission.burstCount > 0);
        }

        /// <summary>
        /// Counts a start of what doesn't go round once it is less far in than before.
        /// </summary>
        private void CountStart(bool goesRound, float time) {
            if (!goesRound && time < _time) {
                Starts++;
            }

            _time = time;
        }
    }
}

/// <summary>
/// Where a piece of the Knight is (see <see cref="KnightLook"/>): from him, for one that goes along with him, or in the
/// room.
/// </summary>
internal readonly struct PiecePlace {
    /// <summary>
    /// How far two places are apart at most that count as one, in units or as a part of the size, and in degrees.
    /// </summary>
    private const float AboutUnits = 0.005f, AboutDegrees = 0.5f;

    /// <summary>
    /// The place.
    /// </summary>
    public readonly Vector3 At;

    /// <summary>
    /// The size.
    /// </summary>
    public readonly Vector2 Size;

    /// <summary>
    /// How it is turned: what gives off particles faces into the room as often as not.
    /// </summary>
    public readonly Quaternion Turn;

    private PiecePlace(Vector3 at, Vector2 size, Quaternion turn) {
        At = at;
        Size = size;
        Turn = turn;
    }

    /// <summary>
    /// Where a piece is from what it goes along with, or in the room for null.
    /// </summary>
    public static PiecePlace Of(Transform piece, Transform? from) {
        var size = piece.lossyScale;
        if (from == null) {
            return new PiecePlace(piece.position, size, piece.rotation);
        }

        var by = from.lossyScale;
        return new PiecePlace(
            from.InverseTransformPoint(piece.position),
            new Vector2(size.x / by.x, size.y / by.y),
            Quaternion.Inverse(from.rotation) * piece.rotation
        );
    }

    /// <summary>
    /// Whether this is about the same as another.
    /// </summary>
    public bool IsAbout(PiecePlace other) {
        return Mathf.Abs(At.x - other.At.x) < AboutUnits && Mathf.Abs(At.y - other.At.y) < AboutUnits &&
               Mathf.Abs(At.z - other.At.z) < AboutUnits && Mathf.Abs(Size.x - other.Size.x) < AboutUnits &&
               Mathf.Abs(Size.y - other.Size.y) < AboutUnits && Quaternion.Angle(Turn, other.Turn) < AboutDegrees;
    }

    /// <summary>
    /// Writes it to a look: in full across the room, whose far end is hundreds of units away.
    /// </summary>
    public void Write(BinaryWriter writer) {
        writer.Write(At.x);
        writer.Write(At.y);
        writer.Write(Mathf.FloatToHalf(At.z));
        writer.Write(Mathf.FloatToHalf(Size.x));
        writer.Write(Mathf.FloatToHalf(Size.y));
        var turn = Turn.eulerAngles;
        writer.Write(Mathf.FloatToHalf(turn.x));
        writer.Write(Mathf.FloatToHalf(turn.y));
        writer.Write(Mathf.FloatToHalf(turn.z));
    }

    /// <summary>
    /// Reads it from a look.
    /// </summary>
    public static PiecePlace Read(BinaryReader reader) {
        return new PiecePlace(
            new Vector3(reader.ReadSingle(), reader.ReadSingle(), Mathf.HalfToFloat(reader.ReadUInt16())),
            new Vector2(Mathf.HalfToFloat(reader.ReadUInt16()), Mathf.HalfToFloat(reader.ReadUInt16())),
            Quaternion.Euler(
                Mathf.HalfToFloat(reader.ReadUInt16()),
                Mathf.HalfToFloat(reader.ReadUInt16()),
                Mathf.HalfToFloat(reader.ReadUInt16())
            )
        );
    }
}
