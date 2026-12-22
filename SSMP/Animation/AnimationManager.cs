using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Animation.Effects.Movement;
using SSMP.Animation.Effects.SilkSkills;
using SSMP.Animation.Effects.Tools;
using SSMP.Collection;
using SSMP.Fsm;
using SSMP.Game;
using SSMP.Game.Client;
using SSMP.Game.Client.Save;
using SSMP.Game.Client.Skin;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation;

/// <summary>
/// Class that manages all forms of animation from clients.
/// </summary>
internal class AnimationManager {
    /// <summary>
    /// Whether to log debug messages about animations. For debugging purposes this can be enabled so that all
    /// animation events are logged.
    /// </summary>
    private static bool _debugLogAnimations = false;

    #region Clip Tables

    /// <summary>
    /// Animations that are allowed to loop, because they need to transmit the effect.
    /// </summary>
    private static readonly string[] AllowedLoopAnimations = [
        "Airborne", 
        "Wall Slide"
    ];

    /// <summary>
    /// Clip names of animations that are handled by the animation controller.
    /// </summary>
    private static readonly string[] AnimationControllerClipNames = [
        // "Airborne"
    ];

    /// <summary>
    /// Bi-directional lookup table for linking animation clip names with their respective animation clip enum
    /// values.
    /// </summary>
    private static readonly BiLookup<string, AnimationClip> ClipEnumNames = new() {
        { "Wake To Sit", AnimationClip.WakeToSit },
        { "Sit Idle", AnimationClip.SitIdle },
        { "SitLook 1", AnimationClip.SitLook1 },
        { "SitLook 2", AnimationClip.SitLook2 },
        { "SitLook 3", AnimationClip.SitLook3 },
        { "SitLook 4", AnimationClip.SitLook4 },
        { "Sit Lean", AnimationClip.SitLean },
        { "Sit Look Left", AnimationClip.SitLookLeft },
        { "Sitting Asleep", AnimationClip.SittingAsleep },
        { "Get Off", AnimationClip.GetOff },
        { "Land", AnimationClip.Land },
        { "HardLand", AnimationClip.HardLand },
        { "HardLand Greymoor", AnimationClip.HardLandGreymoor },
        { "HardLand Quick", AnimationClip.HardLandQuick },
        { "Super Hard Land", AnimationClip.SuperHardLand },
        { "Hop", AnimationClip.Hop },
        { "Hop Land", AnimationClip.HopLand },
        { "Hop To Somersault", AnimationClip.HopToSomersault },
        { "Run", AnimationClip.Run },
        { "Run Q", AnimationClip.RunQ },
        { "Run To Idle", AnimationClip.RunToIdle },
        { "Run To Idle C", AnimationClip.RunToIdleC },
        { "Idle", AnimationClip.Idle },
        { "Idle Backward", AnimationClip.IdleBackward},
        { "Idle BG", AnimationClip.IdleBG},
        { "Idle Hurt", AnimationClip.IdleHurt},
        { "Idle Hurt Listen", AnimationClip.IdleHurtListen},
        { "Idle Hurt Listen Backward", AnimationClip.IdleHurtListenBackward},
        { "Idle Hurt Listen Windy", AnimationClip.IdleHurtListenWindy},
        { "Idle Hurt NoNeedle", AnimationClip.IdleHurtNoNeedle},
        { "Idle Hurt Talk", AnimationClip.IdleHurtTalk},
        { "Idle Hurt Talk Backward", AnimationClip.IdleHurtTalkBackward},
        { "Idle Hurt Talk Turn Backward", AnimationClip.IdleHurtTalkTurnBackward},
        { "Idle Hurt Talk Turn Forward", AnimationClip.IdleHurtTalkTurnForward},
        { "Idle Hurt Talk Windy", AnimationClip.IdleHurtTalkWindy},
        { "Idle Hurt Windy", AnimationClip.IdleHurtWindy},
        { "Idle Slap", AnimationClip.IdleSlap},
        { "Idle To Run Short", AnimationClip.IdleToRunShort},
        { "Idle To Run Weak", AnimationClip.IdleToRunWeak},
        { "Idle To Run", AnimationClip.IdleToRun },
        { "Idle Windy", AnimationClip.IdleWindy },
        { "Walk To Idle", AnimationClip.WalkToIdle },
        { "Run To Walk", AnimationClip.RunToWalk },
        { "Run To Walk Weak", AnimationClip.RunToWalkWeak },
        { "Land To Walk", AnimationClip.LandToWalk },
        { "Land to Sprint", AnimationClip.LandToSprint },
        { "Turn", AnimationClip.Turn },
        { "Dash", AnimationClip.Dash },
        { "Dash Down", AnimationClip.DashDown },
        { "Dash Down Land", AnimationClip.DashDownLand },
        { "Dash Down End", AnimationClip.DashDownEnd },
        { "Sprint Lv2", AnimationClip.SprintLv2 },
        { "Sprint Lv3", AnimationClip.SprintLv3 },
        { "Sprint Recoil", AnimationClip.SprintRecoil },
        { "Sprint Skid To Run", AnimationClip.SprintSkidToRun },
        { "Sprint To Run", AnimationClip.SprintToRun },
        { "Mantle Cling", AnimationClip.MantleCling },
        { "Mantle Land", AnimationClip.MantleLand },
        { "Mantle Land To Idle", AnimationClip.MantleLandToIdle },
        { "Mantle Vault", AnimationClip.MantleVault },
        { "Sprint Air Short", AnimationClip.SprintAirShort },
        { "Sprint Turn", AnimationClip.SprintTurn },
        { "Shuttlecock Antic", AnimationClip.ShuttlecockAntic },
        { "Shuttlecock", AnimationClip.Shuttlecock },
        { "Sprint Air", AnimationClip.SprintAir },
        { "Sprint Air Loop", AnimationClip.SprintAirLoop },
        { "Double Jump", AnimationClip.DoubleJump },
        { "Double Jump Wings 2", AnimationClip.DoubleJumpWings2 },
        { "Land To Run", AnimationClip.LandToRun },
        { "Dash Attack Antic", AnimationClip.DashAttackAntic },
        { "Dash Attack", AnimationClip.DashAttack },
        { "Dash Attack Recover", AnimationClip.DashAttackRecover },
        { "Dash Attack Antic Long", AnimationClip.DashAttackAnticLong },
        { "Dash Attack Antic Short", AnimationClip.DashAttackAnticShort },
        { "Skid End 1", AnimationClip.SkidEnd1 },
        { "Skid End 2", AnimationClip.SkidEnd2 },
        { "Dash To Idle", AnimationClip.DashToIdle },
        { "Dash To Run", AnimationClip.DashToRun },
        { "Slash", AnimationClip.Slash },
        { "SlashAlt", AnimationClip.SlashAlt },
        { "Slash To Run", AnimationClip.SlashToRun },
        { "Air Dash", AnimationClip.AirDash },
        { "Slash Land Run Alt", AnimationClip.SlashLandRunAlt },
        { "DownSpike Antic", AnimationClip.DownSpikeAntic },
        { "DownSpike", AnimationClip.DownSpike },
        { "DownSpike Burst", AnimationClip.DownSpikeBurst },
        { "Downspike Recovery", AnimationClip.DownSpikeRecovery },
        { "Downspike Recovery Land", AnimationClip.DownSpikeRecoveryLand },
        { "Downspike Followup", AnimationClip.DownSpikeFollowup },
        { "UpSlash", AnimationClip.UpSlash },
        { "Slash Land", AnimationClip.SlashLand },
        { "Slash_Charged", AnimationClip.SlashCharged },
        { "Slash_Charged_Loop", AnimationClip.SlashChargedLoop },
        { "Umbrella Inflate Antic", AnimationClip.UmbrellaInflateAntic },
        { "Walljump", AnimationClip.WallJump },
        { "Walljump Antic", AnimationClip.WallJumpAntic },
        { "Walljump Puff", AnimationClip.WallJumpPuff },
        { "Walljump Somersault", AnimationClip.WallJumpSomersault },
        { "Wallrun", AnimationClip.Wallrun },
        { "Wallrun Antic", AnimationClip.WallrunAntic },
        { "Wall Slide", AnimationClip.WallSlide },
        { "Wall Cling", AnimationClip.WallCling },
        { "Slide Brake", AnimationClip.SlideBrake },
        { "Slide Brake End", AnimationClip.SlideBrakeEnd },
        { "Slide Fast", AnimationClip.SlideFast },
        { "Slide Fast End", AnimationClip.SlideFastEnd },
        { "Slide Normal", AnimationClip.SlideNormal },
        { "Slide Start", AnimationClip.SlideStart },
        { "Sit Fall Asleep", AnimationClip.SitFallAsleep },
        { "Umbrella Inflate", AnimationClip.UmbrellaInflate },
        { "Umbrella Float", AnimationClip.UmbrellaFloat },
        { "Umbrella Deflate", AnimationClip.UmbrellaDeflate },
        { "Umbrella Turn", AnimationClip.UmbrellaTurn },
        { "Idle Rest", AnimationClip.IdleRest },
        { "Mantle Land To Run", AnimationClip.MantleLandToRun },
        { "Sit", AnimationClip.Sit },
        { "Sprint", AnimationClip.Sprint },
        { "Sprint Backflip", AnimationClip.SprintBackflip },
        { "AirSphere", AnimationClip.AirSphere },
        { "AirSphere Antic", AnimationClip.AirSphereAntic },
        { "AirSphere Dissipate", AnimationClip.AirSphereDissipate },
        { "AirSphere RepeatAntic", AnimationClip.AirSphereRepeatAntic },
        { "Silk Boss Needle Cast", AnimationClip.SilkBossNeedleCast },
        { "Silk Boss Needle Fire", AnimationClip.SilkBossNeedleFire },
        { "Taunt", AnimationClip.Taunt },
        { "Taunt Back", AnimationClip.TauntBack },
        { "Taunt Back End", AnimationClip.TauntBackEnd },
        { "Taunt Back Up", AnimationClip.TauntBackUp },
        { "Taunt End to Idle", AnimationClip.TauntEndtoIdle },
        { "Taunt Idle", AnimationClip.TauntIdle },
        { "Taunt Rings", AnimationClip.TauntRings },
        { "Taunt Rings Flash", AnimationClip.TauntRingsFlash },
        { "Taunt Straight Back", AnimationClip.TauntStraightBack },
        { "Taunt Straight Back Q", AnimationClip.TauntStraightBackQ },
        { "Taunt Thread", AnimationClip.TauntThread },
        { "Challenge Strong", AnimationClip.ChallengeStrong },
        { "Challenge Talk", AnimationClip.ChallengeTalk },
        { "ToChallengeTalk", AnimationClip.ToChallengeTalk },
        { "Challenge Talk End", AnimationClip.ChallengeTalkEnd },
        { "Challenge Talk End ToIdle", AnimationClip.ChallengeTalkEndToIdle },
        { "Challenge Talk End ToTalk", AnimationClip.ChallengeTalkEndToTalk },
        { "Challenge Talk Idle", AnimationClip.ChallengeTalkIdle },
        { "Challenge Talk Idle Start", AnimationClip.ChallengeTalkIdleStart },
        { "Challenge Talk Start", AnimationClip.ChallengeTalkStart },
        { "ChallengeStrongToIdle", AnimationClip.ChallengeStrongToIdle },

        { "Needolin Start", AnimationClip.NeedolinStart },
        { "Needolin StartCancelable", AnimationClip.NeedolinStartCancelable },
        { "Needolin End", AnimationClip.NeedolinEnd },
        { "Needolin Play", AnimationClip.NeedolinPlay },
        { "NeedolinSit Start", AnimationClip.NeedolinSitStart },
        { "NeedolinSit Play", AnimationClip.NeedolinSitPlay },
        { "Needolin Play Low", AnimationClip.NeedolinPlayLow },
        { "Needolin Play Low Transition", AnimationClip.NeedolinPlayLowTransition },
        { "Needolin Play High", AnimationClip.NeedolinPlayHigh },
        { "Needolin Play High Transition", AnimationClip.NeedolinPlayHighTransition },
        { "NeedolinSit End", AnimationClip.NeedolinSitEnd },
        { "NeedolinSit Turn", AnimationClip.NeedolinSitTurn },
        { "Needolin Deep End", AnimationClip.NeedolinDeepEnd },
        { "Needolin Prompted Idle", AnimationClip.NeedolinPromptedIdle },
        { "Needolin Prompted Play End", AnimationClip.NeedolinPromptedPlayEnd },
        { "Needolin Prompted Play Start", AnimationClip.NeedolinPromptedPlayStart },
        { "Needolin Prompted Start", AnimationClip.NeedolinPromptedStart },
        { "Needolin Thread", AnimationClip.NeedolinThread },
        { "Needolin Turn", AnimationClip.NeedolinTurn },
        { "Harpoon Antic", AnimationClip.HarpoonAntic },
        { "Harpoon Throw", AnimationClip.HarpoonThrow },
        { "Harpoon Catch", AnimationClip.HarpoonCatch },
        { "Harpoon Catch Back", AnimationClip.HarpoonCatchBack },
        { "Harpoon Dash", AnimationClip.HarpoonDash },
        { "Harpoon Needle", AnimationClip.HarpoonNeedle },
        { "Harpoon Needle Return", AnimationClip.HarpoonNeedleReturn },
        { "Harpoon Needle Wall Hit", AnimationClip.HarpoonNeedleWallHit },
        { "Harpoon Thread", AnimationClip.HarpoonThread },

        { "Silk Charge End", AnimationClip.SilkChargeEnd },
        { "Map Open", AnimationClip.MapOpen },
        { "Map Idle", AnimationClip.MapIdle },
        { "Map Away", AnimationClip.MapAway },
        { "Map Turn", AnimationClip.MapTurn },
        { "Map Update", AnimationClip.MapUpdate },
        { "Map Walk", AnimationClip.MapWalk },
        { "Sit Map Open", AnimationClip.SitMapOpen },
        { "Sit Map Close", AnimationClip.SitMapClose },
        { "BindCharge Ground", AnimationClip.BindChargeGround },
        { "BindCharge Air", AnimationClip.BindChargeAir },
        { "BindBurst Air", AnimationClip.BindBurstAir },
        { "BindBurst Ground", AnimationClip.BindBurstGround },
        { "Reserve BindBurst Air", AnimationClip.ReserveBindBurstAir },
        { "Reserve BindBurst Ground", AnimationClip.ReserveBindBurstGround },
        { "Bind Cursed End", AnimationClip.BindCursedEnd },
        { "Bind Cursed Start", AnimationClip.BindCursedStart },
        { "Bind Cursed Mid", AnimationClip.BindCursedMid },
        { "Bind First End", AnimationClip.BindFirstEnd },
        { "Bind First Stand", AnimationClip.BindFirstStand },
        { "Bind Flash", AnimationClip.BindFlash },
        { "Bind Silk", AnimationClip.BindSilk },
        { "Bind Silk FirstWeaver", AnimationClip.BindSilkFirstWeaver },
        { "Bind Silk Loop", AnimationClip.BindSilkLoop },
        { "Bind Silk Quick", AnimationClip.BindSilkQuick },
        { "BindCancel Air", AnimationClip.BindCancelAir },
        { "BindCancel Ground", AnimationClip.BindCancelGround },
        { "BindCharge GrabNeedle", AnimationClip.BindChargeGrabNeedle },
        { "Reserve BindCharge Air", AnimationClip.ReserveBindChargeAir },
        { "Reserve BindCharge Ground", AnimationClip.ReserveBindChargeGround },
        { "LookDown", AnimationClip.LookDown },
        { "LookDownEnd", AnimationClip.LookDownEnd },
        
        { "Super Jump Antic", AnimationClip.SuperJumpAntic },
        { "Super Jump Throw", AnimationClip.SuperJumpThrow },
        { "Super Jump Throw Wait", AnimationClip.SuperJumpThrowWait },
        { "Super Jump Jump Antic", AnimationClip.SuperJumpJumpAntic },
        { "Super Jump Loop", AnimationClip.SuperJumpLoop },
        { "Super Jump Hit Roof", AnimationClip.SuperJumpHitRoof },
        { "Super Jump Fall", AnimationClip.SuperJumpFall },
        { "Super Jump Antic Cancel", AnimationClip.SuperJumpAnticCancel },
        { "Super Jump Antic Effect", AnimationClip.SuperJumpAnticEffect },
        { "Super Jump Antic Effect End", AnimationClip.SuperJumpAnticEffectEnd },
        { "Super Jump Catch Cancel", AnimationClip.SuperJumpCatchCancel },
        { "Super Jump Hit Roof Q", AnimationClip.SuperJumpHitRoofQ },
        { "Super Jump Loop Cancel", AnimationClip.SuperJumpLoopCancel },
        { "Super Jump Thread", AnimationClip.SuperJumpThread },
        { "Super Jump Thread Loop", AnimationClip.SuperJumpThreadLoop },

        { "Fall", AnimationClip.Fall },
        { "FallToProstrate", AnimationClip.FallToProstrate },

        { "LookUp", AnimationClip.LookUp },
        { "LookUpEnd", AnimationClip.LookUpEnd },
        { "Surface In", AnimationClip.SurfaceIn },
        { "Surface InToIdle", AnimationClip.SurfaceInToIdle },
        { "Surface Idle", AnimationClip.SurfaceIdle },
        { "Surface IdleToSwim", AnimationClip.SurfaceIdleToSwim },
        { "Surface TurnToSwim", AnimationClip.SurfaceTurnToSwim },
        { "Surface Current In Recover", AnimationClip.SurfaceCurrentInRecover },
        { "Surface Current In Tumble", AnimationClip.SurfaceCurrentInTumble },
        { "Swim Dash", AnimationClip.SwimDash },
        { "Swim Dash Turn", AnimationClip.SwimDashTurn },
        { "Swim Dash Bonk", AnimationClip.SwimDashBonk },
        { "Mantle Cancel To Jump", AnimationClip.MantleCancelToJump },
        { "Mantle Cancel To Jump Backwards", AnimationClip.MantleCancelToJumpBackwards },
        { "Wall Scramble Antic", AnimationClip.WallScrambleAntic },
        { "Wall Scramble", AnimationClip.WallScramble },
        { "Wall Scramble End", AnimationClip.WallScrambleEnd },
        { "Wall Scramble Mantle", AnimationClip.WallScrambleMantle },
        { "Wall Scramble Quickened", AnimationClip.WallScrambleQuickened },
        { "Wall Scramble Repeat", AnimationClip.WallScrambleRepeat },
        { "Wall Slash", AnimationClip.WallSlash },
        { "Somersault Pin Drop", AnimationClip.SomersaultPinDrop },
        { "Airborne", AnimationClip.Airborne },
        { "Bonked", AnimationClip.Bonked },
        { "Sprint Bonk", AnimationClip.SprintBonk },
        { "Bonked Fast", AnimationClip.BonkedFast },
        { "Bonked Land", AnimationClip.BonkedLand },
        { "Slash Land Run", AnimationClip.SlashLandRun },
        { "v3 Down Slash Antic", AnimationClip.V3DownSlashAntic },
        { "v3 Down Slash", AnimationClip.V3DownSlash },
        { "Dash Upper Antic", AnimationClip.DashUpperAntic },
        { "Dash Upper", AnimationClip.DashUpper },
        { "Dash Upper Recovery", AnimationClip.DashUpperRecovery },
        { "Wanderer Dash Attack", AnimationClip.WandererDashAttack },
        { "Wanderer Dash Attack Alt", AnimationClip.WandererDashAttackAlt },
        { "Wanderer DashRecoil", AnimationClip.WandererDashRecoil },
        { "Wanderer RecoilStab", AnimationClip.WandererRecoilStab },
        { "DownSlash", AnimationClip.DownSlash },
        { "DownSlashAlt", AnimationClip.DownSlashAlt },
        { "SpinBall Antic", AnimationClip.SpinBallAntic },
        { "SpinBall Launch", AnimationClip.SpinBallLaunch },
        { "SpinBall", AnimationClip.SpinBall },
        { "SpinBall Grind", AnimationClip.SpinBallGrind },

        // The moves of the Seafarer crest: the hold on what its slashes hook, the tear out of it, its stab down, its
        // charged slash, and the other look of its heal, which every second round of it plays
        { "Slash Hook", AnimationClip.SlashHook },
        { "SlashAlt Hook", AnimationClip.SlashAltHook },
        { "Slash Tear Antic", AnimationClip.SlashTearAntic },
        { "Slash Tear", AnimationClip.SlashTear },
        { "SlashAlt Tear Antic", AnimationClip.SlashAltTearAntic },
        { "SlashAlt Tear", AnimationClip.SlashAltTear },
        { "Hook Cancel", AnimationClip.HookCancel },
        { "Downstab Antic", AnimationClip.DownstabAntic },
        { "Downstab", AnimationClip.Downstab },
        { "Downstab Hook", AnimationClip.DownstabHook },
        { "Downstab Tear", AnimationClip.DownstabTear },
        { "UpSlash Hook", AnimationClip.UpSlashHook },
        { "UpSlash Tear", AnimationClip.UpSlashTear },
        { "Dash Attack Hook", AnimationClip.DashAttackHook },
        { "Dash Attack Tear Antic", AnimationClip.DashAttackTearAntic },
        { "Dash Attack Tear", AnimationClip.DashAttackTear },
        { "Needle Art Antic", AnimationClip.NeedleArtAntic },
        { "Needle Art Attack", AnimationClip.NeedleArtAttack },
        { "BindCharge Ground Alt", AnimationClip.BindChargeGroundAlt },
        { "BindCharge Air Alt", AnimationClip.BindChargeAirAlt },
        { "BindCharge Twirl Ground Alt", AnimationClip.BindChargeTwirlGroundAlt },
        { "BindCharge Twirl Air Alt", AnimationClip.BindChargeTwirlAirAlt },
        { "BindBurst Ground Alt", AnimationClip.BindBurstGroundAlt },
        { "BindBurst Air Alt", AnimationClip.BindBurstAirAlt },

        // Poses that the game gave the hero with version 1.1
        { "Sprintmaster LandToStart", AnimationClip.SprintmasterLandToStart },
        { "Sprintmaster ToIdle", AnimationClip.SprintmasterToIdle },
        { "Sprintmaster ToIdle Smooth", AnimationClip.SprintmasterToIdleSmooth },
        { "Bay Ship Escape", AnimationClip.BayShipEscape },
        { "Bay Ship Escape Land", AnimationClip.BayShipEscapeLand },
        { "Kneel Front", AnimationClip.KneelFront },
        { "Kneel Front Talk", AnimationClip.KneelFrontTalk },
        { "Kneel Front End", AnimationClip.KneelFrontEnd },
        { "Kneel Front Hurt", AnimationClip.KneelFrontHurt },
        { "Kneel Front End Hurt", AnimationClip.KneelFrontEndHurt },
        { "Look Up Half End ToIdle", AnimationClip.LookUpHalfEndToIdle },
        { "Sit Look Left Idle", AnimationClip.SitLookLeftIdle },
        { "Surface Current In Tumble Loop", AnimationClip.SurfaceCurrentInTumbleLoop },
        { "Turn Back Three Quarter End", AnimationClip.TurnBackThreeQuarterEnd },
        { "Sit Impact", AnimationClip.SitImpact },
        { "Kneel To Challenge Idle", AnimationClip.KneelToChallengeIdle },
        { "Surface Roar Lock", AnimationClip.SurfaceRoarLock },
        { "Abyss Kneel TurnToIdle", AnimationClip.AbyssKneelTurnToIdle },
        { "Hurt Look Down End", AnimationClip.HurtLookDownEnd },

        { "NeedleArt Dash", AnimationClip.NeedleArtDash },
        
        { "Rage Bind", AnimationClip.RageBind },
        { "Rage Bind Quick", AnimationClip.RageBindQuick },
        { "Rage Bind Long", AnimationClip.RageBindLong },
        { "Rage Bind Grounded", AnimationClip.RageBindGrounded },
        { "Rage Bind Quick Grounded", AnimationClip.RageBindQuickGrounded },
        { "Rage Bind Long Grounded", AnimationClip.RageBindLongGrounded },
        { "Rage Bind Burst", AnimationClip.RageBindBurst },
        { "Rage Bind Burst Quick", AnimationClip.RageBindBurstQuick },
        { "Rage Bind Burst Long", AnimationClip.RageBindBurstLong },
        { "Land Q", AnimationClip.LandQ },
        { "Rage Idle", AnimationClip.RageIdle },
        { "Rage Idle End", AnimationClip.RageIdleEnd },
        { "Dash Attack Antic 1", AnimationClip.DashAttackAntic1 },
        { "Dash Attack 1", AnimationClip.DashAttack1 },
        { "Dash Attack Antic 2", AnimationClip.DashAttackAntic2 },
        { "Dash Attack 2", AnimationClip.DashAttack2 },
        
        { "BindCharge Witch", AnimationClip.BindChargeWitch },
        { "BindCharge Witch Quick", AnimationClip.BindChargeWitchQuick },
        { "BindCharge Witch Long", AnimationClip.BindChargeWitchLong },
        
        { "DownSpike Charge", AnimationClip.DownSpikeCharge },
        { "DownSpike Charged", AnimationClip.DownSpikeCharged },
        { "Dash Attack Charge", AnimationClip.DashAttackCharge },
        { "Quick Craft Ground", AnimationClip.QuickCraftGround },
        { "Quick Craft Air", AnimationClip.QuickCraftAir },
        { "Dash Attack Leap", AnimationClip.DashAttackLeap },
        { "Dash Attack Slash", AnimationClip.DashAttackSlash },
        { "BindCharge Ground Land", AnimationClip.BindChargeGroundLand },
        { "BindCharge Heal Burst", AnimationClip.BindChargeHealBurst },
        { "BindCharge End", AnimationClip.BindChargeEnd },
        
        { "BindCharge Twirl Air", AnimationClip.BindChargeTwirlAir },
        { "BindCharge Twirl Ground", AnimationClip.BindChargeTwirlGround },
        
        { "NeedleThrow AnticG", AnimationClip.NeedleThrowAnticG },
        { "NeedleThrow AnticA", AnimationClip.NeedleThrowAnticA },
        { "NeedleThrow Throwing", AnimationClip.NeedleThrowThrowing },
        { "NeedleThrow Catch", AnimationClip.NeedleThrowCatch },
        { "NeedleThrow Burst", AnimationClip.NeedleThrowBurst },
        { "NeedleThrow Out", AnimationClip.NeedleThrowOut },
        { "NeedleThrow Return", AnimationClip.NeedleThrowReturn },
        { "NeedleThrow Return Short", AnimationClip.NeedleThrowReturnShort },
        { "NeedleThrow Thread", AnimationClip.NeedleThrowThread },
        { "NeedleThrow Thunk", AnimationClip.NeedleThrowThunk },

        { "Parry Stance", AnimationClip.ParryStance },
        { "Parry Stance Ground", AnimationClip.ParryStanceGround },
        { "Parry Recover", AnimationClip.ParryRecover },
        { "Parry Recover Ground", AnimationClip.ParryRecoverGround },
        { "Parry Clash", AnimationClip.ParryClash },
        { "Parry Clash Effect", AnimationClip.ParryClashEffect },
        { "Parry Dash", AnimationClip.ParryDash },
        { "Parry DashBurst", AnimationClip.ParryDashBurst },
        { "Parry Ready", AnimationClip.ParryReady },
        { "Parry Recovery Skid", AnimationClip.ParryRecoverySkid },
        { "Parry Stance Flash", AnimationClip.ParryStanceFlash },
        { "Parry Stance Flash Q", AnimationClip.ParryStanceFlashQ },
        { "Parry Thread", AnimationClip.ParryThread },
        { "Get Parry Dash", AnimationClip.GetParryDash },
        { "Get Parry End", AnimationClip.GetParryEnd },
        { "Get Parry Prepare", AnimationClip.GetParryPrepare },

        { "AirSphere Attack", AnimationClip.AirSphereAttack },
        { "AirSphere End", AnimationClip.AirSphereEnd },
        { "AirSphere Refresh", AnimationClip.AirSphereRefresh },
        
        { "Silk Charge Antic", AnimationClip.SilkChargeAntic },
        { "Silk Charge", AnimationClip.SilkCharge },
        { "Silk Charge Recover", AnimationClip.SilkChargeRecover },
        { "Silk Charge Zap", AnimationClip.SilkChargeZap },
        { "Silk Charge Recover Zap", AnimationClip.SilkChargeRecoverZap },
        { "Silk Charge Antic Zap", AnimationClip.SilkChargeAnticZap },


        { "Silk Bomb Antic", AnimationClip.SilkBombAntic },
        { "Silk Bomb Antic Q", AnimationClip.SilkBombAnticQ },
        { "Silk Bomb Loop", AnimationClip.SilkBombLoop },
        { "Silk Bomb Recover", AnimationClip.SilkBombRecover },
        { "Silk Bomb Locations", AnimationClip.SilkBombLocations },
        
        { "Sit Craft", AnimationClip.SitCraft },
        { "Sit Craft Silk", AnimationClip.SitCraftSilk },
        { "ToolThrow Up", AnimationClip.ToolThrowUp },
        { "ToolThrow Q", AnimationClip.ToolThrowQ },
        { "ToolThrowAlt Q", AnimationClip.ToolThrowAltQ },
        { "ToolThrow M", AnimationClip.ToolThrowM },
        { "ToolThrow Wall", AnimationClip.ToolThrowWall },

        { "Recoil Twirl", AnimationClip.RecoilTwirl },
        { "DownSpikeBounce 1", AnimationClip.DownSpikeBounce1 },
        { "DownSpikeBounce 2", AnimationClip.DownSpikeBounce2 },
        
        { "Charge Up", AnimationClip.ChargeUp },
        { "Charge Up Air", AnimationClip.ChargeUpAir },
        { "Charge Up Bench", AnimationClip.ChargeUpBench },
        { "Charge Up Bench Silk", AnimationClip.ChargeUpBenchSilk },
        { "Charge Up Burst", AnimationClip.ChargeUpBurst },

        { "TurnWalk", AnimationClip.TurnWalk },
        { "Turn Back Three Quarter", AnimationClip.TurnBackThreeQuarter },
        { "Turn Back Three Quarter EndToIdle", AnimationClip.TurnBackThreeQuarterEndToIdle },
        { "Turn Head Backward", AnimationClip.TurnHeadBackward },
        { "Turn Head Forward", AnimationClip.TurnHeadForward },
        { "Turn Quick", AnimationClip.TurnQuick },
        { "TurnFromBG", AnimationClip.TurnFromBG },
        { "TurnFromBG Loop", AnimationClip.TurnFromBGLoop },
        { "TurnToBG", AnimationClip.TurnToBG },
        { "TurnToBG Loop", AnimationClip.TurnToBGLoop },
        { "TurnToChallengeIdle", AnimationClip.TurnToChallengeIdle },
        { "TurnToChallengeStrong", AnimationClip.TurnToChallengeStrong },
        { "TurnToChallengeTalk", AnimationClip.TurnToChallengeTalk },
        { "TurnToFG", AnimationClip.TurnToFG },
        { "TurnToIdle", AnimationClip.TurnToIdle },
        
        { "Walk", AnimationClip.Walk },
        { "Walk Q", AnimationClip.WalkQ },
        { "Look Up Half", AnimationClip.LookUpHalf },
        { "Look Up Half End", AnimationClip.LookUpHalfEnd },
        { "LookDown Slight", AnimationClip.LookDownSlight },
        { "LookDown Slight End", AnimationClip.LookDownSlightEnd },
        { "Look Down Talk", AnimationClip.LookDownTalk },
        { "Look Up Half Flinch", AnimationClip.LookUpHalfFlinch },
        { "Look Up Half Talk", AnimationClip.LookUpHalfTalk },
        { "Look Up Talk", AnimationClip.LookUpTalk },
        { "LookDown Updraft", AnimationClip.LookDownUpdraft },
        { "LookDown Windy", AnimationClip.LookDownWindy },
        { "LookDownEnd Updraft", AnimationClip.LookDownEndUpdraft },
        { "LookDownEnd Windy", AnimationClip.LookDownEndWindy },
        { "LookDownToIdle", AnimationClip.LookDownToIdle },
        { "LookingUp", AnimationClip.LookingUp },
        { "LookUp Updraft", AnimationClip.LookUpUpdraft },
        { "LookUp Windy", AnimationClip.LookUpWindy },
        { "LookUpEnd Updraft", AnimationClip.LookUpEndUpdraft },
        { "LookUpEnd Windy", AnimationClip.LookUpEndWindy },
        { "LookUpToIdle", AnimationClip.LookUpToIdle },

        { "Scuttle Start", AnimationClip.ScuttleStart },
        { "Scuttle Loop", AnimationClip.ScuttleLoop },
        { "Scuttle TurnToLoop", AnimationClip.ScuttleTurnToLoop },
        { "Scuttle End", AnimationClip.ScuttleEnd },
        { "Scuttle Fall", AnimationClip.ScuttleFall },
        { "Scuttle Vault", AnimationClip.ScuttleVault },
        { "Scuttle Jump", AnimationClip.ScuttleJump },
        { "Scuttle Climb", AnimationClip.ScuttleClimb },
        { "Scuttle Climb End", AnimationClip.ScuttleClimbEnd },
        
        { "Stun", AnimationClip.Stun },
        { "Recoil", AnimationClip.Recoil },
        
        { "Grab Escape", AnimationClip.GrabEscape },
        
        { "Idle Updraft", AnimationClip.IdleUpdraft },
        { "Updraft Antic", AnimationClip.UpdraftAntic },
        { "Updraft Antic DJ", AnimationClip.UpdraftAnticDJ },
        { "Updraft Rise", AnimationClip.UpdraftRise },
        { "Updraft Rise Turn", AnimationClip.UpdraftRiseTurn },
        { "Updraft End", AnimationClip.UpdraftEnd },
        { "Updraft Idle", AnimationClip.UpdraftIdle },
        { "Updraft Shoot", AnimationClip.UpdraftShoot },

        { "Prostrate Rise NoNeedle", AnimationClip.ProstrateRiseNoNeedle },
        { "Bind First", AnimationClip.BindFirst },
        { "BindBurst First", AnimationClip.BindBurstFirst },
        { "Thwip To Idle", AnimationClip.ThwipToIdle },
        { "GetUpToIdle", AnimationClip.GetUpToIdle },

        { "Weakened Stun", AnimationClip.WeakenedStun },
        { "Weak Rise To Idle", AnimationClip.WeakRiseToIdle },
        { "Weak Walk", AnimationClip.WeakWalk },
        { "Weak TryJumpAntic", AnimationClip.WeakTryJumpAntic },
        { "Weak TryAttack", AnimationClip.WeakTryAttack },
        { "Weakened Stun End", AnimationClip.WeakenedStunEnd },
        { "Weak Fall", AnimationClip.WeakFall },
        { "Weak Flinch To Idle", AnimationClip.WeakFlinchToIdle },
        { "Weak Idle Look Up", AnimationClip.WeakIdleLookUp },
        { "Weak Walk Faster", AnimationClip.WeakWalkFaster },
        { "Weak Walk To Idle", AnimationClip.WeakWalkToIdle },


        { "Taunt Collapse1", AnimationClip.TauntCollapse1 },
        { "Taunt Collapse2", AnimationClip.TauntCollapse2 },
        { "Taunt CollapseHit", AnimationClip.TauntCollapseHit },
        { "Prostrate", AnimationClip.Prostrate },
        { "Prostrate Rise", AnimationClip.ProstrateRise },
        { "Prostrate NoNeedle", AnimationClip.ProstrateNoNeedle },
        { "Prostrate Rise Slow", AnimationClip.ProstrateRiseSlow },
        { "ProstrateRiseToKneel", AnimationClip.ProstrateRiseToKneel },
        { "ProstrateRiseToKneel NoLoop", AnimationClip.ProstrateRiseToKneelNoLoop },
        { "ProstrateRiseToWound", AnimationClip.ProstrateRiseToWound },

        { "Talking Standard", AnimationClip.TalkingStandard },
        { "Talking Backward", AnimationClip.TalkingBackward },

        { "Abyss Kneel", AnimationClip.AbyssKneel },
        { "Abyss Kneel Back Idle", AnimationClip.AbyssKneelBackIdle },
        { "Abyss Kneel Back Talk", AnimationClip.AbyssKneelBackTalk },
        { "Abyss Kneel Idle", AnimationClip.AbyssKneelIdle },
        { "Abyss Kneel to Stand", AnimationClip.AbyssKneeltoStand },
        { "Abyss Kneel Turn Back", AnimationClip.AbyssKneelTurnBack },
        { "Kneel To Prostrate", AnimationClip.KneelToProstrate },
        { "Kneeling", AnimationClip.Kneeling },

        { "Acid Death", AnimationClip.AcidDeath },
        { "Death", AnimationClip.Death },
        { "Death Final", AnimationClip.DeathFinal },
        { "Spike Death", AnimationClip.SpikeDeath },
        { "Spike Death Antic", AnimationClip.SpikeDeathAntic },

        { "Beastling Call Fail", AnimationClip.BeastlingCallFail },
        { "Beastling Call Fail Windy", AnimationClip.BeastlingCallFailWindy },
        { "Bellway Call", AnimationClip.BellwayCall },
        { "Fast Travel Call", AnimationClip.FastTravelCall },
        { "Fast Travel Child Arrive", AnimationClip.FastTravelChildArrive },
        { "Fast Travel Fail", AnimationClip.FastTravelFail },
        { "Fast Travel Leap", AnimationClip.FastTravelLeap },

        { "Collect Heart Piece", AnimationClip.CollectHeartPiece },
        { "Collect Heart Piece End", AnimationClip.CollectHeartPieceEnd },
        { "Collect Memory Orb", AnimationClip.CollectMemoryOrb },
        { "Collect Normal 1", AnimationClip.CollectNormal1 },
        { "Collect Normal 1 Q", AnimationClip.CollectNormal1Q },
        { "Collect Normal 2", AnimationClip.CollectNormal2 },
        { "Collect Normal 3", AnimationClip.CollectNormal3 },
        { "Collect Normal 3 Q", AnimationClip.CollectNormal3Q },
        { "Collect Silk Heart", AnimationClip.CollectSilkHeart },
        { "Collect Stand 1", AnimationClip.CollectStand1 },
        { "Collect Stand 2", AnimationClip.CollectStand2 },
        { "Collect Stand 3", AnimationClip.CollectStand3 },
        { "CollectToWound", AnimationClip.CollectToWound },
        { "DropToWounded", AnimationClip.DropToWounded },
        { "Blue Health Over Burst", AnimationClip.BlueHealthOverBurst },
        { "Crest Shrine Powerup Loop", AnimationClip.CrestShrinePowerupLoop },
        { "Hazard Respawn", AnimationClip.HazardRespawn },
        { "Respawn Wake", AnimationClip.RespawnWake },
        { "Pod Bounce", AnimationClip.PodBounce },
        { "Quick Charged", AnimationClip.QuickCharged },
        { "Quick Craft Silk", AnimationClip.QuickCraftSilk },
        { "Sprintmaster Low", AnimationClip.SprintmasterLow },
        { "Sprintmaster Start", AnimationClip.SprintmasterStart },

        { "Dress Flourish", AnimationClip.DressFlourish },
        { "Give Dress", AnimationClip.GiveDress },
        { "Give Dress Idle", AnimationClip.GiveDressIdle },
        { "Enter", AnimationClip.Enter },
        { "Exit", AnimationClip.Exit },
        { "Exit Door To Idle", AnimationClip.ExitDoorToIdle },
        { "Exit To Idle", AnimationClip.ExitToIdle },
        { "Wake", AnimationClip.Wake },
        { "Wake Up Ground", AnimationClip.WakeUpGround },

        { "Hurt Listen Down", AnimationClip.HurtListenDown },
        { "Hurt Listen Up", AnimationClip.HurtListenUp },
        { "Hurt Look Down", AnimationClip.HurtLookDown },
        { "Hurt Look Down Windy", AnimationClip.HurtLookDownWindy },
        { "Hurt Look Down Windy End", AnimationClip.HurtLookDownWindyEnd },
        { "Hurt Look Up", AnimationClip.HurtLookUp },
        { "Hurt Look Up End", AnimationClip.HurtLookUpEnd },
        { "Hurt Look Up Windy", AnimationClip.HurtLookUpWindy },
        { "Hurt Look Up Windy End", AnimationClip.HurtLookUpWindyEnd },
        { "Hurt Talk Down", AnimationClip.HurtTalkDown },
        { "Hurt Talk Up", AnimationClip.HurtTalkUp },
        { "Hurt Talk Up Windy", AnimationClip.HurtTalkUpWindy },
        { "Hurt To Idle", AnimationClip.HurtToIdle },

        { "Needle Fall", AnimationClip.NeedleFall },
        { "Needle Land", AnimationClip.NeedleLand },

        { "Ring Drop Impact", AnimationClip.RingDropImpact },
        { "Ring Eject", AnimationClip.RingEject },
        { "Ring Grab Hornet", AnimationClip.RingGrabHornet },
        { "Ring Grab Rail", AnimationClip.RingGrabRail },
        { "Ring Harpoon Connect", AnimationClip.RingHarpoonConnect },
        { "Ring Look Down", AnimationClip.RingLookDown },
        { "Ring Look Down End", AnimationClip.RingLookDownEnd },
        { "Ring Look Up", AnimationClip.RingLookUp },
        { "Ring Look Up End", AnimationClip.RingLookUpEnd },
        { "Ring Turn", AnimationClip.RingTurn },

        { "Roar Lock", AnimationClip.RoarLock },
        { "Roar To LookUp", AnimationClip.RoarToLookUp },

        { "Spa Surface Idle", AnimationClip.SpaSurfaceIdle },
        { "Spa Surface IdleToSwim", AnimationClip.SpaSurfaceIdleToSwim },
        { "Spa Surface In", AnimationClip.SpaSurfaceIn },
        { "Spa Surface InToIdle", AnimationClip.SpaSurfaceInToIdle },
        { "Spa Surface TurnToSwim", AnimationClip.SpaSurfaceTurnToSwim },

        { "Weaver Pray", AnimationClip.WeaverPray },
        { "Weaver Pray End", AnimationClip.WeaverPrayEnd },
        { "Weaver Pray Prepare", AnimationClip.WeaverPrayPrepare },
        { "Weaver Pray Prepare Front", AnimationClip.WeaverPrayPrepareFront },

        { "Wound", AnimationClip.Wound },
        { "Wound Double Strike", AnimationClip.WoundDoubleStrike },
        { "Wound Zap", AnimationClip.WoundZap },

        { "Bench", AnimationClip.Bench },

        { "Witch Tentacles!", AnimationClip.WitchTentacles },
        { "Shaman Cancel", AnimationClip.ShamanCancel },
        { "Bind Fail Burst", AnimationClip.BindInterrupt },
        { "Tool Magnetite Dice", AnimationClip.ToolMagnetiteDice },
        { "Tool Deep Pearl", AnimationClip.ToolDeepPearl },
        { "Tool Flea Brew", AnimationClip.ToolFleaBrew },
        { "Tool Fractured Mask", AnimationClip.ToolFracturedMask },
        { "Tool Magma Bell", AnimationClip.ToolMagmaBell },
        { "Drill Grind", AnimationClip.DrillGrind },
        { "Drill Grind Charged", AnimationClip.DrillGrindCharged }
    };

