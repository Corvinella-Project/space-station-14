// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using Content.Shared._ES.Camera;
using Content.Shared.Actions;
using Content.Shared.Inventory;
using Content.Shared.Actions.Components;
using Content.Shared.Camera;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.StatusEffect;
using Content.Shared.Mobs.Components;
#pragma warning disable CS0618 // StatusEffectsSystem is marked obsolete in favour of StatusEffectNew; we still use the public TryGet/TrySetTime API.
using Content.Shared.Timing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Goobstation.Common.MartialArts;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Spawners;

namespace Content.Grit.Shared.MartialArts.DragonRage;

public sealed partial class DragonRageSystem
{
    [Dependency] private SharedGunSystem _guns = default!;
    [Dependency] private ESScreenshakeSystem _screenshake = default!;
    [Dependency] private SharedCameraRecoilSystem _recoil = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private InventorySystem _inventory = default!;
    private StatusEffectsSystem StatusEffects => _status ??= EntityManager.System<StatusEffectsSystem>();
    private StatusEffectsSystem? _status;

    private static readonly string[] DilatedStatusKeys =
    {
        "Stun", "KnockedDown", "Knockdown", "ForcedSleep", "Pacified", "Muted",
        "TemporaryBlindness", "SeeingRainbows", "Drunk", "SlurredSpeech", "Stutter",
        "Jitter", "SlowsDown", "SlowedDown", "Adrenaline", "Weakened",
    };

    private void InitializeStage7()
    {
        SubscribeLocalEvent<DragonRageComponent, MeleeHitEvent>(OnDragonRageMeleeHit);
        SubscribeLocalEvent<DragonRageComponent, ComboAttackPerformedEvent>(OnDragonRageComboHit);
        // The event is raised on the Holder first, then on the gun. Only one system may subscribe
        // to GunComponent+GunRefreshModifiersEvent (ModGunModulesSystem already does), so we listen
        // on DragonRageSlowed — present on the holder, and on a gun that is itself in the field.
        SubscribeLocalEvent<DragonRageSlowedComponent, GunRefreshModifiersEvent>(OnSlowedGunRefresh);
    }

    private void UpdateStage7(TimeSpan now)
    {
        UpdateFlyingFists(now);
        ReapOrphanClockScales(now);
    }

    #region Instant Reaction bolt

    /// <summary>
    /// A bolt the clients can actually see: the networked overlay bolt (with a synchronized
    /// spawn time), plus sprite flashes and sparks along the path and on the shooter. Damage
    /// is applied by the caller; this is only the VFX.
    /// </summary>
    private void SpawnReactionZap(Entity<DragonRageComponent> ent, MapCoordinates from, MapCoordinates to, EntityUid shooter)
    {
        if (_net.IsClient)
            return;

        // A longer, thicker bolt so latency and a missed first state apply cannot eat the whole lifetime.
        SpawnBolt(from.MapId, from.Position, to.Position, 1.2f, 7, 0.8f);

        var mid = new MapCoordinates((from.Position + to.Position) / 2f, from.MapId);
        Spawn("DragonRageHitSpark", mid);
        Spawn("DragonRageBlinkSpark", mid);

        var delta = to.Position - from.Position;
        var steps = 7;
        for (var i = 0; i <= steps; i++)
        {
            var p = from.Position + delta * (i / (float) steps) + _random.NextVector2(0.04f, 0.16f);
            var proto = i == steps ? "DragonRageArc" : (i % 2 == 0 ? "DragonRageArcSmall" : "DragonRageHitParticle");
            var spark = Spawn(proto, new MapCoordinates(p, from.MapId));
            _transform.SetWorldRotation(spark, _random.NextAngle());
        }

        Spawn("DragonRageHitSpark", to);
        Spawn(ent.Comp.DashHitEffect, to);
        for (var i = 0; i < 5; i++)
        {
            var mote = Spawn(ent.Comp.ReactionParticle, to.Offset(_random.NextVector2(0.1f, 0.55f)));
            _transform.SetWorldRotation(mote, _random.NextAngle());
        }

        if (!TerminatingOrDeleted(shooter))
        {
            _jitter.DoJitter(shooter, TimeSpan.FromSeconds(0.5), refresh: true, 16f, 10f);
            _recoil.KickCamera(shooter, delta == Vector2.Zero ? Vector2.UnitX * 0.25f : Vector2.Normalize(delta) * 0.35f);
        }

        ShakeNear(to, trauma: 0.22f, range: 6f);
    }

