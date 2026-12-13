// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;

namespace Content.Shared._Grit.Movement;

/// <summary>
/// Corvinella - a lying (crawling) body moves at the fixed <see cref="LegSpeedRules.CrawlSpeed"/> whatever its
/// fractures, pain, missing legs or free hands are. A body with no legs and no arms doesn't move at all.
/// </summary>
public sealed class CrawlSpeedSystem : EntitySystem
{
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BodyComponent, CrawlSpeedOverrideEvent>(OnOverride);
        // (not BodyComponent: its part events already have a subscriber)
        SubscribeLocalEvent<MovementSpeedModifierComponent, BodyPartAddedEvent>(OnPartAdded);
        SubscribeLocalEvent<MovementSpeedModifierComponent, BodyPartRemovedEvent>(OnPartRemoved);
    }

    /// <summary>
    /// A body that can neither walk nor crawl: it has no legs and no arms.
    /// </summary>
    public bool CannotMove(Entity<BodyComponent> ent)
    {
        return ent.Comp.RequiredLegs > 0
               && ent.Comp.LegEntities.Count == 0
               && !_body.GetBodyChildrenOfType(ent, BodyPartType.Arm, ent.Comp).Any();
    }

    public bool IsCrawling(EntityUid uid)
    {
        return _standing.IsDown(uid) || HasComp<KnockedDownComponent>(uid);
    }

    private void OnOverride(Entity<BodyComponent> ent, ref CrawlSpeedOverrideEvent args)
    {
        if (ent.Comp.RequiredLegs <= 0)
            return;

        if (CannotMove(ent))
        {
            args.WalkModifier = 0f;
            args.SprintModifier = 0f;
            args.Overridden = true;
            return;
        }

        if (!IsCrawling(ent) || args.BaseWalk <= 0f || args.BaseSprint <= 0f)
            return;

        args.WalkModifier = LegSpeedRules.CrawlSpeed / args.BaseWalk;
        args.SprintModifier = LegSpeedRules.CrawlSpeed / args.BaseSprint;
        args.Overridden = true;
    }

    private void OnPartAdded(Entity<MovementSpeedModifierComponent> ent, ref BodyPartAddedEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnPartRemoved(Entity<MovementSpeedModifierComponent> ent, ref BodyPartRemovedEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
    }
}
