// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Targeting;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - raised on a body (server) when its general pain rose by at least
/// <see cref="PainStateSystem.BlackoutSpikeMin"/> in one recalculation: a blow, a damage event, a pain addition.
/// Not raised for the pain coming back from a painkiller wearing off or from the pain immunity ending.
/// </summary>
[ByRefEvent]
public readonly record struct PainSpikeEvent(FixedPoint2 Amount);

/// <summary>
/// Corvinella - raised on a body (server and client) after its limb pain was recalculated, for every limb whose
/// pain or threshold changed.
/// </summary>
[ByRefEvent]
public readonly record struct LimbPainChangedEvent(
    TargetBodyPart Limb,
    byte OldLevel,
    byte NewLevel,
    FixedPoint2 OldPain,
    FixedPoint2 NewPain);

/// <summary>
/// Corvinella - asks the server to show a personal red pain message to the body's player.
/// </summary>
[ByRefEvent]
public readonly record struct PainMessageEvent(string Message);

/// <summary>
/// Corvinella - broadcast on the client when the local player's limb pain changed (body status doll).
/// </summary>
public sealed class LocalPainUpdatedEvent : EntityEventArgs;

/// <summary>
/// Corvinella - pain thresholds of every limb kind, in absolute pain units of that limb.
/// </summary>
public static class LimbPainThresholds
{
    private static readonly FixedPoint2[] Arm = { 30, 50, 70 };
    private static readonly FixedPoint2[] Hand = { 25, 40, 55 };
    private static readonly FixedPoint2[] Torso = { 40, 70, 90 };
    private static readonly FixedPoint2[] Leg = { 35, 50, 70 };
    private static readonly FixedPoint2[] Foot = { 30, 45, 55 };

    public static FixedPoint2[] For(TargetBodyPart limb)
    {
        return limb switch
        {
            TargetBodyPart.LeftArm or TargetBodyPart.RightArm => Arm,
            TargetBodyPart.LeftHand or TargetBodyPart.RightHand => Hand,
            TargetBodyPart.LeftLeg or TargetBodyPart.RightLeg => Leg,
            TargetBodyPart.LeftFoot or TargetBodyPart.RightFoot => Foot,
            _ => Torso,
        };
    }

    public static byte LevelOf(TargetBodyPart limb, FixedPoint2 pain)
    {
        var thresholds = For(limb);
        byte level = 0;
        for (var i = 0; i < thresholds.Length; i++)
        {
            if (pain >= thresholds[i])
                level = (byte) (i + 1);
        }

        return level;
    }

    /// <summary>
    /// Locale key suffix of a limb, used for the "pain in the ..." messages.
    /// </summary>
    public static string LocName(TargetBodyPart limb)
    {
        return limb switch
        {
            TargetBodyPart.Head => "head",
            TargetBodyPart.Chest => "chest",
            TargetBodyPart.Groin => "groin",
            TargetBodyPart.LeftArm => "left-arm",
            TargetBodyPart.RightArm => "right-arm",
            TargetBodyPart.LeftHand => "left-hand",
            TargetBodyPart.RightHand => "right-hand",
            TargetBodyPart.LeftLeg => "left-leg",
            TargetBodyPart.RightLeg => "right-leg",
            TargetBodyPart.LeftFoot => "left-foot",
            TargetBodyPart.RightFoot => "right-foot",
            _ => "chest",
        };
    }

    public static readonly TargetBodyPart[] Limbs =
    {
        TargetBodyPart.Head, TargetBodyPart.Chest, TargetBodyPart.Groin,
        TargetBodyPart.LeftArm, TargetBodyPart.RightArm, TargetBodyPart.LeftHand, TargetBodyPart.RightHand,
        TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg, TargetBodyPart.LeftFoot, TargetBodyPart.RightFoot,
    };
}
