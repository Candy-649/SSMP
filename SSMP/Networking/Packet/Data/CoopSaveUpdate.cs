using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for co-op saves: checking the saves of the players while all of them are in them, the world progress
/// of a save that the other players add to theirs, and mechanisms that a player used, which the games of the other
/// players replay. It goes to one other player or to every other player.
/// </summary>
internal class CoopSaveUpdate : IPacketData, IMadeInOrder {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The ID of the player that the update comes from. The server fills it in for the player who receives it.
    /// </summary>
    public ushort PlayerId { get; set; }

    /// <summary>
    /// The ID of the player that the update goes to, or <see cref="CoopTargets.Everyone"/> for every other player.
    /// </summary>
    public ushort TargetId { get; set; }

    /// <summary>
    /// What the update is about.
    /// </summary>
    public CoopSaveUpdateKind Kind { get; set; }

    /// <summary>
    /// For a hello, world progress and leaving, the key of the check, which tells newer checks from older ones. For a
    /// lift, a count that grows with every ride that the sender starts. For an answer about a delivery that broke, the
    /// <see cref="Sequence"/> of the report that it answers.
    /// </summary>
    public ulong Key { get; set; }

    /// <summary>
    /// For a hello, the save key that the co-op save of the sender has for the player it goes to. For the layout of a
    /// room of the maze and a door taken in it, the save key of the player who came in or went through first.
    /// </summary>
    public string PartnerKey { get; set; } = "";

    /// <summary>
    /// For world progress, which part of the progress this is, counting from 0. For a lift that stops at stops, the
    /// stop.
    /// </summary>
    public ushort Part { get; set; }

    /// <summary>
    /// For world progress, how many parts the progress is sent in. For a hello, 0 for one that starts a check and 1 for
    /// one that answers. For an interaction, 1 if the use of the other player had arrived before the sender used it.
    /// For key dialogue, 1 when it starts, 0 when it ends and 2 when it couldn't start without the other player. For a
    /// call of a lift, 1 if the sender is inside it. For the state of a lift, 1 while it moves. For driving a carriage,
    /// 1 while the sender holds its button. For a delivery that broke, 0 when it broke for the sender, 1 when the sender
    /// still carries theirs and 2 when the sender doesn't either. For a hatch, 1 while the sender keeps it open and 0
    /// once they don't. For a toll bench, 1 while the sender keeps it up and 0
    /// once they don't.
    /// </summary>
    public ushort PartCount { get; set; }

    /// <summary>
    /// For world progress, the records of beaten bosses in the save of the sender, and for a boss fight, its scene. For
    /// bringing the other player to a delivery, the door of its scene to come in through.
    /// </summary>
    public List<string> Records { get; set; } = [];

    /// <summary>
    /// For world progress, the scenes of the saved objects of the world that are set, in the order of
    /// <see cref="ItemIds"/>.
    /// </summary>
    public List<string> ItemScenes { get; set; } = [];

    /// <summary>
    /// For world progress, the IDs of the saved objects of the world that are set, in the order of
    /// <see cref="ItemScenes"/>. For dialogue that accepted or completed wishes, what it took and gave, each after the
    /// index of its wish in <see cref="WishNames"/> or -1 for all of them, in the order of <see cref="Amounts"/>.
    /// </summary>
    public List<string> ItemIds { get; set; } = [];

    /// <summary>
    /// For changes of the world, interactions and world progress, the names of flags of the player data: booleans,
    /// integers and enums. In the order of <see cref="FlagValues"/>.
    /// </summary>
    public List<string> FlagNames { get; set; } = [];

    /// <summary>
    /// The values of the flags of the player data in <see cref="FlagNames"/>, with 1 and 0 for booleans and the numbers
    /// of enum values.
    /// </summary>
    public List<int> FlagValues { get; set; } = [];

    /// <summary>
    /// For changes of the wish log and world progress, the names of wishes and rumours, in the order of
    /// <see cref="WishValues"/>. For dialogue, the wishes that it accepted or completed, and for the progress of
    /// wishes, a wish for each of its targets. For a question about what the other player carries for wishes, the
    /// wishes, and for its answer, or for a refused turn-in, a wish for each of its targets.
    /// </summary>
    public List<string> WishNames { get; set; } = [];

    /// <summary>
    /// The packed states of the wishes and rumours in <see cref="WishNames"/>. For the progress of wishes and for what
    /// the sender carries for them, the index of each target.
    /// </summary>
    public List<int> WishValues { get; set; } = [];

    /// <summary>
    /// For world progress, the play time of the save of the sender in seconds. For the state of a lift, how long the
    /// sender has been in its room.
    /// </summary>
    public float PlayTime { get; set; }

    /// <summary>
    /// For changes of the world, changes of the wish log, interactions and deliveries that broke for the sender, the
    /// check that the sender was in, in the upper half, and a count that grows with every such update of the sender, in
    /// the lower half. The network can deliver an update that it sent again after a newer one, which this tells apart.
    /// For a toll bench, a count that grows with every such update of the sender, for the same reason. For a step of a
    /// creature that every game runs by itself that a blow of another player set off, and for the word that the scene
    /// host's game is through with such a blow, the number of the blow in the game of the player who struck (see
    /// CoopHitUpdate.Strike).
    /// </summary>
    public ulong Sequence { get; set; }

    /// <summary>
    /// For key dialogue, the amounts of what it took and gave in <see cref="ItemIds"/>, and for the progress of wishes,
    /// the progress of the targets in <see cref="WishNames"/>. For what the sender carries for wishes, how much of each
    /// target. For a trap going off, the dice of the sender's game as it went off (see <c>SharedDice</c>).
    /// </summary>
    public List<int> Amounts { get; set; } = [];

    /// <summary>
    /// For an interaction, the scene of the object that the sender used. For a lift, the scene of the lift. For a
    /// delivery, the scene of the character that takes it in. For a hatch or a toll bench, its scene.
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// For an interaction, a lift, a hatch or a toll bench, the path of the object in its scene.
    /// </summary>
    public string ObjectPath { get; set; } = "";