    #endregion

    #region Unarmed hit VFX

    private void OnDragonRageMeleeHit(Entity<DragonRageComponent> ent, ref MeleeHitEvent args)
    {
        if (_net.IsClient || !args.IsHit || args.User != ent.Owner || args.Weapon != ent.Owner)
            return;
        if (args.HitEntities.Count == 0)
            return;

        var kind = args.Direction is null ? HitFxKind.Light : HitFxKind.Heavy;
        foreach (var target in args.HitEntities)
        {
            if (target == ent.Owner || TerminatingOrDeleted(target))
                continue;
            PlayUnarmedHitFx(ent, target, kind);
        }
    }

    private void OnDragonRageComboHit(Entity<DragonRageComponent> ent, ref ComboAttackPerformedEvent args)
    {
        if (_net.IsClient || args.Performer != ent.Owner || args.Target == default || TerminatingOrDeleted(args.Target))
            return;

        var kind = args.Type switch
        {
            ComboAttackType.Grab or ComboAttackType.Hug => HitFxKind.Grab,
            ComboAttackType.Kick => HitFxKind.Kick,
            ComboAttackType.HarmLight => HitFxKind.Light,
            _ => HitFxKind.Heavy,
        };

        PlayUnarmedHitFx(ent, args.Target, kind);
    }

    private enum HitFxKind : byte { Light, Heavy, Kick, Grab }

    private void PlayUnarmedHitFx(Entity<DragonRageComponent> ent, EntityUid target, HitFxKind kind)
    {
        var from = _transform.GetMapCoordinates(ent);
        var to = _transform.GetMapCoordinates(target);
        if (from.MapId != to.MapId)
            return;

        var toward = to.Position - from.Position;
        if (toward.LengthSquared() < 0.0001f)
            toward = _transform.GetWorldRotation(ent).ToWorldVec();
        toward = Vector2.Normalize(toward);

        var sparkCount = kind switch { HitFxKind.Light => 2, HitFxKind.Grab => 2, HitFxKind.Kick => 4, _ => 3 };
        Spawn("DragonRageHitSpark", to);
        Spawn("DragonRageHitParticle", to.Offset(toward * 0.1f));
        if (kind is HitFxKind.Heavy or HitFxKind.Kick)
            Spawn("DragonRageArc", to);
        else
            Spawn("DragonRageArcSmall", to);

        for (var i = 0; i < sparkCount; i++)
        {
            var mote = Spawn(ent.Comp.ReactionParticle, to.Offset(_random.NextVector2(0.08f, 0.35f)));
            _transform.SetWorldRotation(mote, _random.NextAngle());
        }

        // A short charged-fist trail from his hand toward the target.
        var trail = Spawn("DragonRageBarrageFist", from.Offset(toward * 0.35f + _random.NextVector2(0.04f, 0.12f)));
        _transform.SetWorldRotation(trail, toward.ToWorldAngle());
        if (TryComp<TimedDespawnComponent>(trail, out var despawn))
            despawn.Lifetime = kind == HitFxKind.Heavy ? 0.2f : 0.12f;

        if (kind is HitFxKind.Heavy or HitFxKind.Kick)
            SpawnBolt(from.MapId, from.Position, to.Position, 0.45f, 3, 0.22f);

        _jitter.DoJitter(target, TimeSpan.FromSeconds(kind == HitFxKind.Light ? 0.18 : 0.32), refresh: true, 8f, 6f);
        _recoil.KickCamera(ent, toward * (kind == HitFxKind.Light ? 0.08f : 0.16f));
        _recoil.KickCamera(target, toward * (kind == HitFxKind.Light ? 0.12f : 0.28f));
        if (kind is HitFxKind.Heavy or HitFxKind.Kick)
            ShakeNear(to, trauma: 0.18f, range: 4f);

        _audio.PlayPvs(ent.Comp.CrackleSound, target);
    }

    #endregion

    #region Traveling barrage fists

