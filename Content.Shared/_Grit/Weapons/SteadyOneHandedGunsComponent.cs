// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared._Grit.Weapons;

/// <summary>
/// The holder uses one-handed guns well (the Krav Maga firearm passive): no dual wield penalties
/// and the wield bonus of a gun held in one hand, as if it were wielded.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class SteadyOneHandedGunsComponent : Component;
