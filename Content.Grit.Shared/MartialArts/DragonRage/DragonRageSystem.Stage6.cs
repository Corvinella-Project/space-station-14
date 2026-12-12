// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.SoftCrit;
using Content.Shared._Shitmed.Damage;
using Content.Shared.Body.Part;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Maps;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Grit.Shared.MartialArts.DragonRage;

public sealed partial class DragonRageSystem
{
    /// <summary>
    /// Impact tile plus every neighbour (Chebyshev radius 1, a 3×3). Only the top floor layer is
    /// pried, with the same crowbar rules as <see cref="TileSystem.PryTile"/>: already-plating
    /// tiles and tiles under walls are skipped, and a pry that would open space or lattice is refused.
    /// </summary>
    private const int FinisherPryRadius = 1;

    private void InitializeStage6()
    {
        SubscribeLocalEvent<DragonRageFinisherCinematicComponent, ComponentShutdown>(OnFinisherShutdown);
    }

    private void UpdateStage6(TimeSpan now)
    {
        UpdateFinishers(now);
        UpdateScorched(now);
    }

    private void ClearStage6(Entity<DragonRageComponent> ent)
    {
        if (TryComp<DragonRageFinisherCinematicComponent>(ent, out var cine))
            EndFinisher((ent, cine), slammed: false);
        RemComp<DragonRageFinisherMemoryComponent>(ent);
    }

    #region Chest-only asphyxiation

    /// <summary>
    /// Asphyxiation is a "vital-only" type: <c>TryChangeDamage</c> on the body always redistributes it
    /// across <c>TargetBodyPart.Vital</c> (chest, groin and head), even when the call asks for the chest
    /// and <c>SplitDamageBehavior.None</c> (which copies the full amount onto every selected part).
    /// Applying it directly to the chest entity keeps the 20 on the chest alone.
    /// </summary>
    private void DamageChestAsphyxiation(EntityUid user, EntityUid target, float amount)
    {
        var asphyx = new DamageSpecifier();
        asphyx.DamageDict.Add("Asphyxiation", amount);
        if (TryComp<DragonRageComponent>(user, out var rage))
            asphyx.ArmorPenetration = rage.ArmorPenetration;

        var applied = false;
        foreach (var (part, _) in _body.GetBodyChildrenOfType(target, BodyPartType.Chest))
        {
            if (!TryComp<DamageableComponent>(part, out var damageable))
                continue;
            _damageable.ChangeDamage((part, damageable), asphyx, ignoreResistances: true, origin: user);
            applied = true;
            break;
        }

        if (!applied)
        {
            // A body without a distinct chest still gets the number, rather than nothing.
            _damageable.TryChangeDamage(target, asphyx, origin: user, ignoreResistances: true, canMiss: false);
        }
    }

    #endregion

    #region Finishers

    private bool IsFinisherEligible(EntityUid target)
    {
        if (TerminatingOrDeleted(target) || !TryComp<MobStateComponent>(target, out var mob))
            return false;
        if (_mobState.IsDead(target, mob) || !_mobState.IsAlive(target, mob) && mob.CurrentState == MobState.Dead)
            return false;
        // Already in crit or soft crit (soft crit keeps MobState.Alive plus SoftCritStateComponent).
        if (mob.CurrentState == MobState.Critical || _softCrit.IsSoftCrit(target))
            return true;
        if (!TryComp<DamageableComponent>(target, out var damageable))
            return false;

        var total = damageable.TotalDamage;
        var margin = FixedPoint2.New(15);
        if (TryComp<SoftCritComponent>(target, out var softComp)
            && _softCrit.GetSoftCritThreshold((target, softComp)) is { } soft)
        {
            return total >= soft - margin;
        }

        if (_thresholds.TryGetThresholdForState(target, MobState.Critical, out var crit))
            return total >= crit.Value - margin;

        // No soft crit and no crit threshold (some non-player bodies): the death threshold stands in.
        if (_thresholds.TryGetThresholdForState(target, MobState.Dead, out var dead))
            return total >= dead.Value - margin;

        return false;
    }

    private bool FinisherReady(EntityUid user, EntityUid target)
    {
        if (!TryComp<DragonRageFinisherMemoryComponent>(user, out var memory))
            return true;
        return !memory.NextAllowed.TryGetValue(target, out var until) || _timing.CurTime >= until;
    }

