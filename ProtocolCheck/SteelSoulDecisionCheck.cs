using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace ProtocolCheck;

internal static class SteelSoulDecisionCheck {
    public static void Run() {
        var root = Directory.CreateTempSubdirectory("ssmp-steel-");
        try {
            CheckVanillaCoroutine();
            CheckDecision(root.FullName);
            CheckRecovery(root.FullName);
            CheckDisconnect(root.FullName);
            CheckDelayedDecision(root.FullName);
            CheckLobbyArrival(root.FullName);
            CheckCommitFailure(root.FullName);
        } finally {
            root.Delete(true);
        }
        Console.WriteLine("Steel Soul decisions passed: local interception, simultaneous deaths, stale confirmation, no timeout, latest checkpoint selection, stale save refusal and retry.");
    }

    private static void CheckVanillaCoroutine() {
        int started = 0, finished = 0;
        System.Collections.IEnumerator Die() {
            started++;
            yield return "death animation";
            finished++;
        }
        var gate = new SteelDeathGate(Die());
        var wait = gate.Wait();
        for (var frame = 0; frame < 120; frame++) {
            Expect(wait.MoveNext() && started == 0, "A suspended death reached the vanilla coroutine.");
        }
        gate.Cancel();
        Expect(!wait.MoveNext() && gate.Confirm() == null && started == 0, "A restored checkpoint played the original death.");

        gate = new SteelDeathGate(Die());
        wait = gate.Wait();
        var death = gate.Confirm();
        Expect(death != null && gate.Confirm() == null && wait.MoveNext(), "The death must resume exactly once.");
        Expect(death!.MoveNext() && (string) death.Current == "death animation" && !death.MoveNext() &&
            !wait.MoveNext() && started == 1 && finished == 1, "Confirmed death lost its vanilla continuation.");
    }

    private static CoopSave[] Team(string directory, string name) {
        Application.persistentDataPath = Path.Combine(directory, name);
        var team = new[] { new CoopSave(0), new CoopSave(1), new CoopSave(2) };
        foreach (var player in team) {
            player.SteelProtectionEnabled = () => true;
            foreach (var peer in team.Where(p => p != player)) player.Connect(peer);
        }
        Pump(team);
        return team;
    }

    private static void CheckDecision(string directory) {
        var team = Team(directory, "no-checkpoint");
        var host = team[0];
        var first = team[1];
        var second = team[2];
        first.SteelProtectionEnabled = () => false;
        first.ReceiveFatalHit();
        Expect(first.VanillaDeaths == 1 && !first.SteelPending, "Disabled protection changed vanilla death.");
        first.SteelProtectionEnabled = () => true;
        first.ReceiveFatalHit();
        Expect(first.SteelHeld && first.VanillaDeaths == 1, "The victim did not stop locally before any packet was delivered.");
        Pump(team);
        Expect(team.All(p => p.SteelPending && p.SteelHeld) && host.SteelCanDecide &&
            !first.SteelCanDecide && host.SteelVictims.Contains(first.Self.Username), "The host must decide for the frozen team.");
        Expect(host.SteelCheckpoint() == null, "An empty slot appeared recoverable.");
        host.QuickSaveNow();
        host.QuickLoadNow();
        second.QuickLoadNow();
        Pump(team);
        Expect(!host.QuickBusy && host.QuickRequester.Length == 0 && host.QuickSlotLabel().Length == 0,
            "An ordinary quick-save command bypassed the pending Steel Soul decision.");
        var earlier = host.SteelRevision;
        second.ReceiveFatalHit();
        Pump(team);
        Expect(host.SteelRevision != earlier && host.SteelVictims.Contains(second.Self.Username), "A second victim was missing from the decision.");
        first.SteelAcceptDeath(host.SteelRevision);
        host.SteelAcceptDeath(earlier);
        host.SteelLoad(host.SteelCheckpoint());
        Time.realtimeSinceStartup += 24 * 3600;
        Pump(team);
        Expect(team.All(p => p.SteelPending) && first.VanillaDeaths == 1 && second.VanillaDeaths == 0,
            "An unavailable save, guest, stale confirmation or timeout released a death.");
        var decision = host.SteelRevision;
        host.RejectSlotWrite = true;
        host.SteelAcceptDeath(decision);
        Pump(team);
        Expect(team.All(p => p.SteelPending && p.SteelHeld), "A failed invalidation released the held deaths.");
        host.RejectSlotWrite = false;
        decision = host.SteelRevision;
        host.SteelAcceptDeath(decision);
        Pump(team);
        host.SteelAcceptDeath(decision);
        Pump(team);
        Expect(first.VanillaDeaths == 2 && second.VanillaDeaths == 1 && host.VanillaDeaths == 0 &&
            team.All(p => !p.SteelPending && !p.SteelHeld), "The final host decision must resume exactly the affected deaths once.");
    }