    /// <summary>
    /// The burst of a bind with the reserve bind, which both of its clips play. Before the table of the effects, as the
    /// static fields are set in the order they are written: written after it, it was still nothing as the table took
    /// it, and the setup of the effects stopped at it as the client started.
    /// </summary>
    private static readonly ReserveBindBurst ReserveBindBurstEffect = new();

    /// <summary>
    /// Dictionary mapping animation clip enum values to IAnimationEffect instantiations.
    /// </summary>
    private static readonly Dictionary<AnimationClip, IAnimationEffect> AnimationEffects = new() {
        { AnimationClip.Slash, new Slash(SlashBase.SlashType.Normal) },
        { AnimationClip.SlashAlt, new Slash(SlashBase.SlashType.NormalAlt) },
        { AnimationClip.UpSlash, new Slash(SlashBase.SlashType.Up) },
        { AnimationClip.WallSlash, new Slash(SlashBase.SlashType.Wall) },
        { AnimationClip.DownSpike, new DownSpike() }, // Hunter Crest down slash
        { AnimationClip.DownSpikeCharged, new DownSpike(true) }, // Architect Crest charged down slash
        { AnimationClip.DrillGrind, new DrillGrind(false) },
        { AnimationClip.DrillGrindCharged, new DrillGrind(true) },
        { AnimationClip.V3DownSlash, new Slash(SlashBase.SlashType.Down) },
        { AnimationClip.DownSlash, new Slash(SlashBase.SlashType.Down) },
        { AnimationClip.DownSlashAlt, new Slash(SlashBase.SlashType.DownAlt) },
        { AnimationClip.SpinBall, new Slash(SlashBase.SlashType.Down) },
        { AnimationClip.DashAttackAntic, DashSlashAntic.Instance },
        { AnimationClip.DashAttackAntic1, DashSlashAntic.Instance },
        { AnimationClip.DashAttackAntic2, DashSlashAntic.Instance },
        { AnimationClip.DashAttack, new DashSlash(DashSlash.DashSlashType.Shared) },
        { AnimationClip.DashAttack1, new DashSlash(DashSlash.DashSlashType.Witch1) },
        { AnimationClip.DashAttack2, new DashSlash(DashSlash.DashSlashType.Witch2) },
        { AnimationClip.DashUpperAntic, DashSlashAntic.Instance },
        { AnimationClip.DashUpper, new DashSlashReaper() },
        { AnimationClip.WandererDashAttack, new Slash(SlashBase.SlashType.Dash) },
        { AnimationClip.WandererDashAttackAlt, new Slash(SlashBase.SlashType.DashAlt) },
        { AnimationClip.DashAttackCharge, DashSlashAntic.Instance },
        { AnimationClip.DashAttackSlash, new Slash(SlashBase.SlashType.Dash) },
        { AnimationClip.Downstab, new Slash(SlashBase.SlashType.Down) },
        { AnimationClip.SlashTear, new SeafarerTear(SlashBase.SlashType.Tear) },
        { AnimationClip.SlashAltTear, new SeafarerTear(SlashBase.SlashType.TearAlt) },
        { AnimationClip.DashAttackTear, new SeafarerTear(SlashBase.SlashType.DashTear) },
        { AnimationClip.SlashCharged, new NeedleStrike(false) },
        { AnimationClip.SlashChargedLoop, new NeedleStrike(true) },
        { AnimationClip.NeedleArtDash, new NeedleStrike(false) },
        { AnimationClip.NeedleArtAttack, new NeedleStrike(false) },
        { AnimationClip.BindChargeGround, new Bind() },
        { AnimationClip.BindChargeAir, new Bind { BindState = Bind.State.Air } },
        { AnimationClip.BindChargeGroundLand, new Bind { BindState = Bind.State.ShamanDoneFalling } },
        { AnimationClip.BindChargeTwirlGround, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindChargeTwirlAir, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindChargeGroundAlt, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindChargeAirAlt, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindChargeTwirlGroundAlt, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindChargeTwirlAirAlt, new Bind { BindState = Bind.State.Round } },
        { AnimationClip.BindBurstGround, BindBurst.Instance },
        { AnimationClip.BindBurstGroundAlt, BindBurst.Instance },
        { AnimationClip.BindChargeHealBurst, BindBurst.Instance },
        { AnimationClip.BindBurstAir, BindBurst.Instance },
        { AnimationClip.BindBurstAirAlt, BindBurst.Instance },
        { AnimationClip.RageBindBurst, BindBurst.Instance },
        { AnimationClip.RageBindBurstQuick, BindBurst.Instance },
        { AnimationClip.RageBindBurstLong, BindBurst.Instance },
        { AnimationClip.Death, new Death() },
        { AnimationClip.DoubleJump, new FaydownCloak() },
        { AnimationClip.UmbrellaInflate, new DriftersCloak() },

        // Silk Skills
        { AnimationClip.NeedleThrowThrowing, new SilkSpear() },
        { AnimationClip.AirSphereAttack, new ThreadStorm() },
        { AnimationClip.SilkCharge, new SharpDart() },
        { AnimationClip.SilkChargeZap, new SharpDart { Volt = true } },
        { AnimationClip.ParryStance, CrossStitch.StartingInstance },
        { AnimationClip.ParryStanceGround, CrossStitch.StartingInstance },
        { AnimationClip.ParryClash, new CrossStitch() },
        { AnimationClip.SilkBombAntic, new RuneRage { IsAntic = true } },
        { AnimationClip.SilkBossNeedleCast, new PaleNails { IsAntic = true } },

        // Needolin play clips, which send whether the Musician Charm is equipped (see NeedolinCoop)
        { AnimationClip.NeedolinPlay, NeedolinEffect.Instance },
        { AnimationClip.NeedolinSitPlay, NeedolinEffect.Instance },
        { AnimationClip.NeedolinTurn, NeedolinEffect.Instance },
        { AnimationClip.NeedolinSitTurn, NeedolinEffect.Instance },
        { AnimationClip.NeedolinPlayHigh, NeedolinEffect.Instance },
        { AnimationClip.NeedolinPlayHighTransition, NeedolinEffect.Instance },
        { AnimationClip.NeedolinPlayLow, NeedolinEffect.Instance },
        { AnimationClip.NeedolinPlayLowTransition, NeedolinEffect.Instance },
        { AnimationClip.TauntRings, new TauntRings() },
        { AnimationClip.ReserveBindBurstAir, ReserveBindBurstEffect },
        { AnimationClip.ReserveBindBurstGround, ReserveBindBurstEffect },
        { AnimationClip.BlueHealthOverBurst, new BlueHealthBurst() },
    };

