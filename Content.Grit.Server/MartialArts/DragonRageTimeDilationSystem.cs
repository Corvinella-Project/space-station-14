// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.MartialArts.DragonRage;
using Content.Server.NPC.HTN;

namespace Content.Grit.Server.MartialArts;

/// <summary>
/// «Молниеносная скорость» cannot touch <see cref="HTNSystem"/> from Grit.Shared.
/// HTN subtracts full <c>frameTime</c> from <see cref="HTNComponent.PlanAccumulator"/> each tick;
/// we add back <c>(1 - factor) * dt</c> so planning inside the field runs at the 0.04 factor
/// (about 25 times slower) for everyone except the caster (who is not Slowed).
/// </summary>
public sealed class DragonRageTimeDilationSystem : EntitySystem
{
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<DragonRageSlowedComponent, HTNComponent>();
        while (query.MoveNext(out _, out var slowed, out var htn))
        {
            if (slowed.Factor <= 0f || slowed.Factor >= 1f)
                continue;
            htn.PlanAccumulator += (1f - slowed.Factor) * frameTime;
        }
    }
}
