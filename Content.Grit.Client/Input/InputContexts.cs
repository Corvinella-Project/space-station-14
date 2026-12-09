// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Common.Input;
using Robust.Shared.Input;

namespace Content.Grit.Client.Input;

public static class InputContexts
{
    public static void SetupContexts(IInputContextContainer contexts)
    {
        var human = contexts.GetContext("human");
        human.AddFunction(CombatKeyFunctions.CombatBlock);
        human.AddFunction(CombatKeyFunctions.CombatKick);
        human.AddFunction(CombatKeyFunctions.CombatDodge);
        human.AddFunction(CombatKeyFunctions.CombatPowerAttack);
    }
}
