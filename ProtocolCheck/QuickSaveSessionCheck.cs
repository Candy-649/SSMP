using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace ProtocolCheck;

internal static class QuickSaveSessionCheck {
    public static void Run() {
        Application.persistentDataPath = Path.Combine(Path.GetTempPath(), "ssmp-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Application.persistentDataPath);
        try {
            CheckTransfer();
            CheckAuthority();
            CheckSession();
        } finally {
            Directory.Delete(Application.persistentDataPath, true);
        }
        Console.WriteLine("Team quick save passed: chunk integrity, role checks, three-player capture and repeated rollback, request approval, prepare refusal, transfer timeout and commit failure.");
    }

    private static void CheckSession() {
        var team = new[] { new CoopSave(0), new CoopSave(1), new CoopSave(2) };
        var host = team[0];
        var guest = team[1];
        var other = team[2];
        var noise = new byte[8000];
        new Random(1).NextBytes(noise);
        foreach (var player in team) {
            player.State = player.Self.SaveKey + Convert.ToBase64String(noise);
            foreach (var peer in team.Where(p => p != player)) {
                player.Connect(peer);
            }
        }

        string guestToast = "";
        guest.QuickNotice += s => guestToast = s;
        host.QuickSaveNow();
        Pump(team, (sender, packet) => sender != other || (QuickAction) packet.Part != QuickAction.Frozen);
        Expect(team.All(p => p.Frozen && p.Captures == 0), "No captures are valid until the full team is frozen.");
        Time.realtimeSinceStartup += 91;
        Pump(team);
        Expect(team.All(p => !p.Frozen), "A stalled freeze barrier must be reversible.");
        host.DelaySlotWrite = true;
        host.QuickSaveNow();
        Expect(host.Frozen, "Host must freeze before requesting captures.");
        Pump(team);
        Expect(team.All(p => p.Frozen && p.QuickSlotLabel().Length == 0) && host.CompleteSlotWrite != null,
            "A captured save must wait for the native slot write before announcing success.");
        host.CompleteSlotWrite!();
        host.DelaySlotWrite = false;
        Pump(team);
        Expect(guest.Generation > 0 && guest.Generation == other.Generation, "Guests did not receive the committed generation.");
        Expect(team.All(p => !p.Frozen && p.QuickSlotLabel() != ""), "Capture must publish to all players.");

        var english = host.QuickSlotLabel();
        Expect(english.StartsWith("Deep Docks · ") && guestToast.EndsWith(english),
            "Save toast and slot must show the same localized area and save time.");
        TeamCherry.Localization.Language.Selected = 1;
        Expect(guest.QuickSlotLabel() == english.Replace("Deep Docks", "深坞") &&
            QuickSaveLocation.Area("UnmappedRoom") == "UnmappedRoom",
            "Clients must format the host's scene locally and keep unknown room IDs usable.");
        TeamCherry.Localization.Language.Selected = 0;

        foreach (var player in team) {
            player.State = "second-" + player.Self.SaveKey;
        }
        var current = team.Select(p => p.State).ToArray();
        host.QuickSaveNow();
        Pump(team);
        host.RejectSlotWrite = true;
        foreach (var player in team) player.State = "failed-write";
        host.QuickSaveNow();
        Pump(team);
        host.RejectSlotWrite = false;
        Expect(team.All(p => !p.Frozen) && guestToast == "Could not write the save slot.",
            "A failed native write was reported as a committed save.");
        for (var i = 0; i < 3; i++) {
            foreach (var player in team) {
                player.State = "spent";
            }
            guest.QuickLoadNow();
            Pump(team);
            Expect(host.QuickRequester.Contains(guest.Self.Username) && team.All(p => p.State == "spent"),
                "A guest must wait for host approval.");
            host.QuickAnswerRequest(true);
            Pump(team);
            Expect(current.SequenceEqual(team.Select(p => p.State)), "Every player must recover their own latest saved state.");
            Expect(host.Epoch != 0 && team.All(p => p.Epoch == host.Epoch && !p.Frozen), "All epochs must agree.");
        }
        var epoch = host.Epoch;
        other.RejectPreparation = true;
        host.QuickLoadNow();
        Pump(team);
        Expect(current.SequenceEqual(team.Select(p => p.State)) && team.All(p => !p.Frozen && p.Epoch == epoch),
            "A failed preparation must release everyone without applying any snapshot.");
        other.RejectPreparation = false;

        host.QuickSaveNow();
        Pump(team, (sender, packet) => sender != other || (QuickAction) packet.Part != QuickAction.CapturedPart);
        Time.realtimeSinceStartup += 91;
        Pump(team);
        Expect(team.All(p => !p.Frozen), "Timeout must release the team.");
        host.QuickLoadNow();
        Pump(team);
        Expect(current.SequenceEqual(team.Select(p => p.State)), "An incomplete capture replaced the current checkpoint.");

        other.RejectCommit = true;
        host.QuickLoadNow();
        Pump(team);
        Expect(team.All(p => !p.Connected), "Divergent players continued after commit failure.");
    }

    internal static void Pump(CoopSave[] team, Func<CoopSave, CoopSaveUpdate, bool>? deliver = null) {
        for (var i = 0; i < 100; i++) {
            Time.realtimeSinceStartup += .06f;
            foreach (var sender in team) {
                sender.Tick();
                while (sender.Sent.TryDequeue(out var packet)) {
                    if (deliver?.Invoke(sender, packet) == false) continue;
                    foreach (var peer in team.Where(p => p.Connected && p != sender &&
                        (packet.TargetId == CoopTargets.Everyone || packet.TargetId == p.Self.Id))) {
                        if (QuickAuthority.MaySend((QuickAction) packet.Part, sender.QuickIsHost, peer.QuickIsHost)) {
                            peer.Receive(sender, packet);
                        }
                    }
                }
            }
        }
    }

    private static void CheckAuthority() {
        foreach (var action in Enum.GetValues<QuickAction>()) {
            Expect(!QuickAuthority.MaySend(action, false, false), "Guest packets must never control another guest.");
        }
        Expect(!QuickAuthority.MaySend(QuickAction.Commit, false, true), "A guest could initiate a commit.");
        Expect(!QuickAuthority.MaySend((QuickAction) 65535, true, false), "Unknown action was forwarded.");
    }

    private static void CheckTransfer() {
        var data = new byte[2100];
        new Random(7).NextBytes(data);
        var digest = QuickSaveTransfer.Digest(data);
        var transfer = new QuickSaveTransfer(data.Length, digest);
        Expect(transfer.Accept(data.Length, digest, 2, data[1800..]) == null &&
            transfer.Accept(data.Length, digest, 2, data[1800..]) == null &&
            transfer.Accept(data.Length, digest, 0, data[..900]) == null &&
            data.SequenceEqual(transfer.Accept(data.Length, digest, 1, data[900..1800])!), "Reordered or duplicate chunks broke a transfer.");
        var corrupt = new QuickSaveTransfer(10, digest);
        try {
            corrupt.Accept(10, digest, 0, data[..10]);
            throw new Exception("Corrupt snapshot passed the transfer checksum.");
        } catch (InvalidDataException) { }
    }

    private static void Expect(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }
}
