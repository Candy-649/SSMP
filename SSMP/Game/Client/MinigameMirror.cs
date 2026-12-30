using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SSMP.Animation.Effects;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// The picture of a round of a game that each player plays on their own, which the game of the player who plays it
/// sends to the games of the players who watch it (see <see cref="MinigameCoop"/>). Everything of such a round runs in
/// the game of the player who plays it alone, so a player who watches would otherwise see them jump at nothing.
///
/// What is sent is what the round's place in the room draws (see <see cref="PersonalPlaces"/>): every part of it that
/// draws a sprite or gives off particles, by the number it has in every game, with where it is, how it is turned and
/// sized, which sprite it draws, in which colour and flash, or how it gives off its particles; and the same of the
/// parts of the things that the place throws out from the pools of the game while the round goes on, like what is
/// thrown at the player, by the name of the thing. With it goes where the camera of the player who plays is. The
/// watching game draws each of them with a figure of its own, made from its own part with the same number or its own
/// thing with the same name, with nothing on it but what draws it, puts its camera where the player's is, and hides its
/// own parts of the place for as long as it watches (see <see cref="ViewedParts"/>).
///
/// What a strike or a splash lets out flies off by itself, like the drops of the water, a dozen at a time: the watching
/// game is told once how each goes, and lets out one of its own that goes the same way (see <see cref="AddLetOut"/>).
///
/// Before, only sprites were shown: the fleas that had drunk of the festival's brew flew about without what tells them
/// from the others, their flash and the bubbles that they leave behind, a hit on one was not to be seen, and a platform
/// stood still that shakes before it goes down (the user, 12-29).
///
/// What sounds in the round is told once as it starts, by its clip, and heard in the watching game from the same place;
/// what sounds for as long as it shows, like the wings of a flea, its figure plays (see <see cref="SendSound"/>).
///
/// It is sent many times a second the way the animations of a player go, which only reach the players in the same room
/// and may be lost on the way: only what changed since the last time is sent, and the whole picture once a second, so
/// a lost piece is put right soon. The spark that a hit strikes on a part is over too soon for that: it is told once,
/// and the watching game strikes one of its own there. Nothing is sent while nobody watches.
/// </summary>
internal sealed class MinigameMirror {
    /// <summary>
    /// How often the picture is sent, in seconds.
    /// </summary>
    private const float SendEvery = 1f / 15f;

    /// <summary>
    /// How often the whole picture is sent rather than what changed, in seconds.
    /// </summary>
    private const float WholeEvery = 1f;

    /// <summary>
    /// The longest piece that the way of animations takes, in bytes.
    /// </summary>
    private const int PieceLength = 255;

    /// <summary>
    /// The first byte of every piece, which changes whenever the way they are written does.
    /// </summary>
    private const byte PieceVersion = 2;

    /// <summary>
    /// A piece with the names of the sheets that sprites are drawn from.
    /// </summary>
    private const byte NamesPiece = 1;

    /// <summary>
    /// A piece with what parts draw.
    /// </summary>
    private const byte PartsPiece = 2;

    /// <summary>
    /// A piece with a spark that a hit struck on a part: its version and kind, the place, the number of the part (2),
    /// where it is (12) and how it is turned (2).
    /// </summary>
    private const byte SparkPiece = 3;

    /// <summary>
    /// The length of a piece with a spark.
    /// </summary>
    private const int SparkLength = 19;

    /// <summary>
    /// A piece with things of one name that flew off at a strike or a splash: its version and kind, the place, how long
    /// the name is and the name, and then of each thing where it is (12), how it is turned (2), how large it is (4) and
    /// how fast it goes (4).
    /// </summary>
    private const byte FlungPiece = 4;

    /// <summary>
    /// The length of the head of a piece with things that flew off, without the name.
    /// </summary>
    private const int FlungHead = 4;

    /// <summary>
    /// How much a piece says of each thing that flew off.
    /// </summary>
    private const int FlungLength = 22;

    /// <summary>
    /// A piece with a sound: its version and kind, the place, the name of what the game lets out to play it, or none,
    /// the name of the clip and its length in samples, where it is (8), how loud (2) and at which pitch (2).
    /// </summary>
    private const byte SoundPiece = 5;

    /// <summary>
    /// The flag of a parts piece that is part of the whole picture.
    /// </summary>
    private const byte WholeFlag = 1;

    /// <summary>
    /// The length of the head of a parts piece: its version, kind, flags, number (2), number of the whole picture,
    /// number of the piece in it, how many pieces it has, the place, how many parts the place has (2) and where the
    /// camera is (8).
    /// </summary>
    private const int PartsHead = 19;

    /// <summary>
    /// The bit of the number of a part that says it is a thing that the place threw out.
    /// </summary>
    private const int ThrownBit = 0x8000;

    /// <summary>
    /// The bit of the number of a part of the place that says how far it shakes, with all that is under it.
    /// </summary>
    private const int ShakeBit = 0x4000;

    /// <summary>
    /// How many parts of things that the place threw out are kept track of at once.
    /// </summary>
    private const int MostThrown = 128;

    /// <summary>
    /// How long a thing that the place threw out stays tracked after it was put away, in seconds.
    /// </summary>
    private const float ThrownGoneAfter = 1f;

    /// <summary>
    /// The fields of a part in a piece: the flash of its sprite, where it is, how it is turned, how large, which sprite
    /// it draws, in which colour, for a part of a thing that the place threw out, the name of that thing and which part
    /// it is, and how it gives off its particles. A part with none of them no longer shows. How far one shakes goes as
    /// its size (see <see cref="ShakeBit"/>).
    /// </summary>
    private const byte FlashField = 1, PlaceField = 2, TurnField = 4, SizeField = 8, SpriteField = 16,
        ColorField = 32, NameField = 64, ParticlesField = 128;

    /// <summary>
    /// The sprite of a part that draws with a sprite of Unity's own, which is found by its name.
    /// </summary>
    private const ushort NamedSprite = ushort.MaxValue;

    /// <summary>
    /// The number of no sheet at all.
    /// </summary>
    private const byte NoSheet = byte.MaxValue;

    /// <summary>
    /// How far a part has to have moved to be sent again, in units.
    /// </summary>
    private const float MoveEnough = 0.004f;

    /// <summary>
    /// How fast a figure follows where its part is, as a rate per second.
    /// </summary>
    private const float FollowRate = 20f;

    /// <summary>
    /// How far off a figure may be before it is put where it is rather than moved there, in units.
    /// </summary>
    private const float JumpAfter = 4f;

    /// <summary>
    /// The longest name that is sent, in bytes.
    /// </summary>
    private const int LongestName = 60;

    /// <summary>
    /// The layer of what is drawn over the room, like a counter, whose picture would lack its number, which is a text.
    /// </summary>
    private const int OverTheRoomLayer = (int) GlobalEnums.PhysLayers.UI;

    #region Sending

    /// <summary>
    /// The handle of the room whose place is sent.
    /// </summary>
    private int _sendScene;

    /// <summary>
    /// The number of the place that is sent, or -1 while none is.
    /// </summary>
    private int _sendPlace = -1;

    /// <summary>
    /// How many parts the place that is sent has, which the watching game checks against its own.
    /// </summary>
    private int _sendPartCount;

    /// <summary>
    /// The parts of the place that is sent that draw, each with the number it has in every game.
    /// </summary>
    private readonly List<Drawn> _sendParts = [];

    /// <summary>
    /// What of the place that is sent sparks as it is struck, each with what tells the watching games of it.
    /// </summary>
    private readonly List<(TinkEffect Tink, TinkEffect.TinkEffectSpawnEvent Tell)> _sparking = [];

    /// <summary>
    /// The parts of the things that the place threw out in the round that the local player plays, whether or not anyone
    /// watched yet: one who begins to watch sees those that are out, too.
    /// </summary>
    private readonly List<Drawn> _thrown = [];

    /// <summary>
    /// The things that flew off at a strike or a splash since the picture was last sent, each with its name.
    /// </summary>
    private readonly List<(GameObject Thing, string Name)> _flung = [];

    /// <summary>
    /// What of the place that is sent, and of the things that it threw out, plays sounds.
    /// </summary>
    private readonly List<Speaker> _speakers = [];

    /// <summary>
    /// The number that the next part of a thing thrown out gets.
    /// </summary>
    private int _nextThrownNumber;

    /// <summary>
    /// The sheets that sprites are drawn from, by their name, each with the number it goes under.
    /// </summary>
    private readonly Dictionary<string, byte> _sheetNumbers = new(StringComparer.Ordinal);

