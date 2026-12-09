// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Weapon classes, from the shortest to the longest. Each one dominates the ones below it.
/// </summary>
[Serializable, NetSerializable]
public enum CombatWeaponClass : byte
{
    Knife = 1,   // нож
    Club = 2,    // дубинка
    Sword = 3,   // меч
    TwoHanded = 4, // двуручное
    Spear = 5,   // копьё
}

/// <summary>
/// The class of a melee weapon. A blocked hit loses
/// <c>combat.class_bypass_per_step</c> (20 %) of the block for every class the attacker's weapon is above the guard's.
/// Weapons without it (toolboxes, pipes, tools) dominate nothing and are dominated by nothing.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CombatWeaponClassComponent : Component
{
    [DataField("class", required: true)]
    public CombatWeaponClass WeaponClass;
}