    private void SpawnFlyingFist(EntityUid user, EntityUid target, Vector2 from, Vector2 to, MapId map, bool finalPunch)
    {
        if (_net.IsClient)
            return;

        var proto = finalPunch ? "DragonRageFlyingFistFinal" : "DragonRageFlyingFist";
        var fist = Spawn(proto, new MapCoordinates(from, map));
        _transform.SetWorldRotation(fist, (to - from).ToWorldAngle());
        _transform.AttachToGridOrMap(fist);
        var comp = EnsureComp<DragonRageFlyingFistComponent>(fist);
        comp.User = user;
        comp.Target = target;
        comp.From = from;
        comp.To = to;
        comp.Start = _timing.CurTime;
        var dist = (to - from).Length();
        comp.Duration = finalPunch ? Math.Clamp(dist / 14f, 0.16f, 0.28f) : Math.Clamp(dist / 22f, 0.1f, 0.2f);
        comp.Final = finalPunch;
        if (TryComp<TimedDespawnComponent>(fist, out var despawn))
            despawn.Lifetime = comp.Duration + 0.08f;
        Dirty(fist, comp);
    }

    private void UpdateFlyingFists(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageFlyingFistComponent, TransformComponent>();
        var arrived = new List<(EntityUid Uid, DragonRageFlyingFistComponent Comp)>();
        while (query.MoveNext(out var uid, out var fist, out var xform))
        {
            if (TerminatingOrDeleted(uid))
                continue;

            var to = fist.To;
            if (fist.Target is { } target && !TerminatingOrDeleted(target))
                to = _transform.GetWorldPosition(target);

            var t = fist.Duration <= 0f ? 1f : (float) ((now - fist.Start).TotalSeconds / fist.Duration);
            if (t >= 1f)
            {
                fist.To = to;
                arrived.Add((uid, fist));
                continue;
            }

            t = t * t * (3f - 2f * t);
            var pos = Vector2.Lerp(fist.From, to, t);
            _transform.SetWorldPosition((uid, xform), pos);
            var dir = to - fist.From;
            if (dir.LengthSquared() > 0.0001f)
                _transform.SetWorldRotation(uid, dir.ToWorldAngle());
        }

        foreach (var (uid, fist) in arrived)
            ImpactFlyingFist(uid, fist);
    }

    private void ImpactFlyingFist(EntityUid fist, DragonRageFlyingFistComponent comp)
    {
        var map = Transform(fist).MapID;
        var at = new MapCoordinates(comp.To, map);
        if (comp.Target is { } target && !TerminatingOrDeleted(target))
            at = _transform.GetMapCoordinates(target);

        Spawn(comp.Final ? "DragonRageHitSpark" : "DragonRageArcSmall", at);
        Spawn("DragonRageHitParticle", at);
        if (comp.Final)
        {
            Spawn("DragonRageArc", at);
            Spawn("DragonRageBlinkSpark", at);
            for (var i = 0; i < 6; i++)
            {
                var mote = Spawn("DragonRageHitParticle", at.Offset(_random.NextVector2(0.1f, 0.5f)));
                _transform.SetWorldRotation(mote, _random.NextAngle());
            }
        }

        if (comp.Target is { } victim && !TerminatingOrDeleted(victim))
            _jitter.DoJitter(victim, TimeSpan.FromSeconds(comp.Final ? 0.4 : 0.18), refresh: true, comp.Final ? 16f : 8f, 8f);

        if (!TerminatingOrDeleted(fist))
            QueueDel(fist);
    }

    #endregion

    #region Screen shake

    private void ShakeNear(MapCoordinates origin, float trauma, float range)
    {
        if (_net.IsClient || trauma <= 0f)
            return;

        var translation = new ESScreenshakeParameters(trauma, 1.1f, 0.03f);
        var rotation = new ESScreenshakeParameters(trauma * 0.35f, 1.2f, 0.02f);
        // Pvs() takes a range multiplier, not a tile radius — keep the default and kick only those in range.
        _screenshake.Screenshake(Filter.Pvs(origin), translation, rotation);

        foreach (var mob in _lookup.GetEntitiesInRange<MobStateComponent>(origin, range))
        {
            var away = _transform.GetWorldPosition(mob) - origin.Position;
            if (away.LengthSquared() < 0.0001f)
                away = Vector2.UnitX;
            var falloff = 1f - Math.Clamp(away.Length() / Math.Max(0.5f, range), 0f, 1f);
            _recoil.KickCamera(mob, Vector2.Normalize(away) * trauma * 0.4f * falloff);
        }
    }

    #endregion

    #region Pull cleanup

