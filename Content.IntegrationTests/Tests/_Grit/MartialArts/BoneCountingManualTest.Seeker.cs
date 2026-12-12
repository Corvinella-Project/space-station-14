// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared._Grit.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.IntegrationTests.Pair;
using Content.Shared._Grit.Organs;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The bone-counting manual (commit C): the bone seeker combo (harm, heavy attack, harm, heavy attack), the crumbled
/// bones trauma it can leave on a broken bone and the surgery that treats it.
/// </summary>
public sealed partial class BoneCountingManualTest
{
    private static readonly ComboAttackType[] SeekerAttacks =
        [ComboAttackType.Harm, ComboAttackType.Heavy, ComboAttackType.Harm, ComboAttackType.Heavy];

    /// <summary>
    /// Harm, heavy attack, harm, heavy attack - aimed at <paramref name="aim"/>, the crumble roll forced to <paramref name="roll"/>.
    /// </summary>
    private static void BoneSeeker(IEntityManager entMan, Duel duel, TargetBodyPart aim, float roll = 1f, int hits = 4)
    {
        entMan.GetComponent<TargetingComponent>(duel.Attacker).Target = aim;
        var special = entMan.System<SpecialTraumaSystem>();
        special.ForcedRoll = roll;
        try
        {
            foreach (var type in SeekerAttacks.Take(hits))
            {
                entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                    new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, type));
            }
        }
        finally
        {
            special.ForcedRoll = null;
        }
    }

    private static EntityUid GetOrgan(IEntityManager entMan, EntityUid body, string slot)
    {
        foreach (var (id, organ) in entMan.System<SharedBodySystem>().GetBodyOrgans(body))
        {
            if (organ.SlotId == slot)
                return id;
        }

        Assert.Fail($"No {slot} organ");
        return EntityUid.Invalid;
    }

    /// <summary>
    /// A single body alone on its tile, immune to the empty test map (no air, cold).
    /// </summary>
    private static async Task<EntityUid> SpawnLoneBody(TestPair pair)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        EntityUid body = default;
        await pair.Server.WaitPost(() =>
        {
            body = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            entMan.EnsureComponent<Content.Shared._DV.CosmicCult.Components.TemperatureImmunityComponent>(body);
        });
        await pair.RunTicksSync(10);
        return body;
    }

    [Test]
    public async Task BoneSeekerOnWholeBonesOnlyBaseDamage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;

        await pair.Server.WaitAssertion(() =>
        {
            // Nothing is broken: only the base damage.
            var before = PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest);
            var total = Blunt(entMan, duel.Victim);
            var stamina = Stamina(entMan, duel.Victim);

            BoneSeeker(entMan, duel, TargetBodyPart.Chest, hits: 3);
            Assert.That(Blunt(entMan, duel.Victim), Is.EqualTo(total), "three hits are not the combo");
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Heavy));

            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest) - before, Is.EqualTo(5f).Within(0.01f), "+5 Blunt");
                Assert.That(Blunt(entMan, duel.Victim) - total, Is.EqualTo(5f).Within(0.01f));
                Assert.That(Stamina(entMan, duel.Victim) - stamina, Is.EqualTo(10f).Within(0.01f), "+10 stamina damage");
                Assert.That(entMan.HasComponent<SpecialTraumasComponent>(GetPart(entMan, duel.Victim, TargetBodyPart.Chest)), Is.False);
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BoneSeekerCountsBrokenBonesOfOtherParts()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            // Two other bones are broken, the bone of the hit part is whole: the bonus still counts them, no crumbling.
            BreakPart(entMan, duel.Victim, TargetBodyPart.LeftLeg);
            BreakPart(entMan, duel.Victim, TargetBodyPart.RightArm);
            var before = PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest);
            var stamina = Stamina(entMan, duel.Victim);

            BoneSeeker(entMan, duel, TargetBodyPart.Chest, roll: 0f);

            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest) - before, Is.EqualTo(15f).Within(0.01f), "5 + 5 x 2");
                Assert.That(Stamina(entMan, duel.Victim) - stamina, Is.EqualTo(30f).Within(0.01f), "10 + 10 x 2");
                Assert.That(special.HasTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.Chest), SpecialTrauma.CrumbledBones),
                    Is.False, "only a broken bone of the hit part can crumble");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BoneSeekerCanBeLimitedToABrokenAimedBone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var proto = pair.Server.ProtoMan.Index<ComboPrototype>("GritBoneSeeker");
        var seeker = (GritBoneSeekerPerformedEvent) proto.ResultEvent!;

        await pair.Server.WaitAssertion(() =>
        {
            seeker.BonusNeedsBrokenAimedBone = true;
            try
            {
                BreakPart(entMan, duel.Victim, TargetBodyPart.LeftLeg);
                var before = PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest);
                BoneSeeker(entMan, duel, TargetBodyPart.Chest);
                Assert.That(PartBlunt(entMan, duel.Victim, TargetBodyPart.Chest) - before, Is.EqualTo(5f).Within(0.01f),
                    "the earlier rule: a whole aimed bone gets only the base damage");
            }
            finally
            {
                seeker.BonusNeedsBrokenAimedBone = false;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BoneSeekerCountsEveryBrokenBone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            BreakPart(entMan, duel.Victim, TargetBodyPart.LeftArm);
            BreakPart(entMan, duel.Victim, TargetBodyPart.RightLeg);
            BreakPart(entMan, duel.Victim, TargetBodyPart.Head);
            Assert.That(special.CountBrokenBones(duel.Victim), Is.EqualTo(3));

            var before = PartBlunt(entMan, duel.Victim, TargetBodyPart.LeftArm);
            var stamina = Stamina(entMan, duel.Victim);
            BoneSeeker(entMan, duel, TargetBodyPart.LeftArm, roll: 0.15f); // just misses the 15%

            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, TargetBodyPart.LeftArm) - before, Is.EqualTo(20f).Within(0.01f),
                    "5 + 5 x 3 broken bones");
                Assert.That(Stamina(entMan, duel.Victim) - stamina, Is.EqualTo(40f).Within(0.01f), "10 + 10 x 3");
                Assert.That(special.HasTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.LeftArm), SpecialTrauma.CrumbledBones),
                    Is.False, "the roll missed");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    [TestCase(TargetBodyPart.RightHand)]
    [TestCase(TargetBodyPart.Groin)]
    [TestCase(TargetBodyPart.Chest)]
    public async Task BoneSeekerCrumblesABrokenBone(TargetBodyPart aim)
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            BreakPart(entMan, duel.Victim, aim);
            BoneSeeker(entMan, duel, aim, roll: 0.14f);
            var part = GetPart(entMan, duel.Victim, aim);
            Assert.That(special.HasTrauma(part, SpecialTrauma.CrumbledBones), "the 15% roll hit");
            Assert.That(special.HasBoneRepairBlock(part), "blocks the bone repair");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrumbledArmBlocksTheHandAndHurts()
    {
        await using var pair = await PoolManager.GetServerClient();
        var body = await SpawnLoneBody(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var hands = entMan.System<SharedHandsSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.LeftArm), SpecialTrauma.CrumbledBones));
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.RightHand), SpecialTrauma.CrumbledBones));
        });
        await pair.RunTicksSync(5);

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var location in new[] { HandLocation.Left, HandLocation.Right })
            {
                Assert.That(hands.TryGetHeldItem(body, HandOf(entMan, body, location)!, out var held), $"{location} hand blocked");
                Assert.That(entMan.HasComponent<VirtualItemComponent>(held));
            }

            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo((FixedPoint2) 80), "40 pain per part");

            special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.LeftArm), SpecialTrauma.CrumbledBones);
            special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.RightHand), SpecialTrauma.CrumbledBones);
        });
        await pair.RunTicksSync(5);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(hands.TryGetHeldItem(body, HandOf(entMan, body, HandLocation.Left)!, out _), Is.False);
            Assert.That(hands.TryGetHeldItem(body, HandOf(entMan, body, HandLocation.Right)!, out _), Is.False);
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo(FixedPoint2.Zero));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrumbledLegsSlowAndDropTheBody()
    {
        await using var pair = await PoolManager.GetServerClient();
        var body = await SpawnLoneBody(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var standing = entMan.System<StandingStateSystem>();

        float speed = 0;
        await pair.Server.WaitAssertion(() =>
        {
            speed = Speed(entMan, body);
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.LeftLeg), SpecialTrauma.CrumbledBones));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<SpecialTraumaBodyComponent>(body);
            Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(comp), Is.EqualTo(0.5f).Within(0.001f), "one leg: -50%");
            // The constant pain of the trauma slows on its own, so the real speed is at most that.
            Assert.That(Speed(entMan, body), Is.LessThanOrEqualTo(speed * 0.5f + 0.01f));
            Assert.That(standing.IsDown(body), Is.False, "one leg: still standing");

            // The foot of the other leg counts as that leg.
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.RightFoot), SpecialTrauma.CrumbledBones));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<SpecialTraumaBodyComponent>(body);
            Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(comp), Is.EqualTo(0.25f).Within(0.001f), "x0.5 x0.5");
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), "both legs are out");
            Assert.That(standing.IsDown(body), "the body falls");
        });

        await pair.Server.WaitRunTicks(30 * 4);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(standing.IsDown(body), "still down");
            Assert.That(standing.Stand(body), Is.False, "can't stand up");
            Assert.That(special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.RightFoot), SpecialTrauma.CrumbledBones));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), Is.False, "one leg left");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrumbledGroinDropsButLetsStandUp()
    {
        await using var pair = await PoolManager.GetServerClient();
        var body = await SpawnLoneBody(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var standing = entMan.System<StandingStateSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.Groin), SpecialTrauma.CrumbledBones));
            Assert.That(standing.IsDown(body), "the body falls");
            var comp = entMan.GetComponent<SpecialTraumaBodyComponent>(body);
            Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(comp), Is.EqualTo(0.6f).Within(0.001f), "-40%");
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), Is.False);
        });

        // After the 2 s knockdown it can get up (the stand do-after is 2 s more).
        await pair.Server.WaitRunTicks(30 * 3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), Is.False);
            var stun = entMan.System<Content.Shared.Stunnable.SharedStunSystem>();
            if (entMan.TryGetComponent<Content.Shared.Stunnable.KnockedDownComponent>(body, out var knocked))
            {
                if (knocked.DoAfterId == null)
                    Assert.That(stun.TryStanding(body), "can stand up");
            }
            else if (standing.IsDown(body))
                Assert.That(standing.Stand(body), "can stand up");
        });
        await pair.Server.WaitRunTicks(30 * 3);
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(standing.IsDown(body), Is.False, "stood up again");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrumbledHeadSleepsAndHurtsBrainAndEyes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var body = await SpawnLoneBody(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var brain = GetOrgan(entMan, body, "brain");
            var eyes = GetOrgan(entMan, body, "eyes");
            var heart = GetOrgan(entMan, body, "heart");
            Assert.That(special.GetOrganDamageMultiplier(brain), Is.EqualTo(1f));

            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.Head), SpecialTrauma.CrumbledBones));
            Assert.Multiple(() =>
            {
                Assert.That(entMan.System<StatusEffectsSystem>().HasStatusEffect(body, SpecialTraumaSystem.ForcedSleepEffect),
                    "falls asleep");
                Assert.That(special.GetOrganDamageMultiplier(brain), Is.EqualTo(1.5f));
                Assert.That(special.GetOrganDamageMultiplier(eyes), Is.EqualTo(1.5f));
                Assert.That(special.GetOrganDamageMultiplier(heart), Is.EqualTo(1f), "the head does not touch the other organs");
                Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(entMan.GetComponent<SpecialTraumaBodyComponent>(body)),
                    Is.EqualTo(1f));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrumbledChestSlowsAndHurtsTheOtherOrgans()
    {
        await using var pair = await PoolManager.GetServerClient();
        var body = await SpawnLoneBody(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var protoMan = pair.Server.ResolveDependency<IPrototypeManager>();

        await pair.Server.WaitAssertion(() =>
        {
            var chest = GetPart(entMan, body, TargetBodyPart.Chest);
            var heart = GetOrgan(entMan, body, "heart");
            var brain = GetOrgan(entMan, body, "brain");
            Assert.That(special.TryAddTrauma(chest, SpecialTrauma.CrumbledBones));
            Assert.Multiple(() =>
            {
                Assert.That(special.GetOrganDamageMultiplier(heart), Is.EqualTo(1.5f));
                Assert.That(special.GetOrganDamageMultiplier(brain), Is.EqualTo(1f));
                Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(entMan.GetComponent<SpecialTraumaBodyComponent>(body)),
                    Is.EqualTo(0.7f).Within(0.001f), "-30%");
            });

            // Through the real organ damage path: 1.5x the usual loss.
            var blunt = protoMan.Index<DamageTypePrototype>("Blunt");
            entMan.System<DamageableSystem>().TryChangeDamage(body, new DamageSpecifier(blunt, 5), true,
                targetPart: TargetBodyPart.Chest, canMiss: false);
            var wound = entMan.System<WoundSystem>().GetWoundableWounds(chest).First(w => w.Comp.DamageType == "Blunt");
            var inflicter = entMan.GetComponent<TraumaInflicterComponent>(wound);
            var organ = entMan.GetComponent<OrganComponent>(heart);
            var before = organ.OrganIntegrity;
            entMan.System<TraumaSystem>().ApplyOrganDamage((chest, entMan.GetComponent<WoundableComponent>(chest)),
                (wound, inflicter), heart, 20);
            Assert.That((before - organ.OrganIntegrity).Float(),
                Is.EqualTo(20f * OrganTraumaSystem.OrganDamageMultiplier * 1.5f).Within(0.01f));
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Breaks the right arm bone, adds the bone damage trauma that the bone repair works on and the crumbled bones.
    /// </summary>
    private static void PrepareCrumbledArm(Flow flow, EntityUid arm)
    {
        var entMan = flow.Pair.Server.EntMan;
        BreakPart(entMan, flow.Patient, TargetBodyPart.RightArm);
        var trauma = entMan.System<TraumaSystem>();
        Assert.That(trauma.TryInflictTrauma((arm, entMan.GetComponent<WoundableComponent>(arm)), "BoneDamage", 50),
            "bone damage trauma");
        Assert.That(entMan.System<SpecialTraumaSystem>().TryAddTrauma(arm, SpecialTrauma.CrumbledBones));
        entMan.System<StandingStateSystem>().Down(flow.Patient, dropHeldItems: false);
    }

    [Test]
    public async Task MendCrumbledFlowCuresTheTraumaAndUnblocksBoneRepair()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var surgerySys = entMan.System<SharedSurgerySystem>();
        var arm = GetPart(entMan, flow.Patient, TargetBodyPart.RightArm);

        await pair.Server.WaitPost(() => PrepareCrumbledArm(flow, arm));
        await OpenIncision(flow, arm);

        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, arm, flow.Medic, "SurgeryMendBones", "SurgeryStepSawBones", out _),
                Is.False, "bone repair is blocked while the bones are crumbled");
        });

        const string surgery = "GritSurgeryMendCrumbled";
        await Step(flow, arm, surgery, "GritSurgeryStepGlueCrumbled", "BoneGel", "GritSurgeryStepClampCrumbled");
        await Step(flow, arm, surgery, "GritSurgeryStepClampCrumbled", "Hemostat", "GritSurgeryStepSewCrumbled");
        await Step(flow, arm, surgery, "GritSurgeryStepSewCrumbled", "MedicalStitches", "GritSurgeryStepRegluedCrumbled");
        await Step(flow, arm, surgery, "GritSurgeryStepRegluedCrumbled", "BoneGel", "GritSurgeryStepSetCrumbled");
        await Step(flow, arm, surgery, "GritSurgeryStepSetCrumbled", "Bonesetter", Last);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(special.HasTrauma(arm, SpecialTrauma.CrumbledBones), Is.False, "the bones are restored");
                Assert.That(special.HasBoneRepairBlock(arm), Is.False);
                Assert.That(entMan.HasComponent<CrumbledBonesGluedComponent>(arm), Is.False, "markers cleaned up");
                Assert.That(entMan.HasComponent<CrumbledBonesClampedComponent>(arm), Is.False);
                Assert.That(entMan.HasComponent<CrumbledBonesSewnComponent>(arm), Is.False);
                Assert.That(entMan.HasComponent<CrumbledBonesRegluedComponent>(arm), Is.False);
            });

            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, arm, flow.Medic, "SurgeryMendBones", "SurgeryStepSawBones", out var error),
                $"bone repair available: {error}");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MendCrumbledStepsKeepTheirOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var surgerySys = entMan.System<SharedSurgerySystem>();
        var arm = GetPart(entMan, flow.Patient, TargetBodyPart.RightArm);

        await pair.Server.WaitPost(() => PrepareCrumbledArm(flow, arm));

        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "BoneGel");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, arm, flow.Medic, "GritSurgeryMendCrumbled", "GritSurgeryStepGlueCrumbled", out _),
                Is.False, "needs the incision first");
        });

        await OpenIncision(flow, arm);
        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "Bonesetter");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, arm, flow.Medic, "GritSurgeryMendCrumbled", "GritSurgeryStepSetCrumbled", out _),
                Is.False, "the bone setter is the last step");
        });

        await pair.CleanReturnAsync();
    }
}
