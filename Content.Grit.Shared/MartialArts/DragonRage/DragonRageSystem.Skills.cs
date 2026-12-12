// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Shared._Shitmed.DoAfter;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;
using Robust.Shared.Spawners;

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>
/// «Драконий раж», stage 2: «Молниеносный рывок», «Перегрузка», «Молниеносная скорость»; visible flights; silhouettes.
/// All the effects are server-side; the actions are not predicted.
/// </summary>
public sealed partial class DragonRageSystem
{
    /// <summary>How far from walls a flight / dash stops.</summary>
    private const float Clearance = 0.35f;

    private static readonly TimeSpan SlowScanInterval = TimeSpan.FromSeconds(0.1);
    private static readonly TimeSpan ShockArcInterval = TimeSpan.FromSeconds(0.35);

    private void InitializeSkills()
    {
        SubscribeLocalEvent<DragonRageComponent, DragonRageDashActionEvent>(OnDash);
        SubscribeLocalEvent<DragonRageComponent, DragonRageOverloadActionEvent>(OnOverload);
        SubscribeLocalEvent<DragonRageComponent, DragonRageLightningSpeedActionEvent>(OnLightningSpeed);

        SubscribeLocalEvent<DragonRageOverloadComponent, UpdateCanMoveEvent>(OnOverloadCanMove);
        SubscribeLocalEvent<DragonRageOverloadComponent, AttackAttemptEvent>(OnOverloadAttack);
        SubscribeLocalEvent<DragonRageOverloadComponent, InteractionAttemptEvent>(OnOverloadInteract);
        SubscribeLocalEvent<DragonRageOverloadComponent, BeforeDamageChangedEvent>(OnOverloadDamage);
        SubscribeLocalEvent<DragonRageOverloadComponent, ComponentShutdown>(OnOverloadShutdown);

        SubscribeLocalEvent<DragonRageSlowedComponent, RefreshMovementSpeedModifiersEvent>(OnSlowedSpeed);
        SubscribeLocalEvent<DragonRageSlowedComponent, GetMeleeAttackRateEvent>(OnSlowedAttackRate);
        SubscribeLocalEvent<DragonRageSlowedComponent, CombatGetWindupMultiplierEvent>(OnSlowedWindup);
        SubscribeLocalEvent<DragonRageSlowedComponent, GetDoAfterDelayMultiplierEvent>(OnSlowedDoAfter);
        SubscribeLocalEvent<DragonRageSlowedComponent, ComponentShutdown>(OnSlowedShutdown);
        SubscribeLocalEvent<DragonRageLightningSpeedComponent, ComponentShutdown>(OnLightningSpeedShutdown);

        InitializeStage4();
    }

    #region Actions on / off

    private void AddSkills(Entity<DragonRageComponent> ent)
    {
        _actions.AddAction(ent, ref ent.Comp.DashActionEntity, ent.Comp.DashAction);
        _actions.AddAction(ent, ref ent.Comp.OverloadActionEntity, ent.Comp.OverloadAction);
        _actions.AddAction(ent, ref ent.Comp.LightningSpeedActionEntity, ent.Comp.LightningSpeedAction);
        AddStage4Skills(ent);
    }

    private void RemoveSkills(Entity<DragonRageComponent> ent)
    {
        RemoveSkillAction(ref ent.Comp.DashActionEntity);
        RemoveSkillAction(ref ent.Comp.OverloadActionEntity);
        RemoveSkillAction(ref ent.Comp.LightningSpeedActionEntity);

        if (TryComp<DragonRageOverloadComponent>(ent, out var overload))
            EndOverload((ent, overload));

        if (HasComp<DragonRageLightningSpeedComponent>(ent))
            EndLightningSpeed(ent);

        RemoveStage4Skills(ent);
    }

    private void RemoveSkillAction(ref EntityUid? action)
    {
        if (action is not { } uid)
            return;

        _actions.RemoveAction(uid);
        if (!TerminatingOrDeleted(uid))
            QueueDel(uid);
        action = null;
    }

    private bool CanUseSkill(Entity<DragonRageComponent> ent)
    {
        return ent.Comp.Active
               && _net.IsServer
               && _mobState.IsAlive(ent)
               && !HasComp<DragonRageOverloadComponent>(ent)
               && !HasComp<Content.Shared.Stunnable.StunnedComponent>(ent)
               && !HasComp<DragonRageVanishedComponent>(ent)
               && !HasComp<DragonRageDashGraspCinematicComponent>(ent)
               && !HasComp<DragonRageBarrageCinematicComponent>(ent)
               && !HasComp<DragonRageFinisherCinematicComponent>(ent);
    }

    #endregion

    #region Shared helpers: flights, spin, silhouettes

    /// <summary>Aim toward the mouse (rotator goal), else his facing, else <paramref name="fallback"/>.</summary>
    private Vector2 AimDirection(EntityUid uid, Vector2 fallback, Vector2? aimOverride = null)
    {
        if (aimOverride is { } forced && forced.LengthSquared() > 0.0001f)
            return Vector2.Normalize(forced);

        if (TryComp<Content.Shared.MouseRotator.MouseRotatorComponent>(uid, out var rotator)
            && rotator.GoalRotation is { } goal)
        {
            var towards = goal.ToWorldVec();
            if (towards.LengthSquared() > 0.0001f)
                return Vector2.Normalize(towards);
        }

        var facing = _transform.GetWorldRotation(uid).ToWorldVec();
        if (facing.LengthSquared() > 0.0001f)
            return Vector2.Normalize(facing);

        return fallback.LengthSquared() > 0.0001f ? Vector2.Normalize(fallback) : Vector2.UnitX;
    }