    private static readonly Dictionary<AnimationClip, IAnimationEffect> SubAnimationEffects = new() {
        { AnimationClip.WitchTentacles, BindBurst.Instance },
        { AnimationClip.WitchLash, WitchLash.Instance },
        { AnimationClip.WitchHeal, WitchHeal.Instance },
        { AnimationClip.WandererRecoilStabSlash, new Slash(SlashBase.SlashType.RecoilStab) },
        { AnimationClip.ShamanCancel, new Bind { BindState = Bind.State.ShamanCancel } },
        { AnimationClip.BindInterrupt, BindInterrupt.Instance },
        { AnimationClip.BindSilkTurn, BindSilkTurn.Instance },
        { AnimationClip.Bench, new Bench() },

        // Silk Skills
        { AnimationClip.AirSphereRefresh, new ThreadStorm() },
        { AnimationClip.SilkBombLocations, new RuneRage() },
        { AnimationClip.SilkBossNeedleFire, new PaleNails() },

        // Tools
        { AnimationClip.ToolMagnetiteDice, new MagnetiteDice() },
        { AnimationClip.ToolDeepPearl, new DeepPearl() },
        { AnimationClip.ReapHit, new ReapHit() },
        { AnimationClip.ToolFleaBrew, FleaBrew.Instance },
        { AnimationClip.ToolFracturedMask, new FracturedMask() },
        { AnimationClip.ToolMagmaBell, new MagmaBell() },
        { AnimationClip.ToolThrown, new ThrownTool() },

        // Parts of the hero that the game switches on and that end by themselves
        { AnimationClip.HeroChildEffect, HeroChildEffects.Instance },

        // The dust that the game raises anew under the hero as they land, jump or dash back
        { AnimationClip.HeroDust, HeroDust.Instance },

        // What the round of a game that each player plays on their own shows, for the players who watch it
        { AnimationClip.MinigameView, MinigameView.Instance },

        // A thread that the harpoon draws to a ring
        { AnimationClip.HeroHarpoon, HeroHarpoon.Instance },
        { AnimationClip.HeroHit, HeroHit.Instance }
    };

