// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

public enum MeleeWindupKind : byte
{
    None,
    Light,
    Heavy,
    Kick,
    /// <summary>«Тяжёлая атака» (Shift+RMB): a slow single-target swing, +50 % damage.</summary>
    Power,
    /// <summary>A shove (disarm).</summary>
    Shove,
}

/// <summary>
/// Wind-up of a melee weapon. Put it on the weapon entity; for unarmed attacks the mob itself
/// is the weapon. Every item with <c>MeleeWeapon</c> gets it automatically on map init.
/// The attack is telegraphed at once and resolved when the wind-up ends, towards where the attacker
/// aims at that moment.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class MeleeWindupComponent : Component
{
    /// <summary>Wind-up of a light (click) attack. Zero disables it.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan LightWindup = TimeSpan.FromSeconds(0.45);

    /// <summary>Wind-up of a heavy (wide) attack. Zero disables it.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan HeavyWindup = TimeSpan.FromSeconds(0.6);

    /// <summary>Wind-up of a shove. Zero disables it.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan ShoveWindup = TimeSpan.FromSeconds(0.3);

    /// <summary>«Тяжёлая атака»: wind-up = max(PowerWindupMin, LightWindup x PowerWindupFactor) x the mass multiplier.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan PowerWindupMin = TimeSpan.FromSeconds(0.6);

    [DataField, AutoNetworkedField]
    public float PowerWindupFactor = 1.5f;

    /// <summary>Damage multiplier of «Тяжёлая атака».</summary>
    [DataField, AutoNetworkedField]
    public float PowerDamageMultiplier = 1.5f;

    /// <summary>Extra stamina spent on «Тяжёлая атака».</summary>
    [DataField, AutoNetworkedField]
    public float PowerStaminaCost = 6f;

    /// <summary>
    /// «Тяжёлая атака» cooldown, counted from the moment it ends (hit, miss or interrupted). Kept on the mob
    /// (<see cref="CombatPowerCooldownComponent"/>), so swapping weapons doesn't reset it.
    /// </summary>
    [DataField, AutoNetworkedField]
    public TimeSpan PowerCooldown = TimeSpan.FromSeconds(2);

    /// <summary>Stun of an attacker whose «Тяжёлая атака» was parried.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan PowerParriedStun = TimeSpan.FromSeconds(2);

    /// <summary>How far the sprite is pulled back during the wind-up, tiles.</summary>
    [DataField, AutoNetworkedField]
    public float PullbackDistance = 0.18f;

    /// <summary>
    /// A kick or a shove with nothing under the cursor goes for the nearest single mob in a narrow cone (degrees, centred on the
    /// aim direction), in reach and in line of sight. Punches, swings and «Тяжёлая атака» have no such pick: they land only
    /// on what was aimed at.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float NarrowPickDegrees = 30f;

    /// <summary>
    /// How far a landed hit of this weapon pushes the victim along the attack direction, tiles, before the
    /// mass / speed scaling. Zero disables knockback.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Knockback = 0.2f;

    /// <summary>Opacity of the fist icon over the attacker's head during the wind-up.</summary>
    [DataField, AutoNetworkedField]
    public float IconAlpha = 0.7f;

    [DataField]
    public SoundSpecifier? WindupSound = new SoundCollectionSpecifier("CombatWindupSwing", AudioParams.Default.WithVolume(-5f).WithPitchScale(0.82f).WithVariation(0.08f));

    // --- pending attack, networked so the attacker's client predicts the resolution and others see the telegraph ---

    [DataField, AutoNetworkedField]
    public MeleeWindupKind PendingKind = MeleeWindupKind.None;

    [DataField, AutoNetworkedField]
    public EntityUid? PendingUser;

    [DataField, AutoNetworkedField]
    public EntityUid? PendingTarget;

    [DataField, AutoNetworkedField]
    public EntityCoordinates PendingCoordinates;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan WindupStart;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan WindupEnd;
}

/// <summary>
/// Put on a mob whose attacks must never be wound up, with any weapon (e.g. scripted boss mobs).
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class MeleeWindupExemptComponent : Component;
