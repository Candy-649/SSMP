using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.SilkSkills;

/// <summary>
/// Base effect class for Silk Skills.
/// </summary>
internal abstract class BaseSilkSkill : DamageAnimationEffect {
    /// <summary>
    /// The name of the silk skills parent.
    /// </summary>
    private const string SilkSkillsObjectName = "Special Attacks";

    /// <summary>
    /// See <see cref="GetEffectInfo"/>. Determines if the player is using the Volt Filament.
    /// </summary>
    public static byte[] GetEffectFlags() {
        var voltFilament = ToolItemManager.GetToolByName("Zap Imbuement");

        return [
            (byte) (voltFilament.IsEquipped ? 1 : 0)
        ];
    }

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        return GetEffectFlags();
    }

    /// <summary>
    /// Determines if the player was using the Volt Filament.
    /// </summary>
    /// <param name="effectInfo">The effect info sent with the animation.</param>
    /// <returns>True if the player used Volt Filament, otherwise false.</returns>
    protected static bool IsVolt(byte[]? effectInfo) {
        return effectInfo?.Length > 0 && effectInfo[0] == 1;
    }

    /// <summary>
    /// Gets the Silk Skill FSM.
    /// </summary>
    /// <returns>The found FSM.</returns>
    protected static PlayMakerFSM GetSkillFsm() {
        var fsm = HeroController.instance.silkSpecialFSM;
        if (fsm == null) {
            throw new System.Exception("Unable to obtain Silk Skill FSM");
        }

        if (!fsm.Fsm.Initialized) {
            fsm.Init();
        }

        return fsm;
    }

    /// <summary>
    /// Gets the silk skills object on a player, which every one is made with (see
    /// <see cref="Game.Client.PlayerManager"/>).
    /// </summary>
    /// <param name="playerObject">The player to find silk skills on.</param>
    /// <returns>The found silk skills object.</returns>
    protected static GameObject GetPlayerSilkSkills(GameObject playerObject) {
        return playerObject.transform.Find(SilkSkillsObjectName).gameObject;
    }

    /// <summary>
    /// Plays a loud attack sound.
    /// </summary>
    /// <param name="playerObject">The player to play the sound on.</param>
    protected static void PlayHornetAttackSound(GameObject playerObject) {
        var fsm = GetSkillFsm();
        var anticAudio = fsm.GetAction<PlayRandomAudioClipTable>("A Sphere Antic", 2);
        if (anticAudio != null) {
            AudioUtil.PlayAudio(anticAudio, playerObject);
        }
    }

    /// <summary>
    /// The copy of a part of the hero's silk skills on a character, drawn as faint as the player chose each time it
    /// comes out (see <see cref="HeroCopies.PartOn"/>).
    /// </summary>
    /// <param name="playerObject">The player using the skill.</param>
    /// <param name="name">The name of the part.</param>
    /// <param name="made">Whether the copy was made now, switched off.</param>
    /// <returns>The copy, or null when the hero has no such part.</returns>
    protected static GameObject? SkillPart(GameObject playerObject, string name, out bool made) {
        var part = HeroCopies.PartOn(playerObject, $"{SilkSkillsObjectName}/{name}", out made);
        if (part != null && made) {
            TeammateEffects.FaintEachTime(part);
        }

        return part;
    }

    /// <summary>
    /// <see cref="DamageAnimationEffect.SetDamageHeroState(GameObject, int)"/> with a calculated damage amount for
    /// silk skills.
    /// </summary>
    /// <param name="damager">The target game object to attach or remove the component from.</param>
    /// <param name="baseDamage">The base silk skill damage.</param>
    /// <param name="isVolt">If the Volt Filament is equipped.</param>
    /// <param name="isShaman">If the player is using the Shaman Crest.</param>
    protected DamageHero? SetDamageHeroStateCalculated(GameObject damager, int baseDamage, bool isVolt, bool isShaman) {
        float damage = baseDamage;
        if (isVolt) {
            damage += (float) ServerSettings.VoltFilamentDamage / 2;
        }

        if (isShaman) {
            damage += (float) ServerSettings.ShamanDamage / 2;
        }

        damager.layer = AttackLayer;
        FixRemoteAttack(damager);

        return SetDamageHeroState(damager, (int) damage);
    }
}
