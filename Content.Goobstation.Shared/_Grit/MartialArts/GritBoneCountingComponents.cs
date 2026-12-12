// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Robust.Shared.Audio;
using Robust.Shared.Serialization;

namespace Content.Goobstation.Shared._Grit.MartialArts;

/// <summary>
/// Corvinella - the HoS bone-counting manual («инструкция по пересчёту костей»): teaches <see cref="MartialArtsForms.GritBoneCounting"/>.
/// </summary>
[RegisterComponent]
public sealed partial class GrantGritBoneCountingComponent : GrantMartialArtKnowledgeComponent
{
    [DataField]
    public override MartialArtsForms MartialArtsForm { get; set; } = MartialArtsForms.GritBoneCounting;

    public override LocId? LearnMessage { get; set; } = "grit-bone-counting-success-learned";
}

/// <summary>
/// Corvinella - «дробление рёбер» (harm, harm, heavy attack): extra blunt damage to the chest, knocks the air out
/// of the lungs (stacking breath block), stamina damage and a slowdown without chest armor, broken ribs on a broken
/// chest bone.
/// </summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritRibCrusherPerformedEvent : EntityEventArgs
{
    [DataField]
    public SoundSpecifier Sound = new SoundCollectionSpecifier("BoneGone");

    /// <summary>
    /// Added to the breath block every time (stacks).
    /// </summary>
    [DataField]
    public TimeSpan BreathBlockTime = TimeSpan.FromSeconds(3);

    [DataField]
    public TimeSpan SlowdownTime = TimeSpan.FromSeconds(2);

    [DataField]
    public float SpeedModifier = 0.65f;
}

/// <summary>
/// Corvinella - «перелом сустава» (heavy attack, grab, harm): extra blunt damage to the targeted part; on an arm, hand,
/// leg or foot more blunt damage, a hand also loses what it holds, and a broken bone there gets a shattered joint.
/// </summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritJointBreakerPerformedEvent : EntityEventArgs
{
    [DataField]
    public SoundSpecifier Sound = new SoundCollectionSpecifier("BoneGone");

    /// <summary>
    /// Added to the combo's own extra damage when the hit lands on an arm, hand, leg or foot.
    /// </summary>
    [DataField]
    public float LimbExtraDamage = 8f;
}

/// <summary>
/// Corvinella - «искатель костей» (harm, heavy attack, harm, heavy attack): extra blunt and stamina damage to the
/// targeted part, and more of both for every broken bone of the victim's body. If the bone of the targeted part itself
/// is broken, it also has a chance to crumble.
/// </summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritBoneSeekerPerformedEvent : EntityEventArgs
{
    [DataField]
    public SoundSpecifier Sound = new SoundCollectionSpecifier("BoneGone");

    /// <summary>
    /// Extra blunt damage per broken bone of the victim's body.
    /// </summary>
    [DataField]
    public float DamagePerBrokenBone = 5f;

    /// <summary>
    /// Extra stamina damage per broken bone of the victim's body.
    /// </summary>
    [DataField]
    public float StaminaPerBrokenBone = 10f;

    /// <summary>
    /// True: the per-bone bonus only counts when the bone of the targeted part itself is broken (the earlier rule).
    /// </summary>
    [DataField]
    public bool BonusNeedsBrokenAimedBone;

    /// <summary>
    /// Chance for the broken bones of the targeted part to crumble.
    /// </summary>
    [DataField]
    public float CrumbleChance = 0.15f;
}
