using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SSMP.Game.Client.Save;

internal sealed class SteelRescueTeam(IEnumerable<ushort> members) {
    private readonly HashSet<ushort> _members = new(members);
    private bool _memberLeft;

    internal bool IsWiped(IReadOnlyCollection<ushort> present, IEnumerable<ushort> fallen) {
        _memberLeft |= !_members.IsSubsetOf(present);
        _members.UnionWith(present);
        return !_memberLeft && _members.Count > 0 && _members.IsSubsetOf(fallen);
    }

    internal void MemberLeft(ushort id) {
        _memberLeft |= _members.Contains(id);
    }

    internal bool ConfirmsWipe(ulong localRescueKey, IReadOnlyCollection<ushort> present, ushort sender,
        IEnumerable<int> fallen, IEnumerable<string> rescueKeys) =>
        rescueKeys.Contains(KeyText(localRescueKey)) &&
        IsWiped(present, fallen.Where(id => id is >= 0 and <= ushort.MaxValue).Select(id => (ushort) id).Append(sender));

    internal static string KeyText(ulong key) => key.ToString(CultureInfo.InvariantCulture);
}
