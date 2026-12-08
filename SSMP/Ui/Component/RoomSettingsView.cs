using System;
using System.Collections.Generic;
using SSMP.Api.Server;
using SSMP.Game.Client;
using SSMP.Game.Settings;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using static SSMP.Util.Lang;

namespace SSMP.Ui.Component;

internal sealed class RoomSettingsView {
    private const float RowHeight = 30f;
    private readonly ModSettings _settings;
    private readonly bool _allowOfflineChanges;
    private readonly Transform _box;
    private readonly RectTransform _content;
    private readonly NativeMenuOption _category;
    private readonly Text _status, _checkpoint;
    private float _nextCheckpointRefresh;
    private readonly List<Page> _pages = [];
    private int _current;
    private RoomSettingsLink? _room;

    private sealed class Page(string english, string chinese, RectTransform root) {
        public string Name => Pick(english, chinese);
        public RectTransform Root { get; } = root;
        public float Height;
        public readonly List<Action<IServerSettings, bool>> RefreshRows = [];
    }

    private ServerSettings Own => _settings.ServerSettings ??= new ServerSettings();
    private bool CanEdit => _room != null && (_room.IsHosting() || (_allowOfflineChanges && !_room.IsConnected()));

    public RoomSettingsView(Transform box, ModSettings settings, bool allowOfflineChanges = true) {
        _settings = settings;
        _allowOfflineChanges = allowOfflineChanges;
        _box = box;
        _status = Label(box, "Authority", "", .03f, .97f, 28f, TextAnchor.MiddleCenter);
        _status.fontSize = 13;

        var body = Stretch(box, "RoomSettingsBody");
        body.offsetMax = new Vector2(0f, -58f);
        _content = SettingsPanel.CreateScrollingPage(body);
        var rules = AddPage("Room rules", "房间规则");
        AddSwitch(rules, nameof(IServerSettings.AskBeforeSteelSoulDeath),
            "Ask before permanent Steel Soul death", "钢魂结算前询问回档");
        _checkpoint = Label(rules.Root, "SteelCheckpoint", "", .03f, .97f, rules.Height);
        _checkpoint.fontSize = 13;
        rules.RefreshRows.Add((_, _) => RefreshCheckpoint());
        rules.Height += RowHeight;
        AddSwitch(rules, nameof(IServerSettings.LocalClashHitstop),
            "Clash hitstop only for the striker", "拼刀顿帧只停自己");
        AddSwitch(rules, nameof(IServerSettings.IsPvpEnabled), "Player vs player", "玩家对战（PvP）");
        AddSwitch(rules, nameof(IServerSettings.TeamsEnabled), "Teams", "允许组队");
        AddSwitch(rules, nameof(IServerSettings.DisplayNames), "Player names", "显示玩家名称");
        AddSwitch(rules, nameof(IServerSettings.AllowSkins), "Player skins", "允许玩家皮肤");
        AddSwitch(rules, nameof(IServerSettings.AlwaysShowMapIcons), "Share all map locations", "全员共享地图位置");
        AddSwitch(rules, nameof(IServerSettings.OnlyBroadcastMapIconWithCompass), "Share with compass if above is off", "关闭全员共享时，罗盘可共享");

        AddEnemyHealth(AddPage("Enemy health", "怪物血量"));
        var needle = AddPage("PvP · Needle and silk skills", "PvP · 织针与丝技");
        AddDamage(needle, nameof(IServerSettings.NeedleDamage), "Needle", "织针普攻");
        AddDamage(needle, nameof(IServerSettings.NeedleStrikeDamage), "Needle Strike", "蓄力斩");
        AddDamage(needle, nameof(IServerSettings.CrossStitchDamage), "Cross Stitch", "十字绣");
        AddDamage(needle, nameof(IServerSettings.PaleNailsDamage), "Pale Nails", "苍白之爪");
        AddDamage(needle, nameof(IServerSettings.RuneRageDamage), "Rune Rage", "符文之怒");
        var silk = AddPage("PvP · Silk skills and bonuses", "PvP · 丝技与加成");
        AddDamage(silk, nameof(IServerSettings.SharpDartDamage), "Sharpdart", "丝刃冲刺");
        AddDamage(silk, nameof(IServerSettings.SilkSpearDamage), "Silkspear", "丝之矛");
        AddDamage(silk, nameof(IServerSettings.ThreadStormDamage), "Thread Storm", "灵丝风暴");
        AddDamage(silk, nameof(IServerSettings.VoltFilamentDamage), "Volt Filament (+½ masks)", "伏特丝加成（半面具）");
        AddDamage(silk, nameof(IServerSettings.ShamanDamage), "Shaman crest (+½ masks)", "萨满纹章加成（半面具）");
        var tools = AddPage("PvP · Tools", "PvP · 工具");
        AddDamage(tools, nameof(IServerSettings.WardingBellDamage), "Warding Bell", "护佑钟");
        AddDamage(tools, nameof(IServerSettings.ClawMirrorDamage), "Claw Mirror", "爪镜");
        AddDamage(tools, nameof(IServerSettings.ClawMirrorUpgradedDamage), "Claw Mirrors", "双生爪镜");
        AddDamage(tools, nameof(IServerSettings.SawtoothCircletDamage), "Sawtooth Circlet", "锯齿环");
        AddDamage(tools, nameof(IServerSettings.PoisonBrewDamage), "Poisoned Flea Brew", "跳蚤秘酿（毒雾）");
        var pins = AddPage("PvP · Pins and tacks", "PvP · 投针与钉刺");
        AddDamage(pins, nameof(IServerSettings.StraightPinDamage), "Straight Pin", "直针");
        AddDamage(pins, nameof(IServerSettings.ThreefoldPinDamage), "Threefold Pin", "三重镖");
        AddDamage(pins, nameof(IServerSettings.LongpinDamage), "Longpin", "长针");
        AddDamage(pins, nameof(IServerSettings.TacksDamage), "Tacks", "钉刺");
        _category = Option(box, "Category", CategoryNames(), .04f, .96f, 0f, SelectPage);
        Refresh();
    }

