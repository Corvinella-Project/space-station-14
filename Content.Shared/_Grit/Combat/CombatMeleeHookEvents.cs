// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;

namespace Content.Shared._Grit.Combat;

// Corvinella - the hooks SharedMeleeWeaponSystem raises for the combat module (Content.Grit.Shared).
// All of them are broadcast: the attacker can be any mob, the defender decides how it defends.

/// <summary>
/// Raised before an attack is validated. Cancel it to refuse the attack
/// (e.g. the shared cooldown of punches, kicks and the power attack).
/// </summary>
[ByRefEvent]
public record struct CombatAttackGateEvent(EntityUid User, EntityUid Weapon, AttackEvent Attack)
{
    public bool Cancelled;
}

/// <summary>
/// Raised once an attack is validated, right before its swings are performed.
/// Set <see cref="Deferred"/> to take the attack over (a wind-up): it is then resolved later with
/// <see cref="SharedMeleeWeaponSystem.PerformCombatSwing"/>.
/// </summary>
[ByRefEvent]
public record struct CombatAttackSwingEvent(EntityUid User, EntityUid Weapon, MeleeWeaponComponent Component, AttackEvent Attack)
{
    public bool Deferred;
}

/// <summary>
/// Raised for every melee target before damage: block, parry or dodge.
/// <see cref="Stopped"/>: the hit does nothing (parried, dodged or fully absorbed).
/// <see cref="Blocked"/>: the hit landed on a guard (no combo progress, leaking damage goes to the arms).
/// <see cref="Multiplier"/>: share of the damage that gets through.
/// </summary>
[ByRefEvent]
public record struct CombatMeleeDefenseCheckEvent(EntityUid User, EntityUid Target, EntityUid Weapon, DamageSpecifier Damage, bool Heavy)
{
    public bool Stopped;
    public bool Blocked;
    public float Multiplier = 1f;
}

/// <summary>
/// Raised with the final damage of a melee hit, right before it is dealt. Handlers can scale
/// <see cref="Damage"/> (guard share, momentum, counter) and pick the <see cref="TargetPart"/>.
/// </summary>
[ByRefEvent]
public record struct CombatMeleeDamageEvent(EntityUid User, EntityUid Target, EntityUid Weapon, DamageSpecifier Damage, bool Blocked, float Multiplier)
{
    public TargetBodyPart? TargetPart;
}

/// <summary>
/// Raised after the damage of a melee hit was dealt (knockback, counter disarm...).
/// </summary>
[ByRefEvent]
public readonly record struct CombatMeleeLandedEvent(EntityUid User, EntityUid Target, EntityUid Weapon, bool Blocked, float Multiplier, bool Dealt);

/// <summary>
/// Raised when a shove reaches its target.
/// <see cref="Blocked"/>: a raised guard stopped it (no push, no disarm, no stamina).
/// <see cref="CounterShove"/>: the module turned it into a counter shove (knockdown, no disarm roll).
/// </summary>
[ByRefEvent]
public record struct CombatShoveCheckEvent(EntityUid User, EntityUid Target, EntityUid Weapon, float StaminaDamage)
{
    public bool Blocked;
    public bool CounterShove;
    public float StaminaMultiplier = 1f;

    /// <summary>Scales how far and how fast the target is pushed (an exoskeleton shoves harder).</summary>
    public float ForceMultiplier = 1f;
}

/// <summary>
/// Raised on a held shield before its own blocking (<c>BlockingSystem</c>) takes a share of the damage its user takes.
/// Cancel it to skip the shield for that hit: a melee hit taken on the combat «Блок» already got the better of the two reductions.
/// </summary>
[ByRefEvent]
public record struct CombatShieldBlockAttemptEvent(EntityUid User)
{
    public bool Cancelled;
}

/// <summary>
/// Raised on the client before the click of a light attack is checked against the weapon reach.
/// <see cref="Unlimited"/>: the click may be anywhere, the swing goes towards it and lands only in reach.
/// </summary>
[ByRefEvent]
public record struct CombatLightAttackClickEvent(EntityUid User, EntityUid Weapon)
{
    public bool Unlimited;
}

/// <summary>
/// Corvinella - raised on the shoved target once a shove really lands: not stopped by a raised guard and not blocked
/// by the Goob <c>ShoveAttemptEvent</c>. Raised on the user as well.
/// </summary>
[ByRefEvent]
public readonly record struct CombatShoveLandedEvent(EntityUid User, EntityUid Target, EntityUid Weapon);
