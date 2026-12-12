// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.Grab;
using Content.Goobstation.Shared.GrabIntent;
using Content.Shared.Damage;
using Content.Shared._Shitmed.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Standing;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Spawners;

using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Timing;
namespace Content.Grit.Shared.MartialArts.DragonRage;

public sealed partial class DragonRageSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private GrabIntentSystem _grabIntent = default!;

    private static readonly TimeSpan WallTouchCooldown = TimeSpan.FromSeconds(0.4);
    private static readonly TimeSpan ShotZapCooldown = TimeSpan.FromSeconds(0.25);

    private void InitializeStage4()
    {
        SubscribeLocalEvent<DragonRageComponent, DragonRageGraspPerformedEvent>(OnGrasp);
        SubscribeLocalEvent<DragonRageComponent, DragonRageShiftActionEvent>(OnShift);
        SubscribeLocalEvent<DragonRageComponent, DragonRageShockWaveActionEvent>(OnShockWave);
        SubscribeLocalEvent<DragonRageComponent, DragonRageElectricShieldActionEvent>(OnElectricShield);
        SubscribeLocalEvent<DragonRageComponent, DragonRageInstantReactionActionEvent>(OnInstantReaction);

        SubscribeLocalEvent<DragonRageComponent, DamageChangedEvent>(OnReactionDamaged);
        // Live guns: DamageChanged origin is the shooter (projectile) or the gun (hitscan), not a
        // ProjectileComponent, so IsShotOrigin used to miss and start a melee cinematic — or do
        // nothing. Hook the hit events every real gun actually raises, plus the reflect attempts.
        SubscribeLocalEvent<ProjectileComponent, ProjectileHitEvent>(OnProjectileHitForReaction);
        SubscribeLocalEvent<ProjectileComponent, AfterProjectileHitEvent>(OnAfterProjectileHitForReaction);
        SubscribeLocalEvent<HitscanAmmoComponent, AttemptHitscanRaycastFiredEvent>(OnHitscanAttemptForReaction);
        SubscribeLocalEvent<HitscanAmmoComponent, HitscanRaycastFiredEvent>(OnHitscanFiredForReaction);

        SubscribeLocalEvent<DragonRageShockSlowComponent, RefreshMovementSpeedModifiersEvent>(OnWaveSlowSpeed);
        SubscribeLocalEvent<DragonRageShockSlowComponent, ComponentShutdown>(OnWaveSlowShutdown);

        SubscribeLocalEvent<DragonRageElectricWallSegmentComponent, PreventCollideEvent>(OnWallPreventCollide);
        SubscribeLocalEvent<DragonRageElectricWallSegmentComponent, StartCollideEvent>(OnWallStartCollide);
        SubscribeLocalEvent<DragonRageElectricWallSegmentComponent, AttackedEvent>(OnWallAttacked);
        SubscribeLocalEvent<DragonRageElectricWallSegmentComponent, DamageChangedEvent>(OnWallDamaged);
        SubscribeLocalEvent<DragonRageElectricWallComponent, ComponentShutdown>(OnWallControllerShutdown);

        SubscribeLocalEvent<DragonRageVanishedComponent, Content.Shared.Movement.Events.UpdateCanMoveEvent>(OnVanishedCanMove);
        SubscribeLocalEvent<DragonRageVanishedComponent, Content.Shared.Interaction.Events.AttackAttemptEvent>(OnVanishedAttack);
        SubscribeLocalEvent<DragonRageVanishedComponent, Content.Shared.Interaction.Events.InteractionAttemptEvent>(OnVanishedInteract);
        SubscribeLocalEvent<DragonRageVanishedComponent, Content.Shared.Damage.Systems.BeforeDamageChangedEvent>(OnVanishedDamage);

        InitializeStage5();
        InitializeStage6();
        InitializeStage7();
    }

    private void OnVanishedCanMove(Entity<DragonRageVanishedComponent> ent, ref Content.Shared.Movement.Events.UpdateCanMoveEvent args)
        => args.Cancel();

    private void OnVanishedAttack(Entity<DragonRageVanishedComponent> ent, ref Content.Shared.Interaction.Events.AttackAttemptEvent args)
        => args.Cancel();

    private void OnVanishedInteract(Entity<DragonRageVanishedComponent> ent, ref Content.Shared.Interaction.Events.InteractionAttemptEvent args)
        => args.Cancelled = true;

    private void OnVanishedDamage(Entity<DragonRageVanishedComponent> ent, ref Content.Shared.Damage.Systems.BeforeDamageChangedEvent args)
        => args.Cancelled = true;

    private void UpdateStage4(TimeSpan now)
    {
        UpdateShockSlows(now);
        UpdateWalls(now);
        UpdateReactions(now);
        UpdateCinematics(now);
        UpdateStage5(now);
        UpdateStage6(now);
        UpdateStage7(now);
    }

    #region Grant / remove

    private void AddStage4Skills(Entity<DragonRageComponent> ent)
    {
        _actions.AddAction(ent, ref ent.Comp.ShiftActionEntity, ent.Comp.ShiftAction);
        _actions.AddAction(ent, ref ent.Comp.ShockWaveActionEntity, ent.Comp.ShockWaveAction);
        _actions.AddAction(ent, ref ent.Comp.ElectricShieldActionEntity, ent.Comp.ElectricShieldAction);
        _actions.AddAction(ent, ref ent.Comp.InstantReactionActionEntity, ent.Comp.InstantReactionAction);
    }

    private void RemoveStage4Skills(Entity<DragonRageComponent> ent)
    {
        RemoveSkillAction(ref ent.Comp.ShiftActionEntity);
        RemoveSkillAction(ref ent.Comp.ShockWaveActionEntity);
        RemoveSkillAction(ref ent.Comp.ElectricShieldActionEntity);
        RemoveSkillAction(ref ent.Comp.InstantReactionActionEntity);

        if (TryComp<DragonRageReactionCinematicComponent>(ent, out var cine))
            EndCinematic((ent, cine), struck: false);

        if (HasComp<DragonRageReactionComponent>(ent))
            EndReaction(ent, cancelled: true);

        DeleteOwnedWalls(ent);
        ClearStage5(ent);
        ClearStage6(ent);
    }

    private bool CanUseStage4Skill(Entity<DragonRageComponent> ent)
    {
        return CanUseSkill(ent)
               && !HasComp<DragonRageVanishedComponent>(ent)
               && !HasComp<DragonRageReactionCinematicComponent>(ent)
               && !HasComp<DragonRageDashGraspCinematicComponent>(ent)
               && !HasComp<DragonRageBarrageCinematicComponent>(ent)
               && !HasComp<DragonRageFinisherCinematicComponent>(ent);
    }

    #endregion

    #region «Драконья хватка»

    private void OnGrasp(Entity<DragonRageComponent> ent, ref DragonRageGraspPerformedEvent args)
    {
        if (!TryStartCombo(ent, out var target))
            return;

        // Finisher 1 replaces the ordinary хватка (and the рывок variation) when the victim is eligible.
        if (TryStartGraspFinisher(ent, target))
        {
            _audio.PlayPvs(args.Sound, target);
            return;
        }

        if (TryStartDashGrasp(ent, target))
        {
            _audio.PlayPvs(args.Sound, target);
            ComboPopup(ent, target, "dragon-rage-move-grasp-spin");
            return;
        }

        // Asphyxiation is a vital-only type and would otherwise be copied onto chest, groin and head.
        DamageChestAsphyxiation(ent, target, ent.Comp.GraspAsphyxiation);
        _stamina.TakeStaminaDamage(target, ent.Comp.GraspStamina, source: ent, visual: true, immediate: true);
        _stun.TryUpdateStunDuration(target, ent.Comp.GraspStun);
        TryHardGrab(ent, target);
        _audio.PlayPvs(args.Sound, target);
        _audio.PlayPvs(ent.Comp.CrackleSound, target);
        SpawnBolt(_transform.GetMapCoordinates(ent).MapId,
            _transform.GetWorldPosition(ent),
            _transform.GetWorldPosition(target),
            0.4f, 2, 0.25f);
        ComboPopup(ent, target, "dragon-rage-move-grasp");
    }

    /// <summary>Puts the victim in a hard grab (the named "хард граб" stage, not a suffocate).</summary>
    private void TryHardGrab(EntityUid user, EntityUid target)
    {
        if (!TryComp<PullerComponent>(user, out var puller)
            || !TryComp<GrabIntentComponent>(user, out var intent)
            || !TryComp<PullableComponent>(target, out var pullable)
            || !TryComp<GrabbableComponent>(target, out var grabbable))
        {
            return;
        }

        if (puller.Pulling != target)
            _pulling.TryStartPull(user, target, puller, pullable, GrabStage.Hard, force: true);

        if (puller.Pulling != target
            || !TryComp(user, out puller)
            || !TryComp(user, out intent)
            || !TryComp(target, out pullable)
            || !TryComp(target, out grabbable))
        {
            return;
        }

        if (intent.GrabStage != GrabStage.Hard)
        {
            _grabIntent.TrySetGrabStages((user, puller, intent), (target, pullable, grabbable), GrabStage.Hard);
        }
    }

    #endregion

    #region «Сдвиг»

    private void OnShift(Entity<DragonRageComponent> ent, ref DragonRageShiftActionEvent args)
    {
        if (args.Handled || !CanUseStage4Skill(ent))
            return;

        if (TryHeadcutterShift(ent, ref args))
            return;

        var xform = Transform(ent);
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid)
            || xform.MapID == MapId.Nullspace)
        {
            return;
        }

        var origin = _transform.GetMapCoordinates(ent, xform);
        var aim = _transform.ToMapCoordinates(args.Target);
        if (aim.MapId != origin.MapId)
            return;

        var delta = aim.Position - origin.Position;
        if (delta.Length() > ent.Comp.ShiftRange + 0.01f)
            return;

        var destCoords = _transform.ToCoordinates(gridUid, aim);
        var indices = _map.TileIndicesFor(gridUid, grid, destCoords);
        if (!IsFreeTile(gridUid, grid, indices))
            return;

        // Snap to the centre of the clicked tile so we never land in a wall edge.
        destCoords = _map.GridTileToLocal(gridUid, grid, indices);
        var dest = _transform.ToMapCoordinates(destCoords);
        if (!_interaction.InRangeUnobstructed(origin, dest, ent.Comp.ShiftRange + 0.6f, CollisionGroup.Impassable,
                e => e == ent.Owner || HasComp<MobStateComponent>(e)))
        {
            return;
        }

        args.Handled = true;

        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        SpawnSilhouette(ent, origin, ent.Comp.BlinkEffect);
        Spawn(ent.Comp.BlinkArrivalEffect, origin);
        _transform.SetCoordinates(ent, destCoords);
        _transform.AttachToGridOrMap(ent);
        var arrival = _transform.GetMapCoordinates(ent);
        Spawn(ent.Comp.BlinkArrivalEffect, arrival);
        Spawn(ent.Comp.OverloadReappear, arrival);
        SpawnBolt(origin.MapId, origin.Position, arrival.Position, 0.7f, 5, 0.4f);
        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, ent);
    }

    #endregion

    #region «Шоковая волна»

    private void OnShockWave(Entity<DragonRageComponent> ent, ref DragonRageShockWaveActionEvent args)
    {
        if (args.Handled || !CanUseStage4Skill(ent))
            return;

        var xform = Transform(ent);
        if (xform.MapID == MapId.Nullspace)
            return;

        var from = _transform.GetWorldPosition(xform);
        var aim = _transform.ToMapCoordinates(args.Target);
        var direction = aim.MapId == xform.MapID ? aim.Position - from : Vector2.Zero;
        if (direction.LengthSquared() < 0.01f)
            direction = _transform.GetWorldRotation(xform).ToWorldVec();
        direction = Vector2.Normalize(direction);
        var aimAngle = direction.ToWorldAngle();
        var half = ent.Comp.ShockWaveAngle / 2;
        var range = ent.Comp.ShockWaveRange;
        var map = xform.MapID;

        args.Handled = true;
        var pullVictim = TryConsumeFlowWave(ent, out var special) ? special : EntityUid.Invalid;

        // Rays of the cone, each one stopping at a wall, so the flash doesn't go through.
        const int rays = 9;
        for (var i = 0; i < rays; i++)
        {
            var t = rays == 1 ? 0.5f : i / (float) (rays - 1);
            var angle = aimAngle - half + ent.Comp.ShockWaveAngle * t;
            var dir = angle.ToWorldVec();
            var dist = FreeDistance(ent, from, map, dir, range, (int) CollisionGroup.Impassable);
            if (dist < 0.15f)
                continue;

            var to = from + dir * dist;
            SpawnBolt(map, from, to, i == rays / 2 ? 0.7f : 0.4f, i == rays / 2 ? 4 : 2, 0.35f);
            var steps = Math.Max(1, (int) MathF.Ceiling(dist / 1.1f));
            for (var s = 1; s <= steps; s++)
            {
                var point = Vector2.Lerp(from, to, s / (float) steps);
                var spark = Spawn(ent.Comp.OverloadCrackle, new MapCoordinates(point, map));
                _transform.SetWorldRotation(spark, angle);
            }
        }

        Spawn(ent.Comp.ShockWaveEffect, new MapCoordinates(from + direction * 1.2f, map));
        var burst = Spawn(ent.Comp.ShockWaveEffect, new MapCoordinates(from, map));
        _transform.SetWorldRotation(burst, aimAngle - Angle.FromDegrees(90));
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, ent);

        var now = _timing.CurTime;
        foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(new MapCoordinates(from, map), range + 0.5f))
        {
            if (other.Owner == ent.Owner || !_mobState.IsAlive(other))
                continue;

            // The combo victim of «Хаотичный поток» is pulled and chained, not hit by the cone.
            if (pullVictim != EntityUid.Invalid && other.Owner == pullVictim)
                continue;

            var pos = _transform.GetWorldPosition(other);
            var delta = pos - from;
            var dist = delta.Length();
            if (dist > range + 0.35f)
                continue;

            if (dist > 0.2f)
            {
                var off = Angle.ShortestDistance(aimAngle, delta.ToWorldAngle());
                if (Math.Abs((float) off) > Math.Abs((float) half) + 0.02)
                    continue;

                if (!_interaction.InRangeUnobstructed(new MapCoordinates(from, map),
                        new MapCoordinates(pos, map),
                        range + 1f,
                        CollisionGroup.Impassable,
                        e => e == ent.Owner || e == other.Owner || HasComp<MobStateComponent>(e)))
                {
                    continue;
                }
            }

            ShockEveryPart(ent, other, ent.Comp.ShockWaveDamage);
            var slow = EnsureComp<DragonRageShockSlowComponent>(other);
            slow.End = now + ent.Comp.ShockWaveSlowDuration;
            slow.Factor = ent.Comp.ShockWaveSlowFactor;
            Dirty(other, slow);
            _movement.RefreshMovementSpeedModifiers(other);
            _jitter.DoJitter(other, ent.Comp.ShockWaveSlowDuration, true, 10f, 6f);
            Spawn(ent.Comp.DashHitEffect, _transform.GetMapCoordinates(other));
            _popup.PopupEntity(Loc.GetString("dragon-rage-shock-wave-hit"), other, other, PopupType.MediumCaution);
        }

        if (pullVictim != EntityUid.Invalid)
            ApplyFlowWavePull(ent, pullVictim);
    }

    private void UpdateShockSlows(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageShockSlowComponent>();
        while (query.MoveNext(out var uid, out var slow))
        {
            if (now >= slow.End)
                RemCompDeferred<DragonRageShockSlowComponent>(uid);
        }
    }

    private void OnWaveSlowSpeed(Entity<DragonRageShockSlowComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifySpeed(ent.Comp.Factor, ent.Comp.Factor);
    }

    private void OnWaveSlowShutdown(Entity<DragonRageShockSlowComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent) && HasComp<MobStateComponent>(ent))
            _movement.RefreshMovementSpeedModifiers(ent);
    }

    #endregion

    #region «Электро щит»

    private void OnElectricShield(Entity<DragonRageComponent> ent, ref DragonRageElectricShieldActionEvent args)
    {
        if (args.Handled || !CanUseStage4Skill(ent))
            return;

        var xform = Transform(ent);
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid)
            || xform.MapID == MapId.Nullspace)
        {
            return;
        }

        var from = _transform.GetWorldPosition(xform);
        var aim = _transform.ToMapCoordinates(args.Target);
        var forward = aim.MapId == xform.MapID ? aim.Position - from : Vector2.Zero;
        if (forward.LengthSquared() < 0.01f)
            forward = _transform.GetWorldRotation(xform).ToWorldVec();
        forward = Vector2.Normalize(forward);
        var right = new Vector2(-forward.Y, forward.X);
        var origin = from + forward * ent.Comp.ShieldDistance;
        var width = ent.Comp.ShieldWidth;
        // 4 tiles: centres at -1.5, -0.5, 0.5, 1.5 along the wall.
        var slots = Math.Max(1, (int) MathF.Round(width));

        var spots = new List<Vector2>();
        for (var i = 0; i < slots; i++)
        {
            var along = (i - (slots - 1) / 2f);
            var pos = origin + right * along;
            var coords = _transform.ToCoordinates(gridUid, new MapCoordinates(pos, xform.MapID));
            var indices = _map.TileIndicesFor(gridUid, grid, coords);
            // Never on a wall, space, or other impassable structure: skip that tile.
            if (!IsFreeTile(gridUid, grid, indices))
                continue;

            spots.Add(pos);
        }

        if (spots.Count == 0)
            return;

        args.Handled = true;

        var controller = Spawn(ent.Comp.ShieldController, new MapCoordinates(origin, xform.MapID));
        var wall = EnsureComp<DragonRageElectricWallComponent>(controller);
        wall.Caster = ent;
        wall.Hp = ent.Comp.ShieldHp;
        wall.End = _timing.CurTime + ent.Comp.ShieldLifetime;
        wall.Facing = forward;
        if (TryComp<TimedDespawnComponent>(controller, out var despawn))
            despawn.Lifetime = (float) ent.Comp.ShieldLifetime.TotalSeconds + 0.05f;

        var rotation = right.ToWorldAngle();
        foreach (var pos in spots)
        {
            var segment = Spawn(ent.Comp.ShieldSegment, new MapCoordinates(pos, xform.MapID));
            _transform.SetWorldRotation(segment, rotation);
            var seg = EnsureComp<DragonRageElectricWallSegmentComponent>(segment);
            seg.Controller = controller;
            seg.Caster = ent;
            Dirty(segment, seg);
            wall.Segments.Add(segment);
        }

        Dirty(controller, wall);
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, ent);
        SpawnBolt(xform.MapID, from, origin, 0.45f, 2, 0.25f);
    }

    private void UpdateWalls(TimeSpan now)
    {
        var ended = new List<EntityUid>();
        var query = EntityQueryEnumerator<DragonRageElectricWallComponent>();
        while (query.MoveNext(out var uid, out var wall))
        {
            if (now >= wall.End || wall.Hp <= 0f)
                ended.Add(uid);
        }

        foreach (var uid in ended)
            QueueDel(uid);
    }

    private void DeleteOwnedWalls(EntityUid owner)
    {
        var query = EntityQueryEnumerator<DragonRageElectricWallComponent>();
        while (query.MoveNext(out var uid, out var wall))
        {
            if (wall.Caster == owner)
                QueueDel(uid);
        }
    }

    private void OnWallControllerShutdown(Entity<DragonRageElectricWallComponent> ent, ref ComponentShutdown args)
    {
        foreach (var segment in ent.Comp.Segments)
        {
            if (!TerminatingOrDeleted(segment))
                QueueDel(segment);
        }

        ent.Comp.Segments.Clear();
    }

    private void OnWallPreventCollide(Entity<DragonRageElectricWallSegmentComponent> ent, ref PreventCollideEvent args)
    {
        if (ent.Comp.Caster is { } owner && args.OtherEntity == owner)
            args.Cancelled = true;
    }

    private void OnWallStartCollide(Entity<DragonRageElectricWallSegmentComponent> ent, ref StartCollideEvent args)
    {
        if (_net.IsClient)
            return;

        TryWallBounce(ent, args.OtherEntity, touchCostsHp: true);
    }

    private void OnWallAttacked(Entity<DragonRageElectricWallSegmentComponent> ent, ref AttackedEvent args)
    {
        if (_net.IsClient)
            return;

        // A melee hit also throws him; the weapon's own damage already comes through DamageChanged.
        TryWallBounce(ent, args.User, touchCostsHp: false);
    }

    private void OnWallDamaged(Entity<DragonRageElectricWallSegmentComponent> ent, ref DamageChangedEvent args)
    {
        if (_net.IsClient || !args.DamageIncreased || args.DamageDelta is null)
            return;

        if (ent.Comp.Controller is not { } controller
            || !TryComp<DragonRageElectricWallComponent>(controller, out var wall))
        {
            return;
        }

        wall.Hp -= args.DamageDelta.GetTotal().Float();
        Dirty(controller, wall);
        if (wall.Hp <= 0f)
            QueueDel(controller);
    }

    private void TryWallBounce(Entity<DragonRageElectricWallSegmentComponent> ent, EntityUid other, bool touchCostsHp)
    {
        if (ent.Comp.Caster is { } owner && other == owner)
            return;

        if (!HasComp<MobStateComponent>(other) || _mobState.IsDead(other))
            return;

        if (ent.Comp.Controller is not { } controller
            || !TryComp<DragonRageElectricWallComponent>(controller, out var wall))
        {
            return;
        }

        var now = _timing.CurTime;
        if (wall.TouchReady.TryGetValue(other, out var ready) && now < ready)
            return;

        wall.TouchReady[other] = now + WallTouchCooldown;

        var rage = ent.Comp.Caster is { } caster && TryComp<DragonRageComponent>(caster, out var comp)
            ? comp
            : null;
        var shock = rage?.ShieldTouchShock ?? 10f;
        var throwDist = rage?.ShieldThrow ?? 5f;
        var flight = rage?.ShieldThrowFlight ?? TimeSpan.FromSeconds(0.4);
        var hpCost = rage?.ShieldTouchHp ?? 10f;

        if (ent.Comp.Caster is { } user)
            ShockEveryPart(user, other, shock);
        else
            ShockEveryPart(other, other, shock);

        var away = wall.Facing.LengthSquared() > 0.01f
            ? wall.Facing
            : AwayFrom(ent, other);
        _stun.TryKnockdown(other, TimeSpan.FromSeconds(2), refresh: true, autoStand: true, drop: true);
        Launch(other, away, throwDist, flight);
        _audio.PlayPvs(new Robust.Shared.Audio.SoundCollectionSpecifier("sparks"), ent);
        _popup.PopupEntity(Loc.GetString("dragon-rage-shield-hit"), other, other, PopupType.MediumCaution);

        if (touchCostsHp)
        {
            wall.Hp -= hpCost;
            Dirty(controller, wall);
            if (wall.Hp <= 0f)
                QueueDel(controller);
        }
    }

    #endregion

    #region «Мгновенная реакция»

    private void OnInstantReaction(Entity<DragonRageComponent> ent, ref DragonRageInstantReactionActionEvent args)
    {
        if (args.Handled || !CanUseStage4Skill(ent) || HasComp<DragonRageReactionComponent>(ent))
            return;

        args.Handled = true;
        var reaction = EnsureComp<DragonRageReactionComponent>(ent);
        reaction.End = _timing.CurTime + ent.Comp.ReactionDuration;
        reaction.Consumed = false;
        reaction.RecentZaps.Clear();

        var glyph = SpawnAttachedTo(ent.Comp.ReactionGlyph, Transform(ent).Coordinates);
        _transform.SetParent(glyph, ent);
        reaction.Glyph = glyph;
        Dirty(ent, reaction);
        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
        _popup.PopupEntity(Loc.GetString("dragon-rage-reaction-arm"), ent, ent, PopupType.Medium);
    }

    private void UpdateReactions(TimeSpan now)
    {
        var ended = new List<EntityUid>();
        var query = EntityQueryEnumerator<DragonRageReactionComponent>();
        while (query.MoveNext(out var uid, out var reaction))
        {
            if (reaction.Consumed)
                continue;
            if (now >= reaction.End)
                ended.Add(uid);
        }

        foreach (var uid in ended)
            EndReaction(uid, cancelled: true);
    }

    private void EndReaction(EntityUid uid, bool cancelled)
    {
        if (!TryComp<DragonRageReactionComponent>(uid, out var reaction))
            return;

        if (reaction.Glyph is { } glyph && !TerminatingOrDeleted(glyph))
            QueueDel(glyph);

        RemComp<DragonRageReactionComponent>(uid);
    }

    private bool TryGetArmedReaction(EntityUid uid, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DragonRageReactionComponent? reaction)
    {
        if (!TryComp(uid, out reaction) || reaction.Consumed || _timing.CurTime >= reaction.End)
        {
            reaction = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// A projectile or hitscan is about to hurt (or just hurt) this user this tick. DamageChangedEvent
    /// on a living body uses the shooter mob (or the gun) as Origin, so without this mark a bullet
    /// was classified as a melee hit — or a laser was ignored entirely.
    /// </summary>
    private readonly Dictionary<EntityUid, (EntityUid Shooter, GameTick Tick)> _pendingShots = new();

    private void NotePendingShot(EntityUid target, EntityUid shooter)
    {
        _pendingShots[target] = (shooter, _timing.CurTick);
    }

    private bool TryGetPendingShot(EntityUid target, out EntityUid shooter)
    {
        shooter = default;
        if (!_pendingShots.TryGetValue(target, out var pending) || pending.Tick != _timing.CurTick)
            return false;
        shooter = pending.Shooter;
        return true;
    }

    private void OnProjectileHitForReaction(Entity<ProjectileComponent> proj, ref ProjectileHitEvent args)
    {
        if (_net.IsClient || args.Target == default)
            return;
        if (ResolveLivingShooter(args.Shooter, proj.Comp.Weapon ?? proj.Comp.Shooter) is not { } shooter)
            return;
        NotePendingShot(args.Target, shooter);
        TryZapArmed(args.Target, shooter);
    }

    private void OnAfterProjectileHitForReaction(Entity<ProjectileComponent> proj, ref AfterProjectileHitEvent args)
    {
        if (_net.IsClient || args.Target == default)
            return;
        if (ResolveLivingShooter(args.Shooter, proj.Comp.Weapon ?? proj.Comp.Shooter) is not { } shooter)
            return;
        NotePendingShot(args.Target, shooter);
        TryZapArmed(args.Target, shooter);
    }

    private void OnHitscanAttemptForReaction(Entity<HitscanAmmoComponent> hitscan, ref AttemptHitscanRaycastFiredEvent args)
    {
        if (_net.IsClient || args.Data.HitEntity is not { } hit)
            return;
        if (ResolveLivingShooter(args.Data.Shooter, args.Data.Gun) is not { } shooter)
            return;
        NotePendingShot(hit, shooter);
        TryZapArmed(hit, shooter);
    }

    private void OnHitscanFiredForReaction(Entity<HitscanAmmoComponent> hitscan, ref HitscanRaycastFiredEvent args)
    {
        if (_net.IsClient || args.Data.HitEntity is not { } hit)
            return;
        if (ResolveLivingShooter(args.Data.Shooter, args.Data.Gun) is not { } shooter)
            return;
        NotePendingShot(hit, shooter);
        TryZapArmed(hit, shooter);
    }

    private void TryZapArmed(EntityUid target, EntityUid shooter)
    {
        if (!TryGetArmedReaction(target, out var reaction) || !TryComp<DragonRageComponent>(target, out var rage))
            return;
        if (shooter == target)
            return;
        ZapShooter((target, rage), reaction, shooter);
    }

    private void OnReactionDamaged(Entity<DragonRageComponent> ent, ref DamageChangedEvent args)
    {
        if (_net.IsClient || !args.DamageIncreased || args.Origin is not { } origin || origin == ent.Owner)
            return;

        if (!TryGetArmedReaction(ent, out var reaction))
            return;

        // A real bullet's Origin is the shooter; a laser's Origin is the gun. Never treat those as melee.
        if (TryResolveShotShooter(ent, origin, out var shooter))
        {
            ZapShooter(ent, reaction, shooter);
            return;
        }

        var attacker = origin;
        if (!HasComp<MobStateComponent>(attacker))
            return;

        StartMeleeCinematic(ent, reaction, attacker);
    }

    private void TryReactionOnProjectile(Entity<DragonRageComponent> ent, ref ProjectileReflectAttemptEvent args)
    {
        // Still zap if the event is already cancelled — a held dodge blinks him away, but the shooter
        // must still take the bolt, be disarmed and fall.
        if (_net.IsClient || !TryGetArmedReaction(ent, out var reaction))
            return;

        if (!TryComp<ProjectileComponent>(args.ProjUid, out var projectile))
            return;

        if (ResolveLivingShooter(projectile.Shooter, projectile.Weapon) is not { } shooter || shooter == ent.Owner)
            return;

        NotePendingShot(ent, shooter);
        ZapShooter(ent, reaction, shooter);
    }

    private void TryReactionOnHitscan(Entity<DragonRageComponent> ent, ref HitScanReflectAttemptEvent args)
    {
        if (_net.IsClient || !TryGetArmedReaction(ent, out var reaction))
            return;

        if (ResolveLivingShooter(args.Shooter, args.SourceItem) is not { } shooter || shooter == ent.Owner)
            return;

        NotePendingShot(ent, shooter);
        ZapShooter(ent, reaction, shooter);
    }

    private bool TryResolveShotShooter(EntityUid target, EntityUid origin, out EntityUid shooter)
    {
        if (TryGetPendingShot(target, out shooter))
            return true;
        if (IsShotOrigin(origin, out shooter))
            return true;
        shooter = default;
        return false;
    }

    private bool IsShotOrigin(EntityUid origin, out EntityUid shooter)
    {
        shooter = default;
        if (TryComp<ProjectileComponent>(origin, out var projectile))
            return (ResolveLivingShooter(projectile.Shooter, projectile.Weapon ?? origin) is { } s) && (shooter = s) != default;

        if (HasComp<GunComponent>(origin))
            return (ResolveLivingShooter(null, origin) is { } wielder) && (shooter = wielder) != default;

        return false;
    }

    private EntityUid? ResolveLivingShooter(EntityUid? candidate, EntityUid? weapon)
    {
        if (IsLivingMob(candidate))
            return candidate;

        var item = weapon ?? candidate;
        if (item is not { } uid || TerminatingOrDeleted(uid))
            return null;
        if (IsLivingMob(uid))
            return uid;
        if (_container.TryGetContainingContainer((uid, null, null), out var container) && IsLivingMob(container.Owner))
            return container.Owner;
        var parent = Transform(uid).ParentUid;
        return IsLivingMob(parent) ? parent : null;
    }

    private bool IsLivingMob(EntityUid? uid)
        => uid is { } id && !TerminatingOrDeleted(id) && HasComp<MobStateComponent>(id) && _mobState.IsAlive(id);

    private void ZapShooter(Entity<DragonRageComponent> ent, DragonRageReactionComponent reaction, EntityUid shooter)
    {
        if (ResolveLivingShooter(shooter, null) is { } living)
            shooter = living;

        if (TerminatingOrDeleted(shooter) || !_mobState.IsAlive(shooter))
            return;

        var now = _timing.CurTime;
        if (reaction.RecentZaps.TryGetValue(shooter, out var until) && now < until)
            return;

        var from = _transform.GetMapCoordinates(ent);
        var to = _transform.GetMapCoordinates(shooter);
        if (from.MapId != to.MapId || (to.Position - from.Position).Length() > 20f)
            return;

        reaction.RecentZaps[shooter] = now + ShotZapCooldown;
        SpawnReactionZap(ent, from, to, shooter);
        ShockEveryPart(ent, shooter, ent.Comp.ReactionShotShock);
        _stun.TryKnockdown(shooter, TimeSpan.FromSeconds(2), refresh: true, autoStand: true, drop: true);
        DropHeld(shooter);
        _audio.PlayPvs(ent.Comp.DashSound, shooter);
        _audio.PlayPvs(ent.Comp.CrackleSound, shooter);
        _popup.PopupEntity(Loc.GetString("dragon-rage-reaction-shot"), shooter, shooter, PopupType.MediumCaution);
        // The shot does not spend the counter.
    }

    private void DropHeld(EntityUid uid)
    {
        var held = _hands.EnumerateHeld(uid).ToList();
        foreach (var item in held)
            _hands.TryDrop(uid, item, checkActionBlocker: false);
    }

    private void StartMeleeCinematic(Entity<DragonRageComponent> ent, DragonRageReactionComponent reaction, EntityUid attacker)
    {
        if (HasComp<DragonRageReactionCinematicComponent>(ent) || TerminatingOrDeleted(attacker))
            return;

        reaction.Consumed = true;
        Dirty(ent, reaction);
        if (reaction.Glyph is { } glyph && !TerminatingOrDeleted(glyph))
            QueueDel(glyph);
        reaction.Glyph = null;

        var from = _transform.GetWorldPosition(ent);
        var map = Transform(ent).MapID;
        var away = AwayFrom(ent, attacker);
        _stun.TryUpdateStunDuration(attacker, ent.Comp.ReactionStun);
        Launch(attacker, away, ent.Comp.ReactionMeleeThrow, TimeSpan.FromSeconds(0.2));

        SpawnSilhouette(ent, new MapCoordinates(from, map), ent.Comp.BlinkEffect);
        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        var vanished = EnsureComp<DragonRageVanishedComponent>(ent);
        var cine = EnsureComp<DragonRageReactionCinematicComponent>(ent);
        cine.Target = attacker;
        cine.Caster = ent;
        cine.Start = _timing.CurTime;
        cine.End = _timing.CurTime + ent.Comp.ReactionCinematic;
        cine.NextGhost = _timing.CurTime;
        cine.Center = _transform.GetWorldPosition(attacker);
        cine.Map = map;
        cine.Struck = false;
        cine.LaunchDirection = away;
        cine.SlowApplied = true;
        Slow(attacker, ent, ent.Comp.LightningSpeedFactor);
        Slow(ent, ent, ent.Comp.LightningSpeedFactor);
        if (TryComp<PhysicsComponent>(ent, out var physics))
        {
            cine.WasCollidable = physics.CanCollide;
            _physics.SetLinearVelocity(ent, Vector2.Zero, body: physics);
            _physics.SetCanCollide(ent, false, body: physics);
        }

        _blocker.UpdateCanMove(ent);
        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
    }

    private void UpdateCinematics(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageReactionCinematicComponent, DragonRageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var cine, out var rage, out var xform))
        {
            if (TerminatingOrDeleted(cine.Target) || cine.Map != xform.MapID)
            {
                EndCinematic((uid, cine), struck: false);
                continue;
            }

            cine.Center = _transform.GetWorldPosition(cine.Target);
            var t = (float) Math.Clamp((now - cine.Start).TotalSeconds / Math.Max(0.05, cine.End.TotalSeconds - cine.Start.TotalSeconds), 0, 1);

            // Longer afterimage-orbit, then a longer energy-stream phase, spinning faster than before.
            if (now >= cine.NextGhost && t < 0.95f)
            {
                cine.NextGhost = now + TimeSpan.FromSeconds(0.02);
                var angle = MathF.Tau * (t * 14.0f);
                var radius = 1.15f;
                var pos = cine.Center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                var tangent = angle + MathF.PI / 2f;
                if (t < 0.55f)
                {
                    var proto = t < 0.32f ? "DragonRageAfterimage" : "DragonRageSilhouette";
                    var ghost = SpawnSilhouette(uid, new MapCoordinates(pos, cine.Map), proto, reverse: t >= 0.32f);
                    if (t >= 0.28f && TryComp<TimedDespawnComponent>(ghost, out var despawn))
                    {
                        despawn.Lifetime = 0.22f;
                        if (TryComp<DragonRageSilhouetteComponent>(ghost, out var sil))
                        {
                            sil.Lifetime = 0.22f;
                            sil.Alpha = Math.Clamp(0.75f - t * 0.6f, 0.2f, 0.7f);
                            Dirty(ghost, sil);
                        }
                    }
                }

                if (t >= 0.28f)
                {
                    var stream = Spawn(rage.ReactionStream, new MapCoordinates(pos, cine.Map));
                    _transform.SetWorldRotation(stream, new Angle(tangent));
                    SpawnBolt(cine.Map, pos, cine.Center, 0.2f, 1, 0.12f);
                }
            }

            if (t < 1f && now < cine.End)
                continue;

            if (!cine.Struck)
                StrikeFromReaction((uid, rage), cine);

            EndCinematic((uid, cine), struck: true);
        }
    }

    private void StrikeFromReaction(Entity<DragonRageComponent> ent, DragonRageReactionCinematicComponent cine)
    {
        cine.Struck = true;
        var target = cine.Target;
        if (TerminatingOrDeleted(target) || !_mobState.IsAlive(target))
            return;

        var map = cine.Map;
        var center = _transform.GetWorldPosition(target);
        // Appear directly in front of the victim's face. The opening blow came from them toward him, so
        // that line is the face we stand in front of (world rotation after the 1-tile throw is unreliable).
        var facing = cine.LaunchDirection.LengthSquared() > 0.01f
            ? -Vector2.Normalize(cine.LaunchDirection)
            : _transform.GetWorldRotation(target).ToWorldVec();
        if (facing.LengthSquared() < 0.01f)
            facing = -AwayFrom(ent, target);
        facing = Vector2.Normalize(facing);
        var front = center + facing * 0.8f;
        _transform.SetWorldPosition(ent, front);
        _transform.AttachToGridOrMap(ent);
        Spawn(ent.Comp.OverloadReappear, new MapCoordinates(front, map));
        Spawn(ent.Comp.BlinkArrivalEffect, new MapCoordinates(front, map));
        SpawnBolt(map, front, center, 0.8f, 5, 0.35f);
        for (var i = 0; i < 10; i++)
        {
            var mote = Spawn(ent.Comp.ReactionParticle, new MapCoordinates(center + _random.NextVector2(0.2f, 1.15f), map));
            _transform.SetWorldRotation(mote, _random.NextAngle());
        }

        Shock(ent, target, ent.Comp.ReactionHeadDamage, Content.Shared._Shitmed.Targeting.TargetBodyPart.Head);
        _stun.TryKnockdown(target, ent.Comp.ReactionKnockdown, refresh: true, autoStand: false, drop: true, force: true);
        _standing.Down(target, playSound: false, dropHeldItems: true, force: true);
        // Slow-mo lasts until the blow. Clear it before the launch so a leftover FlightScaled flag
        // cannot compress the 8-tile throw into a single tick.
        if (cine.SlowApplied)
        {
            ClearReactionSlow(cine.Caster, target);
            ClearReactionSlow(cine.Caster, ent);
            cine.SlowApplied = false;
        }
        Launch(target, -facing, ent.Comp.ReactionLaunch, ent.Comp.ReactionLaunchFlight);
        _audio.PlayPvs(ent.Comp.DashSound, target);
        _popup.PopupEntity(Loc.GetString("dragon-rage-reaction-strike",
            ("user", Content.Shared.IdentityManagement.Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
        _popup.PopupEntity(Loc.GetString("dragon-rage-reaction-strike-self",
            ("target", Content.Shared.IdentityManagement.Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
    }

    private void EndCinematic(Entity<DragonRageReactionCinematicComponent> ent, bool struck)
    {
        if (TryComp<PhysicsComponent>(ent, out var physics))
            _physics.SetCanCollide(ent, ent.Comp.WasCollidable, body: physics);

        if (ent.Comp.SlowApplied)
        {
            ClearReactionSlow(ent.Comp.Caster, ent.Comp.Target);
            ClearReactionSlow(ent.Comp.Caster, ent);
        }
        RemComp<DragonRageVanishedComponent>(ent);
        RemCompDeferred<DragonRageReactionCinematicComponent>(ent);
        EndReaction(ent, cancelled: false);
        _blocker.UpdateCanMove(ent);
    }

    private void ClearReactionSlow(EntityUid caster, EntityUid target)
    {
        if (TerminatingOrDeleted(target) || !TryComp<DragonRageSlowedComponent>(target, out var slowed))
            return;
        if (slowed.Source != caster)
            return;
        // A running Lightning Speed field still owns this slow.
        if (TryComp<DragonRageLightningSpeedComponent>(caster, out _))
            return;
        RemComp<DragonRageSlowedComponent>(target);
    }

    #endregion
}