    public void SetRoomSettings(RoomSettingsLink? room) {
        if (_room != null) _room.Joined.ChangeEvent -= OnChanged;
        _room = room;
        if (_room != null) _room.Joined.ChangeEvent += OnChanged;
        Refresh();
    }

    private void OnChanged(string _) => ThreadUtil.RunActionOnMainThread(() => {
        if (_box != null && _box.gameObject.activeInHierarchy) Refresh();
    });

    public void Refresh() {
        var editable = CanEdit;
        var shown = editable || _room == null ? Own : _room.Joined;
        var page = _pages[_current];
        _status.text = _room?.IsHosting() == true ? Pick("Changes apply to everyone", "房主更改对全员生效")
            : editable ? Pick("Used when you host", "下次开房时生效") : Pick("Set by the host · View only", "房主设置 · 只读");
        _category.SetValues(CategoryNames());
        _category.SetIndex(_current);
        for (var i = 0; i < _pages.Count; i++) _pages[i].Root.gameObject.SetActive(i == _current);
        foreach (var refresh in page.RefreshRows) refresh(shown, editable);
        _content.sizeDelta = new Vector2(0f, page.Height);
    }

    internal void TickCheckpoint() {
        if (_checkpoint.gameObject.activeInHierarchy && Time.unscaledTime >= _nextCheckpointRefresh) RefreshCheckpoint();
    }

    private void RefreshCheckpoint() {
        _nextCheckpointRefresh = Time.unscaledTime + 1f;
        var location = _room?.SteelCheckpoint?.Invoke();
        _checkpoint.text = string.IsNullOrEmpty(location) ? Pick("No team checkpoint yet", "暂无全队快速档") :
            Pick($"Latest checkpoint: {location}", $"最近可恢复：{location}");
    }

    private string[] CategoryNames() {
        var names = new string[_pages.Count];
        for (var i = 0; i < names.Length; i++) names[i] = $"{_pages[i].Name}   {i + 1}/{names.Length}";
        return names;
    }

