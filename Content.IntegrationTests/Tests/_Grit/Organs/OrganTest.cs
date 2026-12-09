// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Collections.Generic;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.Emoting;
using Content.Server.Body.Components;
using Content.Shared._Grit.Organs;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Body.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Prototypes;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Organs;

[TestFixture]
[TestOf(typeof(OrganSystem))]
public sealed class OrganTest
{
    private const string TestModifier = "OrganTest";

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
    /// Sets the organ integrity to <paramref name="fraction"/> of its cap and rescans the stages.
    /// </summary>
    private static void SetIntegrity(IEntityManager entMan, EntityUid body, string slot, float fraction)
    {
        var organUid = GetOrgan(entMan, body, slot);
        var organ = entMan.GetComponent<OrganComponent>(organUid);
        var trauma = entMan.System<TraumaSystem>();
        var damage = organ.IntegrityCap * (1f - fraction);
        // These tests check the organ effects alone: no internal bleeding rolls from the organ damage.
        var special = entMan.System<SpecialTraumaSystem>();
        special.ForcedRoll = 1f;
        if (damage <= 0)
            trauma.TryRemoveOrganDamageModifier(organUid, body, TestModifier, organ);
        else
            trauma.TrySetOrganDamageModifier(organUid, damage, body, TestModifier, organ);
        special.ForcedRoll = null;

        entMan.System<OrganSystem>().Scan();
    }

    private static FixedPoint2 BloodVolume(IEntityManager entMan, EntityUid body)
    {
        var bloodstream = entMan.GetComponent<BloodstreamComponent>(body);
        entMan.System<Content.Shared.Chemistry.EntitySystems.SharedSolutionContainerSystem>()
            .TryGetSolution(body, bloodstream.BloodSolutionName, out _, out var solution);
        return solution!.Volume;
    }

