// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// Melee momentum of the attacker: speed towards the target and body mass scale the damage of its hits,
/// and mass scales how long its wind-ups take. All numbers are tunable per mob prototype.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CombatMomentumComponent : Component
{
    // --- speed (only the velocity component towards the target, at the moment the hit resolves) ---

    /// <summary>At or below this speed towards the target (tiles/s, ~walk speed) there is no bonus.</summary>
    [DataField, AutoNetworkedField]
    public float SpeedBonusStart = 2.5f;

    /// <summary>Speed towards the target (tiles/s, ~sprint) at which the speed bonus is full.</summary>
    [DataField, AutoNetworkedField]
    public float SpeedBonusFull = 4.5f;

    /// <summary>Full speed bonus (0.15 = +15%), grows linearly from <see cref="SpeedBonusStart"/>.</summary>
    [DataField, AutoNetworkedField]
    public float MaxSpeedBonus = 0.15f;

    /// <summary>Bonus when moving away from the target (negative = penalty).</summary>
    [DataField, AutoNetworkedField]
    public float AwayBonus = -0.10f;

    /// <summary>Moving away faster than this (tiles/s) counts as moving away; slower drift is ignored.</summary>
    [DataField, AutoNetworkedField]
    public float AwaySpeedThreshold = 0.5f;

    // --- mass ---

    /// <summary>Mass (kg) with no bonus: a baseline human (density 185, radius 0.35).</summary>
    [DataField, AutoNetworkedField]
    public float BaselineMass = 71.2f;

    /// <summary>Mass bonus = (mass / baseline - 1) * this.</summary>
    [DataField, AutoNetworkedField]
    public float MassBonusFactor = 0.5f;

    [DataField, AutoNetworkedField]
    public float MinMassBonus = -0.15f;

    [DataField, AutoNetworkedField]
    public float MaxMassBonus = 0.20f;

    /// <summary>Cap of speed + mass bonus together.</summary>
    [DataField, AutoNetworkedField]
    public float MaxTotalBonus = 0.30f;

    /// <summary>Damage types getting the full bonus.</summary>
    [DataField, AutoNetworkedField]
    public List<string> FullTypes = new() { "Blunt" };

    /// <summary>Damage types getting <see cref="PartialFactor"/> of the bonus.</summary>
    [DataField, AutoNetworkedField]
    public List<string> PartialTypes = new() { "Slash", "Piercing" };

    [DataField, AutoNetworkedField]
    public float PartialFactor = 0.5f;

    // --- knockback: base (weapon / kick) x clamp(attacker mass / target mass) x (1 + speed bonus) ---

    [DataField, AutoNetworkedField]
    public float KnockbackMinMassRatio = 0.5f;

    [DataField, AutoNetworkedField]
    public float KnockbackMaxMassRatio = 2f;

    /// <summary>Targets heavier than this (kg) are never pushed.</summary>
    [DataField, AutoNetworkedField]
    public float KnockbackMaxTargetMass = 400f;

    /// <summary>
    /// How fast a normal knockback (punch, kick, shove, shield bash) throws the target, in tiles per second.
    /// Only the speed: the distance is the knockback distance above, friction is compensated for.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float KnockbackSpeed = 10f;

    /// <summary>
    /// How fast a pushed mob slows down once it has landed (1 / s), used to work out the throw speed so the push covers
    /// the asked distance. A standing mob on an ordinary floor tile decays at about 30 (tile friction x 8 x the mob's own
    /// 2.5); slick or rough floors change the real value a little, the distance then comes out a little longer or shorter.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float KnockbackFriction = 30f;

    /// <summary>The same for the fixed-distance knockbacks of a countering kick / bash: a sharper, faster push.</summary>
    [DataField, AutoNetworkedField]
    public float ExactKnockbackSpeed = 14f;

    // --- wind-up time by mass ---

    /// <summary>Wind-up multiplier = 1 + (mass / baseline - 1) * this. Lighter bodies swing sooner.</summary>
    [DataField, AutoNetworkedField]
    public float WindupMassFactor = 0.4f;

    [DataField, AutoNetworkedField]
    public float MinWindupMultiplier = 0.85f;

    [DataField, AutoNetworkedField]
    public float MaxWindupMultiplier = 1.15f;
}
