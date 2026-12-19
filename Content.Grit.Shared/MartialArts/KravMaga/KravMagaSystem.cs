// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Common.Weapons.Ranged;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Weapons;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Alert;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Eye.Blinding.Systems;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Camera;
using Content.Shared._Grit.Combat;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Whitelist;
using Content.Shared.Wieldable.Components;
using Content.Goobstation.Common.Weapons.Multishot;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.MartialArts.KravMaga;

/// <summary>
/// The reworked Krav Maga: works while Krav Maga gloves are worn and the «синхронизатор крав-маг» is implanted.
/// Block and parry like other arts, its own counters, «Мастерство контратак», «Отведение», three combos,
/// an unarmed and a firearm ability set, and the one-handed firearm passive.
/// </summary>
public sealed partial class KravMagaSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private BodyPainSystem _bodyPain = default!;
    [Dependency] private PainStateSystem _painStates = default!;
    [Dependency] private PainSystem _pain = default!;
    [Dependency] private ConsciousnessSystem _consciousness = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private MovementModStatusSystem _movementMod = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private BlurryVisionSystem _blurry = default!;
    [Dependency] private SharedContentEyeSystem _eye = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    private static readonly ProtoId<Content.Shared.Damage.Prototypes.DamageTypePrototype> BluntType = "Blunt";

    private readonly HashSet<EntityUid> _pending = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<KravMagaComponent, ComponentStartup>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<KravMagaComponent, ComponentShutdown>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<KravMagaSynchronizedComponent, ComponentStartup>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<KravMagaSynchronizedComponent, ComponentShutdown>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<KravMagaActiveComponent, ComponentShutdown>(OnActiveShutdown);

        SubscribeLocalEvent<KravMagaActiveComponent, CombatCounterOverrideEvent>(OnCounterOverride);
        SubscribeLocalEvent<KravMagaActiveComponent, CombatCounterLandedEvent>(OnCounterLanded);
        SubscribeLocalEvent<KravMagaActiveComponent, ComboAttackPerformedEvent>(OnAttackPerformed);
        SubscribeLocalEvent<KravMagaActiveComponent, KravMagaAbilityActionEvent>(OnAbility);
        SubscribeLocalEvent<KravMagaActiveComponent, DidEquipHandEvent>(OnEquipHand);
        SubscribeLocalEvent<KravMagaActiveComponent, DidUnequipHandEvent>(OnUnequipHand);
        SubscribeLocalEvent<KravMagaActiveComponent, AmmoShotUserEvent>(OnUserShot);
        SubscribeLocalEvent<KravMagaDeflectedComponent, AmmoShotUserEvent>(OnDeflectedShot);
        SubscribeLocalEvent<KravMagaDeflectedComponent, HitscanPassThroughEvent>(OnDeflectedPassThrough);
        SubscribeLocalEvent<KravMagaDisarmProjectileComponent, ProjectileHitEvent>(OnDisarmProjectileHit);
        SubscribeLocalEvent<KravMagaEyePokedComponent, GetBlurEvent>(OnGetBlur);
        SubscribeLocalEvent<KravMagaAimingComponent, GetEyePvsScaleEvent>(OnAimPvsScale);

        SubscribeLocalEvent<KravMagaActiveComponent, KravMagaPressureZonePerformedEvent>(OnPressureZone);
        SubscribeLocalEvent<KravMagaActiveComponent, KravMagaKneeKickPerformedEvent>(OnKneeKick);
        SubscribeLocalEvent<KravMagaActiveComponent, KravMagaPainSeriesPerformedEvent>(OnPainSeries);

        SubscribeLocalEvent<CombatShoveLandedEvent>(OnShoveLanded);
        SubscribeAllEvent<RequestShootEvent>(OnRequestShoot);
        SubscribeAllEvent<RequestStopShootEvent>(OnRequestStopShoot); // Corvinella - the second gun keeps its shot counter
    }

    public KravMagaPrototype Settings(KravMagaActiveComponent comp)
    {
        return _proto.Index(comp.Settings);
    }

    #region Activation

    /// <summary>Gloves + synchronizer, and no other martial art learned.</summary>
    public bool ShouldBeActive(EntityUid uid)
    {
        return !TerminatingOrDeleted(uid)
               && HasComp<KravMagaComponent>(uid)
               && HasComp<KravMagaSynchronizedComponent>(uid)
               && !HasComp<MartialArtsKnowledgeComponent>(uid);
    }

    public void Refresh(EntityUid uid)
    {
        if (_net.IsClient)
            return;

        var should = ShouldBeActive(uid);
        var active = HasComp<KravMagaActiveComponent>(uid);
        if (should && !active)
            Activate(uid);
        else if (!should && active && !TerminatingOrDeleted(uid))
            RemComp<KravMagaActiveComponent>(uid);
    }

    private void Activate(EntityUid uid)
    {
        var comp = AddComp<KravMagaActiveComponent>(uid);
        var proto = Settings(comp);

        if (!HasComp<CanPerformComboComponent>(uid))
            comp.AddedComboComponent = true;

        var combo = EnsureComp<CanPerformComboComponent>(uid);
        if (_proto.TryIndex(proto.Combos, out var list))
        {
            foreach (var id in list.Combos)
            {
                var c = _proto.Index(id);
                if (!combo.AllowedCombos.Contains(c))
                    combo.AllowedCombos.Add(c);
            }
        }
        Dirty(uid, combo);

        foreach (var id in proto.UnarmedActions.Concat(proto.GunActions))
        {
            EntityUid? action = null;
            if (_actions.AddAction(uid, ref action, id) && action != null)
                comp.Actions[id] = action.Value;
        }

        comp.GunSet = HoldsGun(uid);
        ApplyActionSet((uid, comp));

        EnsureComp<SteadyOneHandedGunsComponent>(uid);
        RefreshHeldGuns(uid);
        Dirty(uid, comp);
    }

    private void OnActiveShutdown(Entity<KravMagaActiveComponent> ent, ref ComponentShutdown args)
    {
        if (_net.IsClient || TerminatingOrDeleted(ent))
            return;

        foreach (var action in ent.Comp.Actions.Values)
        {
            if (TryComp<ActionComponent>(action, out var actionComp) && actionComp.AttachedEntity == ent.Owner)
                _actions.RemoveAction(ent.Owner, action);
            QueueDel(action);
        }
        ent.Comp.Actions.Clear();

        if (TryComp<CanPerformComboComponent>(ent, out var combo))
        {
            if (ent.Comp.AddedComboComponent)
                RemComp<CanPerformComboComponent>(ent);
            else
            {
                combo.AllowedCombos.RemoveAll(c => c.MartialArtsForm == MartialArtsForms.KravMaga);
                Dirty(ent, combo);
            }
        }

        _alerts.ClearAlert(ent.Owner, Settings(ent.Comp).MasteryAlert);
        StopAiming(ent, false);
        RemComp<SteadyOneHandedGunsComponent>(ent);
        RefreshHeldGuns(ent);
    }

    private void ApplyActionSet(Entity<KravMagaActiveComponent> ent)
    {
        var proto = Settings(ent.Comp);
        foreach (var id in proto.UnarmedActions)
            SetAttached(ent, id, !ent.Comp.GunSet);
        foreach (var id in proto.GunActions)
            SetAttached(ent, id, ent.Comp.GunSet);
    }

    private void SetAttached(Entity<KravMagaActiveComponent> ent, EntProtoId id, bool attached)
    {
        if (!ent.Comp.Actions.TryGetValue(id, out var action) || !TryComp<ActionComponent>(action, out var actionComp))
            return;

        var isAttached = actionComp.AttachedEntity == ent.Owner;
        if (attached && !isAttached)
            _actions.AddActionDirect(ent.Owner, (action, actionComp));
        else if (!attached && isAttached)
            _actions.RemoveAction(ent.Owner, action);
    }

    public bool HoldsGun(EntityUid uid)
    {
        foreach (var held in _hands.EnumerateHeld(uid))
        {
            if (HasComp<GunComponent>(held))
                return true;
        }

        return false;
    }

    private void RefreshHeldGuns(EntityUid uid)
    {
        foreach (var held in _hands.EnumerateHeld(uid))
        {
            if (HasComp<GunComponent>(held))
                _gun.RefreshModifiers(held);
        }
    }

    private void OnEquipHand(Entity<KravMagaActiveComponent> ent, ref DidEquipHandEvent args)
    {
        HandsChanged(ent, args.Equipped);
    }

    private void OnUnequipHand(Entity<KravMagaActiveComponent> ent, ref DidUnequipHandEvent args)
    {
        HandsChanged(ent, args.Unequipped);
    }

    private void HandsChanged(Entity<KravMagaActiveComponent> ent, EntityUid item)
    {
        if (HasComp<GunComponent>(item))
            _gun.RefreshModifiers(item);

        if (_net.IsClient)
            return;

        var gunSet = HoldsGun(ent);
        if (gunSet == ent.Comp.GunSet)
            return;

        ent.Comp.GunSet = gunSet;
        ent.Comp.Armed = KravMagaAbility.None;
        if (!gunSet)
            StopAiming(ent, true);
        ApplyActionSet(ent);
        Dirty(ent);
    }

    #endregion

    #region Counters and passives

    private void OnCounterOverride(Entity<KravMagaActiveComponent> ent, ref CombatCounterOverrideEvent args)
    {
        // Only its own counters: the generic disarm, kick stun and heavy knockback are replaced. The shove keeps its base.
        if (args.Kind is CombatCounterKind.Light or CombatCounterKind.Heavy or CombatCounterKind.Kick)
            args.Handled = true;
    }

    private void OnCounterLanded(Entity<KravMagaActiveComponent> ent, ref CombatCounterLandedEvent args)
    {
        if (_net.IsClient || args.Target == ent.Owner)
            return;

        var proto = Settings(ent.Comp);
        var target = args.Target;
        switch (args.Kind)
        {
            case CombatCounterKind.Kick:
                _windup.CombatKnockdown(target, proto.KickCounterKnockdown);
                DamagePart(target, ent, proto.KickCounterLegDamage, TargetBodyPart.LeftLeg);
                DamagePart(target, ent, proto.KickCounterLegDamage, TargetBodyPart.RightLeg);
                break;
            case CombatCounterKind.Shove:
                _windup.CombatStunKeepHands(target, CombatWindupSystem.CounterShoveStun + proto.ShoveCounterExtraStun);
                break;
            case CombatCounterKind.Heavy:
                _windup.ApplyCombatKnockback(ent, target, proto.HeavyCounterKnockback, 1f, exact: true);
                _movementMod.TryUpdateMovementSpeedModDuration(target, proto.CounterSlowEffect, proto.HeavyCounterSlowTime, proto.HeavyCounterSlow);
                break;
            case CombatCounterKind.Light:
                if (!TryStealFromTargetedHand(ent, target))
                    AddGeneralPain(target, proto.LightCounterPain, proto);
                break;
        }

        AddMastery(ent, target, proto);
    }

    /// <summary>«Мастерство контратак»: 10 general pain, ×1.5 per counter in the chain; the chain lasts 15 s after the last counter.</summary>
    private void AddMastery(Entity<KravMagaActiveComponent> ent, EntityUid target, KravMagaPrototype proto)
    {
        var now = _timing.CurTime;
        if (now > ent.Comp.MasteryExpires)
            ent.Comp.MasteryStacks = 0;

        var pain = proto.MasteryBasePain * MathF.Pow(proto.MasteryGrowth, ent.Comp.MasteryStacks);
        AddGeneralPain(target, pain, proto);
        ent.Comp.LastMasteryPain = pain;
        ent.Comp.MasteryStacks++;
        ent.Comp.MasteryExpires = now + proto.MasteryWindow;
        _alerts.ShowAlert(ent.Owner, proto.MasteryAlert, cooldown: (now, ent.Comp.MasteryExpires));
        Dirty(ent);
    }

    private bool TryStealFromTargetedHand(EntityUid user, EntityUid target)
    {
        if (!TryComp<TargetingComponent>(user, out var targeting))
            return false;

        bool left;
        if (targeting.Target == TargetBodyPart.LeftHand)
            left = true;
        else if (targeting.Target == TargetBodyPart.RightHand)
            left = false;
        else
            return false;

        if (_windup.GetHeldOnSide(target, left) is not { } item || HasComp<VirtualItemComponent>(item))
            return false;

        if (!_hands.TryDrop(target, item, checkActionBlocker: false))
            return false;

        _hands.TryPickupAnyHand(user, item, checkActionBlocker: false);
        _popup.PopupEntity(Loc.GetString("krav-maga-steal-popup",
                ("user", Identity.Entity(user, EntityManager)), ("item", Identity.Entity(item, EntityManager))),
            target, PopupType.MediumCaution);
        return true;
    }

    // Corvinella - raised only once the shove really lands (after the guard and the Goob shove block).
    private void OnShoveLanded(ref CombatShoveLandedEvent args)
    {
        if (_net.IsClient || args.User == args.Target || !TryComp<KravMagaActiveComponent>(args.User, out var krav))
            return;

        // «Отведение»: the shoved victim's bullets pass through the user for a moment.
        var deflected = EnsureComp<KravMagaDeflectedComponent>(args.Target);
        deflected.Deflectors[GetNetEntity(args.User)] = _timing.CurTime + Settings(krav).DeflectionTime;
        Dirty(args.Target, deflected);
    }

    private void OnDeflectedShot(Entity<KravMagaDeflectedComponent> ent, ref AmmoShotUserEvent args)
    {
        var now = _timing.CurTime;
        foreach (var (net, until) in ent.Comp.Deflectors)
        {
            if (until < now || !TryGetEntity(net, out var deflector) || TerminatingOrDeleted(deflector))
                continue;

            foreach (var projectile in args.FiredProjectiles)
            {
                if (!TryComp<ProjectileComponent>(projectile, out var proj) || proj.IgnoredEntities.Contains(net))
                    continue;

                proj.IgnoredEntities.Add(net);
                Dirty(projectile, proj);
            }
        }
    }

    /// <summary>«Отведение» for hitscan and lasers: the ray goes through the deflecting user and on to what is behind.</summary>
    private void OnDeflectedPassThrough(Entity<KravMagaDeflectedComponent> ent, ref HitscanPassThroughEvent args)
    {
        if (IsDeflectedBy(ent.Comp, args.Crossed))
            args.Ignored = true;
    }

    public bool IsDeflectedBy(KravMagaDeflectedComponent comp, EntityUid deflector)
    {
        return comp.Deflectors.TryGetValue(GetNetEntity(deflector), out var until) && until >= _timing.CurTime;
    }

    /// <summary>A gun that needs two hands, or is held in a two-handed grip right now, is not a one-handed gun.</summary>
    private bool IsOneHanded(EntityUid gun)
    {
        return !HasComp<GunRequiresWieldComponent>(gun)
               && !(TryComp<WieldableComponent>(gun, out var wieldable) && wieldable.Wielded);
    }

    /// <summary>Corvinella - the trigger is released: every gun in the hands may fire again on the next press.</summary>
    private void OnRequestStopShoot(RequestStopShootEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user || !HasComp<KravMagaActiveComponent>(user))
            return;

        foreach (var held in _hands.EnumerateHeld(user).ToList())
        {
            if (!TryComp<GunComponent>(held, out var gun) || gun.ShotCounter == 0)
                continue;

            gun.ShotCounter = 0;
            DirtyField(held, gun, nameof(GunComponent.ShotCounter));
        }
    }

    /// <summary>Krav Maga fires every one-handed gun it holds, not only the one in the active hand.</summary>
    private void OnRequestShoot(RequestShootEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user
            || !HasComp<KravMagaActiveComponent>(user)
            || !_combatMode.IsInCombatMode(user))
            return;

        var requested = GetEntity(msg.Gun);
        if (!HasComp<GunComponent>(requested) || !IsOneHanded(requested) || !_hands.IsHolding(user, requested))
            return;

        var coords = GetCoordinates(msg.Coordinates);
        var target = GetEntity(msg.Target);
        foreach (var held in _hands.EnumerateHeld(user).ToList())
        {
            if (held == requested
                || !TryComp<GunComponent>(held, out var gun)
                || !IsOneHanded(held)
                || HasComp<MultishotComponent>(held) && HasComp<MultishotComponent>(requested)) // the multishot pair fires on its own
                continue;

            // Corvinella - keep the shot counter like the requested gun does: a semi-auto second gun fired once per
            // trigger press, not on every request while the button is held. Hold-to-fire resets it, as for the requested gun.
            _gun.AttemptShootKeepShotCounter(user, (held, gun), coords, target);
            if (msg.Continuous)
            {
                gun.ShotCounter = 0;
                DirtyField(held, gun, nameof(GunComponent.ShotCounter));
            }
        }
    }

    #endregion

    #region Combos

    private bool TryGetComboTarget(EntityUid uid, out EntityUid target)
    {
        target = default;
        if (!TryComp<CanPerformComboComponent>(uid, out var combo) || combo.CurrentTarget is not { } current)
            return false;

        combo.LastAttacks.Clear();
        Dirty(uid, combo);
        target = current;
        return !TerminatingOrDeleted(target);
    }

    private void ComboPopup(EntityUid user, EntityUid target, LocId name)
    {
        _popup.PopupEntity(Loc.GetString("krav-maga-combo-popup",
                ("user", Identity.Entity(user, EntityManager)), ("combo", Loc.GetString(name))),
            target, PopupType.MediumCaution);
    }

    private void OnPressureZone(Entity<KravMagaActiveComponent> ent, ref KravMagaPressureZonePerformedEvent args)
    {
        if (_net.IsClient || !TryGetComboTarget(ent, out var target))
            return;

        _windup.ApplyCombatKnockback(ent, target, args.Knockback, 1f, exact: true);
        _stamina.TakeStaminaDamage(target, args.StaminaDamage, source: ent);
        ComboPopup(ent, target, args.Name);
    }

    private void OnKneeKick(Entity<KravMagaActiveComponent> ent, ref KravMagaKneeKickPerformedEvent args)
    {
        if (_net.IsClient || !TryGetComboTarget(ent, out var target))
            return;

        // Each combo in a row adds its time to the slowdown; the slowdown itself stays at 50%.
        _movementMod.TryAddMovementSpeedModDuration(target, Settings(ent.Comp).KneeSlowEffect, args.SlowTime, args.Slow);
        ComboPopup(ent, target, args.Name);
    }

    private void OnPainSeries(Entity<KravMagaActiveComponent> ent, ref KravMagaPainSeriesPerformedEvent args)
    {
        if (_net.IsClient || !TryGetComboTarget(ent, out var target))
            return;

        var part = CompOrNull<TargetingComponent>(ent)?.Target ?? TargetBodyPart.Chest;
        DamagePart(target, ent, args.Blunt, part);

        // Every series inside the window of the previous one hurts more: +PainGrowth for each one before it.
        var now = _timing.CurTime;
        if (now > ent.Comp.SeriesExpires)
            ent.Comp.SeriesStacks = 0;

        var pain = args.Pain + args.PainGrowth * ent.Comp.SeriesStacks;
        ent.Comp.LastSeriesPain = pain;
        ent.Comp.SeriesStacks++;
        ent.Comp.SeriesExpires = now + args.PainGrowthWindow;
        AddGeneralPain(target, pain, Settings(ent.Comp));
        ComboPopup(ent, target, args.Name);
    }

    #endregion

    #region Abilities

    private void OnAbility(Entity<KravMagaActiveComponent> ent, ref KravMagaAbilityActionEvent args)
    {
        if (args.Handled || _net.IsClient)
            return;

        var proto = Settings(ent.Comp);
        var now = _timing.CurTime;
        switch (args.Ability)
        {
            case KravMagaAbility.ThroatStrike:
            case KravMagaAbility.GroinStrike:
            case KravMagaAbility.EyePoke:
                Arm(ent, args.Ability, now + proto.AbilityWindow);
                args.Handled = true;
                break;
            case KravMagaAbility.Disarm:
                Arm(ent, args.Ability, now + proto.DisarmWindow);
                args.Handled = true;
                break;
            case KravMagaAbility.AimedShot:
                // The cooldown starts when the aim ends, so the action itself has no use delay.
                if (HasComp<KravMagaAimingComponent>(ent))
                    StopAiming(ent, true);
                else
                    StartAiming(ent, args.Action, proto);
                break;
            case KravMagaAbility.Reload:
                if (TryEfficientReload(ent))
                {
                    args.Handled = true;
                    _popup.PopupEntity(Loc.GetString("krav-maga-reload-done"), ent, ent);
                }
                else
                    _popup.PopupEntity(Loc.GetString("krav-maga-reload-nothing"), ent, ent);
                break;
        }
    }

    private void Arm(Entity<KravMagaActiveComponent> ent, KravMagaAbility ability, TimeSpan until)
    {
        ent.Comp.Armed = ability;
        ent.Comp.ArmedUntil = until;
        Dirty(ent);
        _popup.PopupEntity(Loc.GetString("krav-maga-armed-" + ability.ToString().ToLowerInvariant()), ent, ent);
    }

    private bool IsArmed(KravMagaActiveComponent comp, KravMagaAbility ability)
    {
        return comp.Armed == ability && _timing.CurTime <= comp.ArmedUntil;
    }

    private void OnAttackPerformed(Entity<KravMagaActiveComponent> ent, ref ComboAttackPerformedEvent args)
    {
        if (_net.IsClient
            || args.Target == ent.Owner
            || args.Type is not (ComboAttackType.Harm or ComboAttackType.HarmLight or ComboAttackType.Kick)
            || !HasComp<MobStateComponent>(args.Target))
            return;

        var comp = ent.Comp;
        if (comp.Armed == KravMagaAbility.None || _timing.CurTime > comp.ArmedUntil)
            return;

        var proto = Settings(comp);
        var target = args.Target;
        switch (comp.Armed)
        {
            case KravMagaAbility.ThroatStrike:
                ApplyThroatStrike(target, proto);
                break;
            case KravMagaAbility.GroinStrike:
                ApplyGroinStrike(ent, target, proto);
                break;
            case KravMagaAbility.EyePoke:
                ApplyEyePoke(target, proto);
                break;
            case KravMagaAbility.Disarm:
                DisarmTarget(ent, target);
                break;
            default:
                return;
        }

        comp.Armed = KravMagaAbility.None;
        Dirty(ent);
    }

    public void ApplyThroatStrike(EntityUid target, KravMagaPrototype proto)
    {
        var until = _timing.CurTime + proto.ThroatTime;
        var silenced = EnsureComp<KravMagaSilencedComponent>(target);
        if (silenced.SilencedTime < until)
            silenced.SilencedTime = until;
        var breathing = EnsureComp<KravMagaBlockedBreathingComponent>(target);
        if (breathing.BlockedTime < until)
            breathing.BlockedTime = until;
    }

    public void ApplyGroinStrike(EntityUid user, EntityUid target, KravMagaPrototype proto)
    {
        DamagePart(target, user, proto.GroinBlunt, TargetBodyPart.Groin);

        if (!_consciousness.TryGetNerveSystem(target, out var nerve))
            return;

        foreach (var (part, _) in _body.GetBodyChildrenOfType(target, BodyPartType.Groin))
        {
            _pain.TryAddPainModifier(nerve.Value.Owner, part, "GritKravMagaGroinStrike", proto.GroinPain, time: proto.GroinPainTime);
            break;
        }
    }

    public void ApplyEyePoke(EntityUid target, KravMagaPrototype proto)
    {
        var poked = EnsureComp<KravMagaEyePokedComponent>(target);
        poked.BlurPerStack = proto.EyeBlurPerStack;
        poked.Stacks++;
        poked.Expires = _timing.CurTime + proto.EyeStackTime; // every poke renews the timer of all stacks
        _blurry.UpdateBlurMagnitude(target);
    }

    private void OnGetBlur(Entity<KravMagaEyePokedComponent> ent, ref GetBlurEvent args)
    {
        args.Blur += ent.Comp.Stacks * ent.Comp.BlurPerStack;
    }

    public void DisarmTarget(EntityUid user, EntityUid target)
    {
        var dropped = false;
        foreach (var held in _hands.EnumerateHeld(target).ToList())
        {
            if (HasComp<VirtualItemComponent>(held))
                continue;

            dropped |= _hands.TryDrop(target, held, checkActionBlocker: false);
        }

        if (dropped)
        {
            _popup.PopupEntity(Loc.GetString("krav-maga-disarm-popup",
                    ("user", Identity.Entity(user, EntityManager)), ("target", Identity.Entity(target, EntityManager))),
                target, PopupType.MediumCaution);
        }
    }

    private void OnUserShot(Entity<KravMagaActiveComponent> ent, ref AmmoShotUserEvent args)
    {
        if (_net.IsClient || !IsArmed(ent.Comp, KravMagaAbility.Disarm))
            return;

        foreach (var projectile in args.FiredProjectiles)
            EnsureComp<KravMagaDisarmProjectileComponent>(projectile).User = ent;
    }

    private void OnDisarmProjectileHit(Entity<KravMagaDisarmProjectileComponent> ent, ref ProjectileHitEvent args)
    {
        if (_net.IsClient
            || !TryComp<KravMagaActiveComponent>(ent.Comp.User, out var krav)
            || !IsArmed(krav, KravMagaAbility.Disarm)
            || !HasComp<MobStateComponent>(args.Target))
            return;

        DisarmTarget(ent.Comp.User, args.Target);
        krav.Armed = KravMagaAbility.None;
        Dirty(ent.Comp.User, krav);
    }

    private void StartAiming(Entity<KravMagaActiveComponent> ent, EntityUid action, KravMagaPrototype proto)
    {
        var aim = EnsureComp<KravMagaAimingComponent>(ent);
        aim.End = _timing.CurTime + proto.AimTime;
        aim.MaxOffset = proto.AimMaxOffset;
        aim.PvsIncrease = proto.AimPvsIncrease;
        aim.Action = action;
        Dirty(ent, aim);
        _actions.SetToggled(action, true);
        UpdatePvs(ent);
    }

    public void StopAiming(EntityUid uid, bool startCooldown)
    {
        if (!TryComp<KravMagaAimingComponent>(uid, out var aim))
            return;

        var action = aim.Action;
        RemComp<KravMagaAimingComponent>(uid);
        UpdatePvs(uid);

        if (action is not { } a || TerminatingOrDeleted(a))
            return;

        _actions.SetToggled(a, false);
        if (startCooldown && TryComp<KravMagaActiveComponent>(uid, out var krav))
            _actions.SetCooldown(a, Settings(krav).AbilityCooldown);
    }

    private void UpdatePvs(EntityUid uid)
    {
        if (HasComp<ContentEyeComponent>(uid) && HasComp<EyeComponent>(uid))
            _eye.UpdatePvsScale(uid);
    }

    private void OnAimPvsScale(Entity<KravMagaAimingComponent> ent, ref GetEyePvsScaleEvent args)
    {
        args.Scale += ent.Comp.PvsIncrease;
    }

    #endregion

    #region Efficient reload

    /// <summary>Fills every gun in the hands from the ammo and magazines on the user, instantly.</summary>
    public bool TryEfficientReload(EntityUid user)
    {
        var sources = new List<EntityUid>();
        foreach (var item in _inventory.GetHandOrInventoryEntities(user))
            GatherSources(item, sources, 0);

        var any = false;
        foreach (var held in _hands.EnumerateHeld(user).ToList())
        {
            if (HasComp<GunComponent>(held))
                any |= ReloadGun(user, held, sources);
        }

        return any;
    }

    private void GatherSources(EntityUid item, List<EntityUid> sources, int depth)
    {
        sources.Add(item);
        if (depth >= 2 || !TryComp<StorageComponent>(item, out var storage))
            return;

        foreach (var contained in storage.Container.ContainedEntities)
            GatherSources(contained, sources, depth + 1);
    }

    /// <summary>
    /// Corvinella - the source is inside one of the guns in the user's hands (a loaded magazine, rounds in a cylinder or a
    /// tube): it is not spare ammunition, taking it out would unload that gun.
    /// </summary>
    private bool IsInsideHeldGun(EntityUid user, EntityUid source)
    {
        return _container.TryGetContainingContainer(source, out var container)
               && container.Owner != source
               && HasComp<GunComponent>(container.Owner)
               && _hands.IsHolding(user, container.Owner);
    }

    private int AmmoCount(EntityUid uid)
    {
        var ev = new GetAmmoCountEvent();
        RaiseLocalEvent(uid, ref ev);
        return ev.Count;
    }

    private bool ReloadGun(EntityUid user, EntityUid gun, List<EntityUid> sources)
    {
        var reloaded = false;

        if (_slots.TryGetSlot(gun, SharedGunSystem.MagazineSlot, out var slot))
            reloaded |= SwapMagazine(user, gun, slot, sources);

        reloaded |= RackIfNeeded(gun);

        if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic))
            reloaded |= FillBallistic(user, (gun, ballistic), sources);

        if (TryComp<RevolverAmmoProviderComponent>(gun, out var revolver))
            reloaded |= FillRevolver(user, (gun, revolver), sources);

        return reloaded;
    }

    private bool SwapMagazine(EntityUid user, EntityUid gun, ItemSlot slot, List<EntityUid> sources)
    {
        var current = slot.Item;
        var best = current != null ? AmmoCount(current.Value) : -1;
        EntityUid? pick = null;
        foreach (var source in sources)
        {
            // Corvinella - not a magazine that is already loaded in a gun in the hands (the other gun was just reloaded with it).
            if (source == gun || source == current || HasComp<GunComponent>(source) && !HasComp<BallisticAmmoProviderComponent>(source)
                || IsInsideHeldGun(user, source))
                continue;
            if (!_whitelist.IsWhitelistPassOrNull(slot.Whitelist, source) || slot.Blacklist != null && _whitelist.IsWhitelistPass(slot.Blacklist, source))
                continue;

            var count = AmmoCount(source);
            if (count <= best)
                continue;

            best = count;
            pick = source;
        }

        if (pick is not { } mag)
            return false;

        _container.TryGetContainingContainer(mag, out var magContainer);
        if (magContainer != null)
            _container.Remove(mag, magContainer);

        EntityUid? old = null;
        if (current != null)
            _slots.TryEject(gun, slot, null, out old, excludeUserAudio: true);

        if (!_slots.TryInsert(gun, slot, mag, null, excludeUserAudio: true))
        {
            _hands.TryPickupAnyHand(user, mag, checkActionBlocker: false);
            return false;
        }

        if (old is { } spare)
        {
            // The spare goes where the new magazine came from (a pocket, a backpack), else into a free hand.
            if (magContainer == null || !_container.Insert(spare, magContainer))
                _hands.TryPickupAnyHand(user, spare, checkActionBlocker: false);
        }

        sources.Remove(mag); // Corvinella - used up: the other gun in the hands doesn't get the same magazine
        return true;
    }

    /// <summary>A magazine gun with an open bolt, or a closed one with an empty chamber, is racked so it is ready to fire.</summary>
    private bool RackIfNeeded(EntityUid gun)
    {
        if (!TryComp<ChamberMagazineAmmoProviderComponent>(gun, out var chamber) || chamber.BoltClosed == null)
            return false;

        if (chamber.BoltClosed == false)
        {
            _gun.SetBoltClosed(gun, chamber, true);
            return true;
        }

        if (_gun.GetChamberEntity(gun) != null || _gun.GetAmmoCount(gun) <= 0)
            return false;

        _gun.SetBoltClosed(gun, chamber, false);
        _gun.SetBoltClosed(gun, chamber, true);
        return true;
    }

    private bool FillBallistic(EntityUid user, Entity<BallisticAmmoProviderComponent> gun, List<EntityUid> sources)
    {
        var inserted = false;
        foreach (var source in sources)
        {
            if (_gun.IsFull(gun))
                break;
            // Corvinella - rounds already loaded into a gun in the hands are not taken out again.
            if (source == gun.Owner || TerminatingOrDeleted(source) || IsInsideHeldGun(user, source))
                continue;

            if (TryComp<CartridgeAmmoComponent>(source, out var cartridge))
            {
                if (cartridge.Spent || !_gun.CanInsertBallistic(gun, source))
                    continue;

                if (_container.TryGetContainingContainer(source, out var cont))
                    _container.Remove(source, cont);
                inserted |= _gun.TryBallisticInsert(gun, source, user, suppressInsertionSound: true);
                continue;
            }

            if (HasComp<GunComponent>(source) || !TryComp<BallisticAmmoProviderComponent>(source, out var box))
                continue;

            while (!_gun.IsFull(gun) && AmmoCount(source) > 0)
            {
                if (TakeRound(user, source) is not { } round)
                    break;

                if (!_gun.TryBallisticInsert(gun, round, user, suppressInsertionSound: true))
                {
                    _gun.TryBallisticInsert((source, box), round, user, suppressInsertionSound: true);
                    break;
                }

                inserted = true;
            }
        }

        return inserted;
    }

    private EntityUid? TakeRound(EntityUid user, EntityUid source)
    {
        var ev = new TakeAmmoEvent(1, new List<(EntityUid? Entity, Content.Shared.Weapons.Ranged.IShootable Shootable)>(), Transform(user).Coordinates, user);
        RaiseLocalEvent(source, ev);
        return ev.Ammo.Count > 0 ? ev.Ammo[0].Entity : null;
    }

    private int FreeChambers(RevolverAmmoProviderComponent revolver)
    {
        var free = 0;
        for (var i = 0; i < revolver.Capacity; i++)
        {
            if (revolver.AmmoSlots[i] == null && revolver.Chambers[i] == null)
                free++;
        }

        return free;
    }

    private bool FillRevolver(EntityUid user, Entity<RevolverAmmoProviderComponent> gun, List<EntityUid> sources)
    {
        var comp = gun.Comp;

        // Only the spent cartridges leave the cylinder; the live rounds stay where they are.
        var removed = false;
        for (var i = 0; i < comp.Capacity; i++)
        {
            var slotEnt = comp.AmmoSlots[i];
            var isSpent = comp.Chambers[i] == false
                          || slotEnt is { } e && TryComp<CartridgeAmmoComponent>(e, out var c) && c.Spent;
            if (!isSpent)
                continue;

            if (slotEnt is { } casing)
                _container.Remove(casing, comp.AmmoContainer);

            comp.AmmoSlots[i] = null;
            comp.Chambers[i] = null;
            removed = true;
        }

        if (removed)
            Dirty(gun);

        var inserted = false;
        foreach (var source in sources)
        {
            if (FreeChambers(comp) == 0)
                break;
            // Corvinella - rounds already loaded into a gun in the hands are not taken out again.
            if (source == gun.Owner || TerminatingOrDeleted(source) || HasComp<GunComponent>(source) || IsInsideHeldGun(user, source))
                continue;

            if (TryComp<CartridgeAmmoComponent>(source, out var cartridge) && cartridge.Spent)
                continue;

            if (HasComp<CartridgeAmmoComponent>(source) || HasComp<SpeedLoaderComponent>(source))
            {
                inserted |= _gun.TryRevolverInsert(gun, source, user);
                continue;
            }

            if (!TryComp<BallisticAmmoProviderComponent>(source, out var box))
                continue;

            while (FreeChambers(comp) > 0 && AmmoCount(source) > 0)
            {
                if (TakeRound(user, source) is not { } round)
                    break;

                if (!_gun.TryRevolverInsert(gun, round, user))
                {
                    _gun.TryBallisticInsert((source, box), round, user, suppressInsertionSound: true);
                    break;
                }

                inserted = true;
            }
        }

        return inserted || removed;
    }

    #endregion

    #region Helpers

    private void AddGeneralPain(EntityUid target, float amount, KravMagaPrototype proto)
    {
        if (amount > 0f)
            _bodyPain.AddSlowFadingPain(target, amount, proto.PainFadeSecondsPerPoint);
    }

    private void DamagePart(EntityUid target, EntityUid user, float amount, TargetBodyPart part)
    {
        var damage = _painStates.ApplyMeleePenalty(user, new DamageSpecifier(_proto.Index(BluntType), amount));
        _damageable.TryChangeDamage(target, damage, origin: user, targetPart: part, canMiss: false);
    }

    #endregion

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        if (_pending.Count > 0)
        {
            var pending = _pending.ToList();
            _pending.Clear();
            foreach (var uid in pending)
                Refresh(uid);
        }

        var now = _timing.CurTime;
        var active = EntityQueryEnumerator<KravMagaActiveComponent>();
        while (active.MoveNext(out var uid, out var comp))
        {
            if (comp.MasteryStacks > 0 && now > comp.MasteryExpires)
            {
                comp.MasteryStacks = 0;
                _alerts.ClearAlert(uid, Settings(comp).MasteryAlert);
                Dirty(uid, comp);
            }

            if (comp.Armed != KravMagaAbility.None && now > comp.ArmedUntil)
            {
                comp.Armed = KravMagaAbility.None;
                Dirty(uid, comp);
            }
        }

        var aiming = EntityQueryEnumerator<KravMagaAimingComponent>();
        var stop = new List<EntityUid>();
        while (aiming.MoveNext(out var uid, out var aim))
        {
            if (now >= aim.End)
                stop.Add(uid);
        }
        foreach (var uid in stop)
            StopAiming(uid, true);

        var poked = EntityQueryEnumerator<KravMagaEyePokedComponent>();
        var cleared = new List<EntityUid>();
        while (poked.MoveNext(out var uid, out var comp))
        {
            if (comp.Expires <= now)
                cleared.Add(uid);
        }
        foreach (var uid in cleared)
        {
            RemComp<KravMagaEyePokedComponent>(uid);
            _blurry.UpdateBlurMagnitude(uid);
        }

        var deflected = EntityQueryEnumerator<KravMagaDeflectedComponent>();
        var expired = new List<EntityUid>();
        while (deflected.MoveNext(out var uid, out var comp))
        {
            var stale = comp.Deflectors.Where(p => p.Value < now).Select(p => p.Key).ToList();
            foreach (var key in stale)
                comp.Deflectors.Remove(key);
            if (comp.Deflectors.Count == 0)
                expired.Add(uid);
            else if (stale.Count > 0)
                Dirty(uid, comp);
        }
        foreach (var uid in expired)
            RemComp<KravMagaDeflectedComponent>(uid);
    }
}
