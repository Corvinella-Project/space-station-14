// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The bone-counting manual (commit B): the joint breaker combo (heavy attack, grab, harm), the shattered joint trauma
/// it leaves on a broken limb bone and the surgery that treats it.
/// </summary>
public sealed partial class BoneCountingManualTest
{
    /// <summary>
    /// Heavy attack («Тяжёлая атака», recorded as Heavy in combos), grab, harm - aimed at <paramref name="aim"/>.
    /// </summary>
    private static void JointBreaker(IEntityManager entMan, Duel duel, TargetBodyPart aim)
    {
        entMan.GetComponent<TargetingComponent>(duel.Attacker).Target = aim;
        foreach (var type in new[] { ComboAttackType.Heavy, ComboAttackType.Grab, ComboAttackType.Harm })
        {
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, type));
        }
    }

    internal static float PartBlunt(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var part = GetPart(entMan, body, target);
        var damage = entMan.GetComponent<DamageableComponent>(part).Damage.DamageDict;
        return damage.TryGetValue("Blunt", out var blunt) ? blunt.Float() : 0f;
    }

    /// <summary>
    /// Breaks the bone of the part to its last stage without rolling dislocations or internal bleeding.
    /// </summary>
    internal static void BreakPart(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var part = GetPart(entMan, body, target);
        var bone = GetBone(entMan, part);
        var special = entMan.System<SpecialTraumaSystem>();
        special.ForcedRoll = 1f;
        try
        {
            var boneComp = entMan.GetComponent<BoneComponent>(bone);
            entMan.System<TraumaSystem>().ApplyDamageToBone(bone, boneComp.IntegrityCap, boneComp);
        }
        finally
        {
            special.ForcedRoll = null;
        }

        Assert.That(special.GetBoneSeverity(part), Is.EqualTo(BoneSeverity.Broken));
        Assert.That(special.HasTrauma(part, SpecialTrauma.Dislocation), Is.False);
    }

    private static string? HandOf(IEntityManager entMan, EntityUid body, HandLocation location)
    {
        var hands = entMan.System<SharedHandsSystem>();
        foreach (var id in hands.EnumerateHands(body))
        {
            if (hands.TryGetHand(body, id, out var hand) && hand.Value.Location == location)
                return id;
        }

        Assert.Fail($"No {location} hand");
        return null;
    }

    [Test]
    [TestCase(TargetBodyPart.Chest)]
    [TestCase(TargetBodyPart.Head)]
    [TestCase(TargetBodyPart.Groin)]
    public async Task JointBreakerOnlyDamagesVitalParts(TargetBodyPart aim)
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            BreakPart(entMan, duel.Victim, aim);
            var before = PartBlunt(entMan, duel.Victim, aim);
            var total = Blunt(entMan, duel.Victim);

            // Two hits are not a combo yet.
            entMan.GetComponent<TargetingComponent>(duel.Attacker).Target = aim;
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Heavy));
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Grab));
            Assert.That(Blunt(entMan, duel.Victim), Is.EqualTo(total));

            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Harm));

            var part = GetPart(entMan, duel.Victim, aim);
            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, aim) - before, Is.EqualTo(10f).Within(0.01f),
                    "+10 Blunt to the aimed part only");
                Assert.That(Blunt(entMan, duel.Victim) - total, Is.EqualTo(10f).Within(0.01f));
                Assert.That(special.HasTrauma(part, SpecialTrauma.ShatteredJoint), Is.False, "no trauma here");
                Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(duel.Victim), Is.False);
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    [TestCase(TargetBodyPart.LeftArm)]
    [TestCase(TargetBodyPart.RightLeg)]
    [TestCase(TargetBodyPart.LeftFoot)]
    public async Task JointBreakerLimbDamageWithoutTraumaOnWholeBone(TargetBodyPart aim)
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;

        await pair.Server.WaitAssertion(() =>
        {
            var before = PartBlunt(entMan, duel.Victim, aim);
            var total = Blunt(entMan, duel.Victim);
            JointBreaker(entMan, duel, aim);

            var part = GetPart(entMan, duel.Victim, aim);
            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, aim) - before, Is.EqualTo(18f).Within(0.01f),
                    "+10 +8 Blunt to the limb");
                Assert.That(Blunt(entMan, duel.Victim) - total, Is.EqualTo(18f).Within(0.01f));
                Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(part, SpecialTrauma.ShatteredJoint), Is.False,
                    "the bone was not broken before the combo");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task JointBreakerOnHandKnocksTheItemOut()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var hands = entMan.System<SharedHandsSystem>();

        EntityUid leftItem = default, rightItem = default;
        await pair.Server.WaitAssertion(() =>
        {
            leftItem = entMan.Spawn("Crowbar", duel.Coords);
            rightItem = entMan.Spawn("Wrench", duel.Coords);
            Assert.That(hands.TryPickup(duel.Victim, leftItem, HandOf(entMan, duel.Victim, HandLocation.Left), checkActionBlocker: false));
            Assert.That(hands.TryPickup(duel.Victim, rightItem, HandOf(entMan, duel.Victim, HandLocation.Right), checkActionBlocker: false));

            var before = PartBlunt(entMan, duel.Victim, TargetBodyPart.LeftHand);
            JointBreaker(entMan, duel, TargetBodyPart.LeftHand);

            Assert.Multiple(() =>
            {
                Assert.That(PartBlunt(entMan, duel.Victim, TargetBodyPart.LeftHand) - before, Is.EqualTo(18f).Within(0.01f));
                Assert.That(hands.IsHolding(duel.Victim, leftItem), Is.False, "the left hand drops its item");
                Assert.That(hands.IsHolding(duel.Victim, rightItem), "the other hand keeps its item");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    [TestCase(TargetBodyPart.LeftArm)]
    [TestCase(TargetBodyPart.RightHand)]
    public async Task JointBreakerOnBrokenArmShattersItAndBlocksTheHand(TargetBodyPart aim)
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var hands = entMan.System<SharedHandsSystem>();
        var location = aim == TargetBodyPart.LeftArm ? HandLocation.Left : HandLocation.Right;

        await pair.Server.WaitAssertion(() =>
        {
            BreakPart(entMan, duel.Victim, aim);
            JointBreaker(entMan, duel, aim);
            Assert.That(special.HasTrauma(GetPart(entMan, duel.Victim, aim), SpecialTrauma.ShatteredJoint),
                "a broken bone gets a shattered joint");
        });
        await pair.RunTicksSync(5);

        await pair.Server.WaitAssertion(() =>
        {
            var hand = HandOf(entMan, duel.Victim, location)!;
            Assert.That(hands.TryGetHeldItem(duel.Victim, hand, out var held), "the hand is blocked");
            Assert.That(entMan.HasComponent<VirtualItemComponent>(held), "by a virtual item");
            var other = HandOf(entMan, duel.Victim, location == HandLocation.Left ? HandLocation.Right : HandLocation.Left)!;
            Assert.That(hands.TryGetHeldItem(duel.Victim, other, out _), Is.False, "the other hand is free");
            Assert.That(entMan.GetComponent<PainComponent>(duel.Victim).TraumaPain, Is.EqualTo((FixedPoint2) 30), "30 pain per part");

            // A second shattered part on the same side does not fight over the hand.
            var second = aim == TargetBodyPart.LeftArm ? TargetBodyPart.LeftHand : TargetBodyPart.RightArm;
            Assert.That(special.TryAddTrauma(GetPart(entMan, duel.Victim, second), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(5);

        EntityUid blocker = default;
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(hands.TryGetHeldItem(duel.Victim, HandOf(entMan, duel.Victim, location)!, out var held));
            blocker = held!.Value;
            Assert.That(entMan.GetComponent<PainComponent>(duel.Victim).TraumaPain, Is.EqualTo((FixedPoint2) 60), "30 pain stacks per part");
        });
        await pair.Server.WaitRunTicks(30 * 3); // the effects refresh every second
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(hands.TryGetHeldItem(duel.Victim, HandOf(entMan, duel.Victim, location)!, out var held));
            Assert.That(held, Is.EqualTo(blocker), "the same virtual item stays");

            // Curing both frees the hand.
            special.TryRemoveTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.LeftArm), SpecialTrauma.ShatteredJoint);
            special.TryRemoveTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.LeftHand), SpecialTrauma.ShatteredJoint);
            special.TryRemoveTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.RightArm), SpecialTrauma.ShatteredJoint);
            special.TryRemoveTrauma(GetPart(entMan, duel.Victim, TargetBodyPart.RightHand), SpecialTrauma.ShatteredJoint);
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(hands.TryGetHeldItem(duel.Victim, HandOf(entMan, duel.Victim, location)!, out _), Is.False,
                "the hand is free again");
            Assert.That(entMan.GetComponent<PainComponent>(duel.Victim).TraumaPain, Is.EqualTo(FixedPoint2.Zero));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task JointBreakerOnBrokenLegShattersIt()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var standing = entMan.System<StandingStateSystem>();
        var victim = duel.Victim;

        await pair.Server.WaitAssertion(() =>
        {
            // Through the combo: broken right leg.
            BreakPart(entMan, victim, TargetBodyPart.RightLeg);
            JointBreaker(entMan, duel, TargetBodyPart.RightLeg);
            Assert.That(special.HasTrauma(GetPart(entMan, victim, TargetBodyPart.RightLeg), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(5);

        // The exact slowdown is checked on an unhurt body (ShatteredJointMovementEffects): the hit's pain slows too.
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(victim), Is.False, "one leg - no fall");
            Assert.That(standing.IsDown(victim), Is.False);
            Assert.That(entMan.GetComponent<SpecialTraumaBodyComponent>(victim).ShatteredLegs, Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShatteredJointMovementEffects()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var standing = entMan.System<StandingStateSystem>();
        EntityUid body = default;
        await pair.Server.WaitPost(() =>
        {
            // A single standing body, alone on the tile: SetupSurgery also spawns a lying patient on the
            // same tile, which can interfere with standing up after a knockdown.
            body = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            // The empty test map has no atmosphere. After ~10 s the body cools to 280 K and
            // TemperatureSpeed would apply its own x0.8, which is not what this test measures.
            entMan.EnsureComponent<Content.Shared._DV.CosmicCult.Components.TemperatureImmunityComponent>(body);
        });
        await pair.RunTicksSync(10);

        float speed = 0;
        await pair.Server.WaitAssertion(() =>
        {
            speed = Speed(entMan, body);
            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.LeftLeg), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<SpecialTraumaBodyComponent>(body);
            Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(comp), Is.EqualTo(0.6f).Within(0.001f), "one leg: -40%");
            // The constant pain of the trauma slows on its own, so the real speed is at most that.
            Assert.That(Speed(entMan, body), Is.LessThanOrEqualTo(speed * 0.6f + 0.01f));
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo((FixedPoint2) 30), "30 pain per part");
            Assert.That(standing.IsDown(body), Is.False, "one leg: still standing");
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), Is.False);

            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.RightFoot), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<SpecialTraumaBodyComponent>(body);
            Assert.That(SpecialTraumaSystem.GetSpeedMultiplier(comp), Is.EqualTo(0.36f).Within(0.001f), "leg + foot: x0.6 x0.6");
            Assert.That(Speed(entMan, body), Is.LessThanOrEqualTo(speed * 0.36f + 0.01f));
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo((FixedPoint2) 60), "30 pain stacks per part");
            Assert.That(standing.IsDown(body), Is.False, "a foot does not make the body fall");

            Assert.That(special.TryAddTrauma(GetPart(entMan, body, TargetBodyPart.RightLeg), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), "both legs");
            Assert.That(standing.IsDown(body), "both legs: the body falls");
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo((FixedPoint2) 90), "three parts");
        });

        // It stays down: no getting up while both legs are shattered.
        await pair.Server.WaitRunTicks(30 * 4);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(standing.IsDown(body), "still down after the knockdown is over");
            Assert.That(standing.Stand(body), Is.False, "can't stand up");
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo((FixedPoint2) 90));

            // Curing one leg lets it stand again.
            Assert.That(special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.RightLeg), SpecialTrauma.ShatteredJoint));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<ShatteredLegsComponent>(body), Is.False);
            special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.LeftLeg), SpecialTrauma.ShatteredJoint);
            special.TryRemoveTrauma(GetPart(entMan, body, TargetBodyPart.RightFoot), SpecialTrauma.ShatteredJoint);
            Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(body), Is.False);

            // StandingStateSystem.Stand sets Standing but leaves KnockedDown, so walk speed stays at the
            // crawl value (1.2). Get up through the stun system and wait out the stand do-after.
            var stun = entMan.System<SharedStunSystem>();
            if (entMan.TryGetComponent<KnockedDownComponent>(body, out var knocked) && knocked.DoAfterId == null)
                Assert.That(stun.TryStanding(body), "can stand after the joints are mended");
            else if (!entMan.HasComponent<KnockedDownComponent>(body))
                Assert.That(standing.Stand(body), "can stand after the joints are mended");
        });
        // CrawlerComponent.StandTime is 2 s.
        await pair.Server.WaitRunTicks(30 * 3);
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<KnockedDownComponent>(body), Is.False, "knockdown cleared");
            Assert.That(standing.IsDown(body), Is.False, "stood up after the cure");
            Assert.That(entMan.GetComponent<PainComponent>(body).TraumaPain, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(Speed(entMan, body), Is.EqualTo(speed).Within(0.01f), "speed restored");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Breaks the left leg bone, adds the bone damage trauma that the bone repair works on and (maybe) the shattered joint.
    /// </summary>
    private static void PrepareLeg(Flow flow, EntityUid leg, bool joint)
    {
        var entMan = flow.Pair.Server.EntMan;
        BreakPart(entMan, flow.Patient, TargetBodyPart.LeftLeg);
        var trauma = entMan.System<TraumaSystem>();
        Assert.That(trauma.TryInflictTrauma((leg, entMan.GetComponent<WoundableComponent>(leg)), "BoneDamage", 50),
            "bone damage trauma");
        if (joint)
            Assert.That(entMan.System<SpecialTraumaSystem>().TryAddTrauma(leg, SpecialTrauma.ShatteredJoint));

        // Breaking a leg bone calls ProcessLegsState, which stands a downed patient back up when the
        // other leg still works. Surgery needs them lying down.
        entMan.System<StandingStateSystem>().Down(flow.Patient, dropHeldItems: false);
    }

    [Test]
    public async Task MendBonesBlockedWhileShatteredJoint()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var leg = GetPart(entMan, flow.Patient, TargetBodyPart.LeftLeg);
        var surgerySys = entMan.System<SharedSurgerySystem>();

        await pair.Server.WaitPost(() => PrepareLeg(flow, leg, true));
        await OpenIncision(flow, leg);

        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, leg, flow.Medic, "SurgeryMendBones", "SurgeryStepSawBones", out _),
                Is.False, "bone repair is blocked on the leg");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, leg, flow.Medic, "GritSurgeryMendJoint", "SurgeryStepSawBones", out var error),
                $"the joint surgery is available: {error}");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MendJointFlowCuresTheTraumaAndUnblocksBoneRepair()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var surgerySys = entMan.System<SharedSurgerySystem>();
        var leg = GetPart(entMan, flow.Patient, TargetBodyPart.LeftLeg);

        await pair.Server.WaitPost(() => PrepareLeg(flow, leg, true));
        await OpenIncision(flow, leg);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<PainComponent>(flow.Patient).TraumaPain, Is.EqualTo((FixedPoint2) 30), "30 pain while the trauma is there");

            // Not offered without the trauma on another limb.
            var arm = GetPart(entMan, flow.Patient, TargetBodyPart.LeftArm);
            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, arm, flow.Medic, "GritSurgeryMendJoint", "SurgeryStepSawBones", out _),
                Is.False, "no shattered joint on the arm");
        });

        const string surgery = "GritSurgeryMendJoint";
        await Step(flow, leg, surgery, "SurgeryStepSawBones", "Saw", "SurgeryStepClampInternalBleeders");
        await Step(flow, leg, surgery, "SurgeryStepClampInternalBleeders", "Hemostat", "GritSurgeryStepMendJoint");
        await Step(flow, leg, surgery, "GritSurgeryStepMendJoint", "BoneGel", Last);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(special.HasTrauma(leg, SpecialTrauma.ShatteredJoint), Is.False, "the joint is mended");
            Assert.That(special.HasBoneRepairBlock(leg), Is.False);
            Assert.That(entMan.GetComponent<PainComponent>(flow.Patient).TraumaPain, Is.EqualTo(FixedPoint2.Zero), "the constant pain is gone");

            TakeTool(flow, "BoneGel");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, leg, flow.Medic, "SurgeryMendBones", "SurgeryStepMendBones", out var error),
                $"bone repair available: {error}");
        });

        await pair.CleanReturnAsync();
    }
}
