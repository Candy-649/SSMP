using System;
using System.Collections.Generic;
using System.IO;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// Shows the Knight on the character of another player who plays him, as their updates say (see
/// <see cref="KnightLook"/>). The character's own body plays his clips, so that all that goes by it, like hiding it,
/// goes on as before; every other piece is a copy of the picture alone, under the character, or in the room for what
/// doesn't go along with him.
/// </summary>
internal class KnightShown : MonoBehaviour {
    /// <summary>
    /// The clip of Hornet that the character plays as its player goes back to her, until it is said what she plays.
    /// </summary>
    private const string HornetClipName = "Idle";

    /// <summary>
    /// The name under which the slashes of the Knight are, which are drawn as strongly as those of any player (see
    /// <see cref="TeammateEffects"/>).
    /// </summary>
    private const string SlashesName = "Attacks";

    /// <summary>
    /// For how long a piece in the room goes on the way that it was going without a word of it, in seconds: a few
    /// updates.
    /// </summary>
    private const float GoesOnFor = 0.05f;

    /// <summary>
    /// The least time between two words of a piece in the room that its speed is taken from, in seconds: two updates
    /// that arrive in one frame say nothing of it.
    /// </summary>
    private const float LeastBetween = 0.005f;

    /// <summary>
    /// The copies that show, by the place of the piece and the number of the thing that it is of.
    /// </summary>
    private readonly Dictionary<int, Copy> _shown = new();

    /// <summary>
    /// The copies that are put away until their piece shows again, by its place.
    /// </summary>
    private readonly Dictionary<int, Stack<Copy>> _away = new();

    /// <summary>
    /// The copies that go away now, kept so that the list is not made each time.
    /// </summary>
    private readonly List<int> _going = [];

    /// <summary>
    /// What the copies that go along with the character are under, and those that are in the room.
    /// </summary>
    private Transform _onCharacter = null!, _inRoom = null!;

    /// <summary>
    /// The body of the character.
    /// </summary>
    private tk2dSpriteAnimator _body = null!;

    /// <summary>
    /// How many clips his body had started by the newest word of it, counted round, or null before any.
    /// </summary>
    private byte? _bodyStarts;

    /// <summary>
    /// Whether his body flashes, or has a colour of its own.
    /// </summary>
    private bool _flashes, _hasColour;

    /// <summary>
    /// How many words of him were heard, counted round, by which the pieces that the newest one said are known.
    /// </summary>
    private int _heard;

    /// <summary>
    /// What is set on one renderer alone.
    /// </summary>
    private MaterialPropertyBlock _block = null!;

    /// <summary>
    /// Whether the character shows the Knight.
    /// </summary>
    public bool IsOn { get; private set; }

    /// <summary>
    /// Whether his game doesn't draw his body now, so that that of the character is not drawn either.
    /// </summary>
    public bool HidesBody { get; private set; }

    /// <summary>
    /// What the copies that don't go along with the character are under.
    /// </summary>
    public GameObject PiecesInRoom => _inRoom.gameObject;

    private void Awake() {
        _body = GetComponent<tk2dSpriteAnimator>();
        _block = new MaterialPropertyBlock();
        _onCharacter = new GameObject("Knight Pieces").transform;
        _onCharacter.SetParent(transform, false);
        _inRoom = new GameObject("Knight Pieces In The Room").transform;
        DontDestroyOnLoad(_inRoom.gameObject);
    }

    private void OnDestroy() {
        if (_inRoom != null) {
            Destroy(_inRoom.gameObject);
        }
    }

    /// <summary>
    /// Shows him as an update of his player says.
    /// </summary>
    public void Show(BinaryReader reader) {
        if (!IsOn) {
            IsOn = true;
            _bodyStarts = null;
            _onCharacter.gameObject.SetActive(true);
            _inRoom.gameObject.SetActive(true);
            Logger.Info("[Looks] The character shows the Knight");
        }

        _heard++;
        ShowBody(reader);
        while (reader.BaseStream.Position < reader.BaseStream.Length) {
            ShowPiece(reader);
        }

        foreach (var pair in _shown) {
            if (pair.Value.Heard != _heard) {
                _going.Add(pair.Key);
            }
        }

        foreach (var key in _going) {
            PutAway(key);
        }

        _going.Clear();
    }

    /// <summary>
    /// Has the character show Hornet again. Nothing of him is left, not even the particles that were still out: the
    /// character may be in another room by the time it shows him again.
    /// </summary>
    public void End() {
        IsOn = false;
        foreach (var key in new List<int>(_shown.Keys)) {
            PutAway(key);
        }

        _onCharacter.gameObject.SetActive(false);
        _inRoom.gameObject.SetActive(false);

        SetFlash(null);
        SetColour(null);
        SetHidden(false);
        _body.Play(HornetClipName);
        Logger.Info("[Looks] The character shows Hornet again");
    }