    /// <summary>
    /// The looks of the hero that other players see on that player's character while they show, by kind (see
    /// <see cref="ILook"/>).
    /// </summary>
    private static readonly Dictionary<LookKind, ILook> LookEffects = new() {
        // The game hiding the hero
        { LookKind.Hidden, HeroHidden.Instance },

        // Parts of the hero that stay on until the game switches them off, and what they play
        { LookKind.Parts, HeroChildEffects.Instance },

        // Particles on the hero that the game starts and stops
        { LookKind.Particles, HeroChildParticles.Instance },

        // The dust of running that runs under the hero
        { LookKind.RunDust, HeroDust.Instance },

        // The element that the needle took on from a tool
        { LookKind.NeedleElement, ImbuedNail.Instance },

        // The glow of the lantern that the hero wears
        { LookKind.Lantern, WispLantern.Instance },

        // The brew that speeds the hero up
        { LookKind.Brew, FleaBrew.Instance },

        // The maggots that drip off a maggoted hero
        { LookKind.Maggots, Maggoted.Instance },

        // What the hero carries for a delivery
        { LookKind.Deliveries, DeliveryLooks.Instance },

        // The needle that the harpoon throws, where it is and how it shows
        { LookKind.Needle, HeroHarpoon.Instance },

        // What the ring that the harpoon struck shows of the hold
        { LookKind.HookedRing, HarpoonRingLook.Instance },

        // A figure of the hero that the room shows in its place
        { LookKind.RoomFigure, HeroRoomFigure.Instance },
    };

    #endregion

    /// <summary>
    /// The net client for sending animation updates.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The player manager to get player objects.
    /// </summary>
    private readonly PlayerManager _playerManager;

    /// <summary>
    /// Copied instance of the player data to get positions for targeting of Silk Skills.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Copied instance of the server settings for checking whether PvP, Teams, etc. are enabled.
    /// </summary>
    private ServerSettings _serverSettings;

    /// <summary>
    /// The last animation clip sent.
    /// </summary>
    private string? _lastAnimationClip;

    /// <summary>
    /// The name of the pose in which the hero lies on the ground.
    /// </summary>
    private const string LyingClipName = "Prostrate";

    /// <summary>
    /// The name of the state machine of a door that wakes the hero as they come in by it.
    /// </summary>
    private const string WakeUpFsmName = "Wake Up";

    /// <summary>
    /// Whether the other players were told that the local player lies on the ground where they came in, which the game
    /// has not laid them down on yet (see <see cref="ClipOfArrival"/>).
    /// </summary>
    private bool _liesAsArriving;

    /// <summary>
    /// What says whether the local player is still arriving in the room (see BossRoomCoop.IsLocalPlayerArriving).
    /// </summary>
    public Func<bool>? IsArriving { get; set; }

    /// <summary>
    /// How often the local player says again what their character plays (see <see cref="SendClipState"/>) and which
    /// looks show on it (see <see cref="SendLooks"/>), in seconds: as often as their position.
    /// </summary>
    private const float ClipStateEvery = 1f / 60f;

    /// <summary>
    /// How far a clip that plays once may be ahead on the figure of another player of where that player's character is
    /// in it, in seconds, before it is taken to have been started again in their game. More than a figure falls behind
    /// a character by its clip changes taking a different time over the network from one to the next.
    /// </summary>
    private const float ClipRestartedAfter = 0.15f;

    /// <summary>
    /// How far behind the newest word of another player a word that says how many clip changes they sent, or which of
    /// their updates said their looks, may be before it is taken for a count started over rather than a late word:
    /// their game started anew. No word comes that late.
    /// </summary>
    private const short ClipChangesStartedOver = -1000;

    /// <summary>
    /// How often the clip changes of other players that were put right or left out are written down, in seconds.
    /// </summary>
    private const float ClipLogEvery = 60f;

    /// <summary>
    /// How many clip changes of its character the local player has sent, counted round (see
    /// <see cref="SendClipState"/>).
    /// </summary>
    private ushort _clipChanges;

    /// <summary>
    /// The clip of the last clip change that the local player sent, or null before they sent one on this connection.
    /// </summary>
    private AnimationClip? _stateClip;

