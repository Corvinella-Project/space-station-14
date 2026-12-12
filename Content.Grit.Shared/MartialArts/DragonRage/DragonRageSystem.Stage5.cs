// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Shared.Actions.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;
using Robust.Shared.Spawners;

using Content.Goobstation.Shared.MartialArts.Components;
namespace Content.Grit.Shared.MartialArts.DragonRage;

public sealed partial class DragonRageSystem
{
    private static readonly Color VariationGlowColor = Color.FromHex("#7fe8ff");

    private static readonly Content.Shared._Shitmed.Targeting.TargetBodyPart[] BarrageParts =
    {
        Content.Shared._Shitmed.Targeting.TargetBodyPart.Chest,
        Content.Shared._Shitmed.Targeting.TargetBodyPart.LeftArm,
        Content.Shared._Shitmed.Targeting.TargetBodyPart.RightArm,
        Content.Shared._Shitmed.Targeting.TargetBodyPart.LeftLeg,
        Content.Shared._Shitmed.Targeting.TargetBodyPart.RightLeg,
    };

    private void InitializeStage5()
    {
        SubscribeLocalEvent<DragonRageElectricChainsComponent, UpdateCanMoveEvent>(OnChainCanMove);
        SubscribeLocalEvent<DragonRageElectricChainsComponent, StandAttemptEvent>(OnChainStand);
        SubscribeLocalEvent<DragonRageElectricChainsComponent, AttackAttemptEvent>(OnChainAttack);
        SubscribeLocalEvent<DragonRageElectricChainsComponent, InteractionAttemptEvent>(OnChainInteract);
        SubscribeLocalEvent<DragonRageElectricChainsComponent, ComponentShutdown>(OnChainShutdown);
    }

    private void UpdateStage5(TimeSpan now)
    {
        UpdatePrimes(now);
        UpdateDashGrasps(now);
        UpdateBarrages(now);
        UpdateChains(now);
    }

    private void ClearStage5(Entity<DragonRageComponent> ent)
    {
        ClearPrime(ent);
        if (TryComp<DragonRageDashGraspCinematicComponent>(ent, out var spin))
            EndDashGrasp((ent, spin), splashed: false);
        if (TryComp<DragonRageBarrageCinematicComponent>(ent, out var barrage))
            EndBarrage((ent, barrage), thrown: false);
    }

    #region Prime / indicator

    private void PrimeVariation(Entity<DragonRageComponent> ent, DragonRageVariationKind kind, EntityUid target,
        IEnumerable<EntityUid>? others = null)
    {
        if (_net.IsClient || TerminatingOrDeleted(target) || !_mobState.IsAlive(target))
            return;

        ClearPrime(ent);
        var prime = EnsureComp<DragonRageVariationPrimeComponent>(ent);
        prime.Kind = kind;
        prime.Target = target;
        prime.End = _timing.CurTime + ent.Comp.VariationWindow;
        prime.Locked = false;
        prime.Targets.Clear();
        prime.Targets.Add(target);
        if (others != null)
        {
            foreach (var other in others)
            {
                if (!TerminatingOrDeleted(other) && _mobState.IsAlive(other))
                    prime.Targets.Add(other);
            }
        }

        prime.GlowingAction = FollowUpAction(ent, kind);
        if (prime.GlowingAction is { } action)
            _actions.SetIconColor(action, VariationGlowColor);

        Dirty(ent, prime);
        _popup.PopupEntity(Loc.GetString(PrimePopup(kind)), ent, ent, PopupType.Small);
        Crackle(ent, _transform.GetMapCoordinates(ent), false);
    }

    private EntityUid? FollowUpAction(Entity<DragonRageComponent> ent, DragonRageVariationKind kind)
    {
        return kind switch
        {
            DragonRageVariationKind.HeadcutterShift => ent.Comp.ShiftActionEntity,
            DragonRageVariationKind.FlowWave => ent.Comp.ShockWaveActionEntity,
            DragonRageVariationKind.RageOverload => ent.Comp.OverloadActionEntity,
            _ => null,
        };
    }

