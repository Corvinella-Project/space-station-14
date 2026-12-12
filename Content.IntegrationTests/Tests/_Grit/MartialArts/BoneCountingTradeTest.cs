// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Shared.MartialArts;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared._Shitmed.Damage;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Alert;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Gravity;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// «Размен» of the bone-counting manual: +1% unarmed damage per point of damage taken, no more than +100%, and the
/// damage counted stops at the crit threshold.
/// </summary>
[TestFixture]
public sealed class BoneCountingTradeTest
{
    private static readonly ProtoId<AlertPrototype> TradeAlert = "GritBoneCountingTrade";

    private static void SetTaken(RobustIntegrationTest.ServerIntegrationInstance server, EntityUid mob, float amount)
    {
        var damageable = server.System<DamageableSystem>();
        damageable.ClearAllDamage(mob);
        if (amount <= 0f)
            return;

        var spec = new DamageSpecifier();
        spec.DamageDict["Blunt"] = FixedPoint2.New(amount);
        damageable.TryChangeDamage(mob, spec, ignoreResistances: true, ignoreGlobalModifiers: true, canMiss: false,
            splitDamage: SplitDamageBehavior.SplitEnsureAll);
    }

    [Test]
    public async Task BonusFollowsDamageTakenAndCapsAtCritAndAtOneHundredPercent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var art = server.System<SharedMartialArtsSystem>();
        var thresholds = server.System<MobThresholdSystem>();
        var alerts = server.System<AlertsSystem>();
        var map = await pair.CreateTestMap();

        EntityUid fighter = default, stranger = default;
        await server.WaitPost(() =>
        {
            fighter = entMan.SpawnEntity("MobHuman", map.GridCoords);
            stranger = entMan.SpawnEntity("MobHuman", map.GridCoords);
            entMan.RemoveComponent<BarotraumaComponent>(fighter);
            entMan.RemoveComponent<BarotraumaComponent>(stranger);
            var book = entMan.SpawnEntity("GritBoneCountingManual", map.GridCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(fighter));
        });
        await server.WaitRunTicks(5);

        // No damage taken - no bonus, no alert.
        await server.WaitAssertion(() =>
        {
            Assert.That(art.GetGritTradeBonus(fighter), Is.EqualTo(0f), "no damage - no bonus");
            Assert.That(alerts.IsShowingAlert(fighter, TradeAlert), Is.False, "no alert without damage");
        });

