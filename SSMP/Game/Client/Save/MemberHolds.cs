using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client.Save;

internal sealed class MemberHolds<TKey> where TKey : notnull {
    private readonly Dictionary<TKey, HashSet<ushort>> _holders = new();

    public Dictionary<TKey, HashSet<ushort>>.KeyCollection Things => _holders.Keys;

    public IEnumerable<ushort> Members => _holders.Values.SelectMany(members => members);

    public bool Hold(TKey thing, ushort member) {
        if (!_holders.TryGetValue(thing, out var members)) {
            _holders[thing] = members = [];
        }

        return members.Add(member);
    }

    public bool Release(TKey thing, ushort member) {
        if (!_holders.TryGetValue(thing, out var members) || !members.Remove(member)) {
            return false;
        }

        if (members.Count == 0) {
            _holders.Remove(thing);
        }

        return true;
    }

    public bool IsHeld(TKey thing) {
        return _holders.ContainsKey(thing);
    }

    public int CountOf(TKey thing) {
        return _holders.TryGetValue(thing, out var members) ? members.Count : 0;
    }

    /// <summary>
    /// Removes a member's holds and returns the things they were holding alone.
    /// </summary>
    public List<TKey> Forget(ushort member) {
        var free = new List<TKey>();
        foreach (var pair in _holders) {
            if (pair.Value.Remove(member) && pair.Value.Count == 0) {
                free.Add(pair.Key);
            }
        }

        foreach (var thing in free) {
            _holders.Remove(thing);
        }

        return free;
    }

    public void Drop(TKey thing) {
        _holders.Remove(thing);
    }

    public void Clear() {
        _holders.Clear();
    }
}