    /// <summary>Holds <paramref name="victim"/> in front of <paramref name="user"/> along <paramref name="aim"/>.</summary>
    private void HoldInFront(EntityUid user, EntityUid victim, Vector2 aim, float distance)
    {
        var pos = _transform.GetWorldPosition(user);
        if (aim.LengthSquared() < 0.0001f)
            aim = Vector2.UnitX;
        aim = Vector2.Normalize(aim);
        _transform.SetWorldRotation(user, aim.ToWorldAngle());
        _transform.SetWorldPosition(victim, pos + aim * distance);
        _transform.AttachToGridOrMap(victim);
        _transform.SetWorldRotation(victim, aim.ToWorldAngle());
    }

    /// <summary>The direction from <paramref name="user"/> to <paramref name="target"/> (his facing if they overlap).</summary>
    private Vector2 AwayFrom(EntityUid user, EntityUid target)
    {
        var direction = _transform.GetWorldPosition(target) - _transform.GetWorldPosition(user);
        if (direction.LengthSquared() < 0.0001f)
            direction = _transform.GetWorldRotation(user).ToWorldVec();

        return Vector2.Normalize(direction);
    }

    /// <summary>How far <paramref name="uid"/> can travel along <paramref name="direction"/> before hitting something it collides with.</summary>
    private float FreeDistance(EntityUid uid, Vector2 from, MapId map, Vector2 direction, float distance, int? maskOverride = null)
    {
        var mask = maskOverride ?? 0;
        if (maskOverride == null && TryComp<FixturesComponent>(uid, out var fixtures))
        {
            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (fixture.Hard)
                    mask |= fixture.CollisionMask;
            }
        }

        if (mask == 0)
            return distance;

        var allowed = distance;
        var ray = new CollisionRay(from, direction, mask);
        foreach (var hit in _physics.IntersectRay(map, ray, distance + Clearance, uid, false))
        {
            // People don't stop a flight or a dash (they are flown past / dashed through), walls and tables do.
            if (HasComp<MobStateComponent>(hit.HitEntity))
                continue;
            allowed = MathF.Min(allowed, MathF.Max(0f, hit.Distance - Clearance));
        }

