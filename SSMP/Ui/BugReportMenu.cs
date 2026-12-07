using System;
using System.IO;
using System.Linq;
using SSMP.Logging;
using SSMP.Ui.Component;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SSMP.Ui;

internal sealed class BugReportMenu {
    private const int LinesPerPage = 4;
    private static readonly Vector2 Centre = new(.5f, .5f);

    private readonly GameObject _root;
    private readonly RectTransform _panel;
    private readonly Text _title, _notice, _preview, _status, _includeLabel, _pageLabel;
    private readonly Button _previous, _includeButton, _next, _open, _copy, _export, _back;
    private CanvasGroup? _source;
    private GameObject? _returnTo;
    private Transform? _keyboardMenu;
    private BugReport? _report;
    private string[] _lines = [];
    private bool _wasInteractable, _closing, _include, _styled;
    private int _page, _openedFrame;

    internal bool IsOpen => _root.activeSelf;
    internal bool SourceVisible => _source != null && _source.gameObject.activeInHierarchy;
    internal static string ButtonText => Lang.Pick("Report a bug", "反馈 Bug");

    internal BugReportMenu(Transform canvasRoot) {
        _root = new GameObject("SSMP Bug report", typeof(RectTransform));
        var root = (RectTransform) _root.transform;
        root.SetParent(canvasRoot, false);
        root.anchorMin = root.offsetMin = root.offsetMax = Vector2.zero;
        root.anchorMax = Vector2.one;
        _root.SetActive(false);
        var canvas = _root.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 30001;
        _root.AddComponent<GraphicRaycaster>();
        _root.AddComponent<Image>().color = new Color(0, 0, 0, .92f);

        _panel = (RectTransform) new GameObject("Report panel", typeof(RectTransform)).transform;
        _panel.SetParent(root, false);
        _panel.anchorMin = _panel.anchorMax = Centre;
        _panel.sizeDelta = new Vector2(780, 466);
        _panel.localScale = Vector3.one * 1.25f;
        _panel.gameObject.AddComponent<Image>().color = new Color(.12f, .12f, .12f);

        _title = Label("Title", 197, 40, 27);
        _notice = Label("Notice", 151, 46, 17);
        _preview = Label("Diagnostics", 100, 146, 15, TextAnchor.UpperLeft);
        _pageLabel = Label("Page", -47, 22, 15);
        _status = Label("Status", -155, 37, 14);

        _previous = AddButton("Previous", -224, -81, 138, () => SetPage(_page - 1));
        _includeButton = AddButton("Include", 0, -81, 238, ToggleDiagnostics);
        _includeLabel = _includeButton.GetComponentInChildren<Text>(true);
        _next = AddButton("Next", 224, -81, 138, () => SetPage(_page + 1));
        _open = AddButton("Open", -224, -124, 195, OpenDraft);
        _copy = AddButton("Copy", 0, -124, 195, CopyDiagnostics);
        _export = AddButton("Export", 224, -124, 195, ExportDiagnostics);
        _back = AddButton("Back", 0, -212, 135, () => _closing = true);

        Navigate(_previous, right: _includeButton, down: _open);
        Navigate(_next, left: _includeButton, down: _export);
        Navigate(_copy, left: _open, right: _export, up: _includeButton, down: _back);
        Navigate(_back, up: _copy);
        PadFocusFrame.Create(_root);
    }

    internal void Open(GameObject source, BugReport report) {
        if (IsOpen) return;
        _report = report;
        _lines = report.Lines.ToArray();
        _source = source.GetComponent<CanvasGroup>() ?? source.AddComponent<CanvasGroup>();
        _wasInteractable = _source.interactable;
        _source.interactable = false;
        _returnTo = EventSystem.current?.currentSelectedGameObject;
        _keyboardMenu = PadNavigation.KeyboardMenu;
        PadNavigation.KeyboardMenu = _root.transform;
        _openedFrame = Time.frameCount;
        _closing = false;
        _include = true;
        _title.text = ButtonText;
        _notice.text = Lang.Pick(
            "Review the diagnostics before sharing. GitHub Issues are public.\nComplete and submit your report in your browser.",
            "分享前请查看诊断信息。GitHub Issue 公开可见。\n请在浏览器中补充描述并发布。"
        );
        _status.text = "";
        SetLabel(_previous, "Previous", "上一页");
        SetLabel(_next, "Next", "下一页");
        SetLabel(_open, "Open GitHub draft", "打开 GitHub 草稿");
        SetLabel(_copy, "Copy full diagnostics", "复制完整诊断");
        SetLabel(_export, "Export diagnostics", "导出诊断文件");
        SetLabel(_back, "Back", "返回");
        RefreshIncludeLabel();
        SetPage(0);
        _root.SetActive(true);
        if (!_styled) _styled = DialoguePanel.TryStyle(_panel);
        EventSystem.current?.SetSelectedGameObject(_includeButton.gameObject);
    }

