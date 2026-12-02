namespace SSMP.Game.Client.Entity;

internal struct SceneAuthority {
    private long _order;
    private bool _fromTransfer;

    public bool? Role { get; private set; }

    public bool CanApply(long order, bool transfer) =>
        Role == null || order > _order || order == _order && transfer && !_fromTransfer;

    public bool Set(bool host, long order, bool transfer) {
        var tookOver = host && (Role == false || Role == null && transfer);
        Role = host;
        _order = order;
        _fromTransfer = transfer;
        return tookOver;
    }

    public static bool CanResumeHeldCreatures(bool connected, bool? role) => !connected || role == true;
}
