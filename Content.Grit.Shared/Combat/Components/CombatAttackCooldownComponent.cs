// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// One cooldown for the three attacks of a mob: the LMB punch / swing (and the wide swing), the kick and
/// «Тяжёлая атака». Starting any of them sets <see cref="NextAttack"/> to the normal attack interval of that attack
/// (1 / attack rate of the weapon or the fists, incl. martial-art and trait modifiers), never before its wind-up lands.
/// «Тяжёлая атака» pushes it again when it ends. Stored on the mob, so swapping weapons doesn't reset it.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class CombatAttackCooldownComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextAttack;
}
