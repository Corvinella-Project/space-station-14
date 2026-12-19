// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Mobs;
using Content.Shared.Emp;
using Content.Shared.Stunnable;

namespace Content.Server._Grit.Mobs;

/// <summary>
/// Corvinella - <see cref="EmpStunComponent"/>: EMP knocks the entity down and stuns it.
/// </summary>
public sealed class EmpStunSystem : EntitySystem
{
    [Dependency] private readonly SharedStunSystem _stun = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<EmpStunComponent, EmpPulseEvent>(OnEmpPulse);
    }

    private void OnEmpPulse(Entity<EmpStunComponent> ent, ref EmpPulseEvent args)
    {
        var duration = ent.Comp.Duration;
        _stun.TryKnockdown(ent.Owner, duration, refresh: true);
        _stun.TryUpdateStunDuration(ent.Owner, duration);
        args.Affected = true;
    }
}
