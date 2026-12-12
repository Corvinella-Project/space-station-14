// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Shitmed.Targeting;
using Content.Grit.Shared.Combat.Components;
using Content.Shared.Damage;
using Robust.Shared.Map;

namespace Content.Grit.Shared.Combat;

/// <summary>
/// Raised on the target of a melee hit (punch, swing, kick, power attack) before damage:
/// dodge first, then block / parry. <see cref="DamageMultiplier"/> is the share that gets through.
/// </summary>
[ByRefEvent]
public record struct CombatMeleeDefenseEvent(EntityUid User, EntityUid Weapon, DamageSpecifier Damage)
{
    public bool Parried;
    public bool Dodged;
    public bool Blocked;
    public float DamageMultiplier = 1f;
}

/// <summary>Raised on the target of a shove: a raised guard stops it.</summary>
[ByRefEvent]
public record struct CombatShoveDefenseEvent(EntityUid User, float StaminaDamage)
{
    public bool Blocked;
    public float StaminaMultiplier = 1f;
}

/// <summary>Raised on both sides when a hit lands on a guard.</summary>
[ByRefEvent]
public readonly record struct CombatHitBlockedEvent(EntityUid Defender, EntityUid Attacker, EntityUid Weapon, float AbsorbedDamage);

/// <summary>Raised on both sides of a parry.</summary>
[ByRefEvent]
public readonly record struct CombatParriedEvent(EntityUid Defender, EntityUid Attacker, EntityUid Weapon);

/// <summary>Raised on both sides of a dodge.</summary>
[ByRefEvent]
public readonly record struct CombatDodgedEvent(EntityUid Defender, EntityUid Attacker, EntityUid Weapon);

/// <summary>Raised on the defender when its «Стойкость» runs out.</summary>
[ByRefEvent]
public readonly record struct CombatGuardBrokenEvent(EntityUid Defender, EntityUid? Attacker);

/// <summary>Raised on the attacker when a wind-up starts.</summary>
[ByRefEvent]
public readonly record struct CombatWindupStartedEvent(EntityUid User, EntityUid Weapon, TimeSpan Duration);

/// <summary>Raised on the attacker when a wind-up ends (landed, whiffed or interrupted).</summary>
[ByRefEvent]
public readonly record struct CombatWindupResolvedEvent(EntityUid User, EntityUid Weapon, bool Cancelled);

/// <summary>Raised on the attacker: extra wind-up time multiplier (stacks with the mass one).</summary>
[ByRefEvent]
public record struct CombatGetWindupMultiplierEvent(EntityUid User, EntityUid Weapon, MeleeWindupKind Kind)
{
    public float Multiplier = 1f;
}

/// <summary>The «Блок» key went down / up (predicted).</summary>
[Serializable, NetSerializable]
public sealed class CombatBlockRequestEvent(bool blocking) : EntityEventArgs
{
    public readonly bool Blocking = blocking;
}

/// <summary>The «Уворот» key was pressed (predicted).</summary>
[Serializable, NetSerializable]
public sealed class CombatDodgeRequestEvent : EntityEventArgs;

/// <summary>The «Уворот» key was released (ends a held dodge, predicted).</summary>
[Serializable, NetSerializable]
public sealed class CombatDodgeReleaseEvent : EntityEventArgs;

/// <summary>Raised on the kicker before the damage: which body part the kick lands on.</summary>
[ByRefEvent]
public record struct CombatGetKickPartEvent(EntityUid User, EntityUid Target, bool Ground, TargetBodyPart Part);

/// <summary>Raised on the attacker when a counterattack (punch, kick, shield bash or shove) lands on the target.</summary>
[ByRefEvent]
public readonly record struct CombatCounterLandedEvent(EntityUid User, EntityUid Target, CombatCounterKind Kind = CombatCounterKind.Light);

/// <summary>Which counterattack landed (Corvinella: the Krav Maga counters differ per kind).</summary>
public enum CombatCounterKind : byte
{
    Light,
    Heavy,
    Kick,
    Shove,
    Bash,
}

/// <summary>
/// Raised on the attacker before a counterattack applies its generic extras (disarm, counter knockback, kick stun).
/// A martial art with its own counters sets <see cref="Handled"/>, and then only <see cref="CombatCounterLandedEvent"/> follows.
/// </summary>
[ByRefEvent]
public record struct CombatCounterOverrideEvent(EntityUid User, EntityUid Target, CombatCounterKind Kind, bool Handled = false);

/// <summary>The «Тяжёлая атака» key was pressed (predicted).</summary>
[Serializable, NetSerializable]
public sealed class CombatPowerAttackRequestEvent(NetCoordinates coordinates, NetEntity? target) : EntityEventArgs
{
    public readonly NetCoordinates Coordinates = coordinates;
    public readonly NetEntity? Target = target;
}

/// <summary>
/// Sent by the attacker's client while it winds up: where the swing should land now.
/// </summary>
[Serializable, NetSerializable]
public sealed class MeleeWindupAimEvent(NetEntity weapon, NetCoordinates coordinates, NetEntity? target) : EntityEventArgs
{
    public readonly NetEntity Weapon = weapon;
    public readonly NetCoordinates Coordinates = coordinates;
    public readonly NetEntity? Target = target;
}
