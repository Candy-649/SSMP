using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a hit of a player in a two-player save, which the game of the other player replays on its own of the
/// object that was hit. It goes to one other player.
/// </summary>
internal class CoopHitUpdate : IPacketData, IMadeInOrder {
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
    /// For a blow on a creature that every game runs by itself, of a player whose game is not the scene host's: that
    /// the scene host's game passes it on to the others as it takes it, which the server names as the sender (see
    /// CoopHits.PassOnBlow).
    /// </summary>
    public bool PassedOn { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself, of a player whose game does not run it: that it is sent
    /// to the game that runs it alone, which passes it on to the others as it takes it (see <see cref="PassedOn"/>).
    /// </summary>
    public bool ForRunner { get; set; }

    /// <summary>
    /// For a blow that the scene host's game passes on (see <see cref="PassedOn"/>): the player who struck it.
    /// </summary>
    public ushort Striker { get; set; }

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
    /// For a blow on a creature that every game runs by itself: that the creature died of it in the game it comes from,
    /// whose word of the death comes right behind it. It takes the health of the creature in every other game, and that
    /// word has it die there, where it looks and falls as there (see CoopSave.OnOwnCreatureDie).
    /// </summary>
    public bool Killed { get; set; }

    /// <summary>
    /// For a blow on a creature that every game runs by itself, from the game that runs it: the state machines of the
    /// creature and of its parts that the blow set off there, each by the number that every game works out for it (see
    /// CoopSave.MachineNumberOf), and whether that game tells the others of its step, which comes right behind. It sets
    /// off no other in the games that follow (see CoopSave.WhyNotSetOff). Null from any other game, which does not know.
    /// </summary>
    public Dictionary<uint, bool>? SetOff { get; set; }

    /// <summary>
    /// For damage without a hit that is a tick of what a player left on a creature that every game runs by itself, the
    /// poison of a tool or the zap of a rod, or of what the room left on it, like the dust of a barnacle: its name (see
    /// CoopHits.OwnTags). "" for any other.
    /// </summary>
    public string Tag { get; set; } = "";

    /// <summary>
    /// For a blow on a creature that every game runs by itself: that it is by no player, of a thing of the room, a
    /// hazard or another creature, or a tick of what the room left on it, which the scene host's game alone takes, for
    /// every game, under the number of a strike of its player (see <see cref="Strike"/>, CoopHits.TakeByNoPlayer).
    /// </summary>
    public bool ByNoPlayer { get; set; }

    /// <summary>
    /// For a blow by no player (see <see cref="ByNoPlayer"/>): whether the creature was to count for the journal as it
    /// dies after it in the scene host's game (HealthManager.WillAwardJournalKill), as it is after a blow of a player
    /// always.
    /// </summary>
    public bool AwardsJournal { get; set; }

    /// <summary>
    /// For a hit, a touch or the events of a tink that a strike of the sender's player made on an object of the room:
    /// the number of the strike in the sender's game, which the scene host's game names back with what a creature that
    /// every game runs by itself did at it there (see CoopSave.TellStrikeDone). 0 for anything else.
    /// </summary>
    public uint Strike { get; set; }

    /// <summary>
    /// The hit itself, which only the games of the players read.
    /// </summary>
    public byte[] Hit { get; set; } = [];

    /// <inheritdoc />
    public uint Order { get; set; }

    /// <summary>
    /// When this game got it, in seconds of real time (see CoopHits.WaitTime). It is not sent.
    /// </summary>
    public float CameAt { get; set; }

    /// <summary>
    /// The player whose game this game got it from, which gave it its <see cref="Order"/>, also where that game passed
    /// it on for another (see <see cref="PassedOn"/>). It is not sent.
    /// </summary>
    public ushort Teller { get; set; }

    /// <summary>
    /// A copy of this update, for sending the same hit to one more player. The hit itself is shared: nothing changes it
    /// once it is queued.
    /// </summary>
    public CoopHitUpdate Copy() {
        return new CoopHitUpdate {
            PlayerId = PlayerId,
            TargetId = TargetId,
            Kind = Kind,
            Scene = Scene,
            Path = Path,
            Responder = Responder,
            Index = Index,
            Uncounted = Uncounted,
            Blocked = Blocked,
            Immune = Immune,
            PassedOn = PassedOn,
            ForRunner = ForRunner,
            Striker = Striker,
            ExtraDamage = ExtraDamage,
            Took = Took,
            Sets = Sets,
            Killed = Killed,
            SetOff = SetOff,
            Tag = Tag,
            ByNoPlayer = ByNoPlayer,
            AwardsJournal = AwardsJournal,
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
        packet.Write(Scene);
        packet.Write(Path);
        packet.Write(Responder);
        packet.Write(Index);
        packet.Write(Uncounted);
        packet.Write(Blocked);
        packet.Write(Immune);
        packet.Write(PassedOn);
        packet.Write(ForRunner);
        packet.Write(Striker);
        packet.Write(ExtraDamage);
        packet.Write(Took);
        packet.Write(Sets);
        packet.Write(Killed);
        packet.Write((byte) (SetOff == null ? 0 : SetOff.Count + 1));
        foreach (var (machine, told) in SetOff ?? new()) {
            packet.Write(machine);
            packet.Write(told);
        }

        packet.Write(Tag);
        packet.Write(ByNoPlayer);
        packet.Write(AwardsJournal);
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
        Scene = packet.ReadString();
        Path = packet.ReadString();
        Responder = packet.ReadString();
        Index = packet.ReadByte();
        Uncounted = packet.ReadBool();
        Blocked = packet.ReadBool();
        Immune = packet.ReadBool();
        PassedOn = packet.ReadBool();
        ForRunner = packet.ReadBool();
        Striker = packet.ReadUShort();
        ExtraDamage = packet.ReadBool();
        Took = packet.ReadInt();
        Sets = packet.ReadUShort();
        Killed = packet.ReadBool();
        if (packet.ReadByte() is var count and > 0) {
            SetOff = new Dictionary<uint, bool>();
            for (var i = 1; i < count; i++) {
                SetOff[packet.ReadUInt()] = packet.ReadBool();
            }
        }

        Tag = packet.ReadString();
        ByNoPlayer = packet.ReadBool();
        AwardsJournal = packet.ReadBool();
        Strike = packet.ReadUInt();
        Hit = packet.ReadBytes(packet.ReadUShort());
        Order = packet.ReadUInt();
    }
}

/// <summary>
/// What a hit in a two-player save hit.
/// A kind travels as a byte. Every game in a session runs the same build (ModVersion), so the numbers only have to
/// agree within one build.
/// </summary>
internal enum CoopHitKind : byte {
    /// <summary>
    /// A shared object of the world, found by its path, on which the other game replays the hit. A blow on a creature
    /// that every game runs by itself, of a player whose game is not the scene host's, goes to the scene host's game,
    /// which passes it on to the others (see <see cref="CoopHitUpdate.PassedOn"/>).
    /// </summary>
    Object,

    /// <summary>
    /// A shared object of the world, found by its path, that an attack touched and that answered the touch. The other
    /// game replays the touch through the same component that told the object of it.
    /// </summary>
    ObjectTouch,

    /// <summary>
    /// A state machine of a shared object of the world that a tink told of an attack of the sender, like a bell struck
    /// upwards. It is found by its path and the name by which every game knows it (see MachineKeys) in
    /// <see cref="CoopHitUpdate.Responder"/>. <see cref="CoopHitUpdate.Hit"/> holds the events it was told in order,
    /// each with the dice of the sender's game as it was told; the other game tells it the same events with the same
    /// dice.
    /// </summary>
    ObjectEvents,

    /// <summary>
    /// A tink of the room, found by its path, its type in <see cref="CoopHitUpdate.Responder"/> and its place among
    /// those of that type in <see cref="CoopHitUpdate.Index"/>, that the sender struck in a direction, which moves what
    /// listens for it, like a platform that slides along its rails. <see cref="CoopHitUpdate.Hit"/> holds the direction,
    /// where what struck it was and where the object it sat under was, and the dice of the sender's game; the other game
    /// tells what listens the same.
    /// </summary>
    ObjectDirection,

    /// <summary>
    /// A thing that a creature threw, found by its name in <see cref="CoopHitUpdate.Path"/> (see ThrownThings.PathOf),
    /// or a part of the room, found by its path, that hurt the sender's player through its part that hurts at
    /// <see cref="CoopHitUpdate.Index"/> among those of its object; the other game tells its own of it the same way.
    /// For a part of the room, <see cref="CoopHitUpdate.Hit"/> holds the state that its state machine went on from (see
    /// CoopHits.ReplayPartHurt).
    /// </summary>
    ObjectHurtPlayer,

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
    /// A creature that every game runs by itself, found by its place (see CoopHits.OwnTags), on which the sender's
    /// player put a tag of damage that ends by itself - the poison of a tool, the zap of a rod - or put it on again.
    /// <see cref="CoopHitUpdate.Responder"/> names the tag, and
    /// <see cref="CoopHitUpdate.Hit"/> holds the number of ticks it was put on with, 0 for as many as the tag has. The
    /// other game shows the tag on its own of the enemy - its cloud, and the flash and spark of each tick - with ticks
    /// that take no health there: the sender's game counts them.
    /// </summary>
    EnemyTag,

    /// <summary>
    /// A thing put out to go after a player by itself, found by its name in <see cref="CoopHitUpdate.Path"/> (see
    /// ThrownThings.PathOf): whom it goes after in the scene host's game, as a throw says it (ThrownThings.CodeOf) in
    /// <see cref="CoopHitUpdate.Hit"/>, with where it was there where it goes on after them, and the state it went into
    /// there by the host's own say - circling, its notice of a player; its rush; its dying away; its end - in
    /// <see cref="CoopHitUpdate.Responder"/>, or "" for whom it goes after alone. The other games take their own of it
    /// there (CoopHits.Chasers).
    /// </summary>
    ThrownChase,

    /// <summary>
    /// A thing of the room that breaks, found by its path and its place among the breakable parts of its object in
    /// <see cref="CoopHitUpdate.Index"/>, which broke in the sender's game, by a hit or by anything else; the other game
    /// breaks its own too if it still stands (see CoopHits.BreakAsTold).
    /// </summary>
    ObjectBreak,

    /// <summary>
    /// A moment that the sender's game stood still for, by a clash of its player's needle with a creature's attack, a
    /// parry of its player or a blow of their bind with the Witch crest, as <see cref="CoopHitUpdate.Responder"/> says
    /// ("clash", "parry" or "bind blow"), of the kind in
    /// <see cref="CoopHitUpdate.Index"/> (GlobalEnums.FreezeMomentTypes); the other game stands still for it too (see
    /// CoopHits.FreezeAsTold).
    /// </summary>
    Freeze,

    /// <summary>
    /// A noise that a move of the sender's player made in their game, which creatures hear: a sprint into a wall, a
    /// silk skill, a tool, a strike on a wall. <see cref="CoopHitUpdate.Responder"/> names what made it, and
    /// <see cref="CoopHitUpdate.Hit"/> holds its shape, how loud it is, whether it is heard off the screen, where it
    /// was from the sender's hero and how big it is; the other game makes it as far from the figure of that player
    /// (see CoopHits.NoiseAsTold).
    /// </summary>
    Noise,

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
    ThrownHold,

    /// <summary>
    /// A thing that floats on the water, found by its path, that the sender's player pushed along as they swam into it
    /// or struck it. <see cref="CoopHitUpdate.Hit"/> holds how far across the room it was there and how hard it was
    /// pushed across; the thing in the other game is put there and pushed as hard (see CoopHits.Pushes).
    /// </summary>
    Push
}
