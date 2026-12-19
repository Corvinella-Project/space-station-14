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
    /// The lowest speed of a crawling body (walk and sprint), absolute tiles per second. The crawl speed itself is the
    /// normal dynamic speed; it is only raised to this floor when the modifiers would bring it lower.
    /// </summary>
    public const float MinCrawlSpeed = 0.6f;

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
/// to apply the crawl speed floor and the no-limb rule.
/// </summary>
[ByRefEvent]
public record struct CrawlSpeedLimitEvent(
    float BaseWalk,
    float BaseSprint,
    float WalkModifier,
    float SprintModifier,
    bool Adjusted = false);
