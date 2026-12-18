using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Shows the things that the partner's tools throw and spawn. Each copy starts where the thrower's own thing was a
/// moment after it came out, moving the way it moved, and then runs as the game runs it: it flies, bounces, sticks and
/// bursts. What only the thrower's game can know of - what the thing touched there, what hit it, what broke it - comes
/// from there as it happens. A copy is only there to be seen: see <see cref="ToolCopies"/> for all it is kept out of.
/// With PvP on, the copies of the pins and the tacks also hurt the local player (see <see cref="PvpDamageOf"/>), and a
/// tack that hurts breaks in every game (see <see cref="BreakAsItHurt"/>). A thing that any player can take, the local
/// player takes here as their own (see <see cref="Taken"/>).
/// </summary>
internal class ThrownTool : BaseAttackTool {
    /// <summary>
    /// The copies that are out, by the character of the player who threw them and the number the thrower gave them.
    /// </summary>
    private static readonly Dictionary<(int Player, byte Id), RemoteToolCopy> Copies = new();

    /// <summary>
    /// The other players, by their numbers (set by AnimationManager): a thing that hurt or that the local player took is
    /// told to the game of its thrower by the thrower's number, and the local player's own number is the one not among
    /// them, nor among those who left (see <see cref="IsOwnNumber"/>).
    /// </summary>
    internal static Dictionary<ushort, Game.Client.ClientPlayerData>? Players;

    /// <summary>
    /// The things of other players that hurt the local player and broke here, by the character of the thrower and the
    /// number the thrower gave them: the thrower's number, and when their game was last told. Told again while the list
    /// of what is out in the thrower's game still has the thing, as the word can get lost on the way.
    /// </summary>
    private static readonly Dictionary<(int Player, byte Id), (ushort Thrower, float At)> HurtTold = new();

    /// <summary>
    /// The things of other players that the local player took here, by the character of the thrower and the number the
    /// thrower gave them: the thrower's number, when their game was last told, and whether the thing was struck rather
    /// than touched. Told again while the list of what is out in the thrower's game still has the thing and no change
    /// of it came since, as the word can get lost on the way (see ToolCopyRules.GetTakeRule).
    /// </summary>
    private static readonly Dictionary<(int Player, byte Id), (ushort Thrower, float At, bool Struck)> TakenTold =
        new();