    /// <summary>
    /// For an interaction, the name of the FSM of the object that runs it, or empty for an item receptacle. For a lift,
    /// the name of the FSM that runs it, empty for a cage lift, or ManualLift for a carriage.
    /// </summary>
    public string FsmName { get; set; } = "";

    /// <summary>
    /// For an interaction, the state of the FSM in which its change to the world starts. For a lift that an FSM runs,
    /// the state that its ride goes to.
    /// </summary>
    public string StateName { get; set; } = "";

    /// <summary>
    /// For a lift, where it was when the update was sent: its height, or for a carriage the part of its way, its
    /// speed and the direction that it speeds up to. For bringing the other player to a delivery, where the sender
    /// stands. For a hatch that the sender keeps open, which way it opened.
    /// </summary>
    public List<float> Values { get; set; } = [];

    /// <summary>
    /// Names that a kind of update carries as a set, like the boss scenes that the save of the sender has
    /// unlocked. They only ever get added, so both games take the union of them. For a hatch over a way out of the
    /// room, the scene that the way leads to and the door of that scene that it comes in at, in that order.
    /// </summary>
    public List<string> Names { get; set; } = [];

    /// <summary>
    /// For a part of the host's save, its bytes.
    /// </summary>
    public byte[] Bytes { get; set; } = [];

    /// <summary>
    /// For a step of a creature that every game runs by itself, or a round of a machine of the room, when this game got
    /// it, in seconds of real time. It is not sent.
    /// </summary>
    public float CameAt { get; set; }

    /// <summary>
    /// For a step of a creature that every game runs by itself, the state that its state machine went to with the step
    /// before it that came here, or null for the first that came. It is not sent.
    /// </summary>
    public string? LeftThere { get; set; }

    /// <summary>
    /// For a step of a creature that every game runs by itself, how long after the step before it of its state machine
    /// it came here, in seconds of real time. It is not sent.
    /// </summary>
    public float StayedThere { get; set; }

    /// <inheritdoc />
    public uint Order { get; set; }

    /// <summary>
    /// The frame of the sender's game in which it went out (Time.frameCount), which for a step of a creature that every
    /// game runs by itself, and for the word of its death, is the frame in which that game made it: where a game sets a
    /// creature through such steps in one go, those that were made in the frame of the last of them, or of its death,
    /// play as the game has them (see CoopSave.OwnCreatures).
    /// </summary>
    public uint Frame { get; set; }

    /// <summary>
    /// A copy of this update with lists of its own, for sending the same update to one more player.
    /// </summary>
    public CoopSaveUpdate Copy() {
        return new CoopSaveUpdate {
            PlayerId = PlayerId,
            TargetId = TargetId,
            Kind = Kind,
            Key = Key,
            PartnerKey = PartnerKey,
            Part = Part,
            PartCount = PartCount,
            Records = [..Records],
            ItemScenes = [..ItemScenes],
            ItemIds = [..ItemIds],
            FlagNames = [..FlagNames],
            FlagValues = [..FlagValues],
            WishNames = [..WishNames],
            WishValues = [..WishValues],
            PlayTime = PlayTime,
            Sequence = Sequence,
            Amounts = [..Amounts],
            Scene = Scene,
            ObjectPath = ObjectPath,
            FsmName = FsmName,
            StateName = StateName,
            Values = [..Values],
            Names = [..Names],
            Bytes = [..Bytes],
            Order = Order,
            Frame = Frame
        };
    }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(TargetId);
        packet.Write((byte) Kind);
        packet.Write(Key);
        packet.Write(PartnerKey);
        packet.Write(Part);
        packet.Write(PartCount);
        WriteStrings(packet, Records);
        WriteStrings(packet, ItemScenes);
        WriteStrings(packet, ItemIds);
        WriteStrings(packet, FlagNames);
        packet.Write((ushort) FlagValues.Count);
        foreach (var value in FlagValues) {
            packet.Write(value);
        }

        packet.Write(Scene);
        packet.Write(ObjectPath);
        packet.Write(FsmName);
        packet.Write(StateName);
        WriteStrings(packet, WishNames);
        packet.Write((ushort) WishValues.Count);
        foreach (var value in WishValues) {
            packet.Write(value);
        }

        packet.Write(PlayTime);
        packet.Write(Sequence);
        packet.Write((ushort) Amounts.Count);
        foreach (var amount in Amounts) {
            packet.Write(amount);
        }

        packet.Write((ushort) Values.Count);
        foreach (var value in Values) {
            packet.Write(value);
        }

        WriteStrings(packet, Names);
        packet.Write((ushort) Bytes.Length);
        packet.Write(Bytes);
        packet.Write(Order);
        packet.Write(Frame);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        TargetId = packet.ReadUShort();
        Kind = (CoopSaveUpdateKind) packet.ReadByte();
        Key = packet.ReadULong();
        PartnerKey = packet.ReadString();
        Part = packet.ReadUShort();
        PartCount = packet.ReadUShort();
        Records = ReadStrings(packet);
        ItemScenes = ReadStrings(packet);
        ItemIds = ReadStrings(packet);
        FlagNames = ReadStrings(packet);
        var valueCount = packet.ReadUShort();
        FlagValues = new List<int>(valueCount);
        for (var i = 0; i < valueCount; i++) {
            FlagValues.Add(packet.ReadInt());
        }

        Scene = packet.ReadString();
        ObjectPath = packet.ReadString();
        FsmName = packet.ReadString();
        StateName = packet.ReadString();
        WishNames = ReadStrings(packet);
        var wishCount = packet.ReadUShort();
        WishValues = new List<int>(wishCount);
        for (var i = 0; i < wishCount; i++) {
            WishValues.Add(packet.ReadInt());
        }

        PlayTime = packet.ReadFloat();
        Sequence = packet.ReadULong();
        var amountCount = packet.ReadUShort();
        Amounts = new List<int>(amountCount);
        for (var i = 0; i < amountCount; i++) {
            Amounts.Add(packet.ReadInt());
        }

        var floatCount = packet.ReadUShort();
        Values = new List<float>(floatCount);
        for (var i = 0; i < floatCount; i++) {
            Values.Add(packet.ReadFloat());
        }

