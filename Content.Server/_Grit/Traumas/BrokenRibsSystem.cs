// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Body.Systems;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared.Buckle;
using Content.Shared.Standing;

namespace Content.Server._Grit.Traumas;

/// <summary>
/// Corvinella - broken ribs: every breath hurts, unless the body lies down or is buckled.
/// The faster breathing is in <see cref="RespiratorSystem"/>, the stamina effects in <see cref="SpecialTraumaSystem"/>.
/// </summary>
public sealed class BrokenRibsSystem : EntitySystem
{
    [Dependency] private readonly BodyPainSystem _pain = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BrokenRibsComponent, InhaledGasEvent>(OnInhaled);
    }

    private void OnInhaled(Entity<BrokenRibsComponent> ent, ref InhaledGasEvent args)
    {
        if (_standing.IsDown(ent.Owner) || _buckle.IsBuckled(ent.Owner))
            return;

        _pain.AddTimedPain(ent, SpecialTraumaSystem.RibsBreathPain, SpecialTraumaSystem.RibsBreathPainDuration);
    }
}
