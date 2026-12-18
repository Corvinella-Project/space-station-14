// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - an EMP pulse knocks this entity down and stuns it for <see cref="Duration"/>.
/// </summary>
[RegisterComponent]
public sealed partial class EmpStunComponent : Component
{
    /// <summary>
    /// How long the knockdown and the stun last.
    /// </summary>
    [DataField]
    public TimeSpan Duration = TimeSpan.FromSeconds(5);
}
