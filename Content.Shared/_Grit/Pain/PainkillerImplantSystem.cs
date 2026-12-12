// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Robust.Shared.Network;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - keeps <see cref="PainResistanceComponent"/> of a body in sync with its painkiller implants
/// and recalculates its pain when a chip is implanted or removed.
/// </summary>
public sealed class PainkillerImplantSystem : EntitySystem
{
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly BodyPainSystem _pain = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainkillerImplantComponent, ImplantImplantedEvent>(OnImplanted);
        SubscribeLocalEvent<PainkillerImplantComponent, ImplantRemovedEvent>(OnRemoved);
    }

    private void OnImplanted(Entity<PainkillerImplantComponent> ent, ref ImplantImplantedEvent args)
    {
        Refresh(args.Implanted);
    }

    private void OnRemoved(Entity<PainkillerImplantComponent> ent, ref ImplantRemovedEvent args)
    {
        Refresh(args.Implanted, ent.Owner);
    }

    /// <summary>
    /// Recomputes the pain gain multiplier of <paramref name="body"/> from the painkiller chips it carries.
    /// </summary>
    /// <param name="removed">A chip that is leaving the body and must not count.</param>
    public void Refresh(EntityUid body, EntityUid? removed = null)
    {
        if (_net.IsClient || TerminatingOrDeleted(body))
            return;

        var multiplier = 1f;
        if (TryComp<ImplantedComponent>(body, out var implanted))
        {
            foreach (var implant in implanted.ImplantContainer.ContainedEntities)
            {
                if (implant == removed || !TryComp<PainkillerImplantComponent>(implant, out var chip))
                    continue;

                // The strongest chip wins.
                multiplier = Math.Min(multiplier, Math.Clamp(chip.Multiplier, 0f, 1f));
            }
        }

        if (multiplier >= 1f)
        {
            if (!RemComp<PainResistanceComponent>(body))
                return;
        }
        else
        {
            var resistance = EnsureComp<PainResistanceComponent>(body);
            if (resistance.Multiplier == multiplier)
                return;

            resistance.Multiplier = multiplier;
        }

        if (TryComp<PainComponent>(body, out var pain))
            _pain.Recalculate((body, pain), allowSpike: false);
    }

    /// <summary>
    /// True if the body already carries an implant of this prototype.
    /// </summary>
    public bool HasImplant(EntityUid body, string prototype)
    {
        if (!TryComp<ImplantedComponent>(body, out var implanted))
            return false;

        foreach (var implant in implanted.ImplantContainer.ContainedEntities)
        {
            if (MetaData(implant).EntityPrototype?.ID == prototype)
                return true;
        }

        return false;
    }
}
