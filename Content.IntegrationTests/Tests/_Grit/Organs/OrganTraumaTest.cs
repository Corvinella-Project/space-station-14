// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.Organs;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Organs;

[TestFixture]
[TestOf(typeof(OrganTraumaSystem))]
public sealed class OrganTraumaTest
{
    private const string TestModifier = "OrganTraumaTest";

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

    private static EntityUid GetPart(IEntityManager entMan, EntityUid body, BodyPartType type)
    {
        foreach (var (id, part) in entMan.System<SharedBodySystem>().GetBodyChildren(body))
        {
            if (part.PartType == type)
                return id;
        }

        Assert.Fail($"No {type} part");
        return EntityUid.Invalid;
    }

    private static Dictionary<string, float> Weights(IEntityManager entMan, EntityUid part, string? damageType)
    {
        return entMan.System<OrganTraumaSystem>()
            .GetTargetWeights(part, damageType)
            .ToDictionary(w => entMan.GetComponent<OrganComponent>(w.Organ).SlotId, w => w.Weight);
    }

    private static void Damage(IEntityManager entMan, EntityUid body, string slot, FixedPoint2 damage, string modifier = TestModifier)
    {
        var organ = GetOrgan(entMan, body, slot);
        entMan.System<TraumaSystem>().TrySetOrganDamageModifier(organ, damage, body, modifier);
    }

    private static FixedPoint2 Integrity(IEntityManager entMan, EntityUid body, string slot)
    {
        return entMan.GetComponent<OrganComponent>(GetOrgan(entMan, body, slot)).OrganIntegrity;
    }

    [Test]
    public async Task ChestAndGroinTargetWeights()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var chest = GetPart(entMan, human, BodyPartType.Chest);
            var groin = GetPart(entMan, human, BodyPartType.Groin);
            var head = GetPart(entMan, human, BodyPartType.Head);
            var sys = entMan.System<OrganTraumaSystem>();
            const float tol = 0.0001f;

            var blunt = Weights(entMan, chest, "Blunt");
            var piercing = Weights(entMan, chest, "Piercing");
            var slash = Weights(entMan, chest, "Slash");
            var heat = Weights(entMan, chest, "Heat");
            Assert.Multiple(() =>
            {
                Assert.That(blunt.Keys, Is.EquivalentTo(new[] { "lungs", "heart", "stomach" }));
                Assert.That(blunt["lungs"], Is.EqualTo(0.5f).Within(tol));
                Assert.That(blunt["heart"], Is.EqualTo(0.25f).Within(tol));
                Assert.That(blunt["stomach"], Is.EqualTo(0.25f).Within(tol));

                foreach (var w in piercing.Values.Concat(heat.Values))
                    Assert.That(w, Is.EqualTo(1f / 3f).Within(tol));
                Assert.That(piercing, Has.Count.EqualTo(3));
                Assert.That(heat, Has.Count.EqualTo(3));

                Assert.That(slash["stomach"], Is.EqualTo(0.5f).Within(tol));
                Assert.That(slash["heart"], Is.EqualTo(0.25f).Within(tol));
                Assert.That(slash["lungs"], Is.EqualTo(0.25f).Within(tol));

                foreach (var type in new[] { "Blunt", "Piercing", "Slash", "Heat", "Poison" })
                {
                    var groinWeights = Weights(entMan, groin, type);
                    Assert.That(groinWeights.Keys, Is.EquivalentTo(new[] { "kidneys", "liver", "stomach" }), type);
                    foreach (var w in groinWeights.Values)
                        Assert.That(w, Is.EqualTo(1f / 3f).Within(tol), type);
                }

                // The head is unchanged: any organ of the head equally.
                var headWeights = Weights(entMan, head, "Blunt");
                Assert.That(headWeights.Keys, Is.EquivalentTo(new[] { "brain", "eyes" }));
                Assert.That(headWeights["brain"], Is.EqualTo(0.5f).Within(tol));
            });

            // Injected rolls walk the weights in order (lungs, heart, stomach for blunt).
            Assert.Multiple(() =>
            {
                Assert.That(sys.SelectOrgan(chest, "Blunt", 0.1f), Is.EqualTo(GetOrgan(entMan, human, "lungs")));
                Assert.That(sys.SelectOrgan(chest, "Blunt", 0.6f), Is.EqualTo(GetOrgan(entMan, human, "heart")));
                Assert.That(sys.SelectOrgan(chest, "Blunt", 0.9f), Is.EqualTo(GetOrgan(entMan, human, "stomach")));
            });

            // Statistics with the real random.
            var lungs = GetOrgan(entMan, human, "lungs");
            var hits = 0;
            const int rolls = 4000;
            for (var i = 0; i < rolls; i++)
            {
                if (sys.SelectOrgan(chest, "Blunt") == lungs)
                    hits++;
            }
            Assert.That(hits / (float) rolls, Is.EqualTo(0.5f).Within(0.05f));