        return allowed;
    }

    /// <summary>
    /// A visible flight: <paramref name="target"/> is carried <paramref name="distance"/> tiles along
    /// <paramref name="direction"/> over <paramref name="duration"/> (stops short of walls), not teleported.
    /// </summary>
    public void Launch(EntityUid target, Vector2 direction, float distance, TimeSpan duration)
    {
        if (_net.IsClient || distance <= 0.01f || direction.LengthSquared() < 0.0001f)
            return;

        var xform = Transform(target);
        if (xform.Anchored || xform.MapID == MapId.Nullspace)
            return;

        direction = Vector2.Normalize(direction);
        var from = _transform.GetWorldPosition(xform);
        var allowed = FreeDistance(target, from, xform.MapID, direction, distance);
        if (allowed < 0.01f)
            return;

        StopPull(target);
        // A new flight is created at its own duration. Don't let a previous scaled flight's flag
        // shrink this one when the slow is later cleared (e.g. after the melee-counter strike).
        if (TryComp<DragonRageSlowedComponent>(target, out var slowed) && slowed.FlightScaled)
            slowed.FlightScaled = false;
        var flight = EnsureComp<DragonRageFlightComponent>(target);
        flight.From = from;
        flight.To = from + direction * allowed;
        flight.Map = xform.MapID;
        flight.Start = _timing.CurTime;
        flight.End = _timing.CurTime + (duration > TimeSpan.Zero ? duration : TimeSpan.FromSeconds(0.3)) * (allowed / distance);
    }

    private void UpdateFlights(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageFlightComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var flight, out var xform))
        {
            if (xform.MapID != flight.Map)
            {
                RemCompDeferred<DragonRageFlightComponent>(uid);
                continue;
            }

            var length = (flight.End - flight.Start).TotalSeconds;
            var t = length <= 0 ? 1f : (float) Math.Clamp((now - flight.Start).TotalSeconds / length, 0, 1);
            // Fast at first, slowing down at the end.
            var eased = 1f - (1f - t) * (1f - t);
            _transform.SetWorldPosition((uid, xform), Vector2.Lerp(flight.From, flight.To, eased));
            if (TryComp<PhysicsComponent>(uid, out var physics))
                _physics.SetLinearVelocity(uid, Vector2.Zero, body: physics);

            if (t >= 1f)
                RemCompDeferred<DragonRageFlightComponent>(uid);
        }
    }

    public bool IsFlying(EntityUid uid)
    {
        return HasComp<DragonRageFlightComponent>(uid);
    }

    private void SetSpin(EntityUid target, TimeSpan duration, float speed, Angle pose)
    {
        var spin = EnsureComp<DragonRageSpinComponent>(target);
        spin.Start = _timing.CurTime;
        spin.End = _timing.CurTime + duration;
        spin.Speed = speed;
        spin.Pose = pose;
        Dirty(target, spin);
    }

    /// <summary>
    /// His electric silhouette at <paramref name="coords"/>: the client copies his sprite and paints it blue. It is
    /// turned exactly like him, so it faces where he faces for every viewer (the sprite picks its direction from the
    /// world rotation plus the viewer's eye, like his own sprite does).
    /// </summary>
    private EntityUid SpawnSilhouette(EntityUid source, MapCoordinates coords, EntProtoId proto, bool reverse = false)
    {
        var silhouette = Spawn(proto, coords);
        _transform.SetWorldRotation(silhouette, _transform.GetWorldRotation(source));
        var comp = EnsureComp<DragonRageSilhouetteComponent>(silhouette);
        comp.Source = source;
        comp.Spawned = _timing.CurTime;
        comp.Reverse = reverse;
        if (TryComp<TimedDespawnComponent>(silhouette, out var despawn))
            comp.Lifetime = despawn.Lifetime;
        Dirty(silhouette, comp);
        return silhouette;
    }

    /// <summary>
    /// A lightning bolt between two points on a map (drawn by the client), with the light of its entity.
    /// Server-only: a predicted client spawn would never be networked, so nearby players would see
    /// no bolt. Attached to the grid so it is not left in nullspace. <see cref="DragonRageBoltComponent.Spawned"/>
    /// is a time-offset field so the overlay does not treat the bolt as already expired on clients.
    /// </summary>
    public EntityUid SpawnBolt(MapId map, Vector2 from, Vector2 to, float width = 0.5f, int branches = 3,
        float lifetime = 0.35f, EntProtoId? proto = null)
    {
        if (_net.IsClient)
            return EntityUid.Invalid;

        var bolt = Spawn(proto ?? "DragonRageBolt", new MapCoordinates((from + to) / 2f, map));
        _transform.AttachToGridOrMap(bolt);
        var comp = EnsureComp<DragonRageBoltComponent>(bolt);
        comp.From = from;
        comp.To = to;
        comp.Width = width;
        comp.Branches = branches;
        comp.Lifetime = lifetime;
        comp.Spawned = _timing.CurTime;
        comp.Seed = _random.Next();
        if (TryComp<TimedDespawnComponent>(bolt, out var despawn))
            despawn.Lifetime = lifetime + 0.15f;
        Dirty(bolt, comp);
        return bolt;
    }

    /// <summary>
    /// Skill shocks. Unarmed/combo already pierce through <see cref="CombatMeleeDamageEvent"/>.
    /// The finisher (and any caller that passes <paramref name="pierceArmor"/>) must also fully
    /// ignore armour coefficients, same as his fists: <see cref="DragonRageComponent.ArmorPenetration"/>
    /// plus <c>ignoreResistances</c>.
    /// </summary>
    private void Shock(EntityUid user, EntityUid target, float amount, TargetBodyPart part, bool pierceArmor = false)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict.Add("Shock", amount);
        if (pierceArmor && TryComp<DragonRageComponent>(user, out var rage))
            damage.ArmorPenetration = rage.ArmorPenetration;
        _damageable.TryChangeDamage(target, damage, origin: user, targetPart: part, canMiss: false,
            ignoreResistances: pierceArmor);
    }

    private void Crackle(Entity<DragonRageComponent> ent, MapCoordinates where, bool sound)
    {
        var spark = Spawn(ent.Comp.OverloadCrackle, where);
        _transform.SetWorldRotation(spark, _random.NextAngle());
        if (sound)
            _audio.PlayPvs(ent.Comp.CrackleSound, spark);
    }

    #endregion

    #region «Молниеносный рывок»

    private void OnDash(Entity<DragonRageComponent> ent, ref DragonRageDashActionEvent args)
    {
        if (args.Handled || !CanUseSkill(ent))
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

        // Walls stop the dash; people don't.
        var distance = FreeDistance(ent, from, xform.MapID, direction, ent.Comp.DashDistance,
            (int) CollisionGroup.Impassable);

        // Don't end inside someone: step back until the spot is clear.
        var to = from + direction * distance;
        while (distance > 0.25f && HasOtherMob(ent, new MapCoordinates(to, xform.MapID)))
        {
            distance -= 0.25f;
            to = from + direction * distance;
        }

        args.Handled = true;

        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        // Everyone along the line (and a bit past the end, where he lands).
        var victims = new List<EntityUid>();
        var length = (to - from).Length();
        var mid = (from + to) / 2f;
        foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(new MapCoordinates(mid, xform.MapID),
                     length / 2f + ent.Comp.DashWidth + 0.5f))
        {
            if (other.Owner == ent.Owner || !_mobState.IsAlive(other))
                continue;

            var pos = _transform.GetWorldPosition(other);
            if (DistanceToSegment(pos, from, to) <= ent.Comp.DashWidth)
                victims.Add(other);
        }

        // The silhouette stays where he started; a beam of lightning along the line, embers falling off it,
        // a big bolt over it and a bolt into everyone it hit.
        var map = xform.MapID;
        SpawnSilhouette(ent, new MapCoordinates(from, map), ent.Comp.BlinkEffect);
        var angle = (to - from).ToWorldAngle() - Angle.FromDegrees(90);
        var steps = Math.Max(1, (int) MathF.Ceiling(length / 0.5f));
        for (var i = 0; i <= steps; i++)
        {
            var point = Vector2.Lerp(from, to, i / (float) steps);
            var beam = Spawn(ent.Comp.DashBeamEffect, new MapCoordinates(point, map));
            _transform.SetWorldRotation(beam, angle);
            if (i % 2 == 0)
                Spawn(ent.Comp.DashTrailEffect, new MapCoordinates(point + _random.NextVector2(0.3f), map));
        }

        SpawnBolt(map, from, to, 0.9f, 6, 0.45f);
        SpawnBolt(map, from, to, 0.45f, 3, 0.3f);
        Spawn(ent.Comp.BlinkArrivalEffect, new MapCoordinates(to, map));

        _transform.SetWorldPosition((ent, xform), to);
        _transform.AttachToGridOrMap(ent, xform);
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, ent);

        foreach (var victim in victims)
        {
            var pos = _transform.GetWorldPosition(victim);
            var t = Math.Clamp(Vector2.Dot(pos - from, to - from) / MathF.Max(0.0001f, (to - from).LengthSquared()), 0f, 1f);
            SpawnBolt(map, Vector2.Lerp(from, to, t), pos, 0.4f, 2, 0.35f);
            DashHit(ent, victim);
        }

        if (victims.Count > 0)
            PrimeVariation(ent, DragonRageVariationKind.DashGrasp, victims[0], victims);
    }

    private void DashHit(Entity<DragonRageComponent> ent, EntityUid victim)
    {
        // A raised guard facing him: the guard is knocked down, a short stun and both arms burn.
        if (TryComp<CombatBlockComponent>(victim, out var block)
            && block.Blocking
            && _block.IsInFrontArc(victim, ent, block.ArcDegrees))
        {
            _block.StopBlock(victim, block);
            _stun.TryUpdateStunDuration(victim, ent.Comp.DashBlockedStun);
            Shock(ent, victim, ent.Comp.DashBlockedArmDamage, TargetBodyPart.LeftArm);
            Shock(ent, victim, ent.Comp.DashBlockedArmDamage, TargetBodyPart.RightArm);
            Spawn(ent.Comp.DashHitEffect, _transform.GetMapCoordinates(victim));
            var blockedArc = Spawn(ent.Comp.OverloadArc, _transform.GetMapCoordinates(victim));
            _transform.SetWorldRotation(blockedArc, _random.NextAngle());
            _popup.PopupEntity(Loc.GetString("dragon-rage-dash-blocked"), victim, victim, PopupType.MediumCaution);
            return;
        }

        Shock(ent, victim, ent.Comp.DashChestDamage, TargetBodyPart.Chest);
        _stun.TryUpdateStunDuration(victim, ent.Comp.DashStun);
        _jitter.DoJitter(victim, ent.Comp.DashStun, true, 12f, 8f);

        Spawn(ent.Comp.DashHitEffect, _transform.GetMapCoordinates(victim));
        var shocked = EnsureComp<DragonRageShockedComponent>(victim);
        shocked.End = _timing.CurTime + ent.Comp.DashStun;
        shocked.NextArc = _timing.CurTime;
        Dirty(victim, shocked);
        _popup.PopupEntity(Loc.GetString("dragon-rage-dash-hit"), victim, victim, PopupType.MediumCaution);
    }

    public static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        if (lengthSquared < 0.0001f)
            return (point - a).Length();

        var t = Math.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
        return (point - (a + ab * t)).Length();
    }

    private void UpdateShocked(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageShockedComponent>();
        while (query.MoveNext(out var uid, out var shocked))
        {
            if (now >= shocked.End)
            {
                RemCompDeferred<DragonRageShockedComponent>(uid);
                continue;
            }

            if (now < shocked.NextArc)
                continue;

            shocked.NextArc = now + ShockArcInterval;
            var arc = SpawnAttachedTo("DragonRageArcSmall", Transform(uid).Coordinates);
            _transform.SetLocalRotation(arc, _random.NextAngle());
            if (_random.Prob(0.35f))
                _audio.PlayPvs(new SoundCollectionSpecifier("sparks", AudioParams.Default.WithVolume(-9f).WithVariation(0.25f)), uid);
        }
    }

    #endregion

    #region «Перегрузка»

    private void OnOverload(Entity<DragonRageComponent> ent, ref DragonRageOverloadActionEvent args)
    {
        if (args.Handled || !CanUseSkill(ent))
            return;

        args.Handled = true;
        var now = _timing.CurTime;
        var center = _transform.GetMapCoordinates(ent);
        TryLockRageOverload(ent);

        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        SpawnSilhouette(ent, center, ent.Comp.BlinkEffect);

        var overload = EnsureComp<DragonRageOverloadComponent>(ent);
        overload.End = now + ent.Comp.OverloadDuration;
        overload.Center = center;
        overload.NextDamage = now;
        overload.NextToss = now + ent.Comp.OverloadTossInterval;
        overload.NextArc = now;
        overload.NextCrackle = now;
        overload.Radius = ent.Comp.OverloadRadius;
        overload.Caught.Clear();
        overload.Field = Spawn(ent.Comp.OverloadField, center);

        // Gone: invisible (client), intangible, can't act and can't be hurt.
        if (TryComp<PhysicsComponent>(ent, out var physics))
        {
            overload.WasCollidable = physics.CanCollide;
            _physics.SetLinearVelocity(ent, Vector2.Zero, body: physics);
            _physics.SetCanCollide(ent, false, body: physics);
        }

        Dirty(ent, overload);
        _blocker.UpdateCanMove(ent);
        Spawn(ent.Comp.OverloadReappear, center);
        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
        _audio.PlayPvs(ent.Comp.DashSound, ent);
    }

    private void UpdateOverloads(TimeSpan now)
    {
        var ended = new List<(EntityUid, DragonRageOverloadComponent, DragonRageComponent)>();
        var query = EntityQueryEnumerator<DragonRageOverloadComponent, DragonRageComponent>();
        while (query.MoveNext(out var uid, out var overload, out var rage))
        {
            if (now >= overload.End)
            {
                ended.Add((uid, overload, rage));
                continue;
            }

            var radius = rage.OverloadRadius;
            var inside = new List<EntityUid>();
            foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(overload.Center, radius))
            {
                if (other.Owner != uid && !_mobState.IsDead(other))
                    inside.Add(other);
            }

            // Every part of everyone inside is shocked; they fall.
            if (now >= overload.NextDamage)
            {
                overload.NextDamage = now + rage.OverloadDamageInterval;
                foreach (var victim in inside)
                {
                    overload.Caught.Add(victim);
                    ShockEveryPart(uid, victim, rage.OverloadPartDamage);
                    _stun.TryKnockdown(victim, rage.OverloadDamageInterval + TimeSpan.FromSeconds(0.5),
                        refresh: true, autoStand: true, drop: true);
                    _jitter.DoJitter(victim, rage.OverloadDamageInterval, true, 10f, 8f);
                }
            }

            // The fallen are thrown about inside the bubble, in all sorts of poses.
            if (now >= overload.NextToss)
            {
                overload.NextToss = now + rage.OverloadTossInterval;
                foreach (var victim in inside)
                {
                    if (!_standing.IsDown(victim))
                        continue;

                    overload.Caught.Add(victim);
                    TossInside((uid, rage), victim, overload.Center, radius - 0.5f, overload.End - now);
                }
            }

            // No bubble: the space itself is full of chaotic discharges. The client draws dozens of arcs every
            // frame; here go the big sprite arcs with light, and bolts into whoever is inside.
            if (now >= overload.NextArc)
            {
                overload.NextArc = now + TimeSpan.FromSeconds(0.06);
                for (var i = 0; i < 2; i++)
                {
                    var point = overload.Center.Offset(_random.NextAngle().ToVec() * MathF.Sqrt(_random.NextFloat()) * radius);
                    var arc = Spawn(rage.OverloadArc, point);
                    _transform.SetWorldRotation(arc, _random.NextAngle());
                }

                if (inside.Count > 0 && _random.Prob(0.5f))
                {
                    var victim = _random.Pick(inside);
                    var from = overload.Center.Position + _random.NextAngle().ToVec() * _random.NextFloat(0.5f, radius);
                    SpawnBolt(overload.Center.MapId, from, _transform.GetWorldPosition(victim), 0.5f, 3, 0.2f);
                }
            }

            if (now >= overload.NextCrackle)
            {
                overload.NextCrackle = now + rage.OverloadCrackleInterval;
                var point = overload.Center.Offset(_random.NextAngle().ToVec() * MathF.Sqrt(_random.NextFloat()) * radius);
                Crackle((uid, rage), point, _random.Prob(0.3f));
            }
        }

        foreach (var (uid, overload, rage) in ended)
            EndOverload((uid, overload), rage);
    }

    private void ShockEveryPart(EntityUid user, EntityUid victim, float amount, bool pierceArmor = false)
    {
        var parts = _body.GetBodyChildren(victim).ToList();
        if (parts.Count == 0)
        {
            Shock(user, victim, amount, TargetBodyPart.Chest, pierceArmor);
            return;
        }

        foreach (var (part, _) in parts)
            Shock(user, victim, amount, _body.GetTargetBodyPart(part), pierceArmor);
    }

    /// <summary>A random free tile inside the field, not through a wall from the centre.</summary>
    private void TossInside(Entity<DragonRageComponent> caster, EntityUid victim, MapCoordinates center, float radius, TimeSpan remaining)
    {
        var xform = Transform(victim);
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var offset = _random.NextAngle().ToVec() * MathF.Sqrt(_random.NextFloat()) * MathF.Max(0.5f, radius);
            var target = center.Offset(offset);
            var coords = _transform.ToCoordinates(gridUid, target);
            var indices = _map.TileIndicesFor(gridUid, grid, coords);
            if (!IsFreeTile(gridUid, grid, indices))
                continue;

            if (!_interaction.InRangeUnobstructed(center, target, radius + 1f, CollisionGroup.Impassable,
                    e => e == caster.Owner || HasComp<MobStateComponent>(e)))
            {
                continue;
            }

            // A flash where he was and where he lands: so fast he is hardly seen in between.
            Crackle(caster, _transform.GetMapCoordinates(victim, xform), false);
            RemCompDeferred<DragonRageFlightComponent>(victim);
            _transform.SetWorldPosition((victim, xform), target.Position);
            Crackle(caster, target, false);
            SetSpin(victim, remaining, 0f, _random.NextAngle());
            return;
        }
    }

    private void EndOverload(Entity<DragonRageOverloadComponent> ent, DragonRageComponent? rage = null)
    {
        if (!Resolve(ent, ref rage, false))
        {
            RemComp<DragonRageOverloadComponent>(ent);
            return;
        }

        var center = ent.Comp.Center;
        if (ent.Comp.Field is { } field && !TerminatingOrDeleted(field))
            QueueDel(field);

        // Everyone caught flies outward.
        foreach (var victim in ent.Comp.Caught)
        {
            if (TerminatingOrDeleted(victim))
                continue;

            RemCompDeferred<DragonRageSpinComponent>(victim);
            var pos = _transform.GetMapCoordinates(victim);
            if (pos.MapId != center.MapId)
                continue;

            var direction = pos.Position - center.Position;
            if (direction.LengthSquared() < 0.01f)
                direction = _random.NextAngle().ToVec();
            Launch(victim, direction, rage.OverloadFling, rage.OverloadFlingFlight);
        }

        RemComp<DragonRageOverloadComponent>(ent);

        // He comes back at the centre, out of the energy.
        if (center.MapId == Transform(ent).MapID)
        {
            _transform.SetWorldPosition(ent.Owner, center.Position);
            _transform.AttachToGridOrMap(ent);
        }

        var back = _transform.GetMapCoordinates(ent);
        SpawnSilhouette(ent, back, rage.BlinkEffect, reverse: true);
        Spawn(rage.OverloadReappear, back);
        // The energy pulls back into him from all around.
        for (var i = 0; i < 6; i++)
        {
            var from = back.Position + _random.NextAngle().ToVec() * _random.NextFloat(1.5f, rage.OverloadRadius);
            SpawnBolt(back.MapId, from, back.Position, 0.5f, 2, 0.3f);
        }
        _audio.PlayPvs(rage.BlinkSound, ent);
        _audio.PlayPvs(rage.DashSound, ent);

        TryStartRageBarrage((ent.Owner, rage));
    }

    private void OnOverloadShutdown(Entity<DragonRageOverloadComponent> ent, ref ComponentShutdown args)
    {
        if (TerminatingOrDeleted(ent))
            return;

        if (ent.Comp.WasCollidable && TryComp<PhysicsComponent>(ent, out var physics))
            _physics.SetCanCollide(ent, true, body: physics);

        _blocker.UpdateCanMove(ent);
    }

    private void OnOverloadCanMove(Entity<DragonRageOverloadComponent> ent, ref UpdateCanMoveEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.Cancel();
    }

    private void OnOverloadAttack(Entity<DragonRageOverloadComponent> ent, ref AttackAttemptEvent args)
    {
        args.Cancel();
    }

    private void OnOverloadInteract(Entity<DragonRageOverloadComponent> ent, ref InteractionAttemptEvent args)
    {
        args.Cancelled = true;
    }

    private void OnOverloadDamage(Entity<DragonRageOverloadComponent> ent, ref BeforeDamageChangedEvent args)
    {
        args.Cancelled = true;
    }

    #endregion

    #region «Молниеносная скорость»

    private void OnLightningSpeed(Entity<DragonRageComponent> ent, ref DragonRageLightningSpeedActionEvent args)
    {
        if (args.Handled || !CanUseSkill(ent))
            return;

        args.Handled = true;
        var speed = EnsureComp<DragonRageLightningSpeedComponent>(ent);
        speed.Start = _timing.CurTime;
        speed.End = _timing.CurTime + ent.Comp.LightningSpeedDuration;
        speed.Radius = ent.Comp.LightningSpeedRadius;
        speed.Factor = ent.Comp.LightningSpeedFactor;
        speed.NextScan = _timing.CurTime;
        speed.NextAura = _timing.CurTime;
        speed.NextAfterimage = _timing.CurTime;
        speed.LastAfterimagePos = _transform.GetWorldPosition(ent);
        Dirty(ent, speed);

        // Slow everything already around him right away (not on the next scan).
        ScanSlowed((ent, speed), _transform.GetMapCoordinates(ent), true);

        Spawn(ent.Comp.OverloadReappear, _transform.GetMapCoordinates(ent));
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _popup.PopupEntity(Loc.GetString("dragon-rage-lightning-speed-start"), ent, ent, PopupType.Medium);
    }

    private void EndLightningSpeed(EntityUid caster)
    {
        if (HasComp<DragonRageLightningSpeedComponent>(caster))
            RemComp<DragonRageLightningSpeedComponent>(caster);
        else
            ReleaseSlowedFrom(caster);
    }

    private void OnLightningSpeedShutdown(Entity<DragonRageLightningSpeedComponent> ent, ref ComponentShutdown args)
    {
        ReleaseSlowedFrom(ent.Owner);
    }

    /// <summary>
    /// Drop every Slowed that this caster applied. Must also run when the caster is deleted:
    /// UpdateLightningSpeed will not see a missing component, so without this the field would leak
    /// (everyone stays 25× slow, including guns).
    /// </summary>
    private void ReleaseSlowedFrom(EntityUid caster)
    {
        var query = EntityQueryEnumerator<DragonRageSlowedComponent>();
        var release = new List<EntityUid>();
        while (query.MoveNext(out var uid, out var slowed))
        {
            if (slowed.Source == caster)
                release.Add(uid);
        }
        foreach (var uid in release)
        {
            if (!TerminatingOrDeleted(uid))
                RemComp<DragonRageSlowedComponent>(uid);
        }
    }

    private void UpdateLightningSpeed(TimeSpan now)
    {
        var ended = new List<EntityUid>();
        var query = EntityQueryEnumerator<DragonRageLightningSpeedComponent, DragonRageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var speed, out var rage, out var xform))
        {
            if (now >= speed.End || !_mobState.IsAlive(uid))
            {
                ended.Add(uid);
                continue;
            }

            // Electric afterimages behind him while he moves.
            var pos = _transform.GetWorldPosition(xform);
            if (now >= speed.NextAfterimage && (pos - speed.LastAfterimagePos).LengthSquared() > 0.04f)
            {
                speed.NextAfterimage = now + rage.LightningSpeedAfterimageInterval;
                speed.LastAfterimagePos = pos;
                SpawnSilhouette(uid, new MapCoordinates(pos, xform.MapID), "DragonRageAfterimage");
            }

            // He crackles with lightning the whole time.
            if (now >= speed.NextAura)
            {
                speed.NextAura = now + rage.LightningSpeedAuraInterval;
                var dir = _random.NextAngle().ToVec();
                SpawnBolt(xform.MapID, pos + dir * 0.15f, pos + dir * _random.NextFloat(0.6f, 1.1f), 0.3f, 1, 0.18f);
            }

            // Mobs every scan; projectiles and anything thrown (people too) every tick, so a bullet or a body
            // thrown inside the field never gets even a tenth of a second at full speed.
            var full = now >= speed.NextScan;
            if (full)
                speed.NextScan = now + SlowScanInterval;
            ScanSlowed((uid, speed), new MapCoordinates(pos, xform.MapID), full);
        }

        foreach (var uid in ended)
            EndLightningSpeed(uid);
    }

    /// <summary>
    /// Slows what is in the field around <paramref name="caster"/>. <paramref name="full"/>: mobs too, and whatever
    /// left the field is let go.
    /// </summary>
    private void ScanSlowed(Entity<DragonRageLightningSpeedComponent> caster, MapCoordinates center, bool full)
    {
        var uid = caster.Owner;
        var speed = caster.Comp;
        var inRange = new HashSet<EntityUid>();

        if (full)
        {
            foreach (var mob in _lookup.GetEntitiesInRange<MobStateComponent>(center, speed.Radius))
            {
                if (mob.Owner != uid)
                    inRange.Add(mob);
            }
        }

        foreach (var projectile in _lookup.GetEntitiesInRange<ProjectileComponent>(center, speed.Radius))
        {
            if (projectile.Comp.Shooter != uid && projectile.Comp.Weapon != uid)
                inRange.Add(projectile);
        }

        foreach (var thrown in _lookup.GetEntitiesInRange<ThrownItemComponent>(center, speed.Radius))
        {
            if (thrown.Comp.Thrower != uid && thrown.Owner != uid)
                inRange.Add(thrown);
        }

        // Any dynamic body in the field (combo launches, knockbacks, loose items, debris).
        foreach (var body in _lookup.GetEntitiesInRange<PhysicsComponent>(center, speed.Radius))
        {
            if (body.Owner == uid || body.Comp.BodyType != BodyType.Dynamic)
                continue;
            inRange.Add(body);
        }

        foreach (var target in inRange)
            Slow(target, uid, speed.Factor);

        if (!full)
            return;

        // Out of range: back to normal.
        var slowedQuery = EntityQueryEnumerator<DragonRageSlowedComponent>();
        while (slowedQuery.MoveNext(out var slowedUid, out var slowed))
        {
            if (slowed.Source == uid && !inRange.Contains(slowedUid))
                RemCompDeferred<DragonRageSlowedComponent>(slowedUid);
        }
    }

    private void Slow(EntityUid target, EntityUid source, float factor)
    {
        var isMob = HasComp<MobStateComponent>(target);
        if (TryComp<DragonRageSlowedComponent>(target, out var slowed))
        {
            if (slowed.Source != source && slowed.Source is { } other && !TerminatingOrDeleted(other))
                return;
            slowed.Source = source;
        }
        else
        {
            slowed = AddComp<DragonRageSlowedComponent>(target);
            slowed.Source = source;
            slowed.Factor = factor;
            Dirty(target, slowed);
            if (isMob)
                _movement.RefreshMovementSpeedModifiers(target);
            DilateClocks((target, slowed), dilate: true);
        }

        // Anything flying or knocked in the field is slowed, including combo launches and physics impulses.
        // A walking mob is already slowed through movement speed: do not scale that walk velocity again.
        ApplyFieldMotionSlow(target, slowed, isMob);
    }

    private void ApplyFieldMotionSlow(EntityUid target, DragonRageSlowedComponent slowed, bool isMob)
    {
        if (TryComp<DragonRageFlightComponent>(target, out _))
        {
            if (!slowed.FlightScaled)
            {
                ScaleComboFlight(target, slowed, true);
                slowed.FlightScaled = true;
            }
        }
        else if (slowed.FlightScaled)
        {
            // The flight ended: nothing left to give back.
            slowed.FlightScaled = false;
        }

        var hasPhysics = TryComp<PhysicsComponent>(target, out var physics);
        var speed = hasPhysics ? physics!.LinearVelocity.Length() : 0f;
        var inThrow = HasComp<ThrownItemComponent>(target);
        var knocked = !isMob || inThrow || speed > 2.5f;

        if (knocked && !slowed.VelocityScaled)
        {
            ScaleFlight(target, slowed, true);
            if (hasPhysics)
                slowed.LastVelocity = physics!.LinearVelocity;
            return;
        }

        if (!knocked && slowed.VelocityScaled && !inThrow)
        {
            // Landed: the leftover velocity is already small, don't multiply it back up.
            slowed.VelocityScaled = false;
            if (hasPhysics)
                slowed.LastVelocity = physics!.LinearVelocity;
            return;
        }

        if (!hasPhysics || !slowed.VelocityScaled)
        {
            if (hasPhysics)
                slowed.LastVelocity = physics!.LinearVelocity;
            return;
        }

        // A new unscaled impulse (a punch, a launch, a second throw) while already in the field:
        // only the added velocity is brought down to the factor, so we don't stack the slow.
        var v = physics!.LinearVelocity;
        var last = slowed.LastVelocity;
        if (v.Length() > last.Length() + 1.5f)
        {
            var corrected = last + (v - last) * slowed.Factor;
            _physics.SetLinearVelocity(target, corrected, body: physics);
            if (MathF.Abs(physics.AngularVelocity) > MathF.Abs(0) && MathF.Abs(physics.AngularVelocity) > 1.5f)
                _physics.SetAngularVelocity(target, physics.AngularVelocity * slowed.Factor, body: physics);
            v = corrected;
        }

        slowed.LastVelocity = v;
    }

    /// <summary>Stretches (or shrinks) a visible combo/skill flight so current progress stays where it is.</summary>
    private void ScaleComboFlight(EntityUid target, DragonRageSlowedComponent slowed, bool slow)
    {
        if (!TryComp<DragonRageFlightComponent>(target, out var flight) || slowed.Factor <= 0f)
            return;

        var k = slow ? slowed.Factor : 1f / slowed.Factor;
        var now = _timing.CurTime;
        if (now >= flight.End)
            return;

        var remaining = flight.End - now;
        var elapsed = now - flight.Start;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        var newRemaining = remaining / k;
        var newTotal = elapsed + newRemaining;
        flight.End = now + newRemaining;
        flight.Start = flight.End - newTotal;
    }

    /// <summary>Velocity times the factor (or back), the despawn and landing times stretched to match.</summary>
    private void ScaleFlight(EntityUid target, DragonRageSlowedComponent slowed, bool slow)
    {
        if (slowed.Factor <= 0f || !TryComp<PhysicsComponent>(target, out var physics))
            return;

        var k = slow ? slowed.Factor : 1f / slowed.Factor;
        _physics.SetLinearVelocity(target, physics.LinearVelocity * k, body: physics);
        _physics.SetAngularVelocity(target, physics.AngularVelocity * k, body: physics);
        slowed.VelocityScaled = slow;

        // It flies 25 times slower, so it lives / lands 25 times later (and back).
        if (TryComp<TimedDespawnComponent>(target, out var despawn))
            despawn.Lifetime /= k;
        if (TryComp<ThrownItemComponent>(target, out var thrownItem) && thrownItem.LandTime is { } land)
        {
            thrownItem.LandTime = _timing.CurTime + (land - _timing.CurTime) / k;
            Dirty(target, thrownItem);
        }
    }

    private void OnSlowedShutdown(Entity<DragonRageSlowedComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent))
        {
            if (ent.Comp.VelocityScaled)
                ScaleFlight(ent, ent.Comp, false);

            if (ent.Comp.FlightScaled)
                ScaleComboFlight(ent, ent.Comp, false);

            if (HasComp<MobStateComponent>(ent))
                _movement.RefreshMovementSpeedModifiers(ent);
        }

        // Always restore clocks and gun modifiers, including when this entity is dying:
        // items leaving its hands/inventory must not keep a stretched NextFire.
        DilateClocks(ent, dilate: false);
    }

    private void OnSlowedSpeed(Entity<DragonRageSlowedComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifySpeed(ent.Comp.Factor, ent.Comp.Factor);
    }

    private void OnSlowedAttackRate(Entity<DragonRageSlowedComponent> ent, ref GetMeleeAttackRateEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running)
            return;
        args.Multipliers *= ent.Comp.Factor;
    }

    private void OnSlowedWindup(Entity<DragonRageSlowedComponent> ent, ref CombatGetWindupMultiplierEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running)
            return;
        if (ent.Comp.Factor > 0f)
            args.Multiplier /= ent.Comp.Factor;
    }

    private void OnSlowedDoAfter(Entity<DragonRageSlowedComponent> ent, ref GetDoAfterDelayMultiplierEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running)
            return;
        if (ent.Comp.Factor > 0f)
            args.Multiplier /= ent.Comp.Factor;
    }

    #endregion

    private void UpdateSkills(TimeSpan now)
    {
        UpdateShocked(now);
        UpdateOverloads(now);
        UpdateLightningSpeed(now);
        UpdateStage4(now);
    }
}
