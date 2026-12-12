// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Shared.Damage;
using Content.Shared.Mobs;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>
/// «Драконий раж» (Shinji, stage 1). Added together with the Goob martial art of the same form
/// (<c>addcombat dragonrage</c>); everything it changes is put back when it is removed.
/// The numbers are fields so a boss prototype can tune them.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
[Access(typeof(DragonRageSystem))]
public sealed partial class DragonRageComponent : Component
{
    #region Body

    /// <summary>Integrity cap of the arms, hands, legs and feet. Never lowers a part that already has more.</summary>
    [DataField]
    public FixedPoint2 LimbIntegrity = 300;

    /// <summary>Integrity cap of the chest and the groin. Never lowers a part that already has more.</summary>
    [DataField]
    public FixedPoint2 TorsoIntegrity = 400;

    /// <summary>
    /// Integrity cap of the head (not in the brief: raised like the torso so it can't be lost long before death).
    /// </summary>
    [DataField]
    public FixedPoint2 HeadIntegrity = 400;

    /// <summary>No Critical (and so no soft crit): only death, at this much vital damage.</summary>
    [DataField]
    public FixedPoint2 DeadThreshold = 400;

    /// <summary>Pain doesn't slow, stagger or knock him down.</summary>
    [DataField]
    public bool PainImmune = true;

    /// <summary>
    /// Damage doesn't slow him: no <c>SlowOnDamage</c>, no slower legs from cracked / broken bones, no trauma or organ
    /// slowdown (an <see cref="Content.Shared.Damage.Components.IgnoreSlowOnDamageComponent"/> while he knows the art).
    /// </summary>
    [DataField]
    public bool IgnoreDamageSlowdown = true;

    #endregion

    #region Stats

    /// <summary>Unarmed wind-ups (punches, «Тяжёлая атака», kicks) are this much faster: 1.5 = +50 % speed.</summary>
    [DataField, AutoNetworkedField]
    public float UnarmedWindupSpeed = 1.5f;

    /// <summary>Unarmed attack rate multiplier: 2 = the cooldown between unarmed attacks is halved.</summary>
    [DataField, AutoNetworkedField]
    public float UnarmedAttackRate = 2f;

    /// <summary>Unarmed «Тяжёлая атака» cooldown multiplier (0.5 = halved; its wind-up is already +50 %, above).</summary>
    [DataField]
    public float PowerCooldownMultiplier = 0.5f;

    /// <summary>Own «Пинок» cooldown multiplier.</summary>
    [DataField]
    public float KickCooldownMultiplier = 0.5f;

    /// <summary>
    /// The kick cooldown is never longer than the unarmed punch interval (1 s / <see cref="UnarmedAttackRate"/> = 0.5 s),
    /// so a punch never comes before the kick that follows it (kick series like «Головоруб» don't drop kicks).
    /// </summary>
    [DataField]
    public TimeSpan KickCooldownCap = TimeSpan.FromSeconds(0.5);

    [DataField, AutoNetworkedField]
    public float WalkSpeedMultiplier = 1f;

    /// <summary>The ordinary run (not the Goob sprint).</summary>
    [DataField, AutoNetworkedField]
    public float SprintSpeedMultiplier = 1f;

    /// <summary>The Goob sprint («губ бег», the sprint key) is this much faster: +50 %.</summary>
    [DataField, AutoNetworkedField]
    public float GoobSprintSpeedMultiplier = 1.5f;

    /// <summary>
    /// Grab stage cooldown multiplier (0.5 = halved). Goob multiplies that cooldown by the attack rate multiplier,
    /// so the art's own ×<see cref="UnarmedAttackRate"/> is taken out of it too.
    /// </summary>
    [DataField]
    public float GrabCooldownMultiplier = 0.5f;

    /// <summary>
    /// THE unarmed damage multiplier: his own punches and kicks deal this share (0.6 = 40 % less).
    /// The combo bonus damage is not scaled. Brief: «Урон от атак без оружия снижен на 40%» read as his outgoing damage.
    /// </summary>
    [DataField]
    public float OutgoingUnarmedDamageMultiplier = 0.6f;

    /// <summary>Combo history length (Goob default 4) and reset time (Goob default 5 s), both doubled.</summary>
    [DataField]
    public int ComboHistoryLength = 8;

    [DataField]
    public TimeSpan ComboResetDelay = TimeSpan.FromSeconds(10);

