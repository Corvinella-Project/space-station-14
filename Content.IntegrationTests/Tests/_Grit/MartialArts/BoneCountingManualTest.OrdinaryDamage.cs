// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The traumas of the bone-counting manual from ordinary damage (<see cref="OrdinaryDamageTraumaSystem"/>): the chances
/// of the three bone stages, the parts that can get each trauma, the hit filter and the combos staying as they were.
/// </summary>
public sealed partial class BoneCountingManualTest
{

    /// <summary>
    /// The test pool keeps ordinary rolls off so older tests stay deterministic. These tests turn them back on.
    /// </summary>
    private static void EnableOrdinaryRolls(IEntityManager entMan)
    {
        entMan.System<OrdinaryDamageTraumaSystem>().SuppressRolls = false;
    }

    private static void DisableOrdinaryRolls(IEntityManager entMan)
    {
        entMan.System<OrdinaryDamageTraumaSystem>().SuppressRolls = true;
    }

    private static readonly BoneSeverity[] Stages = [BoneSeverity.Damaged, BoneSeverity.Cracked, BoneSeverity.Broken];

    private static DamageSpecifier Brute(string type, float amount)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict[type] = amount;
        return damage;
    }

    /// <summary>
    /// Sets the bone of the part to the middle of the stage without any chance rolling.
    /// </summary>
    private static void SetStage(IEntityManager entMan, EntityUid body, TargetBodyPart target, BoneSeverity stage)
    {
        var part = GetPart(entMan, body, target);
        var bone = GetBone(entMan, part);
        var boneComp = entMan.GetComponent<BoneComponent>(bone);
        var special = entMan.System<SpecialTraumaSystem>();
        var previous = special.ForcedRoll;
        special.ForcedRoll = 1f;
        try
        {
            var integrity = stage switch
            {
                BoneSeverity.Damaged => 32,
                BoneSeverity.Cracked => 17,
                BoneSeverity.Broken => 5,
                _ => (int) boneComp.IntegrityCap,
            };
            entMan.System<TraumaSystem>().SetBoneIntegrity(bone, integrity, boneComp);
        }
        finally
        {
            special.ForcedRoll = previous;
        }

        Assert.That(special.GetBoneSeverity(part), Is.EqualTo(stage));
    }

    private static void Hit(IEntityManager entMan, EntityUid body, TargetBodyPart target, string type = "Blunt", float amount = 5f)
    {
        entMan.System<DamageableSystem>().TryChangeDamage(body, Brute(type, amount), ignoreResistances: true,
            targetPart: target, canMiss: false);
    }

    [Test]
    public async Task OrdinaryChancesAreTheOnesTheOwnerAsked()
    {
        await using var pair = await PoolManager.GetServerClient();
        var proto = pair.Server.ProtoMan.Index(OrdinaryDamageTraumaSystem.ChancesId);

        Assert.Multiple(() =>
        {
            Assert.That(new[] { proto.BrokenRibs.Damaged, proto.BrokenRibs.Cracked, proto.BrokenRibs.Broken },
                Is.EqualTo(new[] { 0.05f, 0.1f, 0.2f }), "broken ribs 5 / 10 / 20");
            Assert.That(new[] { proto.ShatteredJoint.Damaged, proto.ShatteredJoint.Cracked, proto.ShatteredJoint.Broken },
                Is.EqualTo(new[] { 0.05f, 0.1f, 0.2f }), "shattered joint 5 / 10 / 20");
            Assert.That(new[] { proto.CrumbledBones.Damaged, proto.CrumbledBones.Cracked, proto.CrumbledBones.Broken },
                Is.EqualTo(new[] { 0.0375f, 0.075f, 0.15f }), "crumbled bones 15 at most");
            Assert.That(proto.NeckCutChance, Is.EqualTo(0.4f));
            Assert.That(proto.MinBruteDamage, Is.EqualTo((FixedPoint2) 4));
            Assert.That(proto.BrokenRibs.Get(BoneSeverity.Normal), Is.EqualTo(0f), "a whole bone never rolls");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Every stage rolls its own chance: a roll just below it gives the trauma, just above it doesn't. Only the parts
    /// that can have the trauma get it.
    /// </summary>
    [Test]
    [TestCase(TargetBodyPart.Chest, SpecialTrauma.BrokenRibs)]
    [TestCase(TargetBodyPart.LeftArm, SpecialTrauma.ShatteredJoint)]
    [TestCase(TargetBodyPart.RightFoot, SpecialTrauma.ShatteredJoint)]
    [TestCase(TargetBodyPart.Chest, SpecialTrauma.CrumbledBones)]
    [TestCase(TargetBodyPart.Head, SpecialTrauma.CrumbledBones)]
    [TestCase(TargetBodyPart.Groin, SpecialTrauma.CrumbledBones)]
    [TestCase(TargetBodyPart.LeftLeg, SpecialTrauma.CrumbledBones)]
    public async Task OrdinaryHitRollsTheChanceOfTheBoneStage(TargetBodyPart aim, SpecialTrauma trauma)
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var chances = pair.Server.ProtoMan.Index(OrdinaryDamageTraumaSystem.ChancesId);

        await pair.Server.WaitAssertion(() =>
        {
            var part = GetPart(entMan, duel.Victim, aim);
            var stageChances = trauma switch
            {
                SpecialTrauma.BrokenRibs => chances.BrokenRibs,
                SpecialTrauma.ShatteredJoint => chances.ShatteredJoint,
                _ => chances.CrumbledBones,
            };

            try
            {
                EnableOrdinaryRolls(entMan);
                foreach (var stage in Stages)
                {
                    var chance = stageChances.Get(stage);

                    // Just above the chance: nothing.
                    SetStage(entMan, duel.Victim, aim, stage);
                    special.ForcedRoll = chance + 0.001f;
                    Hit(entMan, duel.Victim, aim);
                    Assert.That(special.HasTrauma(part, trauma), Is.False, $"{stage}: a roll above {chance}");

                    // Just below it: the trauma, unless the hit pushed the bone to a stage with a lower chance (it can't).
                    SetStage(entMan, duel.Victim, aim, stage);
                    special.ForcedRoll = chance - 0.001f;
                    Hit(entMan, duel.Victim, aim);
                    var after = special.GetBoneSeverity(part)!.Value;
                    Assert.That(special.HasTrauma(part, trauma), Is.EqualTo(stageChances.Get(after) > special.ForcedRoll),
                        $"{stage} (after the hit {after}): a roll below {chance}");
                    Assert.That(special.HasTrauma(part, trauma), $"{stage}: a roll below {chance} gives the trauma");
                    special.TryRemoveTrauma(part, trauma);
                }
            }
            finally
            {
                special.ForcedRoll = null;
                DisableOrdinaryRolls(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrdinaryHitGivesOnlyTheTraumasOfThePart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                EnableOrdinaryRolls(entMan);
                special.ForcedRoll = 0f; // every chance happens
                foreach (var aim in new[] { TargetBodyPart.Chest, TargetBodyPart.Head, TargetBodyPart.Groin, TargetBodyPart.LeftArm,
                             TargetBodyPart.RightHand, TargetBodyPart.LeftLeg })
                {
                    SetStage(entMan, duel.Victim, aim, BoneSeverity.Broken);
                    Hit(entMan, duel.Victim, aim);
                    var part = GetPart(entMan, duel.Victim, aim);
                    var chest = aim == TargetBodyPart.Chest;
                    var limb = aim is TargetBodyPart.LeftArm or TargetBodyPart.RightHand or TargetBodyPart.LeftLeg;
                    Assert.Multiple(() =>
                    {
                        Assert.That(special.HasTrauma(part, SpecialTrauma.BrokenRibs), Is.EqualTo(chest), $"{aim}: ribs only in the chest");
                        Assert.That(special.HasTrauma(part, SpecialTrauma.ShatteredJoint), Is.EqualTo(limb), $"{aim}: joints only in limbs");
                        Assert.That(special.HasTrauma(part, SpecialTrauma.CrumbledBones), $"{aim}: crumbled bones anywhere");
                    });
                }
            }
            finally
            {
                special.ForcedRoll = null;
                DisableOrdinaryRolls(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WholeBoneAndSmallOrNonBruteHitsRollNothing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var chest = GetPart(entMan, duel.Victim, TargetBodyPart.Chest);
            try
            {
                EnableOrdinaryRolls(entMan);
                special.ForcedRoll = 0f;

                // A whole bone.
                SetStage(entMan, duel.Victim, TargetBodyPart.Chest, BoneSeverity.Normal);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, amount: 5f);
                Assert.That(special.GetBoneSeverity(chest), Is.EqualTo(BoneSeverity.Normal));
                Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(duel.Victim), Is.False, "a whole bone");

                // Below the filter, other damage types, healing.
                SetStage(entMan, duel.Victim, TargetBodyPart.Chest, BoneSeverity.Broken);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, "Blunt", 3.5f);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, "Heat", 30f);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, "Shock", 30f);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, "Blunt", -5f);
                Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, "no brute hit of 4 or more");
                Assert.That(special.HasTrauma(chest, SpecialTrauma.CrumbledBones), Is.False);

                // Any of the brute types counts, the damage is the sum of them.
                Hit(entMan, duel.Victim, TargetBodyPart.Chest, "Slash", 5f);
                Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), "a slash counts too");
            }
            finally
            {
                special.ForcedRoll = null;
                DisableOrdinaryRolls(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrdinaryHitsDoNotStackTheTraumaOrTouchDeadBodies()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var chest = GetPart(entMan, duel.Victim, TargetBodyPart.Chest);
            try
            {
                EnableOrdinaryRolls(entMan);
                special.ForcedRoll = 0f;
                SetStage(entMan, duel.Victim, TargetBodyPart.Chest, BoneSeverity.Broken);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest);
                Hit(entMan, duel.Victim, TargetBodyPart.Chest);
                Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs));
                Assert.That(entMan.GetComponent<SpecialTraumasComponent>(chest).Any);
                Assert.That(entMan.GetComponent<SpecialTraumaBodyComponent>(duel.Victim).CrumbledChest, "one crumbled chest, not two");
                Assert.That(entMan.GetComponent<SpecialTraumaBodyComponent>(duel.Victim).CrumbledCount, Is.EqualTo(1));
            }
            finally
            {
                special.ForcedRoll = null;
                DisableOrdinaryRolls(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// The combos keep their own rules: their extra damage doesn't roll the ordinary chance, so a rib crusher on a
    /// cracked (not broken) chest gives nothing, even when every roll would succeed.
    /// </summary>
    [Test]
    public async Task ComboDamageDoesNotRollOrdinaryChances()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var chest = GetPart(entMan, duel.Victim, TargetBodyPart.Chest);
            try
            {
                EnableOrdinaryRolls(entMan);
                SetStage(entMan, duel.Victim, TargetBodyPart.Chest, BoneSeverity.Cracked);
                special.ForcedRoll = 0f;
                RibCrusher(entMan, duel);
                Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, "the combo needs a broken bone");
                Assert.That(special.HasTrauma(chest, SpecialTrauma.CrumbledBones), Is.False, "and its damage doesn't roll");
                Assert.That(entMan.System<OrdinaryDamageTraumaSystem>().SuppressRolls, Is.False, "the switch is back to what this test set");

                // On a broken bone the combo still does its own thing, once.
                special.ForcedRoll = null;
                SetStage(entMan, duel.Victim, TargetBodyPart.Chest, BoneSeverity.Broken);
                special.ForcedRoll = 0f;
                RibCrusher(entMan, duel);
                Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs));
                Assert.That(special.HasTrauma(chest, SpecialTrauma.CrumbledBones), Is.False);
            }
            finally
            {
                special.ForcedRoll = null;
                DisableOrdinaryRolls(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }
}