    private static void CheckRecovery(string directory) {
        var team = Team(directory, "previous");
        var host = team[0];
        foreach (var player in team) player.State = "first-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        var stale = host.SteelCheckpoint();
        foreach (var player in team) player.State = "second-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        host.ReceiveFatalHit();
        Pump(team);
        host.SteelLoad(stale);
        Pump(team);
        Expect(team.All(p => p.SteelHeld) && host.Epoch == 0,
            "A stale decision restored a different generation than the one displayed.");
        team[2].RejectPreparation = true;
        host.SteelLoad(host.SteelCheckpoint());
        Pump(team);
        Expect(team.All(p => p.SteelPending && p.SteelHeld && p.VanillaDeaths == 0), "Preparation failure released the lethal hit.");
        team[2].RejectPreparation = false;
        host.SteelLoad(host.SteelCheckpoint());
        Pump(team);
        Expect(team.All(p => !p.SteelPending && !p.SteelHeld && p.VanillaDeaths == 0 &&
            p.State == "second-" + p.Self.Id), "Retry did not restore each player and discard the suspended death.");
    }

    private static void CheckDisconnect(string directory) {
        var team = Team(directory, "disconnect");
        var host = team[0];
        var victim = team[1];
        foreach (var player in team) player.State = "before-disconnect-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        victim.ReceiveFatalHit();
        Pump(team);
        var revision = host.SteelRevision;
        victim.LoseConnection();
        host.LosePeer(victim);
        team[2].LosePeer(victim);
        host.SteelAcceptDeath(revision);
        Time.realtimeSinceStartup += 180;
        Pump(team);
        Expect(victim.HasLocalSteelDeath && victim.SteelHeld && host.SteelPending && !host.SteelCanDecide,
            "A disconnect accepted an irreversible decision or released the victim.");
        var attempts = 0;
        var joiningLobby = false;
        victim.IsJoiningOriginalLobby = () => joiningLobby;
        victim.RetryOriginalRoom = () => {
            attempts++;
            joiningLobby = true;
        };
        Expect(victim.SteelCanReconnect, "The held decision has no reconnect action.");
        victim.ReconnectSteelRoom();
        victim.ReconnectSteelRoom();
        Expect(attempts == 1 && victim.SteelConnecting && !victim.SteelCanLeave && victim.SteelHeld,
            "A repeated click duplicated the connection attempt or dropped the hold.");
        Expect(!victim.SteelCanReconnect && !victim.Connected, "Lobby coordination must count as an active retry before transport startup.");
        victim.BeginConnectionAttempt();
        joiningLobby = false;
        Expect(victim.SteelConnecting && !victim.SteelCanReconnect, "The handoff to the transport exposed a second retry.");
        victim.LoseConnection();
        Expect(victim.SteelCanReconnect && victim.HasLocalSteelDeath, "Failed reconnect lost the held decision.");
        victim.ReconnectSteelRoom();
        Expect(attempts == 2, "Could not redial the original room after a failed attempt.");
        joiningLobby = false;
        foreach (var peer in team.Where(p => p != victim)) {
            victim.Connect(peer);
            peer.Connect(victim);
        }
        Pump(team);
        Expect(host.SteelCanDecide, "Returning members did not rejoin the held decision.");
        host.SteelLoad(host.SteelCheckpoint());
        Pump(team);
        Expect(team.All(p => !p.SteelPending && p.VanillaDeaths == 0), "Disconnected victim could not recover on return.");
    }