    [DataField]
    public float StaminaCritThreshold = 200f;

    /// <summary>Stamina damage from other sources (hits, shoves, disablers) is multiplied by this.</summary>
    [DataField, AutoNetworkedField]
    public float IncomingStaminaDamageMultiplier = 0.5f;

    /// <summary>«Стойкость» maximum.</summary>
    [DataField]
    public float StructureMax = 300f;

    /// <summary>Extra stun on the victim of his counterattack.</summary>
    [DataField]
    public TimeSpan CounterStun = TimeSpan.FromSeconds(1);

    /// <summary>
    /// His unarmed hits and the extra combo damage go through armour: <see cref="DamageSpecifier.ArmorPenetration"/>
    /// (1 = armour is ignored completely; the body's own resistances still apply).
    /// </summary>
    [DataField]
    public float ArmorPenetration = 1f;

    /// <summary>His normal blood volume (a human has 300); the bloodstream holds the usual multiple of it.</summary>
    [DataField]
    public float BloodVolume = 600f;

    #endregion

    #region Held dodge

    /// <summary>The blink away from a shot leaves this where he stood (his electric silhouette, fades quickly)...</summary>
    [DataField]
    public EntProtoId BlinkEffect = "DragonRageSilhouette";

    /// <summary>...and a spark of this where he lands.</summary>
    [DataField]
    public EntProtoId BlinkArrivalEffect = "DragonRageBlinkSpark";

    /// <summary>A bolt from where he stood to where he landed.</summary>
    [DataField]
    public EntProtoId BoltEffect = "DragonRageBolt";

    /// <summary>Stamina spent on every shot blinked away from.</summary>
    [DataField, AutoNetworkedField]
    public float BlinkStaminaCost = 4f;

    [DataField]
    public SoundSpecifier BlinkSound = new SoundPathSpecifier("/Audio/Effects/Lightning/lightningshock.ogg",
        AudioParams.Default.WithVolume(-4f).WithVariation(0.1f));

    #endregion

    #region Combos

    /// <summary>«Драконий раж» (H H D H H): extra Blunt to each arm and the chest.</summary>
    [DataField]
    public float RageDamage = 20f;

    /// <summary>«Хаотичный поток» (H G D K): extra Blunt to the groin and a push.</summary>
    [DataField]
    public float FlowDamage = 30f;

    [DataField]
    public float FlowKnockback = 4f;

    /// <summary>How long the «Хаотичный поток» flight takes (it is visible, not a teleport).</summary>
    [DataField]
    public TimeSpan FlowFlight = TimeSpan.FromSeconds(0.4);

    /// <summary>«Головоруб» (K K H K K K): extra Slash to the head, a spinning flight.</summary>
    [DataField]
    public float HeadcutterDamage = 40f;

    [DataField]
    public float HeadcutterThrowDistance = 3f;

    [DataField]
    public TimeSpan HeadcutterFlight = TimeSpan.FromSeconds(0.5);

    /// <summary>He lies down for this long after «Головоруб» (from the start of the flight).</summary>
    [DataField]
    public TimeSpan HeadcutterKnockdown = TimeSpan.FromSeconds(2);

    /// <summary>Turns per second while flying (clockwise).</summary>
    [DataField]
    public float HeadcutterSpinSpeed = 2.5f;

    #endregion

    #region Skills

    [DataField]
    public EntProtoId DashAction = "ActionDragonRageDash";

    [DataField]
    public EntProtoId OverloadAction = "ActionDragonRageOverload";

    [DataField]
    public EntProtoId LightningSpeedAction = "ActionDragonRageLightningSpeed";

    [ViewVariables]
    public EntityUid? DashActionEntity;

    [ViewVariables]
    public EntityUid? OverloadActionEntity;

    [ViewVariables]
    public EntityUid? LightningSpeedActionEntity;

    // «Молниеносный рывок»

    [DataField]
    public float DashDistance = 5f;

    /// <summary>Whoever is this close to the dash line (2 tiles around it) is hit.</summary>
    [DataField]
    public float DashWidth = 2f;

    [DataField]
    public float DashChestDamage = 20f;

    [DataField]
    public TimeSpan DashStun = TimeSpan.FromSeconds(5);

    /// <summary>A guard facing him stops the dash damage to the chest: the guard drops, a short stun, the arms burn.</summary>
    [DataField]
    public TimeSpan DashBlockedStun = TimeSpan.FromSeconds(1);

