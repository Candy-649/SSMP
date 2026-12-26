using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The members who hold each thing of a kind that stays held while anyone holds it (D48): the plates they stand on, the
/// rings they hang on, the cogs that caught them, the hatches and toll benches they keep open or up in their games, the
/// people they talk to. Each kind does what holding and letting go do in its own code, and asks this whether a member's
/// word let a thing go as the last of them, and which things a member who left held.
/// </summary>
/// <typeparam name="TKey">What a thing of the kind is known by.</typeparam>
internal sealed class MemberHolds<TKey> where TKey : notnull {
    /// <summary>
    /// The members who hold each thing; a thing that nobody holds is not in it.
    /// </summary>
    private readonly Dictionary<TKey, HashSet<ushort>> _holders = new();

    /// <summary>
    /// The things that members hold, gone through without garbage, as kinds that keep them held do every frame.
    /// </summary>
    public Dictionary<TKey, HashSet<ushort>>.KeyCollection Things => _holders.Keys;

    /// <summary>
    /// The members who hold anything.
    /// </summary>
    public IEnumerable<ushort> Members => _holders.Values.SelectMany(members => members).Distinct();

    /// <summary>
    /// Notes that a member holds a thing. Whether they did not hold it already.
    /// </summary>
    public bool Hold(TKey thing, ushort member) {
        if (!_holders.TryGetValue(thing, out var members)) {
            _holders[thing] = members = [];
        }

        return members.Add(member);
    }

    /// <summary>
    /// Notes that a member let go of a thing. Whether they held it.
    /// </summary>
    public bool Release(TKey thing, ushort member) {
        if (!_holders.TryGetValue(thing, out var members) || !members.Remove(member)) {
            return false;
        }

        if (members.Count == 0) {
            _holders.Remove(thing);
        }

        return true;
    }

    /// <summary>
    /// Whether any member holds a thing.
    /// </summary>
    public bool IsHeld(TKey thing) {
        return _holders.ContainsKey(thing);
    }

    /// <summary>
    /// Whether a member holds a thing.
    /// </summary>
    public bool IsHeldBy(TKey thing, ushort member) {
        return _holders.TryGetValue(thing, out var members) && members.Contains(member);
    }

    /// <summary>
    /// How many members hold a thing.
    /// </summary>
    public int CountOf(TKey thing) {
        return _holders.TryGetValue(thing, out var members) ? members.Count : 0;
    }

    /// <summary>
    /// Lets go of all that a member held, for a member who left. The things that nobody holds any more, for the kind
    /// to let go of.
    /// </summary>
    public List<TKey> Forget(ushort member) {
        var free = new List<TKey>();
        foreach (var pair in _holders.ToList()) {
            if (pair.Value.Remove(member) && pair.Value.Count == 0) {
                _holders.Remove(pair.Key);
                free.Add(pair.Key);
            }
        }

        return free;
    }

    /// <summary>
    /// Forgets who holds a thing, without letting go of it.
    /// </summary>
    public void Drop(TKey thing) {
        _holders.Remove(thing);
    }

    /// <summary>
    /// Forgets who holds anything, for a new room or the end of the check with the members.
    /// </summary>
    public void Clear() {
        _holders.Clear();
    }
}
