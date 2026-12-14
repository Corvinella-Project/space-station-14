// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;

namespace Content.Goobstation.Common.MartialArts;

/// <summary>
///     Raised when a martial arts combo attack is performed. Contains information about
///     the performer, target, weapon used, and the type of combo attack.
/// </summary>
public sealed class ComboAttackPerformedEvent(
    EntityUid performer,
    EntityUid target,
    EntityUid weapon,
    ComboAttackType type)
    : CancellableEntityEventArgs
{
    public EntityUid Performer { get; } = performer;
    public EntityUid Target { get; } = target;
    public EntityUid Weapon { get; } = weapon;
    public ComboAttackType Type { get; } = type;
}

[Serializable, NetSerializable]
public enum ComboAttackType : byte
{
    Harm,
    HarmLight,
    Disarm,
    Grab,
    Hug,
    Kick, // Corvinella - the «Пинок» key
    Heavy, // Corvinella - «Тяжёлая атака» (a harm that was a power attack); a combo step asking for Harm takes it too
    Sword, // Corvinella - «Основы абордажного боя»: a light hit with the captain's sabre
    SwordWide, // Corvinella - a wide swing with the captain's sabre
    SwordHeavy, // Corvinella - a «Тяжёлая атака» with the captain's sabre
    Pistol, // Corvinella - an antique laser pistol shot that hit
    PistolWide, // Corvinella - a wide swing (pistol-whip) with the antique laser pistol
}

// Corvinella-start
/// <summary>
/// Raised (broadcast too) right before an attack goes into the combo history: lets the combat code record it as
/// something more specific (a power attack is <see cref="ComboAttackType.Heavy"/>).
/// </summary>
[ByRefEvent]
public record struct ComboRecordAttackEvent(EntityUid Performer, EntityUid Target, ComboAttackType Type);

/// <summary>
/// Raised on the performer when an attack with a weapon (not its own body) would go into the combo history.
/// A martial art that counts this weapon sets <see cref="Step"/>; otherwise the weapon hit clears the history.
/// </summary>
[ByRefEvent]
public record struct ComboWeaponStepEvent(EntityUid Performer, EntityUid Target, EntityUid Weapon, ComboAttackType Type)
{
    public ComboAttackType? Step;

    /// <summary>The art already counted this swing (another victim of the same wide swing): no step, the series stays.</summary>
    public bool Skip;
}

/// <summary>
/// Raised on the performer when a hit goes into the combo history: how long the series waits for the next hit before it resets.
/// An art that wants a longer (or shorter) window sets <see cref="Delay"/>; left empty, the usual wait stays.
/// </summary>
[ByRefEvent]
public record struct ComboResetDelayEvent(EntityUid Performer)
{
    public TimeSpan? Delay;
}
// Corvinella-end
