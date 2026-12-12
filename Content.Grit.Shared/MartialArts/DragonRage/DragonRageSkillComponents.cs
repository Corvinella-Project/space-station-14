// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared.Actions;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>«Молниеносный рывок»: a 5 tile dash towards the cursor through everyone in the way.</summary>
public sealed partial class DragonRageDashActionEvent : WorldTargetActionEvent;

/// <summary>«Перегрузка»: he turns into an electric bubble for 4 s.</summary>
public sealed partial class DragonRageOverloadActionEvent : InstantActionEvent;

/// <summary>«Молниеносная скорость»: everything else around him slows down for 10 s.</summary>
public sealed partial class DragonRageLightningSpeedActionEvent : InstantActionEvent;

/// <summary>«Сдвиг»: teleport to the clicked point.</summary>
public sealed partial class DragonRageShiftActionEvent : WorldTargetActionEvent;

/// <summary>«Шоковая волна»: a 10-tile electric cone toward the cursor.</summary>
public sealed partial class DragonRageShockWaveActionEvent : WorldTargetActionEvent;

/// <summary>«Электро щит»: a directional electric wall facing the cursor.</summary>
public sealed partial class DragonRageElectricShieldActionEvent : WorldTargetActionEvent;

/// <summary>«Мгновенная реакция»: a 5 s auto-counter.</summary>
public sealed partial class DragonRageInstantReactionActionEvent : InstantActionEvent;

/// <summary>
/// «Перегрузка» is running: the caster is gone (invisible, intangible, can't act or be hurt) and the field is up.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageOverloadComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    /// <summary>The discharge space around him (the client fills it with chaotic arcs).</summary>
    [DataField, AutoNetworkedField]
    public float Radius = 4f;

    [ViewVariables]
    public MapCoordinates Center;

    [ViewVariables]
    public TimeSpan NextDamage;

    [ViewVariables]
    public TimeSpan NextToss;

    [ViewVariables]
    public TimeSpan NextArc;

    [ViewVariables]
    public TimeSpan NextCrackle;

    [ViewVariables]
    public EntityUid? Field;

    /// <summary>Everyone the field got: flung outward at the end.</summary>
    [ViewVariables]
    public HashSet<EntityUid> Caught = new();

    [ViewVariables]
    public bool WasCollidable = true;
}

/// <summary>«Молниеносная скорость» is running on the caster.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageLightningSpeedComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public TimeSpan Start;

    /// <summary>The grey field: the client draws it this big around him.</summary>
    [DataField, AutoNetworkedField]
    public float Radius = 20f;

    [ViewVariables]
    public float Factor = 0.04f;

    [ViewVariables]
    public TimeSpan NextAura;

    [ViewVariables]
    public TimeSpan NextScan;

    [ViewVariables]
    public TimeSpan NextAfterimage;

    [ViewVariables]
    public Vector2 LastAfterimagePos;
}

/// <summary>
/// Slowed by someone's «Молниеносная скорость»: moves, swings, winds up and does everything (do-afters) this much
/// slower. Projectiles and thrown things are slowed in flight.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageSlowedComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? Source;

    /// <summary>0.04 = 25 times slower: time has almost stopped for him.</summary>
    [DataField, AutoNetworkedField]
    public float Factor = 0.04f;

    /// <summary>Server: a projectile / thrown item / launched body had its velocity scaled and must get it back.</summary>
    [ViewVariables]
    public bool VelocityScaled;

    /// <summary>Server: a «Драконий раж» visible flight had its remaining time stretched to the field factor.</summary>
    [ViewVariables]
    public bool FlightScaled;

    /// <summary>Last linear velocity we saw or set, for spotting a new unscaled impulse inside the field.</summary>
    [ViewVariables]
    public Vector2 LastVelocity;

    /// <summary>Server: remaining NextFire / NextAttack / status / action / use-delay clocks were stretched to the field factor.</summary>
    [ViewVariables]
    public bool ClocksDilated;
}

/// <summary>Shaken and crackling with electricity after «Молниеносный рывок» went through him (the client draws the arcs).</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageShockedComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [ViewVariables]
    public TimeSpan NextArc;
}

/// <summary>A visible flight (combo knockback, the «Перегрузка» fling): moved along the line every tick (server).</summary>
[RegisterComponent]
public sealed partial class DragonRageFlightComponent : Component
{
    [ViewVariables]
    public Vector2 From;

    [ViewVariables]
    public Vector2 To;

    [ViewVariables]
    public MapId Map;

    [ViewVariables]
    public TimeSpan Start;

    [ViewVariables]
    public TimeSpan End;
}

