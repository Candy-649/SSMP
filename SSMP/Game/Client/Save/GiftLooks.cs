using GlobalEnums;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What shows of a gift on the characters of the players (see CoopSave.Gifts): the thing in the hand of the one who
/// gives it away, and the button that hands it over, over the head of the one it would go to. Gone with the character
/// as that one is put away, whose object another player's may be next.
/// </summary>
internal sealed class GiftLooks : MonoBehaviour {
    /// <summary>
    /// The name of the object of the thing in hand.
    /// </summary>
    private const string InHandName = "Gift In Hand";

    /// <summary>
    /// Where the thing in hand is on a character, who faces left, and how high it is.
    /// </summary>
    private static readonly Vector3 InHandPlace = new(-0.55f, -0.35f, -0.01f);

    /// <inheritdoc cref="InHandPlace"/>
    private const float InHandHeight = 0.75f;

    /// <summary>
    /// Where the button is over a character, above the name, and how high it is.
    /// </summary>
    private static readonly Vector3 ButtonPlace = new(0f, 2.4f, 0f);

    /// <inheritdoc cref="ButtonPlace"/>
    private const float ButtonHeight = 0.7f;

    /// <summary>
    /// Shows a thing in the hand of a character, in place of what was in it, or nothing.
    /// </summary>
    public static void ShowInHand(GameObject character, CollectableItem? thing) {
        if (character.transform.Find(InHandName) is { } old) {
            old.name = "";
            Destroy(old.gameObject);
        }

        if (thing == null) {
            return;
        }

        var shown = new GameObject(InHandName, typeof(SpriteRenderer), typeof(GiftLooks)) { layer = character.layer };
        var look = shown.GetComponent<SpriteRenderer>();
        look.sprite = thing.GetIcon(CollectableItem.ReadSource.Inventory);
        shown.transform.SetParent(character.transform, false);
        shown.transform.localPosition = InHandPlace;
        shown.transform.localScale = Vector3.one * (InHandHeight / look.sprite.bounds.size.y);
    }

    /// <summary>
    /// Shows the button that strikes over the head of a character: a copy of one of the inventory, with the letter of a
    /// key on it where the player plays with a keyboard.
    /// </summary>
    public static GameObject ShowButton(ActionButtonIcon like, Transform character) {
        var button = Instantiate(like.gameObject, character, false);
        button.AddComponent<GiftLooks>();
        button.transform.localPosition = ButtonPlace;
        var icon = button.GetComponent<ActionButtonIcon>();
        icon.liveUpdate = true;
        icon.SetAction(HeroActionButton.ATTACK);
        var height = button.GetComponent<SpriteRenderer>().sprite.bounds.size.y;
        button.transform.localScale = Vector3.one * (ButtonHeight / height);
        foreach (var part in button.GetComponentsInChildren<Transform>(true)) {
            part.gameObject.layer = character.gameObject.layer;
        }

        return button;
    }

    private void OnDisable() => Destroy(gameObject);
}