    private void SelectPage(int index) {
        _current = index;
        _content.anchoredPosition = Vector2.zero;
        Refresh();
    }

    private Page AddPage(string english, string chinese) {
        var page = new Page(english, chinese, Stretch(_content, english));
        _pages.Add(page);
        return page;
    }

    private static RectTransform Stretch(Transform parent, string name) {
        var rect = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        return rect;
    }

    private static Text Label(Transform parent, string name, string value, float left, float right,
        float top, TextAnchor alignment = TextAnchor.MiddleLeft) =>
        WaitingRoomPanel.CreateLabel(parent, name, value, new Vector2(left, 1f), new Vector2(right, 1f),
            new Vector2(0f, RowHeight - 2f), new Vector2(0f, -top), 14, Color.white, alignment);

    private static NativeMenuAction Button(
        Transform parent, string name, string value, float left, float right, float top, Action click
    ) {
        var action = SettingsPanel.CreateAction(parent, name, value, new Vector2(left, 1f), new Vector2(right, 1f), click);
        var rect = (RectTransform) action.Root.transform;
        rect.offsetMin = new Vector2(0f, -top - RowHeight + 3f);
        rect.offsetMax = new Vector2(0f, -top);
        return action;
    }

    private static NativeMenuOption Option(
        Transform parent, string name, string[] values, float left, float right, float top, Action<int> change
    ) {
        var option = NativeMenuOption.Create(parent, name, values, 0, change);
        var rect = (RectTransform) option.Root.transform;
        rect.anchorMin = new Vector2(left, 1f);
        rect.anchorMax = new Vector2(right, 1f);
        rect.offsetMin = new Vector2(0f, -top - RowHeight + 3f);
        rect.offsetMax = new Vector2(0f, -top);
        return option;
    }

    private void Change(Action<ServerSettings> update) {
        if (!CanEdit) return;
        update(Own);
        _settings.Save();
        if (_room!.IsHosting()) _room.SendToAll();
        Refresh();
    }

    private static (Func<IServerSettings, T> Read, Action<ServerSettings, T> Write) Bind<T>(string property) =>
        ((Func<IServerSettings, T>) typeof(IServerSettings).GetProperty(property)!.GetMethod!
            .CreateDelegate(typeof(Func<IServerSettings, T>)),
         (Action<ServerSettings, T>) typeof(ServerSettings).GetProperty(property)!.SetMethod!
            .CreateDelegate(typeof(Action<ServerSettings, T>)));

    private void AddSwitch(Page page, string key, string english, string chinese) {
        var (read, write) = Bind<bool>(key);
        var title = Label(page.Root, key + "Label", "", .03f, .66f, page.Height);
        var toggle = Option(page.Root, key, SwitchValues(), .68f, .97f, page.Height,
            index => Change(s => write(s, index == 1)));
        page.RefreshRows.Add((s, editable) => {
            title.text = Pick(english, chinese);
            toggle.SetValues(SwitchValues());
            toggle.SetIndex(read(s) ? 1 : 0);
            toggle.SetInteractable(editable);
        });
        page.Height += RowHeight;
    }

    private static string[] SwitchValues() => [Pick("Off", "关闭"), Pick("On", "开启")];

    private void AddDamage(Page page, string key, string english, string chinese) {
        var (read, write) = Bind<byte>(key);
        var title = Label(page.Root, key + "Label", "", .03f, .46f, page.Height);
        void Step(int delta) => Change(s => write(s, (byte) Mathf.Clamp(read(s) + delta, 0, byte.MaxValue)));
        var downTen = Button(page.Root, key + "DownTen", "−10", .47f, .58f, page.Height, () => Step(-10));
        var down = Button(page.Root, key + "Down", "−", .59f, .67f, page.Height, () => Step(-1));
        var text = Label(page.Root, key, "", .67f, .77f, page.Height, TextAnchor.MiddleCenter);
        var up = Button(page.Root, key + "Up", "+", .77f, .85f, page.Height, () => Step(1));
        var upTen = Button(page.Root, key + "UpTen", "+10", .86f, .97f, page.Height, () => Step(10));
        page.RefreshRows.Add((s, editable) => {
            title.text = Pick(english, chinese);
            var n = read(s);
            text.text = n.ToString();
            downTen.SetInteractable(editable && n > 0);
            down.SetInteractable(editable && n > 0);
            upTen.SetInteractable(editable && n < byte.MaxValue);
            up.SetInteractable(editable && n < byte.MaxValue);
        });
        page.Height += RowHeight;
    }