    private static string PrimePopup(DragonRageVariationKind kind)
    {
        return kind switch
        {
            DragonRageVariationKind.DashGrasp => "dragon-rage-variation-prime-dash",
            DragonRageVariationKind.HeadcutterShift => "dragon-rage-variation-prime-headcutter",
            DragonRageVariationKind.FlowWave => "dragon-rage-variation-prime-flow",
            DragonRageVariationKind.RageOverload => "dragon-rage-variation-prime-rage",
            _ => "dragon-rage-variation-prime-dash",
        };
    }

    private bool TryGetPrime(EntityUid uid, DragonRageVariationKind kind,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DragonRageVariationPrimeComponent? prime)
    {
        if (!TryComp(uid, out prime)
            || prime.Kind != kind
            || (!prime.Locked && _timing.CurTime >= prime.End))
        {
            prime = null;
            return false;
        }

        return true;
    }

    private bool IsPrimeTarget(DragonRageVariationPrimeComponent prime, EntityUid target)
    {
        return prime.Target == target || prime.Targets.Contains(target);
    }

    private bool PrimeTargetValid(DragonRageVariationPrimeComponent prime, EntityUid target)
    {
        return !TerminatingOrDeleted(target) && _mobState.IsAlive(target);
    }

    private void ClearPrime(EntityUid uid)
    {
        if (!TryComp<DragonRageVariationPrimeComponent>(uid, out var prime))
            return;

        if (prime.GlowingAction is { } action && !TerminatingOrDeleted(action)
            && TryComp<ActionComponent>(action, out var actionComp))
        {
            _actions.SetIconColor((action, actionComp), actionComp.OriginalIconColor);
        }

        RemComp<DragonRageVariationPrimeComponent>(uid);
        ResetComboBuffer(uid);
    }

    /// <summary>
    /// After a combo or variation is spent, drop the attack history so the next first move can
    /// start immediately. Otherwise leftover steps sit in the buffer until the 4–5 s reset and a
    /// new combo (the next variation) never matches.
    /// </summary>
    private void ResetComboBuffer(EntityUid uid)
    {
        if (!TryComp<CanPerformComboComponent>(uid, out var combo))
            return;
        combo.LastAttacks.Clear();
        combo.ConsecutiveGnashes = 0;
        combo.ResetTime = TimeSpan.Zero;
        Dirty(uid, combo);
    }

    private void UpdatePrimes(TimeSpan now)
    {
        var ended = new List<EntityUid>();
        var query = EntityQueryEnumerator<DragonRageVariationPrimeComponent>();
        while (query.MoveNext(out var uid, out var prime))
        {
            if (prime.Locked)
                continue;
            if (now >= prime.End || !PrimeTargetValid(prime, prime.Target) && prime.Targets.All(t => !PrimeTargetValid(prime, t)))
                ended.Add(uid);
        }

        foreach (var uid in ended)
            ClearPrime(uid);
    }

    /// <summary>Lifts a downed victim onto their feet (a hard grab / catch), even if they were knocked down.</summary>
    private void ForceStandUp(EntityUid uid)
    {
        _stun.ForceStandUp(uid);
        _standing.Stand(uid, force: true);
    }

    #endregion

    #region V1: рывок + хватка