    private static void CheckDelayedDecision(string directory) {
        var team = Team(directory, "late-hit");
        var host = team[0];
        var guest = team[1];
        guest.ReceiveFatalHit();
        host.SteelProtectionEnabled = () => false;
        Pump(team);
        Expect(host.SteelCanDecide, "A setting change stranded a death already intercepted by a guest.");
        host.SteelAcceptDeath(host.SteelRevision);
        host.ReceiveFatalHit();
        Pump(team);
        Expect(team.All(p => p.SteelPending && p.VanillaDeaths == 0) && host.SteelCanAcceptDeath,
            "A newly affected player must invalidate the earlier decision.");
        host.SteelAcceptDeath(host.SteelRevision);
        CoopSaveUpdate? delayed = null;
        QuickSaveSessionCheck.Pump(team, (sender, packet) => {
            if (sender != host || (QuickAction) packet.Part != QuickAction.SteelResolved ||
                packet.TargetId != guest.Self.Id) return true;
            delayed = packet;
            return false;
        });
        Expect(delayed != null && host.HasLocalSteelDeath && host.VanillaDeaths == 0 && guest.VanillaDeaths == 0,
            "The host ended its own run before the other victim received the decision.");
        Expect(!host.SteelCanLeave, "A healthy room offered to exit while a decision was in transit.");
        guest.LoseConnection();
        host.LosePeer(guest);
        team[2].LosePeer(guest);
        Expect(host.SteelCanLeave && guest.SteelCanLeave && host.VanillaDeaths == 0,
            "Losing the last receipt stranded the host or released the held death.");
        foreach (var peer in team.Where(p => p != guest)) {
            guest.Connect(peer);
            peer.Connect(guest);
        }
        guest.Receive(host, delayed!);
        guest.Receive(host, delayed!);
        Pump(team);
        Expect(host.VanillaDeaths == 1 && guest.VanillaDeaths == 1 && team[2].VanillaDeaths == 0 &&
            team.All(p => !p.SteelPending), "Retransmitting the decision replayed or lost a permanent death.");
    }

    private static void CheckLobbyArrival(string directory) {
        var team = Team(directory, "lobby");
        var host = team[0];
        foreach (var player in team) player.State = "older-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        foreach (var player in team) player.State = "original-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        team[1].ReceiveFatalHit();
        Pump(team);
        var joining = new CoopSave(3) { SteelRuntimeSlotActive = false, State = "in lobby" };
        foreach (var member in team) {
            member.Connect(joining, loaded: false);
            joining.Connect(member, loaded: false);
        }
        var online = team.Append(joining).ToArray();
        Pump(online);
        Expect(host.SteelCanDecide && host.SteelCheckpoint() != null, "A new lobby participant blocked the original team's checkpoint.");
        host.SteelLoad(host.SteelCheckpoint());
        Pump(online);
        Expect(team.All(p => !p.SteelPending && p.Epoch != 0 && p.VanillaDeaths == 0 && p.State == "original-" + p.Self.Id) &&
            !joining.SteelPending && joining.Epoch == 0 && joining.State == "in lobby",
            "Reload did not use the latest checkpoint for the original team.");
    }

    private static void CheckCommitFailure(string directory) {
        var team = Team(directory, "partial-commit");
        var host = team[0];
        foreach (var player in team) player.State = "saved-" + player.Self.Id;
        host.QuickSaveNow();
        Pump(team);
        team[1].ReceiveFatalHit();
        Pump(team);
        team[2].RejectCommit = true;
        host.SteelLoad(host.SteelCheckpoint());
        Pump(team);
        Expect(team.All(p => p.SteelPending && p.SteelHeld && p.VanillaDeaths == 0),
            "A partially applied reload lost the suspended death.");
        host.SteelAcceptDeath(host.SteelRevision);
        Pump(team);
        Expect(team.All(p => p.VanillaDeaths == 0), "An old-world death resumed after a partially applied reload.");
        team[2].RejectCommit = false;
        host.SteelLoad(host.SteelCheckpoint());
        Pump(team);
        Expect(team.All(p => !p.SteelPending && p.State == "saved-" + p.Self.Id && p.VanillaDeaths == 0),
            "Could not recover a partially applied reload.");
    }

    private static void Pump(CoopSave[] team) => QuickSaveSessionCheck.Pump(team);

    private static void Expect(bool ok, string message) {
        if (!ok) throw new InvalidOperationException(message);
    }
}
