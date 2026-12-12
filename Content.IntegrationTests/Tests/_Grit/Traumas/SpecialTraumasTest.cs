// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Common.Grab;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared._Grit.NeckCut;
using Content.Shared._Grit.Combat;
using Content.Grit.Shared.Combat.Systems;
using Content.Goobstation.Shared.GrabIntent;
using Content.Server._Grit.Traumas;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.DoAfter;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Nutrition;
using Content.Shared.Speech;
using Content.Shared.Chemistry.Components;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

[TestFixture]
[TestOf(typeof(SpecialTraumaSystem))]
public sealed class SpecialTraumasTest
{
    private static EntityUid GetPart(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var bodySys = entMan.System<SharedBodySystem>();
        foreach (var (id, part) in bodySys.GetBodyChildren(body))
        {
            if (bodySys.GetTargetBodyPart(part) == target)
                return id;
        }

        Assert.Fail($"No {target} part");
        return EntityUid.Invalid;
    }

    private static Entity<BodyPartComponent> Part(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var id = GetPart(entMan, body, target);
        return (id, entMan.GetComponent<BodyPartComponent>(id));
    }

    private static EntityUid SpawnHuman(IEntityManager entMan, MapCoordinates coords)
    {
        var human = entMan.Spawn("MobHuman", coords);
        // The test map is space.
        entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(human);
        entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(human);
        return human;
    }

