// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Components;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Administration.Systems;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Temperature.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// Regression: after a heal the limb pain thresholds flapped and the chat was flooded with the same pain messages.
/// </summary>
[TestFixture]
[TestOf(typeof(BodyPainSystem))]
public sealed class PainSpamTest
{
    private static readonly TargetBodyPart[] Hurt =
    {
        TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg, TargetBodyPart.LeftFoot, TargetBodyPart.RightFoot,
        TargetBodyPart.LeftHand, TargetBodyPart.RightHand, TargetBodyPart.Groin,
    };

    private static EntityUid SpawnHuman(IEntityManager entMan, Robust.Shared.Map.MapCoordinates coords)
    {
        var human = entMan.Spawn("MobHuman", coords);
        // The test map is space: no pressure or cold damage creeping into the limbs.
        entMan.RemoveComponent<BarotraumaComponent>(human);
        entMan.RemoveComponent<TemperatureDamageComponent>(human);
        return human;
    }

    private static void HurtLimbs(IEntityManager entMan, IPrototypeManager protoMan, EntityUid human)
    {
        var dmg = entMan.System<DamageableSystem>();
        foreach (var part in Hurt)
        {
            var amount = part is TargetBodyPart.LeftLeg or TargetBodyPart.RightLeg ? 45 : 30;
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), amount);
            dmg.TryChangeDamage(human, damage, true, targetPart: part, canMiss: false);
        }
    }

    private static string Dump(PainComponent comp)
    {
        return string.Join(", ", comp.LimbPain.Select(kv => $"{kv.Key}={kv.Value}/L{comp.Levels.GetValueOrDefault(kv.Key)}"))
               + " | raw " + string.Join(", ", comp.RawPain.Select(kv => $"{kv.Key}={kv.Value}/relief {comp.Relief.GetValueOrDefault(kv.Key)}"));
    }

    /// <summary>
    /// Damage, full heal (starts the Shitmed pain decay), new damage: while the decay runs, pain modifier updates
    /// must not bring the decayed pain back, the thresholds only go down and no message is repeated.
    /// </summary>
    [Test]
    public async Task HealThenNewDamageDoesNotFlap()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map.MapCoords);
            HurtLimbs(entMan, protoMan, human);
        });

        await pair.RunSeconds(2);
        await server.WaitAssertion(() => entMan.System<RejuvenateSystem>().PerformRejuvenate(human));
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<ConsciousnessSystem>().TryGetNerveSystem(human, out var nerveSys));
            Assert.That(entMan.HasComponent<PainDecayComponent>(nerveSys!.Value), "The full heal starts the pain decay");
            HurtLimbs(entMan, protoMan, human);
        });

        await pair.RunSeconds(2);

        var levels = new Dictionary<TargetBodyPart, byte>();
        var messages = 0;
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.That(comp.Levels.Values.Any(l => l > 0), $"The new damage hurts: {Dump(comp)}");
            levels = new Dictionary<TargetBodyPart, byte>(comp.Levels);
            messages = comp.MessagesSent;
        });

        for (var i = 0; i < 40; i++)
        {
            await pair.RunSeconds(1);
            await server.WaitAssertion(() =>
            {
                var comp = entMan.GetComponent<PainComponent>(human);
                foreach (var (limb, level) in comp.Levels)
                    Assert.That(level, Is.LessThanOrEqualTo(levels.GetValueOrDefault(limb)), $"{limb} went up at {i} s: {Dump(comp)}");

                levels = new Dictionary<TargetBodyPart, byte>(comp.Levels);
                // Without the message safety net: only real threshold crossings may send anything.
                comp.LevelMessageTimes.Clear();
            });
        }

        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.That(comp.MessagesSent - messages, Is.LessThanOrEqualTo(2), $"Messages after the new damage settled: {Dump(comp)}");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Damage then medicine-like healing: the message count stays bounded and nothing loops.
    /// </summary>
    [Test]
    public async Task DamageThenHealMessagesBounded()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        var messages = 0;
        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map.MapCoords);
            HurtLimbs(entMan, protoMan, human);
        });

        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            messages = entMan.GetComponent<PainComponent>(human).MessagesSent;
            var dmg = entMan.System<DamageableSystem>();
            foreach (var part in Hurt)
                dmg.TryChangeDamage(human, new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), -10), true, targetPart: part, canMiss: false);
        });

        await pair.RunSeconds(60);
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.That(comp.MessagesSent - messages, Is.LessThanOrEqualTo(Hurt.Length), $"Messages after healing: {Dump(comp)}");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// The decay after a full heal lowers the limb pain gradually, a pain modifier update in the middle does not
    /// bring the decayed pain back, and a new hit is felt in full.
    /// </summary>
    [Test]
    public async Task DecayIsMonotoneAndFreshPainStays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        FixedPoint2 initial = default;
        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map.MapCoords);
            entMan.System<DamageableSystem>().TryChangeDamage(human,
                new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), 40), true, targetPart: TargetBodyPart.LeftArm, canMiss: false);
        });

        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            initial = comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm);
            Assert.That(initial, Is.GreaterThan(FixedPoint2.New(10)), Dump(comp));
            Assert.That(entMan.System<ConsciousnessSystem>().TryGetNerveSystem(human, out var nerveSys));
            entMan.System<PainSystem>().StartPainDecay(nerveSys!.Value, nerveSys.Value.Comp.Pain, TimeSpan.FromSeconds(10), nerveSys.Value.Comp);
        });

        await pair.RunSeconds(5);
        FixedPoint2 half = default;
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            half = comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm);
            Assert.That(half, Is.LessThan(initial * 0.75f), Dump(comp));
            Assert.That(half, Is.GreaterThan(initial * 0.25f), Dump(comp));

            // A pain modifier update (here a tiny hit on another limb) recomputes from the raw pain.
            entMan.System<DamageableSystem>().TryChangeDamage(human,
                new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), 1), true, targetPart: TargetBodyPart.RightFoot, canMiss: false);
            Assert.That(comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm), Is.LessThanOrEqualTo(half), "The decayed pain does not come back");
        });

        await pair.RunSeconds(6);
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.That(comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm), Is.EqualTo(FixedPoint2.Zero), Dump(comp));

            // A new hit after the decay is felt in full (the old wound keeps only its relieved part).
            entMan.System<DamageableSystem>().TryChangeDamage(human,
                new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), 20), true, targetPart: TargetBodyPart.RightArm, canMiss: false);
        });

        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            Assert.That(comp.LimbPain.GetValueOrDefault(TargetBodyPart.RightArm), Is.GreaterThan(FixedPoint2.New(10)), Dump(comp));
            Assert.That(comp.LimbPain.GetValueOrDefault(TargetBodyPart.LeftArm), Is.EqualTo(FixedPoint2.Zero), Dump(comp));
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// A limb flapping around a threshold sends its message once per cooldown, not on every crossing.
    /// </summary>
    [Test]
    public async Task ThresholdOscillationSendsOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid human = default;
        EntityUid arm = default;
        var messages = 0;
        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map.MapCoords);
            var bodySys = entMan.System<SharedBodySystem>();
            arm = bodySys.GetBodyChildren(human).First(p => bodySys.GetTargetBodyPart(p.Component) == TargetBodyPart.LeftArm).Id;

            var painSys = entMan.System<BodyPainSystem>();
            var comp = entMan.EnsureComponent<PainComponent>(human);
            messages = comp.MessagesSent;
            for (var i = 0; i < 30; i++)
            {
                comp.RawPain[arm] = i % 2 == 0 ? 71 : 69;
                painSys.Recalculate((human, comp));
            }

            // 0 -> 3 once (the strong message), every later 2 -> 3 is the same message within the cooldown.
            Assert.That(comp.MessagesSent - messages, Is.EqualTo(1));
            Assert.That(comp.Levels[TargetBodyPart.LeftArm], Is.EqualTo(2));
            messages = comp.MessagesSent;
        });

        await pair.RunSeconds(61);
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<PainComponent>(human);
            comp.RawPain.Clear();
            comp.RawPain[arm] = 71;
            entMan.System<BodyPainSystem>().Recalculate((human, comp));
            Assert.That(comp.MessagesSent - messages, Is.EqualTo(1), "After the cooldown the threshold warns again");
        });

        await pair.CleanReturnAsync();
    }
}