    private void AddEnemyHealth(Page page) {
        EnemyHealthMode[] modes = [EnemyHealthMode.Default, EnemyHealthMode.Exponential, EnemyHealthMode.Linear, EnemyHealthMode.Fixed];
        var modeLabel = Label(page.Root, "ModeLabel", "", .03f, .52f, 0f);
        var modeOption = Option(page.Root, "Mode", Array.ConvertAll(modes, EnemyHealthCoop.ModeName),
            .55f, .97f, 0f, index => Change(s => s.EnemyHealthMode = (byte) modes[index]));
        var factor = Stretch(page.Root, "FactorRow");
        var factorLabel = Label(factor, "Label", "", .03f, .25f, RowHeight);
        var less = Button(factor, "Less", "−", .26f, .36f, RowHeight, () => Change(s => StepFactor(s, -1)));
        var value = Label(factor, "Value", "", .36f, .52f, RowHeight, TextAnchor.MiddleCenter);
        var more = Button(factor, "More", "+", .52f, .62f, RowHeight, () => Change(s => StepFactor(s, 1)));
        var twoPlayers = Label(factor, "TwoPlayers", "", .64f, .97f, RowHeight, TextAnchor.MiddleRight);
        var note = Label(page.Root, "Description", "", .03f, .97f, 2 * RowHeight, TextAnchor.UpperLeft);
        note.rectTransform.sizeDelta = new Vector2(0f, 3 * RowHeight);
        page.RefreshRows.Add((s, editable) => {
            var mode = (EnemyHealthMode) s.EnemyHealthMode;
            modeLabel.text = Pick("Scaling mode", "血量算法");
            modeOption.SetValues(Array.ConvertAll(modes, EnemyHealthCoop.ModeName));
            modeOption.SetIndex(Array.IndexOf(modes, mode));
            modeOption.SetInteractable(editable);
            var hasFactor = mode is EnemyHealthMode.Exponential or EnemyHealthMode.Linear or EnemyHealthMode.Fixed;
            factor.gameObject.SetActive(hasFactor);
            if (hasFactor) {
                var (min, max) = EnemyHealthCoop.FactorRange(mode);
                var n = Mathf.Clamp(EnemyHealthCoop.FactorTenths(s, mode), min, max);
                factorLabel.text = Pick("Multiplier", "倍率");
                value.text = (n / 10f).ToString("0.0");
                var two = EnemyHealthCoop.HealthMultiplier(s, 1);
                twoPlayers.text = Pick($"Two players ×{two:0.##}", $"两个人 ×{two:0.##}");
                less.SetInteractable(editable && n > min);
                more.SetInteractable(editable && n < max);
            }
            note.rectTransform.anchoredPosition = new Vector2(0f, -(hasFactor ? 2 : 1) * RowHeight);
            note.text = EnemyHealthCoop.Describe(s);
        });
        page.Height = 5 * RowHeight;
    }

    private static void StepFactor(ServerSettings settings, int delta) {
        var mode = (EnemyHealthMode) settings.EnemyHealthMode;
        var (min, max) = EnemyHealthCoop.FactorRange(mode);
        var n = (byte) Mathf.Clamp(EnemyHealthCoop.FactorTenths(settings, mode) + delta, min, max);
        switch (mode) {
            case EnemyHealthMode.Exponential: settings.EnemyHealthExponentialFactor = n; break;
            case EnemyHealthMode.Linear: settings.EnemyHealthLinearFactor = n; break;
            case EnemyHealthMode.Fixed: settings.EnemyHealthFixedFactor = n; break;
        }
    }
}