        Names = ReadStrings(packet);
        var byteCount = packet.ReadUShort();
        Bytes = byteCount == 0 ? [] : packet.ReadBytes(byteCount);
        Order = packet.ReadUInt();
        Frame = packet.ReadUInt();
    }

    /// <summary>
    /// Writes a list of strings with its length.
    /// </summary>
    private static void WriteStrings(IPacket packet, List<string> strings) {
        packet.Write((ushort) strings.Count);
        foreach (var text in strings) {
            packet.Write(text);
        }
    }

    /// <summary>
    /// Reads a list of strings that was written with its length.
    /// </summary>
    private static List<string> ReadStrings(IPacket packet) {
        var count = packet.ReadUShort();
        var strings = new List<string>(count);
        for (var i = 0; i < count; i++) {
            strings.Add(packet.ReadString());
        }

        return strings;
    }
}

/// <summary>
/// What an update of a two-player save is about.
/// A kind travels as a byte. Every game in a session runs the same build (ModVersion), so the numbers only have to
/// agree within one build; a kind no longer used keeps its place only so that the kinds after it keep their numbers.
/// </summary>
internal enum CoopSaveUpdateKind : byte {
    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    PairRequest,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    PairAccept,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    PairRefused,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    PairConfirm,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    PairCancel,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    UnpairRequest,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    Unpaired,

    /// <summary>
    /// A player plays a co-op save and says hello for a check: the save key in the update is the one their save has for
    /// the player it goes to.
    /// </summary>
    Hello,

    /// <summary>
    /// A part of the world progress of the save of the sender.
    /// </summary>
    WorldState,

    /// <summary>
    /// A player left the two-player save that they were playing with the other player, like by going to the menu.
    /// </summary>
    Left,

    /// <summary>
    /// A boss fight started with both players in the scene that the update lists, so the game of the other player gives
    /// it a checkpoint too.
    /// </summary>
    BossFight,

    /// <summary>
    /// Saved objects of the world and flags of the player data that got set in the game of the sender during the
    /// two-player save, which the other game adds to its save at once.
    /// </summary>
    WorldChange,

    /// <summary>
    /// The sender paid for or confirmed a mechanism, which now changes the world, so the game of the other player
    /// replays that change on its copy of the mechanism.
    /// </summary>
    Interaction,

    /// <summary>
    /// Wishes and rumours whose state changed in the wish log of the sender during the two-player save, which the other
    /// game adds to its wish log at once.
    /// </summary>
    WishChange,

    /// <summary>
    /// The sender started or ended key dialogue with a character, like about a wish, whom the other player can't talk
    /// to meanwhile, or couldn't start it because the other player isn't close by.
    /// </summary>
    WishTalk,

    /// <summary>
    /// Dialogue of the sender accepted or completed wishes, with their new states and what it took from the sender and
    /// gave them, which the game of the other player takes and gives too.
    /// </summary>
    WishTurnIn,

    /// <summary>
    /// The progress of the targets of the accepted wishes, and of the wishes that take something, in the save of the
    /// sender.
    /// </summary>
    WishProgress,

    /// <summary>
    /// A lift started a ride in the game that decides about the lift, so the game of the other player starts the same
    /// ride. <see cref="CoopSaveUpdate.Values"/> holds the height the ride started from and the time of the sender's
    /// game to the server and back in milliseconds, for how long the word took (D49).
    /// </summary>
    LiftMove,

    /// <summary>
    /// The local player called a lift or started a ride from inside it in a game that doesn't decide about the lift, so
    /// the game that decides serves the call.
    /// </summary>
    LiftCall,

    /// <summary>
    /// The sender entered a room and asks for the state of its lifts, which the game of a player in that room sends.
    /// </summary>
    LiftStateRequest,

    /// <summary>
    /// Where a lift in the room of the sender is and whether it moves, for a player who entered that room.
    /// </summary>
    LiftState,

    /// <summary>
    /// The drive of a carriage by the sender changed: a button pressed or let go, the carriage set off after the wait of
    /// the buttons, stopped at an end or stood still after they let go. <see cref="CoopSaveUpdate.PartCount"/> is 1
    /// while the sender drives it, <see cref="CoopSaveUpdate.Amounts"/> holds the number of the drive, and
    /// <see cref="CoopSaveUpdate.Values"/> where the carriage is along its way, how fast it moves, the way it is
    /// driven, what is left of the wait before it sets off, and the time of the sender's game to the server and back in
    /// milliseconds, for how long the word took (D49).
    /// </summary>
    LiftDrive,

    /// <summary>
    /// The item of a delivery broke for the sender, with the new state of its wish, or the sender answers whether they
    /// still carry theirs.
    /// </summary>
    DeliveryBreak,

    /// <summary>
    /// The sender handed in a delivery at a character, so the game of the other player brings them there.
    /// </summary>
    DeliverySummon,

    /// <summary>
    /// A character gave the sender an item of the story in dialogue that the other player doesn't read, or a one-off
    /// story interaction used one up, so the game of the other player gives or takes it too. Picking one up in the
    /// world is not sent: every pickup stays one copy per player.
    /// </summary>
    StoryItem,

    /// <summary>
    /// The sender answered yes to a prompt that changes what both players share, so the other player is asked
    /// to agree to it, answers one they were asked about, or hears that the prompt is over.
    /// </summary>
    WishConfirm,

    /// <summary>
    /// The sender is ready to leave the waiting room and choose a save, or took that back.
    /// <see cref="CoopSaveUpdate.Part"/> is 1 for ready and 0 for not. This one is sent from the menu, before either
    /// player has a save loaded.
    /// </summary>
    WaitingRoomReady,

    /// <summary>
    /// The sender died and is waiting to be pulled back up instead of going to their bench, so the other members may
    /// break the cocoon they left behind. <see cref="CoopSaveUpdate.Scene"/> is the room they died in,
    /// <see cref="CoopSaveUpdate.Values"/> holds the x and y of the cocoon, so that the other games can show one where
    /// there is none of their own, and a third value of 1 for a death in the chase of a lava, which leaves no cocoon.
    /// <see cref="CoopSaveUpdate.ObjectPath"/> is the GUID of the place that the room keeps for a cocoon which it hangs
    /// at, or empty for none of them.
    /// <see cref="CoopSaveUpdate.Key"/> names the death, which every hit on the cocoon names in turn.
    /// </summary>
    RescueOffer,

