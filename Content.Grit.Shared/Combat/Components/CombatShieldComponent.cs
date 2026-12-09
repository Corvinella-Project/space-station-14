// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Systems;
using Robust.Shared.GameStates;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Size class of a shield: how much «Стойкость» it adds while held.
/// </summary>
public enum CombatShieldSize : byte
{
    /// <summary>Bucklers and other small shields: +30.</summary>
    Buckler,

    /// <summary>Round shields: +50.</summary>
    Round,

    /// <summary>Rectangular, tower and great shields: +75.</summary>
    Rectangular,

    /// <summary>
    /// Joke and flimsy shields (cardboard, web...): no «Стойкость» bonus and no extra «Стойкость» damage on a shield
    /// bash. They still block with their own item stats and count as a shield.
    /// </summary>
    None,
}

/// <summary>
/// Corvinella - a shield in the combat system. While it is held:
/// <list type="bullet">
/// <item>its holder counts as armed for the «Блок» (no bare-handed penalty, can parry weapons);</item>
/// <item>«Стойкость» gets <see cref="StructureBonus"/> on top of the body's own;</item>
/// <item>a melee hit taken on the «Блок» is not reduced a second time by the shield's own blocking
/// (BlockingComponent); the guard takes the better of the two instead. Projectiles and hits without
/// the «Блок» are blocked by the shield as usual.</item>
/// </list>
/// An <see cref="Energy"/> shield (while switched on, if it can be switched) also blocks and parries active energy blades.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
[Access(typeof(CombatShieldSystem))]
public sealed partial class CombatShieldComponent : Component
{
    [DataField, AutoNetworkedField]
    public CombatShieldSize Size = CombatShieldSize.Round;

    /// <summary>«Стойкость» added while held. Null: by <see cref="Size"/> (30 / 50 / 75).</summary>
    [DataField, AutoNetworkedField]
    public float? StructureBonus;

    /// <summary>Extra «Стойкость» damage of a shield bash. Null: by <see cref="Size"/> (15 / 20 / 30, joke shields 0).</summary>
    [DataField, AutoNetworkedField]
    public float? BashStructureDamage;

    /// <summary>An energy shield: blocks and parries active energy blades.</summary>
    [DataField, AutoNetworkedField]
    public bool Energy;
}
