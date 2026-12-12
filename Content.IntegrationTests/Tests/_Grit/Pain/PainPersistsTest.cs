// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// Pain persists while its source exists: without healing, painkillers or a full heal the general pain must not fall,
/// including once it is high (90 and above). Regression: the timed Shitmed nerve damage multiplier (x1.4) ran out and
/// the pain dropped by a fifth by itself; the pain shock "adrenaline" (x0.7) did the same.
/// </summary>
[TestFixture]
[TestOf(typeof(BodyPainSystem))]
public sealed class PainPersistsTest
{
    [TestCase(14)]
    [TestCase(20)]
    [TestCase(30)]
    public async Task HighPainDoesNotFallWithoutHealing(int perLimb)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var timing = server.ResolveDependency<IGameTiming>();

        EntityUid human = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.RemoveComponent<BarotraumaComponent>(human);
            var dmg = entMan.System<DamageableSystem>();
            var blunt = protoMan.Index<DamageTypePrototype>("Blunt");
            foreach (var part in new[] { TargetBodyPart.Chest, TargetBodyPart.Head, TargetBodyPart.LeftArm, TargetBodyPart.RightArm, TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg })
                dmg.TryChangeDamage(human, new DamageSpecifier(blunt, perLimb), true, targetPart: part, canMiss: false);
        });

        await pair.RunSeconds(2);

        var samples = new List<(double Time, FixedPoint2 Pain)>();
        for (var i = 0; i < 30; i++)
        {
            await server.WaitAssertion(() =>
            {
                samples.Add((timing.CurTime.TotalSeconds, entMan.GetComponent<PainComponent>(human).GeneralPain));
            });
            await pair.RunSeconds(5);
        }

        var peak = samples.Max(s => s.Pain);
        Assert.That(peak, Is.GreaterThanOrEqualTo((FixedPoint2) 90), "the test body must reach 90 general pain");

        // No healing, no painkillers, no full heal: the pain only grows (bleeding, worsening wounds), it never drops.
        var series = string.Join(", ", samples.Select(s => $"{s.Time:F0}s={s.Pain}"));
        for (var i = 1; i < samples.Count; i++)
        {
            Assert.That(samples[i].Pain, Is.GreaterThanOrEqualTo(samples[i - 1].Pain - 2),
                $"the pain fell from {samples[i - 1].Pain} to {samples[i].Pain} by itself at {samples[i].Time:F0}s: {series}");
        }

        await pair.CleanReturnAsync();
    }
}
