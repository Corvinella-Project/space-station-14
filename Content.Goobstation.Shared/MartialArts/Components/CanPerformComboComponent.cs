// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Goobstation.Shared.MartialArts.Components;
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CanPerformComboComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? CurrentTarget;

    [DataField, AutoNetworkedField]
    public ProtoId<ComboPrototype> BeingPerformed;

    // Corvinella - networked, so the client HUD (and its own reset) match the server when an art changes them.
    [DataField, AutoNetworkedField]
    public int LastAttacksLimit = 4;

    [DataField, AutoNetworkedField]
    public List<ComboAttackType> LastAttacks = new();

    [DataField]
    public List<ComboAttackType>? LastAttacksSaved = new();

    [DataField]
    public List<ComboPrototype> AllowedCombos = new();

    [DataField]
    public List<ProtoId<ComboPrototype>> RoundstartCombos = new();

    [DataField, AutoNetworkedField]
    public TimeSpan ResetTime = TimeSpan.Zero;

    // Corvinella - how long the attack history lives after the last attack (was a hardcoded 5 s).
    [DataField, AutoNetworkedField]
    public TimeSpan ResetDelay = TimeSpan.FromSeconds(5);

    [DataField, AutoNetworkedField]
    public int ConsecutiveGnashes;
}