    [DataField]
    public float DashBlockedArmDamage = 10f;

    [DataField]
    public EntProtoId DashTrailEffect = "DragonRageSparkTrail";

    /// <summary>The dash beam: a bolt segment every half tile along the line.</summary>
    [DataField]
    public EntProtoId DashBeamEffect = "DragonRageDashBeam";

    /// <summary>Where the dash hits someone.</summary>
    [DataField]
    public EntProtoId DashHitEffect = "DragonRageHitSpark";

    [DataField]
    public SoundSpecifier CrackleSound = new SoundCollectionSpecifier("sparks",
        AudioParams.Default.WithVolume(-6f).WithVariation(0.2f));

    [DataField]
    public SoundSpecifier DashSound = new SoundPathSpecifier("/Audio/Effects/Lightning/lightningbolt.ogg",
        AudioParams.Default.WithVolume(-2f).WithVariation(0.1f));

    // «Перегрузка»

    [DataField]
    public TimeSpan OverloadDuration = TimeSpan.FromSeconds(4);

    [DataField]
    public float OverloadRadius = 4f;

    /// <summary>Shock to EVERY body part of everyone in the field, once per <see cref="OverloadDamageInterval"/>.</summary>
    [DataField]
    public float OverloadPartDamage = 4f;

    [DataField]
    public TimeSpan OverloadDamageInterval = TimeSpan.FromSeconds(1);

    /// <summary>How often the fallen are thrown about inside the field (fast: they are hardly visible).</summary>
    [DataField]
    public TimeSpan OverloadTossInterval = TimeSpan.FromSeconds(0.1);

    /// <summary>How often a crackle (spark sprite + sound) goes off somewhere in the field.</summary>
    [DataField]
    public TimeSpan OverloadCrackleInterval = TimeSpan.FromSeconds(0.08);

    /// <summary>At the end everyone caught flies this far outward from the centre.</summary>
    [DataField]
    public float OverloadFling = 3f;

    [DataField]
    public TimeSpan OverloadFlingFlight = TimeSpan.FromSeconds(0.35);

    [DataField]
    public EntProtoId OverloadField = "DragonRageOverloadField";

    [DataField]
    public EntProtoId OverloadArc = "DragonRageArc";

    [DataField]
    public EntProtoId OverloadCrackle = "DragonRageCrackle";

    [DataField]
    public EntProtoId OverloadReappear = "DragonRageReappear";

    // «Молниеносная скорость»

    [DataField]
    public TimeSpan LightningSpeedDuration = TimeSpan.FromSeconds(10);

    [DataField]
    public float LightningSpeedRadius = 20f;

    /// <summary>Everything else in the radius goes at this speed (0.04 = 25 times slower: time all but stops).</summary>
    [DataField]
    public float LightningSpeedFactor = 0.04f;

    /// <summary>The arcs he crackles with while it runs.</summary>
    [DataField]
    public TimeSpan LightningSpeedAuraInterval = TimeSpan.FromSeconds(0.25);

    [DataField]
    public TimeSpan LightningSpeedAfterimageInterval = TimeSpan.FromSeconds(0.1);

    // Stage 4 skills

    [DataField]
    public EntProtoId ShiftAction = "ActionDragonRageShift";

    [DataField]
    public EntProtoId ShockWaveAction = "ActionDragonRageShockWave";

    [DataField]
    public EntProtoId ElectricShieldAction = "ActionDragonRageElectricShield";

    [DataField]
    public EntProtoId InstantReactionAction = "ActionDragonRageInstantReaction";

    [ViewVariables]
    public EntityUid? ShiftActionEntity;

    [ViewVariables]
    public EntityUid? ShockWaveActionEntity;

    [ViewVariables]
    public EntityUid? ElectricShieldActionEntity;

    [ViewVariables]
    public EntityUid? InstantReactionActionEntity;

    /// <summary>«Драконья хватка» (H D H G): hard grab, a 1 s stun, stamina and asphyxiation.</summary>
    [DataField]
    public float GraspStamina = 40f;

    [DataField]
    public float GraspAsphyxiation = 20f;

    [DataField]
    public TimeSpan GraspStun = TimeSpan.FromSeconds(1);

    /// <summary>«Сдвиг»: teleport to the clicked tile, no farther than this, and only with line of sight.</summary>
    [DataField]
    public float ShiftRange = 8f;

