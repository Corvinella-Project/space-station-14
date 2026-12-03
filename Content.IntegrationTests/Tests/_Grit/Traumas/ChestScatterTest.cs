// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Trauma.Projectiles;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

/// <summary>
/// A shooter aiming at the chest sends 20% of the hits to a random other body part; other aims are unchanged.
/// </summary>
[TestFixture]
public sealed class ChestScatterTest
{
    private static Dictionary<TargetBodyPart, float> PartDamage(IEntityManager entMan, EntityUid body)
    {
        var bodySys = entMan.System<SharedBodySystem>();
        var result = new Dictionary<TargetBodyPart, float>();
        foreach (var (id, part) in bodySys.GetBodyChildren(body))
        {
            if (entMan.TryGetComponent(id, out DamageableComponent? damageable))
                result[bodySys.GetTargetBodyPart(part)] = damageable.TotalDamage.Float();
        }

        return result;
    }

    [Test]
    public async Task RollDistribution()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var gun = entMan.System<SharedGunSystem>();
            var random = server.ResolveDependency<IRobustRandom>();
            var shooter = entMan.Spawn("MobHuman", map.MapCoords);
            var targeting = entMan.GetComponent<TargetingComponent>(shooter);
            Assert.That(SharedGunSystem.ChestScatterChance, Is.EqualTo(0.2f));

            // Chest aim: about 20% go elsewhere, never to the chest, uniformly over the other ten... nine parts.
            targeting.Target = TargetBodyPart.Chest;
            const int shots = 10000;
            var counts = new Dictionary<TargetBodyPart, int>();
            var scattered = 0;
            for (var i = 0; i < shots; i++)
            {
                if (gun.RollChestScatter(shooter, random) is not { } part)
                    continue;

                scattered++;
                counts[part] = counts.GetValueOrDefault(part) + 1;
            }

            Assert.That(scattered / (float) shots, Is.EqualTo(0.2f).Within(0.02f));
            Assert.That(counts.ContainsKey(TargetBodyPart.Chest), Is.False);
            Assert.That(counts.Keys, Is.EquivalentTo(new[]
            {
                TargetBodyPart.Head, TargetBodyPart.Groin, TargetBodyPart.LeftArm, TargetBodyPart.RightArm,
                TargetBodyPart.LeftHand, TargetBodyPart.RightHand, TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg,
                TargetBodyPart.LeftFoot, TargetBodyPart.RightFoot,
            }));
            var expected = scattered / 10f;
            foreach (var (part, count) in counts)
                Assert.That(count, Is.EqualTo(expected).Within(expected * 0.3f), $"{part} is uniform");

            // The same predicted random gives the same answer (client and server agree).
            targeting.Target = TargetBodyPart.Chest;
            for (var seed = 0; seed < 200; seed++)
            {
                var first = new RobustRandom();
                var second = new RobustRandom();
                first.SetSeed(seed);
                second.SetSeed(seed);
                Assert.That(gun.RollChestScatter(shooter, first), Is.EqualTo(gun.RollChestScatter(shooter, second)));
            }

            // Any other aim, and no targeting at all: no scatter.
            foreach (var aim in new[] { TargetBodyPart.Head, TargetBodyPart.RightArm, TargetBodyPart.LeftFoot, TargetBodyPart.Groin })
            {
                targeting.Target = aim;
                for (var i = 0; i < 1000; i++)
                    Assert.That(gun.RollChestScatter(shooter, random), Is.Null, $"aim {aim}");
            }

            Assert.That(gun.RollChestScatter(null, random), Is.Null);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ProjectileHits()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid shooter = default, victim = default;
        await server.WaitPost(() =>
        {
            shooter = entMan.Spawn("MobHuman", map.MapCoords);
            victim = entMan.Spawn("MobHuman", map.MapCoords);
            foreach (var body in new[] { shooter, victim })
            {
                entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
                entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            }
        });

        async Task<(int Chest, int Other, int Total)> Fire(TargetBodyPart aim, int shots)
        {
            var chest = 0;
            var other = 0;
            var total = 0;
            for (var i = 0; i < shots; i++)
            {
                await server.WaitAssertion(() =>
                {
                    entMan.GetComponent<TargetingComponent>(shooter).Target = aim;
                    var projectile = entMan.Spawn("BulletPistol", map.MapCoords);
                    var comp = entMan.GetComponent<ProjectileComponent>(projectile);
                    comp.Shooter = shooter;
                    // A scratch: the victim survives all the shots.
                    foreach (var key in comp.Damage.DamageDict.Keys.ToList())
                        comp.Damage.DamageDict[key] = 0.01;
                    comp.Damage.DamageDict["Piercing"] = 0.01;

                    var before = PartDamage(entMan, victim);
                    entMan.System<PredictedProjectileSystem>().DoHit(projectile, victim);
                    var after = PartDamage(entMan, victim);
                    var hit = after.Where(p => p.Value > before.GetValueOrDefault(p.Key) + 0.0001f).Select(p => p.Key).ToList();
                    if (hit.Count == 0)
                        return;

                    total++;
                    if (hit.Contains(TargetBodyPart.Chest))
                        chest++;
                    else
                        other++;
                });
            }

            return (chest, other, total);
        }

        // Chest aim: 20% of the hits land elsewhere.
        var (chestHits, otherHits, total) = await Fire(TargetBodyPart.Chest, 300);
        Assert.That(total, Is.GreaterThan(250), "the shots hit something");
        Assert.That(otherHits / (float) total, Is.EqualTo(0.2f).Within(0.08f), $"chest {chestHits}, other {otherHits}");

        await pair.CleanReturnAsync();
    }
}
