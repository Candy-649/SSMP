using SSMP.Networking.Transport.SteamRelay;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

internal sealed class SteamDirectOption : Component {
    private readonly NativeMenuOption _option;
    private readonly Text _note;
    private readonly string[] _choices = [Lang.Pick("Off", "关"), Lang.Pick("On", "开")];

    public SteamDirectOption(ComponentGroup group, Vector2 position, Vector2 size) : base(group, position, size) {
        var enabled = SteamDirectSettings.Enabled;
        var values = enabled.HasValue ? _choices : [_choices[0], Lang.Pick("Custom", "自定义"), _choices[1]];
        _option = SettingsPanel.CreateOptionRow(GameObject.transform, "SteamDirect",
            Lang.Pick("Automatically try direct UDP", "自动尝试 UDP 直连"), 0f, values, Select);
        _option.SetIndex(enabled == false ? 0 : 1);
        _note = WaitingRoomPanel.CreateLabel(GameObject.transform, "SteamDirectNote", Note(enabled),
            new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 48f), new Vector2(0f, -32f), 16,
            CenteredMenuStyle.Muted, TextAnchor.UpperCenter);
        _note.raycastTarget = false;
    }

    private void Select(int index) {
        var enabled = index != 0;
        SteamDirectSettings.SetEnabled(enabled);
        _option.SetValues(_choices);
        _option.SetIndex(enabled ? 1 : 0);
        _note.text = Note(enabled);
    }

    private static string Note(bool? enabled) => enabled switch {
        true => Lang.Pick("Use direct UDP when available, with Steam relay as fallback.", "直连成功后使用 UDP，失败时继续使用 Steam 中继。"),
        false => Lang.Pick("Always use Steam relay when hosting or joining.", "通过 Steam 开房或加入时，始终使用 Steam 中继。"),
        null => Lang.Pick("Hosting and joining use different settings. Choose Off or On to set both.",
            "开房与加入使用不同设置。选择「关」或「开」可统一设置。")
    };
}
