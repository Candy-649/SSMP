using SSMP.Game.Client;
using SSMP.Ui.Resources;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using LayoutPoint = System.Numerics.Vector2;

namespace SSMP.Ui;

internal sealed class TeammateNeedleHud {
    private CanvasGroup? _group;
    private RectTransform _root = null!;
    private Canvas _canvas = null!;
    private Image _needle = null!;
    private TextMeshProUGUI _label = null!;
    private string? _playerName;

    public void Show(string playerName, NeedleTargetKind kind, Vector2 target) {
        var cameras = GameCameras.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (cameras == null || cameras.IsInCinematic || cameras.mainCamera == null || hero == null) {
            Hide();
            return;
        }

        var camera = cameras.mainCamera;
        Vector2 direction = target;
        if (kind != NeedleTargetKind.MapBearing) {
            var point = camera.WorldToScreenPoint(target);
            if (point.z <= 0) {
                Hide();
                return;
            }
            if (kind == NeedleTargetKind.Player && camera.pixelRect.Contains(point)) {
                FadeOnArrival(playerName);
                return;
            }
            direction = (Vector2) (point - camera.WorldToScreenPoint(hero.transform.position));
        }

        var sprite = kind == NeedleTargetKind.MapBearing ? TextureManager.SilkNeedleBearing : TextureManager.SilkNeedle;
        if (sprite == null || UiManager.UiGameObject == null) {
            Hide();
            return;
        }
        if (_group == null) Create(UiManager.UiGameObject);
        if (_playerName != playerName) {
            _playerName = playerName;
            _label.text = playerName.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            var width = Mathf.Clamp(_label.GetPreferredValues(_label.text).x + 4f, 16f, 180f);
            _label.rectTransform.sizeDelta = new Vector2(width, NeedleLayout.LabelHeight);
        }

        var safe = Screen.safeArea;
        var low = Vector2.Max(safe.min, camera.pixelRect.min);
        var high = Vector2.Min(safe.max, camera.pixelRect.max);
        var size = (high - low) / _canvas.scaleFactor;
        if (!NeedleLayout.TryPlace(new LayoutPoint(direction.x, direction.y), new LayoutPoint(size.x, size.y),
                _label.rectTransform.sizeDelta.x, out var needle, out var label)) {
            Hide();
            return;
        }
        _root.anchoredPosition = ((low + high) * .5f - _canvas.pixelRect.min) / _canvas.scaleFactor;
        _needle.sprite = sprite;
        _needle.rectTransform.anchoredPosition = new Vector2(needle.X, needle.Y);
        var angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 180f;
        _needle.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
        _label.rectTransform.anchoredPosition = new Vector2(label.X, label.Y);
        _group!.alpha = 1f;
        if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
    }

    public void Hide() {
        if (_group != null && _root.gameObject.activeSelf) _root.gameObject.SetActive(false);
    }

    private void FadeOnArrival(string playerName) {
        if (_group == null || !_root.gameObject.activeSelf) return;
        if (_playerName != playerName) {
            Hide();
            return;
        }
        _group.alpha = Mathf.MoveTowards(_group.alpha, 0f, Time.unscaledDeltaTime * 6f);
        if (_group.alpha <= 0f) Hide();
    }

    private void Create(GameObject canvasRoot) {
        _canvas = canvasRoot.GetComponent<Canvas>();
        _root = MakeRect("Teammate silk needle", canvasRoot.transform);
        _root.anchorMin = _root.anchorMax = Vector2.zero;
        _root.sizeDelta = Vector2.zero;
        _root.SetAsFirstSibling();
        _group = _root.gameObject.AddComponent<CanvasGroup>();
        _group.interactable = _group.blocksRaycasts = false;

        _needle = MakeRect("Needle", _root).gameObject.AddComponent<Image>();
        _needle.rectTransform.sizeDelta = new Vector2(NeedleLayout.NeedleWidth, NeedleLayout.NeedleHeight);
        _needle.raycastTarget = false;
        _needle.preserveAspect = true;

        _label = MakeRect("Teammate name", _root).gameObject.AddComponent<TextMeshProUGUI>();
        Resources.FontManager.DrawInChatFont(_label);
        _label.fontSize = 27f;
        _label.color = new Color32(248, 210, 155, 255);
        _label.richText = false;
        _label.parseCtrlCharacters = false;
        _label.alignment = TextAlignmentOptions.Center;
        _label.textWrappingMode = TextWrappingModes.NoWrap;
        _label.overflowMode = TextOverflowModes.Ellipsis;
        _label.raycastTarget = false;
        _playerName = null;
    }

    private static RectTransform MakeRect(string name, Transform parent) {
        var rect = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }
}
