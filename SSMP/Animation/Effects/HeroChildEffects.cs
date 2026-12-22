using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using GlobalSettings;
using SSMP.Animation.Effects.Tools;
using SSMP.Hooks;
using SSMP.Util;
using SSMP.Internals;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The parts of the hero that only show while it does something - the thread of a taunt, the burst of a dash, the puff
/// of a wall jump, the glow of a charge - which the game switches on and off by themselves, beside the hero's own
/// animation. Only that animation reached the other players, so they saw the hero taunt without its thread, dash
/// without its burst and so on. Each of these parts is watched on the local hero, and a copy of it on the character of
/// the player it belongs to is switched on and off with it. The parts whose clip tells when they show go by the clips
/// of the character instead (<see cref="PartsByClips"/>), and are listed here only so that their copies are switched
/// off with the rest as a character leaves the room.
///
/// The parts that stay on until the game switches them off - the stand-in that a tool poses with, the glow of a song or
/// of a charge, the rage and the halo of a crest - are a look of the player, said with every update of theirs while any
/// is on, with what those with animations of their own play (see <see cref="ILook"/>). Said once as they changed, the
/// word that a stand-in was over could be lost on the way: the body of the player stayed hidden behind the stand-in,
/// frozen in its last pose, until another part changed; and a player who walked into the room saw none of them. The
/// parts that end by themselves are moments, said once as they start, as the flash of a slash is.
/// </summary>
internal class HeroChildEffects : AnimationEffect, ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays and shows for every player.
    /// </summary>
    public static readonly HeroChildEffects Instance = new();

    /// <summary>
    /// The watched parts, by their path under the hero, and the parts that go by the clips of the character (see
    /// <see cref="ByCharacterClips"/>). The place of a watched part in this list is what it is known by over the
    /// network. Left out are the parts that another effect already plays, the parts that
    /// could hurt, touch or be noticed by anything in the room (damagers, colliders, state machines),
    /// the parts that show or hide by what the local player has equipped, the parts of the local player's own view
    /// (the light around the hero and the dark of a room), and what the game shows when the hero is hit, which is for
    /// the player who was hit alone: the dark burst of a hit at low health, half a screen wide and drawn over
    /// everything, flashed on the other player's screen as if it were theirs.
    /// </summary>
    private static readonly string[] Paths = [
        "Effects/Taunt Thread",
        "Effects/Taunt Rings Flash",
        "Effects/Dash Burst",
        "Effects/Water Dash Burst",
        "Effects/air_sprint_effect",
        "Effects/Walldash Kickoff",
        "Effects/Wall Puff",
        "Effects/Backflip Puff",
        "Effects/Downspike Burst",
        "Effects/Can Bind Effect",
        "Effects/NA Charge",
        "Effects/NA Charged",
        "Effects/Super Jump Antic Effect L",
        "Effects/Super Jump Antic Effect R",
        "Effects/Super Jump Thread Loop",
        "Effects/Super Jump Thread",
        "Effects/Super Jump Charged",
        "Effects/Super Jump Extra Throw Effect",
        "Effects/Super Jump Extra Ground Effect",
        "Effects/Super Jump Catch Effect",
        "Effects/Hornet_harpoon_grab_effect",
        "Effects/Hornet_harpoon_throw_effect",
        "Effects/Hornet_harpoon_dash",
        "Effects/Harpoon Thread Ring/Thread",
        "Effects/Hunter SprintAttackBurst",
        "Effects/Wanderer DashCombo Burst",
        "Effects/Seafarer Kickoff Effect",
        "Effects/needle_art_charged_salt",
        "Effects/wall_launch_puff",
        "Effects/clamber_impact_effects",
        "Effects/Hornet_Wall_Scramble_Burst_Effect",
        "Effects/umbrella_updraftJump_fx",
        "Effects/Tool_wall_cling_effect",
        "Effects/Needolin Snap Effect",
        "Effects/Needolin Thread",
        "Effects/Swimp Bonk Effect",
        "Effects/Wall Bump/NeedleThrow Effect",
        "Effects/Wall Bump/Particle System",
        "Special Attacks/Sphere Flash",
        "Special Attacks/Silk Charge WallBonk/Slam Effect",
        "Special Attacks/Super Jump Needle Stick",
        "Special Attacks/Parry DashBurst",
        "Attacks/Shaman/Shaman_blade_cast_effect DashSlash",
        "Bind Effects/shaman_focus_halo",
        "Bind Effects/hornet_quick_bind_effect",
        "Tool Effects/Screw Activation Flash",
        "Tool Effects/Syringe Flash poison",
        "Tool Effects/Syringe Flash",
        "Tool Effects/Craft Flash",
        "Tool Effects/Craft Silk",
        "Tool Effects/QuickCraft Silk",
        "Tool Effects/Pt QuickCraft",
        "Tool Effects/Screw Attack Burst",
        "Tool Effects/Screw Burst",
        "Tool Effects/Extractor ChargedEffect",
        "Tool Effects/Linecaster Silk",
        "Tool Effects/Linecaster Nibble Effect",
        "Tool Effects/Linecaster Hook Effect",
        "Tool Effects/Scuttle Burst",
        "Tool Effects/Syringe Glow",
        "Tool Effects/Syringe Glow poison",
        "Tool Effects/Screw Attack Impact",
        "Tool Effects/Pt ScrewAttack Poison Trail",
        "Tool Effects/Pt ScrewAttack Poison Impact",
        AmplifyPath,
        AmplifyCopyPath,
        "Tool Effects/Rosary Cannon Point/Shoot Effect",

        // The stand-in that the game shows in place of the hero's own sprite for the tools that need a pose of their
        // own, what goes on top of it, and what those tools show around it
        StandInPath,
        "Tool Effects/Tool Hornet Poison Screw Attack",
        "Tool Effects/WebShot Effects/Gun Sprite",
        "Tool Effects/WebShot Effects/Spit Effect S",
        "Tool Effects/WebShot Effects/Spit Effect W",
        "Tool Effects/WebShot Effects/Flash S",
        "Tool Effects/WebShot_antic_effect",

        // What the crests of the beast and of the reaper show around the hero for a while after a bind, which the hero
        // makes as it wakes (see LatePaths), and the flash of the pearl that blocks a blow as it is ready again (USER
        // 12-17 "都加")
        WarriorRagePath,
        ReaperModePath,
        "Charm Effects/bubble_shield_refresh",

        // The line of the linecaster, slack as the lure flies and taut while it is in the water, from the hand to the
        // copy of the lure (see LinecasterLine)
        LinecasterLine.LoosePath,
        LinecasterLine.TautPath,

        // What the taunt with the rings shows with the pollip pouch worn (see PartsByClips)
        "Effects/Taunt Rings Flash Poison",
        "Effects/Pt Poison Ring Spurt",
        "Tool Effects/Ring Taunt Venom"
    ];

    /// <summary>
    /// The path of the glow of rage around the hero for a while after a bind with the crest of the beast, which the hero
    /// makes as it wakes, by the name Unity gives a copy.
    /// </summary>
    private const string WarriorRagePath = "crest_warrior_effects(Clone)";

    /// <summary>
    /// The path of the halo around the hero for 10 seconds after a bind with the crest of the reaper, which the hero
    /// makes as it wakes, by the name Unity gives a copy.
    /// </summary>
    private const string ReaperModePath = "crest_reaper_effects(Clone)";

    /// <summary>
    /// What is left out of the copy of a part, by its path and the names of its children: a glow of the crests that is
    /// larger than the screen, drawn for the hero's own player around them (31 by 39 units of the rage, 35 by 45 of the
    /// halo, against a view of 29 by 16), as the flash of a heal is (11-16 "我敷丝的时候我朋友那边会有一个很闪的白光").
    /// </summary>
    private static readonly Dictionary<string, string[]> LeftOutOfCopies = new() {
        [WarriorRagePath] = ["Rage Burst Effect (1)"],
        [ReaperModePath] = ["glow"]
    };

    /// <summary>
    /// The parts with a sound that goes on for as long as they show, which is the hero's own player's to hear: the
    /// crests' rage and halo, for 5 to 10 seconds. The copies show without it.
    /// </summary>
    private static readonly string[] Quiet = [WarriorRagePath, ReaperModePath];

    /// <summary>
    /// The path of the stand-in for the hero's own sprite: while it is on, the game hides the hero's own sprite.
    /// </summary>
    private const string StandInPath = "Tool Effects/Tool Hornet";

    /// <summary>
    /// The path of the glow around the hero while it plays the needolin with the tool that enlarges its range. The
    /// game plays every other song with a copy of it (<see cref="AmplifyCopyPath"/>), so that the glow of one song can
    /// still fade out while the next one starts.
    /// </summary>
    private const string AmplifyPath = "Tool Effects/Amplify_Effect";

    /// <summary>
    /// The copy of the glow of <see cref="AmplifyPath"/>, which the hero's song region makes in its Awake, next to it
    /// and under the name Unity gives a copy. That Awake can run after the watching starts.
    /// </summary>
    private const string AmplifyCopyPath = "Tool Effects/Amplify_Effect(Clone)";

    /// <summary>
    /// The path of the stand-in's gun for the tool that shoots silk, which shows with the stand-in alone: after a shot
    /// with the tool of the weaver the game leaves it on, on the last frame of its clip, while the hero shows again.
    /// </summary>
    private const string StandInGunPath = "Tool Effects/WebShot Effects/Gun Sprite";

    /// <summary>
    /// The parts that the game plays clips of its own on, whose copies play the same: the stand-in, what goes on top of
    /// it, the glow of the syringe, which goes from its wind-up to its hit by its clips, and the silk of the
    /// linecaster. The needles at the sides of a charging super jump, which end by a clip too, go by the clips of the
    /// character instead (see <see cref="PartsByClips"/>).
    /// </summary>
    private static readonly string[] WithClips = [
        StandInPath,
        "Tool Effects/Tool Hornet Poison Screw Attack",
        StandInGunPath,
        "Tool Effects/Syringe Glow",
        "Tool Effects/Syringe Glow poison",
        "Tool Effects/Linecaster Silk"
    ];

    /// <summary>
    /// The parts that the game leaves on after what they show is over, until they show it again: the flash of the
    /// cannon that shoots rosaries, the venom of a screw attack and the halo of the shaman's bind. They are moments
    /// like the parts that switch themselves off, as they would else be said for good after their first use.
    /// </summary>
    private static readonly string[] LeftOn = [
        "Tool Effects/Rosary Cannon Point/Shoot Effect",
        "Tool Effects/Pt ScrewAttack Poison Trail",
        "Tool Effects/Pt ScrewAttack Poison Impact",
        "Bind Effects/shaman_focus_halo"
    ];

    /// <summary>
    /// The value of the second byte of the word about a part that ends by itself: it is switched off or on.
    /// </summary>
    private const byte SwitchedOff = 0;

    /// <inheritdoc cref="SwitchedOff"/>
    private const byte SwitchedOn = 1;

    /// <summary>
    /// What is added to the place of a part in the look for a glow of a song that fades out now. The game fades it out
    /// by its animation "Disappear" and switches it off only after that, so by its being switched off alone the copy
    /// went off at once, and late (USER 11-01 "她装上蛛丝弦之后有时候我能看到她有这个道具的弹琴特效有时候看不到", c353ab79).
    /// </summary>
    private const byte FadesOut = 0x80;

    /// <summary>
    /// The state of the animator of a glow of a song in which it fades out, as the game plays it.
    /// </summary>
    private static readonly int DisappearState = Animator.StringToHash("Disappear");

    /// <summary>
    /// The hero whose parts are watched, for the copy of the glow of a song, which is watched as a song starts.
    /// </summary>
    private static Transform? _watchedHero;

    /// <summary>
    /// Sends the word about a part that ends by itself to the other players, for the copy of the glow of a song, which
    /// is watched as a song starts.
    /// </summary>
    private static Action<byte[]>? _send;

    /// <summary>
    /// Whether <see cref="OnStartedPerforming"/> hears the local hero start a song, and <see cref="OnPlay"/> the clips
    /// that animators play.
    /// </summary>
    private static bool _hearsHero;

    /// <summary>
    /// The watched parts that the game switches on together with a flash of the hero's whole sprite, by their path,
    /// with that flash.
    /// </summary>
    private static readonly Dictionary<string, Action<SpriteFlash>> Flashes = new() {
        ["Tool Effects/Syringe Flash"] = flash => flash.flashHealBlue(),
        ["Tool Effects/Syringe Flash poison"] = flash => flash.flashHealPoison()
    };

    /// <summary>
    /// The watched parts of the local hero, at the places of their paths.
    /// </summary>
    private static readonly LocalPart[] Local = Array.ConvertAll(Paths, _ => new LocalPart());

    /// <summary>
    /// Which places in <see cref="Paths"/> hold parts that go by the clips of the character instead, like the needles
    /// and threads of a super jump (see <see cref="PartsByClips"/>): they are neither watched nor sent. Their places
    /// stay, so that their copies go with the rest as a character leaves the room.
    /// </summary>
    private static readonly bool[] ByCharacterClips = MarkByCharacterClips();

    /// <summary>
    /// Marks the places of the parts that go by the clips of the character (see <see cref="ByCharacterClips"/>).
    /// </summary>
    private static bool[] MarkByCharacterClips() {
        var marks = new bool[Paths.Length];
        for (var i = 0; i < Paths.Length; i++) {
            marks[i] = Array.IndexOf(PartsByClips.Paths, Paths[i]) >= 0;
        }

        return marks;
    }

    /// <summary>
    /// Starts watching the parts of the local hero, which may be a new hero or the same one again.
    ///
    /// This runs when the game first asks for the hero, which can be while the hero is still being made: one of its
    /// own parts asks from its Awake, before the hero's own set-up has run. An exception thrown here comes out of
    /// that part's Awake and leaves the part unset.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    /// <param name="send">Sends the word about a part that ends by itself to the other players.</param>
    public static void Watch(HeroController hero, Action<byte[]> send) {
        foreach (var part in Local) {
            part.On = false;
            part.Animator = null;
        }

        // The transform of the object, not HeroController.transform: the hero keeps a field of that name that hides
        // the component's own, and fills it in only in its set-up. Read before that it is null, and the exception
        // it threw came out of the Awake of the down attack that asked for the hero first, which then never hooked
        // its hits: it bounced off nothing and struck nothing it has to strike itself, like the partner's cocoon.
        var heroTransform = hero.gameObject.transform;
        _watchedHero = heroTransform;
        _send = send;
        List<int>? late = null;
        for (var i = 0; i < Paths.Length; i++) {
            if (ByCharacterClips[i] || WatchPart(heroTransform, i, send) || Paths[i] == AmplifyCopyPath) {
                continue;
            }

            if (Paths[i].EndsWith(MadeAsItWakes, StringComparison.Ordinal)) {
                (late ??= []).Add(i);
            } else {
                Logger.Warn($"The hero has no part '{Paths[i]}' to show to other players");
            }
        }

        if (late != null) {
            MonoBehaviourUtil.Instance.StartCoroutine(WatchLate(heroTransform, late, send));
        }

        // The copy of the song glow, which HeroPerformanceRegion.Awake can make after this, is watched as songs start
        if (!_hearsHero) {
            _hearsHero = true;
            HeroPerformanceRegion.StartedPerforming += OnStartedPerforming;
            EventHooks.SpriteAnimatorPlay += OnPlay;
        }
    }

    /// <summary>
    /// The end of the name of a part that the hero makes as it wakes (HeroController.SpawnChildPrefab), by the name Unity
    /// gives a copy. The watching can start before that, while the hero is still being made.
    /// </summary>
    private const string MadeAsItWakes = "(Clone)";

    /// <summary>
    /// Watches the parts that the hero makes as it wakes a frame after the watching started, by which it has.
    /// </summary>
    private static IEnumerator WatchLate(Transform hero, List<int> parts, Action<byte[]> send) {
        yield return null;
        foreach (var index in parts) {
            if (hero == null || !WatchPart(hero, index, send)) {
                Logger.Warn($"The hero has no part '{Paths[index]}' to show to other players");
            }
        }
    }

    /// <summary>
    /// Watches one part of the local hero, when the hero has it.
    /// </summary>
    /// <param name="heroTransform">The transform of the local hero.</param>
    /// <param name="index">The place of the part in the watched parts.</param>
    /// <param name="send">Sends the word about a part that ends by itself to the other players.</param>
    /// <returns>Whether the hero has the part.</returns>
    private static bool WatchPart(Transform heroTransform, int index, Action<byte[]> send) {
        var part = heroTransform.Find(Paths[index]);
        if (part == null) {
            return false;
        }

        if (!part.TryGetComponent<HeroChildEffectWatcher>(out var watcher)) {
            watcher = part.gameObject.AddComponent<HeroChildEffectWatcher>();
        }

        watcher.Index = index;
        watcher.Toggled = (changed, on) => OnToggled(changed, on, send);

        var local = Local[index];
        local.Lasts = !EndsByItself(part.gameObject) && Array.IndexOf(LeftOn, Paths[index]) < 0;
        local.On = part.gameObject.activeInHierarchy;
        local.Animator = Array.IndexOf(WithClips, Paths[index]) >= 0 ? part.GetComponent<tk2dSpriteAnimator>() : null;
        return true;
    }

    /// <summary>
    /// Called as the local hero starts playing the needolin, right before the game switches on the glow of the song:
    /// watches the copy of the glow if it is not watched yet. The song region makes the copy in its Awake, which can
    /// come after <see cref="Watch"/>, and has made it by the time it plays a song.
    /// </summary>
    private static void OnStartedPerforming() {
        try {
            var hero = _watchedHero;
            var send = _send;
            if (hero == null || send == null) {
                return;
            }

            var part = hero.Find(AmplifyCopyPath);
            if (part == null ||
                part.TryGetComponent<HeroChildEffectWatcher>(out var watcher) && watcher.Toggled != null) {
                return;
            }

            var index = Array.IndexOf(Paths, AmplifyCopyPath);
            if (WatchPart(hero, index, send)) {
                Logger.Info($"The hero's part '{AmplifyCopyPath}' shows to other players from this song on");
            }
        } catch (Exception e) {
            Logger.Warn($"Could not watch the copy of the glow of a song: {e.Message}");
        }
    }

    /// <summary>
    /// Whether a part is a glow of a song that the game fades out now, which is while the routine that fades it runs.
    /// </summary>
    private static bool Fades(string path) {
        var region = HeroPerformanceRegion._instance;
        return region != null && path switch {
            AmplifyPath => region.endAmplifyEffectRoutineA != null,
            AmplifyCopyPath => region.endAmplifyEffectRoutineB != null,
            _ => false
        };
    }

    /// <summary>
    /// Called when a watched part of the local hero is switched on or off.
    /// </summary>
    private static void OnToggled(int index, bool on, Action<byte[]> send) {
        var part = Local[index];
        part.On = on;
        if (on) {
            part.Starts++;
        }

        if (!part.Lasts) {
            send([(byte) index, on ? SwitchedOn : SwitchedOff]);
        }
    }

    /// <summary>
    /// Called after a clip started playing (<see cref="EventHooks.SpriteAnimatorPlay"/>): counts it when a watched part
    /// of the local hero plays it, and notes the tint of the part, which goes by the pouch that poisons tools and by
    /// the tool that the part belongs to.
    /// </summary>
    private static void OnPlay(
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        foreach (var part in Local) {
            if (part.Animator is null || !ReferenceEquals(part.Animator, self)) {
                continue;
            }

            part.Plays++;
            part.Poisoned = Gameplay.PoisonPouchTool.IsEquipped;
            part.TintTool = self.TryGetComponent<PoisonTintBase>(out var tint) && tint.ReadFromTool != null
                ? tint.ReadFromTool.name
                : "";
            return;
        }
    }

    /// <summary>
    /// The watched parts of the local hero that are on and stay on: for each, its place in <see cref="Paths"/>, with
    /// <see cref="FadesOut"/> added for a glow that fades out, and how many times it was switched on, counted round, so
    /// that the copy of one that the game switched off and on again between two updates starts over; and for one that
    /// plays clips of its own, what it plays (see <see cref="ClipPlay"/>) and its tint. Three of those at most are on
    /// at once, for a tool that poses with the stand-in, of less than 60 bytes each: well within what a look carries.
    /// </summary>
    public byte[]? LocalLook() {
        if (!Array.Exists(Local, part => part.On && part.Lasts)) {
            return null;
        }

        var standsIn = Local[Array.IndexOf(Paths, StandInPath)].On;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < Local.Length; i++) {
            var part = Local[i];
            if (!part.On || !part.Lasts || Paths[i] == StandInGunPath && !standsIn) {
                continue;
            }

            writer.Write((byte) (i | (Fades(Paths[i]) ? FadesOut : 0)));
            writer.Write(part.Starts);
            if (Array.IndexOf(WithClips, Paths[i]) >= 0) {
                ClipPlay.Of(part.Animator, part.Plays).Write(writer);
                writer.Write(part.Poisoned);
                writer.Write(part.TintTool);
            }
        }

        writer.Flush();
        return stream.Length > 0 ? stream.ToArray() : null;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The word about a part that ends by itself, as it was switched on, or as the game switched it off before its end.
    /// </remarks>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not [var index, var change]) {
            return;
        }

        if (change == SwitchedOff) {
            SwitchOff(playerObject, Paths[index]);
            return;
        }

        if (CopyOf(playerObject, Paths[index]) is { } part) {
            Restart(part);
        }

        if (Flashes.TryGetValue(Paths[index], out var flash) &&
            playerObject.TryGetComponent<SpriteFlash>(out var spriteFlash)) {
            flash(spriteFlash);
        }
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (!playerObject.TryGetComponent<HeroPartsShown>(out var shown)) {
            shown = playerObject.AddComponent<HeroPartsShown>();
        }

        shown.Said++;
        var changed = false;
        try {
            using var stream = new MemoryStream(info);
            using var reader = new BinaryReader(stream);
            while (stream.Position < stream.Length) {
                changed |= ShowPart(playerObject, shown, reader);
            }
        } catch (IOException) {
            // A look cut short
            return;
        }

        SwitchOffUnsaid(playerObject, shown, changed);
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (playerObject.TryGetComponent<HeroPartsShown>(out var shown)) {
            shown.Said++;
            SwitchOffUnsaid(playerObject, shown, false);
        }
    }

    /// <summary>
    /// Shows on the character of another player one part of their look (see <see cref="LocalLook"/>): switched on from
    /// its start when it was not on, or was switched on again since; and playing what theirs plays, from where theirs
    /// is in it, when theirs started a clip since. A copy that is on goes on as it is.
    /// </summary>
    /// <returns>Whether the part was switched on.</returns>
    private static bool ShowPart(GameObject playerObject, HeroPartsShown shown, BinaryReader reader) {
        var said = reader.ReadByte();
        var starts = reader.ReadByte();
        var index = said & ~FadesOut;
        var path = Paths[index];

        var part = shown.Parts[index];
        var starting = part == null || part.Starts != starts;
        if (starting) {
            shown.Parts[index] = part = new HeroPartsShown.Part(CopyOf(playerObject, path), starts);
            if (part.Copy != null) {
                Restart(part.Copy);
            }
        }

        part!.Said = shown.Said;
        if (Array.IndexOf(WithClips, path) >= 0) {
            var play = ClipPlay.Read(reader);
            var poisoned = reader.ReadBoolean();
            var tintTool = reader.ReadString();
            if (play.Count != part.Plays && part.Copy != null) {
                part.Plays = play.Count;
                PlayClip(part.Copy, path, play, poisoned, tintTool);
            }
        }

        if ((said & FadesOut) != 0 && !part.FadesOut && part.Copy != null) {
            part.FadesOut = true;
            part.Copy.GetComponent<Animator>().Play(DisappearState);
        }

        return starting;
    }

    /// <summary>
    /// Plays on the copy of a part what the part of the other player plays, in the tint that theirs has.
    /// </summary>
    private static void PlayClip(GameObject copy, string path, ClipPlay play, bool poisoned, string tintToolName) {
        var tintTool = tintToolName.Length > 0 ? ToolItemManager.GetToolByName(tintToolName) as ToolItem : null;
        foreach (var tint in copy.GetComponentsInChildren<PoisonTintBase>(true)) {
            if (tintTool != null) {
                tint.ReadFromTool = tintTool;
            }

            tint.SetPoisoned(poisoned);
        }

        if (!play.PlayOn(copy.GetComponent<tk2dSpriteAnimator>()) && play.Clip.Length > 0) {
            Logger.Warn($"The part '{path}' has no clip '{play.Clip}' to play");
        }
    }

    /// <summary>
    /// Switches off the parts on the character of another player that their newest look does not say, and shows or
    /// hides its own sprite in the same frame, as the stand-in came or went.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    /// <param name="shown">The parts that are on there.</param>
    /// <param name="changed">Whether the look switched a part on.</param>
    private static void SwitchOffUnsaid(GameObject playerObject, HeroPartsShown shown, bool changed) {
        for (var i = 0; i < shown.Parts.Length; i++) {
            if (shown.Parts[i] is not { } part || part.Said == shown.Said) {
                continue;
            }

            shown.Parts[i] = null;
            changed = true;
            if (part.Copy != null) {
                part.Copy.SetActive(false);
            }
        }

        if (changed) {
            ShowBodyUnlessHidden(playerObject);
        }
    }

    /// <summary>
    /// Switches off every copied part on the character of another player and shows its own sprite, for a character
    /// that leaves the room: it may come back, or be used for another player, long after the change that would have
    /// switched its parts off.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    public static void ResetCopies(GameObject playerObject) {
        Instance.End(playerObject);
        foreach (var path in Paths) {
            SwitchOff(playerObject, path);
        }

        ShowBodyUnlessHidden(playerObject);
    }

    /// <summary>
    /// Switches the copy of a part on the character of another player off, if there is one.
    /// </summary>
    private static void SwitchOff(GameObject playerObject, string path) {
        var copy = playerObject.transform.Find(path);
        if (copy != null && copy.gameObject.activeSelf) {
            copy.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Hides the own sprite of the character of another player while the game hides the hero's own sprite there - while
    /// the copy of the stand-in is on, which shows in its place, while a creature holds them or the room has them (see
    /// <see cref="HeroHidden"/>), while the room shows them by a figure of its own (see
    /// <see cref="HeroRoomFigure"/>), while the curse of a bind shows in its place (see
    /// <see cref="Bind.ShowsCurse"/>), and while the whip of a lash pulls them in (see <see cref="WitchLash"/>) - and
    /// shows it otherwise.
    /// </summary>
    internal static void ShowBodyUnlessHidden(GameObject playerObject) {
        if (!playerObject.TryGetComponent<MeshRenderer>(out var body)) {
            return;
        }

        var standIn = playerObject.transform.Find(StandInPath);
        body.enabled = (standIn == null || !standIn.gameObject.activeSelf) && !HeroHidden.IsHidden(playerObject) &&
                       !HeroRoomFigure.IsShown(playerObject) && !Bind.ShowsCurse(playerObject) &&
                       !WitchLash.Shows(playerObject);
    }

    /// <summary>
    /// Switches a copied part on from its start, the way the game switches its own part on.
    /// </summary>
    internal static void Restart(GameObject part) {
        part.SetActive(false);
        part.SetActive(true);

        // The game plays the animation of a part that does not end by itself right after switching it on; a part that
        // does end by itself plays it from the start as it is switched on, which this repeats harmlessly
        if (part.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
            animator.PlayFromFrame(0);
        }
    }

    /// <summary>
    /// Whether a part switches itself off when it is done, rather than being switched off by the game.
    /// </summary>
    internal static bool EndsByItself(GameObject part) {
        return part.GetComponent<DeactivateAfter2dtkAnimation>() ||
               part.GetComponent<DeactivateAfterDelay>() ||
               part.GetComponent<DisableAfterTime>() ||
               part.GetComponent<SimpleFadeOut>() ||
               part.GetComponent<ParticleSystemAutoDisable>() ||
               part.GetComponent<ParticleSystemAutoDeactivate>();
    }

    /// <summary>
    /// The copy of a part of the hero on the character of another player, for a creature that looks for it there, like
    /// the place under the hero that one is drawn to as it is extracted from (see CoopSave.OwnExtracts), made from the
    /// local hero's part when there is none yet, or null when the local hero has no such part.
    ///
    /// Such a part is not one of the watched parts. The copy is on or off as the local part is, and nothing on it hurts
    /// or is hit: a damager on it would strike the creatures here as if this game's player had.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    /// <param name="path">The path of the part under the hero.</param>
    public static GameObject? GetFigurePart(GameObject playerObject, string path) {
        var part = HeroCopies.PartOn(playerObject, path, out var made);
        if (part == null || !made) {
            return part;
        }

        foreach (var damager in part.GetComponentsInChildren<DamageEnemies>(true)) {
            Object.DestroyImmediate(damager);
        }

        foreach (var collider in part.GetComponentsInChildren<Collider2D>(true)) {
            Object.DestroyImmediate(collider);
        }

        part.SetActive(HeroController.instance.transform.Find(path).gameObject.activeSelf);
        return part;
    }

    /// <summary>
    /// The copy of a watched part on the character of another player (see <see cref="HeroCopies.PartOn"/>). A new one
    /// loses what of the part is for the hero's own player alone, and a line of the linecaster is aimed.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    /// <param name="path">The path of the part under the hero.</param>
    /// <returns>The copy, or null when the hero has no such part.</returns>
    private static GameObject? CopyOf(GameObject playerObject, string path) {
        var copy = HeroCopies.PartOn(playerObject, path, out var made);
        if (copy == null || !made) {
            return copy;
        }

        if (LeftOutOfCopies.TryGetValue(path, out var leftOut)) {
            foreach (var name in leftOut) {
                var part = copy.transform.Find(name);
                if (part != null) {
                    Object.DestroyImmediate(part.gameObject);
                }
            }
        }

        if (Array.IndexOf(Quiet, path) >= 0) {
            foreach (var sound in copy.GetComponentsInChildren<AudioSource>(true)) {
                sound.mute = true;
            }
        }

        if (path is LinecasterLine.LoosePath or LinecasterLine.TautPath) {
            copy.AddComponent<LinecasterLine>().Character = playerObject;
        }

        return copy;
    }

    /// <summary>
    /// A watched part of the local hero.
    /// </summary>
    private sealed class LocalPart {
        /// <summary>
        /// Whether it is on.
        /// </summary>
        public bool On;

        /// <summary>
        /// Whether it stays on until the game switches it off, and so is said with every update while it is.
        /// </summary>
        public bool Lasts;

        /// <summary>
        /// How many times it was switched on, counted round.
        /// </summary>
        public byte Starts;

        /// <summary>
        /// Its animator, for a part that the game plays clips of its own on (see <see cref="WithClips"/>).
        /// </summary>
        public tk2dSpriteAnimator? Animator;

        /// <summary>
        /// How many clips it started, counted round.
        /// </summary>
        public byte Plays;

        /// <summary>
        /// Whether it was poisoned as it started the last of them, and the name of the tool whose tint it had then, or
        /// nothing for none.
        /// </summary>
        public bool Poisoned;

        /// <inheritdoc cref="Poisoned"/>
        public string TintTool = "";
    }

    /// <summary>
    /// How many parts are watched, for <see cref="HeroPartsShown"/>.
    /// </summary>
    internal static int Count => Paths.Length;
}

/// <summary>
/// The parts of the hero that stay on until the game switches them off and are on now on the character of another
/// player, as that player last said, for <see cref="HeroChildEffects"/>.
/// </summary>
internal class HeroPartsShown : MonoBehaviour {
    /// <summary>
    /// One part that is on.
    /// </summary>
    internal sealed class Part(GameObject? copy, byte starts) {
        /// <summary>
        /// The copy of the part, or null when the hero has no such part.
        /// </summary>
        public readonly GameObject? Copy = copy;

        /// <summary>
        /// How many times the player's part had been switched on when the copy was.
        /// </summary>
        public readonly byte Starts = starts;

        /// <summary>
        /// How many clips the player's part had started when the copy last started one, or -1 before it did.
        /// </summary>
        public int Plays = -1;

        /// <summary>
        /// Whether the copy fades out, for a glow of a song.
        /// </summary>
        public bool FadesOut;

        /// <summary>
        /// The last look that said the part (see <see cref="HeroPartsShown.Said"/>).
        /// </summary>
        public int Said;
    }

    /// <summary>
    /// The parts that are on, at the places of the watched parts.
    /// </summary>
    [NonSerialized]
    public readonly Part?[] Parts = new Part?[HeroChildEffects.Count];

    /// <summary>
    /// How many looks of the player were taken: what the newest of them did not say goes.
    /// </summary>
    [NonSerialized]
    public int Said;
}

/// <summary>
/// Watches one part of the local hero for being switched on and off, for <see cref="HeroChildEffects"/>.
/// </summary>
internal class HeroChildEffectWatcher : MonoBehaviour {
    /// <summary>
    /// The index of the part in the watched parts.
    /// </summary>
    [NonSerialized]
    public int Index;

    /// <summary>
    /// Called with the index of the part and whether it is on. Not serialized, so a copy of the part made for another
    /// player's character, which has this component too, watches nothing.
    /// </summary>
    [NonSerialized]
    public Action<int, bool>? Toggled;

    private void OnEnable() {
        Toggled?.Invoke(Index, true);
    }

    private void OnDisable() {
        Toggled?.Invoke(Index, false);
    }
}
