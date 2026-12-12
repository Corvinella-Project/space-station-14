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
}

// Corvinella-start
/// <summary>
/// Raised (broadcast too) right before an attack goes into the combo history: lets the combat code record it as
/// something more specific (a power attack is <see cref="ComboAttackType.Heavy"/>).
/// </summary>
[ByRefEvent]
public record struct ComboRecordAttackEvent(EntityUid Performer, EntityUid Target, ComboAttackType Type);
// Corvinella-end