    /// <summary>
    /// The sender hit the cocoon that another member left behind, which <see cref="CoopSaveUpdate.Key"/> names by its
    /// death, and every member is told. <see cref="CoopSaveUpdate.Part"/> counts the hits of the sender on it so far
    /// and <see cref="CoopSaveUpdate.PartCount"/> how many it takes, so that the player waiting sees how far it got and
    /// is pulled back up once the hits of everyone together reach it, and every game knows they are being pulled up.
    /// A member who died in the chase of a lava is stood up the same way, with all the hits at once and
    /// <see cref="CoopSaveUpdate.Values"/> holding where to stand up.
    /// </summary>
    RescueHit,

    /// <summary>
    /// The sender is no longer waiting to be pulled back up, because they went to their bench, they were pulled up, or
    /// nobody could reach them any more. The cocoon that the other games showed for them goes away again.
    /// <see cref="CoopSaveUpdate.Part"/> is 1 for one who is on their feet again in that room, and 0 for one on their
    /// way to their bench, of whom nothing is shown there any more and whose game runs nothing of it any more, by the
    /// room and the count of the rooms that game came into (ServerManager.MarkDiedForGood).
    /// </summary>
    RescueEnd,

    /// <summary>
    /// Which of the games that each player plays on their own the sender is playing a round of - the games of the
    /// festival and the contest of throwing pins (see MinigameCoop) - and their score in it, sent whenever either
    /// changes. <see cref="CoopSaveUpdate.Part"/> has the bit 1 while they play one, and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> is then the name of the game. <see cref="CoopSaveUpdate.Key"/> is the
    /// score of the round as a running total rather than a single point, so a lost or repeated update cannot make the
    /// other game count wrong: it only ever takes the larger of the two.
    /// </summary>
    FleaGameScore,

    /// <summary>
    /// Whether the sender has won every game of the festival, which is what a character there waits for before
    /// taking both players on to what follows. <see cref="CoopSaveUpdate.Part"/> is 1 for won and 0 for not.
    /// </summary>
    FleaGamesOutroReady,

    /// <summary>
    /// The sender has died while the other members were all waiting to be pulled back up, so there is nobody left to
    /// open their cocoons and their waits end. Everyone goes to their bench, which is the rule for everyone down.
    /// </summary>
    RescueLost,

    /// <summary>
    /// A trap of the world went off for the sender, so the game of the other player sets the same one off.
    /// <see cref="CoopSaveUpdate.Scene"/>, <see cref="CoopSaveUpdate.ObjectPath"/>,
    /// <see cref="CoopSaveUpdate.FsmName"/> and <see cref="CoopSaveUpdate.StateName"/> name it and what it went into.
    /// Nothing is kept for a player in another room: these traps are saved nowhere and are back the next time their
    /// room loads.
    /// </summary>
    WorldTrigger,

    /// <summary>
    /// How the race of the sender against the racer of the room goes, in a race that both players run together.
    /// <see cref="CoopSaveUpdate.PartCount"/> says what happened: the sender is at the start line, won, or is out, and
    /// <see cref="CoopSaveUpdate.Scene"/> names the room.
    /// </summary>
    Race,

    /// <summary>
    /// The sender keeps a hatch open that closes by itself a moment after the last one left it, by opening it or by
    /// standing in it, or no longer does. <see cref="CoopSaveUpdate.PartCount"/> is 1 while they keep it open and 0
    /// once they don't, and <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name it.
    /// For a hatch over a way out of the room, <see cref="CoopSaveUpdate.Names"/> says where that way comes in, so
    /// that a game in the next room keeps the hatch at the other end of the pipe open.
    /// </summary>
    Trapdoor,

    /// <summary>
    /// Where the lava that chases the players in the room of the sender is in their game, and where they last stood
    /// safely, sent to the members in that room a few times a second while it chases. <see cref="CoopSaveUpdate.Scene"/>
    /// names the room, <see cref="CoopSaveUpdate.Sequence"/> tells the newest apart, <see cref="CoopSaveUpdate.Part"/>
    /// is 1 when the game of the sender runs the room, whose lava the others follow, and
    /// <see cref="CoopSaveUpdate.Values"/> holds how high the lava is, how fast it rises, whether it is after anyone (1
    /// or 0), whether there is a safe place (1 or 0), that place, how many seconds ago the sender stood there, how
    /// long the sender's game still holds its lava, and the time of the sender's game to the server and back in
    /// milliseconds, for how long the word took (D49).
    /// </summary>
    LavaChase,

    /// <summary>
    /// The lava that chases the players was set down below the sender for a burn in their game, which does not run
    /// the room, so the game that does sets its own down the same way. <see cref="CoopSaveUpdate.Values"/> holds how
    /// high it was set down and for how many seconds it holds there.
    /// </summary>
    LavaChaseSetDown,

    /// <summary>
    /// The sender took the bait of a cage while the other player stood in it, so the cage went off in their game and
    /// the game of the other player makes its own go off as well. <see cref="CoopSaveUpdate.Scene"/> and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> name the bait.
    /// </summary>
    CageSprung,

    /// <summary>
    /// The sender was caught and taken to the prison, so the game of the other player takes them there as well.
    /// </summary>
    PrisonCapture,

    /// <summary>
    /// How taking the clothes back in the prison goes for the sender. <see cref="CoopSaveUpdate.PartCount"/> says what
    /// happened: 1 they reached for theirs, 0 they stopped waiting, 2 their grab started, 3 it showed them
    /// again. <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name where they reached.
    /// </summary>
    ClothesGrab,

    /// <summary>
    /// The sender came back out of the lava in the room named by <see cref="CoopSaveUpdate.Scene"/>, so the room of the
    /// other player hears it as well and puts its broken floors back like the room of the sender did.
    /// </summary>
    LavaDeathEnd,

    /// <summary>
    /// A lift was locked in the room of the sender and their game unlocked it, so the game of the other player unlocks
    /// the same lift.
    /// </summary>
    LiftUnlock,