        // 50 damage - +50%.
        await server.WaitPost(() => SetTaken(server, fighter, 50f));
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var taken = entMan.GetComponent<DamageableComponent>(fighter).TotalDamage.Float();
            Assert.That(taken, Is.EqualTo(50f).Within(0.5f), "premise: 50 damage taken");
            Assert.That(art.GetGritTradeBonus(fighter), Is.EqualTo(0.5f).Within(0.01f), "+1% per point of damage");
            Assert.That(alerts.IsShowingAlert(fighter, TradeAlert), Is.True, "the alert is shown while the bonus is above 0");
            Assert.That(art.GetGritTradeBonus(stranger), Is.EqualTo(0f), "someone who doesn't know the art gets nothing");
        });

        // The damage counted stops at the crit threshold: crit 40 with 70 damage taken gives +40%.
        await server.WaitPost(() =>
        {
            SetTaken(server, fighter, 70f);
            thresholds.SetMobStateThreshold(fighter, FixedPoint2.New(500), MobState.Dead);
            thresholds.SetMobStateThreshold(fighter, FixedPoint2.New(40), MobState.Critical);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var taken = entMan.GetComponent<DamageableComponent>(fighter).TotalDamage.Float();
            Assert.That(taken, Is.EqualTo(70f).Within(0.5f), "premise: 70 damage taken");
            Assert.That(art.GetGritTradeBonus(fighter), Is.EqualTo(0.4f).Within(0.01f), "capped at the crit threshold");
        });

        // And +100% is the ceiling: crit 300 with 150 damage... and 250 damage taken against crit 400.
        await server.WaitPost(() =>
        {
            thresholds.SetMobStateThreshold(fighter, FixedPoint2.New(900), MobState.Dead);
            thresholds.SetMobStateThreshold(fighter, FixedPoint2.New(400), MobState.Critical);
            // Set straight on the entity: the body parts would cap what a hit can add.
            var spec = new DamageSpecifier();
            spec.DamageDict["Blunt"] = FixedPoint2.New(250);
            server.System<DamageableSystem>().SetDamageSpecifier(fighter, spec);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var taken = entMan.GetComponent<DamageableComponent>(fighter).TotalDamage.Float();
            Assert.That(taken, Is.GreaterThan(150f), "premise: far more than 100 damage taken");
            Assert.That(art.GetGritTradeBonus(fighter), Is.EqualTo(1f).Within(0.0001f), "never above +100%");
        });

        // Healed - the alert goes away.
        await server.WaitPost(() => SetTaken(server, fighter, 0f));
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(art.GetGritTradeBonus(fighter), Is.EqualTo(0f));
            Assert.That(alerts.IsShowingAlert(fighter, TradeAlert), Is.False, "the alert goes away when healed");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// The real punch: a fighter with 50 damage hits half as hard again as an unhurt one.
    /// </summary>
    [Test]
    public async Task RealPunchHitsHarderWithDamageTaken()
    {
        var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var timing = server.Timing;
        var melee = server.System<SharedMeleeWeaponSystem>();
        var xform = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();
        await server.WaitPost(() =>
        {
            var mapSys = server.System<SharedMapSystem>();
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            server.System<GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);

        EntityUid attacker = default, victim = default;
        await server.WaitPost(() =>
        {
            attacker = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            victim = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            CombatTestTiming.LegacyAll(entMan);
            foreach (var mob in new[] { attacker, victim })
            {
                server.System<SharedCombatModeSystem>().SetInCombatMode(mob, true);
                entMan.RemoveComponent<BarotraumaComponent>(mob);
            }

            entMan.EnsureComponent<TargetingComponent>(attacker).Target = TargetBodyPart.Chest;
            var book = entMan.SpawnEntity("GritBoneCountingManual", map.GridCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(attacker));
        });
        await server.WaitRunTicks(5);

        int Ticks(double seconds) => (int) Math.Ceiling(seconds / timing.TickPeriod.TotalSeconds);

        async Task<float> Punch(float attackerTaken)
        {
            await server.WaitPost(() =>
            {
                SetTaken(server, victim, 0f);
                SetTaken(server, attacker, attackerTaken);
                xform.SetCoordinates(victim, map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
                server.System<SharedPhysicsSystem>().SetLinearVelocity(victim, Vector2.Zero);
                xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
            });
            await server.WaitRunTicks(3);
            var before = 0f;
            await server.WaitPost(() =>
            {
                before = entMan.GetComponent<DamageableComponent>(victim).TotalDamage.Float();
                Assert.That(melee.TryGetWeapon(attacker, out var weaponUid, out var weapon), Is.True);
                weapon!.NextAttack = TimeSpan.Zero;
                entMan.RemoveComponent<Content.Grit.Shared.Combat.Components.CombatAttackCooldownComponent>(attacker);
                Assert.That(melee.AttemptLightAttack(attacker, weaponUid, weapon, victim), Is.True, "punch");
            });
            await server.WaitRunTicks(Ticks(0.6));
            var after = 0f;
            await server.WaitPost(() => after = entMan.GetComponent<DamageableComponent>(victim).TotalDamage.Float());
            return after - before;
        }

        var plain = await Punch(0f);
        var hurt = await Punch(50f);
        var plainAgain = await Punch(0f);

        Assert.That(plain, Is.GreaterThan(0f), "the punch did damage");
        Assert.That(plainAgain, Is.EqualTo(plain).Within(0.2f), "the punch is deterministic");
        Assert.That(hurt / plain, Is.EqualTo(1.5f).Within(0.05f), "+50% for 50 damage taken");

        await pair.CleanReturnAsync();
    }
}
