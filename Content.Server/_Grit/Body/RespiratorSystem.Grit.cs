// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Traumas;

namespace Content.Server.Body.Systems;

/// <summary>
/// Corvinella - broken ribs (<see cref="BrokenRibsComponent"/>) make the body breathe faster.
/// </summary>
public sealed partial class RespiratorSystem
{
    private TimeSpan GritBreathInterval(EntityUid uid, TimeSpan interval)
    {
        return HasComp<BrokenRibsComponent>(uid) ? interval / SpecialTraumaSystem.RibsBreathRate : interval;
    }
}