    private void StopPullsOn(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid))
            return;

        if (TryComp<PullableComponent>(uid, out var pullable) && pullable.BeingPulled)
            _pulling.TryStopPull(uid, pullable, ignoreGrab: true);

        if (TryComp<PullerComponent>(uid, out var puller) && puller.Pulling is { } held
            && TryComp<PullableComponent>(held, out var heldPullable))
            _pulling.TryStopPull(held, heldPullable, ignoreGrab: true);
    }

    #endregion

    #region Lightning Speed clock dilation

    /// <summary>
    /// Scale remaining "when does this fire / end / come off cooldown" clocks so they do not burn
    /// off in real time inside the field. Fire rate itself is handled by <see cref="GunRefreshModifiersEvent"/>
    /// and melee <see cref="GetMeleeAttackRateEvent"/>; we only stretch the clocks that are already ticking.
    ///
    /// Restore is idempotent: each entity records the product already applied in
    /// <see cref="DragonRageClockScaleComponent"/>. Entering twice, a held gun also being Slowed,
    /// or leaving via any path (field end, walking out, dropping the gun, holder dying) only
    /// adjusts by the remaining factor. Target applied = 1 / field factor while slowed, 1 when not.
    /// </summary>
    private void DilateClocks(Entity<DragonRageSlowedComponent> ent, bool dilate)
    {
        var factor = ent.Comp.Factor;
        var target = 1f;
        if (dilate && factor > 0f && factor < 1f)
            target = 1f / factor;

        if (!_net.IsClient)
        {
            var now = _timing.CurTime;
            if (!TerminatingOrDeleted(ent))
            {
                SetClockScale(ent, now, target);
                ent.Comp.ClocksDilated = dilate;
            }
            // Always walk carried items: a dying holder must not leave stretched NextFire on dropped guns.
            foreach (var item in EnumerateCarried(ent))
                SetClockScale(item, now, target);
        }

        if (!TerminatingOrDeleted(ent))
            RefreshDilatedGuns(ent);
        else if (!_net.IsClient)
        {
            foreach (var item in EnumerateCarried(ent))
            {
                if (HasComp<GunComponent>(item))
                    _guns.RefreshModifiers(item);
            }
        }
    }

    /// <summary>
    /// Bring this entity's clocks from the currently applied scale to <paramref name="targetApplied"/>
    /// (1 = real time). No-op if already there, so it is safe to call from both the holder and the item.
    /// </summary>
    private void SetClockScale(EntityUid uid, TimeSpan now, float targetApplied)
    {
        if (TerminatingOrDeleted(uid))
            return;

        var current = 1f;
        var has = TryComp<DragonRageClockScaleComponent>(uid, out var scale);
        if (has)
            current = scale!.Applied;
        if (current <= 0f)
            current = 1f;

        var step = targetApplied / current;
        if (MathF.Abs(step - 1f) >= 0.001f)
            ApplyClockMul(uid, now, step);

        if (targetApplied >= 0.999f)
        {
            if (has)
                RemComp<DragonRageClockScaleComponent>(uid);
            return;
        }

        scale = has ? scale! : AddComp<DragonRageClockScaleComponent>(uid);
        scale.Applied = targetApplied;
    }

    private void ApplyClockMul(EntityUid uid, TimeSpan now, float mul)
    {
        if (TryComp<GunComponent>(uid, out var gun) && gun.NextFire > now)
        {
            gun.NextFire = ScaleTime(now, gun.NextFire, mul);
            Dirty(uid, gun);
        }

        if (TryComp<MeleeWeaponComponent>(uid, out var melee) && melee.NextAttack > now)
        {
            melee.NextAttack = ScaleTime(now, melee.NextAttack, mul);
            Dirty(uid, melee);
        }

        if (TryComp<UseDelayComponent>(uid, out var useDelay)
            && _useDelay.TryGetDelayInfo((uid, useDelay), out var delay) && delay.EndTime > now)
        {
            delay.EndTime = ScaleTime(now, delay.EndTime, mul);
            Dirty(uid, useDelay);
        }

        foreach (var action in _actions.GetActions(uid))
        {
            if (action.Comp.Cooldown is not { } cd || cd.End <= now)
                continue;
            _actions.SetCooldown(new Entity<ActionComponent?>(action.Owner, action.Comp), cd.Start, ScaleTime(now, cd.End, mul));
        }

        foreach (var key in DilatedStatusKeys)
        {
            if (!StatusEffects.TryGetTime(uid, key, out var time) || time is not { } range)
                continue;
            var end = range.Item2;
            if (end <= now)
                continue;
            StatusEffects.TrySetTime(uid, key, ScaleTime(now, end, mul) - now);
        }
    }

    private static TimeSpan ScaleTime(TimeSpan now, TimeSpan end, float mul)
    {
        var remaining = end - now;
        if (remaining <= TimeSpan.Zero)
            return end;
        return now + TimeSpan.FromSeconds(remaining.TotalSeconds * mul);
    }

    /// <summary>Items in hands and inventory slots (pockets, belt, bag) whose clocks travel with the holder.</summary>
    private IEnumerable<EntityUid> EnumerateCarried(EntityUid uid)
    {
        foreach (var held in _hands.EnumerateHeld(uid))
            yield return held;

        if (_inventory.TryGetContainerSlotEnumerator(uid, out var slots))
        {
            while (slots.NextItem(out var item))
                yield return item;
        }
    }

    private void RefreshDilatedGuns(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid))
            return;

        if (HasComp<GunComponent>(uid))
            _guns.RefreshModifiers(uid);

        foreach (var item in EnumerateCarried(uid))
        {
            if (HasComp<GunComponent>(item))
                _guns.RefreshModifiers(item);
        }
    }

    private void OnSlowedGunRefresh(Entity<DragonRageSlowedComponent> ent, ref GunRefreshModifiersEvent args)
    {
        // During shutdown the component is still present; applying here would bake the slow
        // into FireRateModified after the field has already ended.
        if (ent.Comp.LifeStage > ComponentLifeStage.Running)
            return;

        // Raised twice when both the holder and the gun are Slowed; only apply once (on the holder).
        if (ent.Owner == args.Gun.Owner)
        {
            var holder = args.User ?? args.Gun.Comp.Holder;
            if (holder is { } h && h != ent.Owner && HasComp<DragonRageSlowedComponent>(h))
            {
                var holderComp = Comp<DragonRageSlowedComponent>(h);
                if (holderComp.LifeStage <= ComponentLifeStage.Running)
                    return;
            }
        }
        ApplyGunDilation(ent.Comp.Factor, ref args);
        // Record the factor on the gun even if NextFire was not in the future at enter.
        // AttemptShoot then writes NextFire from the already-dilated FireRateModified;
        // leave/reap uses this to compress it back. Idempotent (never multiplies here).
        if (!_net.IsClient && ent.Comp.Factor > 0f && ent.Comp.Factor < 1f)
            RememberClockScale(args.Gun.Owner, 1f / ent.Comp.Factor);
    }

    /// <summary>
    /// Remember that this entity's clocks / NextFire are expressed at <paramref name="targetApplied"/>
    /// without changing the clocks again (they may already have been written at that scale).
    /// </summary>
    private void RememberClockScale(EntityUid uid, float targetApplied)
    {
        if (TerminatingOrDeleted(uid) || targetApplied <= 1.001f)
            return;
        var scale = EnsureComp<DragonRageClockScaleComponent>(uid);
        if (scale.Applied < targetApplied)
            scale.Applied = targetApplied;
    }

    private static void ApplyGunDilation(float factor, ref GunRefreshModifiersEvent args)
    {
        if (factor <= 0f || factor >= 1f)
            return;
        // Do not also scale ProjectileSpeed: in-flight projectiles are already slowed by the field.
        args.FireRate *= factor;
        args.BurstFireRate *= factor;
        if (factor > 0f)
            args.BurstCooldown /= factor;
    }

    /// <summary>
    /// Safety net: a gun/item that was dilated via its holder (or whose Slowed was dropped while
    /// terminating) must not keep a stretched NextFire once nobody in its container chain is Slowed.
    /// </summary>
    private void ReapOrphanClockScales(TimeSpan now)
    {
        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<DragonRageClockScaleComponent>();
        var restore = new List<EntityUid>();
        while (query.MoveNext(out var uid, out var scale))
        {
            if (scale.Applied <= 1.001f || TerminatingOrDeleted(uid))
                continue;
            if (HasActiveSlow(uid))
                continue;
            restore.Add(uid);
        }

        foreach (var uid in restore)
        {
            SetClockScale(uid, now, 1f);
            if (HasComp<GunComponent>(uid))
                _guns.RefreshModifiers(uid);
        }
    }

    private bool HasActiveSlow(EntityUid uid)
    {
        if (TryComp<DragonRageSlowedComponent>(uid, out var self) && self.LifeStage <= ComponentLifeStage.Running)
            return true;

        if (!_container.TryGetContainingContainer((uid, null, null), out var con))
            return false;

        return HasActiveSlow(con.Owner);
    }

    #endregion
}
