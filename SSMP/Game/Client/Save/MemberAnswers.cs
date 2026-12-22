using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The answers of the members to something of the local player that waits for the word of every one of them (D37): a
/// yes at a prompt, a step of dialogue that they read to as well, a donation or a turn-in at a board, a wish that this
/// save read to before. It says who was asked, who said yes or no, and who is still to answer. What comes of a no, of
/// a member who left and of the time that it took is up to what waits.
/// </summary>
internal abstract class MemberAnswers {
    /// <summary>
    /// The answers to a question that is being asked now.
    /// </summary>
    protected MemberAnswers(ulong key, List<ClientPlayerData> members) {
        Key = key;
        Members = members.ConvertAll(member => (member.Id, member.Username));
        Yes = [];
        No = new Dictionary<ushort, CoopSaveUpdate>();
        Started = Time.unscaledTime;
    }

    /// <summary>
    /// The answers to a question whose own wait is over, which still count for something else.
    /// </summary>
    protected MemberAnswers(MemberAnswers answers) {
        Key = answers.Key;
        Members = answers.Members;
        Yes = answers.Yes;
        No = answers.No;
        Started = answers.Started;
    }

    /// <summary>
    /// The key of the question, which the answers come back with.
    /// </summary>
    public ulong Key { get; }

    /// <summary>
    /// Who was asked, with their names, and who is told when this ends. Kept here rather than read from the check,
    /// which can be cleared while this still waits - and the telling would then go nowhere.
    /// </summary>
    public List<(ushort Id, string Name)> Members { get; }

    /// <summary>
    /// The members who said yes, in answer to this or by getting to the same prompt or step in their own game.
    /// </summary>
    public HashSet<ushort> Yes { get; }

    /// <summary>
    /// The no of each member who gave one, which says why, or what their copy has when it is short.
    /// </summary>
    public Dictionary<ushort, CoopSaveUpdate> No { get; }

    /// <summary>
    /// When they were asked.
    /// </summary>
    public float Started { get; }

    /// <summary>
    /// Whether every member who was asked said yes.
    /// </summary>
    public bool IsAgreed => Members.TrueForAll(member => Yes.Contains(member.Id));

    /// <summary>
    /// Whether every member who was asked answered, one way or the other.
    /// </summary>
    public bool IsAnswered => Members.TrueForAll(member => HasAnswered(member.Id));

    /// <summary>
    /// Whether a member was asked.
    /// </summary>
    public bool IsAsked(ushort id) => Members.Exists(member => member.Id == id);

    /// <summary>
    /// Whether a member answered.
    /// </summary>
    public bool HasAnswered(ushort id) => Yes.Contains(id) || No.ContainsKey(id);

    /// <summary>
    /// The names of the members who haven't answered yet.
    /// </summary>
    public List<string> GetMissingNames() =>
        Members.Where(member => !HasAnswered(member.Id)).Select(member => member.Name).ToList();
}
