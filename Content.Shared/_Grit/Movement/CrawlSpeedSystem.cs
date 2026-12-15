// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;

namespace Content.Shared._Grit.Movement;

/// <summary>
/// Corvinella - the crawl speed is the normal dynamic speed (base speed times every modifier, the knockdown modifier
/// included). While crawling it never drops below <see cref="LegSpeedRules.MinCrawlSpeed"/> (walk and sprint).
/// A body with no legs and no arms doesn't move at all: one limb is enough to crawl.
/// </summary>
public sealed class CrawlSpeedSystem : EntitySystem
{
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BodyComponent, CrawlSpeedLimitEvent>(OnLimit);
        // (not BodyComponent: its part events already have a subscriber)
        SubscribeLocalEvent<MovementSpeedModifierComponent, BodyPartAddedEvent>(OnPartAdded);
        SubscribeLocalEvent<MovementSpeedModifierComponent, BodyPartRemovedEvent>(OnPartRemoved);
        // The knockdown stands the body up while its component is still shutting down; recount once it is gone.
        SubscribeLocalEvent<KnockedDownComponent, ComponentRemove>(OnKnockedRemoved);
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
        if (_standing.IsDown(uid))
            return true;

        // A knockdown that is being removed doesn't count any more.
        return TryComp<KnockedDownComponent>(uid, out var knocked)
               && knocked.LifeStage <= ComponentLifeStage.Running;
    }

    private void OnLimit(Entity<BodyComponent> ent, ref CrawlSpeedLimitEvent args)
    {
        if (ent.Comp.RequiredLegs <= 0)
            return;

        if (CannotMove(ent))
        {
            args.WalkModifier = 0f;
            args.SprintModifier = 0f;
            args.Adjusted = true;
            return;
        }

        if (!IsCrawling(ent))
            return;

        // Corvinella - the floor of the crawl speed, after all the dynamic modifiers.
        if (args.BaseWalk > 0f && args.BaseWalk * args.WalkModifier < LegSpeedRules.MinCrawlSpeed)
        {
            args.WalkModifier = LegSpeedRules.MinCrawlSpeed / args.BaseWalk;
            args.Adjusted = true;
        }

        if (args.BaseSprint > 0f && args.BaseSprint * args.SprintModifier < LegSpeedRules.MinCrawlSpeed)
        {
            args.SprintModifier = LegSpeedRules.MinCrawlSpeed / args.BaseSprint;
            args.Adjusted = true;
        }
    }

    private void OnPartAdded(Entity<MovementSpeedModifierComponent> ent, ref BodyPartAddedEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnPartRemoved(Entity<MovementSpeedModifierComponent> ent, ref BodyPartRemovedEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnKnockedRemoved(Entity<KnockedDownComponent> ent, ref ComponentRemove args)
    {
        if (TerminatingOrDeleted(ent) || !HasComp<MovementSpeedModifierComponent>(ent))
            return;

        _movement.RefreshMovementSpeedModifiers(ent.Owner);
    }
}