    /// <summary>
    /// The sender is handing wishes in, or donating, right now and asks how much the other player carries of what
    /// those wishes take, or answers such a question with what they carry. <see cref="CoopSaveUpdate.PartCount"/> is
    /// 0 for the question and 1 for the answer, and <see cref="CoopSaveUpdate.Key"/> pairs the two. The question lists
    /// the wishes in <see cref="CoopSaveUpdate.WishNames"/>; the answer has an entry for each target of each wish in
    /// <see cref="CoopSaveUpdate.WishNames"/>, with the index of the target in <see cref="CoopSaveUpdate.WishValues"/>
    /// (-1 for a wish that the save of the sender completed already) and what they carry in
    /// <see cref="CoopSaveUpdate.Amounts"/>.
    /// </summary>
    WishCopyCheck,

    /// <summary>
    /// The sender keeps a toll bench up, one that flips back into its toll machine a few seconds after the last one
    /// left it, by paying for it or by sitting on it, or no longer does. <see cref="CoopSaveUpdate.PartCount"/> is 1
    /// while they keep it up and 0 once they don't, <see cref="CoopSaveUpdate.Scene"/> and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> name it, and <see cref="CoopSaveUpdate.Sequence"/> grows with every such
    /// update of the sender.
    /// </summary>
    TollBench,

    /// <summary>
    /// The sender was waiting to be pulled back up and is now on their feet again. The member whose hit pulled them up
    /// is told only then, since a hit that pulls them up doesn't stand them up when something comes first in their
    /// game.
    /// </summary>
    RescueStoodUp,

    /// <summary>
    /// A machine of the room that runs by itself, like a box that drops or a grinder, started a round in the game of
    /// the sender, who is the scene host. <see cref="CoopSaveUpdate.Scene"/>, <see cref="CoopSaveUpdate.ObjectPath"/>,
    /// <see cref="CoopSaveUpdate.FsmName"/> and <see cref="CoopSaveUpdate.StateName"/> name it and the state the round
    /// starts with, and <see cref="CoopSaveUpdate.Sequence"/> grows with every round the sender says. Of one that every
    /// game runs by itself, which the other games put their own rounds right to, <see cref="CoopSaveUpdate.Key"/> holds
    /// the number of the round. Of one that the other games follow, which starts the same round there,
    /// <see cref="CoopSaveUpdate.Amounts"/> holds the dice of the round: one that sends creatures out, and the
    /// controller of a fight, which says every state it goes into after the start of the fight, each as a round.
    /// </summary>
    MachineRound,

    /// <summary>
    /// A grinder caught the sender, so it and the grinders that go with it stopped in the sender's game, and they stop
    /// in the other game too. <see cref="CoopSaveUpdate.Scene"/>, <see cref="CoopSaveUpdate.ObjectPath"/> and
    /// <see cref="CoopSaveUpdate.FsmName"/> name the grinder.
    /// </summary>
    MachineStop,

    /// <summary>
    /// A grinder that had caught the sender goes on, with the grinders that go with it, so they go on in the other
    /// game too. Named like <see cref="MachineStop"/>.
    /// </summary>
    MachineGo,

    /// <summary>
    /// A creature that the game brings back after a rest died in the sender's game, which keeps it dead in its save until
    /// then. <see cref="CoopSaveUpdate.ItemScenes"/> and <see cref="CoopSaveUpdate.ItemIds"/> name it the way the
    /// creature's item saves it.
    /// </summary>
    CreatureDeath,

    /// <summary>
    /// A platform that slides along its rails when struck came to rest in the sender's game.
    /// <see cref="CoopSaveUpdate.ItemScenes"/> and <see cref="CoopSaveUpdate.ItemIds"/> name it the way its item saves
    /// it, and <see cref="CoopSaveUpdate.Amounts"/> holds the place it came to rest at and 1 if its item keeps it only
    /// until a rest.
    /// </summary>
    SlidePlatform,

    /// <summary>
    /// Unused: saves are no longer paired (63ccd82, 0.4.91). It stays so that the kinds after it keep their numbers.
    /// </summary>
    UnpairAccept,

    /// <summary>
    /// The sender chose a save in the menu to join the host's game with and asks for the host's save, which goes to
    /// every player and which only the host's game answers. <see cref="CoopSaveUpdate.Key"/> names the request.
    /// </summary>
    HostSaveRequest,

    /// <summary>
    /// A part of the host's save, for the request that <see cref="CoopSaveUpdate.Key"/> names.
    /// <see cref="CoopSaveUpdate.Part"/> is the part, counting from 0, <see cref="CoopSaveUpdate.PartCount"/> how many
    /// parts there are, <see cref="CoopSaveUpdate.Bytes"/> its bytes, and <see cref="CoopSaveUpdate.FsmName"/> is
    /// "gzip" when the save is compressed. With a part count of 0 it carries no part: it is the host's answer, sent as
    /// soon as the request arrives and again whenever it changes, and <see cref="CoopSaveUpdate.Part"/> says what keeps
    /// the save from coming (0 for nothing), or that the host's game could not take it (CoopSave.HostSaveWait).
    /// </summary>
    HostSave,

    /// <summary>
    /// The sender was put back at the last safe place in the room that <see cref="CoopSaveUpdate.Scene"/> names, and
    /// <see cref="CoopSaveUpdate.Values"/> holds the x and y of where: the game that runs the room brings back its
    /// creatures that the game brings back for a put-back of its own player (see CoopSave.PutBack), and every game of
    /// the room turns the passages of dropping boxes near there to the sender (see GamePatcher.BoxPassages). A third
    /// value of 1 says that the sender stood up there after a rescue instead, which only turns those passages.
    /// </summary>
    PutBack,

    /// <summary>
    /// How far along the things of its room that go round by a clock of their own are in the game of the sender, who
    /// is the scene host, so that the other games in the room bring theirs there (see CoopSave.RoomClocks).
    /// <see cref="CoopSaveUpdate.Values"/> holds the time of the sender's game to the server and back in milliseconds,
    /// the time of the room in seconds, then the time of each clock, and <see cref="CoopSaveUpdate.Amounts"/> the
    /// clocks by their keys.
    /// </summary>
    RoomClocks,