    [Test]
    public void Numbers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SpecialTraumaSystem.JawChance, Is.EqualTo(0.3f));
            Assert.That(SpecialTraumaSystem.LimbDislocationChance, Is.EqualTo(0.3f));
            Assert.That(SpecialTraumaSystem.BoneBleedChance, Is.EqualTo(0.2f));
            Assert.That(SpecialTraumaSystem.OrganBleedChance, Is.EqualTo(0.4f));
            Assert.That(SpecialTraumaSystem.OrganDestroyedBleedChance, Is.EqualTo(1f));
            Assert.That(SpecialTraumaSystem.JawEatingDelayMultiplier, Is.EqualTo(2f));
            Assert.That(SpecialTraumaSystem.CanHave(BodyPartType.Chest, SpecialTrauma.Dislocation), Is.False);
            Assert.That(SpecialTraumaSystem.CanHave(BodyPartType.Arm, SpecialTrauma.NeckCut), Is.False);
            Assert.That(SpecialTraumaSystem.CanHave(BodyPartType.Groin, SpecialTrauma.InternalBleeding));
            Assert.That(Content.Shared._Grit.Organs.OrganTraumaSystem.OrganDamageMultiplier, Is.EqualTo(1.1f));
        });
    }

    [Test]
    public async Task BoneStageChances()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var human = SpawnHuman(entMan, map.MapCoords);
            var head = Part(entMan, human, TargetBodyPart.Head);
            var arm = Part(entMan, human, TargetBodyPart.LeftArm);
            var foot = Part(entMan, human, TargetBodyPart.RightFoot);
            var leg = Part(entMan, human, TargetBodyPart.LeftLeg);

            try
            {
                // Rolls just above a chance: nothing happens.
                sys.ForcedRoll = 0.3f;
                sys.OnBoneDamaged(head, BoneSeverity.Damaged, BoneSeverity.Cracked);
                sys.OnBoneDamaged(arm, BoneSeverity.Damaged, BoneSeverity.Cracked);
                sys.ForcedRoll = 0.2f;
                sys.OnBoneDamaged(leg, BoneSeverity.Cracked, BoneSeverity.Broken);
                Assert.Multiple(() =>
                {
                    Assert.That(sys.HasTrauma(head, SpecialTrauma.Dislocation), Is.False);
                    Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation), Is.False);
                    Assert.That(sys.HasTrauma(leg, SpecialTrauma.InternalBleeding), Is.False);
                    Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(human), Is.False);
                });

                // Just below: the jaw on the second head stage (not the first), a limb on its second stage, bleeding on a break.
                sys.ForcedRoll = 0.29f;
                sys.OnBoneDamaged(head, BoneSeverity.Normal, BoneSeverity.Damaged);
                Assert.That(sys.HasTrauma(head, SpecialTrauma.Dislocation), Is.False, "first stage: no jaw");
                sys.OnBoneDamaged(head, BoneSeverity.Damaged, BoneSeverity.Cracked);
                sys.OnBoneDamaged(arm, BoneSeverity.Normal, BoneSeverity.Damaged); // first stage: no dislocation
                Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation), Is.False);
                sys.OnBoneDamaged(arm, BoneSeverity.Damaged, BoneSeverity.Cracked);
                sys.OnBoneDamaged(foot, BoneSeverity.Normal, BoneSeverity.Broken); // jumps over the second stage too
                sys.ForcedRoll = 0.19f;
                sys.OnBoneDamaged(leg, BoneSeverity.Cracked, BoneSeverity.Broken);

                Assert.Multiple(() =>
                {
                    Assert.That(sys.HasTrauma(head, SpecialTrauma.Dislocation));
                    Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation));
                    Assert.That(sys.HasTrauma(foot, SpecialTrauma.Dislocation));
                    Assert.That(sys.HasTrauma(foot, SpecialTrauma.InternalBleeding), Is.False, "0.29 >= 0.2");
                    Assert.That(sys.HasTrauma(leg, SpecialTrauma.InternalBleeding));
                    Assert.That(sys.HasTrauma(leg, SpecialTrauma.Dislocation), Is.False, "already past the second stage");

                    var body = entMan.GetComponent<SpecialTraumaBodyComponent>(human);
                    Assert.That(body.DislocatedJaw);
                    Assert.That(body.DislocatedArms, Is.EqualTo(1));
                    Assert.That(body.DislocatedFeet, Is.EqualTo(1));
                    Assert.That(body.InternalBleedings, Is.EqualTo(1));
                });

                // The real bone event: a broken right arm bone rolls the dislocation and the bleeding.
                sys.ForcedRoll = 0f;
                var rightArm = GetPart(entMan, human, TargetBodyPart.RightArm);
                var bone = entMan.EntityQuery<BoneComponent>(true)
                    .First(b => b.BoneWoundable == rightArm).Owner;
                entMan.System<Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems.TraumaSystem>().SetBoneIntegrity(bone, 0);
                Assert.Multiple(() =>
                {
                    Assert.That(sys.HasTrauma(rightArm, SpecialTrauma.Dislocation));
                    Assert.That(sys.HasTrauma(rightArm, SpecialTrauma.InternalBleeding));
                });
            }
            finally
            {
                sys.ForcedRoll = null;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrganChances()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var human = SpawnHuman(entMan, map.MapCoords);
            var chest = GetPart(entMan, human, TargetBodyPart.Chest);
            var heart = entMan.System<SharedBodySystem>().GetBodyOrgans(human)
                .First(o => o.Component.SlotId == "heart");
            var cap = heart.Component.IntegrityCap;

            try
            {
                sys.ForcedRoll = 0.4f;
                sys.OnOrganIntegrityChanged(heart, cap, cap * 0.4f);
                Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False);

                sys.ForcedRoll = 0.39f;
                sys.OnOrganIntegrityChanged(heart, cap * 0.7f, cap * 0.45f); // above 40%: no roll
                Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False);
                sys.OnOrganIntegrityChanged(heart, cap * 0.45f, cap * 0.4f);
                Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), "40% at 40% integrity");

                sys.TryRemoveTrauma(chest, SpecialTrauma.InternalBleeding);
                sys.ForcedRoll = 0.99f;
                sys.OnOrganIntegrityChanged(heart, cap * 0.2f, 0);
                Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), "always when destroyed");
            }
            finally
            {
                sys.ForcedRoll = null;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BodyEffects()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid human = default;
        EntityUid leftArm = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var effects = entMan.System<SpecialTraumaEffectsSystem>();
            var hands = entMan.System<SharedHandsSystem>();
            human = SpawnHuman(entMan, map.MapCoords);
            leftArm = GetPart(entMan, human, TargetBodyPart.LeftArm);

            // Jaw: slower eating, every bite hurts.
            Assert.That(sys.GetIngestDelayMultiplier(human), Is.EqualTo(1f));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.Head), SpecialTrauma.Dislocation));
            Assert.That(sys.GetIngestDelayMultiplier(human), Is.EqualTo(2f));
            var bite = new IngestingEvent(human, new Solution(), false);
            entMan.EventBus.RaiseLocalEvent(human, ref bite);
            var pain = entMan.GetComponent<PainComponent>(human);
            Assert.That(pain.TimedPain.Sum(p => p.Amount.Float()), Is.EqualTo(1f));

            // Hands: +50% do-after time per dislocated hand (other modifiers, like skills, apply on top).
            var baseline = new GetDoAfterDelayMultiplierEvent();
            entMan.EventBus.RaiseLocalEvent(human, baseline);
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.LeftHand), SpecialTrauma.Dislocation));
            var doAfter = new GetDoAfterDelayMultiplierEvent();
            entMan.EventBus.RaiseLocalEvent(human, doAfter);
            Assert.That(doAfter.Multiplier / baseline.Multiplier, Is.EqualTo(1.5f).Within(0.01f));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.RightHand), SpecialTrauma.Dislocation));
            doAfter = new GetDoAfterDelayMultiplierEvent();
            entMan.EventBus.RaiseLocalEvent(human, doAfter);
            Assert.That(doAfter.Multiplier / baseline.Multiplier, Is.EqualTo(2f).Within(0.01f));

            // Legs and feet: slower.
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var walk = move.WalkSpeedModifier;
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.LeftLeg), SpecialTrauma.Dislocation));
            Assert.That(move.WalkSpeedModifier, Is.EqualTo(walk * 0.95f).Within(0.01f));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.RightFoot), SpecialTrauma.Dislocation));
            Assert.That(move.WalkSpeedModifier, Is.EqualTo(walk * 0.95f * 0.95f).Within(0.01f));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.RightLeg), SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.LeftFoot), SpecialTrauma.Dislocation));
            Assert.That(move.WalkSpeedModifier, Is.EqualTo(walk * MathF.Pow(0.95f, 4)).Within(0.01f), "all four: x0.95 each, multiplied");

            // Arm: its hand is blocked by a virtual item of the arm, held items fall out.
            var item = entMan.Spawn("Crowbar", map.MapCoords);
            foreach (var hand in hands.EnumerateHands(human))
            {
                if (hands.TryGetHand(human, hand, out var h) && h.Value.Location == Content.Shared.Hands.Components.HandLocation.Left)
                    Assert.That(hands.TryPickup(human, item, hand));
            }

            Assert.That(sys.TryAddTrauma(leftArm, SpecialTrauma.Dislocation));
            Assert.That(hands.IsHolding(human, item), Is.False);
            Assert.That(hands.EnumerateHeld(human)
                .Any(e => entMan.TryGetComponent<VirtualItemComponent>(e, out var v) && v.BlockingEntity == leftArm));

            // Cut throat: no speech, maximum bleeding.
            Assert.That(sys.TryAddTrauma(GetPart(entMan, human, TargetBodyPart.Head), SpecialTrauma.NeckCut));
            var speak = new SpeakAttemptEvent(human);
            entMan.EventBus.RaiseLocalEvent(human, speak);
            Assert.That(speak.Cancelled);
            var blood = entMan.GetComponent<Content.Shared.Body.Components.BloodstreamComponent>(human);
            Assert.That(blood.BleedAmount, Is.GreaterThanOrEqualTo(SpecialTraumaSystem.NeckCutBleeding - 0.01f));

            // Analyzer lines.
            var lines = new List<Content.Shared._Shitmed.Medical.HealthAnalyzer.WoundableTraumaData>();
            sys.AddAnalyzerData(GetPart(entMan, human, TargetBodyPart.Head), lines);
            Assert.That(lines.Select(l => l.TraumaType), Is.EquivalentTo(new[] { "JawDislocation", "NeckCut" }));
        });

        // Bleeding stays topped up while the throat is cut.
        await server.WaitRunTicks(120); // 4 s
        await server.WaitAssertion(() =>
        {
            var blood = entMan.GetComponent<Content.Shared.Body.Components.BloodstreamComponent>(human);
            Assert.That(blood.BleedAmount, Is.GreaterThanOrEqualTo(SpecialTraumaSystem.NeckCutBleeding - 0.5f));

            var sys = entMan.System<SpecialTraumaSystem>();
            Assert.That(sys.TryRemoveTrauma(leftArm, SpecialTrauma.Dislocation));
        });

        await server.WaitRunTicks(2); // the virtual item is queued for deletion
        await server.WaitAssertion(() =>
        {
            var hands = entMan.System<SharedHandsSystem>();
            Assert.That(hands.EnumerateHeld(human)
                .Any(e => entMan.TryGetComponent<VirtualItemComponent>(e, out var v) && v.BlockingEntity == leftArm), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrudeTreatment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid patient = default, medic = default, head = default, arm = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var surgery = entMan.System<SharedSurgerySystem>();
            patient = SpawnHuman(entMan, map.MapCoords);
            medic = SpawnHuman(entMan, map.MapCoords);
            head = GetPart(entMan, patient, TargetBodyPart.Head);
            arm = GetPart(entMan, medic, TargetBodyPart.RightArm);
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(arm, SpecialTrauma.Dislocation));

            // A standing patient, no tools: only the crude surgeries work.
            Assert.That(surgery.TryDoSurgeryStep(patient, head, medic, "SurgeryOpenIncision", "SurgeryStepOpenIncisionScalpel", out var error), Is.False);
            Assert.That(error, Is.EqualTo(StepInvalidReason.SurgeryInvalid));
            Assert.That(surgery.TryDoSurgeryStep(patient, head, medic, "SurgeryResetJaw", "SurgeryStepResetJaw", out error), $"{error}");
            // The medic resets his own arm (done one after the other: one do-after at a time is enough).
            sys.ForcedRoll = 0f; // Corvinella - by hand it works only in 40%, this is the lucky one
        });

        await server.WaitRunTicks(315); // 10 s by hand with help
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var surgery = entMan.System<SharedSurgerySystem>();
            Assert.That(sys.HasTrauma(head, SpecialTrauma.Dislocation), Is.False, "the jaw is reset");
            var pain = entMan.GetComponent<PainComponent>(patient);
            Assert.That(pain.TimedPain.Sum(p => p.Amount.Float()), Is.EqualTo(15f), "15 pain when someone else does it");

            Assert.That(surgery.TryDoSurgeryStep(medic, arm, medic, "SurgeryResetDislocation", "SurgeryStepResetDislocation", out var error), $"{error}");
        });

        await server.WaitRunTicks(495); // 16 s by hand on yourself
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            sys.ForcedRoll = null;
            Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation), Is.False, "the arm is reset");
            var pain = entMan.GetComponent<PainComponent>(medic);
            Assert.That(pain.TimedPain.Sum(p => p.Amount.Float()), Is.EqualTo(30f), "30 pain when you do it yourself");
            Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(medic), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NeckCutTreatments()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid patient = default, medic = default, head = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            var surgery = entMan.System<SharedSurgerySystem>();
            var hands = entMan.System<SharedHandsSystem>();
            patient = SpawnHuman(entMan, map.MapCoords);
            medic = SpawnHuman(entMan, map.MapCoords);
            head = GetPart(entMan, patient, TargetBodyPart.Head);
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.NeckCut));

            // Bare hands can't cauterize.
            Assert.That(surgery.TryDoSurgeryStep(patient, head, medic, "SurgeryCauterizeNeck", "SurgeryStepCauterizeNeck", out var error), Is.False);
            Assert.That(error, Is.EqualTo(StepInvalidReason.MissingTool));

            // A crowbar is not hot.
            var crowbar = entMan.Spawn("Crowbar", map.MapCoords);
            Assert.That(sys.CanCauterize(crowbar, medic, 5), Is.False);

            var cautery = entMan.Spawn("Cautery", map.MapCoords);
            Assert.That(hands.TryPickupAnyHand(medic, cautery));
            Assert.That(entMan.System<SharedHandsSystem>().GetActiveItem(medic), Is.EqualTo(cautery));
            Assert.That(surgery.TryDoSurgeryStep(patient, head, medic, "SurgeryCauterizeNeck", "SurgeryStepCauterizeNeck", out error), $"{error}");
        });

        await server.WaitRunTicks(180); // 6 s
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            Assert.That(sys.HasTrauma(head, SpecialTrauma.NeckCut), Is.False, "cauterized");
            var pain = entMan.GetComponent<PainComponent>(patient);
            Assert.That(pain.TimedPain.Sum(p => p.Amount.Float()), Is.EqualTo(30f));
            var damage = entMan.GetComponent<DamageableComponent>(head);
            Assert.That(damage.Damage.DamageDict.GetValueOrDefault("Heat"), Is.GreaterThan(FixedPoint2.Zero), "the head got burned");

            // The medical way: valid only with the trauma, the last steps remove it and their markers.
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.NeckCut));
            Assert.That(IsValid(entMan, patient, head, "SurgerySutureNeck"));
            Assert.That(IsValid(entMan, patient, head, "SurgeryInternalBleeding"), Is.False);
            entMan.AddComponent<NeckVesselsClampedComponent>(head);
            RunStep(entMan, medic, patient, head, "SurgerySutureNeck", "SurgeryStepSutureNeck");
            Assert.That(sys.HasTrauma(head, SpecialTrauma.NeckCut), Is.False);
            Assert.That(entMan.HasComponent<NeckVesselsClampedComponent>(head), Is.False);
            Assert.That(IsValid(entMan, patient, head, "SurgerySutureNeck"), Is.False);

            var chest = GetPart(entMan, patient, TargetBodyPart.Chest);
            Assert.That(sys.TryAddTrauma(chest, SpecialTrauma.InternalBleeding));
            Assert.That(IsValid(entMan, patient, chest, "SurgeryInternalBleeding"));
            entMan.AddComponent<InternalBleedExposedComponent>(chest);
            entMan.AddComponent<InternalBleedClampedComponent>(chest);
            entMan.AddComponent<InternalBleedSuturedComponent>(chest);
            RunStep(entMan, medic, patient, chest, "SurgeryInternalBleeding", "SurgeryStepSealVessel");
            Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False);
            Assert.That(entMan.HasComponent<InternalBleedSuturedComponent>(chest), Is.False);

            // The real operation still wants a lying patient.
            Assert.That(sys.TryAddTrauma(chest, SpecialTrauma.InternalBleeding));
            Assert.That(entMan.System<SharedSurgerySystem>().TryDoSurgeryStep(patient, chest, medic,
                "SurgeryInternalBleeding", "SurgeryStepExposeVessel", out var error), Is.False);
            Assert.That(error, Is.EqualTo(StepInvalidReason.SurgeryInvalid));
        });

        await pair.CleanReturnAsync();
    }

    private static bool IsValid(IEntityManager entMan, EntityUid body, EntityUid part, string surgery)
    {
        var ent = entMan.System<SharedSurgerySystem>().GetSingleton(surgery);
        Assert.That(ent, Is.Not.Null);
        var ev = new SurgeryValidEvent(body, part);
        entMan.EventBus.RaiseLocalEvent(ent!.Value, ref ev);
        return !ev.Cancelled;
    }

    private static void RunStep(IEntityManager entMan, EntityUid user, EntityUid body, EntityUid part, string surgery, string step)
    {
        var surgerySys = entMan.System<SharedSurgerySystem>();
        var surgeryEnt = surgerySys.GetSingleton(surgery)!.Value;
        var stepEnt = surgerySys.GetSingleton(step)!.Value;
        var ev = new SurgeryStepEvent(user, body, part, user, surgeryEnt, stepEnt, false);
        entMan.EventBus.RaiseLocalEvent(stepEnt, ref ev);
    }

    [Test]
    public async Task NeckCutGrab()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var hands = entMan.System<SharedHandsSystem>();
            var pulling = entMan.System<PullingSystem>();
            var grab = entMan.System<GrabIntentSystem>();
            var traumas = entMan.System<SpecialTraumaSystem>();

            var attacker = SpawnHuman(entMan, map.MapCoords);
            var victim = SpawnHuman(entMan, map.MapCoords);
            var knife = entMan.Spawn("KitchenKnife", map.MapCoords);
            Assert.That(hands.TryPickupAnyHand(attacker, knife));

            Assert.That(pulling.TryStartPull(attacker, victim, force: true));
            var puller = entMan.GetComponent<PullerComponent>(attacker);
            var intent = entMan.GetComponent<GrabIntentComponent>(attacker);
            var pullable = entMan.GetComponent<PullableComponent>(victim);
            var grabbable = entMan.GetComponent<GrabbableComponent>(victim);
            Assert.That(grab.TrySetGrabStages((attacker, puller, intent), (victim, pullable, grabbable), GrabStage.Suffocate),
                "the knife hand holds the throat");
            Assert.That(intent.GrabStage, Is.EqualTo(GrabStage.Suffocate));
            Assert.That(entMan.HasComponent<LockedKnifeComponent>(knife));
            Assert.That(hands.TryDrop(attacker, knife, checkActionBlocker: false), Is.False, "the knife does not drop");
            Assert.That(hands.IsHolding(attacker, knife));

            // One light stab at the head no longer cuts the throat: it takes two «Тяжёлая атака» in a row, the second at the head.
            entMan.GetComponent<TargetingComponent>(attacker).Target = TargetBodyPart.Head;
            var head = GetPart(entMan, victim, TargetBodyPart.Head);
            var windup = entMan.System<CombatWindupSystem>();
            var series = entMan.System<SpecialTraumaSystem>();
            void Stab()
            {
                var hit = new MeleeHitEvent(new List<EntityUid> { victim }, attacker, knife, new DamageSpecifier(), null,
                    entMan.GetComponent<TransformComponent>(victim).Coordinates);
                entMan.EventBus.RaiseEvent(EventSource.Local, hit);
            }

            void Heavy(TargetBodyPart aim)
            {
                windup.ForcedPowerUser = attacker;
                entMan.GetComponent<TargetingComponent>(attacker).Target = aim;
                var ev = new CombatMeleeLandedEvent(attacker, victim, knife, false, 1f, true);
                entMan.EventBus.RaiseEvent(EventSource.Local, ref ev);
                windup.ForcedPowerUser = null;
            }

            try
            {
                series.ForcedRoll = 0f;
                Stab();
                Assert.That(traumas.HasTrauma(head, SpecialTrauma.NeckCut), Is.False, "a light hit in the grab does not cut");
                Assert.That(puller.Pulling, Is.EqualTo(victim), "the grab continues");

                // A light hit between the heavy ones starts the series over.
                Heavy(TargetBodyPart.Chest);
                var lightEv = new CombatMeleeLandedEvent(attacker, victim, knife, false, 1f, true);
                entMan.EventBus.RaiseEvent(EventSource.Local, ref lightEv);
                Heavy(TargetBodyPart.Head);
                Assert.That(traumas.HasTrauma(head, SpecialTrauma.NeckCut), Is.False, "a light hit between the two heavy ones breaks the series");

                // A helmet with 30% Slash protection covers the neck: no cut, the grab and the knife stay.
                var inventory = entMan.System<Content.Shared.Inventory.InventorySystem>();
                Assert.That(inventory.SpawnItemInSlot(victim, "head", "ClothingHeadHelmetBasic", true));
                Assert.That(entMan.System<NeckCutGrabSystem>().IsNeckProtected(victim));
                Heavy(TargetBodyPart.Chest);
                Heavy(TargetBodyPart.Head);
                Assert.That(traumas.HasTrauma(head, SpecialTrauma.NeckCut), Is.False, "the helmet protects the neck");
                Assert.That(puller.Pulling, Is.EqualTo(victim), "the grab continues");
                Assert.That(entMan.HasComponent<LockedKnifeComponent>(knife), "the knife is still in the hold");

                // A helmet with only 10% Slash protection (the bombsuit helmet) does not; a failed roll does not cut either.
                Assert.That(inventory.TryGetSlotEntity(victim, "head", out var helmet));
                entMan.DeleteEntity(helmet);
                Assert.That(inventory.SpawnItemInSlot(victim, "head", "ClothingHeadHelmetBombSuit", true));
                Assert.That(entMan.System<NeckCutGrabSystem>().IsNeckProtected(victim), Is.False);
                series.ForcedRoll = 0.4f;
                Heavy(TargetBodyPart.Chest);
                Heavy(TargetBodyPart.Head);
                Assert.That(traumas.HasTrauma(head, SpecialTrauma.NeckCut), Is.False, "a roll of 0.4 does not cut");
                Assert.That(puller.Pulling, Is.EqualTo(victim), "the grab continues");

                // Two heavy hits in a row, the second at the head, can cut (forced roll below 40%) and end the grab.
                series.ForcedRoll = 0.39f;
                Heavy(TargetBodyPart.Chest);
                Heavy(TargetBodyPart.Head);
                Assert.That(traumas.HasTrauma(head, SpecialTrauma.NeckCut));
                Assert.That(puller.Pulling, Is.Null, "the grab ended");
                Assert.That(entMan.HasComponent<LockedKnifeComponent>(knife), Is.False);
                Assert.That(hands.TryDrop(attacker, knife, checkActionBlocker: false), "the knife is free again");
            }
            finally
            {
                series.ForcedRoll = null;
                windup.ForcedPowerUser = null;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RejuvenateClearsEverything()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid human = default, head = default, arm = default, chest = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            human = SpawnHuman(entMan, map.MapCoords);
            head = GetPart(entMan, human, TargetBodyPart.Head);
            arm = GetPart(entMan, human, TargetBodyPart.LeftArm);
            chest = GetPart(entMan, human, TargetBodyPart.Chest);
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.NeckCut));
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(arm, SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(chest, SpecialTrauma.InternalBleeding));
            entMan.AddComponent<NeckVesselsClampedComponent>(head);
            entMan.AddComponent<InternalBleedExposedComponent>(chest);
            entMan.System<BodyPainSystem>().AddTimedPain(human, 30, TimeSpan.FromMinutes(5));
        });

        await server.WaitRunTicks(40);
        await server.WaitAssertion(() =>
        {
            var blood = entMan.GetComponent<Content.Shared.Body.Components.BloodstreamComponent>(human);
            Assert.That(blood.BleedAmountNotFromWounds, Is.GreaterThan(5f), "bleeding before the heal");
            Assert.That(entMan.GetComponent<PainComponent>(human).TimedPain, Is.Not.Empty);

            // The admin heal.
            entMan.System<Content.Shared.Administration.Systems.RejuvenateSystem>().PerformRejuvenate(human);
        });

        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(sys.HasTrauma(head, SpecialTrauma.NeckCut), Is.False);
                Assert.That(sys.HasTrauma(head, SpecialTrauma.Dislocation), Is.False);
                Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation), Is.False);
                Assert.That(sys.HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False);
                Assert.That(entMan.HasComponent<SpecialTraumasComponent>(head), Is.False);
                Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(human), Is.False);
                Assert.That(entMan.HasComponent<NeckVesselsClampedComponent>(head), Is.False);
                Assert.That(entMan.HasComponent<InternalBleedExposedComponent>(chest), Is.False);
                Assert.That(entMan.GetComponent<Content.Shared.Body.Components.BloodstreamComponent>(human).BleedAmountNotFromWounds,
                    Is.EqualTo(0f).Within(0.01f), "no constant bleeding");
                Assert.That(entMan.GetComponent<PainComponent>(human).TimedPain, Is.Empty, "no fading pain");
                Assert.That(entMan.GetComponent<PainComponent>(human).GeneralPain, Is.EqualTo(FixedPoint2.Zero));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SoundsExist()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        await server.WaitAssertion(() =>
        {
            var protoMan = server.ResolveDependency<Robust.Shared.Prototypes.IPrototypeManager>();
            var resources = server.ResolveDependency<Robust.Shared.ContentPack.IResourceManager>();
            Assert.That(SpecialTraumaSystem.DislocationSound, Is.TypeOf<Robust.Shared.Audio.SoundCollectionSpecifier>());
            var collection = (Robust.Shared.Audio.SoundCollectionSpecifier) SpecialTraumaSystem.DislocationSound;
            Assert.That(protoMan.TryIndex<Robust.Shared.Audio.SoundCollectionPrototype>(collection.Collection!, out var proto));
            foreach (var file in proto!.PickFiles)
                Assert.That(resources.ContentFileExists(file.ToRootedPath()), $"{file} exists");

            var reset = (Robust.Shared.Audio.SoundPathSpecifier) SpecialTraumaSystem.ResetSound;
            Assert.That(resources.ContentFileExists(reset.Path.ToRootedPath()), "reset sound exists");
        });

        await pair.CleanReturnAsync();
    }
}
