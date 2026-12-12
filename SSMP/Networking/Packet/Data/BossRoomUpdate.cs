namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a room whose gates are closed by an FSM or that starts a boss, such as a boss room.
/// </summary>
internal class BossRoomUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The ID of the player that the update comes from. The server fills it in for the players who receive it.
    /// </summary>
    public ushort PlayerId { get; set; }

    /// <summary>
    /// The name of the scene that the room is in.
    /// </summary>
    public string SceneName { get; set; } = "";

    /// <summary>
    /// What happened in the room.
    /// </summary>
    public BossRoomUpdateKind Kind { get; set; }

    /// <summary>
    /// The path of the object with the FSM in the scene.
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// The name of the FSM.
    /// </summary>
    public string FsmName { get; set; } = "";

    /// <summary>
    /// The state that the FSM left, for a room that started, or the state that runs shared dialogue.
    /// </summary>
    public string FromState { get; set; } = "";

    /// <summary>
    /// The state that the FSM entered, for a room that started.
    /// </summary>
    public string ToState { get; set; } = "";

    /// <summary>
    /// The event that started the room, or the event that opened a gate, or the events that a boss told its room, one
    /// on each line.
    /// </summary>
    public string EventName { get; set; } = "";

    /// <summary>
    /// The name of the record in the player data, for a shared record.
    /// </summary>
    public string VariableName { get; set; } = "";

    /// <summary>
    /// The sheet of the localised text of shared dialogue, or empty if the dialogue isn't localised.
    /// </summary>
    public string DialogueSheet { get; set; } = "";

    /// <summary>
    /// The key of the localised text of shared dialogue, or empty if the dialogue isn't localised.
    /// </summary>
    public string DialogueKey { get; set; } = "";

    /// <summary>
    /// The text of shared dialogue that isn't localised.
    /// </summary>
    public string DialogueText { get; set; } = "";

    /// <summary>
    /// Whether shared dialogue hides the decorations of the dialogue box.
    /// </summary>
    public bool HideDecorators { get; set; }

    /// <summary>
    /// Whether shared dialogue overrides how the dialogue box continues.
    /// </summary>
    public bool OverrideContinue { get; set; }

    /// <summary>
    /// The text alignment of shared dialogue, or -1 for the default alignment.
    /// </summary>
    public int TextAlignment { get; set; } = -1;

    /// <summary>
    /// The vertical offset of the dialogue box of shared dialogue.
    /// </summary>
    public float OffsetY { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(SceneName);
        packet.Write((byte) Kind);
        packet.Write(Path);
        packet.Write(FsmName);
        packet.Write(FromState);
        packet.Write(ToState);
        packet.Write(EventName);
        packet.Write(VariableName);
        packet.Write(DialogueSheet);
        packet.Write(DialogueKey);
        packet.Write(DialogueText);
        packet.Write(HideDecorators);
        packet.Write(OverrideContinue);
        packet.Write(TextAlignment);
        packet.Write(OffsetY);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        SceneName = packet.ReadString();
        Kind = (BossRoomUpdateKind) packet.ReadByte();
        Path = packet.ReadString();
        FsmName = packet.ReadString();
        FromState = packet.ReadString();
        ToState = packet.ReadString();
        EventName = packet.ReadString();
        VariableName = packet.ReadString();
        DialogueSheet = packet.ReadString();
        DialogueKey = packet.ReadString();
        DialogueText = packet.ReadString();
        HideDecorators = packet.ReadBool();
        OverrideContinue = packet.ReadBool();
        TextAlignment = packet.ReadInt();
        OffsetY = packet.ReadFloat();
    }
}

/// <summary>
/// What happened in a room whose gates are closed by an FSM or that starts a boss.
/// </summary>
internal enum BossRoomUpdateKind : byte {
    /// <summary>
    /// A player reached the trigger of a room, which only starts once all players reached it.
    /// </summary>
    Arrived,

    /// <summary>
    /// A player waits in a room for the other players. The other players hear about it in any scene.
    /// </summary>
    Waiting,

    /// <summary>
    /// A room started for a player who is not the scene host, so the scene host checks that it started there too.
    /// </summary>
    Started,

    /// <summary>
    /// A room that started for another player didn't start for the scene host, for example because it already won the
    /// fight, so the gates that the room closed for the other player open again.
    /// </summary>
    RoomDone,

    /// <summary>
    /// A gate of the scene host opened after it had closed, so it opens for the other players too.
    /// </summary>
    GateOpened,

    /// <summary>
    /// A room or a boss wrote a defeat or encounter record, which the other players in the scene write too.
    /// </summary>
    RecordSet,

