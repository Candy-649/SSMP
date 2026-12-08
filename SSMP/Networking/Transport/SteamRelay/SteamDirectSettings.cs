using BepInEx.Configuration;
using SSMP.Logging;

namespace SSMP.Networking.Transport.SteamRelay;

internal static class SteamDirectSettings {
    private static ConfigEntry<bool> _offerDirect = null!;
    private static ConfigEntry<bool> _acceptDirect = null!;
    private static ConfigEntry<int> _port = null!;

    internal static bool? Enabled => _offerDirect.Value == AcceptDirect ? AcceptDirect : null;

    internal static bool AcceptDirect => _acceptDirect.Value;

    internal static int? HostPort {
        get {
            if (!_offerDirect.Value) return null;
            if (_port.Value is > 0 and <= 65535) return _port.Value;
            Logger.Warn("Steam UDP: invalid UDP port; using Steam relay");
            return null;
        }
    }

    internal static void Bind(ConfigFile config) {
        _offerDirect = config.Bind(
            "Steam Direct", "OfferDirect", true, "Discover a public UDP endpoint and offer direct play when hosting a Steam room."
        );
        _port = config.Bind(
            "Steam Direct", "UdpPort", 26960, "UDP listening port for Steam rooms. Forward this port to this computer if needed."
        );
        _acceptDirect = config.Bind(
            "Steam Direct", "AcceptDirect", true, "Try an encrypted direct UDP path when joining a Steam room."
        );
    }

    internal static void SetEnabled(bool enabled) {
        var config = _offerDirect.ConfigFile;
        var saveOnSet = config.SaveOnConfigSet;
        try {
            config.SaveOnConfigSet = false;
            _offerDirect.Value = enabled;
            _acceptDirect.Value = enabled;
            config.Save();
        } finally {
            config.SaveOnConfigSet = saveOnSet;
        }
    }
}
