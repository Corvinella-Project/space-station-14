// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Body.Part;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Destructible;
using Content.Shared.Destructible.Thresholds.Triggers;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Grit.Health;

/// <summary>
/// Corvinella - like <see cref="DamageTypeTrigger"/>, but counts only the damage of the given body parts
/// (by default the chest and the groin), so beaten limbs and the head never gib the whole body.
/// Bodies without parts use their whole damage.
/// </summary>
[Serializable, NetSerializable]
[DataDefinition]
public sealed partial class PartsDamageTypeTrigger : IThresholdTrigger
{
    [DataField(required: true)]
    public ProtoId<DamageTypePrototype> DamageType = default!;

    [DataField(required: true)]
    public FixedPoint2 Damage = default!;

    [DataField]
    public BodyPartType Parts = BodyPartType.Chest | BodyPartType.Groin;

    public bool Reached(Entity<DamageableComponent> damageable, SharedDestructibleSystem system)
    {
        var health = IoCManager.Resolve<IEntityManager>().System<HealthRulesSystem>();
        return health.GetPartsDamage(damageable.Owner, DamageType, Parts) >= Damage;
    }
}
