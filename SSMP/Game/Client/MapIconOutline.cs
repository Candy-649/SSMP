using UnityEngine;

namespace SSMP.Game.Client;

internal sealed class MapIconOutline : SpriteOutline {
    private const string ObjectName = "SSMP Map Outline";
    public const int OtherHeadsBelow = 3;
    private const float Reach = 0.05f;

    private Color _colour;
    private Material? _material;

    public static MapIconOutline? Attach(GameObject head, Color colour) {
        RemoveLeftOver(head, ObjectName);
        if (!head.TryGetComponent<MeshFilter>(out _) || !head.TryGetComponent<Renderer>(out _) ||
            FindFlatShader("map icon") == null) {
            return null;
        }

        var holder = new GameObject(ObjectName) { layer = head.layer };
        holder.transform.SetParent(head.transform, false);
        var outline = holder.AddComponent<MapIconOutline>();
        outline.TakeSprite(head);
        outline.SetColour(colour);
        if (outline.isActiveAndEnabled) {
            outline.CreateRing();
        }
        return outline;
    }

    private void OnEnable() {
        if (SpriteRenderer != null && _material == null) {
            CreateRing();
        }
    }

    private void CreateRing() {
        _material = new Material(FindFlatShader("map icon")) { color = _colour };
        AddRing(_material, -1, Reach);
        Follow();
    }

    public void SetColour(Color colour) {
        _colour = new Color(colour.r, colour.g, colour.b, 1f);
        if (_material != null) {
            _material.color = _colour;
        }
    }

    private void OnDestroy() {
        if (_material != null) {
            Destroy(_material);
        }
    }

    protected override Vector3 CopyPosition(Vector2 direction, float reach, Mesh? mesh) {
        var size = mesh != null ? Mathf.Max(mesh.bounds.size.x, mesh.bounds.size.y) : 0f;
        return direction * (reach * size);
    }
}
