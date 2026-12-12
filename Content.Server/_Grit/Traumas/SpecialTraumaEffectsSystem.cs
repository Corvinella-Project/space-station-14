// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Body.Systems;
using Content.Shared._Grit.Traumas;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Components;
using Content.Shared.Inventory.VirtualItem;
using Robust.Shared.Timing;

namespace Content.Server._Grit.Traumas;

/// <summary>
/// Corvinella - server side of the special traumas: the constant bleeding of a cut throat / internal bleeding and the
/// blocked hand of a dislocated arm, a shattered arm / hand joint or crumbled arm / hand bones. Refreshed right away when a trauma changes and once a second.
/// </summary>
public sealed class SpecialTraumaEffectsSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SpecialTraumaSystem _traumas = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedVirtualItemSystem _virtual = default!;
    [Dependency] private readonly BloodstreamSystem _blood = default!;

    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);
    private TimeSpan _nextUpdate;

    private readonly List<EntityUid> _bodies = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BodyComponent, SpecialTraumasChangedEvent>(OnTraumasChanged);
    }

    private void OnTraumasChanged(Entity<BodyComponent> ent, ref SpecialTraumasChangedEvent args)
    {
        Refresh(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + UpdateInterval;

        _bodies.Clear();
        var query = EntityQueryEnumerator<SpecialTraumaBodyComponent>();
        while (query.MoveNext(out var uid, out _))
            _bodies.Add(uid);

        var stale = EntityQueryEnumerator<SpecialTraumaEffectsComponent>();
        while (stale.MoveNext(out var uid, out _))
        {
            if (!_bodies.Contains(uid))
                _bodies.Add(uid);
        }

        foreach (var body in _bodies)
        {
            // Parts may have been cut off or attached since the last recount.
            _traumas.UpdateBody(body);
            Refresh(body);
        }
    }

    /// <summary>
    /// Brings the bleeding and the blocked hands of the body in line with its special traumas.
    /// </summary>
    public void Refresh(EntityUid body)
    {
        if (TerminatingOrDeleted(body))
            return;

        TryComp<SpecialTraumaBodyComponent>(body, out var traumas);
        var effects = CompOrNull<SpecialTraumaEffectsComponent>(body);
        if (traumas == null && effects == null)
            return;

        effects ??= EnsureComp<SpecialTraumaEffectsComponent>(body);
        UpdateBleeding((body, effects), traumas);
        UpdateHands((body, effects), traumas);

        if (traumas == null && effects.Bleeding <= 0 && effects.BlockedArms.Count == 0)
            RemComp(body, effects);
    }

    private void UpdateBleeding(Entity<SpecialTraumaEffectsComponent> ent, SpecialTraumaBodyComponent? traumas)
    {
        var wanted = 0f;
        if (traumas != null)
        {
            if (traumas.NeckCut)
                wanted += SpecialTraumaSystem.NeckCutBleeding;
            wanted += SpecialTraumaSystem.InternalBleeding * traumas.InternalBleedings;
        }

        if (!TryComp<BloodstreamComponent>(ent, out var bloodstream))
        {
            ent.Comp.Bleeding = wanted;
            return;
        }

        // A treated trauma takes its bleeding away (as much of it as is still there).
        if (wanted < ent.Comp.Bleeding)
        {
            var drop = Math.Min(ent.Comp.Bleeding - wanted, bloodstream.BleedAmountNotFromWounds);
            if (drop > 0)
                _blood.TryModifyBleedAmount((ent, bloodstream), -drop);
        }

        ent.Comp.Bleeding = wanted;
        if (wanted <= 0)
            return;

        // Constant: topped up to the wanted amount every second, whatever stopped it in between.
        var deficit = Math.Min(wanted, bloodstream.MaxBleedAmount) - bloodstream.BleedAmountNotFromWounds;
        if (deficit > 0)
            _blood.TryModifyBleedAmount((ent, bloodstream), deficit);
    }

    private void UpdateHands(Entity<SpecialTraumaEffectsComponent> ent, SpecialTraumaBodyComponent? traumas)
    {
        var wanted = new HashSet<EntityUid>();
        if (traumas is { DislocatedArms: > 0 } or { ShatteredArms: > 0 } or { CrumbledArms: > 0 })
        {
            foreach (var (partId, part) in _body.GetBodyChildrenOfType(ent, BodyPartType.Arm))
            {
                if (_traumas.HasTrauma(partId, SpecialTrauma.Dislocation)
                    || _traumas.HasTrauma(partId, SpecialTrauma.ShatteredJoint) // Corvinella - shattered joint
                    || _traumas.HasTrauma(partId, SpecialTrauma.CrumbledBones)) // Corvinella - crumbled bones
                    wanted.Add(partId);
            }
        }

        // Corvinella - a shattered wrist or crumbled hand bones block its hand too.
        if (traumas is { ShatteredHands: > 0 } or { CrumbledHands: > 0 })
        {
            foreach (var (partId, _) in _body.GetBodyChildrenOfType(ent, BodyPartType.Hand))
            {
                if (_traumas.HasTrauma(partId, SpecialTrauma.ShatteredJoint)
                    || _traumas.HasTrauma(partId, SpecialTrauma.CrumbledBones))
                    wanted.Add(partId);
            }
        }

        foreach (var arm in ent.Comp.BlockedArms)
        {
            if (!wanted.Contains(arm))
                _virtual.DeleteInHandsMatching(ent, arm);
        }

        ent.Comp.BlockedArms.Clear();
        if (wanted.Count == 0 || !TryComp<HandsComponent>(ent, out var hands))
            return;

        foreach (var arm in wanted)
        {
            ent.Comp.BlockedArms.Add(arm);
            BlockHand((ent, hands), arm);
        }
    }

    /// <summary>
    /// Puts a virtual item of the arm (or the hand part) into the hand on its side: the hand slot shows as blocked and holds nothing.
    /// </summary>
    private void BlockHand(Entity<HandsComponent> body, EntityUid arm)
    {
        var location = Comp<BodyPartComponent>(arm).Symmetry switch
        {
            BodyPartSymmetry.Left => HandLocation.Left,
            BodyPartSymmetry.Right => HandLocation.Right,
            _ => HandLocation.Middle,
        };

        foreach (var handId in _hands.EnumerateHands(body.AsNullable()))
        {
            if (!_hands.TryGetHand(body.AsNullable(), handId, out var hand) || hand.Value.Location != location)
                continue;

            if (_hands.TryGetHeldItem(body.AsNullable(), handId, out var held))
            {
                // Corvinella - the arm and the hand of one side can both block it: one virtual item is enough.
                if (TryComp<VirtualItemComponent>(held, out var virt)
                    && (virt.BlockingEntity == arm
                        || TryComp<BodyPartComponent>(virt.BlockingEntity, out var blocker) && blocker.Body == body.Owner))
                    continue;

                if (!_hands.TryDrop(body.AsNullable(), handId, checkActionBlocker: false))
                    continue;
            }

            if (_virtual.TrySpawnVirtualItemInHand(arm, body, out var item, empty: handId, silent: true))
                EnsureComp<UnremoveableComponent>(item.Value);
        }
    }
}

/// <summary>
/// Corvinella - server state of the special trauma effects of a body: how much constant bleeding they add and which
/// arms block a hand. Outlives <see cref="SpecialTraumaBodyComponent"/> by one refresh to undo the effects.
/// </summary>
[RegisterComponent]
public sealed partial class SpecialTraumaEffectsComponent : Component
{
    [ViewVariables]
    public float Bleeding;

    [ViewVariables]
    public HashSet<EntityUid> BlockedArms = new();
}