/// <summary>
/// An electric silhouette of <see cref="Source"/> (the client copies its sprite and paints it in electric blue),
/// fading out over <see cref="Lifetime"/>.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageSilhouetteComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? Source;

    [DataField, AutoNetworkedField]
    public TimeSpan Spawned;

    [DataField, AutoNetworkedField]
    public float Lifetime = 0.45f;

    /// <summary>Starting alpha.</summary>
    [DataField, AutoNetworkedField]
    public float Alpha = 0.85f;

    /// <summary>The silhouette fades IN instead (he reappears from energy).</summary>
    [DataField, AutoNetworkedField]
    public bool Reverse;
}

/// <summary>
/// A lightning bolt from <see cref="From"/> to <see cref="To"/> (map positions on the entity's map), drawn by the client
/// as a flickering, branching arc with a glow, for <see cref="Lifetime"/>.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageBoltComponent : Component
{
    [DataField, AutoNetworkedField]
    public Vector2 From;

    [DataField, AutoNetworkedField]
    public Vector2 To;

    /// <summary>
    /// Game time the bolt was spawned. Must use <see cref="TimeOffsetSerializer"/> or the client
    /// treats a default <see cref="TimeSpan.Zero"/> / an unsynced clock as "already expired" and
    /// the overlay never draws it.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan Spawned;

    [DataField, AutoNetworkedField]
    public float Lifetime = 0.35f;

    /// <summary>Glow thickness in tiles.</summary>
    [DataField, AutoNetworkedField]
    public float Width = 0.5f;

    [DataField, AutoNetworkedField]
    public int Branches = 3;

    [DataField, AutoNetworkedField]
    public int Seed;
}

/// <summary>Slowed 50 % by «Шоковая волна» (movement only) until <see cref="End"/>.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageShockSlowComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public float Factor = 0.5f;
}

/// <summary>The shared HP and owner of a set of «Электро щит» segments.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageElectricWallComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? Caster;

    [DataField, AutoNetworkedField]
    public float Hp = 150f;

    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public Vector2 Facing;

    [ViewVariables]
    public List<EntityUid> Segments = new();

    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> TouchReady = new();
}

/// <summary>One tile of an «Электро щит» wall.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageElectricWallSegmentComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? Controller;

    [DataField, AutoNetworkedField]
    public EntityUid? Caster;
}

/// <summary>«Мгновенная реакция» is armed for <see cref="End"/> (the charged shield is up).</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageReactionComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    /// <summary>The melee counter has been spent (shots do not spend it).</summary>
    [DataField, AutoNetworkedField]
    public bool Consumed;

    [ViewVariables]
    public EntityUid? Glyph;

    /// <summary>Shooters already zapped very recently, so a reflect and a damage event don't double-hit.</summary>
    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> RecentZaps = new();
}

/// <summary>The melee cinematic of «Мгновенная реакция»: he vanishes, circles the stunned enemy, then strikes.</summary>
[RegisterComponent]
public sealed partial class DragonRageReactionCinematicComponent : Component
{
    [ViewVariables]
    public EntityUid Target;

    [ViewVariables]
    public EntityUid Caster;

    [ViewVariables]
    public TimeSpan Start;

    [ViewVariables]
    public TimeSpan End;

    [ViewVariables]
    public TimeSpan NextGhost;

    [ViewVariables]
    public Vector2 Center;

    [ViewVariables]
    public MapId Map;

    [ViewVariables]
    public bool Struck;

    [ViewVariables]
    public Vector2 LaunchDirection;

    [ViewVariables]
    public bool WasCollidable = true;

    [ViewVariables]
    public bool SlowApplied;
}

/// <summary>
/// He is gone (invisible, intangible) during the «Мгновенная реакция» cinematic. The client hides the sprite.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DragonRageVanishedComponent : Component;

/// <summary>The charged shield icon floating over him while «Мгновенная реакция» is armed.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DragonRageReactionGlyphComponent : Component;


/// <summary>Which follow-up is primed after a combo or skill.</summary>
public enum DragonRageVariationKind : byte
{
    None = 0,
    /// <summary>«Молниеносный рывок» then «Драконья хватка».</summary>
    DashGrasp,
    /// <summary>«Головоруб» then «Сдвиг».</summary>
    HeadcutterShift,
    /// <summary>«Хаотичный поток» then «Шоковая волна».</summary>
    FlowWave,
    /// <summary>«Драконий раж» then «Перегрузка».</summary>
    RageOverload,
}

/// <summary>
/// A variation is primed on him: the follow-up skill or combo, used on <see cref="Target"/> before <see cref="End"/>,
/// will play the variation instead of the ordinary effect. <see cref="Locked"/> keeps a «Перегрузка» catch alive
/// until the skill ends, even if that is past the window.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageVariationPrimeComponent : Component
{
    [DataField, AutoNetworkedField]
    public DragonRageVariationKind Kind;

    [DataField, AutoNetworkedField]
    public EntityUid Target;

    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public bool Locked;

    /// <summary>«Молниеносный рывок» may stun several people; any of them can be the хватка target.</summary>
    [ViewVariables]
    public HashSet<EntityUid> Targets = new();

    [ViewVariables]
    public EntityUid? GlowingAction;
}