    /// <summary>«Шоковая волна»: length of the cone, in tiles.</summary>
    [DataField]
    public float ShockWaveRange = 10f;

    /// <summary>Total opening of the cone (30° either side of the aim).</summary>
    [DataField]
    public Angle ShockWaveAngle = Angle.FromDegrees(60);

    [DataField]
    public float ShockWaveDamage = 10f;

    [DataField]
    public float ShockWaveSlowFactor = 0.5f;

    [DataField]
    public TimeSpan ShockWaveSlowDuration = TimeSpan.FromSeconds(5);

    [DataField]
    public EntProtoId ShockWaveEffect = "DragonRageShockWaveBurst";

    /// <summary>«Электро щит»: width in tiles, how far in front of him it appears, shared HP, lifetime.</summary>
    [DataField]
    public float ShieldWidth = 4f;

    [DataField]
    public float ShieldDistance = 1.25f;

    [DataField]
    public float ShieldHp = 150f;

    [DataField]
    public float ShieldTouchHp = 10f;

    [DataField]
    public float ShieldTouchShock = 10f;

    [DataField]
    public float ShieldThrow = 5f;

    [DataField]
    public TimeSpan ShieldThrowFlight = TimeSpan.FromSeconds(0.4);

    [DataField]
    public TimeSpan ShieldLifetime = TimeSpan.FromSeconds(10);

    [DataField]
    public EntProtoId ShieldSegment = "DragonRageElectricWallSegment";

    [DataField]
    public EntProtoId ShieldController = "DragonRageElectricWall";

    [DataField]
    public TimeSpan ReactionDuration = TimeSpan.FromSeconds(5);

    [DataField]
    public float ReactionMeleeThrow = 1f;

    [DataField]
    public TimeSpan ReactionStun = TimeSpan.FromSeconds(2);

    [DataField]
    public float ReactionHeadDamage = 50f;

    [DataField]
    public float ReactionLaunch = 8f;

    [DataField]
    public TimeSpan ReactionLaunchFlight = TimeSpan.FromSeconds(0.55);

    [DataField]
    public TimeSpan ReactionKnockdown = TimeSpan.FromSeconds(3);

    [DataField]
    public float ReactionShotShock = 20f;

    [DataField]
    public TimeSpan ReactionCinematic = TimeSpan.FromSeconds(2.2);

    [DataField]
    public EntProtoId ReactionGlyph = "DragonRageReactionGlyph";

    [DataField]
    public EntProtoId ReactionStream = "DragonRageEnergyStream";

    [DataField]
    public EntProtoId ReactionParticle = "DragonRageHitParticle";

    // Stage 5 variations

    /// <summary>
    /// A variation can be started this long after the move that primes it. Pure time: no stun check.
    /// For «Перегрузка», the skill itself must start inside the window; the catch runs when it ends.
    /// </summary>
    [DataField]
    public TimeSpan VariationWindow = TimeSpan.FromSeconds(4);

    [DataField]
    public float DashGraspChestDamage = 5f;

    [DataField]
    public float DashGraspHeadDamage = 10f;

    [DataField]
    public float DashGraspSplashRadius = 2f;

    [DataField]
    public float DashGraspSplashThrow = 4f;

    [DataField]
    public float DashGraspSplashShock = 3.5f;

    [DataField]
    public TimeSpan DashGraspCinematic = TimeSpan.FromSeconds(1.8);

    /// <summary>Walk speed toward the mouse while carrying the victim for the first two hits, tiles/s.</summary>
    [DataField]
    public float DashGraspWalkSpeed = 2.5f;

    /// <summary>How far the victim is held in front during the walk and the jump.</summary>
    [DataField]
    public float DashGraspHoldDistance = 0.7f;

    /// <summary>How far the head slam throws the victim, before he jumps after her.</summary>
    [DataField]
    public float DashGraspSlamThrow = 4f;

    [DataField]
    public TimeSpan HeadcutterShiftStun = TimeSpan.FromSeconds(3);

    [DataField]
    public float HeadcutterShiftShock = 5f;

    [DataField]
    public float FlowWavePullShock = 10f;

    [DataField]
    public TimeSpan FlowWaveChainDuration = TimeSpan.FromSeconds(5);

    [DataField]
    public float FlowWavePullRange = 12f;

    [DataField]
    public EntProtoId ChainEffect = "DragonRageElectricChains";

    [DataField]
    public EntProtoId ChainBodyEffect = "DragonRageChainBody";

