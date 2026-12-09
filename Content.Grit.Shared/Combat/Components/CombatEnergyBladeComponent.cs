// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// An energy / light blade (energy sword, double sword, e-dagger, energy cutlass, phoron sabre, ...).
/// While active (switched on; always, without an ItemToggle) its hits pierce a block or a parry made with anything
/// that is not an active energy blade itself. Energy against energy blocks and parries normally (s4.6: by weapon class;
/// a switched-off blade has no class).
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CombatEnergyBladeComponent : Component;
