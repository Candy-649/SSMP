using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

namespace SSMP.Networking.Transport.UDP;

internal sealed class UdpMessageFraming {
    public const string ApplicationProtocol = "ssmp/udp-framing-1";
    public const int DatagramLimit = 1200;
    private const int HeaderSize = 12;
    public const int SingleDatagramPayloadLimit = DatagramLimit - HeaderSize;
    private const int MaxMessageSize = ushort.MaxValue + sizeof(ushort);
    private const int MaxFragments = 64;
    private const int MaxPendingMessages = 16;
    private const int FragmentLifetime = 2000;

    private readonly List<PendingMessage> _pending = new();
    private int _messageId;

    public void Send(byte[] buffer, int offset, int length, int sendLimit, Action<byte[], int, int> send) {
        var datagramSize = System.Math.Min(DatagramLimit, sendLimit);
        var fragmentSize = datagramSize - HeaderSize;
        if (fragmentSize <= 0 || length < 3 || length > MaxMessageSize || length > fragmentSize * MaxFragments) {
            throw new InvalidOperationException($"Cannot frame a {length}-byte SSMP message for DTLS limit {sendLimit}.");
        }

        var messageId = Interlocked.Increment(ref _messageId);
        var datagram = ArrayPool<byte>.Shared.Rent(datagramSize);
        try {
            BinaryPrimitives.WriteInt32LittleEndian(datagram.AsSpan(0, 4), messageId);
            BinaryPrimitives.WriteInt32LittleEndian(datagram.AsSpan(4, 4), length);
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(8, 2), (ushort) fragmentSize);
            for (var index = 0; index * fragmentSize < length; index++) {
                var fragmentOffset = index * fragmentSize;
                var bytes = System.Math.Min(fragmentSize, length - fragmentOffset);
                BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(10, 2), (ushort) index);
                Buffer.BlockCopy(buffer, offset + fragmentOffset, datagram, HeaderSize, bytes);
                send(datagram, 0, HeaderSize + bytes);
            }
        } finally {
            ArrayPool<byte>.Shared.Return(datagram);
        }
    }

    public byte[]? Receive(ReadOnlySpan<byte> datagram, int now) {
        if (datagram.Length <= HeaderSize || datagram.Length > DatagramLimit) {
            return null;
        }

        var messageId = BinaryPrimitives.ReadInt32LittleEndian(datagram);
        var length = BinaryPrimitives.ReadInt32LittleEndian(datagram.Slice(4));
        var fragmentSize = BinaryPrimitives.ReadUInt16LittleEndian(datagram.Slice(8));
        var index = BinaryPrimitives.ReadUInt16LittleEndian(datagram.Slice(10));
        var payload = datagram.Slice(HeaderSize);
        var offset = index * fragmentSize;
        if (fragmentSize == 0 || fragmentSize > DatagramLimit - HeaderSize ||
            length < 3 || length > MaxMessageSize || length > fragmentSize * MaxFragments ||
            offset >= length || payload.Length != System.Math.Min(fragmentSize, length - offset)) {
            return null;
        }

        while (_pending.Count > 0 && unchecked(now - _pending[0].StartedAt) >= FragmentLifetime) {
            _pending.RemoveAt(0);
        }

        if (length <= fragmentSize) {
            return IsCompleteFrameBatch(payload) ? payload.ToArray() : null;
        }

        PendingMessage? message = null;
        foreach (var pending in _pending) {
            if (pending.Id == messageId) {
                message = pending;
                break;
            }
        }

        if (message == null) {
            if (_pending.Count == MaxPendingMessages) {
                _pending.RemoveAt(0);
            }
            message = new PendingMessage(messageId, now, length, fragmentSize);
            _pending.Add(message);
        }

        if (message.Buffer.Length != length || message.FragmentSize != fragmentSize ||
            !message.AddFragment(index, offset, payload)) {
            return null;
        }

        _pending.Remove(message);
        return IsCompleteFrameBatch(message.Buffer) ? message.Buffer : null;
    }

    private static bool IsCompleteFrameBatch(ReadOnlySpan<byte> buffer) {
        while (buffer.Length >= sizeof(ushort)) {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
            if (length == 0 || length > buffer.Length - sizeof(ushort)) {
                return false;
            }
            buffer = buffer.Slice(sizeof(ushort) + length);
        }
        return buffer.IsEmpty;
    }

    private sealed class PendingMessage {
        private ulong _receivedFragments;
        private int _remainingBytes;

        public PendingMessage(int id, int startedAt, int length, int fragmentSize) {
            Id = id;
            StartedAt = startedAt;
            FragmentSize = fragmentSize;
            Buffer = new byte[length];
            _remainingBytes = length;
        }

        public int Id { get; }
        public int StartedAt { get; }
        public int FragmentSize { get; }
        public byte[] Buffer { get; }

        public bool AddFragment(int index, int offset, ReadOnlySpan<byte> payload) {
            var bit = 1UL << index;
            if ((_receivedFragments & bit) != 0) {
                return false;
            }

            payload.CopyTo(Buffer.AsSpan(offset));
            _receivedFragments |= bit;
            _remainingBytes -= payload.Length;
            return _remainingBytes == 0;
        }
    }
}
