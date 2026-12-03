// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Configuration;

namespace Content.Grit.Common.CCVar;

/// <summary>
/// Corvinella - cvars of the Corvinella module.
/// </summary>
[CVarDefs]
public sealed partial class CombatCVars
{
    /// <summary>
    /// Share of a blocked melee hit that ignores the block for every weapon class step the attacker is above
    /// the defender's weapon (Knife &lt; Club &lt; Sword &lt; TwoHanded &lt; Spear).
    /// </summary>
    public static readonly CVarDef<float> CombatClassBypassPerStep =
        CVarDef.Create("combat.class_bypass_per_step", 0.2f, CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Seconds added to every melee wind-up (punch, swing, shove, kick, «Тяжёлая атака») to make up for the network:
    /// other players get the wind-up late, so without it their time to react is cut by their ping and the state buffer.
    /// </summary>
    public static readonly CVarDef<float> CombatWindupLatencyAllowance =
        CVarDef.Create("combat.windup_latency_allowance", 0.15f, CVar.SERVER | CVar.REPLICATED);
}