    internal void Tick() {
        if (Time.frameCount == _openedFrame) return;
        var actions = InputHandler.Instance.inputActions;
        if (actions.MenuCancel.WasPressed || actions.Pause.WasPressed) _closing = true;
        if (_closing) {
            if (!actions.MenuCancel.IsPressed && !actions.Pause.IsPressed && !actions.MenuSubmit.IsPressed &&
                !Input.GetMouseButton(0)) Close();
            return;
        }
        PadNavigation.KeepSelection(_root.transform);
    }

    internal void Close() {
        if (!IsOpen) return;
        PadNavigation.KeyboardMenu = _keyboardMenu;
        _root.SetActive(false);
        if (_source != null) _source.interactable = _wasInteractable;
        if (_returnTo != null && _returnTo.activeInHierarchy) EventSystem.current?.SetSelectedGameObject(_returnTo);
        _source = null;
        _returnTo = null;
        _keyboardMenu = null;
        _report = null;
        _lines = [];
    }

    private Text Label(string name, int y, int height, int size, TextAnchor alignment = TextAnchor.MiddleCenter) {
        var label = WaitingRoomPanel.CreateLabel(_panel, name, "", Centre, Centre, new Vector2(700, height),
            new Vector2(0, y), size, Color.white, alignment);
        label.supportRichText = false;
        label.raycastTarget = false;
        return label;
    }

    private Button AddButton(string name, int x, int y, int width, Action action) {
        var button = WaitingRoomPanel.CreateButton(_panel, name, "", Centre, Centre, WaitingRoomPanel.ReadyOff,
            () => {
                if (!_closing && Time.frameCount != _openedFrame) action();
            }, out _, out _);
        var rect = (RectTransform) button.transform;
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, 31);
        return button.GetComponent<Button>();
    }

    private static void Navigate(Button button, Button? left = null, Button? right = null, Button? up = null,
        Button? down = null) {
        button.navigation = new Navigation {
            mode = Navigation.Mode.Explicit, selectOnLeft = left, selectOnRight = right,
            selectOnUp = up, selectOnDown = down
        };
    }

    private static void SetLabel(Button button, string english, string chinese) =>
        button.GetComponentInChildren<Text>(true).text = Lang.Pick(english, chinese);

    private void SetPage(int page) {
        var pages = (_lines.Length + LinesPerPage - 1) / LinesPerPage;
        if (page < 0 || page >= pages) return;
        _page = page;
        _preview.text = string.Join("\n", _lines.Skip(page * LinesPerPage).Take(LinesPerPage));
        _pageLabel.text = $"{page + 1} / {pages}";
        _previous.interactable = page > 0;
        _next.interactable = page + 1 < pages;
        var previous = _previous.interactable ? _previous : null;
        var next = _next.interactable ? _next : null;
        Navigate(_includeButton, left: previous, right: next, down: _copy);
        Navigate(_open, right: _copy, up: previous ?? _includeButton, down: _back);
        Navigate(_export, left: _copy, up: next ?? _includeButton, down: _back);
    }

    private void ToggleDiagnostics() {
        _include = !_include;
        RefreshIncludeLabel();
    }

    private void RefreshIncludeLabel() => _includeLabel.text = _include
        ? Lang.Pick("Attach diagnostics: On", "附带诊断：开启")
        : Lang.Pick("Attach diagnostics: Off", "附带诊断：关闭");

    private void OpenDraft() {
        if (_report != null) Application.OpenURL(_report.CreateIssueUrl(Lang.IsChinese, _include));
    }

    private void CopyDiagnostics() {
        if (_report == null) return;
        GUIUtility.systemCopyBuffer = _report.Text;
        _status.text = Lang.Pick("Diagnostics copied.", "已复制诊断信息。");
    }

    private void ExportDiagnostics() {
        if (_report == null) return;
        var folder = Path.Combine(Application.persistentDataPath, "ssmp", "bug-reports");
        var path = Path.Combine(folder, $"SSMP-report-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.txt");
        try {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, _report.Text);
            var withLog = false;
            if (SessionLog.Current is { } log) {
                try {
                    log.CopyTo(Path.ChangeExtension(path, null) + "-log.txt");
                    withLog = true;
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                }
            }

            GUIUtility.systemCopyBuffer = path;
            _status.text = withLog
                ? Lang.Pick($"Saved with this session's log and copied the path:\n{path}", $"已保存（附本次日志）并复制文件路径\n{path}")
                : Lang.Pick($"Saved and copied the path:\n{path}", $"已保存并复制文件路径\n{path}");
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            _status.text = Lang.Pick("Could not save the file. You can still copy the diagnostics.", "保存失败，可以复制诊断信息。");
        }
    }
}
