// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// «Контратака»: armed by a parry (+50 %) or a dodge (+30 %). The next attack (punch, weapon swing or kick)
/// started before <see cref="Expires"/> deals <see cref="Bonus"/> more damage. The first attack uses it up,
/// even if it misses. A countering kick also knocks back 3 tiles and stuns, or knocks down when it hits the legs.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class CombatCounterComponent : Component
{
    [DataField, AutoNetworkedField]
    public float Bonus;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan Expires;

    /// <summary>
    /// Set by a parry inside the base window (0.15 s): the parried attacker. While the counter
    /// is armed, a hit on the arm / hand holding <see cref="DisarmWeapon"/> knocks it out, a grab on it starts as a hard
    /// grab and a shove knocks it down without dropping its items.
    /// </summary>
    [DataField, AutoNetworkedField]
    public EntityUid? DisarmTarget;

    /// <summary>The weapon <see cref="DisarmTarget"/> was parried with (null: it attacked unarmed).</summary>
    [DataField, AutoNetworkedField]
    public EntityUid? DisarmWeapon;

    /// <summary>How long an armed counter lasts.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(3);
}
