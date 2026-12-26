using SSMP.Ui.Resources;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The Knight wrapped in silk, as the first game draws him caught in a web: he struggles in it, and then cuts himself
/// free with his nail. Shown in place of a player who plays the Knight as the line of a teammate pulls them up (see
/// Tools.LinecasterPull; the user, 12-25). KnightInSilksong has none of these pictures, as the first game keeps them
/// with the one room that he is caught in, so they come with this mod.
/// </summary>
internal sealed class WebbedKnight {
    /// <summary>
    /// A frame: where it is on the picture that holds them all, from its lower left corner, and where the place of the
    /// Knight is on the frame, from the frame's lower left corner, all in pixels.
    /// </summary>
    private readonly struct Frame(int x, int y, int width, int height, float originX, float originY) {
        /// <summary>
        /// Makes the sprite of the frame.
        /// </summary>
        public Sprite MakeSprite(Texture2D picture) {
            return Sprite.Create(
                picture, new Rect(x, y, width, height), new Vector2(originX / width, originY / height), PixelsPerUnit
            );
        }
    }

    /// <summary>
    /// The pixels of a frame that make a unit, as the first game draws them.
    /// </summary>
    private const float PixelsPerUnit = 64f;

    /// <summary>
    /// The frames that he struggles in, round and round ("Web Struggle" of the first game).
    /// </summary>
    private static readonly Frame[] StruggleFrames = [
        new(0, 1, 103, 126, 24f, 71f),
        new(105, 0, 113, 127, 26f, 74f),
        new(220, 1, 92, 126, 23f, 72f),
        new(314, 0, 107, 127, 24f, 72f)
    ];

    /// <summary>
    /// The frames that he cuts himself free in, once ("Web Cut" of the first game).
    /// </summary>
    private static readonly Frame[] CutFrames = [
        new(0, 129, 662, 362, 325f, 187f),
        new(664, 314, 180, 177, 95f, 92f),
        new(664, 146, 164, 166, 97f, 84f),
        new(423, 10, 96, 117, 30f, 59f),
        new(521, 0, 87, 127, 33f, 64f)
    ];

    /// <summary>
    /// How many frames of the struggle go by in a second, as in the first game.
    /// </summary>
    private const float StrugglesPerSecond = 12f;

    /// <summary>
    /// How many frames of the cut go by in a second: 15 in the first game, which was too fast to see as he falls (the
    /// user, 12-25).
    /// </summary>
    private const float CutsPerSecond = 9f;

    /// <summary>
    /// The sprites of the frames, once made: those of the struggle, and those of the cut.
    /// </summary>
    private static Sprite[]? _struggle, _cut;

    /// <summary>
    /// What shows him.
    /// </summary>
    private readonly SpriteRenderer _renderer;

    /// <summary>
    /// When he was first shown, and when he started to cut himself free, or null while he struggles.
    /// </summary>
    private readonly float _since;
    private float? _cutSince;

    /// <summary>
    /// Whether he is through with cutting himself free.
    /// </summary>
    public bool IsFree => _cutSince is { } since && Time.time - since >= CutFrames.Length / CutsPerSecond;

    /// <summary>
    /// Brings him out.
    /// </summary>
    /// <param name="toTheRight">Whether he goes to the right, which he then leans and faces.</param>
    public WebbedKnight(bool toTheRight) {
        var picture = TextureManager.KnightWebbed;
        _struggle ??= System.Array.ConvertAll(StruggleFrames, frame => frame.MakeSprite(picture));
        _cut ??= System.Array.ConvertAll(CutFrames, frame => frame.MakeSprite(picture));

        var shown = new GameObject("Webbed Knight");
        shown.transform.localScale = new Vector3(toTheRight ? 1f : -1f, 1f, 1f);
        _renderer = shown.AddComponent<SpriteRenderer>();
        _since = Time.time;
    }

    /// <summary>
    /// Has him start to cut himself free, if he hasn't yet.
    /// </summary>
    public void Cut() {
        _cutSince ??= Time.time;
    }

    /// <summary>
    /// Shows him at the place of the character whom he stands for, with the frame of now.
    /// </summary>
    public void ShowAt(Vector3 place) {
        // The room that he was in takes him along as it goes
        if (_renderer == null) {
            return;
        }

        _renderer.transform.position = place;
        _renderer.sprite = _cutSince is { } since
            ? _cut![Mathf.Min((int) ((Time.time - since) * CutsPerSecond), _cut.Length - 1)]
            : _struggle![(int) ((Time.time - _since) * StrugglesPerSecond) % _struggle.Length];
    }

    /// <summary>
    /// Takes him away.
    /// </summary>
    public void End() {
        if (_renderer != null) {
            Object.Destroy(_renderer.gameObject);
        }
    }
}
