// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Common.Grab;
using Content.Shared.Armor;
using Content.Shared.Inventory;
using Content.Goobstation.Shared.GrabIntent;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Popups;
using Content.Shared.Tag;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Goobstation.Shared._Grit.NeckCut;

/// <summary>
/// Corvinella - cutting a throat. A grabber holding a knife (any item with the <c>Knife</c> tag) who reaches the
/// suffocating grab stage holds the throat with the knife hand: the knife takes the place of the second grab hand and
/// can't be dropped (like a two-handed hold) while the grab lasts. Attacking the head of the victim with that knife
/// cuts the throat (<see cref="SpecialTrauma.NeckCut"/>) and ends the grab.
/// </summary>
public sealed partial class NeckCutGrabSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SpecialTraumaSystem _traumas = default!;
    [Dependency] private InventorySystem _inventory = default!;

    /// <summary>
    /// Slash coefficient of the head armor at or below which the throat can't be cut (0.8 = 20% Slash protection).
    /// </summary>
    public const float HelmetSlashCoefficient = 0.8f;

    public static readonly ProtoId<TagPrototype> KnifeTag = "Knife";

    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(1);
    private TimeSpan _nextCleanup;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LockedKnifeComponent, ContainerGettingRemovedAttemptEvent>(OnRemoveAttempt);
        SubscribeLocalEvent<MeleeHitEvent>(OnMeleeHit);
    }

    /// <summary>
    /// Called by the grab system on every grab stage change. At the suffocating stage the knife held by the puller
    /// replaces the second grab hand and gets locked; returns true then. Otherwise unlocks the knife.
    /// </summary>
    public bool TryUseKnifeAsGrabHand(EntityUid puller, EntityUid pullable, GrabStage stage)
    {
        EntityUid? knife = null;
        foreach (var held in _hands.EnumerateHeld(puller))
        {
            if (HasComp<VirtualItemComponent>(held))
                continue;

            if (TryComp<LockedKnifeComponent>(held, out var locked) && locked.Victim != pullable)
                continue;

            if (stage == GrabStage.Suffocate && knife == null && _tag.HasTag(held, KnifeTag))
            {
                knife = held;
                continue;
            }

            if (locked != null)
                RemComp(held, locked);
        }

        if (knife == null)
            return false;

        var comp = EnsureComp<LockedKnifeComponent>(knife.Value);
        comp.Holder = puller;
        comp.Victim = pullable;
        Dirty(knife.Value, comp);
        return true;
    }

    /// <summary>
    /// True while the knife still holds the throat: its holder keeps the suffocating grab on the victim.
    /// </summary>
    public bool IsLockValid(Entity<LockedKnifeComponent> knife)
    {
        var holder = knife.Comp.Holder;
        return !TerminatingOrDeleted(holder)
               && TryComp<PullerComponent>(holder, out var puller)
               && puller.Pulling == knife.Comp.Victim
               && TryComp<GrabIntentComponent>(holder, out var grab)
               && grab.GrabStage == GrabStage.Suffocate
               && _hands.IsHolding(holder, knife.Owner);
    }

    private void OnRemoveAttempt(Entity<LockedKnifeComponent> ent, ref ContainerGettingRemovedAttemptEvent args)
    {
        if (IsLockValid(ent))
        {
            args.Cancel();
            return;
        }

        RemCompDeferred<LockedKnifeComponent>(ent);
    }

    private void OnMeleeHit(MeleeHitEvent args)
    {
        if (_net.IsClient
            || !args.IsHit
            || !TryComp<LockedKnifeComponent>(args.Weapon, out var knife)
            || knife.Holder != args.User
            || !IsLockValid((args.Weapon, knife)))
            return;

        var victim = knife.Victim;
        if (!args.HitEntities.Contains(victim)
            || !TryComp<TargetingComponent>(args.User, out var targeting)
            || targeting.Target != TargetBodyPart.Head)
            return;

        TryCutThroat(args.User, victim, args.Weapon);
    }

    /// <summary>
    /// True if the head slot of the victim holds armor (a helmet) with at least 20% Slash protection: the neck is
    /// covered and the throat can't be cut.
    /// </summary>
    public bool IsNeckProtected(EntityUid victim)
    {
        if (!TryComp<InventoryComponent>(victim, out var inventory))
            return false;

        var ev = new CoefficientQueryEvent(SlotFlags.HEAD);
        _inventory.RelayEvent((victim, inventory), ev);
        return ev.DamageModifiers.Coefficients.TryGetValue("Slash", out var slash) && slash <= HelmetSlashCoefficient;
    }

    /// <summary>
    /// Cuts the throat of the victim (server). With <paramref name="endGrab"/> (the knife grab) it also ends the grab;
    /// without it (two power attacks in a row) the grab of the victim, if any, stays as it is.
    /// </summary>
    public bool TryCutThroat(EntityUid user, EntityUid victim, EntityUid knife, bool endGrab = true)
    {
        if (IsNeckProtected(victim))
        {
            // The grab goes on, the knife stays where it is.
            _popup.PopupEntity(Loc.GetString("trauma-neck-protected", ("target", Identity.Entity(victim, EntityManager))),
                victim, user, PopupType.SmallCaution);
            return false;
        }

        var head = _body.GetBodyChildrenOfType(victim, BodyPartType.Head).FirstOrDefault();
        if (head.Id == default || !_traumas.TryAddTrauma((head.Id, head.Component), SpecialTrauma.NeckCut))
            return false;

        if (endGrab)
        {
            RemComp<LockedKnifeComponent>(knife);
            if (TryComp<PullableComponent>(victim, out var pullable))
                _pulling.TryStopPull(victim, pullable, user, ignoreGrab: true);
        }

        _popup.PopupEntity(Loc.GetString("trauma-neck-cut-others",
                ("user", Identity.Entity(user, EntityManager)),
                ("target", Identity.Entity(victim, EntityManager))),
            victim,
            Filter.PvsExcept(victim),
            true,
            PopupType.LargeCaution);
        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient || _timing.CurTime < _nextCleanup)
            return;

        _nextCleanup = _timing.CurTime + CleanupInterval;
        var query = EntityQueryEnumerator<LockedKnifeComponent>();
        while (query.MoveNext(out var uid, out var knife))
        {
            if (!IsLockValid((uid, knife)))
                RemCompDeferred<LockedKnifeComponent>(uid);
        }
    }
}