    [Test]
    public void StageThresholds()
    {
        Assert.Multiple(() =>
        {
            foreach (var type in new[] { OrganType.Lungs, OrganType.Heart, OrganType.Stomach, OrganType.Liver })
            {
                Assert.That(OrganSystem.StageOf(type, 1f), Is.EqualTo(0), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.71f), Is.EqualTo(0), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.7f), Is.EqualTo(1), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.51f), Is.EqualTo(1), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.5f), Is.EqualTo(2), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.31f), Is.EqualTo(2), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0.3f), Is.EqualTo(3), $"{type}");
                Assert.That(OrganSystem.StageOf(type, 0f), Is.EqualTo(3), $"{type}");
            }

            Assert.That(OrganSystem.StageOf(OrganType.Kidneys, 0.71f), Is.EqualTo(0));
            Assert.That(OrganSystem.StageOf(OrganType.Kidneys, 0.7f), Is.EqualTo(1));
            Assert.That(OrganSystem.StageOf(OrganType.Kidneys, 0.41f), Is.EqualTo(1));
            Assert.That(OrganSystem.StageOf(OrganType.Kidneys, 0.4f), Is.EqualTo(2));
            Assert.That(OrganSystem.StageOf(OrganType.Kidneys, 0.1f), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task HeartModifiers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var organs = entMan.System<OrganSystem>();

            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Heart), Is.EqualTo(0));
                Assert.That(organs.GetBloodMetabolismIntervalMultiplier(human), Is.EqualTo(1f));
                Assert.That(organs.GetChemWasteChance(human), Is.EqualTo(0f));
                Assert.That(organs.GetBloodRegenMultiplier(human), Is.EqualTo(1f));
            });

            // 70%: shake + 25 stamina damage, no passive change.
            var stamina = entMan.GetComponent<StaminaComponent>(human);
            var staminaBefore = stamina.StaminaDamage;
            SetIntegrity(entMan, human, "heart", 0.7f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Heart), Is.EqualTo(1));
                Assert.That(stamina.StaminaDamage - staminaBefore, Is.EqualTo(25f).Within(0.01f));
                Assert.That(organs.GetBloodMetabolismIntervalMultiplier(human), Is.EqualTo(1f));
                Assert.That(organs.GetBloodRegenMultiplier(human), Is.EqualTo(1f));
            });

            SetIntegrity(entMan, human, "heart", 0.5f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Heart), Is.EqualTo(2));
                Assert.That(organs.GetBloodMetabolismIntervalMultiplier(human), Is.EqualTo(2f));
                Assert.That(organs.GetChemWasteChance(human), Is.EqualTo(0.25f));
                Assert.That(organs.GetBloodRegenMultiplier(human), Is.EqualTo(1f / 3f).Within(0.0001f));
            });

            SetIntegrity(entMan, human, "heart", 0.3f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Heart), Is.EqualTo(3));
                Assert.That(organs.GetBloodMetabolismIntervalMultiplier(human), Is.EqualTo(3f));
                Assert.That(organs.GetChemWasteChance(human), Is.EqualTo(0.5f));
                Assert.That(organs.GetBloodRegenMultiplier(human), Is.EqualTo(0f));
            });

            // Healed back above the thresholds: everything stops.
            SetIntegrity(entMan, human, "heart", 1f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Heart), Is.EqualTo(0));
                Assert.That(organs.GetBloodMetabolismIntervalMultiplier(human), Is.EqualTo(1f));
                Assert.That(organs.GetChemWasteChance(human), Is.EqualTo(0f));
                Assert.That(organs.GetBloodRegenMultiplier(human), Is.EqualTo(1f));
            });
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Regression: an organ healed and damaged again around a threshold does not repeat the one-off stage effect
    /// (heart shake, stomach vomit) more often than once per cooldown.
    /// </summary>
    [Test]
    public async Task StageEntryEffectsDoNotRepeatOnFlap()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var stamina = entMan.GetComponent<StaminaComponent>(human);
            var staminaBefore = stamina.StaminaDamage;
            for (var i = 0; i < 5; i++)
            {
                SetIntegrity(entMan, human, "heart", 0.7f);
                SetIntegrity(entMan, human, "heart", 1f);
            }

            Assert.That(stamina.StaminaDamage - staminaBefore, Is.EqualTo(25f).Within(0.01f), "One heart shake for five crossings");

            var blood = BloodVolume(entMan, human);
            for (var i = 0; i < 3; i++)
            {
                SetIntegrity(entMan, human, "lungs", 0.5f);
                SetIntegrity(entMan, human, "lungs", 1f);
            }

            Assert.That(blood - BloodVolume(entMan, human), Is.EqualTo((FixedPoint2) 30), "One blood vomit for three crossings");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeartSlowsMetabolismAndStopsBloodRegen()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid human = default;
        EntityUid liver = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            liver = GetOrgan(entMan, human, "liver");
            SetIntegrity(entMan, human, "heart", 0.3f);
            entMan.System<SharedBloodstreamSystem>().TryModifyBloodLevel(human, -60);
        });

        // The liver metabolizes chemicals in the blood: its interval is three times longer now.
        var metab = entMan.GetComponent<MetabolizerComponent>(liver);
        var start = metab.NextUpdate;
        TimeSpan first = default;
        for (var i = 0; i < 600 && first == default; i++)
        {
            await server.WaitRunTicks(5);
            if (metab.NextUpdate != start)
                first = metab.NextUpdate;
        }

        TimeSpan second = default;
        for (var i = 0; i < 600 && second == default; i++)
        {
            await server.WaitRunTicks(5);
            if (metab.NextUpdate != first)
                second = metab.NextUpdate;
        }

        Assert.That(first, Is.Not.EqualTo(default(TimeSpan)));
        Assert.That(second - first, Is.EqualTo(metab.AdjustedUpdateInterval * 3));

        // No natural blood regeneration at 30%.
        FixedPoint2 before = default;
        await server.WaitPost(() => before = BloodVolume(entMan, human));
        await server.WaitRunTicks(30 * 8); // > two bloodstream updates
        await server.WaitAssertion(() =>
        {
            Assert.That(BloodVolume(entMan, human), Is.EqualTo(before));
            // Healthy heart: the blood comes back.
            SetIntegrity(entMan, human, "heart", 1f);
        });

        await server.WaitRunTicks(30 * 8);
        await server.WaitAssertion(() => Assert.That(BloodVolume(entMan, human), Is.GreaterThan(before)));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task KidneysPainAndHealing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var organs = entMan.System<OrganSystem>();

            SetIntegrity(entMan, human, "kidneys", 0.7f);
            var pain = entMan.GetComponent<PainComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Kidneys), Is.EqualTo(1));
                Assert.That(pain.GeneralPain, Is.EqualTo((FixedPoint2) 25)); // stage pain 25 only
                Assert.That(pain.OrganPain, Is.EqualTo((FixedPoint2) 25));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Brute"), Is.EqualTo(0.9f).Within(0.0001f));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Burn"), Is.EqualTo(0.9f).Within(0.0001f));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Toxin"), Is.EqualTo(1f));
            });

            SetIntegrity(entMan, human, "kidneys", 0.4f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Kidneys), Is.EqualTo(2));
                Assert.That(pain.GeneralPain, Is.EqualTo((FixedPoint2) 50)); // stage pain 50 only
                Assert.That(organs.GetNaturalHealMultiplier(human, "Brute"), Is.EqualTo(0.6f).Within(0.0001f));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Burn"), Is.EqualTo(0.6f).Within(0.0001f));
            });

            // Analgesia (pain immunity) ignores the kidney pain.
            entMan.AddComponent<PainImmuneComponent>(human);
            entMan.System<BodyPainSystem>().Recalculate((human, pain));
            Assert.That(pain.GeneralPain, Is.EqualTo(FixedPoint2.Zero));
            entMan.RemoveComponent<PainImmuneComponent>(human);
            entMan.System<BodyPainSystem>().Recalculate((human, pain));
            Assert.That(pain.GeneralPain, Is.EqualTo((FixedPoint2) 50)); // stage pain 50 only

            SetIntegrity(entMan, human, "kidneys", 1f);
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Kidneys), Is.EqualTo(0));
                Assert.That(pain.GeneralPain, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Brute"), Is.EqualTo(1f));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LiverPoisonPerDigestedUnit()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var organs = entMan.System<OrganSystem>();
            var damageable = entMan.GetComponent<DamageableComponent>(human);
            FixedPoint2 Poison() => damageable.Damage.DamageDict.GetValueOrDefault("Poison");

            // Healthy and 70%: no poison from food.
            organs.OnDigested(human, 10);
            Assert.That(Poison(), Is.EqualTo(FixedPoint2.Zero));
            SetIntegrity(entMan, human, "liver", 0.7f);
            organs.OnDigested(human, 10);
            Assert.Multiple(() =>
            {
                Assert.That(Poison(), Is.EqualTo(FixedPoint2.Zero));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Toxin"), Is.EqualTo(0.7f).Within(0.0001f));
            });

            // 50%: 0.1 poison per unit.
            SetIntegrity(entMan, human, "liver", 0.5f);
            organs.OnDigested(human, 10);
            Assert.Multiple(() =>
            {
                Assert.That(Poison().Float(), Is.EqualTo(1f).Within(0.05f)); // Shitmed part damage rounds to 0.01
                Assert.That(organs.GetNaturalHealMultiplier(human, "Toxin"), Is.EqualTo(0.5f).Within(0.0001f));
            });

            // 30%: 0.5 poison per unit, natural toxin healing stops.
            SetIntegrity(entMan, human, "liver", 0.3f);
            organs.OnDigested(human, 10);
            Assert.Multiple(() =>
            {
                Assert.That(Poison().Float(), Is.EqualTo(6f).Within(0.05f));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Toxin"), Is.EqualTo(0f));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Brute"), Is.EqualTo(1f));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LungsAndStomachBlood()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var organs = entMan.System<OrganSystem>();

            // Lungs 70%: only coughing, no blood.
            var blood = BloodVolume(entMan, human);
            SetIntegrity(entMan, human, "lungs", 0.7f);
            Assert.That(BloodVolume(entMan, human), Is.EqualTo(blood));

            // Lungs 50%: vomits 30u of own blood once.
            SetIntegrity(entMan, human, "lungs", 0.5f);
            Assert.That(blood - BloodVolume(entMan, human), Is.EqualTo((FixedPoint2) 30));
            blood = BloodVolume(entMan, human);
            SetIntegrity(entMan, human, "lungs", 0.3f);
            SetIntegrity(entMan, human, "lungs", 0.5f);
            Assert.That(BloodVolume(entMan, human), Is.EqualTo(blood), "Healing back to 50% does not vomit again");
            SetIntegrity(entMan, human, "lungs", 1f);

            // Stomach: 50% halves the digestion, 30% vomits 50u of blood.
            Assert.That(organs.GetDigestionMultiplier(human), Is.EqualTo(1f));
            SetIntegrity(entMan, human, "stomach", 0.7f);
            Assert.That(organs.GetDigestionMultiplier(human), Is.EqualTo(1f));
            SetIntegrity(entMan, human, "stomach", 0.5f);
            Assert.That(organs.GetDigestionMultiplier(human), Is.EqualTo(0.5f));
            blood = BloodVolume(entMan, human);
            SetIntegrity(entMan, human, "stomach", 0.3f);
            Assert.Multiple(() =>
            {
                Assert.That(blood - BloodVolume(entMan, human), Is.EqualTo((FixedPoint2) 50));
                Assert.That(organs.GetDigestionMultiplier(human), Is.EqualTo(0.5f));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ButtIsNotAnOrgan()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;

        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var body in protoMan.EnumeratePrototypes<BodyPrototype>())
                {
                    foreach (var (slotName, slot) in body.Slots)
                    {
                        Assert.That(slot.Organs.ContainsKey("butt"), Is.False, $"{body.ID} {slotName}");
                        Assert.That(slot.Organs.ContainsValue("Butt"), Is.False, $"{body.ID} {slotName}");
                    }
                }

                // The item itself still exists for the admin spawn menu.
                Assert.That(protoMan.HasIndex<EntityPrototype>("Butt"), Is.True);
            });

            var human = entMan.Spawn("MobHuman", map.MapCoords);
            Assert.That(entMan.System<SharedBodySystem>().GetBodyOrgans(human).Any(o => entMan.HasComponent<ButtComponent>(o.Id)), Is.False);

            var butt = entMan.Spawn("Butt", map.MapCoords);
            Assert.That(entMan.HasComponent<ButtComponent>(butt), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