    /// <summary>
    /// Shows his body.
    /// </summary>
    private void ShowBody(BinaryReader reader) {
        var says = (KnightLook.BodySays) reader.ReadByte();
        var starts = reader.ReadByte();
        var clip = reader.ReadByte();
        var frame = reader.ReadByte();
        if (starts != _bodyStarts) {
            _bodyStarts = starts;
            Play(_body, KnightPieces.BodyPlace, clip, frame);
        }

        SetFlash((says & KnightLook.BodySays.Flashes) != 0 ? KnightLook.ReadColour(reader) : null);
        SetColour((says & KnightLook.BodySays.HasColour) != 0 ? KnightLook.ReadColour(reader) : null);
        SetHidden((says & KnightLook.BodySays.IsDrawn) == 0);
    }

    /// <summary>
    /// Has the body of the character flash up, as strongly as the colour is opaque, or not any more for null.
    /// </summary>
    private void SetFlash(Color? colour) {
        if (colour == null && !_flashes) {
            return;
        }

        _flashes = colour != null;
        var body = GetComponent<MeshRenderer>();
        body.GetPropertyBlock(_block);
        _block.SetFloat(KnightLook.FlashAmountId, colour?.a ?? 0f);
        _block.SetColor(KnightLook.FlashColourId, colour ?? Color.white);
        body.SetPropertyBlock(_block);
    }

    /// <summary>
    /// Gives the body of the character a colour, or none any more for null.
    /// </summary>
    private void SetColour(Color? colour) {
        if (colour == null && !_hasColour) {
            return;
        }

        _hasColour = colour != null;
        GetComponent<tk2dBaseSprite>().color = colour ?? Color.white;
    }

    /// <summary>
    /// Hides the body of the character, or shows it again unless something else hides it.
    /// </summary>
    private void SetHidden(bool hidden) {
        if (HidesBody != hidden) {
            HidesBody = hidden;
            HeroChildEffects.ShowBodyUnlessHidden(gameObject);
        }
    }

    /// <summary>
    /// Shows a piece of him, or of a thing that he let out.
    /// </summary>
    private void ShowPiece(BinaryReader reader) {
        var says = (KnightLook.PieceSays) reader.ReadUInt16();
        var place = (int) (says & KnightLook.PieceSays.Place);
        var number = (says & KnightLook.PieceSays.IsOfAThing) != 0 ? reader.ReadUInt16() : 0;

        var key = number << 12 | place;
        var isNew = !_shown.TryGetValue(key, out var copy);
        if (isNew) {
            copy = _away.TryGetValue(place, out var away) && away.Count > 0 ? away.Pop() : new Copy(place);
            _shown[key] = copy;
        }

        copy!.Heard = _heard;

        byte starts = 0, clip = KnightLook.NoClip, frame = 0;
        if (copy.Sound is { } sound) {
            starts = reader.ReadByte();
            sound.volume = Mathf.HalfToFloat(reader.ReadUInt16());
        } else if (copy.Animator != null) {
            starts = reader.ReadByte();
            clip = reader.ReadByte();
            frame = reader.ReadByte();
        } else if (copy.Particles is { } particles) {
            starts = reader.ReadByte();
            var emission = particles.emission;
            emission.rateOverTimeMultiplier = Mathf.HalfToFloat(reader.ReadUInt16());
        }

        var inTheRoom = (says & KnightLook.PieceSays.InTheRoom) != 0;
        if (isNew || inTheRoom != copy.IsInTheRoom) {
            copy.IsInTheRoom = inTheRoom;
            copy.WasAt = null;
            copy.Object.transform.SetParent(inTheRoom ? _inRoom : _onCharacter, false);
        }

        if (copy.Sound == null) {
            copy.Put((says & KnightLook.PieceSays.IsMoved) != 0 ? PiecePlace.Read(reader) : copy.AsMade.At);
            copy.SetColour(
                (says & KnightLook.PieceSays.HasColour) != 0 ? KnightLook.ReadColour(reader) : copy.AsMade.Colour
            );
        }

        if (isNew || starts != copy.Starts) {
            copy.Starts = starts;
            copy.Start();
            if (copy.Animator is { } animator) {
                Play(animator, place, clip, frame);
            }
        }
    }

    /// <summary>
    /// Plays a clip from the library that a piece plays from.
    /// </summary>
    private static void Play(tk2dSpriteAnimator animator, int place, byte clip, byte frame) {
        if (clip == KnightLook.NoClip) {
            return;
        }

        var library = KnightPieces.Originals![place].GetComponent<tk2dSpriteAnimator>().Library;
        animator.PlayFromFrame(library.clips[clip], frame);
    }

    /// <summary>
    /// Puts a copy away until its piece shows again. Particles that are out already go on.
    /// </summary>
    private void PutAway(int key) {
        if (!_shown.Remove(key, out var copy)) {
            return;
        }

        if (copy.Particles is { } particles) {
            particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        } else {
            copy.Object.SetActive(false);
        }

        if (!_away.TryGetValue(copy.Place, out var away)) {
            _away[copy.Place] = away = new Stack<Copy>();
        }

        away.Push(copy);
    }

