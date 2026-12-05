using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class SteelRescueTeamCheck {
    internal static void Run() {
        var team = new SteelRescueTeam([1, 2]);
        Expect(false, team.IsWiped([1, 2], []), "first death with both teammates alive");
        Expect(false, team.IsWiped([1, 2], [2]), "one teammate is still alive or only knocked out");
        Expect(false, team.IsWiped([1, 2, 3], [1, 2]), "a newly checked teammate is still alive");
        Expect(true, team.IsWiped([1, 2, 3], [3, 2, 1, 1]), "all teammates fell, including the late joiner");

        team = new SteelRescueTeam([1, 2]);
        Expect(false, team.IsWiped([1], [1]), "a survivor left instead of falling");
        Expect(false, team.IsWiped([1, 2], [1, 2]), "a departed connection ID cannot settle the old wait");

        team = new SteelRescueTeam([1, 2]);
        team.MemberLeft(2);
        Expect(false, team.IsWiped([1, 2], [1, 2]), "departure between local updates");
        Expect(false, new SteelRescueTeam([]).IsWiped([], []), "an empty team is not a co-op wipe");

        team = new SteelRescueTeam([1, 2]);
        Expect(false, team.ConfirmsWipe(7, [1, 2], 1, [2], ["6"]), "a wipe from a previous rescue");
        Expect(false, team.ConfirmsWipe(7, [1, 2], 1, [65538], ["7"]), "an invalid or missing teammate ID");
        Expect(true, team.ConfirmsWipe(7, [1, 2], 1, [2], ["7"]), "the last player died directly instead of offering a cocoon");
        Console.WriteLine("Steel Soul rescue team passed.");
    }

    private static void Expect(bool expected, bool actual, string scenario) {
        if (expected != actual) throw new InvalidOperationException($"Steel Soul rescue: {scenario}");
    }
}