    /// <summary>
    /// The seconds that a new copy is kept whatever the list of what is out says, and that the thrower's game has to
    /// break a thing that hurt the local player before it is told again.
    /// </summary>
    private const float LiveListGrace = 1.5f;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo == null || effectInfo.Length < 2) {
            return;
        }

        try {
            using var reader = new BinaryReader(new MemoryStream(effectInfo));
            var kind = (ToolMessageKind) reader.ReadByte();
            var key = (playerObject.GetInstanceID(), reader.ReadByte());
            switch (kind) {
                case ToolMessageKind.Spawn:
                    Spawn(playerObject, key, reader);
                    break;
                case ToolMessageKind.State:
                    ChangeState(key, reader);
                    break;
                case ToolMessageKind.Hit:
                    LandHit(key, reader.ReadByte());
                    break;
                case ToolMessageKind.Motion:
                    Move(key, reader);
                    break;
                case ToolMessageKind.Break:
                    var how = reader.ReadByte();
                    if (Copies.TryGetValue(key, out var broken) && broken != null) {
                        ToolCopyRules.GetState(broken.PrefabName)?.Break(broken.gameObject, how);
                        Logger.Info(
                            $"[Tools] The copy of the partner's '{broken.PrefabName}' ({key.Item2}) breaks ({how}) as " +
                            $"the partner's did; {DescribePictures(broken.gameObject)}"
                        );
                    }

                    break;
                case ToolMessageKind.End:
                    if (Copies.TryGetValue(key, out var copy) && copy != null) {
                        if (ToolCopyRules.AsInTheGame.Contains(copy.PrefabName)) {
                            Logger.Info(
                                $"[Tools] The partner's '{copy.PrefabName}' ({key.Item2}) is gone, and its copy here " +
                                "goes when it is done"
                            );
                        } else {
                            var drawn = SaysPictures(copy.PrefabName)
                                ? $"; it was drawn as {DescribePictures(copy.gameObject)}"
                                : "";
                            Logger.Info(
                                $"[Tools] The copy of the partner's '{copy.PrefabName}' ({key.Item2}) goes, as the " +
                                $"partner's is gone{drawn}"
                            );
                            Object.Destroy(copy.gameObject);
                        }
                    }

                    Copies.Remove(key);
                    break;
                case ToolMessageKind.Beam:
                    BeamShot.Play(playerObject, reader);
                    break;
                case ToolMessageKind.Imbue:
                    ImbuedNail.Play(playerObject, reader);
                    break;
                case ToolMessageKind.LiveList:
                    KeepLive(playerObject, reader);
                    break;
                case ToolMessageKind.Lantern:
                    WispLantern.Keep(playerObject, reader.ReadByte() == 1);
                    break;
                case ToolMessageKind.HurtBy:
                    // Every game hears it; only the thrower's breaks the thing
                    if (IsOwnNumber(reader.ReadUInt16())) {
                        ToolCopies.BreakHurting(key.Item2);
                    }

                    break;
                case ToolMessageKind.TakenBy:
                    // Every game hears it: the thrower's has the thing taken by the player who sends it, and every
                    // other one no longer lets its own player take the copy
                    var thrower = reader.ReadUInt16();
                    var struck = reader.ReadByte() == 1;
                    if (IsOwnNumber(thrower)) {
                        ToolCopies.GiveTo(key.Item2, playerObject, struck);
                    } else {
                        TakenElsewhere(thrower, key.Item2);
                    }

                    break;
            }
        } catch (IOException) {
            Logger.Warn("Could not read a message about a tool of the partner");
        } catch (Exception e) {
            Logger.Warn($"Could not show a tool of the partner: {e.Message}");
        }
    }

    /// <summary>
    /// Makes the copy of a thing that the partner threw.
    /// </summary>
    private void Spawn(GameObject playerObject, (int, byte) key, BinaryReader reader) {
        var spawn = ToolMessages.ReadSpawn(reader);

        // A thing whose state goes all the time sends this again and again, for a copy that is already there; any
        // other copy under the number is of a thing that is gone, whose end got lost on the way
        if (Copies.TryGetValue(key, out var old) && old != null && old.PrefabName == spawn.PrefabName &&
            ToolCopyRules.GetStreamInterval(spawn.PrefabName) > 0f) {
            spawn.Snapshot.ApplyTo(old.gameObject);
            var scale = old.transform.localScale;
            old.transform.localScale = new Vector3(spawn.Scale.x, spawn.Scale.y, scale.z);
            if (spawn.Extra.Length > 0) {
                ToolCopyRules.GetState(spawn.PrefabName)?.Apply(old.gameObject, spawn.Extra);
            }

            return;
        }

        var prefab = ToolCopyRules.LetOutByTracked.Contains(spawn.PrefabName)
            ? ToolCopies.FindLetOutPrefab(spawn.PrefabName)
            : ToolCopies.FindPrefab(spawn.PrefabName);
        if (prefab == null) {
            Logger.Warn($"There is no tool thing '{spawn.PrefabName}' to show for the partner");
            return;
        }

        // A number comes round again only long after the thing that had it is gone
        if (old != null) {
            Object.Destroy(old.gameObject);
        }

        var copy = HeroCopies.Make(
            ToolCopies.GetCopyPrefab(prefab),
            playerObject,
            new Vector3(spawn.Snapshot.Position.x, spawn.Snapshot.Position.y, spawn.Z),
            Quaternion.Euler(0f, 0f, spawn.Snapshot.Rotation)
        );
        copy.name = prefab.name;
        copy.transform.localScale = new Vector3(spawn.Scale.x, spawn.Scale.y, prefab.transform.localScale.z);

        var marker = copy.AddComponentIfNotPresent<RemoteToolCopy>();
        marker.Poisoned = spawn.Poisoned;
        marker.Thrower = playerObject;
        marker.FromThrower = true;
        marker.Id = key.Item2;
        marker.PrefabName = spawn.PrefabName;
        marker.SpawnTime = Time.time;
        marker.Destroyed = gone => {
            if (Copies.TryGetValue(key, out var current) && current == gone) {
                Copies.Remove(key);
            }
        };

        copy.SetActive(true);
        ToolCopies.PrepareCopy(copy, spawn.PrefabName, spawn.Poisoned, playerObject);
        if (PvpDamageOf(spawn.PrefabName) is { } damage && SetDamageHeroState(copy, damage) is { } hurting &&
            ToolCopyRules.GetBreakOnHurt(spawn.PrefabName) is { } breaking) {
            hurting.HeroDamaged += () => BreakAsItHurt(marker, key, breaking);
        }

        var state = ToolCopyRules.GetState(spawn.PrefabName);
        state?.PrepareCopy(copy, playerObject, spawn.Poisoned);
        ToolCopies.LeaveToThrower(copy, spawn.PrefabName, marker);
        spawn.Snapshot.ApplyTo(copy);
        if (spawn.Extra.Length > 0) {
            state?.Apply(copy, spawn.Extra);
        }

        if (spawn.Follows) {
            copy.AddComponent<FollowPlayer>().Follow(playerObject.transform, spawn.Offset);
        }

        if (!ToolCopyRules.AsInTheGame.Contains(spawn.PrefabName)) {
            TeammateEffects.Faint(
                copy,
                copy.TryGetComponent<Rigidbody2D>(out _) || copy.TryGetComponent<tk2dBaseSprite>(out _)
            );
        }

        Copies[key] = marker;
        var place = copy.transform.position;
        var pictures = SaysPictures(spawn.PrefabName);
        Logger.Info(
            $"[Tools] The copy of the partner's '{spawn.PrefabName}' ({key.Item2}) comes out at ({place.x:0.00}, " +
            $"{place.y:0.00}, z {place.z:0.000}), scale ({spawn.Scale.x:0.00}, {spawn.Scale.y:0.00}), turned " +
            $"{spawn.Snapshot.Rotation:0}, poisoned: {spawn.Poisoned}" + (pictures ? $"; {DescribePictures(copy)}" : "")
        );
        if (pictures) {
            SayPicturesLater(copy, $"The copy of the partner's '{spawn.PrefabName}' ({key.Item2})");
        }
    }

    /// <summary>
    /// The masks that the copy of a thing hurts the local player by with PvP on, where the teams have it so, by the name
    /// of its prefab: the straight pin, the three pins, the long pin and the tacks, by their settings, as their own
    /// copies did before ToolCopies followed them (b3f1f76; USER 12-07 "如果要维护pvp的话这很显然得在开pvp的时候留着").
    /// Null for every other thing, which never hurt a player. A tack that hurt breaks in every game (see
    /// <see cref="BreakAsItHurt"/>); a pin flies on, as it hurts only while it flies: one that sticks switches its box
    /// off.
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    private byte? PvpDamageOf(string prefabName) => prefabName switch {
        "Tool Pin" => ServerSettings.StraightPinDamage,
        "Tool TriPin" => ServerSettings.ThreefoldPinDamage,
        "Fisherpin" => ServerSettings.LongpinDamage,
        "Tool Tack" => ServerSettings.TacksDamage,
        _ => null
    };

    /// <summary>
    /// Breaks the copy of a thing that just hurt the local player, and tells the thrower's game, which breaks theirs
    /// and so every other copy (USER 12-08 "扎到人就在所有人那边碎吧"; see ToolCopyRules.GetBreakOnHurt). The copy is no
    /// longer the thrower's to change: it breaks and goes by itself, and what their game sends of it after this would
    /// only break it again.
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="key">The character of the thrower and the number the thrower gave the thing.</param>
    /// <param name="breaking">The state machine and the event that break it.</param>
    private static void BreakAsItHurt(
        RemoteToolCopy copy,
        (int Player, byte Id) key,
        (string Fsm, string Event) breaking
    ) {
        if (Copies.TryGetValue(key, out var current) && current == copy) {
            Copies.Remove(key);
        }

        ToolCopies.BreakCopy(copy, breaking);
        var thrower = copy.Thrower != null ? NumberOf(copy.Thrower) : null;
        if (thrower is { } number) {
            ToolCopies.TellHurt(key.Id, number);
            HurtTold[key] = (number, Time.time);
        }

        Logger.Info(
            $"[Tools] The copy of the partner's '{copy.PrefabName}' ({key.Id}) hurt this player and breaks, " +
            (thrower != null ? "and the partner's game is told to break theirs" : "but its thrower is not known here")
        );
    }

    /// <summary>
    /// Tells the thrower's game that the local player takes the thing whose copy this is, for theirs to be taken by this
    /// player there as well, and so every other copy (see ToolCopies.GiveTo; USER 12-18 "按1"). The copy is this player's
    /// from here and no longer the thrower's to change: what their game sends of it after this would take it again.
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="struck">Whether this player struck it rather than touched it.</param>
    public static void Taken(RemoteToolCopy copy, bool struck) {
        var key = (copy.Thrower!.GetInstanceID(), copy.Id);
        if (Copies.TryGetValue(key, out var current) && current == copy) {
            Copies.Remove(key);
        }

        var thrower = NumberOf(copy.Thrower);
        if (thrower is { } number) {
            ToolCopies.TellTaken(copy.Id, number, struck);
            TakenTold[key] = (number, Time.time, struck);
        }

        var place = copy.transform.position;
        Logger.Info(
            $"[Tools] This player takes the partner's '{copy.PrefabName}' ({copy.Id}) by a " +
            $"{(struck ? "strike" : "touch")} at ({place.x:0.00}, {place.y:0.00}), as their own, " +
            (thrower != null ? "and the partner's game is told" : "but its thrower is not known here")
        );
    }

    /// <summary>
    /// Has the copy of a thing of another player that a third player took no longer be taken by the local player: the
    /// third player's word came first, and the copy shows the take when the thrower's game sends it (see
    /// ToolCopies.GiveTo). A copy that the local player took already is no longer among the copies.
    /// </summary>
    /// <param name="thrower">The number of the thrower.</param>
    /// <param name="id">The number the thrower gave the thing.</param>
    private static void TakenElsewhere(ushort thrower, byte id) {
        if (Players == null || !Players.TryGetValue(thrower, out var player) || player.PlayerObject == null ||
            !Copies.TryGetValue((player.PlayerObject.GetInstanceID(), id), out var copy) || copy == null) {
            return;
        }

        copy.TakenElsewhere = true;
        Logger.Info(
            $"[Tools] Another player took the partner's '{copy.PrefabName}' ({id}) in their game, so this player can " +
            "no longer take its copy"
        );
    }

    /// <summary>
    /// The numbers of the players who left while this player is connected: the local player's own number is never
    /// among them, and their things no longer reach this game.
    /// </summary>
    private static readonly HashSet<ushort> GoneNumbers = [];

    /// <summary>
    /// Whether a number is the local player's own: not one of another player who is here, nor of one who left. A word
    /// meant for the thrower of a thing whose thrower left as it was on its way is the thrower's alone, and a game that
    /// took the number not to be another's would take the thing for one of its own of the same number (review of
    /// 337164f9).
    /// </summary>
    private static bool IsOwnNumber(ushort number) {
        return Players != null && !Players.ContainsKey(number) && !GoneNumbers.Contains(number);
    }

    /// <summary>
    /// Notes the number of a player who left, which is never the local player's own while they are connected.
    /// </summary>
    public static void NoteGone(ushort number) {
        GoneNumbers.Add(number);
    }

    /// <summary>
    /// Forgets the numbers of the players who left, as the local player connects anew: their own number may be one
    /// of them now.
    /// </summary>
    public static void ForgetGone() {
        GoneNumbers.Clear();
    }

    /// <summary>
    /// The number of the player whose character it is, or null for none known here.
    /// </summary>
    private static ushort? NumberOf(GameObject character) {
        if (Players == null) {
            return null;
        }

        foreach (var player in Players.Values) {
            if (player.PlayerObject == character) {
                return player.Id;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the log says what the pictures of a thing, or of its copy, are drawn from. Not for a thing whose state
    /// goes all the time: the wisps of a lantern, with a score of pictures each, come out every few seconds for as long
    /// as an enemy is near, and said each time they would take some 18 KB of the log a wisp.
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    internal static bool SaysPictures(string prefabName) {
        return ToolCopyRules.GetStreamInterval(prefabName) <= 0f;
    }

    /// <summary>
    /// How long after it comes out a copy is described again: a mod that colours what is drawn, like Player Color,
    /// chooses the material of an object as it is first drawn, after it came out.
    /// </summary>
    private const float DescribedAgainAfter = 0.3f;

    /// <summary>
    /// Says again what the pictures of a copy, or of the local player's own thing, are drawn from, a moment after it
    /// came out, if it is still there. The spike ball looked wrong only some of the times it was thrown (USER 10-31:
    /// "刺团并不是每次都花的，而是某几次花"), so a throw that looks wrong is told apart from the others by what it was
    /// drawn with.
    /// </summary>
    /// <param name="copy">The copy, or the local player's thing.</param>
    /// <param name="what">What it is, as the log names it.</param>
    internal static void SayPicturesLater(GameObject copy, string what) {
        MonoBehaviourUtil.Instance.StartCoroutine(SayLater());

        IEnumerator SayLater() {
            yield return new WaitForSeconds(DescribedAgainAfter);
            if (copy != null && copy.activeInHierarchy) {
                Logger.Info($"[Tools] {what} a moment later: {DescribePictures(copy)}");
            }
        }
    }

    /// <summary>
    /// How long, in seconds, a thing that a tool of the local player lets out is there at the most, as the game has them
    /// burst, break or fade before that, like the spines of the barb, which fly for 5 or stick for 2 (see
    /// <see cref="SayIfItStays"/>).
    /// </summary>
    private const float LetOutStaysFor = 8f;

    /// <summary>
    /// Says where a thing that a tool of the local player let out is and what it does, if it is still there long after
    /// the game takes it back (USER 12-01 "我朋友说她的工具的刺还炸一半剩下的留屏幕上了").
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="name">The name of its prefab.</param>
    /// <param name="mark">What says that it is the local player's.</param>
    internal static void SayIfItStays(GameObject thing, string name, LocalToolComponent mark) {
        var time = ++mark.TimesOut;
        MonoBehaviourUtil.Instance.StartCoroutine(SayLater());

        IEnumerator SayLater() {
            yield return new WaitForSeconds(LetOutStaysFor);
            if (thing == null || !thing.activeInHierarchy || mark.TimesOut != time) {
                yield break;
            }

            var states = new List<string>();
            foreach (var machine in thing.GetComponents<PlayMakerFSM>()) {
                states.Add($"'{machine.ActiveStateName}' of '{machine.FsmName}'");
            }

            var place = thing.transform.position;
            Logger.Info(
                $"[Tools] '{name}', let out by a tool of this player, is still there {LetOutStaysFor:0} s later, at " +
                $"({place.x:0.00}, {place.y:0.00}), in {string.Join(", ", states)}: {DescribePictures(thing)}"
            );
        }
    }

    /// <summary>
    /// What each picture of a copy of a partner's thing is drawn from: the frame, its sheet, and the texture and shader
    /// of its material. A picture drawn from the wrong sheet or texture is a broken look, and nothing else can tell
    /// afterwards which it was (USER 10-31: "这个渲染问题实际上是道具刺团上出现的").
    /// </summary>
    internal static string DescribePictures(GameObject copy) {
        var parts = new List<string>();
        var bySheets = new HashSet<Renderer>();
        foreach (var sprite in copy.GetComponentsInChildren<tk2dBaseSprite>(true)) {
            var material = sprite.TryGetComponent<Renderer>(out var renderer) ? renderer.sharedMaterial : null;
            if (renderer != null) {
                bySheets.Add(renderer);
            }

            var texture = material != null ? material.mainTexture : null;
            var sheet = sprite.Collection;
            parts.Add(
                $"'{(sprite.gameObject == copy ? "itself" : sprite.name)}' shows " +
                $"'{sprite.CurrentSprite?.name ?? "nothing"}' of '{(sheet != null ? sheet.name : "no sheet")}' on " +
                (texture != null ? $"'{texture.name}' {texture.width}x{texture.height}" : "no texture") +
                $" with '{(material != null && material.shader != null ? material.shader.name : "no shader")}'" +
                (material != null ? $" as '{material.name}'{Switches(material)}" : "") +
                $", tinted {Tint(sprite.color)}" +
                (sprite.gameObject.activeInHierarchy ? "" : " (off)")
            );
        }

        // What draws without a sheet: a sprite of one of the game's atlases, particles, a line. A texture with no name
        // is the image of a skin
        foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true)) {
            if (bySheets.Contains(renderer)) {
                continue;
            }

            var material = renderer.sharedMaterial;
            var picture = renderer is SpriteRenderer { sprite: { } shown }
                ? $"'{shown.name}' of '{(shown.texture != null ? shown.texture.name : "no texture")}'"
                : renderer.GetType().Name;
            var texture = material != null ? material.mainTexture : null;
            parts.Add(
                $"'{(renderer.gameObject == copy ? "itself" : renderer.name)}' draws {picture} with " +
                $"'{(material != null ? material.name : "no material")}'" +
                (texture != null ? $" on '{texture.name}' {texture.width}x{texture.height}" : "") +
                $" and '{(material != null && material.shader != null ? material.shader.name : "no shader")}'" +
                (material != null ? Switches(material) : "") +
                (renderer is ParticleSystemRenderer && renderer.TryGetComponent<ParticleSystem>(out var system)
                    ? $", {(system.isPlaying ? "playing" : "stopped")} with {system.particleCount} particle(s)"
                    : "") +
                (renderer.enabled && renderer.gameObject.activeInHierarchy ? "" : " (off)")
            );
        }

        return parts.Count == 0 ? "no pictures" : string.Join("; ", parts);
    }

    /// <summary>
    /// The ID of the turn of hue that the game's shader of sprites draws with while its switch for it is on.
    /// </summary>
    private static readonly int HueShiftId = Shader.PropertyToID("_HueShift");

    /// <summary>
    /// The switches of a material's shader that are on, and the turn of hue it draws with: a poisoned spike ball and its
    /// splinters draw with a copy of their material, named "(using keywords)", with the switch of the turn of hue on,
    /// and the one throw that looked wrong is told apart by them (USER 10-31: "只有一发出了问题，不是每一发都出了问题").
    /// </summary>
    private static string Switches(Material material) {
        var keywords = material.shaderKeywords;
        return (keywords.Length > 0 ? $" ({string.Join(" ", keywords)})" : "") +
               (material.HasProperty(HueShiftId) ? $", hue turned {material.GetFloat(HueShiftId):0.##}" : "");
    }

    /// <summary>
    /// A colour that a sprite is tinted with, as its four numbers.
    /// </summary>
    private static string Tint(Color color) {
        return $"({color.r:0.##}, {color.g:0.##}, {color.b:0.##}, {color.a:0.##})";
    }

    /// <summary>
    /// Changes the state of a state machine of a copy the way it changed for the thrower's thing, with the numbers the
    /// thrower's had, and puts the copy where the thing was after it.
    /// </summary>
    private static void ChangeState((int, byte) key, BinaryReader reader) {
        var fsmIndex = reader.ReadByte();
        var state = reader.ReadString();
        var snapshot = ToolSnapshot.Read(reader);
        var floats = new float[reader.ReadByte()];
        for (var i = 0; i < floats.Length; i++) {
            floats[i] = reader.ReadSingle();
        }

        // A thing that the local player took went on in the thrower's game from where it waited: it was taken there,
        // by them or by the word of this player, or it faded, and their game is not told again
        TakenTold.Remove(key);

        if (!Copies.TryGetValue(key, out var copy) || copy == null) {
            return;
        }

        var fsms = copy.GetComponentsInChildren<PlayMakerFSM>(true);
        if (fsmIndex >= fsms.Length || !fsms[fsmIndex].isActiveAndEnabled || fsms[fsmIndex].Fsm == null) {
            Logger.Info(
                $"[Tools] The partner's '{copy.PrefabName}' ({key.Item2}) went to '{state}' of its state machine " +
                $"{fsmIndex}, which the copy doesn't show: " +
                (fsmIndex >= fsms.Length ? $"it has only {fsms.Length}" : "it is switched off")
            );
            return;
        }

        var fsm = fsms[fsmIndex];
        var names = ToolCopyRules.GetCarriedFloats(copy.PrefabName, fsm.FsmName);
        for (var i = 0; i < names.Length && i < floats.Length; i++) {
            if (fsm.FsmVariables.FindFsmFloat(names[i]) is { } number) {
                number.Value = floats[i];
            } else if (fsm.FsmVariables.FindFsmInt(names[i]) is { } whole) {
                whole.Value = Mathf.RoundToInt(floats[i]);
            } else if (fsm.FsmVariables.FindFsmBool(names[i]) is { } flag) {
                flag.Value = floats[i] != 0f;
            }
        }

        // What goes its own way from here comes out as this game's own, and the copy has done its part
        if (ReelbugState.GoesOwnWay(copy.gameObject, copy.PrefabName, fsm.FsmName, state)) {
            snapshot.ApplyTo(copy.gameObject);
            ReelbugState.LetOut(copy.gameObject, snapshot, key.Item2);
            Copies.Remove(key);
            Object.Destroy(copy.gameObject);
            return;
        }

        snapshot.ApplyTo(copy.gameObject);
        EnterAsCopy(fsm.Fsm, state);
        snapshot.ApplyTo(copy.gameObject);
        if (copy.PrefabName == LightningRodName && fsm.FsmName == "Control" && state == RodStruckState) {
            ShowRodStruck(copy);
        }

        // What its pictures are drawn from is not told for a thing whose state goes all the time: what is caught hops
        // about by the second for half a minute
        var place = copy.transform.position;
        Logger.Info(
            $"[Tools] The copy of the partner's '{copy.PrefabName}' ({key.Item2}) goes to '{state}' of " +
            $"'{fsm.FsmName}' as the partner's did, at ({place.x:0.00}, {place.y:0.00})" +
            (SaysPictures(copy.PrefabName) ? $"; {DescribePictures(copy.gameObject)}" : "")
        );
    }

    /// <summary>
    /// Puts a state machine of a copy in a state as the thrower's went to it. A copy made this frame has not started
    /// its state machine yet, which would then enter the state a second time as it starts; and the state is entered as
    /// the copy's own state machine would enter it, so that what it spawns as it starts is the copy's own, which only
    /// shows (ToolCopies.OnSpawn knows a copy by the state machine that runs). Set from here with none running, a bola
    /// that the thrower's hit sent on threw the game's own balls, and their blast counted as this player's blows on the
    /// boss, which took the partner's blast twice (11-05).
    /// </summary>
    /// <param name="fsm">The state machine of the copy.</param>
    /// <param name="state">The state.</param>
    internal static void EnterAsCopy(HutongGames.PlayMaker.Fsm fsm, string state) {
        if (!fsm.Started) {
            fsm.Start();
        }

        HutongGames.PlayMaker.FsmExecutionStack.PushFsm(fsm);
        try {
            fsm.SetState(state);
        } finally {
            HutongGames.PlayMaker.FsmExecutionStack.PopFsm();
        }
    }

    /// <summary>
    /// Takes away the copies of a player's things that are gone in their game but whose end got lost on the way, and
    /// puts the look of their needle's element and the glow of their lantern right, and notes whether they carry the
    /// white flower (see Game.Client.PlayerFacts). A copy only just made is left alone, as the list may have been
    /// written before its thing came out.
    /// </summary>
    private static void KeepLive(GameObject playerObject, BinaryReader reader) {
        ImbuedNail.Keep(playerObject, (NailElements) reader.ReadByte());
        WispLantern.Keep(playerObject, reader.ReadByte() == 1);

        var live = new HashSet<byte>();
        for (var count = reader.ReadByte(); count > 0; count--) {
            live.Add(reader.ReadByte());
        }

        Game.Client.PlayerFacts.SetRemoteWhiteFlower(playerObject, reader.ReadByte() == 1);

        var player = playerObject.GetInstanceID();
        TellHurtAgain(player, live);
        TellTakenAgain(player, live);

        List<(int, byte)>? gone = null;
        foreach (var pair in Copies) {
            if (pair.Key.Player != player || live.Contains(pair.Key.Id)) {
                continue;
            }

            if (pair.Value != null) {
                if (Time.time - pair.Value.SpawnTime < LiveListGrace) {
                    continue;
                }

                // What is as the game has it goes by itself when it is done
                if (!ToolCopyRules.AsInTheGame.Contains(pair.Value.PrefabName)) {
                    Object.Destroy(pair.Value.gameObject);
                }
            }

            (gone ??= []).Add(pair.Key);
        }

        if (gone == null) {
            return;
        }

        foreach (var key in gone) {
            Copies.Remove(key);
        }
    }

    /// <summary>
    /// Tells the game of a player again of a thing of theirs that hurt the local player and broke here, which their list
    /// of what is out still has a while after they were told: the word got lost on the way. One that their list no
    /// longer has broke there too, or went.
    /// </summary>
    /// <param name="player">The instance ID of the player's character.</param>
    /// <param name="live">The numbers of the things that are out in their game.</param>
    private static void TellHurtAgain(int player, HashSet<byte> live) {
        if (HurtTold.Count == 0) {
            return;
        }

        foreach (var key in KeysOf(HurtTold, player)) {
            var (thrower, at) = HurtTold[key];
            if (!live.Contains(key.Item2)) {
                HurtTold.Remove(key);
            } else if (Time.time - at >= LiveListGrace) {
                Logger.Info(
                    $"[Tools] The partner's thing ({key.Item2}) that hurt this player is still out in their game " +
                    $"{Time.time - at:0.0} s after they were told, so they are told again"
                );
                ToolCopies.TellHurt(key.Item2, thrower);
                HurtTold[key] = (thrower, Time.time);
            }
        }
    }

    /// <summary>
    /// Tells the game of a player again of a thing of theirs that the local player took here, which their list of what is
    /// out still has a while after they were told, with no change of it since: the word got lost on the way. One that
    /// their list no longer has went there too.
    /// </summary>
    /// <param name="player">The instance ID of the player's character.</param>
    /// <param name="live">The numbers of the things that are out in their game.</param>
    private static void TellTakenAgain(int player, HashSet<byte> live) {
        if (TakenTold.Count == 0) {
            return;
        }

        foreach (var key in KeysOf(TakenTold, player)) {
            var (thrower, at, struck) = TakenTold[key];
            if (!live.Contains(key.Item2)) {
                TakenTold.Remove(key);
            } else if (Time.time - at >= LiveListGrace) {
                Logger.Info(
                    $"[Tools] The partner's thing ({key.Item2}) that this player took is still out in their game, " +
                    $"unchanged {Time.time - at:0.0} s after they were told, so they are told again"
                );
                ToolCopies.TellTaken(key.Item2, thrower, struck);
                TakenTold[key] = (thrower, Time.time, struck);
            }
        }
    }

    /// <summary>
    /// The keys of a table of things by their thrower that are of the given player's character.
    /// </summary>
    private static List<(int, byte)> KeysOf<T>(Dictionary<(int Player, byte Id), T> table, int player) {
        var keys = new List<(int, byte)>();
        foreach (var key in table.Keys) {
            if (key.Player == player) {
                keys.Add(key);
            }
        }

        return keys;
    }

    /// <summary>
    /// Puts a copy of a thing that its own code moves where the thrower's thing was and in its state.
    /// </summary>
    private static void Move((int, byte) key, BinaryReader reader) {
        var snapshot = ToolSnapshot.Read(reader);
        var state = reader.ReadBytes(reader.ReadByte());

        if (!Copies.TryGetValue(key, out var copy) || copy == null) {
            return;
        }

        snapshot.ApplyTo(copy.gameObject);
        ToolCopyRules.GetState(copy.PrefabName)?.Apply(copy.gameObject, state);
    }

    /// <summary>
    /// Has a damager of a copy react to a hit that the thrower's thing landed.
    /// </summary>
    private static void LandHit((int, byte) key, byte damagerIndex) {
        if (!Copies.TryGetValue(key, out var copy) || copy == null) {
            return;
        }

        var damagers = copy.GetComponentsInChildren<DamageEnemies>(true);
        if (damagerIndex < damagers.Length) {
            ToolCopies.LandHit(damagers[damagerIndex]);
        }
    }

    /// <summary>
    /// The name of the rod of the voltvessels, which a strike of the needle sends flying.
    /// </summary>
    private const string LightningRodName = "Tool Lightning Rod";

    /// <summary>
    /// The state of the rod's "Control" that a strike of the needle sends it into.
    /// </summary>
    private const string RodStruckState = "Strike Direction";

    /// <summary>
    /// Shows on the copy of a rod of the voltvessels what the game shows as a needle strikes the thrower's ("Strike" of
    /// its "Nail Strike", which sends its "Control" to <see cref="RodStruckState"/>): the thunk of it, and the spark of the
    /// strike at it, turned as the striker faces, without the flash of the striker's screen and the shake (USER 12-17
    /// "都加"). The copy's own "Nail Strike" never runs: it is struck by nothing here.
    /// </summary>
    private static void ShowRodStruck(RemoteToolCopy copy) {
        var thunk = copy.gameObject.FindGameObjectInChildren("Thunk Sprite");
        if (thunk == null) {
            return;
        }

        if (thunk.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
            animator.PlayFromFrame(0);
        }

        SpawnObjectFromGlobalPool? spark = null;
        foreach (var machine in copy.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (machine.FsmName == "Nail Strike" && machine.Fsm?.GetState("Strike") is { } strike) {
                spark = strike.Actions.OfType<SpawnObjectFromGlobalPool>().FirstOrDefault();
            }
        }

        if (spark?.gameObject.Value is not { } prefab || copy.Thrower == null) {
            return;
        }

        var shown = EffectUtils.SpawnQuietCopy(prefab, thunk.transform.position, copy.Thrower, 2f);
        var scale = shown.transform.localScale;
        shown.transform.localScale = new Vector3(
            Mathf.Abs(scale.x) * Mathf.Sign(copy.Thrower.transform.lossyScale.x), scale.y, scale.z
        );
        Logger.Info($"[Tools] The copy of the partner's '{copy.PrefabName}' is struck, as the partner's was");
    }

    /// <summary>
    /// The copy of a thing of a player that is out here, by the name of what it was made from, or null.
    /// </summary>
    /// <param name="playerObject">The character of the player.</param>
    /// <param name="prefabName">The name of what the thing was made from.</param>
    public static GameObject? CopyOf(GameObject playerObject, string prefabName) {
        var player = playerObject.GetInstanceID();
        foreach (var pair in Copies) {
            if (pair.Key.Player == player && pair.Value != null && pair.Value.PrefabName == prefabName) {
                return pair.Value.gameObject;
            }
        }

        return null;
    }

    /// <summary>
    /// Takes away the copies of the things of a player who leaves the room, as their things are gone with the room
    /// they were in.
    /// </summary>
    /// <param name="playerObject">The character of the player.</param>
    public static void RemoveCopies(GameObject playerObject) {
        var player = playerObject.GetInstanceID();

        // Nothing of theirs is out to tell them of any more, and their character may stand for another player next
        foreach (var key in KeysOf(HurtTold, player)) {
            HurtTold.Remove(key);
        }

        foreach (var key in KeysOf(TakenTold, player)) {
            TakenTold.Remove(key);
        }

        List<(int, byte)>? gone = null;
        foreach (var pair in Copies) {
            if (pair.Key.Player != player) {
                continue;
            }

            if (pair.Value != null) {
                Object.Destroy(pair.Value.gameObject);
            }

            (gone ??= []).Add(pair.Key);
        }

        if (gone == null) {
            return;
        }

        foreach (var key in gone) {
            Copies.Remove(key);
        }
    }

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        return [];
    }

    /// <summary>
    /// Marks a copy as the partner's, with hits that play on enemies without harming them.
    /// </summary>
    public static void MarkRemote(GameObject copy) {
        FixRemoteAttack(copy);
    }
}

/// <summary>
/// Keeps a copy of a thing that stays with the hero of the thrower, like an effect around them, with the character of
/// the thrower here.
/// </summary>
internal class FollowPlayer : MonoBehaviour {
    /// <summary>
    /// The character of the thrower.
    /// </summary>
    private Transform? _target;

    /// <summary>
    /// Where the thing is from the character.
    /// </summary>
    private Vector2 _offset;

    /// <summary>
    /// Puts the thing where it is from the character, and keeps it there.
    /// </summary>
    public void Follow(Transform target, Vector2 offset) {
        _target = target;
        _offset = offset;
        Move();
    }

    private void LateUpdate() {
        Move();
    }

    private void Move() {
        if (_target == null) {
            return;
        }

        var position = _target.position;
        transform.position = new Vector3(position.x + _offset.x, position.y + _offset.y, transform.position.z);
    }
}
