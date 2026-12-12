// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.IntegrationTests.Pair;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._CorvaxGoob.Skills;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Standing;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The bone-counting manual (commit A): the rib crusher combo (harm, harm, heavy attack), the broken ribs trauma it
/// leaves on a broken chest bone and the surgery that treats it.
/// </summary>
[TestFixture]
public sealed partial class BoneCountingManualTest
{
    private sealed class Duel
    {
        public required TestPair Pair;
        public required EntityUid Attacker;
        public required EntityUid Victim;
        public required MapCoordinates Coords;
    }

    internal static EntityUid GetPart(IEntityManager entMan, EntityUid body, TargetBodyPart target)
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

    internal static EntityUid GetBone(IEntityManager entMan, EntityUid part)
    {
        foreach (var bone in entMan.EntityQuery<BoneComponent>(true))
        {
            if (bone.BoneWoundable == part)
                return bone.Owner;
        }

        Assert.Fail("No bone");
        return EntityUid.Invalid;
    }

    private static async Task<Duel> SetupDuel(TestPair pair)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var duel = new Duel { Pair = pair, Coords = map.MapCoords, Attacker = default, Victim = default };
        await pair.Server.WaitPost(() =>
        {
            duel.Attacker = entMan.Spawn("MobHuman", map.MapCoords);
            duel.Victim = entMan.Spawn("MobHuman", map.MapCoords);
            foreach (var body in new[] { duel.Attacker, duel.Victim })
            {
                entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
                entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            }

            entMan.EnsureComponent<TargetingComponent>(duel.Attacker).Target = TargetBodyPart.Chest;

            // Learns it the way a player does: reading the book.
            var book = entMan.Spawn("GritBoneCountingManual", map.MapCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(duel.Attacker));
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.TryGetComponent<MartialArtsKnowledgeComponent>(duel.Attacker, out var knowledge));
            Assert.That(knowledge!.MartialArtsForm, Is.EqualTo(MartialArtsForms.GritBoneCounting));
            Assert.That(entMan.HasComponent<CanPerformComboComponent>(duel.Attacker));
        });
        return duel;
    }

    /// <summary>
    /// Harm, harm, heavy attack («Тяжёлая атака», recorded as Heavy in combos).
    /// </summary>
    private static void RibCrusher(IEntityManager entMan, Duel duel)
    {
        foreach (var type in new[] { ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Heavy })
        {
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, type));
        }
    }

    private static float Blunt(IEntityManager entMan, EntityUid body)
    {
        var damage = entMan.GetComponent<DamageableComponent>(body).Damage.DamageDict;
        return damage.TryGetValue("Blunt", out var blunt) ? blunt.Float() : 0f;
    }

    private static float ChestBlunt(IEntityManager entMan, EntityUid body)
    {
        var chest = GetPart(entMan, body, TargetBodyPart.Chest);
        var damage = entMan.GetComponent<DamageableComponent>(chest).Damage.DamageDict;
        return damage.TryGetValue("Blunt", out var blunt) ? blunt.Float() : 0f;
    }

    private static float Stamina(IEntityManager entMan, EntityUid body) =>
        entMan.GetComponent<StaminaComponent>(body).StaminaDamage;

    private static float Speed(IEntityManager entMan, EntityUid body) =>
        entMan.GetComponent<MovementSpeedModifierComponent>(body).CurrentWalkSpeed;

    private static float BlockedSeconds(IEntityManager entMan, EntityUid body, IGameTiming timing)
    {
        return entMan.TryGetComponent<KravMagaBlockedBreathingComponent>(body, out var blocked)
            ? (float) (blocked.BlockedTime - timing.CurTime).TotalSeconds
            : 0f;
    }

    private static void Wear(IEntityManager entMan, EntityUid body)
    {
        Assert.That(entMan.System<InventorySystem>().SpawnItemInSlot(body, "outerClothing", "ClothingOuterArmorBasic", force: true),
            "armor worn");
    }

    /// <summary>
    /// Breaks the chest bone to its last stage without rolling internal bleeding.
    /// </summary>
    private static void BreakChest(IEntityManager entMan, EntityUid body)
    {
        var chest = GetPart(entMan, body, TargetBodyPart.Chest);
        var bone = GetBone(entMan, chest);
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

        Assert.That(entMan.System<SpecialTraumaSystem>().GetBoneSeverity(chest), Is.EqualTo(BoneSeverity.Broken));
        Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False);
    }

    [Test]
    public async Task ComboDamageBreathAndSlow()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();

        float speedBefore = 0;
        await pair.Server.WaitAssertion(() =>
        {
            speedBefore = Speed(entMan, duel.Victim);
            var bluntBefore = Blunt(entMan, duel.Victim);
            var chestBefore = ChestBlunt(entMan, duel.Victim);
            var staminaBefore = Stamina(entMan, duel.Victim);

            // Two hits are not a combo yet.
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Harm));
            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Harm));
            Assert.That(Blunt(entMan, duel.Victim), Is.EqualTo(bluntBefore));
            Assert.That(entMan.HasComponent<KravMagaBlockedBreathingComponent>(duel.Victim), Is.False);

            entMan.EventBus.RaiseLocalEvent(duel.Attacker,
                new ComboAttackPerformedEvent(duel.Attacker, duel.Victim, duel.Attacker, ComboAttackType.Heavy));

            Assert.Multiple(() =>
            {
                Assert.That(Blunt(entMan, duel.Victim) - bluntBefore, Is.EqualTo(15f).Within(0.01f), "+15 Blunt");
                Assert.That(ChestBlunt(entMan, duel.Victim) - chestBefore, Is.EqualTo(15f).Within(0.01f), "on the chest");
                Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.EqualTo(3f).Within(0.1f), "breath blocked 3 s");
                Assert.That(Stamina(entMan, duel.Victim) - staminaBefore, Is.EqualTo(25f).Within(0.01f), "25 stamina damage");
            });
        });

        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Speed(entMan, duel.Victim) / speedBefore, Is.EqualTo(0.65f).Within(0.01f), "slowed by 35%");
        });

        // After 2 s the slowdown is over, the breath block (3 s) is still on.
        await pair.RunSeconds(2.5f);
        await pair.Server.WaitAssertion(() =>
        {
            // The pain of the hit slows the victim a little by itself (x0.8): only the 35% slowdown must be over.
            Assert.That(Speed(entMan, duel.Victim) / speedBefore, Is.GreaterThan(0.7f), "the 2 s slowdown is over");
            Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.GreaterThan(0f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BreathBlockStacks()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();

        await pair.Server.WaitAssertion(() =>
        {
            RibCrusher(entMan, duel);
            Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.EqualTo(3f).Within(0.1f));
            RibCrusher(entMan, duel);
            Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.EqualTo(6f).Within(0.1f), "the repeat adds 3 s");
            RibCrusher(entMan, duel);
            Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.EqualTo(9f).Within(0.1f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChestArmorPreventsStaminaAndSlow()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();

        float speedBefore = 0;
        float bluntBefore = 0;
        await pair.Server.WaitAssertion(() =>
        {
            Wear(entMan, duel.Victim);
            speedBefore = Speed(entMan, duel.Victim);
            bluntBefore = ChestBlunt(entMan, duel.Victim);
            RibCrusher(entMan, duel);

            Assert.Multiple(() =>
            {
                Assert.That(Stamina(entMan, duel.Victim), Is.EqualTo(0f), "no stamina damage");
                Assert.That(BlockedSeconds(entMan, duel.Victim, timing), Is.EqualTo(3f).Within(0.1f), "the breath is still blocked");
                Assert.That(ChestBlunt(entMan, duel.Victim), Is.GreaterThan(bluntBefore), "the extra damage still lands");
            });
        });

        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Speed(entMan, duel.Victim) / speedBefore, Is.EqualTo(1f).Within(0.01f), "no slowdown");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BrokenChestBoneGivesBrokenRibsEvenWithArmor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            Wear(entMan, duel.Victim);
            BreakChest(entMan, duel.Victim);
            var chest = GetPart(entMan, duel.Victim, TargetBodyPart.Chest);
            Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, "not before the combo");

            RibCrusher(entMan, duel);
            Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), "armor does not stop the trauma");
            Assert.That(entMan.HasComponent<BrokenRibsComponent>(duel.Victim));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BrokenRibsOnlyOnTheLastBoneStage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var chest = GetPart(entMan, duel.Victim, TargetBodyPart.Chest);
            Assert.That(special.GetBoneSeverity(chest), Is.Not.EqualTo(BoneSeverity.Broken));

            // A healthy chest.
            RibCrusher(entMan, duel);
            Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, "intact bone");

            // Every stage below the last one.
            var bone = GetBone(entMan, chest);
            var boneComp = entMan.GetComponent<BoneComponent>(bone);
            var trauma = entMan.System<TraumaSystem>();
            special.ForcedRoll = 1f;
            try
            {
                foreach (var severity in new[] { BoneSeverity.Damaged, BoneSeverity.Cracked })
                {
                    trauma.SetBoneIntegrity(bone, boneComp.IntegrityCap, boneComp);
                    trauma.ApplyDamageToBone(bone, boneComp.IntegrityCap * 0.01f, boneComp);
                    // Walks down until the wanted stage is reached.
                    var guard = 0;
                    while (boneComp.BoneSeverity < severity && guard++ < 200)
                        trauma.ApplyDamageToBone(bone, 1, boneComp);

                    Assert.That(boneComp.BoneSeverity, Is.EqualTo(severity));
                    RibCrusher(entMan, duel);
                    Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, $"{severity} is not the last stage");
                }
            }
            finally
            {
                special.ForcedRoll = null;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BrokenRibsEffects()
    {
        await using var pair = await PoolManager.GetServerClient();
        var duel = await SetupDuel(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var victim = duel.Victim;
        var chest = default(EntityUid);

        float decayBefore = 0;
        FixedPoint2 generalBefore = 0;
        await pair.Server.WaitAssertion(() =>
        {
            chest = GetPart(entMan, victim, TargetBodyPart.Chest);
            decayBefore = entMan.GetComponent<StaminaComponent>(victim).Decay;
            generalBefore = entMan.TryGetComponent<PainComponent>(victim, out var painBefore) ? painBefore.GeneralPain : 0;

            // 10 stamina damage without the trauma: exactly 10.
            entMan.System<SharedStaminaSystem>().TakeStaminaDamage(victim, 10f, visual: false);
            Assert.That(Stamina(entMan, victim), Is.EqualTo(10f).Within(0.01f));
            entMan.GetComponent<StaminaComponent>(victim).StaminaDamage = 0;

            Assert.That(special.TryAddTrauma(chest, SpecialTrauma.BrokenRibs));
        });
        await pair.RunTicksSync(3);

        await pair.Server.WaitAssertion(() =>
        {
            var pain = entMan.GetComponent<PainComponent>(victim);
            Assert.Multiple(() =>
            {
                Assert.That(pain.TraumaPain, Is.EqualTo((FixedPoint2) 30), "constant pain +30");
                Assert.That(pain.GeneralPain, Is.GreaterThan(generalBefore), "the pain is felt");
                Assert.That(entMan.GetComponent<StaminaComponent>(victim).Decay,
                    Is.EqualTo(decayBefore * 0.3f).Within(0.001f), "stamina regeneration 70% slower");
            });

            entMan.System<SharedStaminaSystem>().TakeStaminaDamage(victim, 10f, visual: false);
            Assert.That(Stamina(entMan, victim), Is.EqualTo(12f).Within(0.01f), "stamina damage +20%");
            entMan.GetComponent<StaminaComponent>(victim).StaminaDamage = 0;
        });

        // Curing restores everything.
        await pair.Server.WaitAssertion(() => Assert.That(special.TryRemoveTrauma(chest, SpecialTrauma.BrokenRibs)));
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<BrokenRibsComponent>(victim), Is.False);
                Assert.That(entMan.GetComponent<PainComponent>(victim).TraumaPain, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(entMan.GetComponent<StaminaComponent>(victim).Decay, Is.EqualTo(decayBefore).Within(0.001f),
                    "Decay restored");
            });

            entMan.System<SharedStaminaSystem>().TakeStaminaDamage(victim, 10f, visual: false);
            Assert.That(Stamina(entMan, victim), Is.EqualTo(10f).Within(0.01f), "stamina damage back to normal");
        });

        await pair.CleanReturnAsync();
    }

    #region Surgery

    private sealed class Flow
    {
        public required TestPair Pair;
        public required EntityUid Patient;
        public required EntityUid Medic;
        public required MapCoordinates Coords;
    }

    private static async Task<Flow> SetupSurgery(TestPair pair)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var flow = new Flow { Pair = pair, Coords = map.MapCoords, Patient = default, Medic = default };
        await pair.Server.WaitPost(() =>
        {
            flow.Patient = entMan.Spawn("MobHuman", map.MapCoords);
            flow.Medic = entMan.Spawn("MobHuman", map.MapCoords);
            foreach (var body in new[] { flow.Patient, flow.Medic })
            {
                entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
                entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            }

            entMan.EnsureComponent<IgnoreSkillsComponent>(flow.Medic);
            entMan.System<StandingStateSystem>().Down(flow.Patient, dropHeldItems: false);
        });
        await pair.RunTicksSync(10);
        return flow;
    }

    private const string Last = "<last step>";

    private static string? NextId(SharedSurgerySystem sys, (Entity<SurgeryComponent> Surgery, int Step)? next)
    {
        if (next == null)
            return null;

        var steps = next.Value.Surgery.Comp.Steps;
        var index = next.Value.Step >= 0 ? next.Value.Step : -next.Value.Step - 1;
        return steps[index].Id;
    }

    private static void TakeTool(Flow flow, string? tool)
    {
        var entMan = flow.Pair.Server.EntMan;
        var hands = entMan.System<SharedHandsSystem>();
        var held = hands.GetActiveItem(flow.Medic);
        if (held != null)
            hands.TryDrop(flow.Medic, held.Value, checkActionBlocker: false);
        if (tool != null)
        {
            var item = entMan.Spawn(tool, flow.Coords);
            Assert.That(hands.TryPickupAnyHand(flow.Medic, item, checkActionBlocker: false), $"{tool} picked up");
        }
    }

    private static async Task Step(Flow flow, EntityUid part, string surgery, string step, string? tool, string? expectedNext)
    {
        var server = flow.Pair.Server;
        var surgerySys = server.EntMan.System<SharedSurgerySystem>();

        await server.WaitAssertion(() =>
        {
            TakeTool(flow, tool);
            var started = surgerySys.TryDoSurgeryStep(flow.Patient, part, flow.Medic, surgery, step, out var error);
            Assert.That(started, $"{surgery}/{step} with {tool} can't start: {error}");
        });

        await server.WaitRunTicks(30 * 12);
        await flow.Pair.RunTicksSync(5);

        if (expectedNext == Last)
            return;

        await server.WaitAssertion(() =>
        {
            var next = surgerySys.GetNextStep(flow.Patient, part, surgerySys.GetSingleton(surgery)!.Value, flow.Medic);
            Assert.That(NextId(surgerySys, next), Is.EqualTo(expectedNext), $"server: next step after {step}");
        });
    }

    private static async Task OpenIncision(Flow flow, EntityUid part)
    {
        await Step(flow, part, "SurgeryOpenIncision", "SurgeryStepOpenIncisionScalpel", "Scalpel", "SurgeryStepRetractSkin");
        await Step(flow, part, "SurgeryOpenIncision", "SurgeryStepRetractSkin", "Retractor", null);
    }

    /// <summary>
    /// Breaks the chest bone, adds the bone damage trauma that the bone repair works on and the broken ribs.
    /// </summary>
    private static void PrepareChest(Flow flow, EntityUid chest, bool ribs)
    {
        var entMan = flow.Pair.Server.EntMan;
        BreakChest(entMan, flow.Patient);
        var trauma = entMan.System<TraumaSystem>();
        Assert.That(trauma.TryInflictTrauma((chest, entMan.GetComponent<WoundableComponent>(chest)), "BoneDamage", 50),
            "bone damage trauma");
        Assert.That(trauma.HasWoundableTrauma(chest, "BoneDamage"), "the bone repair has something to treat");
        if (ribs)
            Assert.That(entMan.System<SpecialTraumaSystem>().TryAddTrauma(chest, SpecialTrauma.BrokenRibs));
    }

    [Test]
    public async Task MendBonesBlockedWhileBrokenRibs()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var chest = GetPart(entMan, flow.Patient, TargetBodyPart.Chest);
        var surgerySys = entMan.System<SharedSurgerySystem>();

        await pair.Server.WaitPost(() => PrepareChest(flow, chest, true));
        await OpenIncision(flow, chest);

        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, chest, flow.Medic, "SurgeryMendBones", "SurgeryStepSawBones", out _),
                Is.False, "bone repair is blocked on the chest");
            // The ribs surgery itself is not blocked.
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, chest, flow.Medic, "GritSurgeryMendRibs", "SurgeryStepSawBones", out var error),
                $"the ribs surgery is available: {error}");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MendBonesAvailableWithoutBrokenRibs()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var chest = GetPart(entMan, flow.Patient, TargetBodyPart.Chest);
        var surgerySys = entMan.System<SharedSurgerySystem>();

        await pair.Server.WaitPost(() => PrepareChest(flow, chest, false));
        await OpenIncision(flow, chest);

        await pair.Server.WaitAssertion(() =>
        {
            TakeTool(flow, "Saw");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, chest, flow.Medic, "SurgeryMendBones", "SurgeryStepSawBones", out var error),
                $"{error}");
            Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MendRibsFlowCuresTheTraumaAndUnblocksBoneRepair()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await SetupSurgery(pair);
        var entMan = pair.Server.EntMan;
        var special = entMan.System<SpecialTraumaSystem>();
        var surgerySys = entMan.System<SharedSurgerySystem>();
        var chest = GetPart(entMan, flow.Patient, TargetBodyPart.Chest);

        await pair.Server.WaitPost(() => PrepareChest(flow, chest, true));
        await OpenIncision(flow, chest);

        const string surgery = "GritSurgeryMendRibs";
        await Step(flow, chest, surgery, "SurgeryStepSawBones", "Saw", "SurgeryStepClampInternalBleeders");
        await Step(flow, chest, surgery, "SurgeryStepClampInternalBleeders", "Hemostat", "GritSurgeryStepMendRibs");
        await Step(flow, chest, surgery, "GritSurgeryStepMendRibs", "BoneGel", Last);

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(special.HasTrauma(chest, SpecialTrauma.BrokenRibs), Is.False, "the ribs are mended");
            Assert.That(entMan.HasComponent<BrokenRibsComponent>(flow.Patient), Is.False);
            Assert.That(special.HasBoneRepairBlock(chest), Is.False);

            // Now the normal bone repair starts.
            TakeTool(flow, "BoneGel");
            Assert.That(surgerySys.TryDoSurgeryStep(flow.Patient, chest, flow.Medic, "SurgeryMendBones", "SurgeryStepMendBones", out var error),
                $"bone repair available: {error}");
        });

        await pair.CleanReturnAsync();
    }

    #endregion
}