    /// <summary>
    /// The player of the sender struck a bell of a music box in the room that <see cref="CoopSaveUpdate.Scene"/> names,
    /// which the other games in it ring and the game that runs the room judges (see CoopSave.PodSequences).
    /// <see cref="CoopSaveUpdate.Amounts"/> holds the key of the music box, the bell by its place among the bells of
    /// the box, and the side it was struck from: -1, 1, or 0 for one struck from above.
    /// </summary>
    PodStrike,

    /// <summary>
    /// What a strike on a music box came to in the game of the sender, which runs the room that
    /// <see cref="CoopSaveUpdate.Scene"/> names, for the other games in it to play out (see CoopSave.PodSequences).
    /// <see cref="CoopSaveUpdate.Amounts"/> holds the key of the music box, 1 for the right bell or 0 for a wrong one,
    /// and the bell and the round that the box was at before it.
    /// </summary>
    PodOutcome,

    /// <summary>
    /// How many rounds of a music box are won, as the game saves it, for the saves of the other members: the saved
    /// number by its scene in <see cref="CoopSaveUpdate.ItemScenes"/> and its ID in
    /// <see cref="CoopSaveUpdate.ItemIds"/>, and in <see cref="CoopSaveUpdate.Amounts"/> the rounds and 1 if the save
    /// keeps them only until the next rest (see CoopSave.PodSequences).
    /// </summary>
    PodProgress,

    /// <summary>
    /// A part of a controller of a fight went up, moved, played its particles, went out or was told something in the
    /// game of the sender, which runs the room, for the other games to show it as it is there (see
    /// CoopSave.ShownParts). <see cref="CoopSaveUpdate.Scene"/>, <see cref="CoopSaveUpdate.ObjectPath"/> and
    /// <see cref="CoopSaveUpdate.FsmName"/> name the controller, and <see cref="CoopSaveUpdate.StateName"/> the path of
    /// the part under it. <see cref="CoopSaveUpdate.Part"/> is 0 for a part that moved or whose flags changed, 1 for
    /// one that went up, 2 for particles played, 3 for one that went out and 4 for one told something.
    /// <see cref="CoopSaveUpdate.Values"/> holds the time in the sender's game and the x and y of the part, and then:
    /// for one that went up with a state machine of its own, its size and the place and size of each of its pieces;
    /// for particles, how many were let out at once and whether they start over; for one that went out, how long it
    /// was up; for one told something, whether the state machines under it were told too.
    /// <see cref="CoopSaveUpdate.Names"/> and <see cref="CoopSaveUpdate.Amounts"/> hold the flags of a part with a
    /// state machine that went up or moved; for one told something, <see cref="CoopSaveUpdate.Names"/> holds the event
    /// and the state machine it went to. <see cref="CoopSaveUpdate.Sequence"/> tells a word that comes again, and names
    /// what a part told something rolls from then on.
    /// </summary>
    MachinePart,

    /// <summary>
    /// The sender is going into a room of the maze, as their load begins, or left the maze (see
    /// CoopSave.RoomLayouts). <see cref="CoopSaveUpdate.Scene"/> is the room, or empty for none, and
    /// <see cref="CoopSaveUpdate.Part"/> is 0 when nobody was known to be in it or on the way into it, 1 otherwise.
    /// </summary>
    RoomLayoutPlace,

    /// <summary>
    /// How a room of the maze is laid out, as the game of the player who came into it first wrote it down (see
    /// CoopSave.RoomLayouts). <see cref="CoopSaveUpdate.Scene"/> is the room and
    /// <see cref="CoopSaveUpdate.PartnerKey"/> the save key of that player. <see cref="CoopSaveUpdate.Names"/> holds
    /// what rolled for the room, and <see cref="CoopSaveUpdate.Amounts"/> how many results each has, followed by them;
    /// <see cref="CoopSaveUpdate.Records"/> holds the path of each door, the scene it leads to and the door it comes in
    /// at there, and <see cref="CoopSaveUpdate.Values"/> 0 for each that does not lead on through the maze, else 1 more
    /// than its place among those that do.
    /// </summary>
    RoomLayout,

    /// <summary>
    /// Where a door of a room of the maze took the sender's player, or a player before them, who went through it first
    /// while the room had someone in it (see CoopSave.RoomLayouts). <see cref="CoopSaveUpdate.Scene"/> is the room,
    /// <see cref="CoopSaveUpdate.Records"/> holds the path of the door, the scene it took them to, the door they came
    /// in at there and the key of the layout of the room it was made under, and <see cref="CoopSaveUpdate.PartnerKey"/>
    /// the save key of that player.
    /// </summary>
    RoomDoorTaken,

    /// <summary>
    /// A creature has the sender in its cage to take them to the prison, and how far it got, in
    /// <see cref="CoopSaveUpdate.PartCount"/>: 0 when it caught them, 1 when it blacked out their screen and 2 when it
    /// let go of them without taking them there. The game of the other player holds its own player from the catch on
    /// and blacks out their screen along with the sender's, until the capture takes them there too
    /// (<see cref="PrisonCapture"/>) or the catch lets go (see CoopSave.PrisonCapture).
    /// </summary>
    PrisonCatch,

    /// <summary>
    /// The answer to a <see cref="Hello"/> that the game of the sender turned down because its player made their loaded
    /// save a normal save in this session. The game that said hello tells its player why the save waits for the sender,
    /// and that it waits until the sender loads their save again.
    /// </summary>
    HelloDeclined,

    /// <summary>
    /// The player took hold of a ring that pulls something down or bends a pole, or let go of it (see
    /// CoopSave.PullRings): ObjectPath names what the ring hangs from in Scene, and StateName says "Left" for letting
    /// go, and for hooking the ring of a pole that the hook set bending in the sender's game "CONNECT L" or
    /// "CONNECT R", the way it bends. The other games hold it for them until the last player who holds it there let
    /// go.
    /// </summary>
    RingHold,

    /// <summary>
    /// A dial that levers turn a way through a room with came to rest in the sender's game (see CoopSave.DialDoors).
    /// <see cref="CoopSaveUpdate.ItemScenes"/> and <see cref="CoopSaveUpdate.ItemIds"/> name it the way its item saves
    /// it, and <see cref="CoopSaveUpdate.Amounts"/> holds 1 if it came to rest turned.
    /// </summary>
    DialRest,

