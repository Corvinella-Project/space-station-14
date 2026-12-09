// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.Overlays;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.SoftCrit;

/// <summary>
/// Corvinella - the medical HUD health bar of mobs with the soft crit. The crit threshold is raised (human 100 -> 150),
/// but an NPC goes into the full crit at 100: the old math (crit..dead) gave it a bar twice as wide as the frame.
/// </summary>
[TestFixture]
[TestOf(typeof(EntityHealthBarOverlay))]
public sealed class SoftCritHealthBarTest
{
    [Test]
    public async Task HealthBarStaysInsideTheFrame()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid npc = default, player = default;
        await server.WaitAssertion(() =>
        {
            npc = entMan.Spawn("MobHuman", map.MapCoords);
            player = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, player);
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), 110);
            entMan.System<DamageableSystem>().TryChangeDamage(npc, damage, true);
            entMan.System<DamageableSystem>().TryChangeDamage(player, damage, true);
        });

        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var cEnt = client.EntMan;
            var mobState = cEnt.System<MobStateSystem>();
            var thresholds = cEnt.System<MobThresholdSystem>();
            var softCrit = cEnt.System<SoftCritSystem>();

            (float ratio, bool inCrit) Bar(EntityUid serverUid, out float oldRatio)
            {
                var uid = pair.ToClientUid(serverUid);
                var dmg = cEnt.GetComponent<DamageableComponent>(uid);
                var state = cEnt.GetComponent<MobStateComponent>(uid);
                var total = thresholds.CheckVitalDamage(uid, dmg);
                Assert.That(thresholds.TryGetThresholdForState(uid, MobState.Critical, out var crit));
                Assert.That(thresholds.TryGetThresholdForState(uid, MobState.Dead, out var dead));
                oldRatio = mobState.IsCritical(uid, state)
                    ? 1f - ((total - crit!.Value) / (dead!.Value - crit.Value)).Float()
                    : 1f - (total / crit!.Value).Float();
                Assert.That(softCrit.GetSoftCritThreshold(uid), Is.Not.Null);
                var bar = EntityHealthBarOverlay.SoftCritBarProgress(mobState.IsAlive(uid, state),
                    mobState.IsCritical(uid, state), softCrit.IsSoftCrit(uid), total,
                    softCrit.GetSoftCritThreshold(uid)!.Value, dead!.Value);
                Assert.That(bar, Is.Not.Null);
                return bar!.Value;
            }

            var npcBar = Bar(npc, out var npcOld);
            var playerBar = Bar(player, out var playerOld);
            TestContext.Out.WriteLine($"NPC: crit={mobState.IsCritical(pair.ToClientUid(npc))} old={npcOld} new={npcBar.ratio}");
            TestContext.Out.WriteLine($"player: soft={softCrit.IsSoftCrit(pair.ToClientUid(player))} old={playerOld} new={playerBar.ratio}");

            Assert.Multiple(() =>
            {
                Assert.That(mobState.IsCritical(pair.ToClientUid(npc)), "the client also sees the NPC in the full crit at 110");
                Assert.That(cEnt.GetComponent<SoftCritComponent>(pair.ToClientUid(npc)).HasPlayer, Is.False);
                Assert.That(cEnt.GetComponent<SoftCritComponent>(pair.ToClientUid(player)).HasPlayer, Is.True);
                Assert.That(npcOld, Is.GreaterThan(1f), "the old math overflowed the bar (the reported bug)");
                Assert.That(npcBar.inCrit);
                Assert.That(npcBar.ratio, Is.EqualTo(0.9f).Within(0.02f), "110 of 100..200");

                Assert.That(softCrit.IsSoftCrit(pair.ToClientUid(player)), "a player is in the soft crit at 110");
                Assert.That(playerBar.inCrit);
                Assert.That(playerBar.ratio, Is.EqualTo(0.9f).Within(0.02f), "same bar as the NPC at the same damage");
            });
        });

        // Healthy and near-death values stay inside 0..1.
        Assert.Multiple(() =>
        {
            var b = EntityHealthBarOverlay.SoftCritBarProgress(true, false, false, FixedPoint2.New(50), FixedPoint2.New(100), FixedPoint2.New(200))!.Value;
            Assert.That(b.ratio, Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(b.inCrit, Is.False);
            b = EntityHealthBarOverlay.SoftCritBarProgress(false, true, false, FixedPoint2.New(190), FixedPoint2.New(100), FixedPoint2.New(200))!.Value;
            Assert.That(b.ratio, Is.EqualTo(0.1f).Within(0.01f));
            b = EntityHealthBarOverlay.SoftCritBarProgress(false, true, false, FixedPoint2.New(50), FixedPoint2.New(100), FixedPoint2.New(200))!.Value;
            Assert.That(b.ratio, Is.EqualTo(1f), "clamped");
        });

        await pair.CleanReturnAsync();
    }
}
