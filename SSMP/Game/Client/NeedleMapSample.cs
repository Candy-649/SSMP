namespace SSMP.Game.Client;

internal sealed class NeedleMapSample {
    private const float Lifetime = 2f;
    private long _iconOrder = long.MinValue;
    private long _positionOrder = long.MinValue;
    private float _receivedAt;

    internal bool AcceptIcon(long order) {
        if (order <= _iconOrder) return false;
        _iconOrder = order;
        return true;
    }

    internal bool AcceptPosition(long order, float now) {
        if (order <= _positionOrder) return false;
        _positionOrder = order;
        _receivedAt = now;
        return true;
    }

    internal bool IsCurrent(long roomOrder, float now) {
        return _positionOrder > roomOrder && _positionOrder > _iconOrder && now - _receivedAt <= Lifetime;
    }

    internal static bool IsMapPosition(float x, float y) {
        // GameMap.GetMapPosition returns this point when the room has no map object.
        return float.IsFinite(x) && float.IsFinite(y) && (x != -1000f || y != -1000f);
    }
}
