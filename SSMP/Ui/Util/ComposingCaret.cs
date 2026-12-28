using System;
using System.Runtime.InteropServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Util;

/// <summary>
/// Where the caret stands in what an input method composes, like the letters of a word in pinyin that is not picked
/// yet. The inputs of the engine show those letters, but always draw the caret behind the last of them: who went back
/// in them to mend one saw it stand still (the user, 12-28). Only the input method knows where it is.
/// </summary>
internal static class ComposingCaret {
    /// <summary>
    /// What asks an input method for the place of its caret, as the number of characters before it (GCS_CURSORPOS).
    /// </summary>
    private const uint CaretPlace = 0x80;

    /// <summary>
    /// How many characters of what is composed now are behind the caret: none while nothing is, or on a system whose
    /// input methods can't be asked.
    /// </summary>
    public static int CharactersBehind() {
        var composed = Input.compositionString.Length;
        if (composed == 0 || Application.platform != RuntimePlatform.WindowsPlayer) {
            return 0;
        }

        var window = GetActiveWindow();
        var context = ImmGetContext(window);
        var place = ImmGetCompositionStringW(context, CaretPlace, IntPtr.Zero, 0);
        ImmReleaseContext(window, context);

        // Below zero for an answer that there is none
        return place < 0 ? 0 : Mathf.Max(0, composed - place);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr window);

    [DllImport("imm32.dll")]
    private static extern int ImmGetCompositionStringW(IntPtr context, uint what, IntPtr buffer, uint length);

    [DllImport("imm32.dll")]
    private static extern int ImmReleaseContext(IntPtr window, IntPtr context);
}

/// <summary>
/// An input of the engine that draws its caret where it stands in what is composed (see <see cref="ComposingCaret"/>).
/// </summary>
internal sealed class ComposingInputField : InputField {
    /// <inheritdoc/>
    public override void Rebuild(CanvasUpdate update) {
        var behind = ComposingCaret.CharactersBehind();
        m_CaretPosition -= behind;
        m_CaretSelectPosition -= behind;
        base.Rebuild(update);
        m_CaretPosition += behind;
        m_CaretSelectPosition += behind;
    }
}

/// <summary>
/// The same of TextMeshPro's input.
/// </summary>
internal sealed class ComposingTextMeshInputField : TMP_InputField {
    /// <inheritdoc/>
    public override void Rebuild(CanvasUpdate update) {
        var behind = ComposingCaret.CharactersBehind();
        m_CaretPosition -= behind;
        m_CaretSelectPosition -= behind;
        base.Rebuild(update);
        m_CaretPosition += behind;
        m_CaretSelectPosition += behind;
    }
}