    /// <summary>
    /// The sender bought in a shop something that both saves share, like a furnishing of the house that the players
    /// share (see CoopSave.SharedPurchases). <see cref="CoopSaveUpdate.FlagNames"/> and
    /// <see cref="CoopSaveUpdate.FlagValues"/> hold what the purchase set, <see cref="CoopSaveUpdate.Key"/> its random
    /// key, which settles two purchases that crossed on the way, and <see cref="CoopSaveUpdate.StateName"/> the name of
    /// what was bought, for messages.
    /// </summary>
    SharedPurchase,

    /// <summary>
    /// The sender watches the round of a game that the receiver plays, or no longer does (see MinigameCoop).
    /// <see cref="CoopSaveUpdate.Part"/> is 1 while they watch and 0 once they stop, and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> names the game. While anyone watches, the game of the receiver shows
    /// them what is going on in its round.
    /// </summary>
    MinigameWatch,

    /// <summary>
    /// A spiked cog that runs along a rail caught the sender and stopped where it is in their game, or let them go
    /// and runs on (see CoopSave.SpikedCogs). <see cref="CoopSaveUpdate.Scene"/> and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> name the cog, and <see cref="CoopSaveUpdate.Part"/> is 1 while it holds
    /// them and 0 once it let go. The same cog stops in the other games too until the last player it holds there is
    /// let go.
    /// </summary>
    CogHold,

    /// <summary>
    /// The sender pushed a rope that a ring hangs from in their game: their needle hooked the ring, or they took hold
    /// of it or let go of it (see CoopSave.PullRings). <see cref="CoopSaveUpdate.Scene"/> and
    /// <see cref="CoopSaveUpdate.ObjectPath"/> name the rope, and <see cref="CoopSaveUpdate.Values"/> hold the push,
    /// across and up, the way it pushed there. The other games push it the same way.
    /// </summary>
    RopePush,

    /// <summary>
    /// What the sender's player has had of what lets a character leave for good (see CoopSave.Departures):
    /// <see cref="CoopSaveUpdate.FlagNames"/> name the flags of the sender's own save, and
    /// <see cref="CoopSaveUpdate.FlagValues"/> hold them, 1 for had. A character leaves only once every member had it.
    /// </summary>
    DepartureReadiness,

    /// <summary>
    /// The world shakes in the sender's game, the scene host's, as it does now and then once it is bound in thread
    /// (see CoopSave.WorldRumbles). <see cref="CoopSaveUpdate.Scene"/> names the room and
    /// <see cref="CoopSaveUpdate.Amounts"/> holds the dice it shook with. The other games in the room shake with it, and
    /// not by themselves.
    /// </summary>
    WorldRumble,

    /// <summary>
    /// Where the sender's hero is on a lift that moves, along the way it moves: how far from the lift that way, in
    /// <see cref="CoopSaveUpdate.Values"/>, sent as the ride begins and then as that changes, as it does in a jump.
    /// <see cref="CoopSaveUpdate.PartCount"/> is 1 while they ride it and 0 once they stepped off it while it still
    /// moves, and <see cref="CoopSaveUpdate.Key"/> counts the sender's updates of this kind. The other games put the
    /// sender's figure that far from the lift where theirs is, since its positions lag behind a moving lift
    /// (CoopSave.LiftReplay).
    /// </summary>
    LiftRide,

    /// <summary>
    /// How an object of the sender's room started, which it picks at random as the room loads (see
    /// CoopSave.StartPicks): <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name the
    /// object, <see cref="CoopSaveUpdate.FsmName"/> its state machine, and <see cref="CoopSaveUpdate.StateName"/> the
    /// state it started in. The scene host sends it as the object picks and to whoever walks in later; the other games
    /// start theirs that way instead of picking.
    /// </summary>
    StartPick,

    /// <summary>
    /// Whether the sender is maggoted in their game, which <see cref="CoopSaveUpdate.PartCount"/> says, 1 or 0: sent to the
    /// members in their room as it changes, and to a member who comes into the room while they are (see
    /// CoopSave.Maggots).
    /// </summary>
    Maggoted,

    /// <summary>
    /// The seeds that the sender's game rolled for the clusters of a Rune Rage cast and for their blasts (see
    /// RuneRolls): <see cref="CoopSaveUpdate.Key"/> is the number of the cast and <see cref="CoopSaveUpdate.Bytes"/>
    /// holds the seeds by name. The other games play the sender's clusters from them.
    /// </summary>
    SkillSeeds,

    /// <summary>
    /// How a thing that breaks and that the game counts as a creature stands in the sender's room, sent to a member who
    /// walks in while it does not stand as the room loads it (see CoopSave.BreakingCreatures):
    /// <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name its breakable part,
    /// <see cref="CoopSaveUpdate.PartCount"/> is 1 if it is broken, and <see cref="CoopSaveUpdate.Amounts"/> holds the
    /// hits it has left.
    /// </summary>
    BreakingCreature,

    /// <summary>
    /// The deliveries whose looks the hero of the sender shows - the gravy dripping off the meat of a courier's
    /// delivery - by the names of the items in <see cref="CoopSaveUpdate.Names"/>, none if it shows none (see
    /// CoopSave.DeliveryLooks). The character of the sender shows the same.
    /// </summary>
    DeliveryLooks,

