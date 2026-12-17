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
using Content.Shared.Stacks; // Corvinella
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Goobstation.Shared._Grit.NeckCut;

/// <summary>
/// Corvinella - cutting a throat. A grabber holding a knife (any item with the <c>Knife</c> tag) who reaches the
/// suffocating grab stage holds the throat with the knife hand: the knife takes the place of the second grab hand and
/// can't be dropped (like a two-handed hold) while the grab lasts. The throat is not cut by a single hit: it takes two
/// «Тяжёлая атака» in a row with that knife, the second one at the head, and then the chance of
/// <c>PowerKnifeNeckCutSystem</c> (<see cref="SpecialTrauma.NeckCut"/>). A cut ends the grab.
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
    [Dependency] private IPrototypeManager _proto = default!; // Corvinella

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

            if (stage == GrabStage.Suffocate && knife == null && IsKnife(held)) // Corvinella - not material stacks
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

    // Corvinella-start
    /// <summary>
    /// A knife for the throat cut: an item with the <c>Knife</c> tag that is not a material stack. The sharkminnow tooth
    /// (<c>MaterialToothSharkminnow</c>, <c>MaterialToothSharkminnow1</c>) inherits <c>BaseKnife</c> and so has the tag,
    /// but it is a crafting material stack, not a knife.
    /// </summary>
    public bool IsKnife(EntityUid item)
    {
        return _tag.HasTag(item, KnifeTag) && !HasComp<StackComponent>(item);
    }

    /// <summary>
    /// Prototype bases (the prototype itself or any of its ancestors) whose head-slot descendants are helmets:
    /// combat / riot / SWAT helmets, hardsuit and EVA helmets, modsuit helmets, envirosuit helmets, templar helmets
    /// and hard hats. Armored caps, berets, fedoras, ushankas, soft caps and hoods are not descendants of these.
    /// </summary>
    private static readonly string[] HelmetPrototypeBases =
    {
        "ClothingHeadHelmetBase",
        "ClothingHeadHardsuitBase",
        "ClothingHeadHardsuitWithLightBase",
        "ClothingHeadEVAHelmetBase",
        "BaseClothingModsuitHelmet",
        "ClothingHeadEnvirohelmBase",
        "ClothingHeadHatHelmetTemplar",
        "ClothingHeadHatHardhatBase",
    };

    /// <summary>
    /// Helmets whose prototype is not a descendant of <see cref="HelmetPrototypeBases"/>.
    /// </summary>
    private static readonly string[] StandaloneHelmetPrototypes =
    {
        "ChangelingClothingHeadHelmet", // chitinous helmet, parent ClothingHeadBase
        "ClothingHeadHelmetScaf", // scaf helmet, parent ClothingHeadBase
    };

    private bool IsHelmetPrototype(string? id)
    {
        if (id == null)
            return false;

        if (IsHelmetBaseId(id))
            return true;

        // Abstract prototypes (most helmet bases) can't be indexed with TryIndex, so walk the ancestry
        // with EnumerateAllParents, which also yields the abstract parents.
        foreach (var (parentId, _) in _proto.EnumerateAllParents<EntityPrototype>(id))
        {
            if (IsHelmetBaseId(parentId))
                return true;
        }

        return false;
    }

    private static bool IsHelmetBaseId(string id)
    {
        return StandaloneHelmetPrototypes.Contains(id) || HelmetPrototypeBases.Contains(id);
    }

    /// <summary>
    /// True if <paramref name="item"/> is a helmet: its prototype is one of the helmet prototypes.
    /// </summary>
    public bool IsHelmet(EntityUid item)
    {
        return IsHelmetPrototype(MetaData(item).EntityPrototype?.ID);
    }
    // Corvinella-end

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

    /// <summary>
    /// True if <paramref name="knife"/> is the knife that <paramref name="user"/> holds at the throat of <paramref name="victim"/>
    /// (the suffocating grab with the knife locked as the second grab hand).
    /// </summary>
    public bool IsKnifeHold(EntityUid user, EntityUid victim, EntityUid knife)
    {
        return TryComp<LockedKnifeComponent>(knife, out var locked)
               && locked.Holder == user
               && locked.Victim == victim
               && IsLockValid((knife, locked));
    }

    /// <summary>
    /// True if the head slot of the victim holds a helmet that covers the head and has at least 20% Slash protection:
    /// the neck is covered and the throat can't be cut. Only helmets count (<see cref="IsHelmet"/>): armored caps, berets,
    /// ushankas and other hats in the head slot do not protect the neck, even with the same Slash protection.
    /// Each helmet is checked on its own (no summing over several items).
    /// </summary>
    public bool IsNeckProtected(EntityUid victim)
    {
        if (!TryComp<InventoryComponent>(victim, out var inventory))
            return false;

        // Corvinella-start: only helmets protect the neck, not every armored hat in the head slot
        var enumerator = _inventory.GetSlotEnumerator((victim, inventory), SlotFlags.HEAD);
        while (enumerator.NextItem(out var item))
        {
            if (!IsHelmet(item) || !TryComp<ArmorComponent>(item, out var armor))
                continue;

            // Corvinella - combat hardsuit helmets (CombatStandard / CombatRiot) don't cover the head, so they don't protect the neck
            if (!armor.ArmorCoverage.Contains(BodyPartType.Head))
                continue;

            // ArmorComponent.Modifiers is only readable by SharedArmorSystem, so ask the helmet through the inventory relay
            var query = new CoefficientQueryEvent(SlotFlags.HEAD);
            var relayed = new InventoryRelayedEvent<CoefficientQueryEvent>(query, victim);
            RaiseLocalEvent(item, relayed);

            if (query.DamageModifiers.Coefficients.TryGetValue("Slash", out var slash) && slash <= HelmetSlashCoefficient)
                return true;
        }

        return false;
        // Corvinella-end
    }

    /// <summary>
    /// Cuts the throat of the victim and ends the grab (server).
    /// </summary>
    public bool TryCutThroat(EntityUid user, EntityUid victim, EntityUid knife)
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

        RemComp<LockedKnifeComponent>(knife);
        if (TryComp<PullableComponent>(victim, out var pullable))
            _pulling.TryStopPull(victim, pullable, user, ignoreGrab: true);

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
