// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

using Content.Grit.Shared.Combat.Systems;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Briefly off balance after being parried: slowed and unable to attack.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
[Access(typeof(CombatBlockSystem))]
public sealed partial class CombatStaggeredComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan EndTime;

    [DataField, AutoNetworkedField]
    public float MoveSpeedModifier = 0.5f;
}
