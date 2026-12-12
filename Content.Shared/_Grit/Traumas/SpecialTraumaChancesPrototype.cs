// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Robust.Shared.Prototypes;

namespace Content.Shared._Grit.Traumas;

/// <summary>
/// Corvinella - the chances of the special traumas that do not come from a martial art combo:
/// <list type="bullet">
/// <item>ordinary damage: broken ribs, a shattered joint and crumbled bones can happen from any hit that deals
/// enough brute damage to a body part, the chance depends on the damage stage of the bone of that part after the hit;</item>
/// <item>a cut throat from two «Тяжёлая атака» in a row with a knife.</item>
/// </list>
/// The one prototype used by <see cref="OrdinaryDamageTraumaSystem"/> and the cut throat of a power attack is <see cref="OrdinaryDamageTraumaSystem.ChancesId"/>.
/// </summary>
[Prototype]
public sealed partial class SpecialTraumaChancesPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// A hit rolls the ordinary chances only if it deals at least this much brute damage (Blunt + Slash + Piercing,
    /// without healing) to one body part. Filters out the tiny damage over time.
    /// </summary>
    [DataField]
    public FixedPoint2 MinBruteDamage = 4;

    /// <summary>
    /// Broken ribs (the chest only).
    /// </summary>
    [DataField]
    public BoneStageChances BrokenRibs = new() { Damaged = 0.05f, Cracked = 0.1f, Broken = 0.2f };

    /// <summary>
    /// Shattered joint (an arm, a hand, a leg or a foot only).
    /// </summary>
    [DataField]
    public BoneStageChances ShatteredJoint = new() { Damaged = 0.05f, Cracked = 0.1f, Broken = 0.2f };

    /// <summary>
    /// Crumbled bones (any part that can have them), the same proportions with a 15% maximum.
    /// </summary>
    [DataField]
    public BoneStageChances CrumbledBones = new() { Damaged = 0.0375f, Cracked = 0.075f, Broken = 0.15f };

    /// <summary>
    /// The chance of a cut throat when the second «Тяжёлая атака» in a row with a knife lands on the head.
    /// </summary>
    [DataField]
    public float NeckCutChance = 0.4f;

    /// <summary>
    /// The second «Тяжёлая атака» has to land within this time after the first one, or the series starts over.
    /// </summary>
    [DataField]
    public TimeSpan NeckCutWindow = TimeSpan.FromSeconds(8);
}

/// <summary>
/// Corvinella - a chance for each damage stage of a bone: the first stage is <see cref="BoneSeverity.Damaged"/>, the
/// second <see cref="BoneSeverity.Cracked"/>, the third <see cref="BoneSeverity.Broken"/>. A whole bone has no chance.
/// </summary>
[DataDefinition]
public sealed partial class BoneStageChances
{
    [DataField]
    public float Damaged;

    [DataField]
    public float Cracked;

    [DataField]
    public float Broken;

    public float Get(BoneSeverity severity)
    {
        return severity switch
        {
            BoneSeverity.Damaged => Damaged,
            BoneSeverity.Cracked => Cracked,
            BoneSeverity.Broken => Broken,
            _ => 0f,
        };
    }
}
