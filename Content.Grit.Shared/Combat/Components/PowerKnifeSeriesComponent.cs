// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Corvinella - a mob that has just landed a «Тяжёлая атака» with a knife. A second one on the same target with the same
/// knife within the window, aimed at the head, may cut the throat (<c>PowerKnifeNeckCutSystem</c>). Server only: added
/// by the first heavy hit, removed by any other attack, a change of the target or the knife, or when the time runs out.
/// </summary>
[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class PowerKnifeSeriesComponent : Component
{
    [DataField]
    public EntityUid Target;

    [DataField]
    public EntityUid Weapon;

    /// <summary>The series is over after this time.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan Expires;
}
