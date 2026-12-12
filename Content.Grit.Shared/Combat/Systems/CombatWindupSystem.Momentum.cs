// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat.Components;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Throwing;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Grit.Shared.Combat.Systems;

// Momentum: damage and wind-up scaled by the attacker's speed towards the target and its mass; knockback.
public sealed partial class CombatWindupSystem
{
    private static readonly CombatMomentumComponent DefaultMomentum = new();

    public const float DefaultKnockback = 0.2f;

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
    /// Pushes the target away from the attacker with a short throw (server side), the way a melee-throw weapon does:
    /// the body glides the whole distance over a few tenths of a second and stops on its own, walls and other
    /// bodies stop it through normal physics.
    /// </summary>
    /// <remarks>
    /// The throw is not predicted for anybody (<c>predicted: false</c>): the attacker's client must not predict someone
    /// else's body, and the victim just receives the velocity from the server. No spin, no sound, no animation, no
    /// thrower recoil and no pushback on the attacker; nothing is dropped and nothing is damaged by the throw itself.
    /// <see cref="CombatMomentumComponent.KnockbackSpeed"/> / <see cref="CombatMomentumComponent.ExactKnockbackSpeed"/>
    /// set how fast the push is (the distance is the same either way): the speed of the throw is worked out so that the
    /// body, after landing and sliding to a stop under <see cref="CombatMomentumComponent.KnockbackFriction"/>, ends up
    /// the asked distance away (the throw system's own default friction guess is far too low for a mob on a floor tile).
    /// </remarks>
    /// <param name="exact">A fixed distance (a countering kick), only if the target can be pushed at all; thrown faster.</param>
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

        var direction = _transform.GetWorldPosition(xform) - _transform.GetWorldPosition(user);
        if (direction.LengthSquared() < 0.0001f)
            return;

        var momentum = CompOrNull<CombatMomentumComponent>(user) ?? DefaultMomentum;
        var speed = exact ? momentum.ExactKnockbackSpeed : momentum.KnockbackSpeed;
        if (speed <= 0f)
            return;

        // A longer throw is already carrying the target (the storm hammer's, a melee-throw weapon's, an earlier push):
        // a new throw would replace it and cut its flight short, the target would stop early. The bigger one wins.
        if (TryComp<ThrownItemComponent>(target, out var inFlight) && inFlight.LandTime is { } landTime &&
            landTime > _timing.CurTime + TimeSpan.FromSeconds(distance / speed))
            return;

        _throwing.TryThrow(target,
            Vector2.Normalize(direction) * distance,
            speed,
            user,
            pushbackRatio: 0f,
            friction: momentum.KnockbackFriction,
            compensateFriction: true,
            recoil: false,
            animated: false,
            playSound: false,
            doSpin: false,
            predicted: false);
    }
}
