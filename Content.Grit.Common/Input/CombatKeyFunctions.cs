// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Input;

namespace Content.Grit.Common.Input;

/// <summary>
/// Corvinella - combat keys. They only do something in combat mode; outside of it the same keys
/// (F, Shift+LMB, Shift+Space, Shift+RMB) keep their usual functions.
/// </summary>
[KeyFunctions]
public static class CombatKeyFunctions
{
    public static readonly BoundKeyFunction CombatBlock = "CombatBlock";
    public static readonly BoundKeyFunction CombatKick = "CombatKick";
    public static readonly BoundKeyFunction CombatDodge = "CombatDodge";
    public static readonly BoundKeyFunction CombatPowerAttack = "CombatPowerAttack";
}