    private void RememberFinisher(EntityUid user, EntityUid target, TimeSpan cooldown)
    {
        var memory = EnsureComp<DragonRageFinisherMemoryComponent>(user);
        memory.NextAllowed[target] = _timing.CurTime + cooldown;
        // Drop entries for entities that are gone so the dictionary cannot grow forever.
        foreach (var key in memory.NextAllowed.Keys.ToList())
        {
            if (TerminatingOrDeleted(key))
                memory.NextAllowed.Remove(key);
        }
        Dirty(user, memory);
    }

    private bool TryStartGraspFinisher(Entity<DragonRageComponent> ent, EntityUid target)
    {
        if (_net.IsClient
            || !IsFinisherEligible(target)
            || !FinisherReady(ent, target)
            || HasComp<DragonRageFinisherCinematicComponent>(ent))
        {
            return false;
        }

        ClearPrime(ent);
        RememberFinisher(ent, target, ent.Comp.FinisherCooldown);
        StopPullsOn(ent);
        StopPullsOn(target);

        var map = Transform(ent).MapID;
        var targetPos = _transform.GetWorldPosition(target);

        var cine = EnsureComp<DragonRageFinisherCinematicComponent>(ent);
        cine.Target = target;
        cine.Start = _timing.CurTime;
        cine.End = _timing.CurTime + ent.Comp.FinisherCinematic;
        cine.Slammed = false;
        cine.Map = map;
        cine.Impact = targetPos;
        cine.NextPulse = _timing.CurTime;
        cine.NextCrackle = _timing.CurTime;

        var dur = Math.Max(0.05, (cine.End - cine.Start).TotalSeconds);
        var charge = EnsureComp<DragonRageFinisherChargeComponent>(target);
        charge.Start = cine.Start;
        charge.Bake = cine.Start + TimeSpan.FromSeconds(dur * DragonRageFinisherTimeline.BakeAt);
        charge.End = cine.End;
        Dirty(target, charge);

        // Hold the victim in place for the charge (stun, no knockdown until the bake).
        PinFinisherVictim(target, cine.End - cine.Start);

        var at = new MapCoordinates(targetPos, map);
        SpawnAttachedFinisherFx("DragonRageFinisherGlow", target);
        for (var i = 0; i < 4; i++)
        {
            SpawnAttachedFinisherFx(i % 2 == 0 ? "DragonRageFinisherArc" : "DragonRageFinisherSpark", target);
        }

        _audio.PlayPvs(ent.Comp.CrackleSound, target);
        _popup.PopupEntity(Loc.GetString("dragon-rage-finisher-charge-self",
            ("target", Identity.Entity(target, EntityManager))), ent, ent, PopupType.Medium);
        _popup.PopupEntity(Loc.GetString("dragon-rage-finisher-charge",
            ("user", Identity.Entity(ent, EntityManager))), target, target, PopupType.MediumCaution);
        ComboPopup(ent, target, "dragon-rage-move-grasp-finisher");
        return true;
    }