    /// <summary>
    /// A creature that every game runs by itself as the room's own, as the scene host's game has it (see
    /// CoopSave.OwnCreatures): <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name it,
    /// and <see cref="CoopSaveUpdate.PartCount"/> is 1 if it is dead there, as told to a member who comes in, 2 if it
    /// died there just now, with where it was, how it was turned and went, where the player that it went after was
    /// beside it, how far its corpse flies and, if it had one, the direction of the blow that killed it in
    /// <see cref="CoopSaveUpdate.Values"/>, the number of that blow in the sender's game, 0 for none, and how many
    /// times it had rolled in the scene host's game in <see cref="CoopSaveUpdate.Amounts"/>, and
    /// <see cref="CoopSaveUpdate.Key"/> 1 if it died for good there, not by a death of its own that its state machines
    /// play, 3 for what the third act does to it there (see OwnThreads), or 4 if a part of its own caught the player of
    /// the sender's game, told as a step of the state it caught them from (see CoopSave.OwnCatches).
    /// Otherwise <see cref="CoopSaveUpdate.FsmName"/> names its state machine,
    /// <see cref="CoopSaveUpdate.StateName"/> the state that it went to, <see cref="CoopSaveUpdate.Amounts"/> how many
    /// times its actions had rolled before (SharedDice.RollCounts), <see cref="CoopSaveUpdate.Values"/> where it was,
    /// as x and y, the x of its scale, how far it was turned, which song it was at (SharedDice.SongOf) and how fast it
    /// went, as x and y, then for a member who comes in its health, <see cref="CoopSaveUpdate.Bytes"/> what the
    /// state that its state machine left worked with (ToldValues), and, for a step that a touch took it into,
    /// <see cref="CoopSaveUpdate.Key"/> 1 if a thing that is no player touched it there and 2 if a player did (see
    /// CoopSave.ThingTouchKey, PlayerTouchKey).
    /// </summary>
    OwnCreature,

    /// <summary>
    /// A change to the wishes that a shop of wishes picked to offer, like the deliveries of the couriers, which the
    /// sender's game made as its player opened the shop or handed one in (see CoopSave.QuestShopPicks):
    /// <see cref="CoopSaveUpdate.ObjectPath"/> names the field of the player data that keeps them,
    /// <see cref="CoopSaveUpdate.Names"/> holds them after the change, <see cref="CoopSaveUpdate.Sequence"/> counts the
    /// change, and <see cref="CoopSaveUpdate.Key"/> decides between two changes that count as many.
    /// </summary>
    QuestShopPicks,

    /// <summary>
    /// Which of the children of a group of the room that lets some of them out at random (ActivateRandomChild) are out
    /// in the scene host's game, where it holds a creature that every game runs by itself (see CoopSave.RoomPicks):
    /// <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name the group,
    /// <see cref="CoopSaveUpdate.Names"/> holds the names of its children, and <see cref="CoopSaveUpdate.Amounts"/>
    /// holds 1 for each that is out and 0 for each that is not.
    /// </summary>
    RoomPick,

    /// <summary>
    /// The game of the sender recorded a kill in the journal of creatures, which goes to the members in other rooms
    /// (see CoopSave.JournalKills): <see cref="CoopSaveUpdate.ObjectPath"/> names the entry of the journal,
    /// <see cref="CoopSaveUpdate.Scene"/> the room of the kill, and <see cref="CoopSaveUpdate.PartCount"/> is 1 if the
    /// kill gave the whole entry at once, and 0 if it was one kill.
    /// </summary>
    JournalKill,

    /// <summary>
    /// A machine of the room that every game runs to a beat of its own went into a state by its beat in the scene host's
    /// game (see CoopSave.BeatMachines): <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/>
    /// name it, <see cref="CoopSaveUpdate.FsmName"/> and <see cref="CoopSaveUpdate.StateName"/> its state machine and
    /// the state, <see cref="CoopSaveUpdate.Amounts"/> holds how many times its actions had rolled, and it had told, as
    /// it went there (SharedDice.OwnRollCounts), and <see cref="CoopSaveUpdate.Sequence"/> counts the steps that game
    /// told.
    /// </summary>
    MachineBeat,

    /// <summary>
    /// The visits of rooms, under which what a room rolls as it starts rolls alike in every game (see
    /// CoopSave.RoomVisits): <see cref="CoopSaveUpdate.Names"/> holds the scenes of the rooms and
    /// <see cref="CoopSaveUpdate.Amounts"/> the number of each one's visit. With <see cref="CoopSaveUpdate.Key"/> 0,
    /// the sender's player came into the room with nobody else in it and started that visit; with 1, they are how many
    /// visits each room had in the sender's game, of which every member keeps the higher.
    /// </summary>
    RoomVisit,

    /// <summary>
    /// Which round of their dice the larvae of a range are at in the scene host's game (see
    /// GamePatcher.PlainCreatures): <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name
    /// the range, and <see cref="CoopSaveUpdate.Amounts"/> holds the round and 1 if a player is in the range there, so
    /// that the larvae have not rolled for it yet, or else 0.
    /// </summary>
    LarvaRound,

    /// <summary>
    /// What came back in the room that <see cref="CoopSaveUpdate.Scene"/> names, as the player of the sender rested or
    /// was put back after a fall, or before the player it is for came in (see CoopSave.BroughtBack):
    /// <see cref="CoopSaveUpdate.Names"/> holds the creatures by their places and the ships and pods by their paths,
    /// and <see cref="CoopSaveUpdate.Amounts"/> two numbers for each, how often it came back and, of a ship, whether
    /// something was done to it since (1) or it was shot down (2).
    /// </summary>
    BroughtBack,

    /// <summary>
    /// A timer of the room that looks at players, like the lightning of the sea, picked in the scene host's game (see
    /// GamePatcher.TimedPicks): <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name it,
    /// and <see cref="CoopSaveUpdate.Amounts"/> holds the numbers under it of the children that it switched on.
    /// </summary>
    TimedPick,

    /// <summary>
    /// The rounds that parts of the room that roll their own dice roll next in the scene host's game (see
    /// GamePatcher.RoomDice): <see cref="CoopSaveUpdate.Scene"/> names the scene, <see cref="CoopSaveUpdate.Names"/>
    /// the paths of the parts, and <see cref="CoopSaveUpdate.Amounts"/> holds two numbers for each, what it rolls and
    /// the round. With <see cref="CoopSaveUpdate.Key"/> 0 they rolled just now; with 1, it is what they rolled before
    /// the player it is for came into the room.
    /// </summary>
    RoomRolls,

    /// <summary>
    /// A talk of the sender's player with a person of the room started (<see cref="CoopSaveUpdate.Part"/> 1) or ended
    /// (0), which makes the person busy in every game while it lasts (see CoopSave.NpcTalks):
    /// <see cref="CoopSaveUpdate.Scene"/> and <see cref="CoopSaveUpdate.ObjectPath"/> name the character.
    /// </summary>
    NpcTalk
}
