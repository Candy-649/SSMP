using System.Buffers.Binary;
using SSMP.Networking.Transport.UDP;

namespace ProtocolCheck;

internal static class UdpFramingCheck {
    public static void Run() {
        foreach (var sendLimit in new[] { 1200, 1050 }) {
            var sender = new UdpMessageFraming();
            var receiver = new UdpMessageFraming();
            var large = MakeFrame(2900, 7);
            var small = MakeFrame(60, 19);
            var largeFragments = Encode(sender, large, sendLimit);
            var smallDatagram = Encode(sender, small, sendLimit).Single();

            Expect(receiver.Receive(largeFragments[0], 0) == null, "incomplete large message escaped");
            Expect(receiver.Receive(largeFragments[2], 1) == null, "message without its middle fragment escaped");
            Expect(receiver.Receive(smallDatagram, 2).AsSpan().SequenceEqual(small), "next complete message was lost");

            var retry = Encode(sender, large, sendLimit);
            Expect(receiver.Receive(retry[2], 3) == null, "last fragment delivered before the other fragments");
            Expect(receiver.Receive(retry[2], 4) == null, "duplicate fragment counted twice");
            Expect(receiver.Receive(retry[0], 5) == null, "partial retry escaped");
            Expect(receiver.Receive(retry[1], 6).AsSpan().SequenceEqual(large), "out-of-order retry was corrupted");

            var interleaved = MakeFrame(1400, 29);
            var interleavedFragments = Encode(sender, interleaved, sendLimit);
            Expect(receiver.Receive(interleavedFragments[1], 7) == null, "partial interleaved message escaped");
            Expect(receiver.Receive(interleavedFragments[0], 8).AsSpan().SequenceEqual(interleaved),
                "incomplete first message blocked a second fragmented message");

            var otherSender = new UdpMessageFraming();
            var otherReceiver = new UdpMessageFraming();
            var otherFragments = Encode(otherSender, interleaved, sendLimit);
            Expect(otherReceiver.Receive(otherFragments[0], 9) == null, "second connection released a partial message");
            Expect(otherReceiver.Receive(otherFragments[1], 10).AsSpan().SequenceEqual(interleaved),
                "connections reusing the same message number shared reassembly state");
            Expect(receiver.Receive(largeFragments[1], 3000) == null, "expired fragments were retained");
            Expect(new UdpMessageFraming().Receive(largeFragments[1], 11) == null, "new session reused old state");

            var batch = small.Concat(MakeFrame(80, 21)).ToArray();
            Expect(receiver.Receive(Encode(sender, batch, sendLimit).Single(), 3001).AsSpan().SequenceEqual(batch),
                "datagram could not carry multiple complete frames");
            Expect(receiver.Receive(Encode(sender, batch[..^1], sendLimit).Single(), 3002) == null,
                "datagram forwarded an unfinished application frame");

            var maxFrame = MakeFrame(ushort.MaxValue, 42);
            byte[]? decoded = null;
            foreach (var fragment in Encode(sender, maxFrame, sendLimit)) {
                decoded = receiver.Receive(fragment, 3003);
            }
            Expect(decoded.AsSpan().SequenceEqual(maxFrame), "largest application frame was corrupted");
        }

        Console.WriteLine("UDP framing passed: missing and reordered fragments, duplicates, retry, connection isolation, expiry, batches and maximum frame.");
    }

    private static byte[] MakeFrame(int length, byte value) {
        var frame = new byte[length + sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort) length);
        frame.AsSpan(sizeof(ushort)).Fill(value);
        return frame;
    }

    private static List<byte[]> Encode(UdpMessageFraming sender, byte[] frame, int sendLimit) {
        var datagrams = new List<byte[]>();
        sender.Send(frame, 0, frame.Length, sendLimit, (buffer, offset, length) => {
            Expect(length <= sendLimit, "datagram exceeds transport limit");
            datagrams.Add(buffer.AsSpan(offset, length).ToArray());
        });
        return datagrams;
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
