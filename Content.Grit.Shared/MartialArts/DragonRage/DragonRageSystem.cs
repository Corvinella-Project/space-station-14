// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Goobstation.Shared.GrabIntent;
using Content.Goobstation.Shared.Sprinting;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.SoftCrit;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Actions;
using Content.Shared.ActionBlocker;
using Content.Shared.Jittering;
using Content.Shared.Standing;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Events;
using Content.Shared.Damage.Systems;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Random;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>
/// «Драконий раж» (stage 1): a tougher body without crit, faster unarmed fighting, a held dodge that blinks away
/// from shots in a flash of lightning, and three combos.
/// </summary>
public sealed partial class DragonRageSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedMartialArtsSystem _martialArts = default!;
    [Dependency] private PainStateSystem _painStates = default!;
    [Dependency] private MobThresholdSystem _thresholds = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SoftCritSystem _softCrit = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private WoundSystem _wounds = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private CombatStructureSystem _structure = default!;
    [Dependency] private CombatDodgeSystem _dodge = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedJitteringSystem _jitter = default!;
    [Dependency] private CombatBlockSystem _block = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private TraumaSystem _trauma = default!;
    [Dependency] private SharedBloodstreamSystem _bloodstream = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private TileSystem _tiles = default!;
    [Dependency] private ITileDefinitionManager _tileDefs = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedMeleeWeaponSystem _melee = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DragonRageComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<DragonRageComponent, ComponentShutdown>(OnShutdown);

        SubscribeLocalEvent<DragonRageComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
        SubscribeLocalEvent<DragonRageComponent, CombatGetWindupMultiplierEvent>(OnGetWindup);
        SubscribeLocalEvent<DragonRageComponent, GetMeleeAttackRateEvent>(OnGetAttackRate);
        SubscribeLocalEvent<DragonRageComponent, RefreshStaminaCritThresholdEvent>(OnRefreshStaminaThreshold);
        SubscribeLocalEvent<DragonRageComponent, BeforeStaminaDamageEvent>(OnBeforeStaminaDamage);
        SubscribeLocalEvent<DragonRageComponent, CombatCounterLandedEvent>(OnCounterLanded);
        SubscribeLocalEvent<DragonRageComponent, CombatGetKickPartEvent>(OnGetKickPart);

        SubscribeLocalEvent<DragonRageComponent, ProjectileReflectAttemptEvent>(OnProjectileReflect);
        SubscribeLocalEvent<DragonRageComponent, HitScanReflectAttemptEvent>(OnHitscanReflect);

        SubscribeLocalEvent<DragonRageComponent, DragonRageRagePerformedEvent>(OnRage);
        SubscribeLocalEvent<DragonRageComponent, DragonRageFlowPerformedEvent>(OnFlow);
        SubscribeLocalEvent<DragonRageComponent, DragonRageHeadcutterPerformedEvent>(OnHeadcutter);

        SubscribeLocalEvent<CombatMeleeDamageEvent>(OnMeleeDamage);

        InitializeSkills();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<DragonRageSpinComponent>();
        while (query.MoveNext(out var uid, out var spin))
        {
            if (now >= spin.End)
                RemCompDeferred<DragonRageSpinComponent>(uid);
        }

        UpdateFlights(now);
        UpdateSkills(now);
    }

    #region Grant / remove

    /// <summary>Teaches «Драконий раж» (server). False if the mob can't learn it or already knows an art.</summary>
    public bool TryGrant(EntityUid user)
    {
        if (_net.IsClient || HasComp<DragonRageComponent>(user) || !HasComp<MobStateComponent>(user))
            return false;

        if (!_martialArts.TryGrantMartialArtFrom(user, new GrantDragonRageComponent()))
            return false;

        EnsureComp<DragonRageComponent>(user);
        return true;
    }

    /// <summary>Forgets the art and puts everything it changed back.</summary>
    public bool Remove(EntityUid user)
    {
        if (!HasComp<DragonRageComponent>(user))
            return false;

        RemComp<DragonRageComponent>(user);
        if (TryComp<MartialArtsKnowledgeComponent>(user, out var knowledge)
            && knowledge.MartialArtsForm == MartialArtsForms.DragonRage)
        {
            RemComp<MartialArtsKnowledgeComponent>(user);
            RemComp<CanPerformComboComponent>(user);
        }

        return true;
    }

    private void OnStartup(Entity<DragonRageComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.Active = true;

        if (TryComp<CanPerformComboComponent>(ent, out var combo))
        {
            ent.Comp.SavedComboLimit = combo.LastAttacksLimit;
            ent.Comp.SavedComboResetDelay = combo.ResetDelay;
            combo.LastAttacksLimit = ent.Comp.ComboHistoryLength;
            combo.ResetDelay = ent.Comp.ComboResetDelay;
            if (_net.IsServer)
                Dirty(ent, combo);
        }

        _movement.RefreshMovementSpeedModifiers(ent);

        if (_net.IsClient)
            return;

        ApplyBody(ent);
        ApplyStats(ent);
        AddSkills(ent);
        ent.Comp.Applied = true;
    }

    private void OnShutdown(Entity<DragonRageComponent> ent, ref ComponentShutdown args)
    {
        ent.Comp.Active = false;
        if (TerminatingOrDeleted(ent))
            return;

        if (TryComp<CanPerformComboComponent>(ent, out var combo))
        {
            combo.LastAttacksLimit = ent.Comp.SavedComboLimit;
            combo.ResetDelay = ent.Comp.SavedComboResetDelay;
            if (_net.IsServer)
                Dirty(ent, combo);
        }

        _movement.RefreshMovementSpeedModifiers(ent);

        if (_net.IsClient || !ent.Comp.Applied)
            return;

        ent.Comp.Applied = false;
        RemoveSkills(ent);
        RevertStats(ent);
        RevertBody(ent);
    }

    #endregion

    #region Body

    private void ApplyBody(Entity<DragonRageComponent> ent)
    {
        // No crit and no soft crit: Alive straight to Dead.
        if (TryComp<MobThresholdsComponent>(ent, out var thresholds))
        {
            ent.Comp.SavedThresholds = new Dictionary<FixedPoint2, MobState>(thresholds.Thresholds);
            _thresholds.SetMobStateThreshold(ent, ent.Comp.DeadThreshold, MobState.Dead, thresholds);
            _thresholds.RemoveMobStateThreshold(ent, MobState.Critical, thresholds);
        }

        if (TryComp<SoftCritComponent>(ent, out var softCrit))
            _softCrit.Evaluate((ent, softCrit));

        foreach (var (part, bodyPart) in _body.GetBodyChildren(ent))
        {
            if (!TryComp<WoundableComponent>(part, out var woundable) || GetPartCap(ent.Comp, bodyPart.PartType) is not { } cap)
                continue;

            if (woundable.IntegrityCap >= cap)
                continue;

            ent.Comp.SavedPartCaps[part] = woundable.IntegrityCap;
            _wounds.SetIntegrityCap(part, cap, woundable);
        }

        if (ent.Comp.PainImmune && !HasComp<PainImmuneComponent>(ent))
        {
            AddComp<PainImmuneComponent>(ent);
            ent.Comp.AddedPainImmune = true;
        }

        // No slowdown from damage (SlowOnDamage, bones, traumas); the legs are recounted without the fractures.
        if (ent.Comp.IgnoreDamageSlowdown && !HasComp<IgnoreSlowOnDamageComponent>(ent))
        {
            AddComp<IgnoreSlowOnDamageComponent>(ent);
            ent.Comp.AddedIgnoreSlowOnDamage = true;
            _trauma.RefreshLegsState(ent);
            _movement.RefreshMovementSpeedModifiers(ent);
        }

        ApplyBlood(ent);
    }

    /// <summary>
    /// 600 units of blood is his normal (the bloodstream holds the usual multiple of it, he regenerates up to it
    /// and he is topped up to it now). Reverted on rmcombat, keeping the same blood level in per cent.
    /// </summary>
    private void ApplyBlood(Entity<DragonRageComponent> ent)
    {
        if (!TryComp<BloodstreamComponent>(ent, out var blood) || blood.BloodReferenceSolution.Volume <= FixedPoint2.Zero)
            return;

        var reference = blood.BloodReferenceSolution;
        var old = reference.Volume;
        var target = FixedPoint2.New(ent.Comp.BloodVolume);
        if (old >= target)
            return;

        ent.Comp.SavedBloodVolume = old;
        SetBloodVolume((ent, blood), target, old);

        // Topped up to the new normal.
        if (blood.BloodSolution is { } solution)
        {
            var missing = target - solution.Comp.Solution.Volume;
            if (missing > FixedPoint2.Zero)
                _bloodstream.TryModifyBloodLevel((ent, blood), missing);
        }
    }

    private void RevertBlood(Entity<DragonRageComponent> ent)
    {
        var saved = ent.Comp.SavedBloodVolume;
        ent.Comp.SavedBloodVolume = FixedPoint2.Zero;
        if (saved <= FixedPoint2.Zero || !TryComp<BloodstreamComponent>(ent, out var blood))
            return;

        var current = blood.BloodReferenceSolution.Volume;
        if (current <= FixedPoint2.Zero)
            return;

        // Same level in per cent: 600 of 600 becomes 300 of 300, 300 of 600 becomes 150 of 300.
        if (blood.BloodSolution is { } solution)
        {
            var keep = solution.Comp.Solution.Volume * (saved.Float() / current.Float());
            var excess = solution.Comp.Solution.Volume - keep;
            if (excess > FixedPoint2.Zero)
                _bloodstream.TryModifyBloodLevel((ent, blood), -excess);
        }

        SetBloodVolume((ent, blood), saved, current);
    }

    private void SetBloodVolume(Entity<BloodstreamComponent> ent, FixedPoint2 volume, FixedPoint2 old)
    {
        var reference = ent.Comp.BloodReferenceSolution;
        reference.ScaleSolution(volume.Float() / old.Float());
        reference.MaxVolume = volume;
        Dirty(ent);

        if (_solutions.ResolveSolution(ent.Owner, ent.Comp.BloodSolutionName, ref ent.Comp.BloodSolution) &&
            ent.Comp.BloodSolution is { } solution)
        {
            _solutions.SetCapacity(solution, volume * ent.Comp.MaxVolumeModifier);
        }
    }

    private void RevertBody(Entity<DragonRageComponent> ent)
    {
        RevertBlood(ent);

        foreach (var (part, cap) in ent.Comp.SavedPartCaps)
        {
            if (!TerminatingOrDeleted(part))
                _wounds.SetIntegrityCap(part, cap);
        }
        ent.Comp.SavedPartCaps.Clear();

        if (ent.Comp.AddedPainImmune)
        {
            RemComp<PainImmuneComponent>(ent);
            ent.Comp.AddedPainImmune = false;
        }

        if (ent.Comp.AddedIgnoreSlowOnDamage)
        {
            RemComp<IgnoreSlowOnDamageComponent>(ent);
            ent.Comp.AddedIgnoreSlowOnDamage = false;
            _trauma.RefreshLegsState(ent);
            _movement.RefreshMovementSpeedModifiers(ent);
        }

        if (ent.Comp.SavedThresholds is { } saved && TryComp<MobThresholdsComponent>(ent, out var thresholds))
        {
            foreach (var (damage, state) in saved)
                _thresholds.SetMobStateThreshold(ent, damage, state, thresholds);
        }
        ent.Comp.SavedThresholds = null;

        if (TryComp<SoftCritComponent>(ent, out var softCrit))
            _softCrit.Evaluate((ent, softCrit));
    }

    public static FixedPoint2? GetPartCap(DragonRageComponent comp, BodyPartType type)
    {
        return type switch
        {
            BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot => comp.LimbIntegrity,
            BodyPartType.Chest or BodyPartType.Groin => comp.TorsoIntegrity,
            BodyPartType.Head => comp.HeadIntegrity,
            _ => null,
        };
    }

    #endregion

    #region Stats

    private void ApplyStats(Entity<DragonRageComponent> ent)
    {
        if (TryComp<MeleeWeaponComponent>(ent, out var melee))
        {
            ent.Comp.SavedFistDamage = new DamageSpecifier(melee.Damage);
            melee.Damage = melee.Damage * ent.Comp.OutgoingUnarmedDamageMultiplier;
            Dirty(ent, melee);
        }

        // His own (unarmed) «Тяжёлая атака»: a held weapon has its own wind-up component and keeps its cooldown.
        if (TryComp<MeleeWindupComponent>(ent, out var windup))
        {
            ent.Comp.SavedPowerCooldown = windup.PowerCooldown;
            windup.PowerCooldown *= ent.Comp.PowerCooldownMultiplier;
            Dirty(ent, windup);
        }

        if (TryComp<CombatKickComponent>(ent, out var kick))
        {
            ent.Comp.SavedKickCooldown = kick.Cooldown;
            var cooldown = kick.Cooldown * ent.Comp.KickCooldownMultiplier;
            kick.Cooldown = cooldown > ent.Comp.KickCooldownCap ? ent.Comp.KickCooldownCap : cooldown;
            Dirty(ent, kick);
        }

        if (TryComp<StaminaComponent>(ent, out var stamina))
        {
            _stamina.RefreshStaminaCritThreshold((ent, stamina));
            Dirty(ent, stamina);
        }

        if (TryComp<CombatStructureComponent>(ent, out var structure))
        {
            ent.Comp.SavedStructureFixedMax = structure.FixedMax;
            _structure.SetFixedMax(ent, ent.Comp.StructureMax, structure);
        }

        // Goob times the grab cooldown by the attack rate multiplier (×2 here), so that is divided back out.
        if (TryComp<GrabIntentComponent>(ent, out var grab))
        {
            ent.Comp.SavedGrabCooldown = grab.StageChangeCooldown;
            grab.StageChangeCooldown *= ent.Comp.GrabCooldownMultiplier / MathF.Max(0.01f, ent.Comp.UnarmedAttackRate);
        }
    }

    private void RevertStats(Entity<DragonRageComponent> ent)
    {
        if (ent.Comp.SavedFistDamage is { } fist && TryComp<MeleeWeaponComponent>(ent, out var melee))
        {
            melee.Damage = fist;
            Dirty(ent, melee);
        }
        ent.Comp.SavedFistDamage = null;

        if (ent.Comp.SavedPowerCooldown is { } powerCooldown && TryComp<MeleeWindupComponent>(ent, out var windup))
        {
            windup.PowerCooldown = powerCooldown;
            Dirty(ent, windup);
        }
        ent.Comp.SavedPowerCooldown = null;

        if (ent.Comp.SavedKickCooldown is { } cooldown && TryComp<CombatKickComponent>(ent, out var kick))
        {
            kick.Cooldown = cooldown;
            Dirty(ent, kick);
        }
        ent.Comp.SavedKickCooldown = null;

        if (TryComp<StaminaComponent>(ent, out var stamina))
        {
            _stamina.RefreshStaminaCritThreshold((ent, stamina));
            Dirty(ent, stamina);
        }

        if (HasComp<CombatStructureComponent>(ent))
            _structure.SetFixedMax(ent, ent.Comp.SavedStructureFixedMax);

        if (ent.Comp.SavedGrabCooldown is { } grabCooldown && TryComp<GrabIntentComponent>(ent, out var grab))
            grab.StageChangeCooldown = grabCooldown;
        ent.Comp.SavedGrabCooldown = null;
    }

    private void OnRefreshSpeed(Entity<DragonRageComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (!ent.Comp.Active)
            return;

        args.ModifySpeed(ent.Comp.WalkSpeedMultiplier, ent.Comp.SprintSpeedMultiplier);

        // The Goob sprint (its own key) is what gets faster, not the ordinary run.
        if (TryComp<SprinterComponent>(ent, out var sprinter) && sprinter.IsSprinting)
            args.ModifySpeed(ent.Comp.GoobSprintSpeedMultiplier);
    }

    private void OnGetWindup(Entity<DragonRageComponent> ent, ref CombatGetWindupMultiplierEvent args)
    {
        if (ent.Comp.Active && args.Weapon == args.User && ent.Comp.UnarmedWindupSpeed > 0f)
            args.Multiplier /= ent.Comp.UnarmedWindupSpeed;
    }

    private void OnGetAttackRate(Entity<DragonRageComponent> ent, ref GetMeleeAttackRateEvent args)
    {
        if (ent.Comp.Active && args.Weapon == args.User)
            args.Multipliers *= ent.Comp.UnarmedAttackRate;
    }

    private void OnRefreshStaminaThreshold(Entity<DragonRageComponent> ent, ref RefreshStaminaCritThresholdEvent args)
    {
        if (ent.Comp.Active)
            args.ThresholdValue = ent.Comp.StaminaCritThreshold;
    }

    private void OnBeforeStaminaDamage(Entity<DragonRageComponent> ent, ref BeforeStaminaDamageEvent args)
    {
        if (!ent.Comp.Active || args.Cancelled || args.Value <= 0f)
            return;

        // Hits and shots ask with a probe of 1 and no source; own costs (dodge, power attack) have no source either.
        var fromOthers = args.Source is { } source
            ? source != ent.Owner
            : MathHelper.CloseTo(args.Value, 1f);

        if (fromOthers)
            args.Value *= ent.Comp.IncomingStaminaDamageMultiplier;
    }

    private void OnCounterLanded(Entity<DragonRageComponent> ent, ref CombatCounterLandedEvent args)
    {
        if (_net.IsServer && ent.Comp.Active && args.Target != ent.Owner)
            _stun.TryAddStunDuration(args.Target, ent.Comp.CounterStun);
    }

    #endregion

    #region Held dodge

    /// <summary>
    /// While «Уворот» is held (from the moment it is pressed, the dodge window or its cooldown don't matter) every
    /// shot is blinked away from, for <see cref="DragonRageComponent.BlinkStaminaCost"/> stamina each.
    /// </summary>
    private bool CanBlink(Entity<DragonRageComponent> ent)
    {
        // Always, while the dodge is held: the 4 stamina are paid even if that drops him into stamina crit.
        return ent.Comp.Active && _dodge.IsDodgeHeld(ent) && !HasComp<DragonRageOverloadComponent>(ent);
    }

    private void OnProjectileReflect(Entity<DragonRageComponent> ent, ref ProjectileReflectAttemptEvent args)
    {
        // Reaction first, even if something already cancelled the hit (a held dodge must not eat the zap).
        TryReactionOnProjectile(ent, ref args);

        if (args.Cancelled || !CanBlink(ent))
            return;

        args.Cancelled = true;
        Blink(ent);
    }

    private void OnHitscanReflect(Entity<DragonRageComponent> ent, ref HitScanReflectAttemptEvent args)
    {
        TryReactionOnHitscan(ent, ref args);

        if (args.Reflected || !CanBlink(ent))
            return;

        // "Reflected" straight on: the beam goes on from where he stood, as if it missed.
        args.Reflected = true;
        Blink(ent);
    }

    /// <summary>A flash of lightning: one tile to a random free spot next to him, never through a wall.</summary>
    public bool Blink(Entity<DragonRageComponent> ent)
    {
        if (_net.IsClient)
            return false;

        var xform = Transform(ent);
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return false;

        var origin = _transform.GetMapCoordinates(ent, xform);
        var here = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
        var candidates = new List<EntityCoordinates>(8);
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (dx == 0 && dy == 0)
                    continue;

                var indices = here + new Vector2i(dx, dy);
                if (!IsFreeTile(gridUid, grid, indices))
                    continue;

                // No squeezing diagonally between two walls.
                if (dx != 0 && dy != 0
                    && !IsFreeTile(gridUid, grid, here + new Vector2i(dx, 0))
                    && !IsFreeTile(gridUid, grid, here + new Vector2i(0, dy)))
                {
                    continue;
                }

                var coords = _map.GridTileToLocal(gridUid, grid, indices);
                var target = _transform.ToMapCoordinates(coords);
                if (!_interaction.InRangeUnobstructed(origin, target, 1.6f, CollisionGroup.Impassable,
                        e => e == ent.Owner || HasComp<MobStateComponent>(e)))
                {
                    continue;
                }

                if (HasOtherMob(ent, target))
                    continue;

                candidates.Add(coords);
            }
        }

        if (candidates.Count == 0)
            return false;

        var destination = _random.Pick(candidates);

        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        SpawnSilhouette(ent, origin, ent.Comp.BlinkEffect);
        _transform.SetCoordinates(ent, destination);
        _transform.AttachToGridOrMap(ent);
        var arrival = _transform.GetMapCoordinates(ent);
        Spawn(ent.Comp.BlinkArrivalEffect, arrival);
        if (arrival.MapId == origin.MapId)
            SpawnBolt(origin.MapId, origin.Position, arrival.Position, 0.45f, 2, 0.25f);
        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
        _stamina.TakeStaminaDamage(ent, ent.Comp.BlinkStaminaCost, visual: false, immediate: true);
        return true;
    }

    private bool IsFreeTile(EntityUid gridUid, MapGridComponent grid, Vector2i indices)
    {
        return _map.TryGetTileRef(gridUid, grid, indices, out var tile)
               && !tile.Tile.IsEmpty
               && !_turf.IsSpace(tile)
               && !_turf.IsTileBlocked(tile, CollisionGroup.MobMask);
    }

    private bool HasOtherMob(EntityUid self, MapCoordinates target)
    {
        foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(target, 0.35f))
        {
            if (other.Owner != self)
                return true;
        }

        return false;
    }

    #endregion

    #region Combos

    /// <summary>
    /// «Головоруб»: after kick, kick, harm the next kicks of the combo (up to the finisher) go into the head.
    /// </summary>
    private void OnGetKickPart(Entity<DragonRageComponent> ent, ref CombatGetKickPartEvent args)
    {
        if (!ent.Comp.Active
            || !TryComp<CanPerformComboComponent>(ent, out var combo)
            || combo.CurrentTarget != args.Target
            || !IsHeadcutterInProgress(combo.LastAttacks))
            return;

        args.Part = TargetBodyPart.Head;
    }

    /// <summary>The history ends with kick, kick, harm and then at most two kicks.</summary>
    public static bool IsHeadcutterInProgress(IReadOnlyList<ComboAttackType> history)
    {
        var kicks = 0;
        var i = history.Count - 1;
        while (i >= 0 && history[i] == ComboAttackType.Kick && kicks < 3)
        {
            kicks++;
            i--;
        }

        if (kicks > 2 || i < 2)
            return false;

        return history[i] is ComboAttackType.Harm or ComboAttackType.Heavy
               && history[i - 1] == ComboAttackType.Kick
               && history[i - 2] == ComboAttackType.Kick;
    }

    private bool TryStartCombo(Entity<DragonRageComponent> ent, out EntityUid target)
    {
        target = default;
        if (!ent.Comp.Active
            || !TryComp<CanPerformComboComponent>(ent, out var combo)
            || !TryComp<MartialArtsKnowledgeComponent>(ent, out var knowledge)
            || knowledge.MartialArtsForm != MartialArtsForms.DragonRage
            || combo.CurrentTarget is not { } current
            || TerminatingOrDeleted(current))
        {
            return false;
        }

        target = current;
        combo.LastAttacks.Clear();
        Dirty(ent, combo);
        return _net.IsServer;
    }

    private void ComboPopup(EntityUid user, EntityUid target, string move)
    {
        var name = Loc.GetString(move);
        _popup.PopupEntity(Loc.GetString("dragon-rage-combo-user",
            ("target", Identity.Entity(target, EntityManager)), ("move", name)), user, user, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-combo-target",
            ("user", Identity.Entity(user, EntityManager)), ("move", name)), target, target, PopupType.MediumCaution);
    }

    /// <summary>
    /// His unarmed hits (fists and kicks: the weapon is himself) go through armour (<see cref="DragonRageComponent.ArmorPenetration"/>).
    /// </summary>
    private void OnMeleeDamage(ref CombatMeleeDamageEvent args)
    {
        if (args.Weapon != args.User ||
            !TryComp<DragonRageComponent>(args.User, out var rage) ||
            !rage.Active ||
            rage.ArmorPenetration <= 0f ||
            args.Damage.ArmorPenetration >= rage.ArmorPenetration)
        {
            return;
        }

        var damage = new DamageSpecifier(args.Damage);
        damage.ArmorPenetration = rage.ArmorPenetration;
        args.Damage = damage;
    }

    /// <summary>The extra combo damage: armour-piercing like his fists.</summary>
    private void Hit(EntityUid user, EntityUid target, string type, float amount, TargetBodyPart part)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict.Add(type, amount);
        if (TryComp<DragonRageComponent>(user, out var rage))
            damage.ArmorPenetration = rage.ArmorPenetration;
        damage = _painStates.ApplyMeleePenalty(user, damage);
        _damageable.TryChangeDamage(target, damage, origin: user, targetPart: part, canMiss: false);
    }

    private void StopPull(EntityUid target)
    {
        if (TryComp<PullableComponent>(target, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(target, pullable, ignoreGrab: true);
    }

    private void OnRage(Entity<DragonRageComponent> ent, ref DragonRageRagePerformedEvent args)
    {
        if (!TryStartCombo(ent, out var target))
            return;

        Hit(ent, target, "Blunt", ent.Comp.RageDamage, TargetBodyPart.LeftArm);
        Hit(ent, target, "Blunt", ent.Comp.RageDamage, TargetBodyPart.RightArm);
        Hit(ent, target, "Blunt", ent.Comp.RageDamage, TargetBodyPart.Chest);
        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, "dragon-rage-move-rage");
        PrimeVariation(ent, DragonRageVariationKind.RageOverload, target);
    }

    private void OnFlow(Entity<DragonRageComponent> ent, ref DragonRageFlowPerformedEvent args)
    {
        if (!TryStartCombo(ent, out var target))
            return;

        Hit(ent, target, "Blunt", ent.Comp.FlowDamage, TargetBodyPart.Groin);
        StopPull(target);
        Launch(target, AwayFrom(ent, target), ent.Comp.FlowKnockback, ent.Comp.FlowFlight);
        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, "dragon-rage-move-flow");
        PrimeVariation(ent, DragonRageVariationKind.FlowWave, target);
    }

    private void OnHeadcutter(Entity<DragonRageComponent> ent, ref DragonRageHeadcutterPerformedEvent args)
    {
        if (!TryStartCombo(ent, out var target))
            return;

        Hit(ent, target, "Slash", ent.Comp.HeadcutterDamage, TargetBodyPart.Head);
        StopPull(target);

        // Down, and flying head over heels: a visible flight with the sprite spinning clockwise.
        _stun.TryKnockdown(target, ent.Comp.HeadcutterKnockdown, refresh: true, autoStand: true, drop: true);
        Launch(target, AwayFrom(ent, target), ent.Comp.HeadcutterThrowDistance, ent.Comp.HeadcutterFlight);
        SetSpin(target, ent.Comp.HeadcutterFlight, ent.Comp.HeadcutterSpinSpeed, Angle.Zero);

        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, "dragon-rage-move-headcutter");
        PrimeVariation(ent, DragonRageVariationKind.HeadcutterShift, target);
    }

    #endregion
}