    private bool TryStartDashGrasp(Entity<DragonRageComponent> ent, EntityUid target)
    {
        if (_net.IsClient
            || !TryGetPrime(ent, DragonRageVariationKind.DashGrasp, out var prime)
            || !IsPrimeTarget(prime, target)
            || !PrimeTargetValid(prime, target)
            || HasComp<DragonRageDashGraspCinematicComponent>(ent)
            || HasComp<DragonRageFinisherCinematicComponent>(ent))
        {
            return false;
        }

        ClearPrime(ent);

        var map = Transform(ent).MapID;
        var cine = EnsureComp<DragonRageDashGraspCinematicComponent>(ent);
        cine.Target = target;
        cine.Start = _timing.CurTime;
        cine.End = _timing.CurTime + ent.Comp.DashGraspCinematic;
        cine.NextGhost = _timing.CurTime;
        cine.HitsDone = 0;
        cine.Splashed = false;
        cine.Launched = false;
        cine.Jumped = false;
        cine.Map = map;
        cine.LastMove = _timing.CurTime;
        var fallback = AwayFrom(ent, target);
        cine.Aim = AimDirection(ent, fallback, cine.AimOverride);

        // Stand behind / beside them so the first two hits can carry them toward the mouse.
        var center = _transform.GetWorldPosition(target);
        var behind = center - cine.Aim * ent.Comp.DashGraspHoldDistance;
        _transform.SetWorldPosition(ent, behind);
        _transform.AttachToGridOrMap(ent);
        HoldInFront(ent, target, cine.Aim, ent.Comp.DashGraspHoldDistance);
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, target);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-spin-self",
            ("target", Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-spin",
            ("user", Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
        return true;
    }

    private void UpdateDashGrasps(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageDashGraspCinematicComponent, DragonRageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var cine, out var rage, out var xform))
        {
            if (TerminatingOrDeleted(cine.Target) || cine.Map != xform.MapID || !_mobState.IsAlive(cine.Target))
            {
                EndDashGrasp((uid, cine), splashed: false);
                continue;
            }

            var t = (float) Math.Clamp(
                (now - cine.Start).TotalSeconds / Math.Max(0.05, (cine.End - cine.Start).TotalSeconds), 0, 1);
            var dt = cine.LastMove == default ? 0f : (float) (now - cine.LastMove).TotalSeconds;
            cine.LastMove = now;
            cine.Aim = AimDirection(uid, cine.Aim, cine.AimOverride);

            // First two chest hits: walk toward the mouse, carrying the victim in front.
            if (t < 0.50f)
            {
                var pos = _transform.GetWorldPosition(uid);
                _transform.SetWorldPosition((uid, xform), pos + cine.Aim * rage.DashGraspWalkSpeed * dt);
                _transform.AttachToGridOrMap(uid, xform);
                HoldInFront(uid, cine.Target, cine.Aim, rage.DashGraspHoldDistance);
            }

            if (now >= cine.NextGhost && t < 0.95f)
            {
                cine.NextGhost = now + TimeSpan.FromSeconds(0.05);
                var ghostPos = _transform.GetWorldPosition(uid);
                SpawnSilhouette(uid, new MapCoordinates(ghostPos, cine.Map), "DragonRageAfterimage");
                SpawnBolt(cine.Map, ghostPos, _transform.GetWorldPosition(cine.Target), 0.2f, 1, 0.1f);
            }

            if (cine.HitsDone < 1 && t >= 0.16f)
            {
                cine.HitsDone = 1;
                Shock(uid, cine.Target, rage.DashGraspChestDamage, Content.Shared._Shitmed.Targeting.TargetBodyPart.Chest);
                PlayUserPunch(uid, cine.Target);
                Spawn(rage.DashHitEffect, _transform.GetMapCoordinates(cine.Target));
                _audio.PlayPvs(rage.CrackleSound, cine.Target);
            }

            if (cine.HitsDone < 2 && t >= 0.34f)
            {
                cine.HitsDone = 2;
                Shock(uid, cine.Target, rage.DashGraspChestDamage, Content.Shared._Shitmed.Targeting.TargetBodyPart.Chest);
                PlayUserPunch(uid, cine.Target);
                Spawn(rage.DashHitEffect, _transform.GetMapCoordinates(cine.Target));
            }

            // Flip and head slam, then he automatically jumps and lands where she is knocked to.
            if (cine.HitsDone < 3 && t >= 0.52f)
            {
                cine.HitsDone = 3;
                cine.Launched = true;
                var slamPos = _transform.GetWorldPosition(cine.Target);
                cine.Landing = slamPos + cine.Aim * rage.DashGraspSlamThrow;
                Shock(uid, cine.Target, rage.DashGraspHeadDamage, Content.Shared._Shitmed.Targeting.TargetBodyPart.Head);
                PlayUserPunch(uid, cine.Target);
                _stun.TryKnockdown(cine.Target, TimeSpan.FromSeconds(3), refresh: true, autoStand: false, drop: true, force: true);
                _standing.Down(cine.Target, playSound: false, dropHeldItems: true, force: true);
                if (TryComp<PullableComponent>(cine.Target, out var pullable) && pullable.BeingPulled)
                    _pulling.TryStopPull(cine.Target, pullable, ignoreGrab: true);
                Launch(cine.Target, cine.Aim, rage.DashGraspSlamThrow, TimeSpan.FromSeconds(0.4));
                SetSpin(uid, TimeSpan.FromSeconds(0.4), 6f, Angle.Zero);
                SpawnBolt(cine.Map, _transform.GetWorldPosition(uid), slamPos, 0.7f, 3, 0.25f);
                _audio.PlayPvs(rage.DashSound, cine.Target);
                _popup.PopupEntity(Loc.GetString("dragon-rage-variation-slam"), cine.Target, cine.Target, PopupType.MediumCaution);
            }

            if (cine.Launched && t < 0.92f)
            {
                cine.Jumped = true;
                var jumpT = (float) Math.Clamp((t - 0.52f) / 0.40f, 0f, 1f);
                var start = cine.Landing - cine.Aim * rage.DashGraspSlamThrow;
                var pos = Vector2.Lerp(start, cine.Landing, jumpT);
                _transform.SetWorldPosition((uid, xform), pos);
                _transform.AttachToGridOrMap(uid, xform);
            }

            if (!cine.Splashed && t >= 0.92f)
            {
                cine.Splashed = true;
                if (cine.Landing != default)
                {
                    _transform.SetWorldPosition((uid, xform), cine.Landing);
                    _transform.AttachToGridOrMap(uid, xform);
                }
                DashGraspSplash((uid, rage), cine);
            }

            if (t < 1f && now < cine.End)
                continue;

            EndDashGrasp((uid, cine), splashed: true);
        }
    }

    private void DashGraspSplash(Entity<DragonRageComponent> ent, DragonRageDashGraspCinematicComponent cine)
    {
        var map = cine.Map;
        var origin = _transform.GetWorldPosition(ent);
        // He "lands": a burst under his feet and a 2-tile splash.
        Spawn(ent.Comp.OverloadReappear, new MapCoordinates(origin, map));
        Spawn(ent.Comp.DashHitEffect, new MapCoordinates(origin, map));
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, ent);

        foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(new MapCoordinates(origin, map),
                     ent.Comp.DashGraspSplashRadius + 0.35f))
        {
            if (other.Owner == ent.Owner || !_mobState.IsAlive(other))
                continue;

            var pos = _transform.GetWorldPosition(other);
            if ((pos - origin).Length() > ent.Comp.DashGraspSplashRadius + 0.35f)
                continue;

            ShockEveryPart(ent, other.Owner, ent.Comp.DashGraspSplashShock);
            var away = pos - origin;
            if (away.LengthSquared() < 0.01f)
                away = AwayFrom(ent, other.Owner);
            _stun.TryKnockdown(other.Owner, TimeSpan.FromSeconds(2), refresh: true, autoStand: true, drop: true);
            Launch(other.Owner, away, ent.Comp.DashGraspSplashThrow, TimeSpan.FromSeconds(0.4));
            Spawn(ent.Comp.DashHitEffect, _transform.GetMapCoordinates(other.Owner));
            _popup.PopupEntity(Loc.GetString("dragon-rage-variation-splash"), other.Owner, other.Owner, PopupType.MediumCaution);
        }
    }

    private void EndDashGrasp(Entity<DragonRageDashGraspCinematicComponent> ent, bool splashed)
    {
        if (!splashed && !ent.Comp.Splashed && TryComp<DragonRageComponent>(ent, out var rage)
            && !TerminatingOrDeleted(ent.Comp.Target) && _mobState.IsAlive(ent.Comp.Target))
        {
            DashGraspSplash((ent, rage), ent.Comp);
        }

        RemCompDeferred<DragonRageSpinComponent>(ent);
        RemCompDeferred<DragonRageDashGraspCinematicComponent>(ent);
    }

    #endregion

    #region V2: головоруб + сдвиг

    private bool TryHeadcutterShift(Entity<DragonRageComponent> ent, ref DragonRageShiftActionEvent args)
    {
        if (_net.IsClient
            || !TryGetPrime(ent, DragonRageVariationKind.HeadcutterShift, out var prime)
            || !PrimeTargetValid(prime, prime.Target))
        {
            return false;
        }

        var target = prime.Target;
        var origin = _transform.GetMapCoordinates(ent);
        var destMap = _transform.GetMapCoordinates(target);
        if (origin.MapId != destMap.MapId)
            return false;

        var delta = destMap.Position - origin.Position;
        if (delta.Length() > ent.Comp.ShiftRange + 0.6f)
            return false;

        var land = destMap.Position;
        var toward = delta.LengthSquared() > 0.01f ? Vector2.Normalize(delta) : _transform.GetWorldRotation(ent).ToWorldVec();
        land -= toward * 0.6f;

        var xform = Transform(ent);
        if (xform.GridUid is { } gridUid && TryComp<MapGridComponent>(gridUid, out var grid))
        {
            var found = false;
            foreach (var offset in new[] { land, destMap.Position - toward * 1.0f, destMap.Position + new Vector2(0.6f, 0), destMap.Position + new Vector2(-0.6f, 0), destMap.Position + new Vector2(0, 0.6f), destMap.Position + new Vector2(0, -0.6f) })
            {
                var coords = _transform.ToCoordinates(gridUid, new MapCoordinates(offset, destMap.MapId));
                var indices = _map.TileIndicesFor(gridUid, grid, coords);
                if (!IsFreeTile(gridUid, grid, indices))
                    continue;

                land = _transform.ToMapCoordinates(_map.GridTileToLocal(gridUid, grid, indices)).Position;
                found = true;
                break;
            }

            if (!found)
                return false;
        }

        ClearPrime(ent);
        args.Handled = true;

        if (TryComp<PullableComponent>(ent, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(ent, pullable, ignoreGrab: true);

        SpawnSilhouette(ent, origin, ent.Comp.BlinkEffect);
        Spawn(ent.Comp.BlinkArrivalEffect, origin);
        // A teleport streak along the line, the same language as the рывок beam.
        var length = (land - origin.Position).Length();
        var steps = Math.Max(1, (int) MathF.Ceiling(length / 0.5f));
        var beamAngle = (land - origin.Position).ToWorldAngle() - Angle.FromDegrees(90);
        for (var i = 0; i <= steps; i++)
        {
            var point = Vector2.Lerp(origin.Position, land, i / (float) steps);
            var beam = Spawn(ent.Comp.DashBeamEffect, new MapCoordinates(point, origin.MapId));
            _transform.SetWorldRotation(beam, beamAngle);
            if (i % 2 == 0)
                Spawn(ent.Comp.DashTrailEffect, new MapCoordinates(point, origin.MapId));
        }
        _transform.SetWorldPosition(ent, land);
        _transform.AttachToGridOrMap(ent);
        var arrival = _transform.GetMapCoordinates(ent);
        Spawn(ent.Comp.BlinkArrivalEffect, arrival);
        Spawn(ent.Comp.OverloadReappear, arrival);
        SpawnBolt(origin.MapId, origin.Position, arrival.Position, 0.7f, 5, 0.4f);
        SpawnBolt(origin.MapId, origin.Position, arrival.Position, 0.4f, 3, 0.25f);

        ForceStandUp(target);
        // Grab flash and a visible lift before the hard grab lands.
        Spawn(ent.Comp.DashHitEffect, _transform.GetMapCoordinates(target));
        Spawn(ent.Comp.OverloadReappear, _transform.GetMapCoordinates(target));
        for (var i = 0; i < 6; i++)
        {
            var mote = Spawn(ent.Comp.ReactionParticle, new MapCoordinates(
                _transform.GetWorldPosition(target) + _random.NextVector2(0.15f, 0.7f), arrival.MapId));
            _transform.SetWorldRotation(mote, _random.NextAngle());
        }
        TryHardGrab(ent, target);
        _stun.TryUpdateStunDuration(target, ent.Comp.HeadcutterShiftStun);
        ShockEveryPart(ent, target, ent.Comp.HeadcutterShiftShock);
        _jitter.DoJitter(target, TimeSpan.FromSeconds(0.6), true, 12f, 7f);

        _audio.PlayPvs(ent.Comp.BlinkSound, ent);
        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _audio.PlayPvs(ent.Comp.CrackleSound, target);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-shift-self",
            ("target", Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-shift",
            ("user", Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
        return true;
    }

    #endregion

    #region V3: поток + шоковая волна

    /// <summary>
    /// If a «Хаотичный поток» variation is primed, consume it and return the combo victim to pull
    /// (instead of hitting them with the ordinary cone).
    /// </summary>
    private bool TryConsumeFlowWave(Entity<DragonRageComponent> ent, out EntityUid special)
    {
        special = default;
        if (!TryGetPrime(ent, DragonRageVariationKind.FlowWave, out var prime) || !PrimeTargetValid(prime, prime.Target))
            return false;

        var target = prime.Target;
        var from = _transform.GetMapCoordinates(ent);
        var to = _transform.GetMapCoordinates(target);
        if (from.MapId != to.MapId || (to.Position - from.Position).Length() > ent.Comp.FlowWavePullRange)
        {
            ClearPrime(ent);
            return false;
        }

        special = target;
        ClearPrime(ent);
        return true;
    }

    private void ApplyFlowWavePull(Entity<DragonRageComponent> ent, EntityUid target)
    {
        var from = _transform.GetWorldPosition(ent);
        var map = Transform(ent).MapID;
        var facing = _transform.GetWorldRotation(ent).ToWorldVec();
        if (facing.LengthSquared() < 0.01f)
            facing = Vector2.UnitX;
        facing = Vector2.Normalize(facing);
        var land = from + facing * 0.85f;
        var old = _transform.GetWorldPosition(target);

        RemCompDeferred<DragonRageFlightComponent>(target);
        if (TryComp<PhysicsComponent>(target, out var physics))
            _physics.SetLinearVelocity(target, Vector2.Zero, body: physics);

        _transform.SetWorldPosition(target, land);
        _transform.AttachToGridOrMap(target);
        SpawnBolt(map, old, land, 0.8f, 4, 0.35f);
        Spawn(ent.Comp.DashHitEffect, new MapCoordinates(land, map));

        ShockEveryPart(ent, target, ent.Comp.FlowWavePullShock);
        _stun.TryKnockdown(target, ent.Comp.FlowWaveChainDuration, refresh: true, autoStand: false, drop: true, force: true);
        _standing.Down(target, playSound: false, dropHeldItems: true, force: true);
        ApplyChains(ent, target, ent.Comp.FlowWaveChainDuration);

        _audio.PlayPvs(ent.Comp.DashSound, target);
        _audio.PlayPvs(ent.Comp.CrackleSound, target);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-chains-self",
            ("target", Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-chains",
            ("user", Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
    }

    private void ApplyChains(Entity<DragonRageComponent> ent, EntityUid target, TimeSpan duration)
    {
        var chains = EnsureComp<DragonRageElectricChainsComponent>(target);
        chains.End = _timing.CurTime + duration;
        chains.Caster = ent;
        chains.NextCrackle = _timing.CurTime;

        if (chains.Chains is not { } existing || TerminatingOrDeleted(existing))
        {
            var fx = SpawnAttachedTo(ent.Comp.ChainEffect, Transform(target).Coordinates);
            _transform.SetParent(fx, target);
            chains.Chains = fx;
        }

        if (chains.Body is not { } body || TerminatingOrDeleted(body))
        {
            var fx = SpawnAttachedTo(ent.Comp.ChainBodyEffect, Transform(target).Coordinates);
            _transform.SetParent(fx, target);
            chains.Body = fx;
        }

        Dirty(target, chains);
        _blocker.UpdateCanMove(target);
        _jitter.DoJitter(target, duration, true, 14f, 8f);
    }

    private void UpdateChains(TimeSpan now)
    {
        var ended = new List<EntityUid>();
        var query = EntityQueryEnumerator<DragonRageElectricChainsComponent>();
        while (query.MoveNext(out var uid, out var chains))
        {
            if (now >= chains.End)
            {
                ended.Add(uid);
                continue;
            }

            if (now < chains.NextCrackle)
                continue;

            chains.NextCrackle = now + TimeSpan.FromSeconds(0.35);
            var spark = SpawnAttachedTo("DragonRageArcSmall", Transform(uid).Coordinates);
            _transform.SetLocalRotation(spark, _random.NextAngle());
            if (_random.Prob(0.4f) && TryComp<DragonRageComponent>(chains.Caster, out var rage))
                _audio.PlayPvs(rage.CrackleSound, uid);
        }

        foreach (var uid in ended)
            RemComp<DragonRageElectricChainsComponent>(uid);
    }

    private void OnChainCanMove(Entity<DragonRageElectricChainsComponent> ent, ref UpdateCanMoveEvent args)
        => args.Cancel();

    private void OnChainStand(Entity<DragonRageElectricChainsComponent> ent, ref StandAttemptEvent args)
        => args.Cancel();

    private void OnChainAttack(Entity<DragonRageElectricChainsComponent> ent, ref AttackAttemptEvent args)
        => args.Cancel();

    private void OnChainInteract(Entity<DragonRageElectricChainsComponent> ent, ref InteractionAttemptEvent args)
        => args.Cancelled = true;

    private void OnChainShutdown(Entity<DragonRageElectricChainsComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Chains is { } chains && !TerminatingOrDeleted(chains))
            QueueDel(chains);
        if (ent.Comp.Body is { } body && !TerminatingOrDeleted(body))
            QueueDel(body);

        if (!TerminatingOrDeleted(ent) && HasComp<MobStateComponent>(ent))
            _blocker.UpdateCanMove(ent);
    }

    #endregion

    #region V4: раж + перегрузка

    private void TryLockRageOverload(Entity<DragonRageComponent> ent)
    {
        if (!TryGetPrime(ent, DragonRageVariationKind.RageOverload, out var prime) || !PrimeTargetValid(prime, prime.Target))
            return;

        prime.Locked = true;
        Dirty(ent, prime);
    }

    private void TryStartRageBarrage(Entity<DragonRageComponent> ent)
    {
        if (_net.IsClient
            || !TryGetPrime(ent, DragonRageVariationKind.RageOverload, out var prime)
            || !prime.Locked
            || !PrimeTargetValid(prime, prime.Target)
            || HasComp<DragonRageBarrageCinematicComponent>(ent))
        {
            if (TryGetPrime(ent, DragonRageVariationKind.RageOverload, out _))
                ClearPrime(ent);
            return;
        }

        var target = prime.Target;
        var from = _transform.GetMapCoordinates(ent);
        var to = _transform.GetMapCoordinates(target);
        if (from.MapId != to.MapId || (to.Position - from.Position).Length() > ent.Comp.RageOverloadCatchRange)
        {
            ClearPrime(ent);
            return;
        }

        ClearPrime(ent);

        var toward = to.Position - from.Position;
        if (toward.LengthSquared() < 0.01f)
            toward = _transform.GetWorldRotation(ent).ToWorldVec();
        toward = Vector2.Normalize(toward);
        var land = to.Position - toward * 0.65f;

        RemCompDeferred<DragonRageFlightComponent>(target);
        if (TryComp<PhysicsComponent>(target, out var physics))
            _physics.SetLinearVelocity(target, Vector2.Zero, body: physics);

        SpawnSilhouette(ent, from, ent.Comp.BlinkEffect);
        _transform.SetWorldPosition(ent, land);
        _transform.AttachToGridOrMap(ent);
        var arrival = _transform.GetMapCoordinates(ent);
        Spawn(ent.Comp.OverloadReappear, arrival);
        SpawnBolt(from.MapId, from.Position, arrival.Position, 0.7f, 4, 0.3f);

        ForceStandUp(target);
        TryHardGrab(ent, target);

        var cine = EnsureComp<DragonRageBarrageCinematicComponent>(ent);
        cine.Target = target;
        cine.Start = _timing.CurTime;
        cine.End = _timing.CurTime + ent.Comp.RageOverloadBarrage;
        cine.NextFist = _timing.CurTime;
        cine.FistsDone = 0;
        cine.Finished = false;
        cine.Map = arrival.MapId;
        cine.LastMove = _timing.CurTime;
        cine.NextLunge = _timing.CurTime;
        cine.Aim = AimDirection(ent, toward, cine.AimOverride);
        HoldInFront(ent, target, cine.Aim, ent.Comp.RageOverloadHoldDistance);

        _audio.PlayPvs(ent.Comp.DashSound, ent);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-barrage-self",
            ("target", Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-variation-barrage",
            ("user", Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
    }

    private void UpdateBarrages(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageBarrageCinematicComponent, DragonRageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var cine, out var rage, out var xform))
        {
            if (TerminatingOrDeleted(cine.Target) || cine.Map != xform.MapID || !_mobState.IsAlive(cine.Target))
            {
                EndBarrage((uid, cine), thrown: false);
                continue;
            }

            var dt = cine.LastMove == default ? 0f : (float) (now - cine.LastMove).TotalSeconds;
            cine.LastMove = now;
            cine.Aim = AimDirection(uid, cine.Aim, cine.AimOverride);

            // Fly toward the mouse at RageOverloadFlySpeed (3.5 tiles/s), carrying the victim in front of him.
            var pos = _transform.GetWorldPosition(uid);
            _transform.SetWorldPosition((uid, xform), pos + cine.Aim * rage.RageOverloadFlySpeed * dt);
            _transform.AttachToGridOrMap(uid, xform);
            HoldInFront(uid, cine.Target, cine.Aim, rage.RageOverloadHoldDistance);

            var interval = rage.RageOverloadBarrage / Math.Max(1, rage.RageOverloadFists);
            while (!cine.Finished && cine.FistsDone < rage.RageOverloadFists && now >= cine.NextFist)
            {
                cine.NextFist += interval;
                var part = BarrageParts[cine.FistsDone % BarrageParts.Length];
                Shock(uid, cine.Target, rage.RageOverloadPartShock, part);
                cine.FistsDone++;
                PlayUserPunch(uid, cine.Target);
                if (cine.FistsDone % 4 == 0)
                    _audio.PlayPvs(rage.CrackleSound, cine.Target);
            }

            if (cine.FistsDone < rage.RageOverloadFists && now < cine.End)
                continue;

            if (!cine.Finished)
            {
                cine.Finished = true;
                // Any remaining fists that the loop didn't reach still need their damage to total 20
                // across the five parts (4 each). Apply leftovers if the cinematic was cut short.
                while (cine.FistsDone < rage.RageOverloadFists)
                {
                    var part = BarrageParts[cine.FistsDone % BarrageParts.Length];
                    Shock(uid, cine.Target, rage.RageOverloadPartShock, part);
                    cine.FistsDone++;
                }

                if (TryComp<PullableComponent>(cine.Target, out var pullable) && pullable.BeingPulled)
                    _pulling.TryStopPull(cine.Target, pullable, ignoreGrab: true);

                var away = AwayFrom(uid, cine.Target);
                Launch(cine.Target, away, rage.RageOverloadThrow, TimeSpan.FromSeconds(0.45));
                PlayUserPunch(uid, cine.Target, finalPunch: true);
                Spawn(rage.DashHitEffect, _transform.GetMapCoordinates(cine.Target));
                _audio.PlayPvs(rage.DashSound, cine.Target);
                ShakeNear(_transform.GetMapCoordinates(cine.Target), trauma: 0.35f, range: 6f);
            }

            EndBarrage((uid, cine), thrown: true);
        }
    }

    private void EndBarrage(Entity<DragonRageBarrageCinematicComponent> ent, bool thrown)
    {
        RemCompDeferred<DragonRageBarrageCinematicComponent>(ent);
    }

    /// <summary>
    /// A visible punch: a lunge and arm afterimages at HIS body, plus a fist that travels
    /// from him to the victim and flashes on impact. <paramref name="finalPunch"/> is the
    /// last hit of the barrage (bigger, slower fist, heavier flash).
    /// </summary>
    private void PlayUserPunch(EntityUid user, EntityUid target, bool finalPunch = false)
    {
        var from = _transform.GetWorldPosition(user);
        var to = _transform.GetWorldPosition(target);
        var map = Transform(user).MapID;
        var toward = to - from;
        if (toward.LengthSquared() < 0.0001f)
            toward = _transform.GetWorldRotation(user).ToWorldVec();
        toward = Vector2.Normalize(toward);
        var dest = new MapCoordinates(from + toward * 0.85f, map);

        if (TryComp<Content.Shared.Weapons.Melee.MeleeWeaponComponent>(user, out var melee))
            _melee.DoCombatLunge(user, user, melee, dest, miss: false);

        var ghosts = finalPunch ? 5 : 3;
        for (var i = 0; i < ghosts; i++)
        {
            var spread = (i - (ghosts - 1) / 2f) * 0.22f;
            var side = new Vector2(-toward.Y, toward.X) * spread;
            var offset = toward * (0.15f + i * 0.1f) + side + _random.NextVector2(0.04f, 0.16f);
            var ghost = SpawnSilhouette(user, new MapCoordinates(from + offset, map), "DragonRageAfterimage");
            if (TryComp<TimedDespawnComponent>(ghost, out var despawn))
                despawn.Lifetime = finalPunch ? 0.22f : 0.14f;
        }

        SpawnFlyingFist(user, target, from, to, map, finalPunch);
        if (!finalPunch)
            Spawn("DragonRageHitParticle", new MapCoordinates(to, map));
    }

    #endregion
}
