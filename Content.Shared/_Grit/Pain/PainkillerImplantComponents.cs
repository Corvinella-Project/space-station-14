// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - a subdermal painkiller chip: every pain the implanted body receives is multiplied by
/// <see cref="Multiplier"/> (0.5 = half the pain). Painkillers and the pain decay are not affected.
/// </summary>
[RegisterComponent]
public sealed partial class PainkillerImplantComponent : Component
{
    [DataField]
    public float Multiplier = 0.5f;
}

/// <summary>
/// Corvinella - pain gain multiplier of a body, kept up to date by <see cref="PainkillerImplantSystem"/>
/// from its painkiller implants: the strongest one wins, several chips do not stack.
/// </summary>
[RegisterComponent]
public sealed partial class PainResistanceComponent : Component
{
    [ViewVariables]
    public float Multiplier = 1f;
}
