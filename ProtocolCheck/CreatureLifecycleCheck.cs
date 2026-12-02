using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Networking;

namespace ProtocolCheck;

internal static class CreatureLifecycleCheck {
    public static void Run() {
        CheckTransferBeforeRoster();
        CheckSamePacket();
        CheckResyncBeforeTransfer();
        CheckLinkGapAndReconnect();
        Console.WriteLine("Creature lifecycle passed: role handover, delayed roster, short gap and fresh connection.");
    }

    private static void CheckTransferBeforeRoster() {
        var received = new ReceivedSequenceWindow();
        received.Record(32_000);
        received.Record(64_000);
        received.Record(0);

        var authority = new SceneAuthority();
        Expect(authority.CanApply(received.OrderOf(0), transfer: true), "A transfer can settle an unknown role");
        Expect(authority.Set(true, received.OrderOf(0), transfer: true), "An explicit promotion triggers handover");
        Expect(SceneAuthority.CanResumeHeldCreatures(true, authority.Role), "The new host must resume held creatures");

        received.Record(2);
        var resentRosterOrder = received.OrderOf(2) + ReceivedSequenceWindow.SequenceOffset(ushort.MaxValue, 2);
        Expect(!authority.CanApply(resentRosterOrder, transfer: false),
            "A roster sent before the transfer must be rejected even when resent after it");
        Expect(!authority.CanApply(received.OrderOf(ushort.MaxValue), transfer: true),
            "A transfer from before the wrap must not overwrite the current assignment");
        Expect(authority.CanApply(received.OrderOf(2), transfer: false), "A fresh roster can settle the room");
        authority.Set(true, received.OrderOf(2), transfer: false);

        received.Record(32_000);
        received.Record(64_000);
        received.Record(2);
        Expect(authority.CanApply(received.OrderOf(2), transfer: true),
            "The same sequence one full wrap later must still be newer");
    }

    private static void CheckSamePacket() {
        var rosterFirst = new SceneAuthority();
        rosterFirst.Set(false, 5, transfer: false);
        Expect(rosterFirst.CanApply(5, transfer: true), "A transfer in the same packet takes precedence");
        rosterFirst.Set(true, 5, transfer: true);
        Expect(!rosterFirst.CanApply(5, transfer: true), "A duplicate transfer must not run the host callbacks twice");
        Expect(!rosterFirst.CanApply(5, transfer: false), "A roster in that packet must not undo the transfer");
    }

    private static void CheckResyncBeforeTransfer() {
        var authority = new SceneAuthority();
        Expect(!authority.Set(false, 5, transfer: false), "An initial follower is not a handover");
        Expect(authority.Set(true, 7, transfer: false), "A fresh roster that promotes a follower triggers handover");
        Expect(!authority.CanApply(6, transfer: true), "A delayed explicit promotion must not repeat the handover");
        Expect(!authority.Set(true, 8, transfer: false), "A later snapshot of the same role is not a handover");
    }

    private static void CheckLinkGapAndReconnect() {
        var authority = new SceneAuthority();
        authority.Set(false, 90, transfer: false);
        var blow = new CreatureBlow(4, 12);
        var queue = new CreatureBlowQueue<CreatureBlow>(blow, blow, 10, static step => step);
        var protection = new CreatureRecoveryProtection();
        protection.Begin(11);

        Expect(authority.Role == false && !SceneAuthority.CanResumeHeldCreatures(true, authority.Role),
            "A receive gap leaves the connection following the current host");
        Expect(protection.Sample(12, queue.Count > 0) && queue.OnReplay(blow) && queue.TakeReadySteps().Single() == blow,
            "The short gap must allow its queued step to catch up during protection");

        authority = default;
        protection.Clear();
        Expect(SceneAuthority.CanResumeHeldCreatures(false, authority.Role), "A disconnect must allow local steps");
        Expect(!SceneAuthority.CanResumeHeldCreatures(true, authority.Role), "A new connection awaits its own role");
        Expect(!protection.Active && authority.CanApply(1, transfer: false),
            "A fresh connection must accept its own packet order and recovery window");
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