    /// <summary>
    /// When the character would have started it from its first frame, in game time: when the local player sent it, less
    /// how far into the clip the frame that the character started it from is.
    /// </summary>
    private float _stateClipSentAt;

    /// <summary>
    /// Its effect info when what its effect sets holds while it plays (see
    /// <see cref="AnimationEffect.HoldsWhileClipPlays"/>), said with it; otherwise null.
    /// </summary>
    private byte[]? _stateEffectInfo;

    /// <summary>
    /// When the local player next says what their character plays, in unscaled time.
    /// </summary>
    private float _nextClipStateAt;

    /// <summary>
    /// How many clip changes each other player had sent by the newest word heard of what their character plays, by ID.
    /// </summary>
    private readonly Dictionary<ushort, ushort> _clipChangesHeard = new();

    /// <summary>
    /// How many times the local player said which looks show on their character, counted round (see
    /// <see cref="SendLooks"/>).
    /// </summary>
    private ushort _looksSaid;

    /// <summary>
    /// When the local player next says which looks show on their character, in unscaled time.
    /// </summary>
    private float _nextLooksAt;

    /// <summary>
    /// Which update of each other player said the newest looks heard of them, by ID (see <see cref="OnPlayerLooks"/>).
    /// </summary>
    private readonly Dictionary<ushort, ushort> _looksHeard = new();

    /// <summary>
    /// The kinds of looks that show on the character of each other player, one bit each, by ID.
    /// </summary>
    private readonly Dictionary<ushort, uint> _looksShown = new();

    /// <summary>
    /// How many clip changes of each other player never arrived and were put right since they were last written down,
    /// and how many came after newer ones and were left out, by ID.
    /// </summary>
    private readonly Dictionary<ushort, (int PutRight, int LeftOut)> _clipFixes = new();

    /// <summary>
    /// How many clip changes of the local player's character were sent from a frame further in than their first since
    /// they were last written down, by clip and frame (see <see cref="Tk2dSpriteAnimatorOnWarpClipToLocalTime"/>).
    /// </summary>
    private readonly Dictionary<(string Clip, int Frame), int> _startsFurtherIn = new();

    /// <summary>
    /// When the clip changes put right or left out, and those sent from further in, are next written down, in unscaled
    /// time.
    /// </summary>
    private float _nextClipLogAt;

    /// <summary>
    /// Whether we should stop sending animations until the scene has changed.
    /// </summary>
    private bool _stopSendingAnimationUntilSceneChange;

    /// <summary>
    /// Whether the current dash has ended and we can start a new one.
    /// </summary>
    private bool _dashHasEnded = true;

    public AnimationManager(
        NetClient netClient,
        PlayerManager playerManager,
        ServerSettings serverSettings,
        Dictionary<ushort, ClientPlayerData> playerData
    ) {
        _netClient = netClient;
        _playerManager = playerManager;
        _playerData = playerData;
        _serverSettings = serverSettings;

        HeroRoomFigure.DressCopy = playerManager.DressStandIn;
        HeldLook.SheetOf = playerManager.FigureSheet;
        HeroCopies.Dress = playerManager.DressHeroCopy;
        HeroCopies.CharacterOf = playerManager.CharacterOf;
        ThrownTool.Players = playerData;
    }

    /// <summary>
    /// Initialize the animation manager by registering packet handlers and initializing animation effects.
    /// </summary>
    public void Initialize(ServerSettings serverSettings) {
        _serverSettings = serverSettings;

        // Set the server settings for all animation effects
        foreach (var effect in AnimationEffects.Values) {
            effect.SetServerSettings(serverSettings);
        }

        foreach (var effect in SubAnimationEffects.Values) {
            effect.SetServerSettings(serverSettings);
        }
    }

    #region Core Animation Hooks

    /// <summary>
    /// Register the game hooks for the animation manager.
    /// </summary>
    public void RegisterHooks() {
        StartClipStatesOver();

        // Register scene change, which is where we update the animation event handler
        SceneManager.activeSceneChanged += OnSceneChange;

        // Register callbacks for tracking the start of playing animation clips
        EventHooks.SpriteAnimatorWarpClipToLocalTime += Tk2dSpriteAnimatorOnWarpClipToLocalTime;
        EventHooks.SpriteAnimatorProcessEvents += Tk2dSpriteAnimatorOnProcessEvents;

        EventHooks.HeroControllerDie += OnDeath;

        // Register FSM hooks for certain bind actions
        HeroController.OnHeroInstanceSet += CreateHeroHooks;
        if (HeroController.SilentInstance != null) {
            CreateHeroHooks(HeroController.instance);
        }

        EventHooks.UseLavaBell += OnMagmaBell;

        ToolCopies.Install();
        ToolCopies.MessageReady += OnToolMessage;
        ThrownTool.ForgetGone();
        MonoBehaviourUtil.Instance.OnUpdateEvent += ToolCopies.Tick;
        MonoBehaviourUtil.Instance.OnUpdateEvent += PartsByClips.Tick;
    }

    /// <summary>
    /// Deregister the game hooks for the animation manager.
    /// </summary>
    public void DeregisterHooks() {
        SceneManager.activeSceneChanged -= OnSceneChange;

        HeroController.OnHeroInstanceSet -= CreateHeroHooks;
        FsmStateActionInjector.UninjectAll();

        MagnetiteDice.Unhook();
        DeepPearl.Unhook();
        ReapHit.Unhook();

        EventHooks.HeroControllerDie -= OnDeath;
        EventHooks.UseLavaBell -= OnMagmaBell;

        ToolCopies.MessageReady -= OnToolMessage;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= ToolCopies.Tick;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= PartsByClips.Tick;

        // Remove listener for benching
        var eventRegister = HeroController.SilentInstance?.gameObject.GetComponents<EventRegister>().FirstOrDefault(r => r.SubscribedEvent == "BENCHREST START");
        if (eventRegister) {
            eventRegister.ReceivedEvent -= OnBench;
        }
    }

    /// <summary>
    /// Callback method when a player animation update is received. Will update the player object with the new
    /// animation.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="clipId">The ID of the animation clip.</param>
    /// <param name="frame">The frame that the animation should play from.</param>
    /// <param name="effectInfo">A byte array containing effect info for the animation.</param>
    /// <param name="showClip">Whether the clip is played too, rather than only its effect: not for a clip change that
    /// came after a newer one (see <see cref="ShowsClipChanges"/>).</param>
    public void OnPlayerAnimationUpdate(ushort id, int clipId, int frame, byte[]? effectInfo, bool showClip = true) {
        var crestType = _playerManager.GetPlayerCrestType(id);
        var animationClip = (AnimationClip) clipId;

        if (!AnimationEffects.TryGetValue(animationClip, out var animationEffect)) {
            SubAnimationEffects.TryGetValue(animationClip, out animationEffect);
        }

        // What the parts of a clip go by comes with the clip, and is noted before the clip brings them out
        if (animationEffect is INotedBeforeClip noted && _playerManager.GetPlayerObject(id) is { } character) {
            noted.Note(character, effectInfo);
        }

        if (showClip) {
            UpdatePlayerAnimation(id, clipId, frame, crestType);
        } else if (ClipEnumNames.ContainsSecond(animationClip)) {
            NoteClipFix(id, putRight: false);
        }

        if (animationEffect != null) {
            var playerObject = _playerManager.GetPlayerObject(id);
            if (!playerObject) {
                return;
            }

            if (_debugLogAnimations) Logger.Info($"Playing animation effect for animation clip: {animationClip}, {animationEffect.GetType()}");

            PlayEffect(id, playerObject, animationEffect, crestType, effectInfo);
        }
    }

    /// <summary>
    /// Plays an effect on the character of another player: of a clip or a sub-animation of theirs, or of a clip change
    /// of theirs that never arrived and was put right from what they play (see <see cref="OnPlayerClipState"/>). One
    /// that can hurt hurts the local player only where the teams have it so.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerObject">Their character.</param>
    /// <param name="effect">The effect.</param>
    /// <param name="crestType">The crest they wear.</param>
    /// <param name="effectInfo">The effect info that came with it.</param>
    private void PlayEffect(
        ushort id,
        GameObject playerObject,
        IAnimationEffect effect,
        CrestType crestType,
        byte[]? effectInfo
    ) {
        if (effect is DamageAnimationEffect damageAnimationEffect) {
            SetShouldDoDamage(id, damageAnimationEffect);
        }

        try {
            effect.Play(playerObject, crestType, effectInfo);
        } catch (Exception e) {
            PartSteps.Tell($"play '{effect.GetType().Name}' on the character of another player", e);
        }
    }

    /// <summary>
    /// Tells an effect that can hurt whether what it shows next of another player may hurt the local player, by the
    /// teams.
    /// </summary>
    /// <param name="id">The ID of the other player.</param>
    /// <param name="effect">The effect.</param>
    private void SetShouldDoDamage(ushort id, DamageAnimationEffect effect) {
        var localPlayerTeam = _playerManager.LocalPlayerTeam;
        var otherPlayerTeam = _playerManager.GetPlayerTeam(id);
        effect.SetShouldDoDamage(
            otherPlayerTeam != localPlayerTeam
            || otherPlayerTeam.Equals(Team.None)
            || localPlayerTeam.Equals(Team.None)
        );
    }

    /// <summary>
    /// Update the animation of the player sprite animator.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="clipId">The ID of the animation clip.</param>
    /// <param name="frame">The frame that the animation should play from.</param>
    /// <param name="crestType">The type of crest the player is using.</param>
    /// <param name="startTime">How far into the clip to start it, in seconds, or 0 to start it at the frame.</param>
    /// <param name="alreadyGoing">Whether the player has been in the clip for a while, as for a player who comes into
    /// the room: what comes once as the clip starts, like a burst or the voice of a taunt, is not shown then.</param>
    /// <returns>Whether a clip was started on the player's figure.</returns>
    public bool UpdatePlayerAnimation(
        ushort id,
        int clipId,
        int frame,
        CrestType crestType,
        float startTime = 0f,
        bool alreadyGoing = false
    ) {
        var playerObject = _playerManager.GetPlayerObject(id);
        if (!playerObject) {
            return false;
        }

        var animationClip = (AnimationClip) clipId;

        if (_debugLogAnimations) Logger.Info($"Received PlayerAnimationUpdate: {animationClip}");

        if (SubAnimationEffects.ContainsKey(animationClip)) {
            if (_debugLogAnimations) Logger.Info($"PlayerAnimationUpdate was sub-effect: {animationClip}");
            return false;
        }

        // Track whether the player is playing the needolin, so needolin range checks count them, and whether they swim,
        // which a creature near them reads (see PlayerFacts)
        NeedolinCoop.OnRemoteAnimation(playerObject!, animationClip);
        PlayerFacts.OnRemoteAnimation(playerObject!, animationClip);

        if (!ClipEnumNames.ContainsSecond(animationClip)) {
            // This happens when we send custom clips, that can't be played by the sprite animator, so for now we
            // don't log it. This warning might be useful if we seem to be missing animations from the player's
            // sprite animator.

            if (_debugLogAnimations) Logger.Warn($"Tried to update animation, but there was no entry for clip ID: {clipId}, enum: {animationClip}");
            return false;
        }

        var clipName = ClipEnumNames[animationClip];
        if (clipName == null) {
            Logger.Warn($"Clip name was null after lookup in {nameof(ClipEnumNames)}");
            return false;
        }

        if (_debugLogAnimations) Logger.Info($"  clipName: {clipName}");

        // Their storm is over as they start another clip, whether or not their figure shows it (see ThreadStorm)
        ThreadStorm.OnCharacterClip(playerObject!, id, clipName);

        // The body of a player lying in their cocoon is kept off the screen, which playing a clip on it would undo
        if (CoopSave.HoldsBackAnimation(id, clipName)) {
            return false;
        }

        // Get the sprite animator and check whether this clip can be played before playing it
        var spriteAnimator = playerObject.GetComponent<tk2dSpriteAnimator>();

        var clip = spriteAnimator.GetClipByName(clipName);

        // Get the config groups for the used crest type, so we can find animation clips that should override the
        // normal animation library
        if (!AnimationUtil.GetConfigsFromCrestType(
            crestType,
            out var configGroup,
            out var overrideGroup
        )) {
            Logger.Warn($"Could not get configs from crest type: {crestType}");
            return false;
        }

        var clipInOverrideGroupLib = false;

        if (overrideGroup != null) {
            if (AnimationUtil.TryFindClipInOverrideGroup(overrideGroup, clipName, out var overrideGroupClip)) {
                // The character's own copy, which draws from sheets of its own, in what its player wears
                clip = _playerManager.FigureClip(
                    playerObject!,
                    overrideGroup.Config.heroAnimOverrideLib,
                    overrideGroupClip!
                );
                clipInOverrideGroupLib = true;
                
                if (_debugLogAnimations) Logger.Info("Found clip in override group's override animation library");
            }
        }

        if (configGroup != null && !clipInOverrideGroupLib) {
            if (AnimationUtil.TryFindClipInOverrideGroup(configGroup, clipName, out var configGroupClip)) {
                clip = _playerManager.FigureClip(
                    playerObject!,
                    configGroup.Config.heroAnimOverrideLib,
                    configGroupClip!
                );
                
                if (_debugLogAnimations) Logger.Info("Found clip in config group's override animation library");
            }
        }

        if (clip == null) {
            Logger.Warn("Could not find clip in normal library, config group's override library, or override group's override library");
            return false;
        }

        // How late the clip is for what comes with it, before the clip's own start is kept within its length below: as
        // far in as it is put right at, or as the frame that its player started it from
        var lateBy = alreadyGoing ? float.PositiveInfinity : startTime > 0f ? startTime : frame / clip.fps;

        if (_debugLogAnimations) Logger.Info($"  playing clip: {clipName}");
        if (startTime <= 0f) {
            spriteAnimator.PlayFromFrame(clip, frame);
        } else {
            spriteAnimator.Play(clip, ClipPlay.WithinClip(clip, startTime), 0f);
        }

        // The parts of the hero that come with the moves of the character come out and go by what it starts, and its
        // taunts say their voice (see PartsByClips)
        PartsByClips.OnCharacterClip(playerObject!, id, clipName, clip, crestType, lateBy);
        TauntVoice.OnCharacterClip(playerObject!, id, clipName, crestType, lateBy);
        return true;
    }

