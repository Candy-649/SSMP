using System.IO;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The pins - the straight pin, each of the three pins and the long pin - which fly straight, stick in walls, break, and
/// are turned away: by a tink, which they wait at the wall of until it turns them, by an enemy that blocks them, by a
/// wind, by something that deflects them, and back again by the thrower's attack. Each turn rolls where the pin goes,
/// and what turns it is only known to the thrower's game, so a copy turns by nothing by itself: the thrower's game sends
/// where the pin is and how it flies after each turn, and the copy only flies on until then. A pin that strikes an enemy
/// and a pin that breaks do so on the copy as the thrower's did, and when a stuck pin breaks is the thrower's game's.
/// </summary>
internal class PinState : IToolState {
    /// <summary>
    /// The single instance.
    /// </summary>
    public static readonly PinState Instance = new();

    /// <summary>
    /// The way a pin breaks when it shatters.
    /// </summary>
    public const byte Shatters = 0;

    /// <summary>
    /// The way a pin breaks when it strikes an enemy, which a pin that strikes once is gone with.
    /// </summary>
    public const byte Strikes = 1;

    /// <summary>
    /// Whether a copy is striking an enemy the way of the thrower's pin, which is the only way it strikes one.
    /// </summary>
    public static bool IsApplying { get; private set; }

    /// <inheritdoc/>
    public void PrepareCopyPrefab(GameObject copyPrefab) {
    }

    /// <inheritdoc/>
    public void PrepareCopy(GameObject copy, GameObject character, bool poisoned) {
        // A copy never breaks by its own time: the thrower's pin gets a new time with each turn, which the copy doesn't
        // make, and the break of the thrower's comes from their game. With the time it came out with, a copy broke in
        // the air while the thrower's pin, struck back, flew on (review of e344a47)
        copy.GetComponent<ToolPin>().breakTimer = 0f;
    }

    /// <inheritdoc/>
    public bool IsSettled(GameObject thing) {
        return true;
    }

    /// <inheritdoc/>
    public byte[] Write(GameObject thing) {
        var pin = thing.GetComponent<ToolPin>();
        var body = pin.rigidBody;
        var clip = pin.animator.CurrentClip;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(pin.tinked);
        writer.Write(pin.rebounded);
        writer.Write(pin.wasDeflected);
        // A pin that broke stands still too, and is not stuck: one thrown into the wall from up close broke before the
        // partner was told of it, and the copy stuck in the wall first (review of e344a47)
        writer.Write(body.bodyType == RigidbodyType2D.Kinematic && !pin.isBroken);
        writer.Write(body.gravityScale);
        writer.Write((byte) body.constraints);
        writer.Write(pin.boxCollider.enabled);
        writer.Write(pin.reboundBox != null && pin.reboundBox.activeSelf);
        writer.Write(pin.faceAngle != null && pin.faceAngle.enabled);
        writer.Write(clip != null ? clip.name : "");
        writer.Write(thing.transform.localScale.x);
        writer.Flush();
        return stream.ToArray();
    }

    /// <inheritdoc/>
    public void Apply(GameObject copy, byte[] state) {
        using var reader = new BinaryReader(new MemoryStream(state));
        var tinked = reader.ReadBoolean();
        var rebounded = reader.ReadBoolean();
        var deflected = reader.ReadBoolean();
        var stuck = reader.ReadBoolean();
        var gravityScale = reader.ReadSingle();
        var constraints = (RigidbodyConstraints2D) reader.ReadByte();
        var flies = reader.ReadBoolean();
        var reboundBox = reader.ReadBoolean();
        var facesAngle = reader.ReadBoolean();
        var clip = reader.ReadString();
        var scaleX = reader.ReadSingle();

        // The thrower's pin broke on the same frame, which came first
        var pin = copy.GetComponent<ToolPin>();
        if (pin.isBroken) {
            return;
        }

        var body = pin.rigidBody;
        var turned = tinked != pin.tinked || rebounded != pin.rebounded || deflected != pin.wasDeflected;
        var sticks = stuck && body.bodyType != RigidbodyType2D.Kinematic;

        // What the pin does as it sticks in the wall, where the thrower's stuck
        if (sticks) {
            pin.Thunk();
        }

        pin.tinked = tinked;
        pin.rebounded = rebounded;
        pin.wasDeflected = deflected;
        body.bodyType = stuck ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
        body.gravityScale = gravityScale;
        body.constraints = constraints;
        pin.boxCollider.enabled = flies;
        if (pin.reboundBox != null) {
            pin.reboundBox.SetActive(reboundBox);
        }

        if (pin.faceAngle != null) {
            pin.faceAngle.enabled = facesAngle;
        }

        var scale = copy.transform.localScale;
        copy.transform.localScale = new Vector3(scaleX, scale.y, scale.z);
        if (clip.Length > 0 && (pin.animator.CurrentClip == null || pin.animator.CurrentClip.name != clip)) {
            pin.animator.Play(clip);
        }

        if (turned || sticks) {
            var place = copy.transform.position;
            Logger.Info(
                $"[Tools] The copy of the partner's '{copy.name}' " +
                (sticks ? "sticks in the wall" : tinked ? "is turned away" : rebounded ? "is struck back" : "is deflected") +
                $" as theirs was, at ({place.x:0.00}, {place.y:0.00}), moving ({body.linearVelocity.x:0.0}, " +
                $"{body.linearVelocity.y:0.0})"
            );
        }
    }

    /// <inheritdoc/>
    public void Break(GameObject copy, byte how) {
        var pin = copy.GetComponent<ToolPin>();
        if (how == Shatters) {
            pin.Break();
            return;
        }

        IsApplying = true;
        try {
            pin.HitEnemy();
        } finally {
            IsApplying = false;
        }
    }
}