    /// <summary>
    /// The names of the sheets, by their number.
    /// </summary>
    private readonly List<string> _sheetNames = [];

    /// <summary>
    /// The number of each sheet of the game's own, or sprite of Unity's, that a part drew, by the object itself:
    /// reading the name of one makes a new string every time, which every part sent many times a second would pile up.
    /// </summary>
    private readonly Dictionary<Object, byte> _sheetNumberOf = new();

    /// <summary>
    /// Where each piece of the picture being sent starts and ends among the entries, kept to be filled again.
    /// </summary>
    private readonly List<(int From, int To)> _pieces = [];

    /// <summary>
    /// Whether a sheet got a number since the names were last sent.
    /// </summary>
    private bool _namesChanged;

    /// <summary>
    /// When the picture is sent next, in unscaled time.
    /// </summary>
    private float _nextSendAt;

    /// <summary>
    /// When the whole picture is sent next, in unscaled time.
    /// </summary>
    private float _nextWholeAt;

    /// <summary>
    /// The number of the last picture that was sent.
    /// </summary>
    private ushort _tick;

    /// <summary>
    /// The number of the last whole picture that was sent.
    /// </summary>
    private byte _wholeNumber;

    /// <summary>
    /// What the parts of the picture being sent say, one after another.
    /// </summary>
    private readonly byte[] _entries = new byte[32768];

    /// <summary>
    /// How much of <see cref="_entries"/> is filled.
    /// </summary>
    private int _entriesLength;

    /// <summary>
    /// Where each part starts in <see cref="_entries"/>.
    /// </summary>
    private readonly List<int> _entryStarts = [];

    /// <summary>
    /// A part of the place, or of a thing thrown out, that may draw, with what it draws with and what was last sent of
    /// it.
    /// </summary>
    private sealed class Drawn {
        public GameObject? Object;
        public Renderer? Renderer;
        public tk2dBaseSprite? Tk;
        public SpriteRenderer? Sprite;
        public ParticleSystem? Particles;
        public LastingPiece? Lasting;

        /// <summary>
        /// What has the part shake, for how far it does rather than what it draws.
        /// </summary>
        public JitterSelf? Shaking;
        public int Number;

        /// <summary>
        /// The thing thrown out that it is a part of, by its name in every game, and which part of it.
        /// </summary>
        public GameObject? Thing;
        public string? Name;
        public byte Part;
        public bool Said;
        public Look Sent;
        public float PutAwayAt = -1f;
    }

    /// <summary>
    /// A part that plays sounds, and whether one of them was on as it was last looked at.
    /// </summary>
    private sealed class Speaker {
        public required AudioSource Source;
        public bool Sounds;
    }

    /// <summary>
    /// What a part draws.
    /// </summary>
    private struct Look {
        public bool Shown;
        public Vector3 Place;
        public ushort Turn;
        public ushort SizeX;
        public ushort SizeY;
        public byte Sheet;
        public ushort Sprite;
        public Color32 Color;
        public Color32 Flash;

        /// <summary>
        /// How it gives off its particles (see <see cref="LastingPiece"/>), and how it leans, as many that do face into
        /// the room.
        /// </summary>
        public byte Starts;
        public ushort Strength;
        public ushort LeanX;
        public ushort LeanY;
    }

    /// <summary>
    /// Whether the picture of a place is being sent. By the place: the engine gives the rooms that it loads handles
    /// below zero, by which nothing ever counted as being sent, and no watcher saw what a place threw out, like what a
    /// flea shoots at the player who dodges (the user, 12-28).
    /// </summary>
    public bool IsSending => _sendPlace >= 0;

    /// <summary>
    /// Stops sending, and forgets what was sent.
    /// </summary>
    public void StopSending() {
        _sendPlace = -1;
        _sendParts.Clear();
        foreach (var (tink, tell) in _sparking) {
            if (tink != null) {
                tink.OnSpawnedTink -= tell;
            }
        }

        _sparking.Clear();
        _speakers.Clear();
        _flung.Clear();
        _sheetNumbers.Clear();
        _sheetNames.Clear();
        _sheetNumberOf.Clear();
    }

    /// <summary>
    /// Forgets the things that the place threw out, whose round is over.
    /// </summary>
    public void ForgetThrown() {
        _thrown.Clear();
    }

    /// <summary>
    /// Sends the whole picture with the next piece rather than within a second, for a player who just began to watch.
    /// </summary>
    public void SendWholeSoon() {
        _nextSendAt = 0f;
        _nextWholeAt = 0f;
    }

    /// <summary>
    /// Takes a thing that the place threw out from the pools of the game, to be sent with the place while it shows.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="original">What the pool made it from. Its parts go by their number in this, which is the same in
    /// every game: a thing that was thrown out before has lost some since, like what played its sounds.</param>
    public void AddThrown(GameObject thing, GameObject original) {
        if (IsSending) {
            foreach (var source in thing.GetComponentsInChildren<AudioSource>(true)) {
                if (source.clip != null && !_speakers.Exists(known => known.Source == source)) {
                    _speakers.Add(new Speaker { Source = source });
                }
            }
        }

        var isKnown = false;
        foreach (var known in _thrown) {
            if (known.Thing == thing) {
                // The same thing thrown again is a new thing for the watching game, which may still show the last one
                known.Number = TakeThrownNumber();
                known.Said = false;
                known.PutAwayAt = -1f;
                isKnown = true;
            }
        }

        if (isKnown) {
            return;
        }

        // While nobody watches, those that were put away stay on the list
        if (_thrown.Count >= MostThrown) {
            _thrown.RemoveAll(each => each.Thing == null || !each.Thing.activeSelf);
        }

        var name = NameOf(original);
        var parts = original.GetComponentsInChildren<Transform>(true);
        for (var part = 0; part < parts.Length && part <= byte.MaxValue && _thrown.Count < MostThrown; part++) {
            if (HeroCopies.SamePart(parts[part], original.transform, thing.transform) is not { } own) {
                continue;
            }

            var drawn = Describe(own.gameObject);
            if (drawn.Renderer != null) {
                drawn.Number = TakeThrownNumber();
                drawn.Thing = thing;
                drawn.Name = name;
                drawn.Part = (byte) part;
                _thrown.Add(drawn);
            }
        }
    }

    /// <summary>
    /// Takes a thing that the game let out at something of the round, as that was struck or splashed: one with a body
    /// flies off by itself, and any other is sent with the place while it shows.
    /// </summary>
    /// <inheritdoc cref="AddThrown"/>
    public void AddLetOut(GameObject thing, GameObject original) {
        if (!thing.TryGetComponent<Rigidbody2D>(out _)) {
            AddThrown(thing, original);
        } else if (IsSending) {
            _flung.Add((thing, NameOf(original)));
        }
    }