            // Dead organs are skipped and their weight goes to the living ones.
            Damage(entMan, human, "lungs", 1000);
            var noLungs = Weights(entMan, chest, "Blunt");
            Assert.Multiple(() =>
            {
                Assert.That(noLungs.Keys, Is.EquivalentTo(new[] { "heart", "stomach" }));
                Assert.That(noLungs["heart"], Is.EqualTo(0.5f).Within(tol));
                Assert.That(sys.HasTarget(chest, "Blunt"), Is.True);
            });

            Damage(entMan, human, "heart", 1000);
            Damage(entMan, human, "stomach", 1000);
            Assert.Multiple(() =>
            {
                Assert.That(sys.HasTarget(chest, "Blunt"), Is.False);
                Assert.That(sys.SelectOrgan(chest, "Blunt"), Is.Null);
                // The groin still has the kidneys and the liver.
                Assert.That(Weights(entMan, groin, "Blunt").Keys, Is.EquivalentTo(new[] { "kidneys", "liver" }));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrganDamageIsMultipliedWound()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var chest = GetPart(entMan, human, BodyPartType.Chest);
            var groin = GetPart(entMan, human, BodyPartType.Groin);
            var trauma = entMan.System<TraumaSystem>();
            var wounds = entMan.System<WoundSystem>();
            var damageable = entMan.System<DamageableSystem>();
            var blunt = protoMan.Index<DamageTypePrototype>("Blunt");

            // A small blunt wound on the chest (below the trauma gate) hosts the trauma.
            damageable.TryChangeDamage(human, new DamageSpecifier(blunt, 5), true, targetPart: TargetBodyPart.Chest, canMiss: false);
            var wound = wounds.GetWoundableWounds(chest).First(w => w.Comp.DamageType == "Blunt");
            var inflicter = entMan.GetComponent<TraumaInflicterComponent>(wound);
            var woundable = (chest, entMan.GetComponent<WoundableComponent>(chest));

            trauma.ApplyOrganDamage(woundable, (wound, inflicter), GetOrgan(entMan, human, "heart"), 20);
            Assert.That(Integrity(entMan, human, "heart"), Is.EqualTo((FixedPoint2) 98)); // 120 - 20 x 1.1

            // The stomach hit through the chest: its trauma sits on the groin, where the surgery can reach it.
            trauma.ApplyOrganDamage(woundable, (wound, inflicter), GetOrgan(entMan, human, "stomach"), 20);
            Assert.Multiple(() =>
            {
                Assert.That(Integrity(entMan, human, "stomach"), Is.EqualTo((FixedPoint2) 118)); // 140 - 20 x 1.1
                Assert.That(trauma.HasWoundableTrauma(groin, TraumaSystem.OrganDamage), Is.True);
            });

            // A real hit with the organ trauma forced: every organ loses 1.1x the wound growth of its trauma.
            inflicter.TraumasChances[TraumaSystem.OrganDamage] = 1;
            var before = new[] { "heart", "lungs", "stomach" }.Sum(s => Integrity(entMan, human, s).Float());
            damageable.TryChangeDamage(human, new DamageSpecifier(blunt, 40), true, targetPart: TargetBodyPart.Chest, canMiss: false);
            var after = new[] { "heart", "lungs", "stomach" }.Sum(s => Integrity(entMan, human, s).Float());
            Assert.That(after, Is.LessThan(before), "the forced organ trauma happened");

            Assert.Multiple(() =>
            {
                foreach (var slot in new[] { "heart", "lungs", "stomach" })
                {
                    var organ = entMan.GetComponent<OrganComponent>(GetOrgan(entMan, human, slot));
                    foreach (var ((id, owner), value) in organ.IntegrityModifiers)
                    {
                        Assert.That(id, Is.EqualTo("WoundableDamage"));
                        var severity = entMan.GetComponent<TraumaComponent>(owner).TraumaSeverity;
                        // The heart and the stomach got 20 by hand first (the same trauma accumulates).
                        const float mult = OrganTraumaSystem.OrganDamageMultiplier;
                        if (value.Float() > severity.Float() * mult + 0.01f)
                            Assert.That(value.Float(), Is.EqualTo(20f * mult + severity.Float() * mult).Within(0.02f), slot);
                        else
                            Assert.That(value.Float(), Is.EqualTo(severity.Float() * mult).Within(0.02f), slot);
                    }
                }
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrganPainPerStageAndMissingOrgans()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var organs = entMan.System<OrganSystem>();
            var painSys = entMan.System<BodyPainSystem>();

            FixedPoint2 OrganPain() => entMan.GetComponent<PainComponent>(human).OrganPain;

            Damage(entMan, human, "heart", 36); // 84 / 120 = 70% -> stage 1
            organs.Scan();
            Assert.That(OrganPain(), Is.EqualTo((FixedPoint2) 25));

            Damage(entMan, human, "heart", 60); // 50% -> stage 2
            organs.Scan();
            Assert.That(OrganPain(), Is.EqualTo((FixedPoint2) 50));

            Damage(entMan, human, "heart", 84); // 30% -> stage 3
            Damage(entMan, human, "lungs", 36); // stage 1
            organs.Scan();
            var pain = entMan.GetComponent<PainComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(OrganPain(), Is.EqualTo((FixedPoint2) 100));
                // Organ pain is fully part of the general pain (no limb pain here).
                Assert.That(pain.GeneralPain, Is.EqualTo((FixedPoint2) 100));
            });

            // Painkillers lower it.
            pain.Suppression = 40;
            painSys.Recalculate((human, pain));
            Assert.That(pain.GeneralPain, Is.EqualTo((FixedPoint2) 60));
            pain.Suppression = 0;

            // Healed organs: no organ pain.
            entMan.System<TraumaSystem>().TryRemoveOrganDamageModifier(GetOrgan(entMan, human, "heart"), human, TestModifier);
            entMan.System<TraumaSystem>().TryRemoveOrganDamageModifier(GetOrgan(entMan, human, "lungs"), human, TestModifier);
            organs.Scan();
            Assert.That(OrganPain(), Is.EqualTo(FixedPoint2.Zero));

            // A removed (destroyed) organ counts as its worst stage.
            var body = entMan.System<SharedBodySystem>();
            var lungs = GetOrgan(entMan, human, "lungs");
            body.RemoveOrgan(lungs);
            entMan.DeleteEntity(lungs);
            organs.Scan();
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Lungs), Is.EqualTo(3));
                Assert.That(OrganPain(), Is.EqualTo((FixedPoint2) 75));
            });

            var kidneys = GetOrgan(entMan, human, "kidneys");
            body.RemoveOrgan(kidneys);
            entMan.DeleteEntity(kidneys);
            organs.Scan();
            Assert.Multiple(() =>
            {
                Assert.That(organs.GetStage(human, OrganType.Kidneys), Is.EqualTo(2));
                // lungs 75 + kidneys 2 x 25 (no separate kidney pain any more)
                Assert.That(OrganPain(), Is.EqualTo((FixedPoint2) 125));
                Assert.That(organs.GetNaturalHealMultiplier(human, "Brute"), Is.EqualTo(0.6f).Within(0.0001f));
            });

            // The liver is still there and healthy.
            Assert.That(organs.GetStage(human, OrganType.Liver), Is.EqualTo(0));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HealOrgansIsScopedToThePart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var chest = GetPart(entMan, human, BodyPartType.Chest);
            var groin = GetPart(entMan, human, BodyPartType.Groin);
            var sys = entMan.System<OrganTraumaSystem>();

            Damage(entMan, human, "heart", 40);
            Damage(entMan, human, "stomach", 40);
            Damage(entMan, human, "eyes", 10, "BlindableDamage");

            // 30 on the chest: only the heart.
            Assert.That(sys.HealPartOrgans(chest, 30), Is.EqualTo((FixedPoint2) 30));
            Assert.Multiple(() =>
            {
                Assert.That(Integrity(entMan, human, "heart"), Is.EqualTo((FixedPoint2) 110));
                Assert.That(Integrity(entMan, human, "stomach"), Is.EqualTo((FixedPoint2) 100));
                Assert.That(Integrity(entMan, human, "eyes"), Is.EqualTo((FixedPoint2) 50));
            });

            // The rest of the heart: 10 healed, the modifier is gone (no zero leftovers).
            Assert.That(sys.HealPartOrgans(chest, 30), Is.EqualTo((FixedPoint2) 10));
            var heart = entMan.GetComponent<OrganComponent>(GetOrgan(entMan, human, "heart"));
            Assert.Multiple(() =>
            {
                Assert.That(heart.OrganIntegrity, Is.EqualTo((FixedPoint2) 120));
                Assert.That(heart.IntegrityModifiers, Is.Empty);
            });

            // The groin: 45 in total spread over the stomach (most damaged, fully healed) and the liver (5 of 10).
            Damage(entMan, human, "liver", 10);
            Assert.That(sys.HealPartOrgans(groin, 45), Is.EqualTo((FixedPoint2) 45));
            var stomach = entMan.GetComponent<OrganComponent>(GetOrgan(entMan, human, "stomach"));
            var liver = entMan.GetComponent<OrganComponent>(GetOrgan(entMan, human, "liver"));
            Assert.Multiple(() =>
            {
                Assert.That(stomach.OrganIntegrity, Is.EqualTo((FixedPoint2) 140));
                Assert.That(stomach.IntegrityModifiers, Is.Empty);
                Assert.That(liver.OrganIntegrity, Is.EqualTo((FixedPoint2) 115));
                Assert.That(liver.IntegrityModifiers.Values.All(v => v > 0), Is.True);
                // The eyes in the head were never touched.
                Assert.That(Integrity(entMan, human, "eyes"), Is.EqualTo((FixedPoint2) 50));
            });
        });

        await pair.CleanReturnAsync();
    }
}
