using System;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The line of the linecaster on the character of another player, from the hand to the copy of their lure (see
/// <see cref="LureState"/>). The game draws it from the hero's hand to its own lure: slack while the lure flies, a
/// curve whose middle and end follow the lure, and taut while it is in the water, a thread that the tool state machine
/// of the hero turns towards the lure and stretches to it every frame. The copies of both on the character are switched
/// on and off as the thrower's are (see HeroChildEffects), and this aims them at the thrower's lure here the way the
/// game aims its own (USER 12-17 "都加").
/// </summary>
internal class LinecasterLine : MonoBehaviour {
    /// <summary>
    /// The name of the slack line.
    /// </summary>
    public const string LooseName = "Linecaster Thread Loose";

    /// <summary>
    /// The name of the taut line.
    /// </summary>
    public const string TautName = "Linecaster Thread Taut";

    /// <summary>
    /// The path of the slack line under the hero.
    /// </summary>
    public const string LoosePath = "Tool Effects/" + LooseName;

    /// <summary>
    /// The path of the taut line under the hero.
    /// </summary>
    public const string TautPath = "Tool Effects/" + TautName;

    /// <summary>
    /// The name of the thing a lure is copied from.
    /// </summary>
    private const string LureName = "Linecaster Lure";

    /// <summary>
    /// The name of the place on the lure that the line is tied to.
    /// </summary>
    private const string AttachPointName = "Thread Attach Point";

    /// <summary>
    /// The character of the player whose line this is.
    /// </summary>
    [NonSerialized]
    public GameObject? Character;

    /// <summary>
    /// The place of the lure that the slack line was told to follow last.
    /// </summary>
    private Transform? _followed;

    private void OnDisable() {
        _followed = null;
    }

    private void LateUpdate() {
        if (Character == null || ThrownTool.CopyOf(Character, LureName) is not { } lure ||
            lure.FindGameObjectInChildren(AttachPointName) is not { } point) {
            return;
        }

        var attach = point.transform;
        if (name == LooseName) {
            // As the hero's tool state machine has its own follow the lure as it throws it ("Caster Throw")
            if (attach != _followed) {
                _followed = attach;
                BroadcastMessage("SetTarget", attach.gameObject, SendMessageOptions.DontRequireReceiver);
            }

            return;
        }

        // As the hero's tool state machine turns and stretches its own while the lure is in the water ("Caster
        // Fishing"): towards the lure, the other way round for a hero that faces right, and as long as the way to it
        var position = transform.position;
        var angle = Mathf.Atan2(attach.position.y - position.y, attach.position.x - position.x) * Mathf.Rad2Deg;
        transform.eulerAngles = new Vector3(0f, 0f, angle + (Character.transform.lossyScale.x > 0f ? 0f : 180f));
        var scale = transform.localScale;
        transform.localScale = new Vector3(Vector3.Distance(position, attach.position), scale.y, scale.z);
    }
}
