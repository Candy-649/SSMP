namespace SSMP.Networking.Packet.Data;

internal enum QuickAction : ushort {
    RequestCatalog,
    Catalog,
    RequestLoad,
    RequestDeclined,
    Freeze,
    Frozen,
    Waiting,
    Capture,
    CapturedPart,
    LoadPart,
    Prepared,
    Commit,
    Loaded,
    Complete,
    Fail,
    Abort
}

internal static class QuickAuthority {
    internal static bool MaySend(QuickAction action, bool fromHost, bool toHost) => action switch {
        QuickAction.RequestCatalog or QuickAction.RequestLoad or QuickAction.Frozen or QuickAction.CapturedPart or QuickAction.Prepared or
            QuickAction.Loaded or QuickAction.Fail => !fromHost && toHost,
        QuickAction.Catalog or QuickAction.RequestDeclined or QuickAction.Waiting or QuickAction.Freeze or QuickAction.Capture or QuickAction.LoadPart or
            QuickAction.Commit or QuickAction.Complete or QuickAction.Abort => fromHost && !toHost,
        _ => false
    };
}
