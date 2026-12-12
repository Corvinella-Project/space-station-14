// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Body.Components;
using Content.Shared._Grit.Health;
using Content.Shared._Grit.SoftCrit;
using Content.IntegrationTests.Tests._Grit.SoftCrit;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Health;

[TestFixture]
[TestOf(typeof(HealthRulesSystem))]
public sealed class HealthRulesTest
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

    private static void Hit(IEntityManager entMan, IPrototypeManager protoMan, EntityUid body, string type, TargetBodyPart part, FixedPoint2 amount)
    {
        entMan.System<DamageableSystem>().TryChangeDamage(body,
            new DamageSpecifier(protoMan.Index<DamageTypePrototype>(type), amount), true, targetPart: part, canMiss: false);
    }

    [Test]
    public void ThresholdNumbers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthRulesSystem.SlashDismemberStartDamage(80), Is.EqualTo(60.40f).Within(0.01f));
            Assert.That(HealthRulesSystem.BluntDestroyDamage(80), Is.EqualTo(170.80f).Within(0.02f));
            Assert.That(HealthRulesSystem.SlashDismemberStartDamage(60), Is.EqualTo(50.25f).Within(0.01f));
            Assert.That(HealthRulesSystem.BluntDestroyDamage(60), Is.EqualTo(150.49f).Within(0.02f));
            Assert.That(HealthRulesSystem.SlashDismemberStartDamage(125), Is.EqualTo(85.09f).Within(0.01f));
            Assert.That(HealthRulesSystem.BluntDestroyDamage(125), Is.EqualTo(220.17f).Within(0.02f));
            Assert.That(HealthRulesSystem.CanBluntDestroy(BodyPartType.Chest), Is.False);
            Assert.That(HealthRulesSystem.CanBluntDestroy(BodyPartType.Groin), Is.False);
            Assert.That(HealthRulesSystem.CanBluntDestroy(BodyPartType.Head));
        });
    }

    [Test]
    public async Task SlashCurveOffsetAndNoBluntDismemberment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ProtoMan;

        await server.WaitAssertion(() =>
        {
            var proto = protoMan.Index<TraumaTypePrototype>(TraumaSystem.Dismemberment);
            var causes = proto.Causes!.OfType<WoundSeverityCause>().ToList();
            Assert.That(causes.Any(c => c.DamageAllowed("Slash")));
            Assert.That(causes.Any(c => c.DamageAllowed("Piercing")));
            Assert.That(causes.Any(c => c.DamageAllowed("Blunt")), Is.False, "blunt must never dismember");

            var chance = causes.Select(c => c.Chance).OfType<DismembermentChance>().Single();
            Assert.That(chance.DamageTypeOffsets.GetValueOrDefault("Slash"), Is.EqualTo(30f));
            Assert.That(chance.DamageTypeOffsets.ContainsKey("Piercing"), Is.False);

            // Arm (cap 80): the zero line moves from ~49.6 to ~19.6 integrity.
            Assert.Multiple(() =>
            {
                Assert.That(chance.BaseChance(49.5f, 80, 1, 0), Is.GreaterThan(0f));
                Assert.That(chance.BaseChance(49.7f, 80, 1, 0), Is.LessThan(0f));
                Assert.That(chance.BaseChance(19.5f, 80, 1, 30), Is.GreaterThan(0f));
                Assert.That(chance.BaseChance(19.7f, 80, 1, 30), Is.LessThan(0f));
                // Hand (cap 60) ~39.8 -> ~9.8, head (cap 125) ~69.9 -> ~39.9.
                Assert.That(chance.BaseChance(9.6f, 60, 1, 30), Is.GreaterThan(0f));
                Assert.That(chance.BaseChance(9.9f, 60, 1, 30), Is.LessThan(0f));
                Assert.That(chance.BaseChance(39.8f, 125, 1, 30), Is.GreaterThan(0f));
                Assert.That(chance.BaseChance(40f, 125, 1, 30), Is.LessThan(0f));
                // The curve is the same, only shifted by 30 damage.
                Assert.That(chance.BaseChance(10f, 80, 1, 30), Is.EqualTo(chance.BaseChance(40f, 80, 1, 0)).Within(1e-4f));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RegenLimitsPerPart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var health = entMan.System<HealthRulesSystem>();
            var human = entMan.Spawn("MobHuman", map.MapCoords);

            foreach (var (target, limit) in new (TargetBodyPart, int)[]
                     {
                         (TargetBodyPart.Head, 50), (TargetBodyPart.Chest, 50), (TargetBodyPart.Groin, 50),
                         (TargetBodyPart.LeftArm, 40), (TargetBodyPart.RightLeg, 40),
                         (TargetBodyPart.LeftHand, 40), (TargetBodyPart.RightFoot, 40),
                     })
            {
                var part = GetPart(entMan, human, target);
                var real = entMan.GetComponent<WoundableComponent>(part);
                var cap = real.IntegrityCap;
                var below = new WoundableComponent { IntegrityCap = cap, WoundableIntegrity = cap - (limit - 0.5f) };
                var at = new WoundableComponent { IntegrityCap = cap, WoundableIntegrity = cap - limit };
                var healthy = new WoundableComponent { IntegrityCap = cap, WoundableIntegrity = cap };
                Assert.Multiple(() =>
                {
                    Assert.That(health.GetRegenLimit(part), Is.EqualTo((FixedPoint2) limit), target.ToString());
                    Assert.That(health.CanNaturallyHeal(part, below), target.ToString());
                    Assert.That(health.CanNaturallyHeal(part, at), Is.False, target.ToString());
                    Assert.That(health.CanNaturallyHeal(part, healthy), Is.False, target.ToString());
                });
            }

            // Data driven override.
            var arm = GetPart(entMan, human, TargetBodyPart.LeftArm);
            entMan.AddComponent(arm, new RegenLimitComponent { Limit = 10 });
            Assert.That(health.GetRegenLimit(arm), Is.EqualTo((FixedPoint2) 10));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RegenStopsAtLimitInGame()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        EntityUid human = default;
        EntityUid light = default;
        EntityUid heavy = default;
        FixedPoint2 lightStart = default;
        FixedPoint2 heavyStart = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            // The test map is space: no pressure / breathing damage during the wait. Heat: no bleeding, no fractures.
            entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(human);
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(human);
            Hit(entMan, protoMan, human, "Heat", TargetBodyPart.LeftArm, 20);
            Hit(entMan, protoMan, human, "Heat", TargetBodyPart.RightArm, 45);
            light = GetPart(entMan, human, TargetBodyPart.LeftArm);
            heavy = GetPart(entMan, human, TargetBodyPart.RightArm);
            lightStart = entMan.GetComponent<WoundableComponent>(light).WoundableIntegrity;
            heavyStart = entMan.GetComponent<WoundableComponent>(heavy).WoundableIntegrity;
        });

        await server.WaitRunTicks(600); // 20 s

        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(entMan.GetComponent<WoundableComponent>(light).WoundableIntegrity, Is.GreaterThan(lightStart));
                Assert.That(entMan.GetComponent<WoundableComponent>(heavy).WoundableIntegrity, Is.EqualTo(heavyStart));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BluntDestroysAtTwiceSlashStart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var health = entMan.System<HealthRulesSystem>();
        EntityUid human = default;
        EntityUid arm = default;
        EntityUid hand = default;
        EntityUid chest = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            arm = GetPart(entMan, human, TargetBodyPart.LeftArm);
            hand = GetPart(entMan, human, TargetBodyPart.LeftHand);
            chest = GetPart(entMan, human, TargetBodyPart.Chest);

            // 17 x 10 = 170 < 170.8 (twice the slash start + 50): the arm stays, beaten past zero integrity.
            for (var i = 0; i < 17; i++)
                Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.LeftArm, 10);

            // The chest never gets destroyed this way (and 300 < 400 does not gib).
            Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.Chest, 300);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(health.GetAccumulatedBlunt(arm), Is.EqualTo((FixedPoint2) 170));
            Assert.That(entMan.GetComponent<WoundableComponent>(arm).WoundableIntegrity, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(entMan.GetComponent<BodyPartComponent>(arm).Body, Is.EqualTo(human), "blunt must not tear the arm off");
            Assert.That(entMan.GetComponent<BodyPartComponent>(chest).Body, Is.EqualTo(human));

            Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.LeftArm, 1);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            // Destroyed with its children, not dropped intact.
            Assert.That(entMan.Deleted(arm) || entMan.IsQueuedForDeletion(arm), "arm destroyed");
            Assert.That(entMan.Deleted(hand) || entMan.IsQueuedForDeletion(hand) || entMan.GetComponent<BodyPartComponent>(hand).Body == null);
            Assert.That(entMan.Deleted(chest), Is.False);
            Assert.That(entMan.Deleted(human), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GibOnlyFromChestAndGroin()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            // Limbs and hands: 4 x 80 + 2 x 60 = 440 blunt on the body, none of it on the chest / groin.
            foreach (var part in new[] { TargetBodyPart.LeftArm, TargetBodyPart.RightArm, TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg })
                Hit(entMan, protoMan, human, "Blunt", part, 100);
            foreach (var part in new[] { TargetBodyPart.LeftHand, TargetBodyPart.RightHand })
                Hit(entMan, protoMan, human, "Blunt", part, 90);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.Deleted(human) || entMan.IsQueuedForDeletion(human), Is.False, "limb damage must not gib");
            Assert.That(entMan.GetComponent<DamageableComponent>(human).Damage.DamageDict["Blunt"], Is.GreaterThanOrEqualTo((FixedPoint2) 400));
            Assert.That(entMan.System<HealthRulesSystem>().GetPartsDamage(human, "Blunt", BodyPartType.Chest | BodyPartType.Groin),
                Is.EqualTo(FixedPoint2.Zero));

            Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.Chest, 250);
            Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.Groin, 100);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
            Assert.That(entMan.Deleted(human) || entMan.IsQueuedForDeletion(human), Is.False, "350 on the chest and groin is not enough"));

        await server.WaitAssertion(() => Hit(entMan, protoMan, human, "Blunt", TargetBodyPart.Chest, 60));
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
            Assert.That(entMan.Deleted(human) || entMan.IsQueuedForDeletion(human), "400 on the chest and groin gibs"));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SoftCritSuffocates()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        EntityUid human = default;
        EntityUid healthy = default;
        RespiratorStatus status = default;
        FixedPoint2 asphyxiation = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            healthy = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, human);
            entMan.System<DamageableSystem>().TryChangeDamage(human,
                new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), 105), true, targetPart: TargetBodyPart.Chest, canMiss: false);
        });

        await server.WaitRunTicks(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<SoftCritSystem>().IsSoftCrit(human));
            var respirator = entMan.GetComponent<RespiratorComponent>(human);
            entMan.System<Content.Server.Body.Systems.RespiratorSystem>().UpdateSaturation(human,
                respirator.SuffocationThreshold - 1 - respirator.Saturation, respirator);
            status = respirator.Status;
            asphyxiation = entMan.GetComponent<DamageableComponent>(human).Damage.DamageDict.GetValueOrDefault("Asphyxiation");
        });

        // A few respirator cycles (2 s each).
        await server.WaitRunTicks(30 * 5);
        await server.WaitAssertion(() =>
        {
            var respirator = entMan.GetComponent<RespiratorComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(entMan.System<SoftCritSystem>().IsSoftCrit(human) || !entMan.System<Content.Shared.Mobs.Systems.MobStateSystem>().IsAlive(human));
                // No inhale / exhale cycle at all.
                Assert.That(respirator.Status, Is.EqualTo(status));
                Assert.That(respirator.Saturation, Is.LessThan(respirator.SuffocationThreshold));
                Assert.That(entMan.GetComponent<DamageableComponent>(human).Damage.DamageDict.GetValueOrDefault("Asphyxiation"),
                    Is.GreaterThan(asphyxiation));
            });

            // CPR is offered in soft crit like in crit.
            var verbs = entMan.System<SharedVerbSystem>().GetLocalVerbs(human, healthy, typeof(InnateVerb));
            Assert.That(verbs.Any(v => v.Text == Robust.Shared.Localization.Loc.GetString("cpr-verb")), "CPR verb in soft crit");
            // ... but never to yourself.
            var self = entMan.System<SharedVerbSystem>().GetLocalVerbs(human, human, typeof(InnateVerb));
            Assert.That(self.Any(v => v.Text == Robust.Shared.Localization.Loc.GetString("cpr-verb")), Is.False, "no CPR on yourself");
            var other = entMan.Spawn("MobHuman", map.MapCoords);
            var none = entMan.System<SharedVerbSystem>().GetLocalVerbs(healthy, other, typeof(InnateVerb));
            Assert.That(none.Any(v => v.Text == Robust.Shared.Localization.Loc.GetString("cpr-verb")), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}
