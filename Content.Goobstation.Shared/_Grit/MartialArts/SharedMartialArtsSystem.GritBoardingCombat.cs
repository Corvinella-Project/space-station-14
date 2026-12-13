// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Shared._Grit.MartialArts;
using Content.Shared.Interaction.Events;

namespace Content.Goobstation.Shared.MartialArts;

/// <summary>
/// Corvinella - the captain's book «Основы абордажного боя». The art itself lives in the Grit BoardingCombatSystem.
/// </summary>
public abstract partial class SharedMartialArtsSystem
{
    private void InitializeGritBoardingCombat()
    {
        SubscribeLocalEvent<GrantGritBoardingCombatComponent, UseInHandEvent>(OnGrantCQCUse);
    }
}