    [DataField]
    public int RageOverloadFists = 20;

    [DataField]
    /// <summary>Shock dealt by each barrage fist. 20 fists cycle chest, arms and legs, so 4 per those parts (20 total).</summary>
    public float RageOverloadPartShock = 1f;

    [DataField]
    public float RageOverloadThrow = 5f;

    [DataField]
    public TimeSpan RageOverloadBarrage = TimeSpan.FromSeconds(2.4);

    /// <summary>Tiles per second he flies toward the mouse during the barrage, holding the victim in front.</summary>
    [DataField]
    public float RageOverloadFlySpeed = 3.5f;

    [DataField]
    public float RageOverloadHoldDistance = 0.7f;

    [DataField]
    public float RageOverloadCatchRange = 16f;

    [DataField]
    public EntProtoId BarrageFist = "DragonRageBarrageFist";

    // Stage 6 finishers

    /// <summary>A victim this close (in total damage) to soft crit — or already in crit / soft crit — can be finished.</summary>
    [DataField]
    public float FinisherThresholdMargin = 15f;

    [DataField]
    public float FinisherShock = 100f;

    [DataField]
    public float FinisherHeal = 30f;

    [DataField]
    public TimeSpan FinisherCooldown = TimeSpan.FromSeconds(60);

    [DataField]
    public float FinisherThrowRadius = 3f;

    [DataField]
    public float FinisherThrow = 4f;

    [DataField]
    public TimeSpan FinisherKnockdown = TimeSpan.FromSeconds(4);

    [DataField]
    public TimeSpan FinisherCinematic = TimeSpan.FromSeconds(DragonRageFinisherTimeline.DurationSeconds);

    [DataField]
    public EntProtoId FinisherBake = "DragonRageFinisherBake";

    [DataField]
    public EntProtoId FinisherSmoke = "DragonRageFinisherSmoke";

    [DataField]
    public TimeSpan FinisherScorch = TimeSpan.FromSeconds(3.5);

    #endregion

    #region Saved originals (server)

    [ViewVariables]
    public Dictionary<FixedPoint2, MobState>? SavedThresholds;

    [ViewVariables]
    public Dictionary<EntityUid, FixedPoint2> SavedPartCaps = new();

    [ViewVariables]
    public DamageSpecifier? SavedFistDamage;

    [ViewVariables]
    public TimeSpan? SavedKickCooldown;

    [ViewVariables]
    public TimeSpan? SavedPowerCooldown;

    [ViewVariables]
    public int SavedComboLimit = 4;

    [ViewVariables]
    public TimeSpan SavedComboResetDelay = TimeSpan.FromSeconds(5);

    [ViewVariables]
    public float? SavedStructureFixedMax;

    [ViewVariables]
    public bool AddedPainImmune;

    [ViewVariables]
    public bool AddedIgnoreSlowOnDamage;

    [ViewVariables]
    public TimeSpan? SavedGrabCooldown;

    /// <summary>His blood reference volume before the art (0 = not changed).</summary>
    [ViewVariables]
    public FixedPoint2 SavedBloodVolume;

    /// <summary>Server: the body / stat changes are applied and will be reverted.</summary>
    [ViewVariables]
    public bool Applied;

    /// <summary>Both sides: the modifiers (speed, wind-up, attack rate, stamina) are in effect.</summary>
    [ViewVariables]
    public bool Active;

    #endregion
}

/// <summary>Grants «Драконий раж» (used by <c>addcombat dragonrage</c>; can sit on a manual too).</summary>
[RegisterComponent]
public sealed partial class GrantDragonRageComponent : GrantMartialArtKnowledgeComponent
{
    public override MartialArtsForms MartialArtsForm { get; set; } = MartialArtsForms.DragonRage;

    public override LocId? LearnMessage { get; set; } = "dragon-rage-learned";
}

/// <summary>
/// Client visual: the sprite is turned by <see cref="Pose"/> and spins clockwise at <see cref="Speed"/> until
/// <see cref="End"/> (the «Головоруб» flight; a random pose with no spin inside «Перегрузка»).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageSpinComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan Start;

    [DataField, AutoNetworkedField]
    public TimeSpan End;

    /// <summary>Turns per second, positive = clockwise.</summary>
    [DataField, AutoNetworkedField]
    public float Speed = 3f;

    [DataField, AutoNetworkedField]
    public Angle Pose;
}