    /// <summary>
    /// A boss of the scene host started dialogue, which the other players in the scene read too before it continues.
    /// </summary>
    DialogueStarted,

    /// <summary>
    /// A player read dialogue that the scene host shared.
    /// </summary>
    DialogueDone,

    /// <summary>
    /// A player got to the fight of a room with dialogue, which only starts once every player got there.
    /// </summary>
    Ready,

    /// <summary>
    /// An object of a player who isn't the scene host sent an event that starts the fight of a boss room, which the
    /// scene host sends to its bosses too.
    /// </summary>
    RoomEvent,

    /// <summary>
    /// What the boss of a room told the room in this visit, for a player who came into the scene after it said so. The
    /// room of that player catches up with the fight when they walk in.
    /// </summary>
    BossEvents,

    /// <summary>
    /// A player waits at a story scene that the game sets in several rooms, said again every second while they do. The
    /// other players hear about it in any scene, since they may wait at it in another of its rooms.
    /// </summary>
    WaitingAtStory,

    /// <summary>
    /// A story scene that the game sets in several rooms started for a player. The other players hear about it in any
    /// scene.
    /// </summary>
    StartedStory,

    /// <summary>
    /// A player stopped waiting at a story scene that the game sets in several rooms without it starting, for example
    /// because they left its room. The other players hear about it in any scene.
    /// </summary>
    LeftStory,

    /// <summary>
    /// A player used the challenge spot of a boss room, which the other players in the scene switch off.
    /// </summary>
    ChallengeUsed,

    /// <summary>
    /// The end of the boss of a memory wrote a record in a player's game, which the other players write too. They hear
    /// about it in any scene.
    /// </summary>
    HeartEndRecord,

    /// <summary>
    /// The end of the boss of a memory showed its words in a player's game, which a player who was not in the memory
    /// reads later. The other players hear about it in any scene.
    /// </summary>
    HeartEndText,

    /// <summary>
    /// A player's challenge told the object of the room that plays its intro something, which the other players in the
    /// scene tell their own, with all that it told so far.
    /// </summary>
    ChallengeTold,

    /// <summary>
    /// An action of the FSM of a creature with no health left took the sender's character to play the creature's end,
    /// which the other players in the scene watch (see BossRoomCoop.Endings): <see cref="BossRoomUpdate.Path"/> is the
    /// creature, and <see cref="BossRoomUpdate.FsmName"/> and <see cref="BossRoomUpdate.FromState"/> the FSM and state.
    /// </summary>
    EndingTook,

    /// <summary>
    /// The sender's character has control again after a creature's end took it, so the other players in the scene stop
    /// watching.
    /// </summary>
    EndingGaveBack,

    /// <summary>
    /// The sender went into a film of the game, so they are not in any room of the scene yet (see
    /// BossRoomCoop.Cutscenes).
    /// </summary>
    CutsceneBegan,

    /// <summary>
    /// The sender came out of the film of the game, wherever they are now.
    /// </summary>
    CutsceneEnded,

    /// <summary>
    /// TEMPORARY debug: the sender typed the chat command /1, or won the fight that it goes to (see
    /// BossRoomCoop.DebugCommands), whose number <see cref="BossRoomUpdate.EventName"/> holds. The other players hear
    /// about it in any scene.
    /// </summary>
    DebugCommand,

    /// <summary>
    /// The sender handed over their own share of what the talk of a character takes, now or before, for a story scene
    /// that plays once every player has handed theirs over (see BossRoomCoop.TalkStories): sent as they do, and again
    /// to a player who comes into the scene. <see cref="BossRoomUpdate.Path"/> is the character, and
    /// <see cref="BossRoomUpdate.FsmName"/> its FSM.
    /// </summary>
    TalkStoryPaid,

    /// <summary>
    /// A story scene that a talk sets off started in the game of the sender, which the other players in the scene who
    /// handed over their share then play too once they are next to its character (see BossRoomCoop.TalkStories):
    /// <see cref="BossRoomUpdate.Path"/> is the character, and <see cref="BossRoomUpdate.FsmName"/> its FSM.
    /// </summary>
    TalkStoryPlayed,

    /// <summary>
    /// The sender called the boss of a room with something of their own, as every player was there, and the intro of
    /// the fight plays in the games of the others too (see BossRoomCoop.FightCalls): the machine of the room that plays
    /// it goes from <see cref="BossRoomUpdate.FromState"/> into <see cref="BossRoomUpdate.ToState"/> there.
    /// </summary>
    FightCalled
}
