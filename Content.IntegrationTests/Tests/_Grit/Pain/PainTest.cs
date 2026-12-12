// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Hands.Systems;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Movement.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Pain;

[TestFixture]
[TestOf(typeof(BodyPainSystem))]
public sealed class PainTest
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

    private static void SetRaw(IEntityManager entMan, EntityUid body, params (TargetBodyPart Part, FixedPoint2 Pain)[] pain)
    {
        var comp = entMan.EnsureComponent<PainComponent>(body);
        comp.RawPain.Clear();
        foreach (var (part, value) in pain)
            comp.RawPain[GetPart(entMan, body, part)] = value;

        entMan.System<BodyPainSystem>().Recalculate((body, comp));
    }

    [Test]
    public async Task LimbPainSplitCapAndGeneral()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var painSys = entMan.System<BodyPainSystem>();

            SetRaw(entMan, human, (TargetBodyPart.LeftArm, 20), (TargetBodyPart.Head, 30));
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 20));
                Assert.That(comp.LimbPain[TargetBodyPart.Head], Is.EqualTo((FixedPoint2) 30));
                Assert.That(comp.LimbPain.ContainsKey(TargetBodyPart.RightArm), Is.False);
                // A limb feeds the general pain at half.
                Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 25));
                Assert.That(painSys.GetLevel(human, TargetBodyPart.LeftArm), Is.EqualTo(0));
                Assert.That(painSys.GetLevel(human, TargetBodyPart.Head), Is.EqualTo(0));
            });

            // The limb pain is capped by the limb integrity cap.
            var chestCap = entMan.GetComponent<WoundableComponent>(GetPart(entMan, human, TargetBodyPart.Chest)).IntegrityCap;
            SetRaw(entMan, human, (TargetBodyPart.Chest, 10000));
            Assert.Multiple(() =>
            {
                Assert.That(comp.LimbPain[TargetBodyPart.Chest], Is.EqualTo(chestCap));
                Assert.That(comp.GeneralPain, Is.EqualTo(FixedPoint2.Min(chestCap * 0.5f, 300)));
                Assert.That(painSys.GetLevel(human, TargetBodyPart.Chest), Is.EqualTo(3));
            });

            // The general pain is capped at 300.
            SetRaw(entMan, human, LimbPainThresholds.Limbs.Select(l => (l, (FixedPoint2) 10000)).ToArray());
            Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 300));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AbsoluteThresholds()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var painSys = entMan.System<BodyPainSystem>();

            void Check(TargetBodyPart part, int below, int warn, int medium, int strong)
            {
                SetRaw(entMan, human, (part, below));
                Assert.That(painSys.GetLevel(human, part), Is.EqualTo(0), $"{part} {below}");
                SetRaw(entMan, human, (part, warn));
                Assert.That(painSys.GetLevel(human, part), Is.EqualTo(1), $"{part} {warn}");
                SetRaw(entMan, human, (part, medium));
                Assert.That(painSys.GetLevel(human, part), Is.EqualTo(2), $"{part} {medium}");
                SetRaw(entMan, human, (part, strong));
                Assert.That(painSys.GetLevel(human, part), Is.EqualTo(3), $"{part} {strong}");
            }

            Assert.Multiple(() =>
            {
                Check(TargetBodyPart.LeftArm, 29, 30, 50, 70);
                Check(TargetBodyPart.RightArm, 29, 30, 50, 70);
                Check(TargetBodyPart.LeftHand, 24, 25, 40, 55);
                Check(TargetBodyPart.RightHand, 24, 25, 40, 55);
                Check(TargetBodyPart.Chest, 39, 40, 70, 90);
                Check(TargetBodyPart.Groin, 39, 40, 70, 90);
                Check(TargetBodyPart.Head, 39, 40, 70, 90);
                Check(TargetBodyPart.LeftLeg, 34, 35, 50, 70);
                Check(TargetBodyPart.RightLeg, 34, 35, 50, 70);
                Check(TargetBodyPart.LeftFoot, 29, 30, 45, 55);
                Check(TargetBodyPart.RightFoot, 29, 30, 45, 55);
            });

            // Painkillers lower every limb: below a threshold its effects stop.
            var comp = entMan.GetComponent<PainComponent>(human);
            comp.RawPain.Clear();
            comp.RawPain[GetPart(entMan, human, TargetBodyPart.LeftArm)] = 75;
            comp.Suppression = 30;
            painSys.Recalculate((human, comp));
            Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 45));
            Assert.That(painSys.GetLevel(human, TargetBodyPart.LeftArm), Is.EqualTo(1));
            comp.Suppression = 0;
            painSys.Recalculate((human, comp));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LeftHandMatchesRightHand()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var left = entMan.GetComponent<WoundableComponent>(GetPart(entMan, human, TargetBodyPart.LeftHand));
            var right = entMan.GetComponent<WoundableComponent>(GetPart(entMan, human, TargetBodyPart.RightHand));
            Assert.Multiple(() =>
            {
                Assert.That(left.IntegrityCap, Is.EqualTo((FixedPoint2) 60));
                Assert.That(left.IntegrityCap, Is.EqualTo(right.IntegrityCap));
                Assert.That(left.Thresholds, Is.EquivalentTo(right.Thresholds));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PainImmuneIgnoresPain()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.AddComponent<PainImmuneComponent>(human);
            SetRaw(entMan, human, (TargetBodyPart.LeftArm, 100), (TargetBodyPart.Chest, 100));
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(comp.Ignored);
                Assert.That(comp.GeneralPain, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(comp.Levels, Is.Empty);
            });

            // Inorganic species do not feel pain.
            var synth = entMan.Spawn("MobSynth", map.MapCoords);
            Assert.That(entMan.HasComponent<PainImmuneComponent>(synth));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ArmPainDropsItemAndFeetSlow()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid human = default;
        EntityUid item = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            item = entMan.Spawn("Crowbar", map.MapCoords);
            var hands = entMan.System<HandsSystem>();
            Assert.That(hands.TryPickupAnyHand(human, item));
            var painSys = entMan.System<BodyPainSystem>();
            Assert.That(painSys.TryGetHoldingHand(human, item, out _, out var location));

            // Medium arm pain drops what that arm holds.
            SetRaw(entMan, human, (BodyPainSystem.ArmLimb(location), 55));
            Assert.That(hands.IsHolding(human, item), Is.False);
        });

        await server.WaitAssertion(() =>
        {
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var walk = move.CurrentWalkSpeed;
            SetRaw(entMan, human, (TargetBodyPart.LeftFoot, 55), (TargetBodyPart.RightFoot, 55));
            entMan.GetComponent<PainComponent>(human).SlowUntil = TimeSpan.Zero;
            entMan.System<Content.Shared.Movement.Systems.MovementSpeedModifierSystem>().RefreshMovementSpeedModifiers(human);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(walk * 0.9f * 0.9f).Within(0.01f)); // Corvinella - multiplied
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RealDamageGoesToTheLimb()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), 25);
            entMan.System<DamageableSystem>().TryChangeDamage(human, damage, true, targetPart: TargetBodyPart.LeftArm, canMiss: false);
        });

        await pair.RunSeconds(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.TryGetComponent<PainComponent>(human, out var comp), "Pain component is created");
            Assert.Multiple(() =>
            {
                Assert.That(comp!.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm), Is.GreaterThan(FixedPoint2.Zero));
                // Some damage may spill to other parts, but the hit limb hurts the most.
                Assert.That(comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm),
                    Is.GreaterThan(comp.LimbPain.GetValueOrDefault(TargetBodyPart.RightArm)));
                var sum = comp.LimbPain.Values.Aggregate(FixedPoint2.Zero, (a, b) => a + b);
                Assert.That(comp.GeneralPain, Is.GreaterThanOrEqualTo(sum * 0.5f - 0.02f));
                Assert.That(comp.GeneralPain, Is.LessThanOrEqualTo((FixedPoint2) 300));
            });
        });

        await pair.CleanReturnAsync();
    }
}
