// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat.Components;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Grit.Shared.Combat.Systems;

// Momentum: damage and wind-up scaled by the attacker's speed towards the target and its mass; knockback.
public sealed partial class CombatWindupSystem
{
    private static readonly CombatMomentumComponent DefaultMomentum = new();

    public const float DefaultKnockback = 0.2f;

    private const float KnockbackClearance = 0.35f;

    private float RelativeMass(EntityUid user, CombatMomentumComponent momentum)
    {
        if (!TryComp<PhysicsComponent>(user, out var physics) || momentum.BaselineMass <= 0f || physics.Mass <= 0f)
            return 0f;

        return physics.Mass / momentum.BaselineMass - 1f;
    }

    /// <summary>Running at the target: up to +15 %; backing off from it: -10 %.</summary>
    public float GetMomentumSpeedBonus(EntityUid user, EntityUid target, CombatMomentumComponent? momentum = null)
    {
        if (!Resolve(user, ref momentum, false))
            return 0f;

        var direction = _transform.GetWorldPosition(target) - _transform.GetWorldPosition(user);
        if (direction.LengthSquared() < 0.0001f)
            return 0f;

        var towards = Vector2.Dot(_physics.GetMapLinearVelocity(user), Vector2.Normalize(direction));
        if (towards <= -momentum.AwaySpeedThreshold)
            return momentum.AwayBonus;

        var span = momentum.SpeedBonusFull - momentum.SpeedBonusStart;
        if (span <= 0f)
            return towards >= momentum.SpeedBonusFull ? momentum.MaxSpeedBonus : 0f;

        return Math.Clamp((towards - momentum.SpeedBonusStart) / span, 0f, 1f) * momentum.MaxSpeedBonus;
    }

    public float GetMomentumMassBonus(EntityUid user, CombatMomentumComponent? momentum = null)
    {
        if (!Resolve(user, ref momentum, false))
            return 0f;

        return Math.Clamp(RelativeMass(user, momentum) * momentum.MassBonusFactor, momentum.MinMassBonus, momentum.MaxMassBonus);
    }

    public float GetMomentumBonus(EntityUid user, EntityUid target, CombatMomentumComponent? momentum = null)
    {
        if (!Resolve(user, ref momentum, false))
            return 0f;

        var total = GetMomentumSpeedBonus(user, target, momentum) + GetMomentumMassBonus(user, momentum);
        return MathF.Min(total, momentum.MaxTotalBonus);
    }

    public float GetWindupMassMultiplier(EntityUid user, CombatMomentumComponent? momentum = null)
    {
        if (!Resolve(user, ref momentum, false))
            return 1f;

        return Math.Clamp(1f + RelativeMass(user, momentum) * momentum.WindupMassFactor,
            momentum.MinWindupMultiplier, momentum.MaxWindupMultiplier);
    }

    /// <summary>Full bonus for Blunt, half for Slash / Piercing, nothing for the rest.</summary>
    private DamageSpecifier ApplyMomentumOnly(EntityUid user, EntityUid target, DamageSpecifier damage)
    {
        if (!TryComp<CombatMomentumComponent>(user, out var momentum) || user == target)
            return damage;

        var bonus = GetMomentumBonus(user, target, momentum);
        if (MathF.Abs(bonus) < 0.0001f)
            return damage;

        var result = new DamageSpecifier(damage);
        foreach (var type in damage.DamageDict.Keys)
        {
            float factor;
            if (momentum.FullTypes.Contains(type))
                factor = 1f + bonus;
            else if (momentum.PartialTypes.Contains(type))
                factor = 1f + bonus * momentum.PartialFactor;
            else
                continue;

            var value = result.DamageDict[type];
            if (value > FixedPoint2.Zero) // don't touch healing
                result.DamageDict[type] = value * factor;
        }

        return result;
    }

    public float GetKnockbackDistance(EntityUid user, EntityUid target, float baseDistance, float multiplier = 1f)
    {
        if (baseDistance <= 0f || multiplier <= 0f || user == target || HasComp<MeleeWindupExemptComponent>(user))
            return 0f;

        if (!TryComp(target, out TransformComponent? xform) || xform.Anchored)
            return 0f;

        if (TryComp<BuckleComponent>(target, out var buckle) && buckle.Buckled)
            return 0f;

        if (!TryComp<PhysicsComponent>(target, out var targetPhysics) || targetPhysics.BodyType == BodyType.Static)
            return 0f;

        var momentum = CompOrNull<CombatMomentumComponent>(user) ?? DefaultMomentum;
        var targetMass = targetPhysics.Mass;
        if (targetMass > momentum.KnockbackMaxTargetMass)
            return 0f;

        var userMass = CompOrNull<PhysicsComponent>(user)?.Mass ?? 0f;
        var ratio = targetMass > 0f && userMass > 0f ? userMass / targetMass : 1f;
        ratio = Math.Clamp(ratio, momentum.KnockbackMinMassRatio, momentum.KnockbackMaxMassRatio);

        var speedBonus = HasComp<CombatMomentumComponent>(user) ? GetMomentumSpeedBonus(user, target) : 0f;
        return baseDistance * ratio * (1f + speedBonus) * multiplier;
    }

    /// <summary>
    /// Pushes the target away from the attacker, at once (server side). Stops short of walls, tables and other mobs.
    /// </summary>
    /// <remarks>
    /// One move in one tick: a slide over several ticks reached the victim's own (predicted) client as a step per
    /// server state, so a moving victim was pushed in jerks.
    /// </remarks>
    /// <param name="exact">A fixed distance (a countering kick), only if the target can be pushed at all.</param>
    public void ApplyCombatKnockback(EntityUid user, EntityUid target, float baseDistance, float multiplier = 1f, bool exact = false)
    {
        if (_net.IsClient)
            return;

        var distance = exact
            ? (GetKnockbackDistance(user, target, 1f) > 0f ? baseDistance * multiplier : 0f)
            : GetKnockbackDistance(user, target, baseDistance, multiplier);

        if (distance < 0.01f)
            return;

        if (!TryComp(target, out TransformComponent? xform) || xform.Anchored || xform.MapID == MapId.Nullspace)
            return;

        var pos = _transform.GetWorldPosition(xform);
        var direction = pos - _transform.GetWorldPosition(user);
        if (direction.LengthSquared() < 0.0001f)
            return;

        direction = Vector2.Normalize(direction);

        // Stop at walls, tables, other mobs: whatever this body collides with.
        var allowed = distance;
        var mask = 0;
        if (TryComp<FixturesComponent>(target, out var fixtures))
        {
            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (fixture.Hard)
                    mask |= fixture.CollisionMask;
            }
        }

        if (mask != 0)
        {
            var ray = new CollisionRay(pos, direction, mask);
            foreach (var hit in _physics.IntersectRay(xform.MapID, ray, distance + KnockbackClearance, target, false))
            {
                allowed = MathF.Min(allowed, MathF.Max(0f, hit.Distance - KnockbackClearance));
            }
        }

        if (allowed > 0.001f)
            _transform.SetWorldPosition(target, pos + direction * allowed);
    }
}
