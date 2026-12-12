// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Rotation;
using Content.Shared.Standing;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;

namespace Content.Shared._Grit.Combat;

/// <summary>
/// Gives every mob its "alive and standing" appearance data from the start, on the server.
/// </summary>
/// <remarks>
/// A mob that has never been hurt has no <see cref="MobStateVisuals.State"/> in its appearance data. When an attacker's
/// client predicts a hit, it writes "critical" there; if the server then counts a miss, the rollback restores the
/// server's component state, which has no such key, so the key stays on the client as "critical" and the mob is drawn
/// dead / lying while it is alive and running about. With the key present on the server, the rollback puts it back.
/// </remarks>
public sealed class PredictedVisualsSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private INetManager _net = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MobStateComponent, ComponentStartup>(OnMobStartup);
    }

    private void OnMobStartup(Entity<MobStateComponent> ent, ref ComponentStartup args)
    {
        if (_net.IsClient || !HasComp<AppearanceComponent>(ent))
            return;

        if (!_appearance.TryGetData<MobState>(ent, MobStateVisuals.State, out _))
            _appearance.SetData(ent, MobStateVisuals.State, ent.Comp.CurrentState);

        if (TryComp<StandingStateComponent>(ent, out var standing)
            && !_appearance.TryGetData<RotationState>(ent, RotationVisuals.RotationState, out _))
        {
            _appearance.SetData(ent, RotationVisuals.RotationState, standing.Standing ? RotationState.Vertical : RotationState.Horizontal);
        }
    }
}