    /// <summary>
    /// Whether something is a thing that the place threw out, or a part of one.
    /// </summary>
    public bool IsThrown(Transform thing) {
        foreach (var known in _thrown) {
            if (known.Thing != null && thing.IsChildOf(known.Thing.transform)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Sends what the place shows now, at most every <see cref="SendEvery"/> seconds.
    /// </summary>
    /// <param name="scene">The room of the place.</param>
    /// <param name="place">The number of the place (see <see cref="PersonalPlaces.TryFindPlace"/>).</param>
    /// <param name="camera">Where the camera of the local player is.</param>
    /// <param name="send">Sends a piece of the picture.</param>
    public void Send(Scene scene, int place, Vector2 camera, Action<byte[]> send) {
        if (scene.handle != _sendScene || place != _sendPlace) {
            StopSending();
            var parts = PersonalPlaces.GetParts(scene, place);
            if (parts == null) {
                return;
            }

            _sendScene = scene.handle;
            _sendPlace = place;
            _sendPartCount = parts.Count;
            for (var number = 0; number < parts.Count; number++) {
                if (parts[number] is not { } part || part == null) {
                    continue;
                }

                var drawn = Describe(part);
                if (drawn.Renderer != null && part.layer != OverTheRoomLayer) {
                    drawn.Number = number;
                    _sendParts.Add(drawn);
                }

                if (part.TryGetComponent<JitterSelf>(out var shaking) && ShakesUnseen(shaking)) {
                    _sendParts.Add(new Drawn { Object = part, Shaking = shaking, Number = ShakeBit | number });
                }

                if (part.TryGetComponent<AudioSource>(out var source)) {
                    _speakers.Add(new Speaker { Source = source, Sounds = source.isPlaying });
                }

                if (part.TryGetComponent<TinkEffect>(out var tink)) {
                    var struck = (ushort) number;
                    TinkEffect.TinkEffectSpawnEvent tell = (at, turn) => send(WriteSpark(struck, at, turn));
                    tink.OnSpawnedTink += tell;
                    _sparking.Add((tink, tell));
                }
            }

            _nextSendAt = 0f;
            _nextWholeAt = 0f;
        }

        var now = Time.unscaledTime;
        if (now < _nextSendAt) {
            return;
        }

        _nextSendAt = now + SendEvery;
        var whole = now >= _nextWholeAt;
        if (whole) {
            _nextWholeAt = now + WholeEvery;
            _wholeNumber++;
        }

        _tick++;
        _entriesLength = 0;
        _entryStarts.Clear();

        foreach (var drawn in _sendParts) {
            WriteIfChanged(drawn, whole);
        }

        for (var index = _thrown.Count - 1; index >= 0; index--) {
            var drawn = _thrown[index];
            WriteIfChanged(drawn, whole);

            // A thing that was put away a while ago is forgotten, once the watching game was told so
            if (drawn.Thing == null || !drawn.Thing.activeInHierarchy && !drawn.Sent.Shown &&
                drawn.PutAwayAt >= 0f && now - drawn.PutAwayAt > ThrownGoneAfter) {
                _thrown.RemoveAt(index);
            }
        }

        if (whole || _namesChanged) {
            _namesChanged = false;
            SendNames(send);
        }

        SendFlung(send);
        SendStarted(send);
        SendParts(whole, camera, send);
    }

    /// <summary>
    /// Whether a sound is of the place: played by a part of it or of a thing that it threw out, or right where a part
    /// is that shows, as the game has a character heard who starts at a blow beside them.
    /// </summary>
    public bool IsHeardIn(AudioSource source) =>
        _speakers.Exists(speaker => speaker.Source == source) ||
        _sendParts.Exists(part => part.Object != null && part.Object.transform.position == source.transform.position);

    /// <summary>
    /// Tells of the sounds of the parts that started since the last time. The figure of a part plays those that go on
    /// for as long as it shows.
    /// </summary>
    private void SendStarted(Action<byte[]> send) {
        foreach (var speaker in _speakers) {
            var source = speaker.Source;
            var clip = source != null && source.isPlaying && !source.loop ? source.clip : null;
            if (clip != null && !speaker.Sounds) {
                SendSound(source!, clip, source!.volume, send);
            }

            speaker.Sounds = clip != null;
        }
    }

    /// <summary>
    /// Tells of a sound that starts in the round. Those who watched heard the player's own blows alone, and nothing of
    /// what they hit.
    /// </summary>
    /// <param name="source">What plays it.</param>
    /// <param name="clip">The sound.</param>
    /// <param name="volume">How loud it is.</param>
    /// <param name="send">Sends a piece of the picture.</param>
    public void SendSound(AudioSource source, AudioClip clip, float volume, Action<byte[]> send) {
        // A part that plays it is heard like most things are, and has now been told of
        var speaker = _speakers.Find(known => known.Source == source);
        if (speaker != null) {
            speaker.Sounds = true;
        }

        var place = source.transform.position;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(PieceVersion);
        writer.Write(SoundPiece);
        writer.Write((byte) _sendPlace);
        writer.Write(speaker != null ? "" : NameOf(source.gameObject));
        writer.Write(clip.name);
        writer.Write(clip.samples);
        writer.Write(place.x);
        writer.Write(place.y);
        writer.Write(Mathf.FloatToHalf(volume));
        writer.Write(Mathf.FloatToHalf(source.pitch));
        send(stream.ToArray());
    }

    /// <summary>
    /// The piece that tells of a spark on a part.
    /// </summary>
    private byte[] WriteSpark(ushort number, Vector3 at, Quaternion turn) {
        var piece = new byte[SparkLength];
        piece[0] = PieceVersion;
        piece[1] = SparkPiece;
        piece[2] = (byte) _sendPlace;
        WriteUShortInto(piece, 3, number);
        WriteFloatInto(piece, 5, at.x);
        WriteFloatInto(piece, 9, at.y);
        WriteFloatInto(piece, 13, at.z);
        WriteUShortInto(piece, 17, FromAngle(turn.eulerAngles.z));
        return piece;
    }

    /// <summary>
    /// Takes the next number for a part of a thing thrown out.
    /// </summary>
    private int TakeThrownNumber() {
        var number = ThrownBit | (_nextThrownNumber & (ThrownBit - 1));
        _nextThrownNumber++;
        return number;
    }

    /// <summary>
    /// Finds what a part draws with: a sprite of the game's own sheets, a sprite of Unity's, or particles. A part that
    /// draws none of them, like a text, is not sent.
    /// </summary>
    private static Drawn Describe(GameObject part) {
        var drawn = new Drawn { Object = part };
        if (part.TryGetComponent<tk2dBaseSprite>(out var tk) && part.TryGetComponent<MeshRenderer>(out var mesh)) {
            drawn.Tk = tk;
            drawn.Renderer = mesh;
        } else if (part.TryGetComponent<SpriteRenderer>(out var sprite)) {
            drawn.Sprite = sprite;
            drawn.Renderer = sprite;
        } else if (part.TryGetComponent<ParticleSystem>(out var particles)) {
            drawn.Particles = particles;
            drawn.Lasting = new LastingPiece(particles);
            drawn.Renderer = part.GetComponent<ParticleSystemRenderer>();
        }

        return drawn;
    }

    /// <summary>
    /// Whether what shakes is off its place only while a picture of the room is drawn, and back there before anything
    /// can read where it is.
    /// </summary>
    private static bool ShakesUnseen(JitterSelf shaking) => shaking.Config.UseCameraRenderHooks;

    /// <summary>
    /// The name that a thing thrown out is found by in every game: its own, without what copying it added.
    /// </summary>
    private static string NameOf(GameObject thing) {
        var name = thing.name;
        var copied = name.IndexOf("(Clone)", StringComparison.Ordinal);
        return (copied >= 0 ? name.Substring(0, copied) : name).Trim();
    }

    /// <summary>
    /// Reads what a part draws now.
    /// </summary>
    private Look ReadLook(Drawn drawn) {
        var look = new Look();
        var part = drawn.Object;
        if (drawn.Shaking is { } shaking) {
            if (shaking != null && shaking.isActiveAndEnabled && shaking.isActive) {
                var config = shaking.Config;
                var far = Vector3.Lerp(config.AmountMin, config.AmountMax, shaking.amountLerp) * shaking.multiplier;
                look.Shown = true;
                look.SizeX = Mathf.FloatToHalf(far.x);
                look.SizeY = Mathf.FloatToHalf(far.y);
            }

            return look;
        }

        var renderer = drawn.Renderer;
        if (part == null || renderer == null || !part.activeInHierarchy || !renderer.enabled ||
            renderer.forceRenderingOff) {
            return look;
        }

        var strength = 0f;
        if (drawn.Lasting is { } lasting && !lasting.IsOut(out strength)) {
            return look;
        }

        look.Shown = true;
        var transform = part.transform;
        var angles = transform.eulerAngles;
        look.Place = transform.position;

        var (turn, size) = drawn.Lasting == null
            ? TurnAndSizeOf(transform, drawn.Sent.Shown ? ToAngle(drawn.Sent.Turn) : angles.z)
            : (angles.z, (Vector2) transform.lossyScale);
        look.Turn = FromAngle(turn);

        Object? sheet = null;
        if (drawn.Particles is { } particles && particles != null) {
            // Some are only as large as they are by themselves, whatever they are under
            if (particles.main.scalingMode == ParticleSystemScalingMode.Local) {
                size = transform.localScale;
            }

            look.Starts = drawn.Lasting!.Starts;
            look.Strength = Mathf.FloatToHalf(strength);
            look.LeanX = FromAngle(angles.x);
            look.LeanY = FromAngle(angles.y);
        } else if (drawn.Tk is { } tk && tk != null) {
            var own = tk.scale;
            size.x *= own.x;
            size.y *= own.y;
            sheet = tk.Collection;
            look.Sprite = (ushort) Mathf.Clamp(tk.spriteId, 0, NamedSprite - 1);
            look.Color = tk.color;
            look.Flash = PictureFlash.Of(renderer);
        } else if (drawn.Sprite is { } sprite && sprite != null) {
            if (sprite.flipX) {
                size.x = -size.x;
            }

            if (sprite.flipY) {
                size.y = -size.y;
            }

            sheet = sprite.sprite;
            look.Sprite = NamedSprite;
            look.Color = sprite.color;
            look.Flash = PictureFlash.Of(renderer);
        } else {
            look.Shown = false;
            return look;
        }

        look.SizeX = Mathf.FloatToHalf(size.x);
        look.SizeY = Mathf.FloatToHalf(size.y);
        look.Sheet = NumberOfSheet(sheet);
        return look;
    }

    /// <summary>
    /// How a picture is turned and how large it is, by where its own right and up point in the room. Its rotation and
    /// its scale alone don't tell that under something that is mirrored: one of the two platforms of the game of
    /// dodging mirrors the other, and was seen to fold up and tilt the wrong way (the user, 12-29).
    /// </summary>
    /// <param name="part">What draws the picture.</param>
    /// <param name="before">How it was turned before, in degrees. There are two ways to say how it is now, half a turn
    /// apart and with the size the other way round, of which the nearer one is taken: a creature that turns to face the
    /// other way would else be seen to roll over.</param>
    private static (float Turn, Vector2 Size) TurnAndSizeOf(Transform part, float before) {
        var ways = part.localToWorldMatrix;
        var right = new Vector2(ways.m00, ways.m10);
        var up = new Vector2(ways.m01, ways.m11);
        var width = right.magnitude;
        if (width <= Mathf.Epsilon) {
            return (before, new Vector2(0f, up.magnitude));
        }

        var turn = Mathf.Atan2(right.y, right.x) * Mathf.Rad2Deg;
        var size = new Vector2(width, (right.x * up.y - right.y * up.x) / width);
        return Mathf.Abs(Mathf.DeltaAngle(before, turn)) > 90f ? (turn + 180f, -size) : (turn, size);
    }

    /// <summary>
    /// An angle in degrees as it is sent, and as it is taken.
    /// </summary>
    private static ushort FromAngle(float angle) =>
        (ushort) ((int) (Mathf.Repeat(angle, 360f) / 360f * 65536f) & 0xFFFF);

    private static float ToAngle(ushort angle) => angle / 65536f * 360f;

    private static ushort ToUShort(byte[] piece, int at) => (ushort) (piece[at] | piece[at + 1] << 8);

    /// <summary>
    /// Whether two colours are the same.
    /// </summary>
    private static bool AreSame(Color32 one, Color32 other) =>
        one.r == other.r && one.g == other.g && one.b == other.b && one.a == other.a;

    /// <summary>
    /// The number that a sheet of the game's own, or a sprite of Unity's, goes under, which is the number of its name.
    /// </summary>
    private byte NumberOfSheet(Object? sheet) {
        if (sheet == null) {
            return NoSheet;
        }

        if (!_sheetNumberOf.TryGetValue(sheet, out var number)) {
            number = NumberOfSheet(sheet.name);
            _sheetNumberOf[sheet] = number;
        }

        return number;
    }

    /// <summary>
    /// The number that the name of a sheet goes under, given to it the first time it is asked for.
    /// </summary>
    private byte NumberOfSheet(string name) {
        if (_sheetNumbers.TryGetValue(name, out var number)) {
            return number;
        }

        if (_sheetNames.Count >= NoSheet) {
            return NoSheet;
        }

        number = (byte) _sheetNames.Count;
        _sheetNumbers[name] = number;
        _sheetNames.Add(name);
        _namesChanged = true;
        return number;
    }

    /// <summary>
    /// Writes what a part draws if it changed since it was last sent, or if the whole picture is sent and it shows. A
    /// part that stopped showing is written once, as not shown; the whole picture leaves out the parts that do not
    /// show, which the watching game takes as not shown.
    /// </summary>
    private void WriteIfChanged(Drawn drawn, bool whole) {
        var look = ReadLook(drawn);
        if (!look.Shown) {
            if (drawn.Said && drawn.Sent.Shown) {
                StartEntry(drawn.Number, 0);
            }

            if (drawn.PutAwayAt < 0f || drawn.Sent.Shown) {
                drawn.PutAwayAt = Time.unscaledTime;
            }

            drawn.Sent = look;
            drawn.Said = true;
            return;
        }

        drawn.PutAwayAt = -1f;
        var fresh = whole || !drawn.Said || !drawn.Sent.Shown;
        var sent = drawn.Sent;
        var fields = 0;
        if (fresh || look.SizeX != sent.SizeX || look.SizeY != sent.SizeY) {
            fields |= SizeField;
        }

        if (drawn.Shaking == null) {
            if (fresh || (look.Place - sent.Place).sqrMagnitude > MoveEnough * MoveEnough) {
                fields |= PlaceField;
            }

            if (fresh || look.Turn != sent.Turn) {
                fields |= TurnField;
            }

            if (fresh && drawn.Name != null) {
                fields |= NameField;
            }
        }

        if (drawn.Lasting != null && (fresh || look.Starts != sent.Starts || look.Strength != sent.Strength ||
                                      look.LeanX != sent.LeanX || look.LeanY != sent.LeanY)) {
            fields |= ParticlesField;
        }

        if (drawn.Tk is not null || drawn.Sprite is not null) {
            if (fresh || look.Sheet != sent.Sheet || look.Sprite != sent.Sprite) {
                fields |= SpriteField;
            }

            if (fresh || !AreSame(look.Color, sent.Color)) {
                fields |= ColorField;
            }

            // The whole picture leaves out that a part doesn't flash, too
            if (fresh ? look.Flash.a != 0 : !AreSame(look.Flash, sent.Flash)) {
                fields |= FlashField;
            }
        }

        if (fields == 0) {
            return;
        }

        StartEntry(drawn.Number, (byte) fields);
        if ((fields & PlaceField) != 0) {
            WriteFloat(look.Place.x);
            WriteFloat(look.Place.y);
            WriteFloat(look.Place.z);
        } else {
            // A part that creeps along is sent once it has gone far enough from where it was last sent
            look.Place = sent.Place;
        }

        if ((fields & TurnField) != 0) {
            WriteUShort(look.Turn);
        }

        if ((fields & SizeField) != 0) {
            WriteUShort(look.SizeX);
            WriteUShort(look.SizeY);
        }

        if ((fields & SpriteField) != 0) {
            _entries[_entriesLength++] = look.Sheet;
            WriteUShort(look.Sprite);
        }

        if ((fields & ColorField) != 0) {
            WriteColor(look.Color);
        }

        if ((fields & FlashField) != 0) {
            WriteColor(look.Flash);
        }

        if ((fields & ParticlesField) != 0) {
            _entries[_entriesLength++] = look.Starts;
            WriteUShort(look.Strength);
            WriteUShort(look.LeanX);
            WriteUShort(look.LeanY);
        }

        if ((fields & NameField) != 0) {
            WriteName(drawn.Name!);
            _entries[_entriesLength++] = drawn.Part;
        }

        drawn.Sent = look;
        drawn.Said = true;
    }

    /// <summary>
    /// Starts the entry of a part, unless the picture has no room left for it.
    /// </summary>
    private void StartEntry(int number, byte fields) {
        if (_entriesLength > _entries.Length - PieceLength) {
            throw new InvalidOperationException("the picture is too large");
        }

        _entryStarts.Add(_entriesLength);
        WriteUShort((ushort) number);
        _entries[_entriesLength++] = fields;
    }

    private void WriteUShort(ushort value) {
        _entries[_entriesLength++] = (byte) value;
        _entries[_entriesLength++] = (byte) (value >> 8);
    }

    private void WriteFloat(float value) {
        var bits = BitConverter.SingleToInt32Bits(value);
        _entries[_entriesLength++] = (byte) bits;
        _entries[_entriesLength++] = (byte) (bits >> 8);
        _entries[_entriesLength++] = (byte) (bits >> 16);
        _entries[_entriesLength++] = (byte) (bits >> 24);
    }

    private void WriteColor(Color32 color) {
        _entries[_entriesLength++] = color.r;
        _entries[_entriesLength++] = color.g;
        _entries[_entriesLength++] = color.b;
        _entries[_entriesLength++] = color.a;
    }

    private void WriteName(string name) {
        var bytes = Encoding.UTF8.GetBytes(name);
        var length = System.Math.Min(bytes.Length, LongestName);
        _entries[_entriesLength++] = (byte) length;
        Array.Copy(bytes, 0, _entries, _entriesLength, length);
        _entriesLength += length;
    }

    /// <summary>
    /// Sends the names of the sheets, in as many pieces as they take.
    /// </summary>
    private void SendNames(Action<byte[]> send) {
        var piece = new List<byte>(PieceLength) { PieceVersion, NamesPiece, 0 };
        var count = 0;
        for (var number = 0; number < _sheetNames.Count; number++) {
            var bytes = Encoding.UTF8.GetBytes(_sheetNames[number]);
            var length = System.Math.Min(bytes.Length, LongestName);
            if (piece.Count + 2 + length > PieceLength) {
                piece[2] = (byte) count;
                send(piece.ToArray());
                piece.RemoveRange(3, piece.Count - 3);
                count = 0;
            }

            piece.Add((byte) number);
            piece.Add((byte) length);
            for (var index = 0; index < length; index++) {
                piece.Add(bytes[index]);
            }

            count++;
        }

        if (count > 0) {
            piece[2] = (byte) count;
            send(piece.ToArray());
        }
    }

    /// <summary>
    /// Tells of the things that flew off since the last time, each as it goes now, those of one name together.
    /// </summary>
    private void SendFlung(Action<byte[]> send) {
        foreach (var alike in _flung.Where(each => each.Thing != null && each.Thing.activeInHierarchy)
                     .GroupBy(each => each.Name, each => each.Thing)) {
            var name = Encoding.UTF8.GetBytes(alike.Key);
            var head = FlungHead + name.Length;
            var things = alike.ToList();
            var most = (PieceLength - head) / FlungLength;
            for (var from = 0; from < things.Count; from += most) {
                var count = System.Math.Min(most, things.Count - from);
                var piece = new byte[head + count * FlungLength];
                piece[0] = PieceVersion;
                piece[1] = FlungPiece;
                piece[2] = (byte) _sendPlace;
                piece[3] = (byte) name.Length;
                name.CopyTo(piece, FlungHead);
                for (var index = 0; index < count; index++) {
                    WriteFlung(piece, head + index * FlungLength, things[from + index]);
                }

                send(piece);
            }
        }

        _flung.Clear();
    }

    /// <summary>
    /// Writes how a thing that flew off goes now.
    /// </summary>
    private static void WriteFlung(byte[] piece, int at, GameObject thing) {
        var transform = thing.transform;
        var place = transform.position;
        var size = transform.lossyScale;
        var speed = thing.GetComponent<Rigidbody2D>().linearVelocity;
        WriteFloatInto(piece, at, place.x);
        WriteFloatInto(piece, at + 4, place.y);
        WriteFloatInto(piece, at + 8, place.z);
        WriteUShortInto(piece, at + 12, FromAngle(transform.eulerAngles.z));
        WriteUShortInto(piece, at + 14, Mathf.FloatToHalf(size.x));
        WriteUShortInto(piece, at + 16, Mathf.FloatToHalf(size.y));
        WriteUShortInto(piece, at + 18, Mathf.FloatToHalf(speed.x));
        WriteUShortInto(piece, at + 20, Mathf.FloatToHalf(speed.y));
    }

    /// <summary>
    /// Sends the entries that were written, in as many pieces as they take. The pieces of the whole picture say how
    /// many there are, so that the watching game can tell when it has them all.
    /// </summary>
    private void SendParts(bool whole, Vector2 camera, Action<byte[]> send) {
        // Even with nothing changed, the camera of a player who plays may have moved
        var pieces = _pieces;
        pieces.Clear();
        var start = 0;
        while (start < _entryStarts.Count || pieces.Count == 0) {
            var end = start;
            var length = PartsHead;
            while (end < _entryStarts.Count) {
                var entryLength = EntryEnd(end) - _entryStarts[end];
                if (length + entryLength > PieceLength) {
                    break;
                }

                length += entryLength;
                end++;
            }

            pieces.Add((start, end));
            if (end == start) {
                break;
            }

            start = end;
        }

        for (var index = 0; index < pieces.Count; index++) {
            var (from, to) = pieces[index];
            var bodyStart = from < _entryStarts.Count ? _entryStarts[from] : _entriesLength;
            var bodyEnd = to < _entryStarts.Count ? _entryStarts[to] : _entriesLength;
            var piece = new byte[PartsHead + bodyEnd - bodyStart];
            piece[0] = PieceVersion;
            piece[1] = PartsPiece;
            piece[2] = whole ? WholeFlag : (byte) 0;
            WriteUShortInto(piece, 3, _tick);
            piece[5] = _wholeNumber;
            piece[6] = (byte) index;
            piece[7] = (byte) pieces.Count;
            piece[8] = (byte) _sendPlace;
            WriteUShortInto(piece, 9, (ushort) _sendPartCount);
            WriteFloatInto(piece, 11, camera.x);
            WriteFloatInto(piece, 15, camera.y);
            Array.Copy(_entries, bodyStart, piece, PartsHead, bodyEnd - bodyStart);
            send(piece);
        }
    }

    /// <summary>
    /// Where the entry with an index ends in <see cref="_entries"/>.
    /// </summary>
    private int EntryEnd(int index) => index + 1 < _entryStarts.Count ? _entryStarts[index + 1] : _entriesLength;

    private static void WriteUShortInto(byte[] piece, int at, ushort value) {
        piece[at] = (byte) value;
        piece[at + 1] = (byte) (value >> 8);
    }

    private static void WriteFloatInto(byte[] piece, int at, float value) {
        var bits = BitConverter.SingleToInt32Bits(value);
        piece[at] = (byte) bits;
        piece[at + 1] = (byte) (bits >> 8);
        piece[at + 2] = (byte) (bits >> 16);
        piece[at + 3] = (byte) (bits >> 24);
    }

    #endregion

    #region Viewing

    /// <summary>
    /// The character of the player whose round is watched, whose pieces are taken, or null while none is.
    /// </summary>
    private GameObject? _viewOf;

    /// <summary>
    /// The handle of the room whose place is watched.
    /// </summary>
    private int _viewScene = -1;

    /// <summary>
    /// The number of the place that is watched.
    /// </summary>
    private int _viewPlace = -1;

    /// <summary>
    /// The local game's own parts of the place that is watched, which the figures are made from.
    /// </summary>
    private IReadOnlyList<GameObject>? _ownParts;

    /// <summary>
    /// What the figures are kept under, in the room.
    /// </summary>
    private GameObject? _viewRoot;

    /// <summary>
    /// The figures, by the number of the part or thing they show.
    /// </summary>
    private readonly Dictionary<int, Figure> _figures = new();

    /// <summary>
    /// What the figures go under of a part that shakes at times, and of what is under that part, by its number: shaken
    /// by the game's own way to.
    /// </summary>
    private readonly Dictionary<int, JitterSelf> _shakers = new();

    /// <summary>
    /// The names of the sheets, by the number they go under in the pieces that are taken.
    /// </summary>
    private readonly Dictionary<byte, string> _viewSheetNames = new();

    /// <summary>
    /// The sheets of sprites of the game, by their name, found once each. A name that none has is kept as null.
    /// </summary>
    private readonly Dictionary<string, tk2dSpriteCollectionData?> _sheets = new(StringComparer.Ordinal);

    /// <summary>
    /// The sprites of Unity's own, by their name, found once each. A name that none has is kept as null.
    /// </summary>
    private readonly Dictionary<string, Sprite?> _unitySprites = new(StringComparer.Ordinal);

    /// <summary>
    /// The things of the game that the parts of a thing thrown out are drawn like, by their name, found once each.
    /// </summary>
    private readonly Dictionary<string, GameObject?> _thrownLooks = new(StringComparer.Ordinal);

    /// <summary>
    /// The handle of the room that the sheets, sprites and things above were found in. They are kept for as long as
    /// rounds are watched in that room, since finding them looks through everything the game has loaded.
    /// </summary>
    private int _foundInScene = -1;

    /// <summary>
    /// The number of the newest picture taken, and whether one was.
    /// </summary>
    private ushort _newestTick;

    private bool _anyTick;

    /// <summary>
    /// The number of the whole picture being taken, how many of its pieces came, and which parts they listed.
    /// </summary>
    private int _wholeTaking = -1;

    private int _wholePiecesTaken;

    private readonly HashSet<int> _wholeListed = [];

    /// <summary>
    /// Where the camera of the player who plays was last said to be.
    /// </summary>
    private Vector2? _cameraTarget;

    /// <summary>
    /// A figure that shows a part of the place, or of a thing that it threw out, of the player who plays.
    /// </summary>
    private sealed class Figure {
        public required GameObject Object;
        public required Transform Transform;
        public required Renderer Renderer;
        public tk2dBaseSprite? Tk;
        public SpriteRenderer? Sprite;
        public ParticleSystem? Particles;
        public Vector3 Target;
        public float Turn;
        public float TargetTurn;
        public Vector2 Lean;
        public Color Flash;
        public Color TargetFlash;
        public byte Starts;
        public bool Placed;

        /// <summary>
        /// For a part of a thing thrown out, the name of that and which part it is, by which its figure can show that
        /// part of another such thing once it is put away.
        /// </summary>
        public string? Name;
        public byte Part;

        /// <summary>
        /// Whether it shows.
        /// </summary>
        public bool IsShown;

        /// <summary>
        /// When it was last hidden, in unscaled time.
        /// </summary>
        public float HiddenAt;

        /// <summary>
        /// Hides it, noting when. Particles that are out already go on.
        /// </summary>
        public void Hide() {
            if (!IsShown || Object == null) {
                return;
            }

            IsShown = false;
            HiddenAt = Time.unscaledTime;
            if (Particles != null) {
                Particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            } else {
                Object.SetActive(false);
            }
        }

        /// <summary>
        /// Puts it where it is and turns it as it is.
        /// </summary>
        public void Put(Vector3 position, float turn) {
            Turn = turn;
            Transform.SetPositionAndRotation(position, Quaternion.Euler(Lean.x, Lean.y, turn));
        }
    }

    /// <summary>
    /// Where to put the camera to see what the player who plays sees, or null until it is known.
    /// </summary>
    public Vector2? Camera { get; private set; }

    /// <summary>
    /// The local game's own parts of the place that is watched, which are hidden while it is, or null while nothing is
    /// watched.
    /// </summary>
    public IReadOnlyList<GameObject>? ViewedParts => _viewOf != null ? _ownParts : null;

    /// <summary>
    /// Whether a round in a room is watched.
    /// </summary>
    public bool IsViewingIn(Scene scene) => _viewOf != null && scene.handle == _viewScene;

    /// <summary>
    /// Whether the place that is watched has a different number of parts in the game of the player who plays it than
    /// here, which would put every figure on the wrong part: nothing of it is shown.
    /// </summary>
    public bool IsMismatched { get; private set; }

    /// <summary>
    /// Starts taking the picture of a round from the game of a player.
    /// </summary>
    /// <param name="playerObject">The character of the player who plays.</param>
    /// <param name="scene">The room.</param>
    /// <param name="place">The number of the place of the round in the room.</param>
    /// <returns>Whether this game has the place.</returns>
    public bool StartViewing(GameObject playerObject, Scene scene, int place) {
        StopViewing();
        var parts = PersonalPlaces.GetParts(scene, place);
        if (parts == null) {
            return false;
        }

        // What was found in another room may be gone with it
        if (_foundInScene != scene.handle) {
            _foundInScene = scene.handle;
            _sheets.Clear();
            _unitySprites.Clear();
            _thrownLooks.Clear();
        }

        _viewOf = playerObject;
        _viewScene = scene.handle;
        _viewPlace = place;
        _ownParts = parts;
        _viewRoot = new GameObject("SSMP Watched Round");
        SceneManager.MoveGameObjectToScene(_viewRoot, scene);
        return true;
    }

    /// <summary>
    /// Stops taking the picture, and takes the figures away.
    /// </summary>
    public void StopViewing() {
        if (_viewRoot != null) {
            Object.Destroy(_viewRoot);
        }

        _viewRoot = null;
        _viewOf = null;
        _viewScene = -1;
        _viewPlace = -1;
        _ownParts = null;
        _figures.Clear();
        _shakers.Clear();
        _viewSheetNames.Clear();
        _anyTick = false;
        _wholeTaking = -1;
        _wholePiecesTaken = 0;
        _wholeListed.Clear();
        _cameraTarget = null;
        Camera = null;
        IsMismatched = false;
    }

    /// <summary>
    /// Takes a piece of the picture that another player's game sent, if it is from the player whose round is watched.
    /// </summary>
    /// <param name="playerObject">The character of the player who sent it.</param>
    /// <param name="piece">The piece.</param>
    public void Take(GameObject playerObject, byte[] piece) {
        if (_viewOf == null || playerObject != _viewOf || piece.Length < 3 || piece[0] != PieceVersion) {
            return;
        }

        try {
            if (piece[1] == NamesPiece) {
                TakeNames(piece);
            } else if (piece[1] == PartsPiece) {
                TakeParts(piece);
            } else if (piece[1] == SparkPiece) {
                TakeSpark(piece);
            } else if (piece[1] == FlungPiece) {
                TakeFlung(piece);
            } else if (piece[1] == SoundPiece) {
                TakeSound(piece);
            }
        } catch (Exception e) {
            PartSteps.Tell("take a piece of the picture of a round", e);
        }
    }

    private void TakeNames(byte[] piece) {
        var at = 3;
        for (var count = 0; count < piece[2] && at + 2 <= piece.Length; count++) {
            var number = piece[at++];
            var length = piece[at++];
            if (at + length > piece.Length) {
                return;
            }

            _viewSheetNames[number] = Encoding.UTF8.GetString(piece, at, length);
            at += length;
        }
    }

    /// <summary>
    /// Strikes a spark where a hit of the player who plays struck one, of the kind that this game's own part has.
    /// </summary>
    private void TakeSpark(byte[] piece) {
        if (piece.Length < SparkLength || piece[2] != _viewPlace || _ownParts == null || IsMismatched) {
            return;
        }

        var number = ToUShort(piece, 3);
        if (number < _ownParts.Count && _ownParts[number] is { } part && part != null &&
            part.TryGetComponent<TinkEffect>(out var tink) && tink.blockEffect != null) {
            tink.blockEffect.Spawn(
                new Vector3(
                    BitConverter.ToSingle(piece, 5), BitConverter.ToSingle(piece, 9), BitConverter.ToSingle(piece, 13)
                ),
                Quaternion.Euler(0f, 0f, ToAngle(ToUShort(piece, 17)))
            );
        }
    }

    /// <summary>
    /// Lets out the things that flew off in the round, as fast and as large as they went there. They go their own way.
    /// </summary>
    private void TakeFlung(byte[] piece) {
        if (piece[2] != _viewPlace || IsMismatched ||
            FindThrownLook(Encoding.UTF8.GetString(piece, FlungHead, piece[3]), 0) is not { } original) {
            return;
        }

        for (var at = FlungHead + piece[3]; at + FlungLength <= piece.Length; at += FlungLength) {
            var flung = original.Spawn(
                new Vector3(
                    BitConverter.ToSingle(piece, at), BitConverter.ToSingle(piece, at + 4),
                    BitConverter.ToSingle(piece, at + 8)
                ),
                Quaternion.Euler(0f, 0f, ToAngle(ToUShort(piece, at + 12)))
            );
            var size = ToSize(piece, at + 14);
            flung.transform.localScale = new Vector3(size.x, size.y, flung.transform.localScale.z);
            flung.GetComponent<Rigidbody2D>().linearVelocity = ToSize(piece, at + 18);
        }
    }

    /// <summary>
    /// Plays a sound of the round where it is there.
    /// </summary>
    private void TakeSound(byte[] piece) {
        using var reader = new BinaryReader(new MemoryStream(piece, 2, piece.Length - 2));
        if (reader.ReadByte() != _viewPlace) {
            return;
        }

        var name = reader.ReadString();
        if (AudioUtil.FindClip(reader.ReadString(), reader.ReadInt32()) is not { } clip) {
            return;
        }

        var speaker = name.Length > 0 && FindThrownLook(name, 0) is { } original
            ? original.Spawn().GetComponent<AudioSource>()
            : AudioUtil.GetAudioSourceObject(_viewRoot!);
        speaker.transform.position = new Vector3(reader.ReadSingle(), reader.ReadSingle());
        speaker.volume = Mathf.HalfToFloat(reader.ReadUInt16());
        speaker.pitch = Mathf.HalfToFloat(reader.ReadUInt16());
        speaker.PlayOneShot(clip);
    }

    private void TakeParts(byte[] piece) {
        if (piece.Length < PartsHead || piece[8] != _viewPlace || _ownParts == null) {
            return;
        }

        // A place that is not the same in both games would put every figure on the wrong part
        var partCount = piece[9] | piece[10] << 8;
        if (partCount != _ownParts.Count) {
            if (!IsMismatched) {
                IsMismatched = true;
                Logger.Warn($"The watched place has {partCount} parts in the other game and {_ownParts.Count} here");
            }

            return;
        }

        // A piece that was overtaken by a newer one on the way is left out
        var tick = (ushort) (piece[3] | piece[4] << 8);
        if (_anyTick && (short) (tick - _newestTick) < 0) {
            return;
        }

        _anyTick = true;
        _newestTick = tick;
        _cameraTarget = new Vector2(BitConverter.ToSingle(piece, 11), BitConverter.ToSingle(piece, 15));

        var whole = (piece[2] & WholeFlag) != 0;
        if (whole && piece[5] != _wholeTaking) {
            _wholeTaking = piece[5];
            _wholePiecesTaken = 0;
            _wholeListed.Clear();
        }

        var at = PartsHead;
        while (at + 3 <= piece.Length) {
            var number = piece[at] | piece[at + 1] << 8;
            var fields = piece[at + 2];
            at += 3;
            if (whole) {
                _wholeListed.Add(number);
            }

            if (!TakeEntry(number, fields, whole, piece, ref at)) {
                return;
            }
        }

        // Once every piece of the whole picture is in, what it did not list does not show
        if (whole && ++_wholePiecesTaken == piece[7]) {
            foreach (var pair in _figures) {
                if (!_wholeListed.Contains(pair.Key)) {
                    pair.Value.Hide();
                }
            }

            foreach (var number in _shakers.Keys) {
                if (!_wholeListed.Contains(ShakeBit | number)) {
                    Shake(number, Vector2.zero);
                }
            }
        }
    }

    /// <summary>
    /// Takes the entry of a part, and shows it on its figure.
    /// </summary>
    /// <returns>Whether the entry could be read.</returns>
    private bool TakeEntry(int number, byte fields, bool whole, byte[] piece, ref int at) {
        var length = ((fields & PlaceField) != 0 ? 12 : 0) + ((fields & TurnField) != 0 ? 2 : 0) +
                     ((fields & SizeField) != 0 ? 4 : 0) + ((fields & SpriteField) != 0 ? 3 : 0) +
                     ((fields & ColorField) != 0 ? 4 : 0) + ((fields & FlashField) != 0 ? 4 : 0) +
                     ((fields & ParticlesField) != 0 ? 7 : 0);
        if (at + length > piece.Length) {
            return false;
        }

        var start = at;
        at += length;
        string? name = null;
        byte part = 0;
        if ((fields & NameField) != 0) {
            if (at >= piece.Length || at + 2 + piece[at] > piece.Length) {
                return false;
            }

            name = Encoding.UTF8.GetString(piece, at + 1, piece[at]);
            at += 1 + piece[at];
            part = piece[at++];
        }

        if ((number & (ThrownBit | ShakeBit)) == ShakeBit) {
            Shake(number ^ ShakeBit, fields == SizeField ? ToSize(piece, start) : Vector2.zero);
            return true;
        }

        _figures.TryGetValue(number, out var figure);
        if (fields == 0) {
            figure?.Hide();
            return true;
        }

        if (figure == null || figure.Object == null) {
            // A figure is only made from the first entry that says everything about it
            if ((fields & PlaceField) == 0 || (fields & (SpriteField | ParticlesField)) == 0) {
                return true;
            }

            // Each throw is a new thing to the game that sends it, even when it is the same thing of the pool thrown
            // again, so the figure of one put away a while ago shows it rather than a figure being made for each throw
            if ((number & ThrownBit) != 0 && name != null &&
                TryFindPutAwayFigure(name, part, out var was, out var putAway)) {
                _figures.Remove(was);
                figure = putAway;
            } else {
                figure = MakeFigure(number, name, part);
                if (figure == null) {
                    return true;
                }
            }

            _figures[number] = figure;
        }

        var starts = !figure.IsShown;
        if (starts) {
            figure.IsShown = true;
            figure.Object.SetActive(true);
            figure.Placed = false;
        }

        // It is only said of one that does
        if (starts || whole) {
            figure.TargetFlash = Color.clear;
        }

        var read = start;
        if ((fields & PlaceField) != 0) {
            figure.Target = new Vector3(
                BitConverter.ToSingle(piece, read), BitConverter.ToSingle(piece, read + 4),
                BitConverter.ToSingle(piece, read + 8)
            );
            read += 12;
        }

        if ((fields & TurnField) != 0) {
            figure.TargetTurn = ToAngle(ToUShort(piece, read));
            read += 2;
        }

        if ((fields & SizeField) != 0) {
            var size = ToSize(piece, read);
            figure.Transform.localScale = new Vector3(size.x, size.y, figure.Transform.localScale.z);
            read += 4;
        }

        if ((fields & SpriteField) != 0) {
            ShowSprite(figure, piece[read], ToUShort(piece, read + 1));
            read += 3;
        }

        if ((fields & ColorField) != 0) {
            var color = ToColor(piece, read);
            if (figure.Tk != null) {
                figure.Tk.color = color;
            } else if (figure.Sprite != null) {
                figure.Sprite.color = color;
            }

            read += 4;
        }

        if ((fields & FlashField) != 0) {
            figure.TargetFlash = ToColor(piece, read);
            read += 4;
        }

        if ((fields & ParticlesField) != 0 && figure.Particles is { } particles) {
            starts |= piece[read] != figure.Starts;
            figure.Starts = piece[read];
            var emission = particles.emission;
            emission.rateOverTimeMultiplier = Mathf.HalfToFloat(ToUShort(piece, read + 1));
            figure.Lean = new Vector2(ToAngle(ToUShort(piece, read + 3)), ToAngle(ToUShort(piece, read + 5)));
        }

        if (!figure.Placed) {
            figure.Placed = true;
            figure.Put(figure.Target, figure.TargetTurn);
        }

        // From where it is now, as many give off more the farther they went
        if (starts && figure.Particles != null) {
            LastingPiece.Start(figure.Particles);
        }

        return true;
    }

    private static Color32 ToColor(byte[] piece, int at) =>
        new(piece[at], piece[at + 1], piece[at + 2], piece[at + 3]);

    private static Vector2 ToSize(byte[] piece, int at) =>
        new(Mathf.HalfToFloat(ToUShort(piece, at)), Mathf.HalfToFloat(ToUShort(piece, at + 2)));

    /// <summary>
    /// Has the figures of a part, and of what is under it, shake that far each way, or stand still again.
    /// </summary>
    private void Shake(int number, Vector2 far) {
        if (ShakerOf(number) is not { } shaker) {
            return;
        }

        if (far == Vector2.zero) {
            shaker.StopJitter();
            return;
        }

        shaker.config.AmountMin = far;
        shaker.config.AmountMax = far;
        if (!shaker.isActive) {
            shaker.StartJitter();
        }
    }

    /// <summary>
    /// What the figures go under of a part that shakes at times, made the first time it is asked for, or null for a
    /// part that doesn't.
    /// </summary>
    private JitterSelf? ShakerOf(int number) {
        if (_shakers.TryGetValue(number, out var shaker)) {
            return shaker;
        }

        if (number >= _ownParts!.Count || _ownParts[number] is not { } part || part == null ||
            !part.TryGetComponent<JitterSelf>(out var own)) {
            return null;
        }

        var under = new GameObject(part.name + " (Shaking)");
        under.transform.SetParent(_viewRoot!.transform, false);
        shaker = JitterSelf.Add(under, own.Config, own.hookCamera);

        // It looks for what draws under it as it starts, which is not there yet, and would take itself for unseen
        shaker.ignoreVisibility = true;
        return _shakers[number] = shaker;
    }

    /// <summary>
    /// What the figure of a part goes under: what shakes with it, or else the picture itself.
    /// </summary>
    private Transform ParentOf(GameObject look) {
        var shaking = look.GetComponentInParent<JitterSelf>(true);
        for (var number = 0; shaking != null && ShakesUnseen(shaking) && number < _ownParts!.Count; number++) {
            if (_ownParts[number] == shaking.gameObject) {
                return ShakerOf(number)!.transform;
            }
        }

        return _viewRoot!.transform;
    }

    /// <summary>
    /// Finds the figure of a part of a thing thrown out with a name that was put away long enough ago that the game
    /// which sends the picture has forgotten it (<see cref="ThrownGoneAfter"/>).
    /// </summary>
    /// <param name="name">The name of the thing.</param>
    /// <param name="part">Which part of it.</param>
    /// <param name="number">The number that the figure showed.</param>
    /// <param name="figure">The figure.</param>
    /// <returns>Whether one was found.</returns>
    private bool TryFindPutAwayFigure(string name, byte part, out int number, out Figure figure) {
        var now = Time.unscaledTime;
        foreach (var pair in _figures) {
            var found = pair.Value;
            if ((pair.Key & ThrownBit) != 0 && found.Object != null && !found.IsShown &&
                now - found.HiddenAt > ThrownGoneAfter && found.Part == part &&
                string.Equals(found.Name, name, StringComparison.Ordinal)) {
                number = pair.Key;
                figure = found;
                return true;
            }
        }

        number = 0;
        figure = null!;
        return false;
    }

    /// <summary>
    /// Shows a sprite on a figure: one of a sheet of the game's own by its number in the sheet, or one of Unity's own
    /// by its name. A sheet or sprite whose name this game has not been told yet is left as it is until it has been.
    /// </summary>
    private void ShowSprite(Figure figure, byte sheet, ushort sprite) {
        if (sheet == NoSheet || !_viewSheetNames.TryGetValue(sheet, out var name)) {
            return;
        }

        if (figure.Tk != null) {
            if (FindSheet(name, figure.Tk) is not { } collection || sprite >= collection.Count) {
                return;
            }

            if (figure.Tk.Collection != collection || figure.Tk.spriteId != sprite) {
                figure.Tk.SetSprite(collection, sprite);
                RemoveColliders(figure.Object);
            }

            return;
        }

        if (figure.Sprite != null && sprite == NamedSprite && FindUnitySprite(name, figure.Sprite) is { } unitySprite &&
            figure.Sprite.sprite != unitySprite) {
            figure.Sprite.sprite = unitySprite;
        }
    }

    /// <summary>
    /// Finds a sheet of sprites of the game by its name, once for the room: the one the figure already draws from, or
    /// else any loaded.
    /// </summary>
    private tk2dSpriteCollectionData? FindSheet(string name, tk2dBaseSprite current) {
        if (_sheets.TryGetValue(name, out var known)) {
            return known != null ? known : null;
        }

        tk2dSpriteCollectionData? found = null;
        if (current.Collection is { } own && own != null && own.name == name) {
            found = own;
        } else {
            foreach (var sheet in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
                if (sheet != null && sheet.name == name) {
                    found = sheet;
                    break;
                }
            }
        }

        _sheets[name] = found;
        return found;
    }

    /// <summary>
    /// Finds a sprite of Unity's own by its name, once for the room: the one the figure already draws, or else any
    /// loaded.
    /// </summary>
    private Sprite? FindUnitySprite(string name, SpriteRenderer current) {
        if (_unitySprites.TryGetValue(name, out var known)) {
            return known != null ? known : null;
        }

        Sprite? found = null;
        if (current.sprite is { } own && own != null && own.name == name) {
            found = own;
        } else {
            foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>()) {
                if (sprite != null && sprite.name == name) {
                    found = sprite;
                    break;
                }
            }
        }

        _unitySprites[name] = found;
        return found;
    }

    /// <summary>
    /// Makes the figure of a part, from this game's own part of the same number, or of a part of a thing that the place
    /// threw out, from that of a thing of the game with the same name.
    /// </summary>
    private Figure? MakeFigure(int number, string? name, byte part) {
        if (_viewRoot == null || _ownParts == null) {
            return null;
        }

        GameObject? look;
        if ((number & ThrownBit) == 0) {
            look = number < _ownParts.Count ? _ownParts[number] : null;
        } else {
            look = name == null ? null : FindThrownLook(name, part);
        }

        if (look == null) {
            return null;
        }

        var own = Describe(look);
        GameObject copy;
        if (own.Tk is { } tk && tk.Collection is { } sheet && sheet != null) {
            copy = new GameObject { layer = look.layer };
            tk2dBaseSprite.AddComponent<tk2dSprite>(copy, sheet, Mathf.Max(tk.spriteId, 0)).color = tk.color;
            var mesh = copy.GetComponent<MeshRenderer>();
            mesh.sortingLayerID = own.Renderer!.sortingLayerID;
            mesh.sortingOrder = own.Renderer.sortingOrder;
        } else if (own.Sprite is { } original) {
            copy = new GameObject { layer = look.layer };
            var sprite = copy.AddComponent<SpriteRenderer>();
            sprite.sprite = original.sprite;
            sprite.color = original.color;
            sprite.sharedMaterial = original.sharedMaterial;
            sprite.sortingLayerID = original.sortingLayerID;
            sprite.sortingOrder = original.sortingOrder;
            sprite.drawMode = original.drawMode;
            if (original.drawMode != SpriteDrawMode.Simple) {
                sprite.size = original.size;
            }
        } else if (own.Particles != null) {
            copy = HeroCopies.PictureOf(own.Renderer!);
        } else {
            return null;
        }

        copy.name = look.name + " (Watched)";
        copy.transform.SetParent(ParentOf(look), false);

        // A sprite of the game's sheets can come with a body to bump into, which a figure must not have
        RemoveColliders(copy);

        // What sounds for as long as it shows, as a thing thrown out does while it flies
        if (look.TryGetComponent<AudioSource>(out var sound) && sound.loop && sound.clip != null &&
            (sound.playOnAwake || name != null)) {
            var sounds = AudioUtil.AddPositionalSource(copy, sound);
            sounds.clip = sound.clip;
            sounds.volume = sound.volume;
            sounds.loop = true;
            sounds.playOnAwake = true;
            sounds.Play();
        }

        var shows = Describe(copy);
        shows.Renderer!.enabled = true;
        shows.Renderer.forceRenderingOff = false;
        return new Figure {
            Object = copy,
            Transform = copy.transform,
            Renderer = shows.Renderer,
            Tk = shows.Tk,
            Sprite = shows.Sprite,
            Particles = shows.Particles,
            Name = name,
            Part = part
        };
    }

    /// <summary>
    /// Finds a part of a thing of the game with a name, to draw that of a thing that the place threw out like.
    /// </summary>
    private GameObject? FindThrownLook(string name, byte part) {
        if (!_thrownLooks.TryGetValue(name, out var thing)) {
            _thrownLooks[name] = thing = FindThing(name);
        }

        if (thing == null) {
            return null;
        }

        var parts = thing.GetComponentsInChildren<Transform>(true);
        return part < parts.Length ? parts[part].gameObject : null;
    }

    /// <summary>
    /// Finds what the things of a name in the pools of the game are made from. One that this game has thrown out none
    /// of yet may only be found among everything that is loaded.
    /// </summary>
    private static GameObject? FindThing(string name) {
        foreach (var original in ObjectPool.instance.pooledObjects.Keys) {
            if (original != null && NameOf(original) == name) {
                return original;
            }
        }

        foreach (var loaded in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (loaded.transform.parent == null && NameOf(loaded) == name) {
                return loaded;
            }
        }

        return null;
    }

    /// <summary>
    /// Takes away whatever the game put on a figure to bump into.
    /// </summary>
    private static void RemoveColliders(GameObject figure) {
        foreach (var collider in figure.GetComponents<Collider2D>()) {
            Object.Destroy(collider);
        }

        foreach (var collider in figure.GetComponents<Collider>()) {
            Object.Destroy(collider);
        }
    }

    /// <summary>
    /// A flash on its way to another one. It gets stronger at once, as that of a blow does, which is over so soon that
    /// it would hardly be seen otherwise, and weaker bit by bit, in its own colour where it goes out.
    /// </summary>
    private static Color FlashOnTheWay(Color from, Color to, float blend) {
        var strength = Mathf.Lerp(from.a, to.a, blend);
        if (to.a >= from.a || strength - to.a < 1f / byte.MaxValue) {
            return to;
        }

        var flash = to.a > 0f ? to : from;
        flash.a = strength;
        return flash;
    }

    /// <summary>
    /// Moves the figures and the camera towards where they were last said to be, every frame while a round is watched.
    /// </summary>
    public void UpdateView() {
        if (_viewOf == null) {
            return;
        }

        var blend = 1f - Mathf.Exp(-FollowRate * Time.unscaledDeltaTime);
        foreach (var figure in _figures.Values) {
            if (figure.Object == null || !figure.IsShown) {
                continue;
            }

            var position = figure.Transform.position;
            figure.Put(
                (figure.Target - position).sqrMagnitude > JumpAfter * JumpAfter
                    ? figure.Target
                    : Vector3.Lerp(position, figure.Target, blend),
                Mathf.LerpAngle(figure.Turn, figure.TargetTurn, blend)
            );

            if (figure.Flash != figure.TargetFlash) {
                figure.Flash = FlashOnTheWay(figure.Flash, figure.TargetFlash, blend);
                PictureFlash.Set(figure.Renderer, figure.Flash);
            }
        }

        if (_cameraTarget is { } target) {
            Camera = Camera is { } camera && (target - camera).sqrMagnitude <= JumpAfter * JumpAfter * 16f
                ? Vector2.Lerp(camera, target, blend)
                : target;
        }
    }

    #endregion
}
