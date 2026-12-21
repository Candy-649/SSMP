using System;
using System.Reflection;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Animation;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using GlobalSettings;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Being pulled back up by another member after dying, instead of waking at a bench. While another member is still
/// standing, a death of the local player is not played out at all: the player goes down where they are, the game's own
/// death is shown over them with what it tells the room taken out, and they lie in a cocoon that the other members can
/// break open to put them back on their feet with a third of their health. Each member who is down lies in a cocoon
/// of their own, and the hits of everyone who hits one count together. A player knocked out in a spar, which does not
/// kill them, lies on the ground in the open instead, and is pulled up by hand. The game's own death runs, from its
/// very first step, only once nobody is left to do that: every member is down, or the player gave up. Waiting is a
/// choice, it lasts until one of those, and the cocoon stops being shown to the others the moment waiting ends.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How many hits it takes to open the cocoon of the other player.
    /// </summary>
    private const int RescueHits = 5;

    /// <summary>
    /// How much silk a cocoon holds: what the game's own gives back as it is broken (HeroController.CocoonBroken).
    /// The hits that open one pay a silk each to whoever struck (<see cref="OnRescueCocoonHit"/>), and the player in
    /// it stands up with the rest (USER 11-28 "复活的人给4格吧，比较符合一个茧=9格丝的设定").
    /// </summary>
    private const int CocoonSilk = 9;

    /// <summary>
    /// The clip of a player lying on the ground knocked out, as the game shows one beaten in a spar before they get up
    /// beside the one they sparred with (HeroController.Respawn).
    /// </summary>
    private const string KnockedOutClipName = "Prostrate";

    /// <summary>
    /// The clip of a player knocked out getting up off the ground, as the game plays it after a spar.
    /// </summary>
    private const string WakeUpClipName = "Wake Up Ground";

    /// <summary>
    /// The clip of bending down to what lies on the ground, the first of the game's pick-up (GenericPickup.Pickup),
    /// which a member plays as they pull up one who is knocked out.
    /// </summary>
    private const string PickUpBendClipName = "Collect Normal 1";

    /// <summary>
    /// The clip of the pick-up that holds what it took hold of.
    /// </summary>
    private const string PickUpHoldClipName = "Collect Normal 2";

    /// <summary>
    /// The clip of the pick-up that stands up again.
    /// </summary>
    private const string PickUpRiseClipName = "Collect Normal 3";

    /// <summary>
    /// How long the pick-up bends down before it takes hold, in seconds, as the game's does.
    /// </summary>
    private const float PickUpReachTime = 0.75f;

    /// <summary>
    /// How long the pick-up holds before it stands up again, in seconds, as the game's does.
    /// </summary>
    private const float PickUpHoldTime = 0.5f;

    /// <summary>
    /// How long, in seconds, at the start of a wait during which the key that gives up on it is not listened to at
    /// all. A death happens in the middle of a fight, and the first moments after one are the likeliest to carry a
    /// press that was meant for something else entirely.
    /// </summary>
    private const float LeaveKeyDeadTime = 0.5f;

    /// <summary>
    /// The names of the members whose hits could still pull the local player back up, remembered so that the line
    /// shown during a wait can name them even on a frame when the rest of the two-player save update does not run.
    /// </summary>
    private List<string> _rescuerNames = [];

    /// <summary>
    /// The source of the short invulnerability of a player who was just pulled back up, so that the hit that killed
    /// them cannot land again in the same instant on a third of the health. While it lasts, what the room hurts with
    /// takes no health either (see <see cref="TryRevive"/>), and the cold does not build up
    /// (<see cref="OnTickFrost"/>).
    /// </summary>
    private static readonly object RescueInvulnerability = new();

    /// <summary>
    /// Whether a player who was just pulled back up is in the short while after it in which nothing builds up on them.
    /// </summary>
    private static bool _rescueHoldsBuildup;

    /// <summary>
    /// How long that invulnerability lasts, in seconds.
    /// </summary>
    private const float RescueInvulnerabilityTime = 2f;

    /// <summary>
    /// How long after standing up the sand of the creatures that drag a player under is told that the player came
    /// into it, in seconds (see <see cref="LetTheSandSeeThePlayer"/>): their bite takes 0.6 s to drag a player under,
    /// which then still falls in the seconds that take no health.
    /// </summary>
    private const float SandEntryTime = 1f;

    /// <summary>
    /// The trigger through which a group of the creatures that live in the sand bites the player.
    /// </summary>
    private static readonly FieldInfo SandBiteTriggerField =
        typeof(RangeAttackGroup).GetField("customDamageTrigger", InstanceFlags)!;

    /// <summary>
    /// What the physics calls on a trigger as something comes into it.
    /// </summary>
    private static readonly MethodInfo TriggerEnterMethod =
        typeof(TriggerEnterEvent).GetMethod("OnTriggerEnter2D", InstanceFlags)!;

    /// <summary>
    /// The layer of the body of the player.
    /// </summary>
    private const int PlayerLayer = (int) GlobalEnums.PhysLayers.PLAYER;

    /// <summary>
    /// The name of the one FSM on a cocoon that is kept. It is the game's own name for it, matched at runtime
    /// rather than written into the prefab, so the cocoon shown for the partner decides how it looks the same way
    /// the player's own cocoon does.
    /// </summary>
    private const string BreakFsmName = "Break";

    /// <summary>
    /// The name of the state in that FSM which hands out the money and silk the cocoon holds. It is taken out of
    /// the cocoon shown for the partner, because what it pays out belongs to the player lying in it and not to the
    /// one looking at it.
    /// </summary>
    private const string ReturnCurrencyStateName = "Return Currency";

    /// <summary>
    /// The first state of that FSM, which goes on a frame later.
    /// </summary>
    private const string FirstFrameStateName = "Next Frame";

    /// <summary>
    /// The state of that FSM which picks how the cocoon looks, and the variable it picks it from.
    /// </summary>
    private const string AppearanceStateName = "Appearance?";

    private const string CorpseTypeVariableName = "Hero Corpse Type";

    /// <summary>
    /// The clip played on a body that was taken off the screen to bring it back, for the case where the player it
    /// belongs to never sends another animation of their own.
    /// </summary>
    private const string IdleClipName = "Idle";

    /// <summary>
    /// How many of the animations held back from a body kept off the screen are written down, each time it is hidden.
    /// </summary>
    private const int HeldBackAnimationLines = 5;

    /// <summary>
    /// The players whose body is kept off the screen (<see cref="SetPartnerBodyHidden"/>), with how many of the
    /// animations held back from it were written down. None of their animations is played on it until it is shown
    /// again, since the first one would put their body back beside their cocoon. One who goes to their bench from there
    /// is kept off it until their figure is out of the room (<see cref="ForgetLyingBody"/>).
    /// </summary>
    private static readonly Dictionary<ushort, int> BodiesKeptHidden = new();

    /// <summary>
    /// The players lying knocked out in the open here, whose body stays on the screen (see
    /// <see cref="LetGoOfLyingPartner"/>).
    /// </summary>
    private static readonly HashSet<ushort> BodiesLyingKnockedOut = [];

    /// <summary>
    /// Whether the body of a player lies down here, in a cocoon with the body kept off the screen (see
    /// <see cref="SetPartnerBodyHidden"/>) or knocked out in the open, in which nothing goes after them.
    /// </summary>
    internal static bool IsBodyLyingDown(ushort playerId) =>
        BodiesKeptHidden.ContainsKey(playerId) || BodiesLyingKnockedOut.Contains(playerId);

    /// <summary>
    /// How long the screen takes to come back, in seconds.
    /// </summary>
    private const float RescueFadeTime = 0.5f;

    /// <summary>
    /// How long, after the last hit on the partner's cocoon, their game's word that they are on their feet still counts
    /// as the answer to it, in seconds.
    /// </summary>
    private const float StoodUpWordTime = 10f;

    /// <summary>
    /// How long to wait for the death to finish playing itself out before the screen is brought back anyway, in
    /// seconds. The death's own ending takes a little over four.
    /// </summary>
    private const float DeathEffectWaitTime = 10f;

    /// <summary>
    /// The name of the FSM that plays a death out on what the game puts up for it.
    /// </summary>
    private const string DeathAnimFsmName = "Hero Death Anim";

    /// <summary>
    /// The name of the bool of the camera's shake FSM that the death shown over a player keeps the screen rumbling
    /// with, for as long as it is on.
    /// </summary>
    private const string DeathRumbleName = "RumblingMed";

    /// <summary>
    /// The frame the game's own death was started behind a dark screen, for a player who already heard it once while
    /// lying down. What the game puts up for a death plays its sounds as it starts: on that frame when it is taken out
    /// of the pool, which starts it over at once, or on the next when it is made new.
    /// </summary>
    private static int _deathHeardFrame = -2;

    /// <summary>
    /// How the wait of the local player ended.
    /// </summary>
    private enum RescueOutcome {
        /// <summary>
        /// Still waiting to be pulled back up.
        /// </summary>
        Waiting,

        /// <summary>
        /// The other player opened the cocoon.
        /// </summary>
        Rescued,

        /// <summary>
        /// The player gave up, or nobody could reach them.
        /// </summary>
        Ended
    }

    /// <summary>
    /// The death of the local player that is waiting to be undone.
    /// </summary>
    private sealed class PendingRescue {
        public PendingRescue(string scene, Vector2 position) {
            Scene = scene;
            Position = position;
        }

        /// <summary>
        /// The room the player died in.
        /// </summary>
        public string Scene { get; }

        /// <summary>
        /// Where the cocoon was left, or where a player who was knocked out lies.
        /// </summary>
        public Vector2 Position { get; }

        /// <summary>
        /// When the wait started.
        /// </summary>
        public float StartTime { get; } = Time.unscaledTime;

        /// <summary>
        /// How far the other members got in opening the cocoon, all of their hits together.
        /// </summary>
        public int Hits { get; set; }

        /// <summary>
        /// How many hits each member who hit the cocoon landed on it. Each of them says how many of theirs it has
        /// taken so far rather than that it took one more, so a word of theirs that comes twice or late counts once.
        /// </summary>
        public Dictionary<ushort, int> HitsBy { get; } = new();

        /// <summary>
        /// How the wait ended, or <see cref="RescueOutcome.Waiting"/> while it has not.
        /// </summary>
        public RescueOutcome Outcome { get; set; } = RescueOutcome.Waiting;

        /// <summary>
        /// Whether the screen has been given back to the player since the death darkened it.
        /// </summary>
        public bool ScreenBack { get; set; }

        /// <summary>
        /// What was playing in the room when the player died, so that it can be put back on if they are pulled up.
        /// A death changes the music to its own, and what normally changes it back is the loading of the room the
        /// bench is in - which a player who never goes there never gets.
        /// </summary>
        public MusicCue? Music { get; set; }

        /// <summary>
        /// What names this death apart from every other one, so that what the members say about opening a cocoon
        /// can be told to be about this cocoon and not the last one, or the cocoon of another member.
        ///
        /// These messages are resent until they arrive and are never dropped in favour of a newer one, which is
        /// right for them - none of them may be lost - but it means one written about a death that is already over
        /// can still turn up afterwards. Without a name on it, the last hit of the last cocoon opened the next one
        /// the moment it appeared, which in a room that kills a player where they stand is a loop with no way out.
        /// </summary>
        public ulong Key { get; set; }

        /// <summary>
        /// Whether the wait ended because every other member went down as well, which makes this one of everyone's
        /// deaths rather than a death of one player that the others lived through.
        /// </summary>
        public bool EveryoneDown { get; set; }

        /// <summary>
        /// Whether the player died while a lava was chasing them and a member on their feet in its room, which leaves
        /// no cocoon: they stand up beside a member there a few seconds later instead (see
        /// <see cref="UpdateChaseStandUp"/>).
        /// </summary>
        public bool Chase { get; set; }

        /// <summary>
        /// Whether a spar knocked the player out rather than killed them: the hurt that took the last of their health
        /// is one that does not kill (DamagePropertyFlags.NonLethal), which only the characters who spar deal. They
        /// lie on the ground in the open, as the game shows a player beaten in a spar, rather than in a cocoon (USER
        /// 11-28 "和沙克拉还有加蒙德切磋不应该中途会变成茧来着，毕竟设定上人家没有把大黄蜂打死").
        /// </summary>
        public bool KnockedOut { get; set; }

        /// <summary>
        /// Where the member who stood them up said to stand up, for a death in the chase, or null to stand up where
        /// they fell.
        /// </summary>
        public Vector2? StandAt { get; set; }

        /// <summary>
        /// What the player is told as they stand up when the end of a fight or the start of a lava stood them up, or
        /// null when the hits of members did: nobody pulled them up then.
        /// </summary>
        public string? StandUpNote { get; set; }

        /// <summary>
        /// Whether a grinder held the player as they went down. They stand up at the last safe place, as the game puts
        /// back a player that a grinder caught: where they fell is on the grinder's way, and it would catch them again
        /// as soon as they stood up.
        /// </summary>
        public bool ByGrinder { get; set; }

        /// <summary>
        /// The game's death shown over the player as they went down, while it is still playing.
        /// </summary>
        public GameObject? Effect { get; set; }

        /// <summary>
        /// The last frame the wait itself, or the way to the bench after it, ran on. Both run on every frame for as
        /// long as anything is holding them, so a frame count that has stopped moving means whatever held it is gone.
        /// </summary>
        public int HeldFrame { get; set; } = Time.frameCount;

        /// <summary>
        /// Where the body of the player went down, which it keeps while they lie here.
        /// </summary>
        public Vector2 LyingAt { get; set; }

        /// <summary>
        /// The speed of the current the player lay in, which is taken off them while they lie and given back if they
        /// stand up where they lay: a current tells a player of itself only as they come into it (ConveyorZone).
        /// </summary>
        public float? Current { get; set; }

        /// <summary>
        /// Whether the log has said that the body of the player had a speed while they lay here, which it says once.
        /// </summary>
        public bool SaidSpeed { get; set; }

        /// <summary>
        /// Whether the log has said that the body of the player went away from where it went down, which it says once.
        /// </summary>
        public bool SaidDrift { get; set; }
    }

    /// <summary>
    /// The cocoon of another member, shown in this game only while they are waiting to be pulled back up.
    /// </summary>
    private sealed class RescueTarget {
        public RescueTarget(ushort playerId, string scene, GameObject cocoon, bool knockedOut) {
            PlayerId = playerId;
            Scene = scene;
            Cocoon = cocoon;
            KnockedOut = knockedOut;
        }

        /// <summary>
        /// Whether they lie knocked out in the open, their body on the screen, to be pulled up by hand
        /// (<see cref="MakePullUp"/>).
        /// </summary>
        public bool KnockedOut { get; }

        /// <summary>
        /// The player who is waiting.
        /// </summary>
        public ushort PlayerId { get; }

        /// <summary>
        /// The room their cocoon is in.
        /// </summary>
        public string Scene { get; }

        /// <summary>
        /// The object that stands in for their cocoon, or for one knocked out the pick-up they are pulled up by.
        /// </summary>
        public GameObject Cocoon { get; }
    }

    /// <summary>
    /// Another member who is lying down waiting to be pulled back up, as far as this game has heard.
    /// </summary>
    private sealed class WaitingMember {
        public WaitingMember(
            string scene, Vector2 position, Guid hungAt, ulong key, bool cursed, bool knockedOut
        ) {
            Scene = scene;
            Position = position;
            HungAt = hungAt;
            Key = key;
            Cursed = cursed;
            KnockedOut = knockedOut;
        }

        /// <summary>
        /// Whether a spar knocked them out, which leaves them lying in the open rather than in a cocoon.
        /// </summary>
        public bool KnockedOut { get; }

        /// <summary>
        /// The room their cocoon is in, or empty for a death in the chase of a lava, which leaves none.
        /// </summary>
        public string Scene { get; }

        /// <summary>
        /// Where in that room their cocoon is.
        /// </summary>
        public Vector2 Position { get; }

        /// <summary>
        /// Which of the places that the room keeps for a cocoon theirs hangs at, or empty for none of them.
        /// </summary>
        public Guid HungAt { get; }

        /// <summary>
        /// What they called the death their cocoon belongs to, which every hit on it names, so that a hit cannot be
        /// taken as being about a later death of the same player, or about the cocoon of another.
        /// </summary>
        public ulong Key { get; }

        /// <summary>
        /// Whether they went down under the curse, which their cocoon shows.
        /// </summary>
        public bool Cursed { get; }

        /// <summary>
        /// How many hits the local player landed on their cocoon.
        /// </summary>
        public int OwnHits { get; set; }

        /// <summary>
        /// How many hits each of the other members landed on it, as each of them said.
        /// </summary>
        public Dictionary<ushort, int> HitsBy { get; } = new();

        /// <summary>
        /// All of the hits on their cocoon together.
        /// </summary>
        public int Hits => OwnHits + HitsBy.Values.Sum();
    }

    /// <summary>
    /// Counts the hits of the local player on the cocoon of another member. The cocoon of the game's own player is never
    /// this: that one keeps its own components and belongs to the player it was left by.
    /// </summary>
    private sealed class RescueCocoonHits : MonoBehaviour, IHitResponder {
        /// <summary>
        /// Called for every hit that lands.
        /// </summary>
        public Action<HitInstance>? Hits;

        /// <summary>
        /// The frame an effect was last played on, so that an attack which lands twice in one frame does not stack
        /// two of them. The game's own hit effects keep the same guard.
        /// </summary>
        private int _lastEffectFrame = -1;

        /// <inheritdoc/>
        public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
            // Only the local player's own attacks open it. Creatures swing through where it lies as well, and the
            // attacks of some of them hit whatever they touch, which counted towards pulling the member up and paid
            // this player silk for it. For them there is nothing there.
            if (!damageInstance.IsHeroDamage) {
                return IHitResponder.Response.None;
            }

            Hits?.Invoke(damageInstance);
            PlayHitEffect(damageInstance);

            // Not None. That is the answer for "there was nothing there", so the nail passes straight through with
            // no impact, no sound and nothing to bounce off - which is why hitting the cocoon felt like hitting air
            // and a downward strike would not pogo. GenericHit is what something solid but undamageable answers.
            return IHitResponder.Response.GenericHit;
        }

        /// <summary>
        /// Plays what a thread spinner in the world plays where a hit draws silk out of it
        /// (<see cref="PlaySilkHitEffect"/>).
        ///
        /// It has to be done here because nothing else will. Every hit effect in this game is played by the thing
        /// that was hit - the health of an enemy, or the spinner itself - and a cocoon is neither. So the swing
        /// landed, and counted, and looked and felt like nothing at all.
        /// </summary>
        private void PlayHitEffect(HitInstance hit) {
            if (_lastEffectFrame == Time.frameCount) {
                return;
            }

            _lastEffectFrame = Time.frameCount;

            // Whether the hit draws silk by the game's own rule (HeroController.SilkGain), which is what pays the
            // silk for it (OnRescueCocoonHit)
            PlaySilkHitEffect(
                gameObject,
                hit.SilkGeneration == HitSilkGeneration.Full ||
                hit.SilkGeneration == HitSilkGeneration.FirstHit && hit.IsFirstHit
            );
        }
    }

    /// <summary>
    /// The game's own name for the strike a thread spinner in the world puts up where it is hit.
    /// </summary>
    private const string StrikeEffectName = "Strike Nail R";

    /// <summary>
    /// The game's own name for the threads that burst out of a thread spinner in the world where it is hit.
    /// </summary>
    private const string SilkBurstEffectName = "Silk Break Effect";

    /// <summary>
    /// The strike, once it has been found in the pool the game fills as it starts.
    /// </summary>
    private static GameObject? _strikeEffect;

    /// <summary>
    /// The threads bursting out, once they have been found in the pool the game fills as it starts.
    /// </summary>
    private static GameObject? _silkBurstEffect;

    /// <summary>
    /// Puts up on a cocoon what a thread spinner in the world puts up where a hit draws silk out of it
    /// (ThreadSpinner.Hit): the strike, the threads bursting out, and the flash and sound of silk being gained.
    ///
    /// These are effects the whole game shares, not the spinner's own. The first two wait in the pool the game fills
    /// as it starts, and the third is the one the game plays for a hit that gains the player something
    /// (Effects.RageHitHealthEffectPrefab).
    /// </summary>
    /// <param name="cocoon">The cocoon that was hit.</param>
    /// <param name="silkGained">Whether the local player gained silk by the hit, which the flash and the sound are
    /// about.</param>
    private static void PlaySilkHitEffect(GameObject cocoon, bool silkGained) {
        if (_strikeEffect == null || _silkBurstEffect == null) {
            foreach (var startup in ObjectPool.instance.startupPools) {
                if (startup.prefab == null) {
                    continue;
                }

                if (startup.prefab.name == StrikeEffectName) {
                    _strikeEffect = startup.prefab;
                } else if (startup.prefab.name == SilkBurstEffectName) {
                    _silkBurstEffect = startup.prefab;
                }
            }
        }

        // Where the cocoon is rather than where its feet are. A cocoon is drawn from the ground up, so its own
        // position is the bottom of it, and an effect put there would go off under the blow.
        var at = cocoon.GetComponentInChildren<Collider2D>() is { } body
            ? (Vector3) body.bounds.center
            : cocoon.transform.position;

        if (_strikeEffect != null) {
            _strikeEffect.Spawn(at);
        }

        if (_silkBurstEffect != null) {
            _silkBurstEffect.Spawn(at);
        }

        if (silkGained && Effects.RageHitHealthEffectPrefab is { } silkGet) {
            silkGet.Spawn(at);
        }
    }

    /// <summary>
    /// The death of the local player that waits to be undone, or null while no death is waiting.
    /// </summary>
    private PendingRescue? _rescue;

    /// <summary>
    /// The name given to the last death of the local player that waited to be pulled back up. Every death takes the
    /// next one, so that what the members say about one cocoon is never taken as being about another. Each game starts
    /// from a number of its own, so that the deaths of different players don't share a name either: a hit on a cocoon
    /// goes to every member, and the name is how each game tells whose cocoon was hit.
    /// </summary>
    private ulong _lastRescueKey = (ulong) BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0) << 32;

    /// <summary>
    /// The cocoons of other members that the local player can open, by the member lying in each. One is here only while
    /// its member is waiting and the local player stands in its room.
    /// </summary>
    private readonly Dictionary<ushort, RescueTarget> _rescueTargets = new();

    /// <summary>
    /// The cocoon shown to the player who is lying in it, or null while none is.
    ///
    /// The game makes no such object at the moment of a death. A death writes down where the cocoon is and what it
    /// holds, and the object itself is made when the room is next loaded - which is what a player walking back to
    /// where they died sees. A player lying down loads nothing, so without this they were lying in a cocoon that was
    /// nowhere on their screen.
    /// </summary>
    private GameObject? _rescueOwnCocoon;

    /// <summary>
    /// The other members who are lying dead waiting to be pulled back up. This is kept apart from
    /// <see cref="_rescueTargets"/> on purpose: those only exist while a cocoon is in the room the local player is
    /// standing in, and a member who died somewhere else is still in no position to pull anyone up. Kept even while the
    /// local player is somewhere else, so that walking into the room of a cocoon later still shows it: an offer that
    /// was thrown away because it arrived while the player was elsewhere could never be shown at all.
    /// </summary>
    private readonly Dictionary<ushort, WaitingMember> _waitingMembers = new();

    /// <summary>
    /// The members whom the local player's last hit on their cocoon pulled up, and when, until their game says that
    /// they are on their feet.
    /// </summary>
    private readonly Dictionary<ushort, float> _membersBeingPulledUp = new();

    /// <summary>
    /// Whether a failure of this has been logged already.
    /// </summary>
    private bool _rescueFailed;

    /// <summary>
    /// Takes over how a death of the local player plays out.
    /// </summary>
    private void RegisterRescueHooks() {
        EventHooks.HeroControllerDieWrapper = WrapDeath;
        _hazardRespawnHook = WatchForTheRoomPuttingThePlayerBack();
        _burnHook = WatchForBurns();
        _rushingWaterHook = CreateHook(
            typeof(HeroController).GetMethod(nameof(HeroController.TakeRushingWaterDamage), InstanceFlags),
            new Action<Action<HeroController>, HeroController>(OnRushingWater)
        );
        _rushingWaterEndHook = new ILHook(
            typeof(HeroWaterController).GetNestedTypes(BindingFlags.NonPublic)
                .First(type => type.Name.StartsWith("<SwimBegin>", StringComparison.Ordinal))
                .GetMethod("MoveNext", InstanceFlags),
            EndRushingWaterForTheLying
        );
        _respawnResetHook = CreateHook(
            typeof(HeroController).GetMethod("HazardRespawnReset", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroController>, HeroController>(OnRespawnReset)
        );
        _timePassesHook = CreateHook(
            typeof(global::GameManager).GetMethod("TimePasses", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<global::GameManager>, global::GameManager>(OnTimePasses)
        );
        _specialDamageHook = CreateHook(
            typeof(HeroController).GetMethod(
                "DoSpecialDamage",
                InstanceFlags,
                null,
                [
                    typeof(int), typeof(bool), typeof(string), typeof(bool), typeof(bool), typeof(bool),
                    typeof(HeroController.DeathTypes)
                ],
                null
            ),
            new Action<Action<HeroController, int, bool, string, bool, bool, bool, HeroController.DeathTypes>,
                HeroController, int, bool, string, bool, bool, bool, HeroController.DeathTypes>(OnSpecialDamage)
        );
        _willKillHook = CreateHook(
            typeof(HeroController).GetMethod(nameof(HeroController.WillDamageCauseDeath), InstanceFlags),
            new Func<Func<HeroController, int, bool>, HeroController, int, bool>(OnWillDamageCauseDeath)
        );
        _deathSoundHook = CreateHook(
            typeof(AudioPlayerOneShotSingle).GetMethod("OnEnter", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<AudioPlayerOneShotSingle>, AudioPlayerOneShotSingle>(OnDeathSound)
        );
        _takeDamageHook = CreateHook(
            typeof(HeroController).GetMethod(
                "TakeDamage",
                InstanceFlags,
                null,
                [
                    typeof(GameObject), typeof(GlobalEnums.CollisionSide), typeof(int), typeof(GlobalEnums.HazardType),
                    typeof(GlobalEnums.DamagePropertyFlags), typeof(bool)
                ],
                null
            ),
            new Action<Action<HeroController, GameObject, GlobalEnums.CollisionSide, int, GlobalEnums.HazardType,
                GlobalEnums.DamagePropertyFlags, bool>, HeroController, GameObject, GlobalEnums.CollisionSide, int,
                GlobalEnums.HazardType, GlobalEnums.DamagePropertyFlags, bool>(OnTakeDamage)
        );
        _hurtSourceHook = CreateHook(
            typeof(DamageHero).GetMethod("SendHeroDamagedEvent", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<DamageHero>, DamageHero>(OnHurtSourceTold)
        );
        _frostTickHook = CreateHook(
            typeof(HeroController).GetMethod("TickFrostEffect", InstanceFlags, null, [typeof(bool)], null),
            new Action<Action<HeroController, bool>, HeroController, bool>(OnTickFrost)
        );
        _saltTickHook = CreateHook(
            typeof(HeroController).GetMethod("TickSaltEffect", InstanceFlags, null, [typeof(bool)], null),
            new Action<Action<HeroController, bool>, HeroController, bool>(OnTickSalt)
        );
        _lyingBodyHook = CreateHook(
            typeof(HeroController).GetMethod("FixedUpdate", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroController>, HeroController>(OnHeroFixedUpdate)
        );
    }

    /// <summary>
    /// The hook on the step of physics of the player.
    /// </summary>
    private Hook? _lyingBodyHook;

    /// <summary>
    /// Keeps the body of the local player still while they lie waiting to be pulled up, as the game keeps the body of a
    /// player it has marked dead still: in every step of physics it takes all speed off it (HeroController.FixedUpdate).
    /// A player lying down is not marked dead (see <see cref="GoDown"/>), so going down took their speed off once, and
    /// any speed that reached the body after that stayed on it for the whole wait - and a body lying down passes
    /// through walls. The user was carried along the floor at about 30 a second and out of the room, with the camera
    /// after them, and stood up out there when the friend pulled them up (USER 10-29: "我刚刚死的时候视角飘到很远的地方去了",
    /// "为什么这些推力躺下了还在发作"; the friend's log had the body going right for the whole wait, and stopping as it
    /// was stood up).
    ///
    /// What moved the body that time is not in the logs, so the log says once what speed was taken off, and once if the
    /// body went away from where it went down all the same, which a speed given after this step or a push that moves
    /// the body itself would do.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The hero controller.</param>
    private void OnHeroFixedUpdate(Action<HeroController> orig, HeroController self) {
        orig(self);

        if (_rescue is not { } lying || self.cState.dead || self.rb2d == null) {
            return;
        }

        var speed = self.rb2d.linearVelocity;
        if (speed.sqrMagnitude >= 0.0001f) {
            self.rb2d.linearVelocity = Vector2.zero;
            if (!lying.SaidSpeed) {
                lying.SaidSpeed = true;
                Logger.Info(
                    $"The body of the player lying down had a speed of {speed}, taken off as the game does for a " +
                    $"dead body: {DescribeLyingBody(self)}"
                );
            }
        }

        var drift = Vector2.Distance(self.rb2d.position, lying.LyingAt);
        if (drift > LyingDriftLimit && !lying.SaidDrift) {
            lying.SaidDrift = true;
            Logger.Info(
                $"The body of the player lying down is {drift:0.00} from where they went down at {lying.LyingAt}: " +
                DescribeLyingBody(self)
            );
        }
    }

    /// <summary>
    /// How far the body of a player lying down goes from where it went down before the log says so.
    /// </summary>
    private const float LyingDriftLimit = 1f;

    /// <summary>
    /// What could be moving the body of a player lying down, for the log.
    /// </summary>
    private static string DescribeLyingBody(HeroController hero) {
        return $"at {hero.rb2d.position}, state {hero.hero_state}, recoiling {hero.cState.recoiling}, in a current " +
               $"{hero.cState.inConveyorZone}, on a belt {hero.cState.onConveyor}, sprinting {hero.cState.isSprinting}, " +
               $"dashing {hero.cState.dashing}, control taken {hero.controlReqlinquished}, parent " +
               $"{(hero.transform.parent == null ? "none" : hero.transform.parent.name)}";
    }

    /// <summary>
    /// The hook on the cold building up on the player, each frame.
    /// </summary>
    private Hook? _frostTickHook;

    /// <summary>
    /// Keeps the cold from building up on a player in the short while after a rescue, the way the game itself holds it
    /// while a player binds or is put back at a safe place: where it is cold it neither builds nor bites then, and
    /// where it is warm it goes down as before. The two seconds that took no health let it fill up all the same, so a
    /// player pulled up in freezing water froze again a moment after they ended (USER 10-25 "复活掉冰水里和死了貌似没什么
    /// 区别", "这两秒锁血也不导致任何积蓄条增加"). The cold and the salt of some waters (<see cref="OnTickSalt"/>) are what
    /// builds up on a player: maggots and poison are on or off.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The hero controller.</param>
    /// <param name="canTick">Whether the game lets the cold build up this frame.</param>
    private static void OnTickFrost(Action<HeroController, bool> orig, HeroController self, bool canTick) {
        orig(self, canTick && !_rescueHoldsBuildup);
    }

    /// <summary>
    /// The hook on the salt of a water building up on the player, each frame.
    /// </summary>
    private Hook? _saltTickHook;

    /// <summary>
    /// Keeps the salt of a water from building up on a player in the short while after a rescue, as the cold
    /// (<see cref="OnTickFrost"/>), and leaves it out for a player lying down, as the game leaves it out for one it has
    /// marked dead: full, it takes all of the health at once, and would go on doing so every frame of the wait.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The hero controller.</param>
    /// <param name="canTick">Whether the game lets the salt build up this frame.</param>
    private static void OnTickSalt(Action<HeroController, bool> orig, HeroController self, bool canTick) {
        if (!PlayerTargetRegistry.IsPlayerDown(self.gameObject)) {
            orig(self, canTick && !_rescueHoldsBuildup);
        }
    }

    /// <summary>
    /// Takes the salt off a player who goes down, with the shaking and the flashing of it, which would last for the
    /// whole wait: what the game does for a player out of such a water (HeroController.TickSaltEffect).
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private static void EndTheSalt(HeroController hero) {
        hero.ResetSaltEffect();
        hero.slightlySaltedCameraRumble.CancelShake();
        hero.slightlySaltedScreenRumble.CancelShake();
        hero.saltedCameraRumble.CancelShake();
        hero.saltedScreenRumble.CancelShake();
        hero.saltDeathAnticCameraRumble.CancelShake();
        hero.saltDeathAnticScreenRumble.CancelShake();
        hero.spriteFlash.CancelRepeatingFlash(hero.saltWaterFlash);
        hero.spriteFlash.CancelRepeatingFlash(hero.saltAnticFlash);
    }

    /// <summary>
    /// The hook on the player being hurt.
    /// </summary>
    private Hook? _takeDamageHook;

    /// <summary>
    /// The hook on a thing that hurt the player being told of it.
    /// </summary>
    private Hook? _hurtSourceHook;

    /// <summary>
    /// What hits the player in the hurt that the game deals with now, or null.
    /// </summary>
    private static GameObject? _hurtSource;

    /// <summary>
    /// What hit the player in the hurt that the game deals with now, as it was when the game told it of the hurt, or
    /// null (see <see cref="OnHurtSourceTold"/>).
    /// </summary>
    private static string? _hurtSourceText;

    /// <summary>
    /// How many hurts were kept off the player since they last went down, so that only the first of each wait is written
    /// down.
    /// </summary>
    private static int _hurtsKeptOffLyingPlayer;

    /// <summary>
    /// Keeps every hurt off a player lying down, the harm of the room included.
    ///
    /// Going down takes the player out of reach of hits (<see cref="GoDown"/>), but the harm of a room - steam, spikes,
    /// acid - goes through the invulnerability that is part of that (HeroController.TakeDamage), as it does for a player
    /// standing in it. A player lying in the steam of a vent got a death every time it puffed, and with each one the
    /// game put up the strike that shows the player being hit, with its sounds - on a body nobody can see. Each hurt
    /// that gets that far also hands control back to the player. Nothing can hurt a player who is already lying in
    /// their death, so the whole hurt is left out.
    /// </summary>
    private static void OnTakeDamage(
        Action<HeroController, GameObject, GlobalEnums.CollisionSide, int, GlobalEnums.HazardType,
            GlobalEnums.DamagePropertyFlags, bool> orig,
        HeroController self,
        GameObject go,
        GlobalEnums.CollisionSide damageSide,
        int damageAmount,
        GlobalEnums.HazardType hazardType,
        GlobalEnums.DamagePropertyFlags damagePropertyFlags,
        bool playWoundAudio
    ) {
        if (PlayerTargetRegistry.IsPlayerDown(self.gameObject)) {
            // How the room's harm reached a player whose hit box is switched off is known for one thing only: a spiked
            // cog caught them by the collider of the hit box, which was on again while they lay there (USER 10-17;
            // see CoopSave.SpikedCogs). What switched it on is not known, so the first one of each wait says what it
            // was and whether the collider was on
            if (_hurtsKeptOffLyingPlayer++ == 0) {
                var box = self.heroBox == null ? null : self.heroBox.box;
                Logger.Info(
                    $"Kept a hurt off the player lying down: {damageAmount} from '{(go == null ? "?" : go.name)}' " +
                    $"({hazardType}), with the hit box {(HeroBox.Inactive ? "off" : "ON")} and its collider " +
                    $"{(box == null ? "missing" : box.enabled ? "ON" : "off")}"
                );
            }

            return;
        }

        // Nor can a creature of a room that another game runs for a moment once things come from the server again
        // after a gap, where it comes back at once to where it has got to (KeepCreaturesOff)
        if (KeepsCreatureHurtOff(go, damageAmount, hazardType)) {
            return;
        }

        // What hits the player is written down as it was when the game told it of the hurt, if it did, since what it
        // does on that can take it away (OnHurtSourceTold), and as it is after the hurt otherwise
        var healthBefore = PlayerData.instance == null ? 0 : PlayerData.instance.health;
        var (lastSource, lastSourceText) = (_hurtSource, _hurtSourceText);
        (_hurtSource, _hurtSourceText) = (go, null);
        string? sourceText;
        try {
            orig(self, go, damageSide, damageAmount, hazardType, damagePropertyFlags, playWoundAudio);
        } finally {
            sourceText = _hurtSourceText;
            (_hurtSource, _hurtSourceText) = (lastSource, lastSourceText);
        }

        NoteHurt(self, go, damageAmount, hazardType, damagePropertyFlags, healthBefore, sourceText);
    }

    /// <summary>
    /// Describes what hit the player as the game tells it of the hurt, which it does once it deals the hurt, before
    /// what the thing does on it can take it away: a caltrop that hurt the player is put back into the pool at once,
    /// and was written down after as switched off with nothing to draw, which looked like thin air.
    /// </summary>
    private static void OnHurtSourceTold(Action<DamageHero> orig, DamageHero self) {
        var hero = HeroController.SilentInstance;
        if (_hurtSource != null && _hurtSourceText == null && self.gameObject == _hurtSource && hero != null) {
            _hurtSourceText = DescribeHurtSource(hero, _hurtSource);
        }

        // A part of a creature that every game runs by itself that hurts this game's player: what that sets off in the
        // creature is played in every game (see CoopSave.OwnHits)
        var hurting = _hurtingOwn;
        _hurtingOwn = self.gameObject == _hurtSource ? Entity.OwnCreatures.Owning(self.gameObject) : null;
        try {
            orig(self);
        } finally {
            _hurtingOwn = hurting;
        }
    }

    /// <summary>
    /// The hook on the sounds FSMs play, which a death is one of.
    /// </summary>
    private Hook? _deathSoundHook;

    /// <summary>
    /// Keeps the sounds of the game's own death quiet when it plays behind a dark screen for a player who already
    /// heard them while lying down (<see cref="_deathHeardFrame"/>). Both players going down made the one who went
    /// down first hear their death twice.
    /// </summary>
    private static void OnDeathSound(Action<AudioPlayerOneShotSingle> orig, AudioPlayerOneShotSingle self) {
        if (Time.frameCount - _deathHeardFrame <= 1 && self.Fsm?.Name == DeathAnimFsmName) {
            self.Finish();

            return;
        }

        orig(self);
    }

    /// <summary>
    /// The hook on the game asking whether a hurt is going to kill the player.
    /// </summary>
    private Hook? _willKillHook;

    /// <summary>
    /// Has a boss that takes the player off the screen in its grip let go of one whom the grip kills as of one who
    /// lives through it, where a death is lying down to be pulled up. It asks first whether its hurt is going to kill,
    /// which nothing else in the game asks, and then kills the player far off the screen, by a death of its own, and
    /// never lets go, as the fight of a game of one is over: the boss was gone for the teammate from then on. Let go
    /// of, the player has no health left, and dies of the hurt where the boss puts them down.
    /// </summary>
    private bool OnWillDamageCauseDeath(Func<HeroController, int, bool> orig, HeroController self, int damageAmount) {
        return orig(self, damageAmount) && GetCheckedMembers().Count == 0;
    }

    /// <summary>
    /// The hook on the damage that goes around the defences of the player.
    /// </summary>
    private Hook? _specialDamageHook;

    /// <summary>
    /// Keeps the damage that goes around the defences of the player - frost, and what the room marks them with - off
    /// a player lying down.
    ///
    /// Going down takes the player out of reach of hits (<see cref="GoDown"/>), but this damage does not ask about
    /// that: it goes straight to the health, and asks only whether the player is changing rooms
    /// (HeroController.DoSpecialDamage). The game keeps it off the dead by stopping what deals it - the frost stops
    /// building for a dead player - and a player lying down is not dead. So a player lying in the cold lost health they
    /// did not have, broke what they were carrying, and asked for a death again every time the frost came round, each
    /// of which showed the partner a death of theirs.
    ///
    /// What it takes from a player standing is written down (<see cref="NoteSpecialHurt"/>).
    /// </summary>
    private static void OnSpecialDamage(
        Action<HeroController, int, bool, string, bool, bool, bool, HeroController.DeathTypes> orig,
        HeroController self,
        int damageAmount,
        bool playEffects,
        string damageEvent,
        bool canDie,
        bool allowFracturedMaskBreak,
        bool justTakeHealth,
        HeroController.DeathTypes deathType
    ) {
        if (PlayerTargetRegistry.IsPlayerDown(self.gameObject)) {
            return;
        }

        var healthBefore = PlayerData.instance == null ? 0 : PlayerData.instance.health;
        orig(self, damageAmount, playEffects, damageEvent, canDie, allowFracturedMaskBreak, justTakeHealth, deathType);
        NoteSpecialHurt(self, damageAmount, damageEvent, deathType, healthBefore);
    }

    /// <summary>
    /// Keeps the world where it is for a death that another member lived through.
    ///
    /// A death is the game's main way of letting time pass: once the save is written and just before the player is
    /// taken to their bench, <c>GameManager.PlayerDead</c> calls this, and it moves characters on, rolls whether
    /// some of them are out, and ends what only lasts a few rooms. In a two-player save only every member going down
    /// counts as time passing - one of them waking at a bench while another is still out there has not made any time
    /// pass for the world they share. Being pulled back up never gets here at all. Leaving the game and the other
    /// callers are untouched.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The game manager.</param>
    private void OnTimePasses(Action<global::GameManager> orig, global::GameManager self) {
        // An arrival that the partner had first, which already let time pass for both (see CoopSave.Arrivals)
        if (IsArrivalReplay()) {
            Logger.Info("Not letting time pass again for an arrival that the partner had first");

            return;
        }

        if (_deathPassesNoTime) {
            _deathPassesNoTime = false;

            if (HeroController.instance is { } hero && hero.cState.dead) {
                Logger.Info("Not letting time pass for this death: a teammate is still standing");

                return;
            }
        }

        var playerData = PlayerData.instance;
        var farm = new GrubFarm(playerData);
        orig(self);

        // The grubs that time let grow here, which only the host's game grows (CoopSave.GrubFarm)
        FollowTheHostsFarm(self.profileID, playerData, farm);

        // A character that time let go here, while another member has not had what lets it yet (CoopSave.Departures)
        HoldDepartures("time passed");
    }

    /// <summary>
    /// The hook on the other way a player can die.
    /// </summary>
    private Hook? _hazardRespawnHook;

    /// <summary>
    /// The hook on the game moving its world on after a death.
    /// </summary>
    private Hook? _timePassesHook;

    /// <summary>
    /// Whether the death that is on its way to the bench is one another member lived through, so the world does not
    /// move on for it. Set when a player lying down is let go to the bench, and used up by the one call that moves the
    /// world on.
    /// </summary>
    private bool _deathPassesNoTime;

    /// <summary>
    /// Says when the room itself kills the player and puts them straight back.
    ///
    /// Only <c>HeroController.Die</c> is wrapped by this mod, and lava, spikes and falls do not go through it: they
    /// take their health, darken the screen and set the player down again at the room's own mark, all without ever
    /// calling it. To the player that is dying and coming back to life; in the log it was nothing at all, and a
    /// player saying they kept dying and reviving could not be matched to a single line. It changes nothing - the
    /// game does this by itself and should - it only stops being invisible.
    /// </summary>
    private Hook? WatchForTheRoomPuttingThePlayerBack() {
        try {
            var method = typeof(HeroController).GetMethod(
                "HazardRespawn",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );

            if (method == null) {
                Logger.Warn("Could not find how the room puts a player back, so those deaths stay unsaid");

                return null;
            }

            return new Hook(
                method,
                (Func<Func<HeroController, IEnumerator>, HeroController, IEnumerator>) OnRoomPutThePlayerBack
            );
        } catch (Exception e) {
            Logger.Error($"Could not watch for the room putting a player back:\n{e}");

            return null;
        }
    }

    /// <summary>
    /// Writes down a death the room dealt and undid by itself, and for a burn in the chase of a lava, puts the player
    /// back beside the partner (<see cref="OnBurn"/>).
    /// </summary>
    /// <param name="orig">The original call.</param>
    /// <param name="self">The hero controller.</param>
    private IEnumerator OnRoomPutThePlayerBack(Func<HeroController, IEnumerator> orig, HeroController self) {
        try {
            var playerData = PlayerData.instance;
            TakeBurnRedirect(playerData);
            Logger.Info(
                "The room itself killed the player and is putting them straight back: from " +
                $"{self.transform.position} to {(playerData == null ? "?" : playerData.hazardRespawnLocation.ToString())}, " +
                $"with {(playerData == null ? "?" : playerData.health.ToString())} health left"
            );
        } catch (Exception e) {
            Logger.Warn($"Could not write down the room putting the player back: {e.Message}");
        }

        return orig(self);
    }

    /// <summary>
    /// Keeps a death of the local player from being played out while another member can still pull them back up, and
    /// lays them down instead. A death that leaves nobody to pull the player up plays out untouched.
    /// </summary>
    /// <param name="death">The coroutine of the game that plays out the death.</param>
    /// <param name="nonLethal">Whether the death was non-lethal.</param>
    /// <param name="deathType">What the player died of, as the game tells its deaths apart.</param>
    private IEnumerator WrapDeath(IEnumerator death, bool nonLethal, HeroController.DeathTypes deathType) {
        // As the hurt itself said, before a memory is counted in: only a hurt that does not kill knocks the player out
        // (PendingRescue.KnockedOut)
        var knockedOut = nonLethal;

        // The game makes every death in a memory non-lethal itself, inside the death and so after this is asked
        // (HeroController.Die)
        nonLethal |= global::GameManager.instance != null && global::GameManager.instance.IsMemoryScene();

        // Before anything is decided about this death, including the deaths this mod then keeps its hands off. One
        // of those is a death that is not lethal, and from the player's chair a death that is not lethal is dying
        // and coming back to life by itself - which is exactly the thing that was reported and that no line in
        // either log could be matched to, because this used to sit below the return.
        SayWhatTheDeathFound(nonLethal, deathType);

        // A player lying down is not marked dead, so the game can ask for their death again: a hit that deals its
        // damage directly does so whenever the health is at nothing and the player is not dead
        // (HeroController.CheckDeathCatch). The death they are lying in is the only one there is, and it stays the
        // only one on the way from there to the bench, until the game's own death has marked them dead.
        if (HeroController.instance is { } hero && PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
            Logger.Info("Not playing out a death of a player who is already lying down");

            return Array.Empty<object>().GetEnumerator();
        }

        // Nor is a player the game has already marked dead laid down on their way to the bench. Damage that goes
        // around the defences of the player asks for a death without looking at that (HeroController.DoSpecialDamage),
        // and the game's own death answers it by itself.
        if (HeroController.instance is { cState.dead: true }) {
            return death;
        }

        _deathPassesNoTime = false;

        // A member who lies in their cocoon under a lava that has just started stands up with it in their own game,
        // which this game may not have looked at yet
        CountCocoonsUpUnderTheLava();

        // A death that is not lethal - losing a spar with a character, any death in a memory - is laid down like any
        // other. A fight is lost only once every player is down (USER 10-10: "比试就按照所有boss战的标准来"), and
        // until then the room must not hear of it: the character won the spar at the first knock-out and stood there
        // in its victory pose while the partner was still fighting it. The cocoon a player lies in is this mod's own,
        // so the cocoon that the game leaves out of such a death is no reason to wait for nothing. Once everyone is
        // down, each game plays its own death, which brings its player back where the game says, with nothing lost.
        if (!CanWaitForRescue()) {
            TellNobodyIsComing();

            return death;
        }

        // Before the player has gone down, so that anything still showing afterwards can be told apart from what the
        // room was already showing
        NoteWhatIsOnAroundThePlayer();

        return LieDown(death, deathType, knockedOut);
    }

    /// <summary>
    /// Writes down what the player was when this death reached them.
    /// </summary>
    /// <param name="nonLethal">Whether the death was non-lethal.</param>
    /// <param name="deathType">What the player died of, as the game tells its deaths apart.</param>
    private void SayWhatTheDeathFound(bool nonLethal, HeroController.DeathTypes deathType) {
        var hero = HeroController.instance;
        var playerData = PlayerData.instance;
        var since = _lastStoodBackUpTime > 0f
            ? $"{Time.unscaledTime - _lastStoodBackUpTime:0.00}s after standing up"
            : "having not been pulled up before";

        Logger.Info(
            $"A death reached the player {since}, with " +
            $"{(playerData == null ? "?" : playerData.health.ToString())}/" +
            $"{(playerData == null ? "?" : playerData.maxHealth.ToString())} health, " +
            $"by the room: {(hero == null ? "?" : hero.cState.hazardDeath.ToString())}, " +
            $"non-lethal: {nonLethal}, " +
            $"of: {deathType}, " +
            $"already dead: {(hero == null ? "?" : hero.cState.dead.ToString())}, " +
            $"at {(hero == null ? "?" : hero.transform.position.ToString())}"
        );
    }

    /// <summary>
    /// Tells the members who are lying in their cocoons that nobody is coming, because the player who was the last one
    /// left to open them has just died themselves.
    ///
    /// Everyone down means everyone to their bench - that is the rule - and this is the half of it that was missing.
    /// The death of the last player already goes straight to their bench, because a player whom nobody standing is
    /// left to pull up cannot wait themselves, but the others were never told and lay there until their wait ran out
    /// (it had a time limit then): watching an empty room, with the enemies that killed them all still swinging at the
    /// spot they fell on.
    /// While another member is still on their feet nobody is told anything, since they can still pull everyone up.
    /// </summary>
    private void TellNobodyIsComing() {
        try {
            if (!IsEveryoneElseDown()) {
                // Players who all die and are all left lying there is exactly what this exists to stop, so which of
                // these it was is worth a line
                Logger.Info(
                    "Not telling anybody that nobody is coming: " +
                    $"waiting members: {(_waitingMembers.Count == 0 ? "none" : string.Join(", ", _waitingMembers.Keys))}, " +
                    $"checked members: {(_checkedMembers.Count == 0 ? "none" : GetCheckedNames())}"
                );

                return;
            }

            Logger.Info($"Telling {GetCheckedNames()} that nobody is coming, because this player has died as well");

            SendToMembers(NobodyIsComing());

            // Their cocoons go now rather than when they answer: this player is on their way to a bench either way.
            // So are they, so their bodies are not stood up where they lay.
            RemoveRescueTargets(false);
            _waitingMembers.Clear();
        } catch (Exception e) {
            LogRescueError(e);
        }
    }

    /// <summary>
    /// The last member who could have pulled this player up died while this player was waiting, so the wait ends and
    /// this player goes to their bench as well.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    private void OnRescueLost(ClientPlayerData player) {
        if (_rescue is not { Outcome: RescueOutcome.Waiting } rescue || !_checkedMembers.Contains(player.Id)) {
            return;
        }

        // Their game saw nobody else on their feet, but this one may know of a member that theirs did not, like one
        // whose save it had not checked yet. With two players there is never anyone else.
        if (GetStandingMembers().Find(member => member.Id != player.Id) is { } standing) {
            Logger.Info($"{player.Username} died as well, but {standing.Username} is still standing, so the wait goes on");
            return;
        }

        EndWaitEveryoneDown(rescue, player.Username);

        // Said on as the death of this player plays out now as well, which is how the server knows that this game is
        // out of the room it died in too, as the game of the one who said it first is (ServerManager.MarkDiedForGood)
        Logger.Info($"Telling {GetCheckedNames()} that nobody is coming, because this player dies as well");
        SendToMembers(NobodyIsComing());
    }

    /// <summary>
    /// The word that nobody is coming, of the room the local player dies in: by the room and the count of the rooms
    /// this game came into, which the server takes it of only (ServerManager.OnCoopSaveUpdate).
    /// </summary>
    private static CoopSaveUpdate NobodyIsComing() {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RescueLost,
            Scene = SceneUtil.GetCurrentSceneName(),
            Sequence = ClientManager.RoomsEntered
        };
    }

    /// <summary>
    /// Ends the wait of the local player because the last member who could have pulled them up went down as well.
    /// </summary>
    /// <param name="rescue">The wait.</param>
    /// <param name="name">The name of the member who went down last.</param>
    private void EndWaitEveryoneDown(PendingRescue rescue, string name) {
        rescue.Outcome = RescueOutcome.Ended;
        rescue.EveryoneDown = true;
        Logger.Info($"{name} went down as well, so this wait is over and the game's own death plays out for everyone");

        // Knocked out in a spar, everyone down is the spar lost, which the game ends where it wakes a beaten player
        // rather than at a bench
        if (rescue.KnockedOut) {
            Chat(Lang.Pick(
                $"{name} went down as well, so the spar is lost.",
                $"{name} 也倒下了，这场切磋输了。"
            ));

            return;
        }

        Chat(
            _checkedMembers.Count <= 1
                ? Lang.Pick(
                    $"{name} died as well, so you are both going back to your bench.",
                    $"{name} 也死了，两个人一起回长椅。"
                )
                : Lang.Pick(
                    $"{name} died as well, so you are all going back to your benches.",
                    $"{name} 也死了，大家一起回长椅。"
                )
        );
    }

    /// <summary>
    /// Whether the local player can be pulled back up at all: the saves are checked with members who are here, and one
    /// of them is not lying dead themselves, since players who are all waiting for each other would wait forever.
    /// </summary>
    private bool CanWaitForRescue() {
        if (!_netClient.IsConnected || !IsInGame() || GetCurrentMarker() == null) {
            return false;
        }

        // Steel Soul keeps the game's own rule, whoever else is still standing: its one death is the end
        if (PlayerData.instance is { permadeathMode: not GlobalEnums.PermadeathModes.Off }) {
            return false;
        }

        // Every member dead means nobody is left to open a cocoon, so this one goes to the bench the way it always did
        return GetStandingMembers().Count > 0;
    }

    /// <summary>
    /// The members the saves were checked with who are on their feet as far as this game knows, wherever they are: not
    /// lying in a cocoon waiting to be pulled up.
    /// </summary>
    private List<ClientPlayerData> GetStandingMembers() {
        return GetCheckedMembers().FindAll(member => !_waitingMembers.ContainsKey(member.Id));
    }

    /// <summary>
    /// Whether every member the saves were checked with is lying in a cocoon waiting to be pulled up, which with the
    /// local player down as well is everyone down.
    /// </summary>
    private bool IsEveryoneElseDown() {
        var members = GetCheckedMembers();
        return members.Count > 0 && members.TrueForAll(member => _waitingMembers.ContainsKey(member.Id));
    }

    /// <summary>
    /// When the local player was last pulled back up, in unscaled seconds, or 0 if they never were.
    /// </summary>
    private float _lastStoodBackUpTime;

    /// <summary>
    /// Where the local player last stood on each ground, out of water, in the room that <see cref="_groundsScene"/>
    /// names, the latest last: where they stand up when they went down in the air or in water that harms them (see
    /// <see cref="WhereToStandUp"/>). Written every frame they stand on one (<see cref="NoteGroundStoodOn"/>). More
    /// than the latest, which can be gone by then: the floor over a pool fell away under the user as the fight in it
    /// began, and they stood up at the top of the room, 245 above where they went down, rather than where they came
    /// in to the fight (the user's log of 12-21, 21:26:53; USER "就算是最近的地面也应该是首领入口那个地方吧").
    /// </summary>
    private static readonly List<GroundStoodOn> GroundsStoodOn = [];

    /// <summary>
    /// The room that the <see cref="GroundsStoodOn"/> are in, or null before the local player stood on any.
    /// </summary>
    private static string? _groundsScene;

    /// <summary>
    /// A ground that the local player stood on (see <see cref="GroundsStoodOn"/>).
    /// </summary>
    /// <param name="Ground">The ground.</param>
    /// <param name="Place">Where they last stood on it.</param>
    /// <param name="Ship">The flying ship that it is on, by what the game makes the ship anew from, and where the ship
    /// was then, or null for any other ground. The place goes along with the ship, which goes up and down by up to 6
    /// (see GamePatcher.RoomTimed).</param>
    private readonly record struct GroundStoodOn(
        Collider2D Ground,
        Vector3 Place,
        (HazardRespawnRestore Ship, Vector3 At)? Ship
    );

    /// <summary>
    /// How far above the top of a water the feet of a player are put who stands up in it, so that they come into it
    /// from outside, as the game waits for: more than the 0.01 from which its physics takes two things for touching.
    /// </summary>
    private const float AboveWater = 0.1f;

    /// <summary>
    /// Lays the player down where they are instead of playing the death out, holds them there while the other members
    /// have a chance to open their cocoon, and then either puts them back on their feet or plays the game's own death
    /// after all, from its first step.
    /// </summary>
    /// <param name="death">The coroutine of the game that plays out the death, not started yet.</param>
    /// <param name="deathType">What the player died of, as the game tells its deaths apart.</param>
    /// <param name="knockedOut">Whether a spar knocked the player out (see PendingRescue.KnockedOut).</param>
    private IEnumerator LieDown(IEnumerator death, HeroController.DeathTypes deathType, bool knockedOut) {
        var hero = HeroController.instance;
        if (hero == null || !StartRescueWait(hero, knockedOut) || _rescue is not { } lying) {
            // Nothing is waiting, so the death plays out the way it always did
            while (death.MoveNext()) {
                yield return death.Current;
            }

            yield break;
        }

        try {
            GoDown(hero, lying, deathType);
        } catch (Exception e) {
            LogRescueError(e);
        }

        // The death is shown over the player the way the game shows it - it belongs to the game and it is worth
        // seeing - and the screen is given back as soon as it is over, so that the rest of the wait is spent looking at
        // the room, the cocoon and the line that explains what is happening rather than at nothing at all.
        MonoBehaviourUtil.Instance.StartCoroutine(BringScreenBackAfterDeath(lying));

        // A wait has no time limit: it lasts until the player is pulled up, everyone is down, or the player gives up
        // with the key. The three minutes it used to end after were never needed in play, where a player was either
        // pulled up or went to their bench with the key (the user, 2026-10-22: "基本都能要么被救起来，要么直接K/L3回
        // 椅子"). The key is listened to here rather than only frame by frame next door, because the update that runs
        // frame by frame sits behind early returns of its own: a marker that is gone for a moment is enough to stop
        // it. Going down has already switched the pause menu off, so there would be nothing left to do about it but
        // kill the game. This loop is the one thing that is certainly still running while the player lies there, so
        // the way out that must always work is in it.
        // Seeded with what the key is doing right now rather than with "not held". A player dies in the middle of
        // doing things, and a key that was already down when they died is not them asking to give up on being saved.
        var leaveHeld = _modSettings.Keybinds.CoopLeave.IsPressed;
        var padButtonWasDown = IsPadButtonDown(_modSettings.Keybinds.CoopLeave, out _);

        while (_rescue is { Outcome: RescueOutcome.Waiting } waiting) {
            waiting.HeldFrame = Time.frameCount;

            // The line lives here with the way out, for the same reason: this is the one thing that is certainly still
            // running while the player lies there. It used to live next door, behind those early returns, so a player
            // could be left staring at a cocoon with nothing on screen telling them anything.
            ShowTheWayOutOfTheWait(waiting);

            // Every press of the pad button is written down as it happens, whatever comes of it. A wait that ended
            // with no line in it could not be told apart from a player who never pressed anything, and a player who
            // pressed the way out and was not let out cannot tell us whether the press never reached the game or came
            // too early to count. The chat no longer takes it: the gamepad goes on playing while the chat is open,
            // and only the keyboard types into it (see ChatHeldKeys).
            var padButtonDown = IsPadButtonDown(_modSettings.Keybinds.CoopLeave, out var pad);
            if (padButtonDown && !padButtonWasDown) {
                var into = Time.unscaledTime - waiting.StartTime;
                Logger.Info(
                    $"The pad button that gives up on the wait went down on '{pad}' {into:0.0}s into it, " +
                    (into < LeaveKeyDeadTime ? "too early into the wait to count" : "with the keys of this mod listening")
                );
            }

            padButtonWasDown = padButtonDown;

            var leaveNow = _modSettings.Keybinds.CoopLeave.IsPressed;
            if (leaveNow && !leaveHeld && Time.unscaledTime - waiting.StartTime >= LeaveKeyDeadTime) {
                Logger.Info("Gave up waiting to be pulled back up, so the game's own death plays out");
                waiting.Outcome = RescueOutcome.Ended;

                break;
            }

            leaveHeld = leaveNow;

            yield return null;
        }

        // Said here because this is the one place that knows which of the ways out of a wait was taken, and a player
        // left standing in neither their own body nor at their bench has no way of telling us which it was
        Logger.Info(
            $"The wait to be pulled back up is over as '{lying.Outcome}', with the screen back: {lying.ScreenBack}"
        );

        // No longer down before being put back on their feet, since giving the body back asks whether anything still
        // holds it (IsHeroTakenByGame)
        if (lying.Outcome == RescueOutcome.Rescued) {
            EndRescueWait(true);

            if (TryRevive(HeroController.instance, lying)) {
                yield break;
            }

            // Members who all went down while this player was being stood up wait for them, and this player is going
            // to their bench after all: everyone down, everyone to their bench
            if (IsEveryoneElseDown()) {
                lying.EveryoneDown = true;
                TellNobodyIsComing();
            }
        }

        // Time only passes when every member is down. A member who is still connected and did not go down as well
        // lived through this death, whether this player gave up or could not be stood back up
        _deathPassesNoTime = !lying.EveryoneDown && GetCheckedMembers().Count > 0;
        Logger.Info(
            "Letting the game's own death take the player where it brings them back, " +
            (_deathPassesNoTime ? "without time passing: a teammate is still standing" : "with time passing")
        );

        // The player has already watched their death once, so the game's own is played behind a dark screen rather
        // than shown to them a second time. The bench is reached with the screen dark anyway: the game fades back in
        // only once the player is standing there.
        if (lying.Effect != null) {
            UnityEngine.Object.Destroy(lying.Effect);
        }

        ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), Color.black, RescueFadeTime);

        // Still down while the screen goes dark, and marked as held all the way, so that nothing in between takes the
        // player for someone on their feet: a second death would be laid down on top of this one, a member going
        // down now would be told this player is coming for them, and what only moves a player who is standing - back
        // to the door of a fight, over to a delivery - would move one on their way to a death
        for (var faded = 0f; faded < RescueFadeTime; faded += Time.deltaTime) {
            lying.HeldFrame = Time.frameCount;

            yield return null;
        }

        // The one thing of lying down that the way to the bench does not undo by itself: it gives control and the
        // animation back when the bench room is ready (GameManager.OnNextLevelReady), but knows nothing of this
        if (HeroController.instance is { } dying) {
            dying.RemoveInvulnerabilitySource(RescueInvulnerability);
        }

        // Either the player gave up, or putting them back on their feet did not work, and a player left lying there
        // would be far worse than the bench they expected in the first place. From its first step, which is where the
        // player was headed before the others could do anything about it: it finds them lying where they went down,
        // so what it writes down of the cocoon and the money in it is written about that place, and it tells the room
        // of the death itself. Its sounds were heard once already, while the player went down (OnDeathSound).
        _deathHeardFrame = Time.frameCount;
        var more = death.MoveNext();

        // That first step has marked the player dead, which is where lying down ends
        EndRescueWait(false);

        if (!more) {
            yield break;
        }

        yield return death.Current;

        while (death.MoveNext()) {
            yield return death.Current;
        }
    }

    /// <summary>
    /// Takes the player down where they are, as the first step of the game's own death does (HeroController.Die),
    /// without the part that makes it a death: they are not marked dead, nothing is told of it, and their money and
    /// silk stay with them. Nothing in the room acts on a death that never happened - a boss can still fall to the
    /// others, the money on the floor can still be picked up, the dark over hidden places still follows the player -
    /// and nothing has to be put back when they stand up. The game's own death does all of it if it comes to that.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="rescue">The wait the player goes down for.</param>
    /// <param name="deathType">What the player died of, as the game tells its deaths apart.</param>
    private static void GoDown(HeroController hero, PendingRescue rescue, HeroController.DeathTypes deathType) {
        if (hero.hazardRespawnRoutine != null) {
            hero.StopCoroutine(hero.hazardRespawnRoutine);
            hero.hazardRespawnRoutine = null;
        }

        hero.ResetSilkRegen();
        hero.audioCtrl.StopSound(GlobalEnums.HeroSounds.FOOTSTEPS_WALK, true);
        hero.audioCtrl.StopSound(GlobalEnums.HeroSounds.FOOTSTEPS_RUN, true);

        // Whatever the player was in the middle of - a swing, a skill, a tool - stops, as it does for a death. Before
        // control is taken, since some of what stops hands control back as it goes. So does the hold of a creature
        // that killed them in it, which only the room that a death loads would end.
        EndTheHoldOfTheLocalPlayer();
        EndTheSwim(hero);
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel, null);
        hero.RelinquishControl();
        hero.StopAnimationControl();
        PlayerData.instance.disablePause = true;

        hero.StopTilemapTest();

        // Off whatever carries the player along, the game's own way: a belt, and a current, which moves the body itself
        // rather than its speed and so goes on past anything that only stops the speed (HeroController.FixedUpdate),
        // even for a body the game marked dead
        rescue.LyingAt = hero.rb2d.position;
        rescue.Current = hero.cState.inConveyorZone ? hero.conveyorSpeed : null;
        hero.ConveyorReset();
        hero.rb2d.linearVelocity = Vector2.zero;
        hero.CancelRecoilHorizontal();
        hero.AffectedByGravity(false);
        hero.cState.falling = false;
        hero.rb2d.bodyType = RigidbodyType2D.Kinematic;
        hero.ResetMotion(true);
        hero.ResetHardLandingTimer();

        // Out of reach of anything that hurts. The layer stays as it is, unlike in a death, so that nothing the player
        // is standing in sees them leave: the camera stays where it was held, and the dark over a hidden place stays
        // off while they lie inside it.
        HeroBox.Inactive = true;
        hero.heroBox.HeroBoxOff();
        hero.AddInvulnerabilitySource(RescueInvulnerability);
        hero.renderer.enabled = false;
        _hurtsKeptOffLyingPlayer = 0;
        _cogTouchesOfLyingPlayer = 0;
        CountSilkWhileLyingAfresh();

        if (hero.vibrationCtrl != null) {
            hero.vibrationCtrl.PlayHeroDeath();
        }

        EndTheSalt(hero);
        rescue.Effect = ShowTheDeath(hero, deathType, rescue.KnockedOut);

        if (rescue.KnockedOut) {
            MoveKnockedOutBody(hero, rescue);
        }
    }

    /// <summary>
    /// Ends the hold of a creature on the local player as they go down in it, the way the room that the game loads
    /// after a death ends it (the hold's LEVEL LOADED), and takes back the invulnerability that the hold gave them, as
    /// the game's own release does. A creature that kills the player it holds - the one that chews them in its mouth -
    /// never lets go of them: the game counts on the room being loaded again. A player lying in their cocoon gets no
    /// such load: pulled up, they would still be held, hidden every frame and out of reach of every blow until they
    /// left the room, and the creature, letting go of them as its catch ends, would show their character in its mouth
    /// while they lie.
    /// </summary>
    private static void EndTheHoldOfTheLocalPlayer() {
        if (HoldOfTheLocalPlayer() is not { } hold) {
            return;
        }

        Logger.Info("Ending the hold of a creature on the local player, who goes down in it");
        hold.SendEvent("LEVEL LOADED");
        PlayerData.instance.isInvincible = false;
    }

    /// <summary>
    /// Takes the local player out of the water as they go down in it, for good. The game has a swimmer who was struck
    /// swim again half a second later (HeroWaterController.Update), and a swimmer moves whatever holds them otherwise:
    /// with their left and right, their dash and their jump, which would take a player away from where they lie.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private static void EndTheSwim(HeroController hero) {
        var water = hero.WaterCtrl;
        water.ExitWaterRegionIfInside();
        water.monitorTimer = 0f;
        water.recoilCheck = false;
    }

    /// <summary>
    /// The FSM of the local player's character that keeps them in the hold of a creature, if it holds them now.
    /// </summary>
    private static PlayMakerFSM? HoldOfTheLocalPlayer() {
        var hero = HeroController.instance;
        if (hero == null) {
            return null;
        }

        foreach (var fsm in hero.GetComponents<PlayMakerFSM>()) {
            if (fsm.FsmName == "Roar and Wound States") {
                return fsm.ActiveStateName == "Hero Grab" ? fsm : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Puts the body of a player whom a spar knocked out where they lie and stand up, once the knock-out is shown from
    /// where they were struck. Their body is what the members see and come up to, here and in their games, so it is
    /// where the members pull them up from the start, rather than in the air where a knock-out in a jump left it.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="rescue">The wait the player lies in.</param>
    private static void MoveKnockedOutBody(HeroController hero, PendingRescue rescue) {
        var place = new Vector3(rescue.Position.x, rescue.Position.y, hero.transform.position.z);
        if (place == hero.transform.position) {
            return;
        }

        hero.transform.position = place;
        hero.rb2d.position = rescue.Position;
        rescue.LyingAt = rescue.Position;

        // Off the spot they went down on, and so out of the current they went down in, which standing up would put
        // back on them where none is (TryRevive)
        rescue.Current = null;
    }

    /// <summary>
    /// Shows the game's own death over the player going down: a copy of what the game puts up for it, placed and
    /// dressed the way the game does it (HeroController.Die), with the actions that tell the room about a death and
    /// the one that rids the player of what they carry switched off. Everything else plays as it always does - the
    /// fall, the sound, the shake, the music going quiet and the screen going black - and the screen is given back
    /// when it is over (<see cref="BringScreenBackAfterDeath"/>).
    ///
    /// A copy of its own rather than one out of the game's pool, because the pool would hand the same object to the
    /// game's own death later on, and that one must not come with its announcements switched off.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="deathType">What the player died of, as the game tells its deaths apart.</param>
    /// <param name="knockedOut">Whether a spar knocked the player out, which the game shows as a knock-out of its own:
    /// thrown off their feet and the screen wiped black, without the threads and the cocoon of a death.</param>
    /// <returns>The copy, which takes itself away once it has played out.</returns>
    private static GameObject ShowTheDeath(
        HeroController hero,
        HeroController.DeathTypes deathType,
        bool knockedOut
    ) {
        var prefab = hero.GetHeroDeathPrefab(knockedOut, false, deathType);
        var effect = UnityEngine.Object.Instantiate(prefab, hero.transform.position, prefab.transform.rotation);
        effect.transform.localScale = Vector3.Scale(hero.transform.localScale, prefab.transform.localScale);
        effect.SetActive(true);

        // Switched on first, so that its FSMs are set up, but before they start, which is not until the next frame
        foreach (var fsm in effect.GetComponentsInChildren<PlayMakerFSM>(true)) {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action is SendEventToRegister or SendEventToRegisterDelay or SetHeroMaggoted) {
                        action.Enabled = false;
                    }
                }
            }
        }

        var animator = effect.GetComponent<tk2dSpriteAnimator>();
        if (animator != null) {
            animator.Library = hero.animCtrl.animator.Library;
        }

        return effect;
    }

    /// <summary>
    /// Where the cocoon of the player lying here lies: the room, and the place in it.
    ///
    /// Where the first step of the game's own death would leave it (HeroController.Die), without writing it down, since
    /// the player lying here has not died: a room can send the cocoon somewhere of its choosing, and otherwise it goes
    /// to the nearest of the places the room keeps for one. In a room that keeps none the game leaves it where the
    /// player is, which hung it in the air over a player who went down there; it lies where they stand up instead
    /// (USER 11-02, 茧悬在空中). The player lies in the room they went down in, as the user had it ("实际上人还在那个位置"):
    /// a room that sends the cocoon to another room, as the arena of the centipede sends it back to where its ride
    /// began, sent the one of a player lying there out of the room, so that nobody there had a cocoon to break, and the
    /// body of the player stood on in the death on the screens of the others (USER 11-29 "我看不到我朋友死哪了，只能看到
    /// 她一直在要死的样子"); the game's own death still sends its cocoon there. Nor to a place that the gates of an arena
    /// shut off from where the player stands up: the one place of the arena of the 15th fight of /2 is outside its
    /// gate, where neither player saw the cocoon nor could reach it (USER 11-29 "第15波的场地死了没有出现茧"). Nor to a
    /// place off the screen of where they went down: a room of several floors keeps the places of each floor for a
    /// player who came in on it, which it knows from the way that they went through it, and a player brought into an
    /// arena by a debug trip never went that way, so that their cocoon lay a floor above the battle (USER 12-01
    /// "第17个遭遇战会找不到队友的茧"). One in sight of where they stand up is as near as that: over the sea between two
    /// ships, where a player went down, the place that the ship they leapt from keeps was out of sight, and their
    /// cocoon, which hangs by a thread from a ship there, hung from nothing over its deck (the user's log of 12-12,
    /// 20:35:41; USER "联机要不然也吊在丝上？"). Nor is one too far that is nearer to where they went down than where they
    /// stand up: a player struck down twelve seconds into a glide had the room's place just off the screen, 9 to the
    /// right and 12 up, and their cocoon lay on the ledge that they had leapt from, 82 to the left and 60 up, where
    /// neither of the two looked for it (the user's log of 12-21, 20:50:30; USER "不能看距离吗，如果游戏放的位置更近就放游戏给的
    /// 位置").
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <returns>The room, the place in it, and which of the places that the room keeps it is, or empty for none of
    /// them.</returns>
    private static (string Scene, Vector2 Position, Guid HungAt) WhereTheCocoonLies(HeroController hero) {
        var scene = hero.gm.GetSceneNameString();
        var proxy = HeroCorpseMarkerProxy.Instance;
        if (proxy != null && proxy.TargetSceneName == scene) {
            return (scene, proxy.TargetScenePos, Guid.Empty);
        }

        var marker = HeroCorpseMarker.GetClosest(hero.transform.position);
        var place = (Vector2) WhereToStandUp(hero).Place;
        if (marker == null) {
            return (scene, place, Guid.Empty);
        }

        var away = marker.Position - (Vector2) hero.transform.position;
        var standsUpAway = Vector2.Distance(place, hero.transform.position);
        // The game works the size of the view out only as something asks for it, which nothing does in most rooms, and
        // every place was out of sight there
        CameraInfoCache.UpdateCache();
        var near = IsInView(away) || IsInView(marker.Position - place) || away.magnitude < standsUpAway;
        var reached = near && !IsShutOffByArena(place, marker.Position);
        Logger.Info(
            $"The room keeps {marker.Position} for the cocoon, {away.x:F1}, {away.y:F1} from where the player went " +
            $"down, who stands up {standsUpAway:F1} from there, " +
            (reached ? "where it goes" : $"which is {(near ? "shut off by an arena" : "out of sight and further")}: " +
            $"it goes to {place}, where they stand up")
        );
        return reached ? (scene, marker.Position, marker.Guid) : (scene, place, Guid.Empty);
    }

    /// <summary>
    /// Whether what is this far from the middle of the view is in it, by its size as last worked out.
    /// </summary>
    private static bool IsInView(Vector2 away) =>
        Mathf.Abs(away.x) <= CameraInfoCache.HalfWidth && Mathf.Abs(away.y) <= CameraInfoCache.HalfHeight;

    /// <summary>
    /// Whether a shut gate of an arena, or another wall of it, stands between two places.
    /// </summary>
    private static bool IsShutOffByArena(Vector2 from, Vector2 to) {
        var hits = new List<RaycastHit2D>();
        Physics2D.Linecast(from, to, new ContactFilter2D().NoFilter(), hits);
        return hits.Any(
            hit => IsGroundForThePlayer(hit.collider) && hit.collider.GetComponentInParent<BattleScene>() != null
        );
    }

    /// <summary>
    /// Starts waiting to be pulled back up, and tells the members where the cocoon is so their games can show it.
    /// </summary>
    /// <returns>Whether a wait was started.</returns>
    /// <param name="hero">The hero controller.</param>
    /// <param name="knockedOut">Whether a spar knocked the player out (see PendingRescue.KnockedOut).</param>
    private bool StartRescueWait(HeroController hero, bool knockedOut) {
        if (GetCheckedMembers().Count == 0) {
            return false;
        }

        // Where the cocoon lies, decided here so that every game points at the same spot. A player knocked out lies
        // where they stand up, on the ground, with no cocoon for the room to send anywhere.
        var (scene, position, hungAt) = knockedOut
            ? (hero.gm.GetSceneNameString(), (Vector2) WhereToStandUp(hero).Place, Guid.Empty)
            : WhereTheCocoonLies(hero);
        if (string.IsNullOrEmpty(scene)) {
            return false;
        }

        // In the chase of a lava nobody can come back for a cocoon: the lava is already over where the player fell.
        // They stand up beside a member on their feet in the chase instead, the way a game made for more than one
        // brings a player back.
        var chase = IsChaseWithMembers();

        var gameManager = global::GameManager.instance;
        _rescue = new PendingRescue(scene, position) {
            // Taken now, before the death shown over the player has played any of itself out, so it is the music of
            // the room rather than the music of the death
            Music = gameManager == null ? null : gameManager.AudioManager.CurrentMusicCue,
            Key = ++_lastRescueKey,
            Chase = chase,
            KnockedOut = knockedOut && !chase
        };

        // Whether the player went down under the curse, which their cocoon shows here and in the games of the members,
        // and whether they were knocked out, which leaves them lying in the open there instead
        var cursed = hero.playerData.IsAnyCursed;
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RescueOffer,
            Scene = scene,
            ObjectPath = hungAt == Guid.Empty ? "" : hungAt.ToString(),
            Values = [position.x, position.y, chase ? 1f : 0f, cursed ? 1f : 0f, _rescue.KnockedOut ? 1f : 0f],
            Key = _rescue.Key
        });
        SayTheLocalPlayerIsDown(true);

        var standing = JoinNames(GetStandingMembers().Select(member => member.Username));
        if (chase) {
            Logger.Info($"Died in the chase of the lava in '{scene}', so standing up beside one of {standing} soon");

            return true;
        }

        if (_rescue.KnockedOut) {
            Logger.Info($"Knocked out in '{scene}', so lying at {position} until {standing} pulls them up");

            return true;
        }

        // Shown to the player themselves as well, not only to the ones who can open it. Watching the room you died in
        // with nothing where you fell reads as the game having lost you, rather than as you lying there waiting. A
        // player knocked out has their own body lying there for that (LieKnockedOut).
        _rescueOwnCocoon = SpawnRescueCocoon(position, hungAt, null, cursed);

        Logger.Info($"Waiting for {standing} to open the cocoon in '{scene}', at {position}");

        return true;
    }

    /// <summary>
    /// Takes away the cocoon the local player was shown of their own.
    /// </summary>
    private void RemoveOwnCocoon() {
        if (_rescueOwnCocoon != null) {
            UnityEngine.Object.Destroy(_rescueOwnCocoon);
        }

        _rescueOwnCocoon = null;
    }

    /// <summary>
    /// Says whether the local player is lying in a cocoon rather than standing.
    ///
    /// A death this mod holds never reloads the room, so the hero goes on existing where it fell for as long as the
    /// player lies there - and the enemies in the room, which were never told any different, went on attacking that
    /// spot. Tied to the wait rather than to the cocoon: the player is down from the moment they go down until they are
    /// back on their feet or the game's own death has marked them dead, and the cocoon can go before that.
    /// </summary>
    /// <param name="down">Whether the local player is down.</param>
    private static void SayTheLocalPlayerIsDown(bool down) {
        var hero = HeroController.instance;
        if (hero == null) {
            return;
        }

        PlayerTargetRegistry.SetPlayerDown(hero.gameObject, down);

        if (down) {
            GamePatcher.ForgetPlayerAsTarget(hero.gameObject);
        }
    }

    /// <summary>
    /// Ends the fight of a boss that fell, asked when the boss goes into the end that each game plays for its own
    /// player (OwnCreatures.BeginsEachGamePart), and for any boss once its save has it beaten. Its checkpoint ends: the
    /// boss counts as beaten only once the local player has bound it, and a member dropping out in the middle of that
    /// took them back to the door with the boss still holding them. And the local player is stood up if they lie in
    /// their cocoon, as at the blow that killed the boss (see <see cref="StandUpAsABossDies"/>).
    /// </summary>
    private void EndFightOfFallenBoss() {
        if (GetCurrentMarker() is { BossScene: { } bossScene } marker && bossScene == SceneUtil.GetCurrentSceneName()) {
            Logger.Info($"The boss in '{bossScene}' fell, so its checkpoint ends");
            ClearCheckpoint(marker);
        }

        StandUpAsTheFightEnds("The boss fell");
    }

    /// <summary>
    /// Stands the local player up where they lie, at once, as a boss dies in their room, at the blow that kills it:
    /// the fight is over, and nobody waits in a cocoon for it (USER 09-28 "下次遇到这种场景直接让她退出假死", and 11-05
    /// "如果她躺在茧里我打死boss，她应该立刻被释放出来"). What comes after a boss is for every player, and a game whose
    /// player still lay there had them miss it: they neither bound the boss nor followed the others into the memory it
    /// sends them to, and found its room shut when they came back, and an end that takes the character (see
    /// BossRoomCoop.Endings) took it lying there. Each game stands up its own player, as the boss dies there, of a blow
    /// or as told (see OnOwnCreatureDie).
    /// </summary>
    private void StandUpAsABossDies(HealthManager creature) {
        if (_rescue is { Outcome: RescueOutcome.Waiting } && EnemyHealthBars.IsBoss(creature)) {
            StandUpAsTheFightEnds($"The boss '{creature.name}' died");
        }
    }

    /// <summary>
    /// Stands the local player up where they lie, if they lie in their cocoon, as the fight of a boss ends.
    /// </summary>
    /// <param name="what">What ended it, for the log.</param>
    private void StandUpAsTheFightEnds(string what) {
        if (_rescue is { Outcome: RescueOutcome.Waiting } rescue) {
            Logger.Info($"{what} while the local player lay waiting to be pulled up, so they get up");
            rescue.StandUpNote = FightOverNote;
            rescue.Outcome = RescueOutcome.Rescued;
        }
    }

    /// <summary>
    /// The things of rooms that a shared blow breaks in every game and that take whoever is in the room along as they
    /// break, wherever they are in it, by the object, its state machine and the state that does: the window that the
    /// way out of the sinking ship goes through loads the next room, and the blast of its engine throws the player
    /// about and lays them down at the start of that way.
    /// </summary>
    private static readonly HashSet<(string Object, string Fsm, string State)> TakesEveryoneAlong = [
        ("Bay Galleon Break Window", "Control", "Break"),
        ("Bay_break_engine", "Control", "Destroy")
    ];

    /// <summary>
    /// Stands the local player up where they lie, at once, if they lie in their cocoon as a thing of their room takes
    /// everyone along (see <see cref="TakesEveryoneAlong"/>), as at the end of a boss that takes the character (see
    /// <see cref="StandUpAsABossDies"/>): taken along lying there, they would get their body and control back on the
    /// way while still lying down for everyone.
    /// </summary>
    private void StandUpAsTheRoomTakesThemAlong(
        HutongGames.PlayMaker.Fsm fsm,
        HutongGames.PlayMaker.FsmState toState
    ) {
        if (_rescue is not { Outcome: RescueOutcome.Waiting } rescue || fsm.GameObject == null ||
            !TakesEveryoneAlong.Contains((fsm.GameObject.name, fsm.Name, toState.Name))) {
            return;
        }

        Logger.Info($"'{fsm.GameObject.name}' takes everyone along while the local player lay waiting, so they get up");
        rescue.StandUpNote = Lang.Pick(
            "Your teammate opened the way on. You are back on your feet.", "队友把路打通了，你站起来了。"
        );
        rescue.Outcome = RescueOutcome.Rescued;
    }

    /// <summary>
    /// What a player who lay waiting is told as the end of a fight stands them up.
    /// </summary>
    private static string FightOverNote => Lang.Pick(
        "The fight is over. You are back on your feet.", "战斗结束了，你站起来了。"
    );

    /// <summary>
    /// Stops waiting to be pulled back up, so the player is no longer down, and tells the members so that the cocoon
    /// stops being shown to them.
    /// </summary>
    /// <param name="onFeet">Whether the player is on their feet again here, rather than on their way to their bench,
    /// which takes the game a few seconds: they were shown standing in the open where they had died for as long (USER
    /// 12-12 "我朋友死了之后点回椅子，我这边她人直接在死的原地露出来了").</param>
    private void EndRescueWait(bool onFeet) {
        // Marked as over on the way out, not just dropped. What is watching the death play out so it can give the
        // screen back holds on to this and asks it whether the wait is still on before it touches anything, and one
        // way out of a wait - the room being loaded again underneath it - ends it from here without going anywhere
        // near the outcome.
        if (_rescue is { Outcome: RescueOutcome.Waiting } waiting) {
            waiting.Outcome = RescueOutcome.Ended;
        }

        _rescue = null;
        RemoveOwnCocoon();
        SayTheLocalPlayerIsDown(false);
        _uiManager.CoopPrompt.Hide();

        if (GetCheckedMembers().Count > 0) {
            SendToMembers(new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.RescueEnd,
                Part = (ushort) (onFeet ? 1 : 0),
                Scene = SceneUtil.GetCurrentSceneName(),
                Sequence = ClientManager.RoomsEntered
            });
        }
    }

    /// <summary>
    /// The name of the FSM on the hero that holds the dark plates around them.
    /// </summary>
    private const string DarknessFsmName = "Darkness Control";

    /// <summary>
    /// The state a death puts that FSM into, which has no way out of its own.
    /// </summary>
    private const string DarknessDeathStateName = "Death";

    /// <summary>
    /// What that FSM is waiting to hear before it opens the plates again.
    /// </summary>
    private const string DarknessOpenEvent = "HERO RESPAWNED";

    /// <summary>
    /// Opens the dark plates a death closed around the player.
    ///
    /// The hero carries the vignette of the game on them: two plates larger than the screen with the player's own
    /// place cut out of the middle, which is how a dark room is drawn. A death draws them closed, and the state it
    /// does that in is a dead end - it has no transition of its own at all, and the only ways out of it are events
    /// the game sends while respawning. A player lying down never respawns, so the plates stayed closed for the whole
    /// wait, over a screen this mod had just deliberately given back: a dark cloud around a player who could otherwise
    /// see the room, their cocoon and their teammates coming.
    ///
    /// The event sent is the one whose state grows the plates back to the size the room itself asked for, so a dark
    /// room stays as dark as it was rather than being thrown open by a death.
    /// </summary>
    /// <remarks>
    /// Sent to that one FSM rather than announced to everything that listens for it: this is undoing one piece of a
    /// death that is still being waited out, not declaring the player alive.
    /// </remarks>
    private static void OpenTheDarknessAroundTheHero() {
        var hero = HeroController.instance;
        if (hero == null) {
            return;
        }

        PlayMakerFSM? darkness = null;
        foreach (var fsm in hero.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm.FsmName == DarknessFsmName) {
                darkness = fsm;

                break;
            }
        }

        if (darkness == null) {
            Logger.Info("The hero has no plates to draw the dark with, so the death left none of them closed");

            return;
        }

        // Said either way, because the whole difficulty of a thing left on the screen is telling what it was:
        // silence here would only mean the next report is another guess.
        var state = darkness.ActiveStateName;
        if (state != DarknessDeathStateName) {
            Logger.Info($"The dark plates around the player were in '{state}', so the death left them open");

            return;
        }

        darkness.SendEvent(DarknessOpenEvent);
        Logger.Info($"Opened the dark plates the death closed around the player; they are now in '{darkness.ActiveStateName}'");
    }

    /// <summary>
    /// How many leftovers are worth naming before the line stops being readable.
    /// </summary>
    private const int MostLeftoversWorthNaming = 25;

    /// <summary>
    /// Everything around the player that was already switched on when the death began.
    /// </summary>
    private static HashSet<GameObject>? _whatWasOnBeforeTheDeath;

    /// <summary>
    /// The two things a death draws on: the player, who carries their own effects around with them, and the cameras,
    /// which carry the screen's.
    /// </summary>
    private static IEnumerable<GameObject> WhereADeathDraws() {
        var hero = HeroController.instance;
        if (hero != null) {
            yield return hero.gameObject;
        }

        var cameras = GameCameras.instance;
        if (cameras != null) {
            yield return cameras.gameObject;
        }
    }

    /// <summary>
    /// Everything switched on around the player at this moment.
    /// </summary>
    private static HashSet<GameObject> WhatIsOnAroundThePlayer() {
        var on = new HashSet<GameObject>();

        foreach (var root in WhereADeathDraws()) {
            foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
                if (child.gameObject.activeInHierarchy) {
                    on.Add(child.gameObject);
                }
            }
        }

        return on;
    }

    /// <summary>
    /// Writes down what was switched on around the player before the death began playing.
    ///
    /// A death is a sequence that switches things on at its start and off again at its end, and a player pulled up
    /// early never sees its end. Which things those are cannot be guessed from a report that says only how many were
    /// dealt with, so the only honest way to name one is to know what was there beforehand.
    /// </summary>
    private static void NoteWhatIsOnAroundThePlayer() {
        _whatWasOnBeforeTheDeath = WhatIsOnAroundThePlayer();
    }

    /// <summary>
    /// Names whatever the death switched on around the player and is still drawing.
    /// </summary>
    /// <param name="when">Which moment this is being asked at, for the log to say.</param>
    private static void SayWhatTheDeathLeftSwitchedOn(string when) {
        if (_whatWasOnBeforeTheDeath == null) {
            return;
        }

        var left = new List<string>();
        foreach (var thing in WhatIsOnAroundThePlayer()) {
            if (_whatWasOnBeforeTheDeath.Contains(thing)) {
                continue;
            }

            // Only what actually puts something on the screen: a death switches plenty of bookkeeping on as
            // well, and a list nobody can read through is the same as no list at all.
            var drawn = thing.GetComponent<Renderer>();
            if (drawn == null || !drawn.enabled) {
                continue;
            }

            left.Add(ScenePath.Get(thing.transform));
        }

        if (left.Count == 0) {
            Logger.Debug($"The death left nothing of its own drawing around the player, {when}");

            return;
        }

        left.Sort(StringComparer.Ordinal);

        Logger.Debug(
            $"The death switched these on around the player and they are still drawing, {when} " +
            $"({left.Count}): " +
            string.Join(", ", left.Count > MostLeftoversWorthNaming ? left.GetRange(0, MostLeftoversWorthNaming) : left)
        );
    }

    /// <summary>
    /// The name of the one state of that FSM in which the screen is not being shaken at all.
    /// </summary>
    private const string RestingStateName = "Normal";

    /// <summary>
    /// The event that ends a shake which runs for a set time rather than until it is told to stop.
    /// </summary>
    private const string DoneShakingEvent = "DoneShaking";

    /// <summary>
    /// What the camera is waiting to hear before it stops shaking the screen.
    /// </summary>
    private const string StopShakingEvent = "StopRumble";

    /// <summary>
    /// The state the camera sits in when the screen has been told to hold still.
    /// </summary>
    private const string HoldingStillStateName = "CancelAllShake";

    /// <summary>
    /// What the camera is waiting to hear before it will shake the screen again.
    /// </summary>
    private const string ResumeShakingEvent = "RESUME SHAKE";

    /// <summary>
    /// Stops the screen shaking when the death left it shaking with nothing coming to stop it.
    ///
    /// The camera tells the two kinds of shake apart by how they end. The short ones count themselves out and stop.
    /// The long ones - the ground going, the deep rumble under a death - do not: they run until something sends the
    /// event that ends them, and the thing that sends it is further along the death than a player pulled up early
    /// ever sees. So the screen was still shaking after the player was back on their feet, and would have gone on
    /// shaking until they left the room.
    ///
    /// The other way round is covered as well, because it has the same shape: a screen told to hold still is waiting
    /// on an event too, and being pulled up should not cost the player every shake for the rest of the room.
    /// </summary>
    /// <remarks>
    /// The states that rumble leave only on <see cref="StopShakingEvent"/>, the ones that shake for a set time leave
    /// only on <see cref="DoneShakingEvent"/>, and the state they all rest in answers to neither - so both are sent
    /// and the resting state alone is left alone.
    /// </remarks>
    private static void StopTheScreenShaking() {
        var shake = GameCameras.instance?.cameraShakeFSM;
        if (shake == null) {
            return;
        }

        var state = shake.ActiveStateName;
        if (state == null) {
            return;
        }

        // Every state that shakes the screen leaves on one of two events and on nothing else: the ones that
        // rumble on and on until told to stop, and the ones that shake for a while and announce their own end.
        // Both are sent, because the state resting between them has no answer to either and a death can leave
        // the screen in one of them just as easily as in the other.
        if (state == HoldingStillStateName) {
            shake.SendEvent(ResumeShakingEvent);
            Logger.Info("Let the screen shake again, which the death had switched off with nothing to switch on");
        } else if (state != RestingStateName) {
            shake.SendEvent(StopShakingEvent);
            shake.SendEvent(DoneShakingEvent);

            Logger.Info(
                $"Told the screen to stop shaking, which the death left in '{state}' with nothing to end it; " +
                $"it is now in '{shake.ActiveStateName}'"
            );
        }
    }

    /// <summary>
    /// Puts the line on screen that says what the wait is and how to leave it.
    /// </summary>
    /// <param name="rescue">The death being waited on.</param>
    private void ShowTheWayOutOfTheWait(PendingRescue rescue) {
        // Whoever is hitting the cocoon, or else whoever could
        var hitters = new List<string>();
        foreach (var hitter in rescue.HitsBy.Keys) {
            if (_playerData.TryGetValue(hitter, out var member)) {
                hitters.Add(member.Username);
            }
        }

        var names = rescue.Hits > 0 && hitters.Count > 0 ? hitters : _rescuerNames;
        var one = names.Count <= 1;
        var name = names.Count == 0 ? Lang.Pick("your teammate", "队友") : JoinNames(names);

        if (rescue.Chase) {
            // Beside whichever of them stands this player up first
            var beside = one ? name : Lang.Pick("a teammate", "队友");
            _uiManager.CoopPrompt.Show(Lang.Pick(
                $"You will stand up beside {beside} in a moment. Press {LeaveKeyName} to go to your bench instead",
                $"马上会在 {beside} 身边站起来。按 {LeaveKeyName} 直接回长椅"
            ));

            return;
        }

        // Knocked out in a spar: pulled up rather than broken out, and giving up plays the game's own knock-out, as a
        // spar is lost, rather than taking them to their bench
        if (rescue.KnockedOut) {
            _uiManager.CoopPrompt.Show(Lang.Pick(
                $"Waiting for {name} to pull you up. Press {LeaveKeyName} to give up instead",
                $"等 {name} 来把你拉起来。按 {LeaveKeyName} 直接认输"
            ));

            return;
        }

        _uiManager.CoopPrompt.Show(
            rescue.Hits > 0
                ? Lang.Pick(
                    $"{name} {(one ? "is" : "are")} breaking you out ({rescue.Hits}/{RescueHits}). " +
                    $"Press {LeaveKeyName} to go to your bench instead",
                    $"{name} 正在打你的茧（{rescue.Hits}/{RescueHits}）。" +
                    $"按 {LeaveKeyName} 直接回长椅"
                )
                : Lang.Pick(
                    $"Waiting for {name} to break you out. " +
                    $"Press {LeaveKeyName} to go to your bench instead",
                    $"等 {name} 来打破你的茧。" +
                    $"按 {LeaveKeyName} 直接回长椅"
                )
        );
    }

    /// <summary>
    /// Gives the player their screen back after the death darkened it.
    ///
    /// A death ends with the whole screen black and the heads-up display slid away, and it stays that way on purpose:
    /// the game leaves it black across the load of the room the bench is in and only fades back in once the player is
    /// standing there. A player lying down never gets that far, so nobody ever fades anything back in - which is the
    /// black screen the waiting player was left staring at, unable to see the world, their own cocoon, or the line
    /// telling them what is happening.
    /// </summary>
    private static void RestoreScreen() {
        // From whatever the screen is now rather than from black. A fade always starts by putting its first colour
        // up, so a fade written as "from black" over a screen that happens not to be black blacks it out for the
        // length of the fade - a blink that would be this feature's own doing.
        ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), Color.clear, RescueFadeTime);

        var cameras = GameCameras.instance;
        if (cameras != null) {
            // The death slid this away as it started
            cameras.HUDIn();
        }

        // The black over the screen is not the only dark a death leaves. Fading that off in front of plates still
        // drawn shut around the player only reveals the plates.
        OpenTheDarknessAroundTheHero();
        SayWhatTheDeathLeftSwitchedOn("with the screen just given back");

        // What the room's hazards still do to the player ends in the black, as it does on the game's own way back from
        // a hazard (HeroController.HazardRespawnReset): the figure of the player that a hazard puts up, and a hazard
        // that holds on to that figure, go on until the game says that, or says the player died, which the room is not
        // told here. The friend, killed by a shock, went on being shocked for the whole wait, with the screen shaking
        // (USER 10-29: "她后来死了一直在被电"). Not as the player goes down: a hazard that kills hears of its hit just
        // before, and starts holding on only in the frame after
        EventRegister.SendEvent(EventRegisterEvents.HazardRespawnReset, null);
    }

    /// <summary>
    /// Puts the music and the sound of the room back on after a death changed them to its own.
    ///
    /// A death ends on its own music and moves the whole mixer onto its own settings four separate times while it
    /// plays out - that muffled, closing-in sound a death has - and the game changes them back by loading the room
    /// the bench is in. A player who is pulled back up never loads anything, so without this they would walk out of
    /// their own death into a room that has gone quiet and muffled, and stay in it until they left the room. They get
    /// the room as it is now, not as it loaded: an arena that started has music and settings of its own (see
    /// CoopSave.RoomMix).
    /// </summary>
    /// <param name="rescue">The wait that is ending, which holds what was playing before the death.</param>
    private void RestoreMusic(PendingRescue rescue) {
        var gameManager = global::GameManager.instance;
        if (gameManager == null) {
            return;
        }

        RestoreRoomMix(gameManager, rescue.Music, RescueFadeTime);
    }

    /// <summary>
    /// Lets the death play its own ending out - the animation, the sound, the shake and the screen going black, all
    /// of which is the game's and should be seen - and gives the screen back the moment it is over.
    ///
    /// Waits for the object rather than for a length of time, because the deaths do not all take the same length of
    /// time, and puts a limit on the waiting anyway: the one thing that must never happen is a player left staring at
    /// a black screen because something we expected to end did not.
    /// </summary>
    /// <param name="rescue">The wait this belongs to.</param>
    private IEnumerator BringScreenBackAfterDeath(PendingRescue rescue) {
        var start = Time.unscaledTime;

        while (rescue.Effect != null && rescue.Effect.activeInHierarchy &&
               Time.unscaledTime - start < DeathEffectWaitTime) {
            yield return null;
        }

        // Being pulled back up in the meantime gives the screen back by itself, and does it in the same breath as
        // everything else about a rescue rather than after this has noticed
        if (rescue.ScreenBack || rescue.Outcome != RescueOutcome.Waiting) {
            yield break;
        }

        // Anything thrown in here would leave the screen black for the rest of the wait, which is the very thing
        // this exists to stop, so it is caught and said out loud rather than ending the coroutine quietly.
        try {
            rescue.ScreenBack = true;
            RestoreScreen();

            if (rescue.KnockedOut) {
                LieKnockedOut(rescue);
            }
        } catch (Exception e) {
            LogRescueError(e);
        }
    }

    /// <summary>
    /// Shows a player whom a spar knocked out lying on the ground, the way the game shows one before they get up beside
    /// the one they sparred with (HeroController.Respawn), once the knock-out has played out over them. Their games
    /// show them lying the same way, as this is what their character plays.
    /// </summary>
    /// <param name="rescue">The wait the player lies in.</param>
    private static void LieKnockedOut(PendingRescue rescue) {
        if (HeroController.instance is not { } hero) {
            return;
        }

        hero.renderer.enabled = true;
        hero.animCtrl.PlayClipForced(KnockedOutClipName);
        Logger.Info($"Lying knocked out at {rescue.Position}");
    }

    /// <summary>
    /// Puts the local player back on their feet where they fell, with a third of their health. This undoes what going
    /// down did (<see cref="GoDown"/>) and what the death shown over them left on the screen and in the sound, in the
    /// order the game's own respawn does it. Their money and silk never left them.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="rescue">The wait that is ending, which holds what was playing before the death.</param>
    /// <returns>Whether the player was put back on their feet.</returns>
    private bool TryRevive(HeroController? hero, PendingRescue rescue) {
        var playerData = PlayerData.instance;
        if (hero == null || playerData == null) {
            return false;
        }

        try {
            // The screen comes first, and before the death effect is taken away: taking the effect away pulls the
            // black it holds over the screen off in one step, and the fade is what makes that a fade. Whoever was
            // pulled up after the death had already finished playing out has had their screen back for a while.
            if (!rescue.ScreenBack) {
                RestoreScreen();
            }

            // What is left of the death shown over them, for a player pulled up before it had played out
            if (rescue.Effect != null) {
                UnityEngine.Object.Destroy(rescue.Effect);

                // Cut short before its end, which is where it lets go of the rumble it holds the camera in: its Blow
                // and Explode states switch the camera's RumblingMed on, and only Ended switches it off. Left on, the
                // camera went back to rumbling every time it came to rest, until the room changed.
                var cameras = GameCameras.instance;
                var rumble = cameras == null || cameras.cameraShakeFSM == null
                    ? null
                    : cameras.cameraShakeFSM.FsmVariables.FindFsmBool(DeathRumbleName);
                if (rumble != null) {
                    rumble.Value = false;
                }
            }

            // After the rumble is let go of, since a camera that stops shaking goes back to whatever it is still told
            StopTheScreenShaking();
            RestoreMusic(rescue);

            hero.renderer.enabled = true;
            hero.heroBox.HeroBoxNormal();

            // Back on the player's own layer, as the game's own way back to a safe place puts them
            // (HeroController.HazardRespawnReset). Lava, spikes or a shock that the player lives through first moves
            // them to a layer that the ground does not hold up (HeroController.DieFromHazard), and a death that comes
            // in the middle of that leaves them there: the friend, pulled up after a shock, fell through the floor and
            // went on falling for good (10-29, her log)
            hero.gameObject.layer = PlayerLayer;

            // The hit box of the player answers to two things: the collider that HeroBoxNormal switches back on, and
            // one switch shared by the whole game that a death turns on and only the loading of a room ever turns off
            // again. Leaving it on makes a player who was pulled back up unable to be touched by anything at all
            // until they change rooms - which is not a mercy, it is the fight stopping to mean anything.
            HeroBox.Inactive = false;
            // The death made the body kinematic so that it would stop where it fell. Rigidbody2D.isKinematic, which
            // the game's own respawn still writes, is obsolete in the Unity this game runs on, so the body type it
            // stands for is set instead - the file next door only gets away with the old one behind a blanket
            // suppression of the warning, and a new file should not start life with one of those.
            hero.rb2d.bodyType = RigidbodyType2D.Dynamic;
            hero.AffectedByGravity(true);

            // Put back on their feet where they fell, or, for a player who went down in the air or in water, in that
            // water or where they last stood on the ground (see WhereToStandUp). Lava or spikes are left to the game: the
            // first seconds after standing up take no health (below), and the game puts a player who meets them back
            // at its own safe place (USER 10-18, again 11-05: 岩浆尖刺那个判定不是取消了吗，改成2秒无敌了).
            //
            // Beside a member, for a death in the chase: a place their game picked, below which the lava is set
            // down if it has come near, while the game's own mark is usually under it by now. Only while the lava
            // here chases: one at rest is not set down, and a place in or over it is no place to stand up
            var besideMember = rescue.StandAt;
            if (besideMember is { } over && !IsLavaChasingHere() && IsInOrOverTheRoomsHarm(over)) {
                Logger.Info($"Not standing up beside a member at {over}, in or over something that hurts here");
                besideMember = null;
            }

            if (besideMember is { } standAt) {
                Logger.Info($"Standing back up beside a member at {standAt}");
                hero.transform.position = new Vector3(standAt.x, standAt.y, hero.transform.position.z);
                // The game's own mark goes there with them, as if they had climbed past one: a burn later on with
                // nowhere safe beside a member puts them back at that mark, which was where they last passed one, the
                // bottom of the shaft for a player who died there (USER 10-23, 岩浆还是有问题: a spike high up sent
                // the friend back to the bottom, with the lava set down there for everyone)
                var mark = playerData.hazardRespawnLocation;
                playerData.hazardRespawnLocation = new Vector3(standAt.x, standAt.y, mark.z);
                HoldLavaForOwnPutBack(standAt);
            } else if (rescue.ByGrinder) {
                var safe = playerData.hazardRespawnLocation;
                Logger.Info(
                    $"Standing back up at {safe} instead of {hero.transform.position}, where a grinder caught them"
                );
                hero.transform.position = safe;
                NoteStandUpAtSafePlace(safe);
            } else {
                var lying = hero.transform.position;
                var (place, what, safe) = WhereToStandUp(hero);

                hero.transform.position = place;
                if (place != lying) {
                    Logger.Info(
                        $"Standing back up at {place}, {what}, instead of {lying}, in the air or in water, where they " +
                        "went down"
                    );
                } else if (rescue.Current is { } current) {
                    // Back in the current they lay in and never left, which going down took off them
                    hero.cState.inConveyorZone = true;
                    hero.SetConveyorSpeed(current);
                }

                if (safe) {
                    NoteStandUpAtSafePlace(place);
                }
            }

            // Once the player stands where they will play on from, so that the camera locks to the area they are in
            ReleaseHeldCamera();

            hero.cState.onGround = true;
            hero.cState.falling = false;
            hero.cState.hazardDeath = false;
            hero.cState.recoiling = false;

            // The switch that keeps every hurt off the player while something holds them, which the game's own respawn
            // turns off (HeroController.Respawn). A wound turns it on ('Roar and Wound States', Wound Start) and leaves
            // it to the end of the wound, which a hurt in the middle of it skips
            playerData.isInvincible = false;

            playerData.disablePause = false;

            hero.ResetMotion();
            hero.ResetHardLandingTimer();
            hero.ResetInput();
            hero.ResetLook();

            // A third of the maximum, rounded to the nearest: two masks of five to seven, three of eight to ten (USER
            // 11-28 "改成round(上限/3)，畸芽不变"). A player under the curse stands up with one mask: more back each
            // time a partner pulled them up made the curse easy to carry (USER 11-07
            // "…给畸芽特殊的复活机制，比如说只能回一滴血！不然畸芽就太好打了").
            //
            // Given the game's own way rather than written into the number, because the number is only half of what
            // health is here. The row of masks in the corner is not drawn from the field - it is redrawn when the
            // game says health has changed - so writing the field left a player standing up with health they had no
            // way of seeing, and a corner that still said they were dead.
            var cursed = playerData.IsAnyCursed;
            var health = cursed ? 1 : Mathf.RoundToInt(playerData.maxHealth / 3f);
            Logger.Info(
                $"Standing up with {health} of {playerData.maxHealth} masks{(cursed ? ", one under the curse" : "")}"
            );
            var missing = health - playerData.health;
            if (missing > 0) {
                hero.AddHealth(missing);
            }

            // The silk of the cocoon that its hits did not pay to those who opened it. All of it, a whole spool,
            // made a bind the moment they stood up, and with a bind that nothing interrupts that was all of their
            // health.
            //
            // A spar pays no silk, neither to the one pulled up nor to the one who pulled them up (USER 11-28
            // "切磋就不要给丝了，两个人都不给").
            if (!rescue.KnockedOut) {
                hero.AddSilk(CocoonSilk - RescueHits, true);
            }

            hero.AddInvulnerabilitySource(RescueInvulnerability);

            // What the room hurts with goes through any invulnerability: lava, spikes, a drop take their health and
            // send the player back to the room's safe place all the same (HeroController.TakeDamage). So a player
            // pulled up over lava fell straight back in, losing two of the few masks a rescue gives, even when they
            // stood up at that safe place: in a boss room it can sit over a floor the boss has broken, which the game
            // brings back only on its own way back from the lava. For as long as the invulnerability lasts, the
            // game's own switch for a hit that takes no health is on as well, which nothing in the game uses. Such a
            // hit then goes all the way the game takes it - the dark, the way back to the safe place, the floors
            // that come back with it - without the health. (USER 10-18)
            hero.SetTakeNoDamage();
            _rescueHoldsBuildup = true;
            MonoBehaviourUtil.Instance.StartCoroutine(EndRescueInvulnerability(hero));
            MonoBehaviourUtil.Instance.StartCoroutine(LetTheSandSeeThePlayer(hero));

            if (!IsHeroTakenByGame(hero)) {
                if (GiveBackHeroControl != null) {
                    GiveBackHeroControl(hero);
                } else {
                    hero.RegainControl();
                }
            }

            // What the game itself runs when the hero is alive again (HeroController.HeroRespawned), but for its word
            // to the room. The death froze the hero part-way through a swing, and nothing else lets go of it: without
            // this a player who was pulled back up walks, looks and swings, and touches nothing. The word, "HERO
            // RESPAWNED" from the hero's ProxyFSM, goes to the room's listeners only, none of the hero's, which take
            // it as the hero come back from a death: the map seller and the other duelist say the line of a lost
            // duel, a memory plays its waking, a platform of a boss goes. The map seller's spar that both won ended on
            // that line in the game of the player who had been pulled up (USER 11-22 "改", to every player hearing
            // the line of a won duel once she is beaten).
            playerData.disableSaveQuit = false;
            hero.CancelAttack();

            // Giving control back writes the state of the player straight into the field, without telling the part
            // that decides which animation belongs to that state. Left alone it stays on the last thing it was told,
            // which is the death - so a player who is pulled up and then stands still is still lying there dead on
            // the screen of the other player. This is what the game's own respawn does about it.
            //
            // A player knocked out gets up off the ground first, as the game gets them up after a spar, and the control
            // of the animation is started the way the game starts it there (HeroController.Respawn): it goes to
            // standing once the getting up is over (HeroAnimationController.CanPlayIdle), or as soon as the player
            // moves. Started to standing at once, it would play the end of a run over the getting up
            // (HeroAnimationController.StartControlToIdle).
            if (rescue.KnockedOut) {
                hero.animCtrl.PlayClipForced(WakeUpClipName);
                hero.StartAnimationControl();
            } else {
                hero.StartAnimationControlToIdle();
            }

            // The cold the player went down in is let go of, as the game's own death does a moment in
            // (HeroController.Die). Left alone, a player who froze stood up frozen and started freezing again.
            hero.SetFrostAmount(0f);
            StatusVignette.SetManualVignetteAmount(0f, StatusVignette.ManualVignettes.Frost);

            // The death shown over them turned the rumble of the pad down to nothing, and only the fade into the
            // next room turns it back up (GameManager.FadeSceneIn), so a player pulled back up played on without
            // it until they left the room. This is the call that fade makes.
            VibrationManager.FadeVibration(1f, 0.25f);

            // Asked again here and not only when the screen came back, because this is the moment the player is
            // walking around looking at whatever is left, and everything the rescue itself undoes has now run
            SayWhatTheDeathLeftSwitchedOn("with the player back on their feet");

            BringBackOwnThings();
            BringSunkShipsBack(hero.transform.position);

            _lastStoodBackUpTime = Time.unscaledTime;

            Chat(
                rescue.StandUpNote ?? (
                    rescue.HitsBy.Count > 1
                        ? Lang.Pick("Your teammates pulled you back up.", "队友们把你拉起来了。")
                        : Lang.Pick("Your teammate pulled you back up.", "队友把你拉起来了。")
                )
            );
            Logger.Info("Pulled back up after a death instead of going to the bench");

            // The member whose hit pulled this player up hears it only now that they stand
            if (GetCheckedMembers().Count > 0) {
                SendToMembers(new CoopSaveUpdate {
                    Kind = CoopSaveUpdateKind.RescueStoodUp
                });
            }

            return true;
        } catch (Exception e) {
            LogRescueError(e);

            return false;
        }
    }

    /// <summary>
    /// Whether the given place is inside something of the room that hurts - lava, spikes, a drop - or has one as the
    /// first thing below it rather than ground the player can stand on, so that a player stood up there falls
    /// straight into it.
    /// </summary>
    /// <param name="position">Where the player would stand up.</param>
    /// <param name="passOver">What hurts that is looked through as if it were not there: the lava of a chase, which is
    /// set down below a place a player is put on.</param>
    private static bool IsInOrOverTheRoomsHarm(Vector2 position, ICollection<Collider2D>? passOver = null) {
        return FirstAtOrBelow(position, IsTheRoomsHarm, passOver) is { } first && IsTheRoomsHarm(first);
    }

    /// <summary>
    /// The first thing at a place or straight below it that is ground for the player, or that the one who asks looks
    /// for, or null for none.
    /// </summary>
    /// <param name="position">The place.</param>
    /// <param name="isLookedFor">Whether something is what the one who asks looks for, at the place itself too.</param>
    /// <param name="passOver">What is looked through as if it were not there.</param>
    private static Collider2D? FirstAtOrBelow(
        Vector2 position,
        Func<Collider2D, bool> isLookedFor,
        ICollection<Collider2D>? passOver = null
    ) {
        // Inside is asked on its own. This game's physics settings keep a query from seeing a collider it starts in
        // (queriesStartInColliders is off), so the look below would pass the lava the player is sunk in and find the
        // floor under it
        var inside = new List<Collider2D>();
        Physics2D.OverlapPoint(position, new ContactFilter2D().NoFilter(), inside);
        if (inside.Find(collider => passOver?.Contains(collider) != true && isLookedFor(collider)) is { } at) {
            return at;
        }

        var hits = new List<RaycastHit2D>();
        Physics2D.Raycast(position, Vector2.down, new ContactFilter2D().NoFilter(), hits, Mathf.Infinity);
        return hits
            .Where(hit => passOver?.Contains(hit.collider) != true &&
                          (isLookedFor(hit.collider) || IsGroundForThePlayer(hit.collider)))
            .OrderBy(hit => hit.distance)
            .Select(hit => hit.collider)
            .FirstOrDefault();
    }

    /// <summary>
    /// Where the local player lying here stands up, and their cocoon lies: where they lie, when that is on the ground
    /// out of water; otherwise in the water there or below them that does them no harm, or where they last stood on
    /// ground in this room that is still there, whichever is nearer; and otherwise at the place the game keeps for
    /// putting a player back.
    ///
    /// No cocoon is left where a player would fall a long way from (USER 11-05, 茧就不要摆在可以直接掉下去这么远的地方).
    /// Stood up in the air, a player fell the moment they could move: pulled up where a creature had held them, one fell
    /// into the mist of a maze and woke up back at its start (USER 11-02). Put down where their body would land
    /// instead, one stood up in the water full of maggots that they had gone down far above (USER 11-05,
    /// 我人出现就已经在蛆里了). Every water was kept out of from then on, also the pool that a whole fight is fought in,
    /// which harms nobody (USER 12-21 "这水不伤人为啥不站水里", "还有蛆水也要算伤人").
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <returns>The place, what it is, for the log, and whether it is the place the game keeps for putting a player
    /// back.</returns>
    private static (Vector3 Place, string What, bool Safe) WhereToStandUp(HeroController hero) {
        var lying = hero.transform.position;
        if (hero.CheckTouchingGround() && SurfaceWaterRegion.InsideCount == 0) {
            return (lying, "where they went down", false);
        }

        var ground = LastGroundStillThere(hero);
        if (HarmlessWaterBelow(hero) is { } water &&
            (ground is not { } near || Vector2.Distance(lying, water) <= Vector2.Distance(lying, near))) {
            return (water, "in the water there, which does no harm", false);
        }

        return ground is { } stood
            ? (stood, "where they last stood on ground that is still there", false)
            : (
                PlayerData.instance.hazardRespawnLocation,
                "the game's safe place, with no ground stood on in this room that is still there", true
            );
    }

    /// <summary>
    /// Where the local player last stood on ground of this room that is still there (see
    /// <see cref="GroundsStoodOn"/>), or null for none.
    /// </summary>
    private static Vector3? LastGroundStillThere(HeroController hero) {
        if (_groundsScene != hero.gm.GetSceneNameString()) {
            return null;
        }

        for (var i = GroundsStoodOn.Count - 1; i >= 0; i--) {
            var (_, place, on) = GroundsStoodOn[i];
            if (on is var (ship, at) && ship != null && ship.activeObj != null) {
                place += ship.activeObj.transform.position - at;
            }

            // Ground that gave way since, or a lift that moved on, holds nobody up there any more
            if (GetGroundRightBelow(hero, place) != null) {
                return place;
            }
        }

        return null;
    }

    /// <summary>
    /// The place right above the water that the local player lying here lies in, or would fall into from there, from
    /// where they come into it as they stand up, or null where there is none that does them no harm (see
    /// <see cref="Harms"/>).
    /// </summary>
    private static Vector3? HarmlessWaterBelow(HeroController hero) {
        var lying = hero.transform.position;
        var first = FirstAtOrBelow(
            lying, collider => IsTheRoomsHarm(collider) || collider.TryGetComponent<SurfaceWaterRegion>(out _)
        );
        if (first == null || !first.TryGetComponent<SurfaceWaterRegion>(out var water) || Harms(water, hero)) {
            return null;
        }

        var feet = lying.y - hero.col2d.bounds.min.y;
        return new Vector3(lying.x, water.Bounds.max.y + feet + AboveWater, lying.z);
    }

    /// <summary>
    /// Whether a water harms a player who swims in it: one with maggots (USER 12-21 "还有蛆水也要算伤人"), that of the void,
    /// which burns silk, the salt water of the sea, which takes health once its salt has built up, after 12.5 s (8 of
    /// 100 a second in the game's settings), one where it is cold, and one whose current takes hold of them. Every
    /// water of the game has the parts for the first three, and they work by the part of the map that the room is in,
    /// or as the room has it: the pool of the fight in the bay has the salt switched off.
    /// </summary>
    private static bool Harms(SurfaceWaterRegion water, HeroController hero) {
        return water.GetComponent<MaggotRegion>().IsActive || water.GetComponent<AbyssWater>().IsActive ||
               water.GetComponent<SaltWater>().IsActive || hero.GetTotalFrostSpeed() > Mathf.Epsilon ||
               water.IsFlowHazard || water.IsAngled;
    }

    /// <summary>
    /// Whether a collider is ground for the player: something solid that their body collides with, as the game's own
    /// table of layers says.
    /// </summary>
    private static bool IsGroundForThePlayer(Collider2D collider) =>
        !collider.isTrigger && !Physics2D.GetIgnoreLayerCollision(PlayerLayer, collider.gameObject.layer);

    /// <summary>
    /// Whether a collider hurts the player for the room rather than for a creature. The game reads the harm off the
    /// collider's own object (HeroBox.CheckForDamage), and answers every kind of it but a creature's attack and an
    /// explosion by putting the player back at the last safe place (HeroController.TakeDamage).
    /// </summary>
    private static bool IsTheRoomsHarm(Collider2D collider) =>
        collider.TryGetComponent<DamageHero>(out var damage) && damage.hazardType is not (
            GlobalEnums.HazardType.NON_HAZARD or GlobalEnums.HazardType.ENEMY or GlobalEnums.HazardType.EXPLOSION);

    /// <summary>
    /// Lets the camera follow the player again if it is still held where they went down. Some of the room's harm holds
    /// it still as it pulls the player under - the sand of the creatures that drag a player in calls FreezeInPlace in
    /// its hit - and only the way back to the room's mark or to the bench lets go of it again, neither of which comes
    /// for a death that is held for a rescue. So the camera stayed where the player went under while they walked
    /// away. This is the game's own way of letting go of it (the CameraStopFreeze action), which also locks it back
    /// to the area of the room the player is in.
    /// </summary>
    private static void ReleaseHeldCamera() {
        var cameras = GameCameras.instance;
        var camera = cameras == null ? null : cameras.cameraController;
        if (camera == null || camera.mode != CameraController.CameraMode.FROZEN) {
            return;
        }

        Logger.Info("The camera was still held where the player went down: letting it follow them again");
        camera.StopFreeze(true);
    }

    /// <summary>
    /// The sand of the creatures that drag a player under bites only a player who comes into it (RangeAttackGroup, as
    /// its damage trigger is entered), and the friend, pulled back up where it had dragged her under, stood in it
    /// unbitten for as long as she liked (USER 11-13 "我朋友又出现了之前那个可以死了被救活之后可以直接站在沙地的虫子堆里的bug",
    /// once already on 10-04). So for a moment after standing up, every such sand that the hit box of the player is in
    /// is told of them coming in, the way the physics tells it, until it has them or they are out of it. Its own bite
    /// drags them under, and the game's own way back puts them at its safe place without the health (USER 10-18,
    /// 11-05).
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private static IEnumerator LetTheSandSeeThePlayer(HeroController hero) {
        var box = hero.heroBox.box;
        var inside = new List<Collider2D>();
        var told = new HashSet<RangeAttackGroup>();
        var end = Time.time + SandEntryTime;
        while (Time.time < end) {
            yield return new WaitForFixedUpdate();

            // Off while the game's own way back takes the player from the sand
            if (!box.enabled) {
                yield break;
            }

            box.Overlap(new ContactFilter2D().NoFilter(), inside);
            foreach (var collider in inside) {
                if (!collider.TryGetComponent<TriggerEnterEvent>(out var trigger) ||
                    collider.GetComponentInParent<RangeAttackGroup>() is not { } sand ||
                    SandBiteTriggerField.GetValue(sand) as TriggerEnterEvent != trigger) {
                    continue;
                }

                if (told.Add(sand)) {
                    Logger.Info($"Stood up in the sand of '{sand.name}': it is told the player came into it");
                }

                TriggerEnterMethod.Invoke(trigger, [box]);
            }
        }
    }

    /// <summary>
    /// Takes the short invulnerability of a rescue away again, and with it the hits of the room that take no health and
    /// the hold on the cold.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private static IEnumerator EndRescueInvulnerability(HeroController hero) {
        yield return new WaitForSeconds(RescueInvulnerabilityTime);

        _rescueHoldsBuildup = false;
        if (hero != null) {
            hero.RemoveInvulnerabilitySource(RescueInvulnerability);
            hero.EndTakeNoDamage();
        }
    }

    /// <summary>
    /// Notes where the local player stands while they stand on the ground out of water, for WhereToStandUp: only with
    /// the ground right below their middle, which at the edge of a platform is over the drop while the feet still touch,
    /// and only while their feet touch it, as the game asks it (CheckTouchingGround). A silk skill that lifts the player
    /// keeps them on the ground by their state for the start of its rise, and a player whom a spar knocked out in it lay
    /// where it was noted, off the ground (Luminary's log of 11-28, 16:31:44.624, 0.43 above the floor; USER "离地有一定的
    /// 距离").
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private static void NoteGroundStoodOn(HeroController hero) {
        var state = hero.cState;
        if (!state.onGround || state.swimming || state.dead || state.transitioning ||
            PlayerTargetRegistry.IsPlayerDown(hero.gameObject) || !hero.CheckTouchingGround() ||
            GetGroundRightBelow(hero, hero.transform.position) is not { } ground) {
            return;
        }

        var scene = hero.gm.GetSceneNameString();
        if (_groundsScene != scene) {
            _groundsScene = scene;
            GroundsStoodOn.Clear();
        }

        for (var i = GroundsStoodOn.Count - 1; i >= 0; i--) {
            if (GroundsStoodOn[i].Ground == ground) {
                GroundsStoodOn.RemoveAt(i);
                break;
            }
        }

        GroundsStoodOn.Add(new GroundStoodOn(
            ground,
            hero.transform.position,
            ground.GetComponentInParent<AirshipControl>() is { respawnRestore: { } ship } flying
                ? (ship, flying.transform.position)
                : null
        ));
    }

    /// <summary>
    /// Keeps a wait for a rescue and the cocoons of other members in step with the game each frame: the line that tells
    /// the waiting player what is happening, the key that gives up on it, and the cocoons that stop being shown once
    /// their members are no longer waiting.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    private void UpdateRescue(HeroController hero) {
        try {
            NoteGroundStoodOn(hero);

            // The wait marks every frame it runs on, and so does the way to the bench after it, so one that has
            // stopped marking them is gone: the room was loaded again underneath it, or the save was left, and
            // whatever was holding it went away with it. After a room is loaded this is a different hero entirely.
            // Nothing else can end the wait once that has happened, so it ends here, which also takes the cocoon of
            // someone who is walking around again off the screens of the others.
            if (_rescue is { } held && Time.frameCount - held.HeldFrame > 2) {
                EndRescueWait(true);

                return;
            }

            if (_rescue is { Outcome: RescueOutcome.Waiting } rescue) {
                var standing = GetStandingMembers();
                if (standing.Count == 0) {
                    // Nobody is left to open it: the members who could have are gone, or down as well. Members still
                    // lying in their cocoons make that everyone down, and they are told so.
                    rescue.Outcome = RescueOutcome.Ended;
                    if (IsEveryoneElseDown()) {
                        rescue.EveryoneDown = true;
                        TellNobodyIsComing();
                    }

                    return;
                }

                // Only remembered here. Showing the line and reading the key that gives up on the wait both happen in
                // the wait itself, which is the one thing that keeps running while the player lies there
                _rescuerNames = standing.ConvertAll(member => member.Username);

                return;
            }

            // Copied only when there is one, as this runs every frame
            if (_rescueTargets.Count > 0) {
                foreach (var target in _rescueTargets.Values.ToList()) {
                    if (!_checkedMembers.Contains(target.PlayerId) || !_playerData.ContainsKey(target.PlayerId) ||
                        !_waitingMembers.ContainsKey(target.PlayerId) ||
                        SceneUtil.GetCurrentSceneName() != target.Scene) {
                        RemoveRescueTarget(target.PlayerId);
                    }
                }
            }
        } catch (Exception e) {
            LogRescueError(e);
        }
    }

    /// <summary>
    /// Another member died and is waiting to be pulled back up, so their cocoon is shown here for the local player to
    /// break open. Their own game never sent one before, which is why a room where both players died only ever held
    /// one cocoon.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update.</param>
    private void OnRescueOffer(ClientPlayerData player, CoopSaveUpdate update) {
        // Said either way, because this news is not sent again, and without a line here a member who went down
        // unseen could not be told from one whose news never arrived
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !_checkedMembers.Contains(player.Id)) {
            Logger.Info(
                $"Not taking the news that {player.Username} went down in '{update.Scene}': " +
                $"two-player save loaded: {GetCurrentMarker() != null}, " +
                $"saves checked with: {(_checkedMembers.Count == 0 ? "nobody" : GetCheckedNames())}"
            );

            return;
        }

        Logger.Info($"{player.Username} went down in '{update.Scene}' ({update.Key})");

        RemoveRescueTarget(player.Id);

        // Noted whichever room they died in: it decides whether a death of this player can wait for them at all, and
        // it is what lets their cocoon appear when this player walks into that room later. A death in the chase of a
        // lava leaves no cocoon to show, now or on walking into that room later.
        var chase = update.Values[2] > 0f;
        var cursed = update.Values[3] > 0f;
        var knockedOut = update.Values[4] > 0f;
        _waitingMembers[player.Id] = new WaitingMember(
            chase ? "" : update.Scene, new Vector2(update.Values[0], update.Values[1]),
            update.ObjectPath.Length == 0 ? Guid.Empty : new Guid(update.ObjectPath), update.Key, cursed, knockedOut
        );

        // A death in the chase of a lava says that it has started there, which stands up the local player lying in
        // their cocoon in that room (StandUpCocoonsIn): this news can come before their own game's lava starts
        if (chase) {
            StandUpCocoonsIn(
                update.Scene, $"{player.Username} died in the chase of the lava in '{update.Scene}'", LavaRisingNote
            );
        }

        // Everyone went down before hearing that the others had, so each is lying there waiting for someone who cannot
        // come. Everyone down is everyone to their bench in whichever order the news arrives, and this wait ends here.
        var everyoneDown = IsEveryoneElseDown();
        if (_rescue is { Outcome: RescueOutcome.Waiting } waiting && everyoneDown) {
            EndWaitEveryoneDown(waiting, player.Username);
        }

        // This player is down themselves - lying there, on their way to a bench, or dead as far as the game knows - so
        // with nobody else standing, nobody is coming for the members either: everyone down, everyone to their bench.
        // Told to them even when this player's own cocoon should have told them already, because it may not have
        // reached them: a member whose news was lost in a stretch of the connection carrying nothing lay there waiting
        // for someone who had long gone to their bench, and let no time pass for a death that everyone died. A player
        // whose cocoon was just broken is standing up rather than down: a member died right after pulling them up, and
        // the news of both can arrive together, before this player is back on their feet.
        var localDown = HeroController.instance is { } hero && _rescue is not { Outcome: RescueOutcome.Rescued } &&
                        (PlayerTargetRegistry.IsPlayerDown(hero.gameObject) || hero.cState.dead);
        if (localDown) {
            if (everyoneDown) {
                TellNobodyIsComing();

                return;
            }

            // Another member is still on their feet, who can pull up everyone who is down
            var standing = JoinNames(GetStandingMembers().Select(member => member.Username));
            Chat(Lang.Pick(
                $"{player.Username} went down as well. {standing} can still pull up everyone who is down.",
                $"{player.Username} 也倒下了。{standing} 还能把倒下的人都救起来。"
            ));
        }

        if (chase) {
            OnChaseDeath(player, update, !localDown);

            return;
        }

        if (!localDown && knockedOut) {
            Chat(
                SceneUtil.GetCurrentSceneName() == update.Scene
                    ? Lang.Pick(
                        $"{player.Username} was knocked out. Go up to them and press up to pull them up.",
                        $"{player.Username} 被打倒了。走到人旁边按上就能把人拉起来。"
                    )
                    : Lang.Pick(
                        $"{player.Username} was knocked out. They lie where they fell: go up to them and press up " +
                        "to pull them up.",
                        $"{player.Username} 被打倒了，人就躺在倒下的地方，走过去按上就能把人拉起来。"
                    )
            );
        } else if (!localDown) {
            Chat(
                SceneUtil.GetCurrentSceneName() == update.Scene
                    ? Lang.Pick(
                        $"{player.Username} died. Hit their cocoon {RescueHits} times to break them out.",
                        $"{player.Username} 死了。攻击他们的茧 {RescueHits} 次就能把人救出来。"
                    )
                    : Lang.Pick(
                        $"{player.Username} died. Their cocoon is where they fell, and {RescueHits} hits break them out.",
                        $"{player.Username} 死了。茧就在他们倒下的地方，打 {RescueHits} 次能把人救出来。"
                    )
            );
        }

        ShowMemberCocoon(player.Id);
    }

    /// <summary>
    /// A member hit a cocoon. On the cocoon of the local player, the player who is waiting sees how far it got, and is
    /// put back on their feet once the hits of everyone together reach the count. On the cocoon of another member the
    /// hits are counted here as well, so that this game knows when that member is being pulled up: from then on they
    /// count as standing, as they do in the game whose hit pulled them up.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update.</param>
    private void OnRescueHit(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id)) {
            return;
        }

        var needed = update.PartCount == 0 ? RescueHits : update.PartCount;
        if (_rescue is { Outcome: RescueOutcome.Waiting } rescue && update.Key == rescue.Key) {
            // A running count of theirs, so the larger of what they said is what counts
            rescue.HitsBy[player.Id] = System.Math.Max(
                rescue.HitsBy.TryGetValue(player.Id, out var before) ? before : 0, update.Part
            );
            rescue.Hits = rescue.HitsBy.Values.Sum();

            // The hit the member landed, shown on this side of it too. The silk it drew went to them.
            if (_rescueOwnCocoon != null) {
                PlaySilkHitEffect(_rescueOwnCocoon, false);
            }

            if (rescue.Hits >= needed) {
                // A death in the chase is stood up beside the member who stood them up, at the place their game picked
                if (update.Values.Count >= 2) {
                    rescue.StandAt = new Vector2(update.Values[0], update.Values[1]);
                }

                rescue.Outcome = RescueOutcome.Rescued;
            }

            return;
        }

        foreach (var pair in _waitingMembers) {
            if (pair.Value.Key != update.Key) {
                continue;
            }

            var waitingMember = pair.Value;
            waitingMember.HitsBy[player.Id] = System.Math.Max(
                waitingMember.HitsBy.TryGetValue(player.Id, out var earlier) ? earlier : 0, update.Part
            );

            if (waitingMember.Hits >= needed) {
                Logger.Info($"The cocoon of player {pair.Key} opened with the hit of {player.Username}");
                MarkPulledUp(pair.Key);
            }

            return;
        }

        // A hit about some earlier death of this player is not a hit on the cocoon lying here now. These messages
        // are resent until they arrive and are never dropped for a newer one, so one written about a death that is
        // already over can still turn up - and taken at face value it opened this cocoon the instant it appeared.
        if (_rescue is { Outcome: RescueOutcome.Waiting } lying) {
            Logger.Info(
                $"Ignoring a hit on a cocoon of an earlier death ({update.Key}), this one being {lying.Key}"
            );
        }
    }

    /// <summary>
    /// Counts a member whose cocoon has just opened as standing from here on. Their game only says so once the hits
    /// have reached it and they are back on their feet, and a player who died in between - in a fight, right after the
    /// cocoon opened - was taken for the last of everyone going down and sent to their bench, leaving the member who
    /// had just been saved standing alone.
    /// </summary>
    /// <param name="playerId">The member.</param>
    private void MarkPulledUp(ushort playerId) {
        _waitingMembers.Remove(playerId);
        RemoveRescueTarget(playerId);
    }

    /// <summary>
    /// A member is no longer waiting to be pulled back up, so their cocoon goes away again.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update.</param>
    private void OnRescueEnd(ClientPlayerData player, CoopSaveUpdate update) {
        var onFeet = update.Part > 0;

        // Their cocoon opened here by a hit that came too late to their game, which had them on their way to their
        // bench already: they were put on their feet here, and are kept off the screen again until they are gone
        if (!onFeet && player.IsInLocalScene && !_rescueTargets.ContainsKey(player.Id)) {
            SetPartnerBodyHidden(player.Id, true);
        }

        _waitingMembers.Remove(player.Id);
        ForgetChaseDeath(player.Id, onFeet);
        RemoveRescueTarget(player.Id, onFeet);
    }

    /// <summary>
    /// Puts something that stands in for the cocoon of a member in the room, keeping the part of it that decides
    /// how it looks and dropping the parts that pay out, clear the save, or make it fade away again.
    ///
    /// Destroying every FSM was too blunt. The cocoon's own "Break" FSM starts in "Next Frame" and walks straight
    /// into "Appearance?", which reads <c>HeroCorpseType</c> and switches on the matching child of its "Appearances
    /// parent" - no hit needed. With every FSM gone that step never ran, nothing was switched on, and the cocoon
    /// showed the form it has after it has already burst.
    ///
    /// What "Appearance?" picks from is whether the player lying in it went down under the curse. The game reads it
    /// from the save of the game the cocoon is shown in, where only a death that is played out notes it
    /// (HeroController.Die), and a death held for a rescue is not: every cocoon looked the way this game's own player
    /// last died for good (USER 11-12 "我的茧不是畸芽状态下的那个茧，我朋友倒是畸芽状态下的").
    /// </summary>
    /// <param name="position">Where it lies.</param>
    /// <param name="hungAt">Which of the places that the room keeps for a cocoon that is, or empty for none of
    /// them.</param>
    /// <param name="openableFor">The member whom hits on it pull back up, or null for one that takes no hits.</param>
    /// <param name="cursed">Whether the player lying in it went down under the curse.</param>
    /// <returns>The object, or null if it could not be made.</returns>
    private GameObject? SpawnRescueCocoon(Vector2 position, Guid hungAt, ushort? openableFor, bool cursed) {
        var gameManager = global::GameManager.instance;
        var sceneManager = gameManager == null ? null : gameManager.GetSceneManager();
        var prefab = sceneManager == null ? null : sceneManager.GetComponent<CustomSceneManager>()?.heroCorpsePrefab;
        if (prefab == null) {
            Logger.Warn("Could not find the cocoon to show for a member");

            return null;
        }

        // The depth the game puts its own cocoon at, rather than zero: the position that travels is where the player
        // fell, which is a place in the room and says nothing about what the cocoon should be drawn in front of.
        var cocoon = UnityEngine.Object.Instantiate(
            prefab,
            new Vector3(position.x, position.y, prefab.transform.position.z),
            Quaternion.identity
        );

        if (hungAt != Guid.Empty) {
            HangAt(cocoon, position, hungAt);
        }

        // Only the root's "Break" FSM survives. The one on the "Core" child is called "Dissolve" and starts in
        // "Delay", which fades the cocoon out and leaves: keeping it would trade a cocoon that looks wrong for one
        // that quietly disappears a moment after it arrives.
        foreach (var fsm in cocoon.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm == null || (fsm.FsmName == BreakFsmName && fsm.gameObject == cocoon)) {
                continue;
            }

            UnityEngine.Object.DestroyImmediate(fsm);
        }

        // HitResponse still goes. It is what turns a hit into the event the FSM breaks on, and how many hits open
        // this cocoon is a rule of ours, not the game's, so the counting stays in RescueCocoonHits.
        cocoon.DestroyComponentsInChildren<HitResponse>();

        // Without HitResponse the state that pays out cannot be reached at all - but that state is the entire
        // reason these FSMs used to be destroyed wholesale, so the call is taken out as well. Then the cocoon
        // cannot hand this player the money and silk of the one lying in it, or wipe their own cocoon's record,
        // even if something later finds another way into that state.
        RemoveCocoonPayout(cocoon);

        var appearance = cocoon.LocateMyFSM(BreakFsmName);

        // Game 1.1 asks on the way there whether this save has a cocoon lying in any room ("Still Active?"), and puts
        // the cocoon away if it has none. No save knows of this one, so it went a frame after it was put down in every
        // game whose own player had left none, and nobody could open it (USER 12-12 "我死了，茧不见了", "47我能看到我自己的
        // 茧，我朋友看不到我的")
        foreach (var transition in appearance.GetState(FirstFrameStateName).Transitions) {
            transition.ToState = AppearanceStateName;
            transition.ToFsmState = appearance.GetState(AppearanceStateName);
        }

        // In place of the read of the save, the look of the one lying in it
        var read = Array.FindIndex(
            appearance.GetState(AppearanceStateName).Actions, action => action is GetPlayerDataVariable
        );
        appearance.RemoveFirstAction<GetPlayerDataVariable>(AppearanceStateName);
        var look = cursed ? GlobalEnums.HeroDeathCocoonTypes.Cursed : GlobalEnums.HeroDeathCocoonTypes.Normal;
        appearance.InsertMethod(
            AppearanceStateName, read, () => appearance.FsmVariables.GetFsmEnum(CorpseTypeVariableName).Value = look
        );

        cocoon.SetActive(true);

        // The one a player is shown of their own takes no hits. They are lying in it, they cannot swing at anything
        // while they are, and the way out of it is the other players - not themselves.
        if (openableFor is { } playerId) {
            var hits = cocoon.AddComponent<RescueCocoonHits>();
            hits.Hits = hit => OnRescueCocoonHit(playerId, hit);
        }

        return cocoon;
    }

    /// <summary>
    /// Hangs a cocoon at one of the places that the room keeps for one, as the game hangs its own there
    /// (CustomSceneManager.Start): right there, rather than moved off the walls around it, and, in the room whose
    /// cocoons hang by a thread from the side of a flying ship, going along with that ship as it goes up and down and
    /// tilts. It is told so by the two fields of the game's script for it alone (HeroCorpseMarkerFollow.SetTarget):
    /// the game also switches its own off for good as the ship it hangs from goes, and in the fights there the ships
    /// are shot down and made anew every few seconds, the one that the user's cocoon lay on among them, 14 s after they
    /// went down (both logs of 12-12, 20:35:55). So it hangs from the ship made anew in its place then.
    /// </summary>
    /// <param name="cocoon">The cocoon.</param>
    /// <param name="position">Where the place was as the player went down, for one that is not out here now.</param>
    /// <param name="hungAt">Which place it is.</param>
    private static void HangAt(GameObject cocoon, Vector2 position, Guid hungAt) {
        var place = HeroCorpseMarker.GetByGuid(hungAt);
        cocoon.GetComponent<RepositionFromWalls>().enabled = false;
        cocoon.transform.SetPosition2D(place != null ? place.Position : position);
        if (cocoon.TryGetComponent<HeroCorpseMarkerFollow>(out var follow)) {
            follow.currentMarker = place;
            follow.previousMarkerGuid = hungAt;
        }
    }

    /// <summary>
    /// Takes the <c>HeroController.CocoonBroken</c> call out of a cocoon, which is the one thing on it that would
    /// pay out and clear a save.
    /// </summary>
    /// <param name="cocoon">The cocoon to take it out of.</param>
    private static void RemoveCocoonPayout(GameObject cocoon) {
        foreach (var fsm in cocoon.GetComponentsInChildren<PlayMakerFSM>(true)) {
            // Asked for by name first: RemoveFirstAction throws when the state is missing
            if (fsm == null || fsm.GetStateOrNull(ReturnCurrencyStateName) == null) {
                continue;
            }

            fsm.RemoveFirstAction<CallMethodProper>(ReturnCurrencyStateName);
        }
    }

    /// <summary>
    /// Counts a hit of the local player on the cocoon of a member, and tells every member how far the local player got
    /// with it. Each one pays silk the way a hit on a creature does (HealthManager.TakeDamage), by the game's own rule
    /// for the attack: what gives no silk on a creature gives none here, and an attack that hits many times pays for
    /// its first.
    /// </summary>
    /// <param name="playerId">The member lying in the cocoon.</param>
    /// <param name="hit">The hit.</param>
    private void OnRescueCocoonHit(ushort playerId, HitInstance hit) {
        if (!_rescueTargets.ContainsKey(playerId) || !_waitingMembers.TryGetValue(playerId, out var waiting) ||
            !_checkedMembers.Contains(playerId)) {
            return;
        }

        waiting.OwnHits++;

        if (HeroController.instance is { } hero) {
            hero.SilkGain(hit);
        }

        TellOwnRescueHits(playerId, waiting);
    }

    /// <summary>
    /// Tells every member how far the local player got in pulling up a member who is down, and counts the member as
    /// pulled up once the hits of everyone together reach the count.
    /// </summary>
    /// <param name="playerId">The member who is down.</param>
    /// <param name="waiting">What is known of their wait.</param>
    private void TellOwnRescueHits(ushort playerId, WaitingMember waiting) {
        // To every member, not only the one lying in it: the hits of everyone count together, and every game has to
        // know when the cocoon opens, or it takes the member in it for someone still down
        SendToMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RescueHit,
            Part = (ushort) waiting.OwnHits,
            PartCount = RescueHits,
            Key = waiting.Key
        });

        if (waiting.Hits >= RescueHits) {
            MarkPulledUp(playerId);

            // Said once their game says that they stand: a hit that pulls them up doesn't stand them up when
            // something comes first in their game, like this player going down right after it
            _membersBeingPulledUp[playerId] = Time.unscaledTime;
        }
    }

    /// <summary>
    /// A member's game put them back on their feet. When the local player's hit pulled them up, the local player is
    /// told now.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    private void OnRescueStoodUp(ClientPlayerData player) {
        if (!_membersBeingPulledUp.TryGetValue(player.Id, out var time)) {
            return;
        }

        _membersBeingPulledUp.Remove(player.Id);
        if (Time.unscaledTime - time <= StoodUpWordTime) {
            Chat(Lang.Pick($"You pulled {player.Username} up.", $"你把 {player.Username} 拉起来了。"));
        }
    }

    /// <summary>
    /// Puts the cocoon of a waiting member in the room once the local player is standing in the room it is in. It is
    /// shown on arriving as well as on hearing about it, since a player who was elsewhere when the member died can
    /// still be the one who walks in and opens it.
    /// </summary>
    /// <param name="playerId">The member.</param>
    private void ShowMemberCocoon(ushort playerId) {
        if (!_waitingMembers.TryGetValue(playerId, out var waiting) || _rescueTargets.ContainsKey(playerId) ||
            waiting.Scene.Length == 0 || SceneUtil.GetCurrentSceneName() != waiting.Scene) {
            return;
        }

        // Knocked out, they lie on the ground in the open, the way their game shows them, so their body stays: only
        // what hunts players lets go of them, and they are pulled up by hand
        if (waiting.KnockedOut) {
            _rescueTargets[playerId] = new RescueTarget(
                playerId, waiting.Scene, MakePullUp(playerId, waiting.Position), true
            );
            LetGoOfLyingPartner(playerId);

            return;
        }

        if (SpawnRescueCocoon(waiting.Position, waiting.HungAt, playerId, waiting.Cursed) is not { } cocoon) {
            return;
        }

        _rescueTargets[playerId] = new RescueTarget(playerId, waiting.Scene, cocoon, false);

        // Their body is in the cocoon now, so it stops standing beside it. Nothing ever took it away before: the
        // death that crosses over is an animation like any other, and the animation of a death simply stops on its
        // last frame. Their own game hides their body the moment they die, and until a death could be held they
        // were gone from the room a few seconds later anyway, so a body frozen mid-death was never on screen long
        // enough to be noticed. A wait lasts until the cocoon is broken, everyone is down, or the player gives up.
        SetPartnerBodyHidden(playerId, true);
    }

    /// <summary>
    /// Puts by a member who lies knocked out here what they are pulled up by: the game's own pick-up of what lies on
    /// the ground (GlobalSettings.Gameplay.GenericPickupPrefab), which shows its prompt as the local player comes up to
    /// them, the game's for a living thing ("抱起"), and walks them up to them as they take it. Of it only what asks to
    /// be taken is kept: nothing of an item is drawn or saved with the room, and the game's taking of an item, with the
    /// flash and the sound of one, gives way to the pick-up of the clips alone (<see cref="PullUpByHand"/>). Nobody
    /// is paid silk for it (USER 11-28 "救的人可以用从地上拾起东西的动作，切磋就不要给丝了，两个人都不给").
    /// </summary>
    /// <param name="playerId">The member.</param>
    /// <param name="position">Where they lie.</param>
    /// <returns>The pick-up.</returns>
    private GameObject MakePullUp(ushort playerId, Vector2 position) {
        // Made under a holder that is off, so that what goes is taken out before any of it wakes up
        var holder = new GameObject("Pull Up Holder");
        holder.SetActive(false);
        var prefab = global::GlobalSettings.Gameplay.GenericPickupPrefab;
        var pickup = UnityEngine.Object.Instantiate(prefab, holder.transform);
        var pullUp = pickup.gameObject;
        UnityEngine.Object.DestroyImmediate(pickup);
        UnityEngine.Object.DestroyImmediate(pullUp.GetComponent<PersistentBoolItem>());
        UnityEngine.Object.DestroyImmediate(pullUp.GetComponent<TimedEventCaller>());
        foreach (Transform part in pullUp.transform) {
            if (part.GetComponent<Renderer>() != null) {
                part.gameObject.SetActive(false);
            }
        }

        var interaction = pullUp.GetComponent<InteractEvents>();
        interaction.InteractLabel = InteractableBase.PromptLabels.Take_Living;
        pullUp.AddComponent<PullUpByHand>().Set(
            interaction,
            () => PullUpKnockedOut(playerId),
            () => {
                // Left for the next try while they still lie by it, as the game leaves its own pick-up of an item that
                // was given up (CollectableItemPickup.CancelPickup), and gone once they no longer do
                if (!_rescueTargets.TryGetValue(playerId, out var target) || target.Cocoon != pullUp) {
                    UnityEngine.Object.Destroy(pullUp);
                }
            }
        );

        pullUp.name = $"Pull Up {playerId}";
        pullUp.transform.SetParent(null);
        pullUp.transform.position = new Vector3(position.x, position.y, pullUp.transform.position.z);
        UnityEngine.Object.Destroy(holder);

        return pullUp;
    }

    /// <summary>
    /// The taking of the pick-up a member who lies knocked out is pulled up by (<see cref="MakePullUp"/>), run by the
    /// pick-up itself, as the game runs its own pick-up by its own (GenericPickup.Pickup): a room unloaded in the
    /// middle of it ends it there, and the next room gives the player their control and animation back
    /// (GameManager.OnNextLevelReady). Run by anything outliving the room, it played on into the next one, and its end
    /// gave the player control back in the middle of coming in.
    /// The game walks the local player up to the member (NPCControlBase.MovePlayer). Then come the clips the game plays
    /// as it picks up what lies on the ground, bending down, taking hold and standing up again, and the member is
    /// pulled up as the player takes hold. A hurt anywhere in it gives it up, as a hurt gives up the game's own pick-up
    /// of an item (CollectableItemPickup.CancelPickup, on HeroController.OnTakenDamage) and ends what a character is
    /// saying (InteractManager.OnHeroInterrupted, on HERO DAMAGED): given up before the player took hold, it leaves the
    /// member lying there for the next try. Going on, it played its clips over a player the hurt had already given
    /// their control and animation back to, and still pulled the member up from wherever the hurt threw them. The
    /// game tells of a hurt before the death it brings (HeroController.TakeDamage), so the hurt that knocks the player
    /// out gives it up before they go down, and nothing of it is left playing on them as they lie there.
    /// </summary>
    private sealed class PullUpByHand : MonoBehaviour {
        /// <summary>
        /// The interaction of the pick-up.
        /// </summary>
        private InteractEvents _interaction = null!;

        /// <summary>
        /// Pulls the member up, as the player takes hold of them.
        /// </summary>
        private Action _takeHold = null!;

        /// <summary>
        /// What is done once the taking is over, gone through or given up.
        /// </summary>
        private Action _over = null!;

        /// <summary>
        /// The hero of the local player while they are taking it, or null.
        /// </summary>
        private HeroController? _taker;

        /// <summary>
        /// The clips of the pick-up while they play, or null.
        /// </summary>
        private Coroutine? _pulling;

        /// <summary>
        /// Whether the local player is taking it right now, from the walk up to the member to standing up again, when
        /// it is not taken away. Taken away in the middle of the walk, it left the footsteps of the walk on until the
        /// next room (HeroController.ForceWalkingSound, which only the end of the walk turns off); taken away in the
        /// middle of the clips, it left the player without control and with their animation stopped.
        /// </summary>
        public bool IsTaken => _taker != null;

        /// <summary>
        /// Sets up the taking of the pick-up.
        /// </summary>
        /// <param name="interaction">The interaction of the pick-up.</param>
        /// <param name="takeHold">Pulls the member up, as the player takes hold of them.</param>
        /// <param name="over">What is done once the taking is over, gone through or given up.</param>
        public void Set(InteractEvents interaction, Action takeHold, Action over) {
            _interaction = interaction;
            _takeHold = takeHold;
            _over = over;
            interaction.StartingDialogue += Take;
            interaction.Interacted += () => _pulling = StartCoroutine(Pull());
        }

        /// <summary>
        /// The local player takes it, as the game starts to walk them up to the member.
        /// </summary>
        private void Take() {
            _taker = HeroController.instance;
            _taker.OnTakenDamage += GiveUp;
        }

        /// <summary>
        /// The clips of the game's pick-up, in its order and its times (GenericPickup.Pickup).
        /// </summary>
        private IEnumerator Pull() {
            var hero = _taker!;
            var animator = hero.animCtrl.animator;
            hero.StopAnimationControl();
            animator.Play(PickUpBendClipName);
            yield return new WaitForSeconds(PickUpReachTime);

            _takeHold();
            animator.Play(PickUpHoldClipName);
            yield return new WaitForSeconds(PickUpHoldTime);

            var rise = animator.GetClipByName(PickUpRiseClipName);
            animator.Play(rise);
            yield return new WaitForSeconds(rise.Duration);

            _pulling = null;
            End();
        }

        /// <summary>
        /// Gives the taking up, as the local player is hurt.
        /// </summary>
        private void GiveUp() {
            if (_pulling != null) {
                StopCoroutine(_pulling);
                _pulling = null;
            }

            End();
        }

        /// <summary>
        /// Ends the taking the way the game ends its own pick-up, giving the player their animation and control back,
        /// and turns off the footsteps of a walk given up in the middle, as the end of the walk would.
        /// </summary>
        private void End() {
            var hero = _taker!;
            _taker = null;
            hero.OnTakenDamage -= GiveUp;
            hero.ForceWalkingSound = false;
            hero.StartAnimationControl();
            _interaction.EndInteraction();
            _over();
        }

        /// <summary>
        /// Stops listening for a hurt once it goes with its room in the middle of the taking, which the next room ends
        /// for the player: their control and animation back, and the footsteps of a walk turned off
        /// (GameManager.OnNextLevelReady, HeroController.FinishedEnteringScene).
        /// </summary>
        private void OnDestroy() {
            if (_taker != null) {
                _taker.OnTakenDamage -= GiveUp;
            }
        }
    }

    /// <summary>
    /// Pulls up a member who lies knocked out as the local player takes hold of them (<see cref="PullUpByHand"/>): all
    /// of the hits that open a cocoon at once, which is how their game and those of the others hear of it.
    /// </summary>
    /// <param name="playerId">The member.</param>
    private void PullUpKnockedOut(ushort playerId) {
        if (!_rescueTargets.ContainsKey(playerId) || !_waitingMembers.TryGetValue(playerId, out var waiting) ||
            !_checkedMembers.Contains(playerId)) {
            return;
        }

        Logger.Info($"Pulling up player {playerId}, knocked out, by hand");
        waiting.OwnHits = RescueHits;
        TellOwnRescueHits(playerId, waiting);
    }

    /// <summary>
    /// Puts the cocoons of every waiting member in the room that the local player is standing in.
    /// </summary>
    private void ShowMemberCocoons() {
        foreach (var playerId in _waitingMembers.Keys.ToList()) {
            ShowMemberCocoon(playerId);
        }
    }

    /// <summary>
    /// Takes the body of a partner who lies in the cocoon shown here off the screen again, now that their character
    /// has been put in the room. Walking into the room where they lie shows the cocoon as soon as the room loads, but
    /// their character only comes a moment later, once the server has said who is already here, and it comes playing
    /// the last thing they did, which is their death. Nothing hid it after that, so their body stood beside their
    /// cocoon for the rest of the wait.
    /// </summary>
    /// <param name="player">The player whose character was just put in the room.</param>
    internal void HideCharacterOfPartnerInCocoon(ClientPlayerData player) {
        if (!_rescueTargets.TryGetValue(player.Id, out var target)) {
            return;
        }

        // One knocked out comes lying there, which is how they are shown, and is only let go of again by what hunts
        // players, which takes a character newly put in the room for one to go after
        if (target.KnockedOut) {
            Logger.Info($"{player.Username} came into view lying knocked out here, so nothing goes after them");
            LetGoOfLyingPartner(player.Id);

            return;
        }

        Logger.Info($"{player.Username} came into view lying in their cocoon here, so their body is hidden again");
        SetPartnerBodyHidden(player.Id, true);
    }

    /// <summary>
    /// Takes the body of a member off the screen while they are lying in their cocoon, and brings it back when
    /// they are not.
    ///
    /// Hidden the way the mod hides a player everywhere else: the animation is stopped and the sprite is replaced by
    /// one that cannot be seen. Nothing else about them is touched, so where they are, what they can be hit by and
    /// everything the rest of the mod knows about them stays exactly as it was.
    /// </summary>
    /// <param name="playerId">The player whose body it is.</param>
    /// <param name="hidden">Whether to take it off the screen.</param>
    private void SetPartnerBodyHidden(ushort playerId, bool hidden) {
        // Held off the screen whatever arrives for it in the meantime, before anything below can return early:
        // a character that is only put in the room after this is held off it as well
        if (hidden) {
            BodiesKeptHidden.TryAdd(playerId, 0);
        } else {
            BodiesKeptHidden.Remove(playerId);
        }

        if (!_playerData.TryGetValue(playerId, out var player)) {
            return;
        }

        var body = player.PlayerObject;
        if (body == null) {
            return;
        }

        if (hidden) {
            // Nothing should come looking for someone who is lying in a cocoon. Off the list, nothing chooses
            // them from here on; an enemy that had already chosen them is let go of them as well, as one is
            // when this game's own player goes down. Left holding them, it kept them for as long as they lay in
            // its sight, which is all of the wait: a boss went on striking the cocoon of the member it had
            // been fighting while the player still standing was right there. Done before their body is hidden,
            // so that it holds whatever becomes of that.
            LetGoOfLyingBody(body);

            AnimationEffect.HidePlayer(body);
            return;
        }

        var animator = body.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) {
            return;
        }

        PlayerTargetRegistry.RegisterRemotePlayer(body);

        // From here on any animation of theirs puts their own sprite back, so this only has to cover the player
        // who is put back on their feet and then stands perfectly still: their game would send nothing, and a
        // body that was taken off the screen for the wait would stay that way.
        var idle = animator.GetClipByName(IdleClipName);
        if (idle != null) {
            animator.Play(idle);
        }
    }

    /// <summary>
    /// Takes the body of a member who is lying down off the list of the players that creatures choose from, and lets
    /// go of them in a creature that had chosen them already, as for this game's own player going down.
    /// </summary>
    /// <param name="body">Their body.</param>
    private static void LetGoOfLyingBody(GameObject body) {
        PlayerTargetRegistry.UnregisterRemotePlayer(body);
        GamePatcher.ForgetPlayerAsTarget(body);
    }

    /// <summary>
    /// Lets go of a member lying knocked out here (<see cref="LetGoOfLyingBody"/>), whose body stays on the screen.
    /// </summary>
    /// <param name="playerId">The member.</param>
    private void LetGoOfLyingPartner(ushort playerId) {
        // Held off the list whatever puts them on it again in the meantime, like the end of a film of theirs
        BodiesLyingKnockedOut.Add(playerId);

        if (_playerData.TryGetValue(playerId, out var player) && player.PlayerObject != null) {
            LetGoOfLyingBody(player.PlayerObject);
        }
    }

    /// <summary>
    /// Whether an animation of a player is to be held back from their body because it is kept off the screen, which
    /// the animation would undo: their body would stand beside the cocoon they lie in. The first few held back each
    /// time are written down, since nothing else tells which animation came.
    /// </summary>
    /// <param name="playerId">The player the animation is of.</param>
    /// <param name="clipName">The name of the animation.</param>
    internal static bool HoldsBackAnimation(ushort playerId, string clipName) {
        if (!BodiesKeptHidden.TryGetValue(playerId, out var written)) {
            return false;
        }

        if (written < HeldBackAnimationLines) {
            BodiesKeptHidden[playerId] = written + 1;
            Logger.Info($"Kept the body of player {playerId} off the screen rather than play '{clipName}' on it");
        }

        return true;
    }

    /// <summary>
    /// Shows or takes away the cocoons of waiting members when the local player changes rooms.
    /// </summary>
    private void OnRescueSceneChanged() {
        try {
            foreach (var target in _rescueTargets.Values.ToList()) {
                if (SceneUtil.GetCurrentSceneName() != target.Scene) {
                    RemoveRescueTarget(target.PlayerId);
                }
            }

            // Those of members who were on their way to their bench, whose figures are gone with the room before
            foreach (var playerId in BodiesKeptHidden.Keys.Concat(BodiesLyingKnockedOut).ToList()) {
                if (!_rescueTargets.ContainsKey(playerId) && !_chaseHiddenMembers.Contains(playerId)) {
                    ForgetLyingBody(playerId);
                }
            }

            ShowMemberCocoons();
        } catch (Exception e) {
            LogRescueError(e);
        }
    }

    /// <summary>
    /// Forgets everything about a rescue when the loaded save is left, so that a cocoon of a member does not stay
    /// behind in the world and a member who is remembered as waiting cannot keep the next death of this player from
    /// waiting for a rescue of its own.
    /// </summary>
    private void ResetRescue() {
        if (_rescue is { Outcome: RescueOutcome.Waiting } rescue) {
            rescue.Outcome = RescueOutcome.Ended;
        }

        RemoveRescueTargets(true);
        RemoveOwnCocoon();
        foreach (var hidden in _chaseHiddenMembers.ToList()) {
            ForgetChaseDeath(hidden);
        }

        _chaseStandUps.Clear();
        _waitingMembers.Clear();
        _membersBeingPulledUp.Clear();
        _uiManager.CoopPrompt.Hide();
        BodiesKeptHidden.Clear();
        BodiesLyingKnockedOut.Clear();
    }

    /// <summary>
    /// Forgets what is known of the rescue of one member who is no longer in the save while others still are: their
    /// cocoon goes, and they no longer count as lying down for anyone. Whether the local player can still wait with
    /// the members who are left is asked again on the next frame (<see cref="UpdateRescue"/>).
    /// </summary>
    /// <param name="playerId">The member.</param>
    private void ForgetRescueOf(ushort playerId) {
        RemoveRescueTarget(playerId);
        ForgetChaseDeath(playerId);
        _waitingMembers.Remove(playerId);
        _membersBeingPulledUp.Remove(playerId);
        ForgetLyingBody(playerId);
    }

    /// <summary>
    /// Lets go of the body of a member that was held lying here, hidden or knocked out, as their figure goes out of the
    /// room: the next one put in a room for them is shown as they are then.
    /// </summary>
    /// <param name="playerId">The member.</param>
    private static void ForgetLyingBody(ushort playerId) {
        BodiesKeptHidden.Remove(playerId);
        BodiesLyingKnockedOut.Remove(playerId);
    }

    /// <summary>
    /// Takes the cocoon of a member out of the room again.
    /// </summary>
    /// <param name="playerId">The member lying in it.</param>
    /// <param name="standUp">Whether the member stands up here, so that their body is put back on the screen. Not for
    /// a member on their way to their bench: in their own game they lie there until it takes them away, and their
    /// body stood up beside the place their cocoon had been.</param>
    private void RemoveRescueTarget(ushort playerId, bool standUp = true) {
        if (!_rescueTargets.TryGetValue(playerId, out var target)) {
            return;
        }

        // Not the pick-up the local player is taking, which goes once the taking is over (PullUpByHand.IsTaken)
        if (target.Cocoon != null &&
            !(target.Cocoon.TryGetComponent<PullUpByHand>(out var pullUp) && pullUp.IsTaken)) {
            UnityEngine.Object.Destroy(target.Cocoon);
        }

        // One on their way to their bench is held as they lie until their figure is out of the room (ForgetLyingBody)
        if (standUp && target.KnockedOut) {
            // Never taken off the screen, so only back among the players that creatures go after once they stand,
            // as their own game shows them getting up
            BodiesLyingKnockedOut.Remove(target.PlayerId);
            if (_playerData.TryGetValue(target.PlayerId, out var player) && player.PlayerObject != null) {
                PlayerTargetRegistry.RegisterRemotePlayer(player.PlayerObject);
            }
        } else if (standUp) {
            // Whatever else took the cocoon away - they were pulled up, the fall of a boss stood them up, or this
            // player walked out of the room - their body belongs back on the screen
            SetPartnerBodyHidden(target.PlayerId, false);
        }

        _rescueTargets.Remove(playerId);
    }

    /// <summary>
    /// Takes the cocoons of every member out of the room again.
    /// </summary>
    /// <param name="standUp">Whether the members stand up here (see <see cref="RemoveRescueTarget"/>).</param>
    private void RemoveRescueTargets(bool standUp) {
        foreach (var playerId in _rescueTargets.Keys.ToList()) {
            RemoveRescueTarget(playerId, standUp);
        }
    }

    /// <summary>
    /// Logs a failure of a rescue once, so that a room does not fill the log with the same line.
    /// </summary>
    /// <param name="e">The exception.</param>
    private void LogRescueError(Exception e) {
        if (_rescueFailed) {
            return;
        }

        _rescueFailed = true;
        Logger.Error($"Could not hold a death for a rescue:\n{e}");
    }
}
