// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;

namespace Content.Shared._Grit.Health;

/// <summary>
/// Corvinella - overrides the natural regeneration limit of a body part: the part heals by itself only while its
/// damage (integrity cap - integrity) is below <see cref="Limit"/>. Without it the limit comes from the part type
/// (<see cref="HealthRulesSystem.DefaultRegenLimit"/>).
/// </summary>
[RegisterComponent]
public sealed partial class RegenLimitComponent : Component
{
    [DataField(required: true)]
    public FixedPoint2 Limit;
}

/// <summary>
/// Corvinella - blunt damage a body part took in total, counting the overflow past zero integrity (server).
/// The part is destroyed when it reaches <see cref="HealthRulesSystem.BluntDestroyDamage"/>.
/// </summary>
[RegisterComponent]
public sealed partial class BluntDamageComponent : Component
{
    [ViewVariables]
    public FixedPoint2 Accumulated;
}
