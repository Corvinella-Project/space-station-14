// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Shared._Grit.Pain;
using Content.Shared.Body.Components;
using Content.Shared.Implants;
using Content.Shared.NukeOps;
using Robust.Shared.Prototypes;

namespace Content.Server._Grit.Pain;

/// <summary>
/// Corvinella - every nuclear operative with a body (roundstart operatives, commander, medic, lone operative,
/// reinforcements and other spawners) gets the syndicate painkiller chip. Done on the next tick: the operative
/// component is often added while the antag is still being set up.
/// </summary>
public sealed class NukiePainkillerSystem : EntitySystem
{
    [Dependency] private readonly SharedSubdermalImplantSystem _implants = default!;
    [Dependency] private readonly PainkillerImplantSystem _painkiller = default!;

    public static readonly EntProtoId Implant = "PainkillerImplantSyndicate";

    private readonly HashSet<EntityUid> _pending = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<NukeOperativeComponent, ComponentStartup>(OnStartup);
    }

    private void OnStartup(Entity<NukeOperativeComponent> ent, ref ComponentStartup args)
    {
        _pending.Add(ent.Owner);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_pending.Count == 0)
            return;

        var pending = _pending.ToArray();
        _pending.Clear();
        foreach (var uid in pending)
        {
            if (TerminatingOrDeleted(uid) || !HasComp<NukeOperativeComponent>(uid) || !HasComp<BodyComponent>(uid))
                continue;

            if (_painkiller.HasImplant(uid, Implant))
                continue;

            _implants.AddImplant(uid, Implant);
        }
    }
}