    private void UpdateFinishers(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageFinisherCinematicComponent, DragonRageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var cine, out var rage, out var xform))
        {
            if (TerminatingOrDeleted(cine.Target) || cine.Map != xform.MapID)
            {
                EndFinisher((uid, cine), slammed: false);
                continue;
            }

            var t = DragonRageFinisherTimeline.Progress(now, cine.Start, cine.End);
            PinFinisherVictim(cine.Target, cine.End - now);
            PulseFinisherCharge((uid, rage), cine, t, now);

            if (!cine.Slammed && t >= DragonRageFinisherTimeline.BakeAt)
                SlamFinisher((uid, rage), cine);

            if (t < 1f && now < cine.End)
                continue;

            EndFinisher((uid, cine), slammed: true);
        }
    }

    /// <summary>Keep the victim stunned and still during the charge. Knockdown waits for the bake.</summary>
    private void PinFinisherVictim(EntityUid target, TimeSpan remaining)
    {
        if (TerminatingOrDeleted(target))
            return;
        if (remaining < TimeSpan.FromSeconds(0.05))
            remaining = TimeSpan.FromSeconds(0.05);
        _stun.TryUpdateStunDuration(target, remaining);
        if (TryComp<PhysicsComponent>(target, out var physics))
            _physics.SetLinearVelocity(target, Vector2.Zero, body: physics);
    }

    /// <summary>
    /// Discharges and crackle build up over the rise: more arcs, shorter gaps, louder crackle.
    /// Spawned on the server so every PVS client sees them.
    /// </summary>
    private void PulseFinisherCharge(Entity<DragonRageComponent> ent, DragonRageFinisherCinematicComponent cine, float t, TimeSpan now)
    {
        if (TerminatingOrDeleted(cine.Target) || cine.Slammed)
            return;

        var u = Math.Clamp(t / Math.Max(0.01f, DragonRageFinisherTimeline.BakeAt), 0f, 1f);
        var pulseGap = 0.16f - 0.12f * u * u;
        var crackleGap = 0.22f - 0.16f * u;
        var arcs = 1 + (int) (u * 4f);

        if (now >= cine.NextPulse)
        {
            cine.NextPulse = now + TimeSpan.FromSeconds(Math.Max(0.03f, pulseGap));
            for (var i = 0; i < arcs; i++)
            {
                var proto = i == 0 || _random.Prob(0.55f) ? "DragonRageFinisherArc" : "DragonRageFinisherSpark";
                SpawnAttachedFinisherFx(proto, cine.Target);
            }
        }

        if (now >= cine.NextCrackle)
        {
            cine.NextCrackle = now + TimeSpan.FromSeconds(Math.Max(0.05f, crackleGap));
            _audio.PlayPvs(ent.Comp.CrackleSound, cine.Target);
        }
    }

    private void SpawnAttachedFinisherFx(string proto, EntityUid target)
    {
        if (TerminatingOrDeleted(target))
            return;
        var fx = SpawnAttachedTo(proto, Transform(target).Coordinates);
        _transform.SetParent(fx, target);
        _transform.SetLocalPosition(fx, _random.NextVector2(0f, 0.25f));
        _transform.SetWorldRotation(fx, _random.NextAngle());
    }

    private void SlamFinisher(Entity<DragonRageComponent> ent, DragonRageFinisherCinematicComponent cine)
    {
        cine.Slammed = true;
        var target = cine.Target;
        var map = cine.Map;
        var impact = TerminatingOrDeleted(target) ? cine.Impact : _transform.GetWorldPosition(target);
        cine.Impact = impact;
        var at = new MapCoordinates(impact, map);

        // A small, weak energy pop — not a structural explosion. Floor pry / bystander throw stay below.
        Spawn(ent.Comp.FinisherBake, at);
        Spawn("DragonRageFinisherAsh", at);
        Spawn(ent.Comp.DashHitEffect, at);
        for (var i = 0; i < 8; i++)
        {
            var mote = Spawn(ent.Comp.ReactionParticle, new MapCoordinates(impact + _random.NextVector2(0.15f, 0.9f), map));
            _transform.SetWorldRotation(mote, _random.NextAngle());
        }

        if (!TerminatingOrDeleted(target))
        {
            var smoke = SpawnAttachedTo(ent.Comp.FinisherSmoke, Transform(target).Coordinates);
            _transform.SetParent(smoke, target);
            _transform.SetLocalPosition(smoke, Vector2.Zero);

            var scorch = EnsureComp<DragonRageScorchedComponent>(target);
            scorch.End = _timing.CurTime + ent.Comp.FinisherScorch;
            var overlay = SpawnAttachedTo("DragonRageFinisherScorch", Transform(target).Coordinates);
            _transform.SetParent(overlay, target);
            _transform.SetLocalPosition(overlay, Vector2.Zero);
            scorch.Overlay = overlay;
            Dirty(target, scorch);

            if (_mobState.IsAlive(target))
            {
                ShockEveryPart(ent, target, ent.Comp.FinisherShock, pierceArmor: true);
                _stun.TryKnockdown(target, ent.Comp.FinisherKnockdown, refresh: true, autoStand: false, drop: true, force: true);
                _standing.Down(target, playSound: false, dropHeldItems: true, force: true);
                if (TryComp<PhysicsComponent>(target, out var physics))
                    _physics.SetLinearVelocity(target, Vector2.Zero, body: physics);
            }
        }

        HealUser(ent, ent.Comp.FinisherHeal);

        PryImpactFloor(ent, impact, map, FinisherPryRadius);

        var origin = new MapCoordinates(impact, map);
        // Query a little past 3 tiles so Chebyshev corners of a 3-tile radius are not missed
        // by a Euclidean lookup, then keep anyone who is still inside that radius (or almost).
        var throwRange = ent.Comp.FinisherThrowRadius + 1.0f;
        foreach (var other in _lookup.GetEntitiesInRange<MobStateComponent>(origin, throwRange))
        {
            if (other.Owner == ent.Owner || other.Owner == target)
                continue;
            // Anyone not dead (crit included): IsAlive skipped people already in crit and they stayed put.
            if (_mobState.IsDead(other))
                continue;
            var pos = _transform.GetWorldPosition(other);
            var away = pos - impact;
            var dist = away.Length();
            if (dist > ent.Comp.FinisherThrowRadius + 0.55f)
                continue;
            if (away.LengthSquared() < 0.01f)
                away = _random.NextAngle().ToWorldVec();
            away = Vector2.Normalize(away);
            StopPullsOn(other.Owner);
            _stun.TryKnockdown(other.Owner, TimeSpan.FromSeconds(1.2), refresh: true, autoStand: true, drop: false);
            Launch(other.Owner, away, ent.Comp.FinisherThrow, TimeSpan.FromSeconds(0.5));
            _throwing.TryThrow(other.Owner, away * ent.Comp.FinisherThrow, 10f, ent, doSpin: true);
        }

        ShakeNear(origin, trauma: 0.65f, range: 8f);
        _audio.PlayPvs(ent.Comp.DashSound, target);
        _audio.PlayPvs(ent.Comp.CrackleSound, target);
    }

    private void EndFinisher(Entity<DragonRageFinisherCinematicComponent> ent, bool slammed)
    {
        if (!slammed && !ent.Comp.Slammed && TryComp<DragonRageComponent>(ent, out var rage)
            && !TerminatingOrDeleted(ent.Comp.Target) && _mobState.IsAlive(ent.Comp.Target))
        {
            SlamFinisher((ent, rage), ent.Comp);
        }

        if (!TerminatingOrDeleted(ent.Comp.Target))
            RemComp<DragonRageFinisherChargeComponent>(ent.Comp.Target);

        StopPullsOn(ent);
        if (!TerminatingOrDeleted(ent.Comp.Target))
            StopPullsOn(ent.Comp.Target);

        // RemComp, not deferred: CanUseSkill and the next variation (V1 after a finisher)
        // must not be blocked by a leftover cinematic for the rest of the tick.
        ResetComboBuffer(ent);
        RemComp<DragonRageFinisherCinematicComponent>(ent);
    }

    private void OnFinisherShutdown(Entity<DragonRageFinisherCinematicComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent.Comp.Target))
            RemComp<DragonRageFinisherChargeComponent>(ent.Comp.Target);
    }

    private void UpdateScorched(TimeSpan now)
    {
        var query = EntityQueryEnumerator<DragonRageScorchedComponent>();
        var ended = new List<EntityUid>();
        while (query.MoveNext(out var uid, out var scorch))
        {
            if (TerminatingOrDeleted(uid) || now >= scorch.End)
                ended.Add(uid);
        }
        foreach (var uid in ended)
        {
            if (TryComp<DragonRageScorchedComponent>(uid, out var scorch)
                && scorch.Overlay is { } overlay && !TerminatingOrDeleted(overlay))
                QueueDel(overlay);
            RemComp<DragonRageScorchedComponent>(uid);
        }
    }


    private void HealUser(EntityUid user, float amount)
    {
        if (!TryComp<DamageableComponent>(user, out var damageable) || amount <= 0f)
            return;

        var leftover = FixedPoint2.New(amount);
        var heal = new DamageSpecifier();
        // Prefer the everyday combat types first, then anything else that is actually on him.
        var order = new[] { "Blunt", "Slash", "Piercing", "Heat", "Shock", "Asphyxiation", "Poison", "Bloodloss", "Cold", "Caustic" };
        void Take(string type, FixedPoint2 have)
        {
            if (leftover <= 0 || have <= 0)
                return;
            var chunk = FixedPoint2.Min(have, leftover);
            heal.DamageDict[type] = -chunk;
            leftover -= chunk;
        }

        foreach (var type in order)
        {
            if (damageable.Damage.DamageDict.TryGetValue(type, out var have))
                Take(type, have);
        }

        foreach (var (type, have) in damageable.Damage.DamageDict)
        {
            if (!heal.DamageDict.ContainsKey(type))
                Take(type, have);
        }

        if (heal.DamageDict.Count == 0)
            return;

        _damageable.TryChangeDamage(user, heal, ignoreResistances: true, canMiss: false,
            targetPart: Content.Shared._Shitmed.Targeting.TargetBodyPart.All,
            splitDamage: SplitDamageBehavior.SplitEnsureAllOrganic);
    }

    /// <summary>
    /// Pry the top floor layer in a Chebyshev radius around the impact, like a crowbar: the tile
    /// becomes whatever was under it (almost always plating). Tiles that are already plating, that
    /// sit under a wall, or whose next layer would be space or lattice are left alone. Spawned
    /// floor-tile items are thrown outward; energy particles still play on every attempted tile.
    /// </summary>
    private void PryImpactFloor(Entity<DragonRageComponent> ent, Vector2 impact, MapId map, int radius)
    {
        if (Transform(ent).GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        var center = _map.TileIndicesFor(gridUid, grid, _transform.ToCoordinates(gridUid, new MapCoordinates(impact, map)));
        for (var dx = -radius; dx <= radius; dx++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                var indices = center + new Vector2i(dx, dy);
                var tileCenter = _transform.ToMapCoordinates(_map.GridTileToLocal(gridUid, grid, indices)).Position;
                Spawn(ent.Comp.ReactionParticle, new MapCoordinates(tileCenter + _random.NextVector2(0.05f, 0.25f), map));

                if (!TryPrySafeFloorTile(gridUid, grid, indices, out var item))
                    continue;

                var away = new Vector2(dx, dy);
                if (away.LengthSquared() < 0.01f)
                    away = _random.NextAngle().ToWorldVec();
                away = Vector2.Normalize(away);
                if (item is { } dropped && !TerminatingOrDeleted(dropped))
                {
                    // Chaotic debris: 4–8 tiles, mixed speed and spin.
                    var distance = 4f + _random.NextFloat() * 4f;
                    var speed = 7f + _random.NextFloat() * 6f;
                    var dir = (away + _random.NextVector2(0.15f, 0.45f));
                    if (dir.LengthSquared() < 0.01f)
                        dir = away;
                    dir = Vector2.Normalize(dir);
                    _throwing.TryThrow(dropped, dir * distance, speed, ent, doSpin: true);
                    if (TryComp<PhysicsComponent>(dropped, out var body))
                        _physics.SetAngularVelocity(dropped, _random.NextFloat() * 24f - 12f, body: body);
                }
            }
        }
    }

    /// <summary>
    /// One crowbar-style pry of the top floor tile. Returns the dropped floor item when something
    /// was actually pried. Never opens space or lattice.
    /// </summary>
    private bool TryPrySafeFloorTile(EntityUid gridUid, MapGridComponent grid, Vector2i indices, out EntityUid? item)
    {
        item = null;
        var tileRef = _map.GetTileRef(gridUid, grid, indices);
        if (tileRef.Tile.IsEmpty)
            return false;

        var tileDef = (ContentTileDefinition) _tileDefs[tileRef.Tile.TypeId];
        if (!tileDef.CanCrowbar)
            return false;

        // Standard crowbar path: the layer underneath, or the last entry in the tile history.
        string? previousId = null;
        if (TryComp<TileHistoryComponent>(gridUid, out var history))
        {
            var chunkIndices = SharedMapSystem.GetChunkIndices(indices, TileSystem.ChunkSize);
            if (history.ChunkHistory.TryGetValue(chunkIndices, out var chunk)
                && chunk.History.TryGetValue(indices, out var stack)
                && stack.Count > 0)
            {
                previousId = stack[^1];
            }
        }
        previousId ??= tileDef.BaseTurf;

        if (string.IsNullOrEmpty(previousId) || IsSpaceOrLattice(previousId))
            return false;

        // A wall (or any other impassable anchored thing) keeps its floor.
        if (_turf.IsTileBlocked(tileRef, CollisionGroup.Impassable))
            return false;

        // Spawn the floor-tile item ourselves so we can throw it; then run the same tile change as a pry.
        if (!string.IsNullOrEmpty(tileDef.ItemDropPrototypeName))
        {
            var coords = _map.GridTileToLocal(gridUid, grid, indices)
                .Offset(_random.NextVector2(0.15f));
            item = Spawn(tileDef.ItemDropPrototypeName, _transform.ToMapCoordinates(coords));
            _transform.SetLocalRotation(item.Value, _random.NextAngle());
        }

        if (!_tiles.DeconstructTile(tileRef, spawnItem: false))
        {
            // PryTile refused after we already spawned the item (should be rare); delete the extra.
            if (item is { } spawned && !TerminatingOrDeleted(spawned))
                QueueDel(spawned);
            item = null;
            return false;
        }

        return true;
    }

    private bool IsSpaceOrLattice(string id)
    {
        if (string.IsNullOrEmpty(id) || id == "Space" || id.Contains("Lattice", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!_tileDefs.TryGetDefinition(id, out var def) || def is not ContentTileDefinition tile)
            return true;
        // Map-atmosphere tiles that aren't a station floor (space, lattice, asteroid sand holes).
        return tile.ID == "Space" || tile.ID.Contains("Lattice", StringComparison.OrdinalIgnoreCase);
    }

    #endregion
}
