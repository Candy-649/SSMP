using System;
using System.Buffers;
using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal static class CreatureReplaySnapshot {
    public static Lease<T> Copy<T>(ICollection<T> items) => new(items);

    public static bool IsCurrent<TKey, TValue>(Dictionary<TKey, TValue> queue, KeyValuePair<TKey, TValue> entry)
        where TKey : notnull =>
        queue.TryGetValue(entry.Key, out var current) && EqualityComparer<TValue>.Default.Equals(current, entry.Value);

    public readonly ref struct Lease<T> {
        private readonly T[] _buffer;

        public ReadOnlySpan<T> Items { get; }

        internal Lease(ICollection<T> items) {
            var count = items.Count;
            _buffer = ArrayPool<T>.Shared.Rent(count);
            try {
                items.CopyTo(_buffer, 0);
            } catch {
                ArrayPool<T>.Shared.Return(_buffer, clearArray: true);
                throw;
            }

            Items = _buffer.AsSpan(0, count);
        }

        public void Dispose() => ArrayPool<T>.Shared.Return(_buffer, clearArray: true);
    }
}