/// <summary>The spin / flip / landing splash of the рывок + хватка variation.</summary>
[RegisterComponent]
public sealed partial class DragonRageDashGraspCinematicComponent : Component
{
    [ViewVariables]
    public EntityUid Target;

    [ViewVariables]
    public TimeSpan Start;

    [ViewVariables]
    public TimeSpan End;

    [ViewVariables]
    public TimeSpan NextGhost;

    [ViewVariables]
    public int HitsDone;

    [ViewVariables]
    public bool Splashed;

    [ViewVariables]
    public bool Launched;

    [ViewVariables]
    public bool Jumped;

    [ViewVariables]
    public MapId Map;

    [ViewVariables]
    public Vector2 Aim = Vector2.UnitX;

    /// <summary>Tests can pin the walk / jump direction without a mouse rotator.</summary>
    [ViewVariables]
    public Vector2? AimOverride;

    [ViewVariables]
    public Vector2 Landing;

    [ViewVariables]
    public TimeSpan LastMove;
}

/// <summary>The JoJo-like fist barrage after «Перегрузка».</summary>
[RegisterComponent]
public sealed partial class DragonRageBarrageCinematicComponent : Component
{
    [ViewVariables]
    public EntityUid Target;

    [ViewVariables]
    public TimeSpan Start;

    [ViewVariables]
    public TimeSpan End;

    [ViewVariables]
    public TimeSpan NextFist;

    [ViewVariables]
    public int FistsDone;

    [ViewVariables]
    public bool Finished;

    [ViewVariables]
    public MapId Map;

    [ViewVariables]
    public Vector2 Aim = Vector2.UnitX;

    [ViewVariables]
    public Vector2? AimOverride;

    [ViewVariables]
    public TimeSpan LastMove;

    [ViewVariables]
    public TimeSpan NextLunge;
}

/// <summary>
/// Electric chains pin this mob to the floor for <see cref="End"/>: they cannot move, stand or attack.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]

public sealed partial class DragonRageElectricChainsComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public EntityUid? Caster;

    [ViewVariables]
    public EntityUid? Chains;

    [ViewVariables]
    public EntityUid? Body;

    [ViewVariables]
    public TimeSpan NextCrackle;
}

/// <summary>Per-victim finisher cooldown on the user (60 s each).</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageFinisherMemoryComponent : Component
{
    [DataField, AutoNetworkedField]
    public Dictionary<EntityUid, TimeSpan> NextAllowed = new();
}

/// <summary>
/// The first finishing blow: discharges accumulate on the victim, then a weak bake/pop slams them
/// into the floor. Lives on the user for the cinematic window (skills stay blocked).
/// </summary>
[RegisterComponent]
public sealed partial class DragonRageFinisherCinematicComponent : Component
{
    [ViewVariables]
    public EntityUid Target;

    [ViewVariables]
    public TimeSpan Start;

    [ViewVariables]
    public TimeSpan End;

    [ViewVariables]
    public bool Slammed;

    [ViewVariables]
    public MapId Map;

    [ViewVariables]
    public Vector2 Impact;

    [ViewVariables]
    public TimeSpan NextPulse;

    [ViewVariables]
    public TimeSpan NextCrackle;
}

/// <summary>
/// Networked charge on the victim during the finisher. Every PVS client plays the accumulating
/// glow and extra sparks from these times. Do not put a <see cref="MapId"/> here.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageFinisherChargeComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan Start;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan Bake;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan End;
}

/// <summary>A short charred look on the victim after the bake (dark overlay + smoke).</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageScorchedComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan End;

    [ViewVariables]
    public EntityUid? Overlay;
}

/// <summary>
/// Server-only: remaining NextFire / NextAttack / use-delay / action / status clocks on this
/// entity have been stretched by <see cref="Applied"/>. 1 = real time. Used so enter/leave
/// (and a held gun leaving without its holder) is idempotent and never double-scales.
/// </summary>
[RegisterComponent]
public sealed partial class DragonRageClockScaleComponent : Component
{
    [ViewVariables]
    public float Applied = 1f;
}

/// <summary>
/// A visible fist that flies from the user to the victim during «Ярость» + «Перегрузка».
/// The client shows the sprite; the server moves it and plays the impact flash on arrival.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DragonRageFlyingFistComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid User;

    [DataField, AutoNetworkedField]
    public EntityUid Target;

    [DataField, AutoNetworkedField]
    public Vector2 From;

    [DataField, AutoNetworkedField]
    public Vector2 To;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan Start;

    [DataField, AutoNetworkedField]
    public float Duration = 0.16f;

    [DataField, AutoNetworkedField]
    public bool Final;
}

