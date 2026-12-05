using System;
using SSMP.Ui.Resources;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Component;

/// <inheritdoc cref="IInputComponent" />
internal class InputComponent : Component, IInputComponent {
    /// <summary>
    /// The default width of the component.
    /// </summary>
    protected const float DefaultWidth = 240f;

    /// <summary>
    /// The default height of the component.
    /// </summary>
    public const float DefaultHeight = 38f;

    /// <summary>
    /// The margin of the text with the borders of the component.
    /// </summary>
    private const float TextMargin = 5f;

    /// <summary>
    /// The background sprites.
    /// </summary>
    private readonly MultiStateSprite _bgSprite;

    /// <summary>
    /// The Unity InputField component. 
    /// </summary>
    protected readonly InputField InputField;

    /// <summary>
    /// The Unity Text component.
    /// </summary>
    protected readonly Text Text;

    /// <summary>
    /// The Unity Image component.
    /// </summary>
    protected readonly Image Image;

    /// <summary>
    /// Whether this input field is interactable.
    /// </summary>
    protected bool Interactable;

    /// <summary>
    /// The action to execute when the input changes.
    /// </summary>
    private Action<string>? _onChange;

    public InputComponent(
        ComponentGroup componentGroup,
        Vector2 position,
        string defaultValue,
        string placeholderText,
        int characterLimit = 0,
        InputField.CharacterValidation characterValidation = InputField.CharacterValidation.None,
        InputField.OnValidateInput? onValidateInput = null
    ) : this(
        componentGroup,
        position,
        new Vector2(DefaultWidth, DefaultHeight),
        defaultValue,
        placeholderText,
        CenteredMenuStyle.InputSprites,
        Resources.FontManager.UIFontRegular,
        UiManager.NormalFontSize,
        characterLimit,
        characterValidation,
        onValidateInput
    ) {
    }

    public InputComponent(
        ComponentGroup componentGroup,
        Vector2 position,
        Vector2 size,
        string defaultValue,
        string placeholderText,
        int characterLimit = 0,
        InputField.CharacterValidation characterValidation = InputField.CharacterValidation.None,
        InputField.OnValidateInput? onValidateInput = null
    ) : this(
        componentGroup,
        position,
        size,
        defaultValue,
        placeholderText,
        CenteredMenuStyle.InputSprites,
        Resources.FontManager.UIFontRegular,
        UiManager.NormalFontSize,
        characterLimit,
        characterValidation,
        onValidateInput
    ) {
    }

    public InputComponent(
        ComponentGroup componentGroup,
        Vector2 position,
        Vector2 size,
        string defaultValue,
        string placeholderText,
        MultiStateSprite bgSprite,
        Font font,
        int fontSize,
        int characterLimit = 0,
        InputField.CharacterValidation characterValidation = InputField.CharacterValidation.None,
        InputField.OnValidateInput? onValidateInput = null
    ) : base(componentGroup, position, size) {
        _bgSprite = bgSprite;

        Interactable = true;

        // Create background image
        Image = GameObject.AddComponent<Image>();
        Image.sprite = bgSprite.Neutral;
        Image.type = Image.Type.Sliced;

        var placeholder = new GameObject();
        placeholder.AddComponent<RectTransform>().sizeDelta = size;
        var placeholderTextComponent = placeholder.AddComponent<Text>();
        placeholderTextComponent.text = placeholderText;
        placeholderTextComponent.font = font;
        placeholderTextComponent.fontSize = fontSize;
        placeholderTextComponent.alignment = TextAnchor.MiddleCenter;
        placeholderTextComponent.verticalOverflow = VerticalWrapMode.Overflow;
        // Make the color white with opacity so it is clearly different from inputted text
        placeholderTextComponent.color = CenteredMenuStyle.Muted;

        // Set the transform parent to the InputComponent gameObject
        placeholder.transform.SetParent(GameObject.transform, false);
        Object.DontDestroyOnLoad(placeholder);

        var textObject = new GameObject();
        textObject.AddComponent<RectTransform>().sizeDelta = size - new Vector2(TextMargin * 2f, 0f);
        Text = textObject.AddComponent<Text>();
        Text.text = defaultValue;
        Text.font = font;
        Text.fontSize = fontSize;
        Text.alignment = TextAnchor.MiddleCenter;
        Text.color = CenteredMenuStyle.Ivory;

        // Unity would otherwise draw nothing at all rather than draw a line taller than this box. That default is
        // survivable in a language whose letters are short and fatal in one whose letters are not: the simplified
        // Chinese face the game keeps needs about a sixth more height than the chat's box has, so the whole line was
        // thrown away and the box stayed empty while the field behind it held every character that was typed.
        //
        // It takes the caret with it, and the caret takes more than it looks: where an input method puts its own
        // window is written in one place only, at the end of the code that lays the caret out, behind a check that
        // there is a line at all. So a line that is never generated leaves that at nothing, and nothing means the
        // corner of the screen - which is why typing here looked like software from before anyone thought about it.
        Text.verticalOverflow = VerticalWrapMode.Overflow;

        // Set the transform parent to the InputComponent gameObject
        textObject.transform.SetParent(GameObject.transform, false);

        Object.DontDestroyOnLoad(textObject);

        // Create the actual inputField component
        InputField = GameObject.AddComponent<InputField>();
        InputField.targetGraphic = Image;
        InputField.placeholder = placeholderTextComponent;
        InputField.textComponent = Text;
        InputField.text = defaultValue;
        InputField.characterValidation = characterValidation;
        InputField.characterLimit = characterLimit;

        if (onValidateInput != null) {
            InputField.onValidateInput += onValidateInput;
        }

        InputField.shouldActivateOnSelect = false;
        InputField.onValueChanged.AddListener(value => { _onChange?.Invoke(value); });

        // A caret is one unit wide unless told otherwise, and one unit is drawn a single pixel wide on any screen short
        // of 4K. On a sharp laptop screen that is too thin to find: the caret was there all along and was reported
        // as missing.
        InputField.caretWidth = 2;

        var eventTrigger = GameObject.AddComponent<EventTrigger>();

        AddEventTrigger(eventTrigger, EventTriggerType.PointerEnter, _ => {
            if (Interactable) {
                Image.sprite = bgSprite.Hover;
            }
        });
        AddEventTrigger(eventTrigger, EventTriggerType.PointerExit, _ => {
            if (Interactable) {
                Image.sprite = bgSprite.Neutral;
            }
        });
        AddEventTrigger(eventTrigger, EventTriggerType.PointerDown, _ => {
            if (Interactable) {
                Image.sprite = bgSprite.Active;
            }
        });
    }

    /// <summary>
    /// Sets the alpha value of the text.
    /// </summary>
    /// <param name="alpha">The float alpha.</param>
    protected void SetTextAlpha(float alpha) {
        var color = Text.color;
        color.a = alpha;
        Text.color = color;
    }

    /// <inheritdoc />
    public void SetInteractable(bool interactable) {
        Interactable = interactable;

        InputField.interactable = interactable;

        if (interactable) {
            Image.sprite = _bgSprite.Neutral;
            SetTextAlpha(1f);
        } else {
            Image.sprite = _bgSprite.Disabled;
            SetTextAlpha(NotInteractableOpacity);
        }
    }

    /// <inheritdoc />
    public virtual void SetInput(string input) {
        InputField.text = input;
    }

    /// <inheritdoc />
    public virtual string GetInput() {
        return InputField.text;
    }

    /// <inheritdoc />
    public void SetOnChange(Action<string> onChange) {
        _onChange = onChange;
    }
}
