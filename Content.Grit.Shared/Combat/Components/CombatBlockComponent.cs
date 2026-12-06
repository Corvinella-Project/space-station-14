// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

using Content.Grit.Shared.Combat.Systems;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Lets an entity hold the «Блок» key to block melee attacks from its front arc.
/// A block that started shortly before the hit lands is a parry.
/// The block spends «Стойкость» (<see cref="CombatStructureComponent"/>), not stamina.
/// All numbers are tunable per prototype; progression can later scale them through
/// <see cref="CombatStatsComponent"/> and the events in <c>CombatEvents.cs</c>.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
[Access(typeof(CombatBlockSystem))]
public sealed partial class CombatBlockComponent : Component
{
    /// <summary>Is the block key currently held.</summary>
    [DataField, AutoNetworkedField]
    public bool Blocking;

    /// <summary>When the current block started.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan BlockStart;

    /// <summary>Hits landing before this time are parried. Zero if this block has no parry window.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan ParryWindowEnd;

    /// <summary>A new block only gets a parry window after this time (anti-spam).</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextParryReady;

    /// <summary>No new block (and so no parry) before this time: set when a block ends.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextBlock;

    /// <summary>
    /// Anti-spam: after a block ends (key released, guard broken, or dropped by a stun / leaving combat mode)
    /// no new block can be raised for this long. A parry is the start of a block, so it is covered too.
    /// </summary>
    [DataField, AutoNetworkedField]
    public TimeSpan BlockCooldown = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The exception to <see cref="BlockCooldown"/>: a guard that parried something may be raised again after only this long
    /// (a parry is rewarded, the 1 s cooldown after an ordinary block stays). 0.25 s stops an instant re-raise after a parry.
    /// </summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ParryBlockCooldown = TimeSpan.FromSeconds(0.25);

    /// <summary>When the last successful parry happened, for the gold shield icon.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan LastParry;

    /// <summary>How long the shield icon stays gold after a parry.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ParryFlashDuration = TimeSpan.FromSeconds(1);

    /// <summary>Opacity of the blue shield icon over the head while blocking.</summary>
    [DataField, AutoNetworkedField]
    public float ShieldIconAlpha = 0.7f;

    /// <summary>Opacity of the gold shield icon after a parry (a bit more opaque so it pops).</summary>
    [DataField, AutoNetworkedField]
    public float ParryIconAlpha = 0.85f;

    /// <summary>
    /// Width of the protected arc, degrees. 360 = the guard covers every side (hits from behind are blocked too).
    /// </summary>
    [DataField, AutoNetworkedField]
    public float ArcDegrees = 360f;


    /// <summary>Share of damage removed when blocking an unarmed / natural attack (fists, claws). 1 = fully negated.</summary>
    [DataField, AutoNetworkedField]
    public float UnarmedReduction = 1f;

    /// <summary>Share of damage removed when blocking a weapon.</summary>
    [DataField, AutoNetworkedField]
    public float WeaponReduction = 0.6f;

    /// <summary>
    /// Share of a weapon's damage removed when blocking it with bare hands without a martial art.
    /// Such a block also can't parry a weapon.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float BareHandsWeaponReduction = 0.2f;

    /// <summary>Movement speed multiplier while blocking.</summary>
    [DataField, AutoNetworkedField]
    public float MoveSpeedModifier = 0.6f;

    /// <summary>Length of the parry window at the start of a block.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ParryWindow = TimeSpan.FromSeconds(0.2);

    /// <summary>Time from one parry window to the next possible one.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ParryCooldown = TimeSpan.FromSeconds(1);

    /// <summary>How long a parried attacker is staggered.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ParryStagger = TimeSpan.FromSeconds(1);

    /// <summary>Damage bonus of the next attack after a parry («Контратака»).</summary>
    [DataField, AutoNetworkedField]
    public float ParryCounterBonus = 0.5f;

    /// <summary>Stamina damage dealt to a parried attacker.</summary>
    [DataField, AutoNetworkedField]
    public float ParryStaminaDamage = 25f;

    [DataField]
    public SoundSpecifier BlockSound = new SoundPathSpecifier("/Audio/Effects/thudswoosh.ogg", AudioParams.Default.WithVolume(-2f).WithVariation(0.1f));

    [DataField]
    public SoundSpecifier ParrySound = new SoundPathSpecifier("/Audio/Weapons/block_metal1.ogg", AudioParams.Default.WithPitchScale(1.25f).WithVariation(0.05f));
}
