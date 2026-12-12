namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a hit of a player in a two-player save, which the game of the other player replays on its copy of
/// the object that was hit. It goes to one other player.
/// </summary>
internal class CoopHitUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The ID of the player that the hit comes from. The server fills it in for the player who receives it.
    /// </summary>
    public ushort PlayerId { get; set; }

    /// <summary>
    /// The ID of the player that the hit goes to.
    /// </summary>
    public ushort TargetId { get; set; }

    /// <summary>
    /// What the hit hit.
    /// </summary>
    public CoopHitKind Kind { get; set; }

    /// <summary>
    /// For the knockback of an enemy, the ID of its entity.
    /// </summary>
    public ushort EntityId { get; set; }

    /// <summary>
    /// For a hit on an object, the name of the scene of the object.
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// For a hit on an object, the path of the object in its scene.
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// For a hit on an object, the name of the type of the component on the object that took the hit. For a touch, the
    /// name of the type of the component that told the object of it.
    /// </summary>
    public string Responder { get; set; } = "";

    /// <summary>
    /// For a hit on an object, which component of that type on the object took the hit, counting from 0.
    /// </summary>
    public byte Index { get; set; }

    /// <summary>
    /// For a hit on something that breaks, or on a part that passes its hits on to it: that the thing did not count
    /// the hit in the game it comes from, as it came in the moment after another one. The replay doesn't count it
    /// either (see CoopHits).
    /// </summary>
    public bool Uncounted { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself: that the creature blocked it in the game it comes from.
    /// No game judges the blow again: a wound is taken as a wound, and a block as a block (see CoopHits).
    /// </summary>
    public bool Blocked { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself: that the creature kept it off itself in the game it
    /// comes from by its guard against the nail, and took nothing of it there, as the keeper of the roaches keeps off
    /// the nail of a player who stands below it (HealthManager.immuneToNailAttacks, as the blow came). It takes nothing
    /// of it anywhere, and one that it did not keep off so there is a wound everywhere, whatever the guard of each game
    /// is against its own player (see CoopHits). Its other guards, against explosions and the like, are the same in
    /// every game, which judges them as the game does.
    /// </summary>
    public bool Immune { get; set; }

    /// <summary>
    /// For a blocked blow on a creature that every game runs by itself: that the scene host's game sends it, which
    /// tells the others of the blocks of the creature, of a blow of its own player or of another's that it took from
    /// them. A block that another game sends is the scene host's game's alone to take (see CoopHits).
    /// </summary>
    public bool FromSceneHost { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself: that it is damage which the game dealt by itself after
    /// a blow, without a hit, as a tool's poison bites a moment after the blow (HealthManager.ApplyExtraDamage of a
    /// hit, see CoopHits.LagHits). Every game deals it so, not as a wound.
    /// </summary>
    public bool ExtraDamage { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself: what it took off the creature in the game it comes from,
    /// which it takes in every game (see CoopHits.Losses).
    /// </summary>
    public int Took { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself: how many times the creature had been given its health
    /// anew in the game it comes from as the blow took that off it (see OwnLosses).
    /// </summary>
    public ushort Sets { get; set; }

    /// <summary>
    /// For damage without a hit that is a tick of what a player left on a creature that every game runs by itself, the
    /// poison of a tool or the zap of a rod: its name (see CoopHits.OwnTags). "" for any other.
    /// </summary>
    public string Tag { get; set; } = "";

    /// <summary>
    /// For a hit, a touch or the events of a tink that a strike of the sender's player made on an object of the room:
    /// the number of the strike in the sender's game, which the scene host's game names back with what a creature that
    /// every game runs by itself did at it there (see CoopSave.TellStrikeDone). 0 for anything else.
    /// </summary>
    public uint Strike { get; set; }

    /// <summary>
    /// The hit itself, or the direction and magnitude of the knockback of an enemy, which only the games of the
    /// players read.
    /// </summary>
    public byte[] Hit { get; set; } = [];

    /// <summary>
    /// The number of this update among the updates of co-op saves and the hits that the sender's game queued, which it
    /// gives each as it queues it (ClientUpdateManager). A packet carries the two kinds in two lists, and a game takes
    /// a packet's lists one after the other; it takes the updates and the hits of a packet by this instead, in the
    /// order the sender made them (PacketManager.HandleClientUpdatePacket).
    /// </summary>
    public uint Order { get; set; }

    /// <summary>
    /// A copy of this update, for sending the same hit to one more player. The hit itself is shared: nothing changes it
    /// once it is queued.
    /// </summary>
    public CoopHitUpdate Copy() {
        return new CoopHitUpdate {
            PlayerId = PlayerId,
            TargetId = TargetId,
            Kind = Kind,
            EntityId = EntityId,
            Scene = Scene,
            Path = Path,
            Responder = Responder,
            Index = Index,
            Uncounted = Uncounted,
            Blocked = Blocked,
            Immune = Immune,
            FromSceneHost = FromSceneHost,
            ExtraDamage = ExtraDamage,
            Took = Took,
            Sets = Sets,
            Tag = Tag,
            Strike = Strike,
            Hit = Hit,
            Order = Order
        };
    }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(TargetId);
        packet.Write((byte) Kind);
        packet.Write(EntityId);
        packet.Write(Scene);
        packet.Write(Path);
        packet.Write(Responder);
        packet.Write(Index);
        packet.Write(Uncounted);
        packet.Write(Blocked);
        packet.Write(Immune);
        packet.Write(FromSceneHost);
        packet.Write(ExtraDamage);
        packet.Write(Took);
        packet.Write(Sets);
        packet.Write(Tag);
        packet.Write(Strike);
        packet.Write((ushort) Hit.Length);
        packet.Write(Hit);
        packet.Write(Order);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        TargetId = packet.ReadUShort();
        Kind = (CoopHitKind) packet.ReadByte();
        EntityId = packet.ReadUShort();
        Scene = packet.ReadString();
        Path = packet.ReadString();
        Responder = packet.ReadString();
        Index = packet.ReadByte();
        Uncounted = packet.ReadBool();
        Blocked = packet.ReadBool();
        Immune = packet.ReadBool();
        FromSceneHost = packet.ReadBool();
        ExtraDamage = packet.ReadBool();
        Took = packet.ReadInt();
        Sets = packet.ReadUShort();
        Tag = packet.ReadString();
        Strike = packet.ReadUInt();
        Hit = packet.ReadBytes(packet.ReadUShort());
        Order = packet.ReadUInt();
    }
}

/// <summary>
/// What a hit in a two-player save hit.
/// A kind travels as a byte. Every game in a session runs the same build (ModVersion), so the numbers only have to
/// agree within one build; a kind no longer used keeps its place only so that the kinds after it keep their numbers.
/// </summary>
internal enum CoopHitKind : byte {
    /// <summary>
    /// A shared object of the world, found by its path, on which the other game replays the hit.
    /// </summary>
    Object,

    /// <summary>
    /// An enemy, found by the ID of its entity, whose knockback the game of the scene host applies.
    /// </summary>
    EnemyKnockback,

    /// <summary>
    /// An enemy, found by the ID of its entity, whose hit effect the other game plays.
    ///
    /// A copy of an attack no longer hits enemies at all, so the other game has nothing left to show for a hit that
    /// landed here. The hit itself is sent so that the effect it plays there is the one this hit really was, rather
    /// than a generic one guessed from a direction.
    /// </summary>
    EnemyHitEffect,

    /// <summary>
    /// An enemy, found by the ID of its entity, that blocked a hit, whose block the other game shows.
    ///
    /// A blocked hit is not a wound. It only strikes a spark off the enemy and clinks, and showing it over there as
    /// the effect of a hit that landed had the enemy bleeding every time it guarded.
    /// </summary>
    EnemyBlockEffect,

    /// <summary>
    /// A shared object of the world, found by its path, that an attack touched and that answered the touch. The other
    /// game replays the touch through the same component that told the object of it.
    /// </summary>
    ObjectTouch,

    /// <summary>
    /// An entity, found by the ID of its entity, whose copy touched the player of the game that sends this, or was
    /// struck by that player so that a part of it told one of its FSMs an event, which the sender's game did not play
    /// on its copy. The game of the scene host sends the event named by <see cref="CoopHitUpdate.Responder"/> to the
    /// FSM at <see cref="CoopHitUpdate.Index"/> of the entity, so that it happens where the entity is run.
    /// </summary>
    EntityTouch,

    /// <summary>
    /// A state machine of a shared object of the world that a tink told of an attack of the sender, like a bell struck
    /// upwards. It is found by its path and the name by which every game knows it (see MachineKeys) in
    /// <see cref="CoopHitUpdate.Responder"/>. <see cref="CoopHitUpdate.Hit"/> holds the events it was told in order,
    /// each with the dice of the sender's game as it was told; the other game tells it the same events with the same
    /// dice.
    /// </summary>
    ObjectEvents,

    /// <summary>
    /// An entity, found by the ID of its entity, whose copy the sender struck or touched and whose FSM at
    /// <see cref="CoopHitUpdate.Index"/> played the event named by <see cref="CoopHitUpdate.Responder"/> there at once.
    /// <see cref="CoopHitUpdate.Hit"/> holds the state it went to, where the copy was, the number the sender waits on,
    /// the sender's round trip to the server, how the body of the copy moved if it moves by itself and the dice the FSM
    /// rolled; the game of the scene host plays the same from there with the same dice, and answers.
    /// </summary>
    EntityInput,

    /// <summary>
    /// An entity, found by the ID of its entity, whose copy plays a catch that the sender's game leads, because one of
    /// the copy's parts felt the sender's player or a thing of theirs. Its FSM at <see cref="CoopHitUpdate.Index"/> went
    /// to the state named by <see cref="CoopHitUpdate.Responder"/>, or would go out of the catch there.
    /// <see cref="CoopHitUpdate.Hit"/> holds the number that the catch went under and the number of this step of it;
    /// the game of the scene host takes its own FSM there too.
    /// </summary>
    EntityCatchState,

    /// <summary>
    /// An entity, found by the ID of its entity, that the sender's player talked to through its copy, whose FSM at
    /// <see cref="CoopHitUpdate.Index"/> ran the talk in the sender's game: it started in the state named by
    /// <see cref="CoopHitUpdate.Path"/>, and once over would go to the state named by
    /// <see cref="CoopHitUpdate.Responder"/>. The game of the scene host takes its own FSM there, if it is still where
    /// the talk started.
    /// </summary>
    EntityTalkEnd,

    /// <summary>
    /// A tink of the room, found by its path, its type in <see cref="CoopHitUpdate.Responder"/> and its place among
    /// those of that type in <see cref="CoopHitUpdate.Index"/>, that the sender struck in a direction, which moves what
    /// listens for it, like a platform that slides along its rails. <see cref="CoopHitUpdate.Hit"/> holds the direction,
    /// where what struck it was and where the object it sat under was, and the dice of the sender's game; the other game
    /// tells what listens the same.
    /// </summary>
    ObjectDirection,

    /// <summary>
    /// A thing that a creature threw, found by its name in <see cref="CoopHitUpdate.Path"/> with where it was (see
    /// ThrownThings.PathOf), that hurt the sender's player through its part that hurts at
    /// <see cref="CoopHitUpdate.Index"/> among those of its object; the other game tells its own of it the same way.
    /// </summary>
    ObjectHurtPlayer,

    /// <summary>
    /// Unused: nothing sends it since the look of a struck pod or balloon stopped being shown (USER 10-30, "直接去掉样子同步").
    /// It stays so that the kinds after it keep their numbers.
    /// </summary>
    BounceLook,

    /// <summary>
    /// Like <see cref="EntityTouch"/>, for something with which the sender's player set the creature off themselves -
    /// woke it, hooked it with the harpoon, gave a sign of theirs that it heard - which the sender's copy could not
    /// play at once: the scene host's game plays it all the same, and the creature goes after the sender there, as it
    /// would after the one player there is who set it off.
    /// </summary>
    EntitySetOff,

    /// <summary>
    /// The state machines of the room that a sign of the sender's player moved in their game in the same breath as it
    /// was given - a taunt, a sprint into something - each found by its path and the name by which every game knows
    /// it (see MachineKeys), with the state it waited in and the states it went to in turn.
    /// <see cref="CoopHitUpdate.Responder"/> names the sign, and <see cref="CoopHitUpdate.Hit"/> holds them all and
    /// then the dice of the sender's game; the other game takes each of its own that waits in the same state the same
    /// way (see CoopHits.WalkSignHere).
    /// </summary>
    ObjectSignWalk,

    /// <summary>
    /// An enemy, found by the ID of its entity, or by its place where every game runs it by itself (see
    /// CoopHits.OwnTags), on which the sender's player put a tag of damage - the poison of a tool, the zap of a rod, the
    /// dust of a bomb - or put it on again. <see cref="CoopHitUpdate.Responder"/> names the tag, and
    /// <see cref="CoopHitUpdate.Hit"/> holds the number of ticks it was put on with, 0 for as many as the tag has. The
    /// other game shows the tag on its own of the enemy - its cloud, and the flash and spark of each tick - with ticks
    /// that take no health there: the sender's game counts them.
    /// </summary>
    EnemyTag,

    /// <summary>
    /// A thing put out to go after a player by itself, found by its name in <see cref="CoopHitUpdate.Path"/> with where
    /// it was (see ThrownThings.PathOf): whom it goes after in the scene host's game, as a throw says it
    /// (ThrownThings.CodeOf) in <see cref="CoopHitUpdate.Hit"/>, and the state it went into there by the host's own
    /// say - circling, its notice of a player; its rush; its dying away; its end - in
    /// <see cref="CoopHitUpdate.Responder"/>, or "" for whom it goes after alone. The other games take their own of it
    /// there (CoopHits.Chasers).
    /// </summary>
    ThrownChase,

    /// <summary>
    /// An entity, found by the ID of its entity, whose copy in the receiver's game plays a catch of the receiver's
    /// player that their game leads, which a strike of another player freed them of in the sender's game, the scene
    /// host's (Entity.StrikeFrees): the copy's FSM at <see cref="CoopHitUpdate.Index"/> takes the event named by
    /// <see cref="CoopHitUpdate.Responder"/>, which lets them go.
    /// </summary>
    EntityStruckFree,

    /// <summary>
    /// A thing of the room that breaks and that no save keeps broken, found by its path and its place among the
    /// breakable parts of its object in <see cref="CoopHitUpdate.Index"/>, which broke in the sender's game, by a hit
    /// or by anything else; the other game breaks its own too if it still stands (see CoopHits.BreakAsTold).
    /// </summary>
    ObjectBreak,

    /// <summary>
    /// A thing that a creature threw, found by its name in <see cref="CoopHitUpdate.Path"/> (see ThrownThings.PathOf),
    /// that caught the sender's player for a combo of blows, by the event in <see cref="CoopHitUpdate.Tag"/> that its
    /// state machine named in <see cref="CoopHitUpdate.Responder"/> went on by. <see cref="CoopHitUpdate.Hit"/> holds
    /// where the thing was from that player and the name of its part that caught them. The other game plays the catch
    /// on the figure of that player, unless its own player was caught by it first (see CoopHits.ThrownCatches).
    /// </summary>
    ThrownCatch,

    /// <summary>
    /// A thing that a creature threw, found by its name in <see cref="CoopHitUpdate.Path"/>, that took the sender's
    /// player into itself or let go of them, in the state in <see cref="CoopHitUpdate.Tag"/> of its state machine
    /// named in <see cref="CoopHitUpdate.Responder"/>. <see cref="CoopHitUpdate.Hit"/> holds where the thing was from
    /// that player. The thing in the other game goes into the same state at the figure of that player (see
    /// CoopHits.ThrownHolds).
    /// </summary>
    ThrownHold
}
