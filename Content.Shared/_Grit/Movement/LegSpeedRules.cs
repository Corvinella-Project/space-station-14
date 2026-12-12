// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Movement.Components;

namespace Content.Shared._Grit.Movement;

/// <summary>
/// Corvinella - the rules of the leg slowdowns and of the crawl speed.
/// Every leg penalty multiplies the speed the body has at that moment (never adds up): one broken leg of two is x0.5,
/// the second one x0.5 again (walk 2.5 -> 1.25 -> 0.625).
/// </summary>
public static class LegSpeedRules
{
    /// <summary>
    /// The speed of a body that lies (crawls), for the walk and the sprint alike. Absolute: fractures, pain and
    /// missing legs do not change it.
    /// </summary>
    public const float CrawlSpeed = 1.25f;

    /// <summary>
    /// A body whose legs leave less than this share of the speed cannot stay on its feet.
    /// </summary>
    public const float ForceDownFactor = 0.2f;

    /// <summary>
    /// Speed multiplier of one leg that works at <paramref name="contribution"/> (1 - fine, 0 - broken, missing or
    /// paralyzed) for a body that needs <paramref name="requiredLegs"/> legs.
    /// </summary>
    public static float LegFactor(float contribution, int requiredLegs)
    {
        return 1f - (1f - Math.Clamp(contribution, 0f, 1f)) / Math.Max(1, requiredLegs);
    }

    /// <summary>
    /// Speed multiplier of the legs the body should have but doesn't.
    /// </summary>
    public static float MissingLegsFactor(int missing, int requiredLegs)
    {
        return missing <= 0 ? 1f : MathF.Pow(LegFactor(0f, requiredLegs), missing);
    }

    public static float DefaultWalk => MovementSpeedModifierComponent.DefaultBaseWalkSpeed;
    public static float DefaultSprint => MovementSpeedModifierComponent.DefaultBaseSprintSpeed;
    public static float DefaultAcceleration => MovementSpeedModifierComponent.DefaultAcceleration;
}

/// <summary>
/// Corvinella - raised on a body (by <c>MovementSpeedModifierSystem</c>) once all the speed modifiers are counted,
/// to let the crawl speed replace them with an absolute one.
/// </summary>
[ByRefEvent]
public record struct CrawlSpeedOverrideEvent(
    float BaseWalk,
    float BaseSprint,
    float WalkModifier,
    float SprintModifier,
    bool Overridden = false);