    /// <summary>
    /// The clip that the other players are told that the local player's character plays as they come into a room: the
    /// one that it plays, or the pose on the ground where the game lays them down as they come in, as they wake there
    /// out of a dream. The game does so as it fades the screen in on them, a second and more after they came in, and
    /// another player, whose screen was lit all along, saw them stand there until then and lie down only to get up
    /// (USER 12-01 "又出现了那个从梦境出来本来应该趴着，结果我看我朋友是站着。然后我朋友点了起身她才躺回地面慢慢站起来的bug"). What their
    /// character plays behind the black screen until then stays with them.
    /// </summary>
    /// <param name="gate">The gate by which they come in.</param>
    public AnimationClip ClipOfArrival(string? gate) {
        _liesAsArriving = !string.IsNullOrEmpty(gate) && WakesOnTheGround(gate!);
        if (!_liesAsArriving) {
            return GetCurrentAnimationClip();
        }

        Logger.Info(
            $"[Clips] The character comes in by '{gate}', where the game lays it on the ground, which the other " +
            "players are told now"
        );
        SendClipChange(AnimationClip.Prostrate, null);
        _lastAnimationClip = LyingClipName;
        return AnimationClip.Prostrate;
    }

    /// <summary>
    /// Whether the game lays the hero on the ground as they come in by a gate: the gate has a state machine that wakes
    /// them, with a state that plays the pose.
    /// </summary>
    /// <param name="gate">The gate.</param>
    private static bool WakesOnTheGround(string gate) {
        return PlayMakerFSM.FsmList.Exists(
            machine => machine.gameObject.name == gate && machine.FsmName == WakeUpFsmName &&
                       Array.Exists(machine.Fsm.States, state => Array.Exists(state.Actions, PlaysLying))
        );

        static bool PlaysLying(HutongGames.PlayMaker.FsmStateAction action) {
            return action switch {
                HutongGames.PlayMaker.Actions.Tk2dPlayAnimationWithEvents play => play.clipName,
                HutongGames.PlayMaker.Actions.Tk2dPlayAnimation play => play.clipName,
                _ => null
            } is { Value: LyingClipName };
        }
    }

    /// <summary>
    /// Says again in the packet that is being put together what the local player's character plays now: the clip of
    /// the last clip change they sent, how many they sent, and how far into that clip the character is. A clip change
    /// is said once, in a packet that is not sent again if it is lost on the way; said with every update, what the
    /// character plays reaches the other players with the next one that arrives (see <see cref="OnPlayerClipState"/>).
    /// </summary>
    public void SendClipState() {
        WriteDownClipFixes();

        if (_stateClip is not { } clip || Time.unscaledTime < _nextClipStateAt) {
            return;
        }

        _nextClipStateAt = Time.unscaledTime + ClipStateEvery;
        var playedFor = Mathf.Clamp((Time.time - _stateClipSentAt) * 1000f, 0f, ushort.MaxValue);
        _netClient.UpdateManager.UpdatePlayerClipState(_clipChanges, clip, (ushort) playedFor, _stateEffectInfo);
    }

    /// <summary>
    /// Sends a clip change of the local player's character, counted, and from then on says with every update that the
    /// character plays its clip (see <see cref="SendClipState"/>).
    /// </summary>
    /// <param name="animationClip">The clip.</param>
    /// <param name="effectInfo">The effect info of the clip, if it has an effect.</param>
    /// <param name="startFrame">The frame that the character starts it from.</param>
    /// <param name="startedAt">How far into it that frame is, in seconds.</param>
    private void SendClipChange(
        AnimationClip animationClip,
        byte[]? effectInfo,
        int startFrame = 0,
        float startedAt = 0f
    ) {
        _clipChanges = unchecked((ushort) (_clipChanges + 1));
        _stateClip = animationClip;
        _stateClipSentAt = Time.time - startedAt;
        _stateEffectInfo = AnimationEffects.TryGetValue(animationClip, out var effect) &&
                           effect is AnimationEffect { HoldsWhileClipPlays: true }
            ? effectInfo
            : null;
        _netClient.UpdateManager.UpdatePlayerClipChange(
            animationClip,
            (byte) startFrame,
            effectInfo,
            _clipChanges,
            (ushort) (startedAt * 1000f),
            _stateEffectInfo
        );
    }

    /// <summary>
    /// Starts over what the local player says and hears of the clips that characters play, for a new connection.
    /// <list type="bullet">
    /// <item>The counts of a player whose game started anew begin again: kept, they made the clip changes of that
    /// player look late, and these were left out.</item>
    /// <item>What the local character played before it is not what it plays now: said again, it put a new figure of
    /// theirs on a clip they had left while not connected.</item>
    /// <item>The last clip sent is forgotten, so that the next one is sent even when it is that clip.</item>
    /// </list>
    /// </summary>
    private void StartClipStatesOver() {
        _stateClip = null;
        _stateEffectInfo = null;
        _lastAnimationClip = null;
        _clipChangesHeard.Clear();
        ForgetLooks();
    }

    /// <summary>
    /// Whether the clip changes in an update of another player are to be played, by how many clip changes the player
    /// said they had sent in it: not when a newer word of what their character plays came already, as then these came
    /// late, and their clips are over in the player's game.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="clipChanges">How many clip changes they said they had sent in the update.</param>
    public bool ShowsClipChanges(ushort id, ushort clipChanges) {
        if (!_clipChangesHeard.TryGetValue(id, out var heard)) {
            return true;
        }

        var behind = (short) (clipChanges - heard);
        return behind >= 0 || behind < ClipChangesStartedOver;
    }

    /// <summary>
    /// Takes what another player said their character plays now, which puts right a clip change of theirs that never
    /// arrived: when they sent a change since the last word of it, and their figure plays another clip than the one
    /// they said, that clip is started on it from where their character is in it. Its effect, such as the flash of a
    /// slash, stays lost, unless what the effect sets holds while the clip plays (see
    /// <see cref="AnimationEffect.HoldsWhileClipPlays"/>). A clip that plays once and that they started again counts
    /// as another clip.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="clipChanges">How many clip changes they had sent.</param>
    /// <param name="clipId">The clip of the last of them, which their character plays.</param>
    /// <param name="clipTime">How far into it their character is, in milliseconds.</param>
    /// <param name="effectInfo">The effect info of that clip, when what its effect sets holds while it plays.</param>
    public void OnPlayerClipState(ushort id, ushort clipChanges, ushort clipId, ushort clipTime, byte[]? effectInfo) {
        if (_clipChangesHeard.TryGetValue(id, out var heard)) {
            var ahead = (short) (clipChanges - heard);
            if (ahead == 0 || ahead < 0 && ahead >= ClipChangesStartedOver) {
                return;
            }
        }

        // Heard only by a figure that is there. An update that came before it, such as one that overtook the word of
        // its player coming in, was played on nothing; taken as heard, it kept the first word after it from putting
        // the new figure right
        var playerObject = _playerManager.GetPlayerObject(id);
        if (!playerObject) {
            return;
        }

        _clipChangesHeard[id] = clipChanges;

        var animationClip = (AnimationClip) clipId;
        if (!ClipEnumNames.ContainsSecond(animationClip)) {
            return;
        }

        var spriteAnimator = playerObject.GetComponent<tk2dSpriteAnimator>();
        var shown = spriteAnimator.CurrentClip;
        var startTime = clipTime / 1000f;
        if (shown != null && shown.name == ClipEnumNames[animationClip] &&
            (shown.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once ||
             spriteAnimator.ClipTimeSeconds - startTime < ClipRestartedAfter)) {
            return;
        }

        // What the parts of the clip go by, which came with what they play, is noted before the clip brings them out,
        // as with a clip change (see OnPlayerAnimationUpdate)
        if (effectInfo != null && AnimationEffects.TryGetValue(animationClip, out var notedEffect) &&
            notedEffect is INotedBeforeClip noted) {
            noted.Note(playerObject, effectInfo);
        }

        // Counted only when a clip was started: not one held back on a body in its cocoon, or one missing for a crest
        var crestType = _playerManager.GetPlayerCrestType(id);
        if (UpdatePlayerAnimation(id, clipId, 0, crestType, startTime)) {
            NoteClipFix(id, putRight: true);
        }

        if (effectInfo != null && AnimationEffects.TryGetValue(animationClip, out var effect) &&
            effect is AnimationEffect { HoldsWhileClipPlays: true }) {
            PlayEffect(id, playerObject, effect, crestType, effectInfo);
        }
    }

    /// <summary>
    /// Says in the packet that is being put together which looks show on the local player's character now, each with
    /// what it shows, and says none when none shows (see <see cref="ILook"/>): said with every update, a look that
    /// stopped showing ends on the character in the other games with the next update that arrives.
    /// </summary>
    public void SendLooks() {
        if (Time.unscaledTime < _nextLooksAt) {
            return;
        }

        _nextLooksAt = Time.unscaledTime + ClipStateEvery;
        var looks = new List<LookInfo>();
        foreach (var (kind, effect) in LookEffects) {
            try {
                if (effect.LocalLook() is { } info) {
                    looks.Add(new LookInfo { Kind = (byte) kind, Info = info });
                }
            } catch (Exception e) {
                PartSteps.Tell($"say the look '{kind}' of the hero to the other players", e);
            }
        }

        _looksSaid = unchecked((ushort) (_looksSaid + 1));
        _netClient.UpdateManager.UpdatePlayerLooks(_looksSaid, looks);
    }

    /// <summary>
    /// Takes which looks another player said show on their character now, unless a newer word of them came already:
    /// every look in it shows, or keeps showing, with what it shows, and every look that showed and is not in it ends at
    /// once. The first word heard of a figure ends whatever it showed before it, like the moment that a player who just
    /// came in is kept hidden until they say whether the game hides them (see <see cref="HeroHidden.HideNewcomer"/>).
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="stamp">Which update of theirs said them, counted round.</param>
    /// <param name="looks">The looks that show.</param>
    public void OnPlayerLooks(ushort id, ushort stamp, List<LookInfo> looks) {
        if (_looksHeard.TryGetValue(id, out var heard)) {
            var ahead = (short) (stamp - heard);
            if (ahead == 0 || ahead < 0 && ahead >= ClipChangesStartedOver) {
                return;
            }
        }

        // Heard only by a figure that is there, as what its player plays (see OnPlayerClipState)
        var playerObject = _playerManager.GetPlayerObject(id);
        if (!playerObject) {
            return;
        }

        _looksHeard[id] = stamp;
        var first = !_looksShown.TryGetValue(id, out var wasShown);

        uint shown = 0;
        foreach (var look in looks) {
            var kind = (LookKind) look.Kind;
            if (!LookEffects.TryGetValue(kind, out var effect)) {
                continue;
            }

            var bit = 1u << look.Kind;
            if ((wasShown & bit) == 0) {
                Logger.Info($"[Looks] Player {id} shows '{kind}' on their character");
            }

            // The trail of a poisoned brew can hurt
            if (effect is DamageAnimationEffect damageAnimationEffect) {
                SetShouldDoDamage(id, damageAnimationEffect);
            }

            shown |= bit;
            try {
                effect.Show(playerObject!, look.Info);
            } catch (Exception e) {
                PartSteps.Tell($"show the look '{kind}' of another player", e);
            }
        }

        foreach (var (kind, effect) in LookEffects) {
            var bit = 1u << (int) kind;
            if ((shown & bit) != 0 || !first && (wasShown & bit) == 0) {
                continue;
            }

            if ((wasShown & bit) != 0) {
                Logger.Info($"[Looks] Player {id} no longer shows '{kind}' on their character");
            }

            EndLook(kind, effect, playerObject!);
        }

        _looksShown[id] = shown;
    }

    /// <summary>
    /// Ends a look on the character of another player.
    /// </summary>
    private static void EndLook(LookKind kind, ILook look, GameObject playerObject) {
        try {
            look.End(playerObject);
        } catch (Exception e) {
            PartSteps.Tell($"end the look '{kind}' of another player", e);
        }
    }

    /// <summary>
    /// Ends every look on the character of another player, which is put away.
    /// </summary>
    /// <param name="playerObject">The character.</param>
    public static void EndLooks(GameObject playerObject) {
        foreach (var (kind, look) in LookEffects) {
            EndLook(kind, look, playerObject);
        }
    }

    /// <summary>
    /// Forgets the looks heard of other players, or of one of them: their figure takes its looks from the next word of
    /// them, not from a word heard before it was there.
    /// </summary>
    /// <param name="id">The ID of the player, or null for every player.</param>
    private void ForgetLooks(ushort? id = null) {
        if (id is { } one) {
            _looksHeard.Remove(one);
            _looksShown.Remove(one);
        } else {
            _looksHeard.Clear();
            _looksShown.Clear();
        }
    }

    /// <summary>
    /// Counts a clip change of another player that was put right or left out, for the log.
    /// </summary>
    private void NoteClipFix(ushort id, bool putRight) {
        _clipFixes.TryGetValue(id, out var fixes);
        _clipFixes[id] = putRight ? (fixes.PutRight + 1, fixes.LeftOut) : (fixes.PutRight, fixes.LeftOut + 1);
    }

    /// <summary>
    /// Writes down how many clip changes of other players were put right and left out, and how many of the local
    /// player's were sent from further in than their first frame, once a minute when any were.
    /// </summary>
    private void WriteDownClipFixes() {
        if (Time.unscaledTime < _nextClipLogAt) {
            return;
        }

        _nextClipLogAt = Time.unscaledTime + ClipLogEvery;
        if (_startsFurtherIn.Count > 0) {
            Logger.Info(
                $"[Clips] {DateTime.Now:HH:mm:ss} In the last minute, the character started clips from further in " +
                "than their first frame, and the other players were told of each with its frame: " +
                string.Join(
                    ", ",
                    _startsFurtherIn.Select(pair => $"'{pair.Key.Clip}' from {pair.Key.Frame} {pair.Value}x")
                )
            );
            _startsFurtherIn.Clear();
        }

        if (_clipFixes.Count == 0) {
            return;
        }

        Logger.Info(
            $"[Clips] {DateTime.Now:HH:mm:ss} In the last minute, of the clip changes of other players, " +
            string.Join(
                "; ",
                _clipFixes.Select(pair =>
                    $"player {pair.Key}: {pair.Value.PutRight} that never arrived were put right from what they " +
                    $"play, {pair.Value.LeftOut} that came after newer ones were left out"
                )
            )
        );
        _clipFixes.Clear();
    }