    private void LateUpdate() {
        // What flies through the room goes on between two words of it
        foreach (var copy in _shown.Values) {
            if (copy.IsInTheRoom) {
                copy.GoOn();
            }
        }
    }

    /// <summary>
    /// The copy of a piece.
    /// </summary>
    private sealed class Copy {
        /// <summary>
        /// The place of the piece among all of them.
        /// </summary>
        public readonly int Place;

        /// <summary>
        /// The object.
        /// </summary>
        public readonly GameObject Object;

        /// <summary>
        /// What draws it, or null for a sound.
        /// </summary>
        private readonly Renderer? _renderer;

        /// <summary>
        /// What plays its clips, or null for one without any.
        /// </summary>
        public readonly tk2dSpriteAnimator? Animator;

        /// <summary>
        /// Its particles, or null for one without any.
        /// </summary>
        public readonly ParticleSystem? Particles;

        /// <summary>
        /// The sound, which is heard from where the character is, or null for one that is drawn.
        /// </summary>
        public readonly AudioSource? Sound;

        /// <summary>
        /// How the mod made the piece, for one that is drawn.
        /// </summary>
        public readonly KnightLook.PieceAsMade AsMade;

        /// <summary>
        /// How many clips the piece had started, or how many times its particles or its sound had, by the newest word
        /// of it.
        /// </summary>
        public byte Starts;

        /// <summary>
        /// Which word of the player said it last.
        /// </summary>
        public int Heard;

        /// <summary>
        /// Whether it is in the room, and doesn't go along with the character.
        /// </summary>
        public bool IsInTheRoom;

        /// <summary>
        /// Where it was in the room by the newest word of it, or null before one.
        /// </summary>
        public Vector3? WasAt;

        /// <summary>
        /// When that word came, and how fast it was going.
        /// </summary>
        private float _wasAtTime;
        private Vector3 _speed;

        public Copy(int place) {
            Place = place;
            if (KnightPieces.Originals![place] is AudioSource sound) {
                Object = new GameObject(sound.name);
                Sound = AudioUtil.AddPositionalSource(Object);
                Sound.clip = sound.clip;
                Sound.loop = sound.loop;
                return;
            }

            var original = (Renderer) KnightPieces.Originals[place];
            AsMade = new KnightLook.PieceAsMade(original, original.transform.root);
            Object = HeroCopies.PictureOf(original);
            _renderer = Object.GetComponent<Renderer>();
            Object.TryGetComponent(out Animator);
            Object.TryGetComponent(out Particles);

            // What is said of its colour has in it already what its material multiplies it with
            if (_renderer is SpriteRenderer && KnightLook.TintOf(_renderer) != Color.white) {
                _renderer.material.SetColor(KnightLook.TintId, Color.white);
            }

            // It plays when it is told to, and not by itself as it comes
            if (Animator != null) {
                Animator.playAutomatically = false;
            }

            if (Particles is { } particles) {
                var main = particles.main;
                main.playOnAwake = false;
                main.stopAction = ParticleSystemStopAction.None;
                var emission = particles.emission;
                emission.enabled = true;
            }

            // The slashes, and what flies, are drawn as they are, and what glows and smokes as the local player chose
            var isThrown = original.transform.root.gameObject != KnightPieces.KnightOriginal && Animator != null;
            if (!isThrown && (original.transform.parent == null || original.transform.parent.name != SlashesName)) {
                TeammateEffects.FaintEachTime(Object);
            }
        }

        /// <summary>
        /// Brings it out.
        /// </summary>
        public void Start() {
            Object.SetActive(true);
            if (Sound is { } sound) {
                sound.Play();
                return;
            }

            _renderer!.enabled = true;
            if (Particles is { } particles) {
                particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                particles.Play(false);
            }
        }

        /// <summary>
        /// Puts it where a word of it says.
        /// </summary>
        public void Put(PiecePlace at) {
            var transform = Object.transform;
            transform.localScale = new Vector3(at.Size.x, at.Size.y, transform.localScale.z);
            transform.localRotation = at.Turn;
            transform.localPosition = at.At;
            if (!IsInTheRoom) {
                return;
            }

            var since = Time.time - _wasAtTime;
            if (WasAt is not { } before) {
                _speed = Vector3.zero;
            } else if (since >= LeastBetween) {
                _speed = (at.At - before) / since;
            } else {
                return;
            }

            WasAt = at.At;
            _wasAtTime = Time.time;
        }

        /// <summary>
        /// Has it go on through the room the way that it was going.
        /// </summary>
        public void GoOn() {
            if (WasAt is { } at) {
                Object.transform.localPosition = at + _speed * Mathf.Min(Time.time - _wasAtTime, GoesOnFor);
            }
        }

        /// <summary>
        /// Gives it a colour.
        /// </summary>
        public void SetColour(Color32 colour) {
            if (_renderer is SpriteRenderer picture) {
                picture.color = colour;
            } else if (Object.TryGetComponent<tk2dBaseSprite>(out var sprite)) {
                sprite.color = colour;
            }
        }
    }
}
