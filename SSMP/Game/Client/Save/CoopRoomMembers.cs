using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Save;

internal static class CoopRoomMembers {
    internal static ushort[] Snapshot(IEnumerable<ushort> checkedMembers,
        IReadOnlyDictionary<ushort, ClientPlayerData> players, ushort? except = null) =>
        checkedMembers.Where(id => id != except && id != CoopTargets.Everyone &&
                                   players.TryGetValue(id, out var member) && member.IsInLocalScene)
            .Distinct().OrderBy(id => id).ToArray();
}