    /// <summary>
    /// Callback method when the scene changes.
    /// </summary>
    /// <param name="oldScene">The old scene instance.</param>
    /// <param name="newScene">The name scene instance.</param>
    private void OnSceneChange(Scene oldScene, Scene newScene) {
        // A scene change occurs, so we can send again
        _stopSendingAnimationUntilSceneChange = false;

        // The figures of other players are made anew, and take what their players play from the next word of it
        _clipChangesHeard.Clear();
        ForgetLooks();
    }

    /// <summary>
    /// Callback method when a player enters the scene. Their new figure takes what they play from the next word of it,
    /// not from a count heard before it was there, or from a word that was on its way when they left.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    public void OnPlayerEnterScene(ushort id) {
        _clipChangesHeard.Remove(id);
        ForgetLooks(id);
    }

    /// <summary>
    /// Callback method when a player leaves the scene. A figure that comes back takes what its player plays from the
    /// next word of it.
    /// </summary>
    /// <param name="player">The player that left the scene.</param>
    public void OnPlayerLeaveScene(ClientPlayerData player) {
        _clipChangesHeard.Remove(player.Id);
        ForgetLooks(player.Id);
    }

    /// <summary>
    /// Callback method when an animation fires in the sprite animator.
    /// </summary>
    /// <param name="clip">The sprite animation clip.</param>
    /// <param name="startFrame">The frame that the character starts it from.</param>
    /// <param name="startedAt">How far into it that frame is, in seconds.</param>
    private void OnAnimationEvent(tk2dSpriteAnimationClip clip, int startFrame = 0, float startedAt = 0f) {
        if (_debugLogAnimations) Logger.Info($"Animation event with name: {clip.name}");

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        // If we need to stop sending until a scene change occurs, we skip
        if (_stopSendingAnimationUntilSceneChange) {
            return;
        }

        // On the way in to where the game lays them on the ground, which the other players were told of as they came in
        // (see ClipOfArrival)
        if (_liesAsArriving) {
            if (clip.name != LyingClipName && IsArriving?.Invoke() == true) {
                return;
            }

            _liesAsArriving = false;
        }

        // If this is a clip that should be handled by the animation controller hook, we return
        if (AnimationControllerClipNames.Contains(clip.name)) {
            // Update the last clip name
            _lastAnimationClip = clip.name;

            return;
        }

        if (_debugLogAnimations) Logger.Info($"  conditions 1: {clip.name.Equals(_lastAnimationClip)}, {clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once}, {!AllowedLoopAnimations.Contains(clip.name)}");

        // Skip event handling when we already handled this clip, unless it is a clip with wrap mode once
        if (clip.name.Equals(_lastAnimationClip)
            && clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once
            && !AllowedLoopAnimations.Contains(clip.name)) {
            return;
        }

        if (_debugLogAnimations) Logger.Info($"  conditions 2: {clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Loop}, {clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.LoopSection}, {clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once}");

        // Skip clips that do not have the wrap mode loop, loop-section, once or single. A clip of a single frame is a
        // pose that the hero holds - lying on the ground after a dream sent them out, kneeling, asleep on a bench, the
        // pull of the harpoon - and it was skipped too: the other players saw the player stand where they lay, until
        // the getting up began (USER 10-31 "她还没有动作的时候站着，但是实际上出梦境是躺着的"). Of the clips that go
        // over the network these five are the only ones of a single frame, and none ping-pongs or picks frames at random
        if (clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Loop &&
            clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.LoopSection &&
            clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once &&
            clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Single) {
            return;
        }

        if (clip.wrapMode == tk2dSpriteAnimationClip.WrapMode.Single) {
            Logger.Info($"[Clips] The character holds the pose '{clip.name}', which the other players are told of");
        }

        // Make sure that when we enter a building, we don't transmit any more animation events
        // TODO: the same issue applied to exiting a building, but that is less trivial to solve
        if (clip.name.Equals("Enter")) {
            _stopSendingAnimationUntilSceneChange = true;
        }

        // Check special case of downwards dashes that trigger the animation event twice
        // We only send it once if the current dash has ended
        if (clip.name.Equals("Dash Down Test1")
            || clip.name.Equals("Shadow Dash Down Test1")
            || clip.name.Equals("Shadow Dash Down Sharp Test1")) {
            if (!_dashHasEnded) {
                return;
            }

            _dashHasEnded = false;
        }

        if (!ClipEnumNames.ContainsFirst(clip.name)) {
            Logger.Warn($"Player sprite animator played unknown clip, name: {clip.name}");
            return;
        }

        var animationClip = ClipEnumNames[clip.name];

        if (startFrame != 0) {
            _startsFurtherIn.TryGetValue((clip.name, startFrame), out var starts);
            _startsFurtherIn[(clip.name, startFrame)] = starts + 1;
        }

        // A stand-in for a part of a bind that has no clip of its own is only an effect, and the figure stays on the
        // clip of the last change. It is sent uncounted, and what the character plays stays that clip: said instead, a
        // clip change lost just before it could not be put right
        if (SubAnimationEffects.TryGetValue(animationClip, out var subEffect)) {
            _netClient.UpdateManager.UpdatePlayerAnimation(animationClip, 0, subEffect.GetEffectInfo());
        } else {
            SendClipChange(
                animationClip,
                AnimationEffects.TryGetValue(animationClip, out var effect) ? effect.GetEffectInfo() : null,
                startFrame,
                startedAt
            );
        }

        if (_debugLogAnimations) Logger.Info($"  Sending animation: {animationClip}");

        // Update the last clip name, since it changed
        _lastAnimationClip = clip.name;
    }

    /// <summary>
    /// Creates hooks for the Witch Tentacles and Shaman Cancel states in
    /// the Bind fsm once the HeroController is ready.
    /// </summary>
    private void CreateHeroHooks(HeroController hc) {
        // Initialize warding bell FSM if it isn't already.
        // This fills it in with the template
        var bellFsm = HeroController.instance.bellBindFSM;
        if (!bellFsm.fsm.initialized) {
            bellFsm.Init();
        }

        CreateSkillHooks();
        CreateToolHooks();

        HeroChildEffects.Watch(hc, effectInfo => SendSubAnimation(AnimationClip.HeroChildEffect, effectInfo));
        HeroChildParticles.Watch(hc);
        HeroHidden.Watch(hc);
        HeroRoomFigure.Watch(hc);
        HeroDust.Watch(hc, effectInfo => SendSubAnimation(AnimationClip.HeroDust, effectInfo));
        HeroHarpoon.Watch(hc, effectInfo => SendSubAnimation(AnimationClip.HeroHarpoon, effectInfo));
        HeroHit.Watch(hc, effectInfo => SendSubAnimation(AnimationClip.HeroHit, effectInfo));
        WitchLash.Watch(hc, effectInfo => SendSubAnimation(AnimationClip.WitchLash, effectInfo));
        WitchHeal.Watch(effectInfo => SendSubAnimation(AnimationClip.WitchHeal, effectInfo));
        BeamShot.Watch(hc, OnToolMessage);

        // The stab that the Wanderer crest may follow the bounce of its dash attack with: its slash is said as the game
        // starts it, which is a moment into the clip of the stab, the second of its triggers. The bounce and the stab
        // went to nobody, as clips the list did not have, and nothing of the stab showed on the character (the user's
        // log of 12-03, 21:44:45.394; USER 12-05 "第7个去修")
        FsmStateActionInjector.Inject(
            hc.sprintFSM.GetState("RecoilStab Attack"),
            _ => SendSubAnimation(AnimationClip.WandererRecoilStabSlash, SlashBase.GetSlashEffectInfo()),
            name: "Wanderer RecoilStab"
        );

        // Find bind FSM
        var heroFsms = hc.GetComponents<PlayMakerFSM>();

        var bindFsm = heroFsms.FirstOrDefault(fsm => fsm.FsmName == "Bind");
        if (bindFsm != null) {
            // Find FSM states to inject
            var tentacles = bindFsm.GetState("Witch Tentancles!"); // no that's not a typo... at least on my end
            FsmStateActionInjector.Inject(tentacles, OnWitchTentacles, 4);
        
            var shamanCancel = bindFsm.GetState("Shaman Air Cancel");
            FsmStateActionInjector.Inject(shamanCancel, OnShamanCancel);

            var bindInterrupt = bindFsm.GetState("Remove Silk?");
            FsmStateActionInjector.Inject(bindInterrupt, OnBindInterrupt, 2);

            // Which way the silk of each round faces, told just after the game gives it its way (see BindSilkTurn)
            foreach (var name in BindSilkTurn.TurningStates) {
                var state = bindFsm.GetState(name);
                var turn = Array.FindIndex(state.Actions, action => action is SetScale);
                if (turn < 0) {
                    Logger.Warn($"Bind FSM state '{name}' gives the silk no way, so the way of its silk is not told");
                    continue;
                }

                FsmStateActionInjector.Inject(
                    state,
                    _ => SendSubAnimation(AnimationClip.BindSilkTurn, BindSilkTurn.Instance.GetEffectInfo()),
                    turn + 1,
                    "Bind Silk Turn"
                );
            }
        } else {
            Logger.Warn("Unable to find Bind FSM to hook.");
        }

        // Add listener for benching
        var eventRegister = hc.gameObject.GetComponents<EventRegister>().FirstOrDefault(r => r.SubscribedEvent == "BENCHREST START");
        if (eventRegister) {
            eventRegister.ReceivedEvent += OnBench;
        }
    }

    #endregion

    #region Bind Hooks

    /// <summary>
    /// Animation subanimation hook for the Witch Tentacles FSM state.
    /// </summary>
    private void OnWitchTentacles(PlayMakerFSM fsm) {
        var dummyClip = new tk2dSpriteAnimationClip {
            name = "Witch Tentacles!",
            wrapMode = tk2dSpriteAnimationClip.WrapMode.Once
        };
        OnAnimationEvent(dummyClip);
    }

    /// <summary>
    /// Animation subanimation hook for the Shaman Air Cancel FSM state.
    /// </summary>
    
    private void OnShamanCancel(PlayMakerFSM fsm) {
        var dummyClip = new tk2dSpriteAnimationClip {
            name = "Shaman Cancel",
            wrapMode = tk2dSpriteAnimationClip.WrapMode.Once
        };
        OnAnimationEvent(dummyClip);
    }
    
    /// <summary>
    /// Animation subanimation hook for interrupted binds.
    /// </summary>
    private void OnBindInterrupt(PlayMakerFSM fsm) {
        var dummyClip = new tk2dSpriteAnimationClip {
            name = "Bind Fail Burst",
            wrapMode = tk2dSpriteAnimationClip.WrapMode.Once
        };
        OnAnimationEvent(dummyClip);
    }

    #endregion

    /// <summary>
    /// Sends a sub-animation of the local hero, whose effect info says all there is to it, to the other players.
    /// </summary>
    /// <param name="clip">The sub-animation.</param>
    /// <param name="effectInfo">Its effect info.</param>
    private void SendSubAnimation(AnimationClip clip, byte[] effectInfo) {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(clip, 0, effectInfo);
    }

    #region Silk Skill Hooks

    /// <summary>
    /// Creates hooks for silk skills.
    /// </summary>
    private void CreateSkillHooks() {
        // Silk skill injections
        var silkSkillFsm = HeroController.instance.silkSpecialFSM;
        if (silkSkillFsm == null) {
            Logger.Warn("Unable to find Silk Skill FSM to hook.");
            return;
        }

        // Thread Storm
        var threadStormExtend = silkSkillFsm.GetState("Extend");
        FsmStateActionInjector.Inject(threadStormExtend, OnThreadStormExtend);

        // Rune Rage
        var sonarBuildArray = silkSkillFsm.GetState("Build Enemy Array");
        FsmStateActionInjector.Inject(sonarBuildArray, OnBuildRuneRageArray);

        var blastFinished = silkSkillFsm.GetState("Silk Bomb Recover");
        FsmStateActionInjector.Inject(blastFinished, OnRuneBlastFinished);

        // Pale Nails
        var nailObject = silkSkillFsm.GetAction<SpawnObjectFromGlobalPool>("BossNeedle Cast", 5)?.gameObject.Value;
        var nailFsm = nailObject?.LocateMyFSM("Control");
        if (nailObject == null || nailFsm == null) {
            Logger.Warn("Unable to find Pale Nail FSM to hook.");
            return;
        }

        // Find all existing pale nails
        List<GameObject> nails = [
            nailObject
        ];

        if (ObjectPool.instance.pooledObjects.TryGetValue(nailObject, out var globalPoolNails)) {
            nails.AddRange(globalPoolNails);
        }

        // Add injector components to all current instances of nails
        foreach (var nail in nails) {
            var injector = nail.AddComponent<FsmActionInjectorComponent>();
            List<FsmActionInjectorComponent.Injection> injections = [
                new() {
                    fsmName = nailFsm.FsmName,
                    fsmStateName = "Follow HeroFacingLeft",
                    actionIndex = 12,
                    Hook = OnPaleNailAttackCheck,
                    hookName = "Nail Target"
                },

                new() {
                    fsmName = nailFsm.FsmName,
                    fsmStateName = "Follow HeroFacingRight",
                    actionIndex = 12,
                    Hook = OnPaleNailAttackCheck,
                    hookName = "Nail Target"
                },

                new() {
                    fsmName = nailFsm.FsmName,
                    fsmStateName = "Fire Antic",
                    actionIndex = 0,
                    Hook = OnPaleNailFire,
                    hookName = "Nail Fire"
                }
            ];

            injector.SetInjections(injections);
        }
    }

    /// <summary>
    /// Animation subanimation hook for extending a thread storm.
    /// </summary>
    private void OnThreadStormExtend(PlayMakerFSM fsm) {
        var effectInfo = BaseSilkSkill.GetEffectFlags();
        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.AirSphereRefresh, 0, effectInfo);
    }

    /// <summary>
    /// Influences Rune Rage to be able to target players that can be attacked.
    /// </summary>
    private void OnBuildRuneRageArray(PlayMakerFSM fsm) {
        // The clusters that the cast puts down from here are numbered by it (see RuneRolls)
        RuneRolls.BeginCast();

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        // Find tracker for Rune Rage
        var sonarObject = HeroController.instance.gameObject
            .FindGameObjectInChildren("Special Attacks")?
            .FindGameObjectInChildren("Sonar Enemy Tracker");

        if (sonarObject == null) return;

        // Get needed components
        var sonar = sonarObject.GetComponent<TrackTriggerObjects>();
        if (sonar == null) return;

        var sonarCollider = sonarObject.GetComponent<CircleCollider2D>();
        if (sonarCollider == null) return;

        // Remove any old player objects
        sonar.Refresh();

        // No need to target if pvp is off
        if (!_serverSettings.IsPvpEnabled) {
            return;
        }

        var radius = sonarCollider.radius * sonar.transform.GetScaleX();

        var inSonar = sonar.insideObjectsList;

        // Find all players within sonar
        foreach (var player in _playerData.Values) {
            if (!player.IsInLocalScene || !player.PlayerObject) {
                continue;
            }

            // Don't bother to target players on same team
            if (_serverSettings.TeamsEnabled && player.Team == _playerManager.LocalPlayerTeam && player.Team != Team.None) {
                inSonar.Remove(player.PlayerObject);
                continue;
            }

            var collider = player.PlayerObject.GetComponent<BoxCollider2D>();
            if (!collider) continue;

            // Determine if the player is within the sonar circle
            var closestPlayerPoint = collider.ClosestPoint(sonarCollider.transform.position);
            var distanceFromCenter = Vector2.Distance(closestPlayerPoint, sonarCollider.transform.position);

            if (distanceFromCenter <= radius) {
                inSonar.AddIfNotPresent(player.PlayerObject);
            } else {
                inSonar.Remove(player.PlayerObject);
            }
        }
    }

    /// <summary>
    /// Animation hook to send the number of the Rune Rage cast and where its clusters are, read from the clusters once
    /// all are down: a cluster put on an enemy is at the enemy, moved a little at random, and one put down at random
    /// is placed after it comes out of the pool.
    /// </summary>
    private void OnRuneBlastFinished(PlayMakerFSM fsm) {
        // The seeds rolled for the clusters and their blasts go apart and reliably, as the effect info has no room for
        // them: the other games play each cluster once its seeds are there (see RuneRage)
        var seeds = RuneRolls.TakeCastSeeds();
        if (seeds.Count > 0 && _netClient.IsConnected) {
            _netClient.UpdateManager.SetCoopSaveUpdate(new CoopSaveUpdate {
                TargetId = CoopTargets.Everyone,
                Kind = CoopSaveUpdateKind.SkillSeeds,
                Key = RuneRolls.Cast,
                Bytes = seeds.ToBytes(RuneRolls.CastStart(RuneRolls.Cast))
            });
        }

        var effectInfo = RuneRage.EncodeClusters(
            BaseSilkSkill.GetEffectFlags(),
            RuneRolls.Cast,
            RuneRolls.TakeCastClusters()
        );
        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.SilkBombLocations, 0, effectInfo);
    }

    /// <summary>
    /// Influences Pail Nails to be able to target players that can be attacked.
    /// </summary>
    private void OnPaleNailAttackCheck(PlayMakerFSM fsm) {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        var sonarObject = fsm.gameObject;

        // Get needed components
        var sonar = sonarObject.GetComponentInChildren<TrackTriggerObjectsLineOfSight>();
        if (sonar == null) return;

        var sonarCollider = sonarObject.GetComponentInChildren<CircleCollider2D>();
        if (sonarCollider == null) return;

        // Remove any old player objects
        sonar.Refresh();

        // Don't bother targeting if PvP is off
        if (!_serverSettings.IsPvpEnabled) {
            return;
        }

        var radius = sonarCollider.radius * sonar.transform.GetScaleX();
        var inSonar = sonar.insideObjectsList;

        // Find all players within sonar
        foreach (var player in _playerData.Values) {
            if (!player.IsInLocalScene || !player.PlayerObject) {
                continue;
            }

            // Don't bother to target players on same team
            if (_serverSettings.TeamsEnabled && player.Team == _playerManager.LocalPlayerTeam && player.Team != Team.None) {
                continue;
            }

            var collider = player.PlayerObject.GetComponent<BoxCollider2D>();
            if (!collider) continue;

            // Determine if the player is within the sonar circle and is not obstructed
            var closestPlayerPoint = collider.ClosestPoint(sonarCollider.transform.position);
            var distanceFromCenter = Vector2.Distance(closestPlayerPoint, sonarCollider.transform.position);

            if (distanceFromCenter <= radius && sonar.IsCounted(collider.gameObject)) {
                inSonar.AddIfNotPresent(player.PlayerObject);
            }
        }
    }

    /// <summary>
    /// Sends an update to fire a set of nails, at a specific target or without one.
    /// </summary>
    private void OnPaleNailFire(PlayMakerFSM fsm) {
        // Only get info from one needle position (the first one)
        var needleOffset = fsm.FsmVariables.GetFsmVector3("Offset");
        // ReSharper disable once CompareOfFloatsByEqualityOperator
        if (needleOffset.Value.x != 3) return;

        // Send it with no target too: the copy of the nails fires when this game fired them, and only fires by
        // itself if this word never comes.
        var target = fsm.FsmVariables.FindFsmGameObject("Target").Value;
        var effectInfo = target == null ? PaleNails.NoTargetInfo() : PaleNails.EncodeTargetInfo(target);
        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.SilkBossNeedleFire, 0, effectInfo);
    }

    #endregion

    #region Tool Hooks

    /// <summary>
    /// Creates hooks for tools.
    /// </summary>
    private void CreateToolHooks() {
        MagnetiteDice.Hook(OnDiceEnable);
        DeepPearl.Hook(OnDeepPearl);
        ReapHit.Hook(OnReapHit);
        MagmaBell.HookRecharge(OnMagmaBellRecharge);

        var toolFsm = HeroController.instance.toolsFSM;
        var brewBurst = toolFsm.GetState("Flea Brew Burst");
        FsmStateActionInjector.Inject(brewBurst, OnFleaBrew, 0, "Flea Brew");

        var maskFsm = HeroController.instance.gameObject
            .FindGameObjectInChildren("Charm Effects")?
            .FindGameObjectInChildren("Fractured Mask Break")?
            .LocateMyFSM("Spawn Effect");

        if (maskFsm) {
            var maskEffect = maskFsm.GetState("Instantiate Effect");
            FsmStateActionInjector.Inject(maskEffect, OnFracturedMaskBreak, 0, "Fractured Mask Break");
        }
    }

    /// <summary>
    /// Sends a message about a thing that a tool of the local player threw or spawned, for the other players to see, or
    /// the word that a thing of another player's hurt the local player, for theirs to break.
    /// </summary>
    /// <param name="message">The message, as the effect info of the animation.</param>
    private void OnToolMessage(byte[] message) {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolThrown, 0, message);
    }

    /// <summary>
    /// Hook for the magnetite dice being triggered.
    /// </summary>
    private void OnDiceEnable() {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolMagnetiteDice);
    }

    /// <summary>
    /// Hook for the deep pearl taking a mask off a blow.
    /// </summary>
    private void OnDeepPearl() {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolDeepPearl);
    }

    /// <summary>
    /// Hook for the tear of a blow of the reaper crest, with where it is, how it is turned and how big.
    /// </summary>
    private void OnReapHit(byte[] tear) {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ReapHit, effectInfo: tear);
    }

    /// <summary>
    /// Hook for the flea brew being triggered.
    /// </summary>
    private void OnFleaBrew(PlayMakerFSM fsm) {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolFleaBrew);
    }

    /// <summary>
    /// Hook for the fractured mask being triggered.
    /// </summary>
    private void OnFracturedMaskBreak(PlayMakerFSM fsm) {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolFracturedMask);
    }

    /// <summary>
    /// Hook for the magma bell being triggered.
    /// </summary>
    private void OnMagmaBell() {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolMagmaBell, 0, [0]);
    }

    /// <summary>
    /// Hook for the magma bell being triggered.
    /// </summary>
    private void OnMagmaBellRecharge() {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.ToolMagmaBell, 0, [1]);
    }

    /// <summary>
    /// Hook for resting on a bench.
    /// </summary>
    private void OnBench() {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.Bench);
    }

    #endregion

    /// <summary>
    /// The animator of the player character that <see cref="_heroAnimatorOf"/> is, kept for
    /// <see cref="HeroAnimatorOf"/>.
    /// </summary>
    private tk2dSpriteAnimator? _heroAnimator;

    /// <summary>
    /// The player character whose animator <see cref="_heroAnimator"/> is.
    /// </summary>
    private HeroController? _heroAnimatorOf;

    /// <summary>
    /// The animator of the given player character, looked up again only for another one: the handlers below ask for it
    /// for every animator of the game, every frame.
    /// </summary>
    private tk2dSpriteAnimator HeroAnimatorOf(HeroController hero) {
        if (!ReferenceEquals(hero, _heroAnimatorOf) || _heroAnimator == null) {
            _heroAnimatorOf = hero;
            _heroAnimator = hero.GetComponent<tk2dSpriteAnimator>();
        }

        return _heroAnimator;
    }

    /// <summary>
    /// Callback method on the tk2dSpriteAnimator#WarpClipToLocalTime method. This method executes
    /// the animation event for clips, and we want to know when those clips start playing.
    /// </summary>
    /// <param name="self">The tk2dSpriteAnimator instance.</param>
    /// <param name="clip">The tk2dSpriteAnimationClip instance.</param>
    /// <param name="time">The time to warp to.</param>
    private void Tk2dSpriteAnimatorOnWarpClipToLocalTime(
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float time
    ) {
        var localPlayer = HeroController.instance;
        if (!localPlayer) {
            return;
        }
    
        var spriteAnimator = HeroAnimatorOf(localPlayer);
        if (self != spriteAnimator) {
            return;
        }

        // The animator warps to a clip only as it starts it (tk2dSpriteAnimator.Play), at the frame it starts it from:
        // its first, or one further in, as the run that a dash goes on into starts at its third
        // (HeroAnimationController.AnimationCompleteDelegate). A clip other than the last one sent is sent from
        // wherever it starts, with that frame. Left out, the other players' figure stayed on the last frame of the clip
        // before it, a running pose as the player ran on (USER 11-04
        // "队友在移动，匀速移动，一看就是在跑步，但是我这边看她定在某个跑步动作上"). The same clip started again is sent
        // again only from its first frame or one with an event.
        var index = (int) self.clipTime % clip.frames.Length;
        var frame = clip.frames[index];

        if (index == 0 || frame.triggerEvent || clip.name != _lastAnimationClip ||
            AllowedLoopAnimations.Contains(clip.name)) {
            if (_debugLogAnimations) Logger.Info($"Clip started in WarpClipToLocalTime: {clip.name} from {index}");
            OnAnimationEvent(clip, index, self.ClipTimeSeconds);
        }
    }

    /// <summary>
    /// Callback method on the tk2dSpriteAnimator#OnProcessEvents method. This method executes
    /// the animation event for clips, and we want to know when those clips start playing.
    /// </summary>
    /// <param name="self">The tk2dSpriteAnimator instance.</param>
    /// <param name="start">The start of frames to process.</param>
    /// <param name="last">The last frame to process.</param>
    /// <param name="direction">The direction in which to process.</param>
    private void Tk2dSpriteAnimatorOnProcessEvents(
        tk2dSpriteAnimator self,
        int start,
        int last,
        int direction
    ) {
        var localPlayer = HeroController.instance;
        if (!localPlayer) {
            return;
        }

        var spriteAnimator = HeroAnimatorOf(localPlayer);
        if (self != spriteAnimator) {
            return;
        }

        if (start == last) {
            return;
        }

        var num = last + direction;
        var frames = self.CurrentClip.frames;

        var allowedClipNames = new[] { "" };

        for (var i = start + direction; i != num; i += direction) {
            if (i >= frames.Length || i < 0) {
                Logger.Warn("tk2dSpriteAnimator ProcessEvents index out of bounds!");
                continue;
            }

            if (i != 0 && !frames[i].triggerEvent) {
                continue;
            }

            if (_debugLogAnimations) Logger.Info($"OnAnimationEvent from tk2dSpriteAnimatorOnProcessEvents: {self.CurrentClip.name}, conditions: {i}, {frames[i].triggerEvent}");
        }
    }

    /// <summary>
    /// Callback method for when the local player dies.
    /// </summary>
    private void OnDeath(bool nonLethal, bool frostDeath) {
        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        // A player lying in a cocoon waiting to be pulled back up is not dead as far as the game knows, so a hit that
        // deals its damage directly still asks for a death of theirs whenever their health is at nothing
        // (HeroController.CheckDeathCatch). Nothing is played out for it, and the other player has already been shown
        // the one death there is.
        if (HeroController.instance is { } hero && PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
            return;
        }

        Logger.Debug("Client has died, sending the death clip");

        // Whether it was lethal goes with it, so that the other game's log says which kind of death it played out
        // (Death.Play).
        byte[] effectInfo = [
            (byte)(frostDeath ? 1 : 0),
            (byte)(nonLethal ? 1 : 0)
        ];
        // Counted like the clip changes of the character. Uncounted, a word of what the character plays that came with
        // it or after it put the clip from before the death back on the figure, over the death
        SendClipChange(AnimationClip.Death, effectInfo);
    }

    /// <summary>
    /// Get the AnimationClip enum value for the currently playing animation of the local player.
    /// </summary>
    /// <returns>An AnimationClip enum value.</returns>
    public static AnimationClip GetCurrentAnimationClip() {
        var currentClipName = HeroController.instance.GetComponent<tk2dSpriteAnimator>().CurrentClip.name;

        if (ClipEnumNames.ContainsFirst(currentClipName)) {
            return ClipEnumNames[currentClipName];
        }

        return 0;
    }
}
