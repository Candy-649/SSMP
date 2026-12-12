using SSMP.Internals;
using SSMP.Networking.Packet;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The tear of the Seafarer crest out of the creature that one of its slashes hooked (the hero's 'Crest Attacks' FSM,
/// "Tear"): the slash of the tear itself, or the great one in its place that the second form of the crest has a few of
/// ("Tear Type?", "Tear Heavy"). Which of the two it is only that player's game knows.
/// </summary>
internal class SeafarerTear : SlashBase {
    /// <summary>
    /// The great tear under the hero. The game switches it off before each tear and on again for a great one, in both
    /// cases before the clip of the tear starts.
    /// </summary>
    private const string HeavyPath = "Attacks/Seafarer/Slash Tear Heavy";

    /// <summary>
    /// How long the copy of a great tear stays, in seconds: longer than its animation and its sounds last.
    /// </summary>
    private const float HeavyStaysFor = 5f;

    /// <summary>
    /// What the great tear has for the player whose it is: the stop of their game, the blow at the creature, and the
    /// two glows that are many times larger than the view.
    /// </summary>
    private static readonly string[] OwnParts = ["freezer", "enemy damager", "haze1 (1)", "haze1 (2)"];

    /// <summary>
    /// Which tear it is when it is not a great one.
    /// </summary>
    private readonly SlashType _type;

    /// <param name="type">Which tear it is when it is not a great one.</param>
    public SeafarerTear(SlashType type) {
        _type = type;
    }

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        var heavy = HeroController.instance.transform.Find(HeavyPath);
        var isHeavy = heavy.gameObject.activeSelf;

        var packet = new Packet();
        packet.WriteBitFlag(GetSlashEffects());
        packet.Write(isHeavy);
        if (isHeavy) {
            var crestAttacks = HeroController.instance.gameObject.LocateMyFSM("Crest Attacks");
            packet.Write(crestAttacks.FsmVariables.FindFsmBool("Is Alt").Value);
            packet.Write(heavy.localPosition.x);
            packet.Write(heavy.localPosition.y);
        }

        return packet.ToArray();
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var packet = new Packet(effectInfo!);
        var slashEffects = packet.ReadBitFlag<SlashEffect>();
        if (!packet.ReadBool()) {
            Play(playerObject, _type, crestType, slashEffects);
            return;
        }

        PlayHeavy(playerObject, packet.ReadBool(), packet.ReadFloat(), packet.ReadFloat());
    }

    /// <summary>
    /// Plays a great tear on the character of another player.
    /// </summary>
    /// <param name="playerObject">The character.</param>
    /// <param name="isAlt">Whether it is the one that goes the other way.</param>
    /// <param name="x">Where it is on the character, across.</param>
    /// <param name="y">Where it is on the character, up.</param>
    private static void PlayHeavy(GameObject playerObject, bool isAlt, float x, float y) {
        var attacks = playerObject.FindGameObjectInChildren("Attacks");
        var heavy = HeroController.instance.transform.Find(HeavyPath);
        if (attacks == null || heavy == null) {
            Logger.Warn("Could not find the great tear of the Seafarer crest, or where it goes on the character");
            return;
        }

        // Copied switched off, as the hero's own is as the game makes it
        var copy = HeroCopies.Make(heavy.gameObject, attacks.transform);
        copy.name = "Slash Tear Heavy (copy)";
        copy.transform.localPosition = new Vector3(x, y, copy.transform.localPosition.z);
        copy.GetComponent<CameraControlAnimationEvents>().IsActive = false;
        foreach (var part in OwnParts) {
            Object.DestroyImmediate(copy.transform.Find(part).gameObject);
        }

        copy.SetActive(true);
        copy.GetComponent<Animator>().Play(isAlt ? "Alt" : "Regular", 0, 0f);
        copy.DestroyAfterTime(HeavyStaysFor);
    }
}
