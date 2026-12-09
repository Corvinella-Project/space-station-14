// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// «Тяжёлая атака» cooldown of a mob (on the mob, so swapping weapons doesn't reset it).
/// Counted from the moment the heavy attack ends: lands, whiffs or gets interrupted.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class CombatPowerCooldownComponent : Component
{
    /// <summary>No new heavy attack can start before this.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextPowerAttack;
}
