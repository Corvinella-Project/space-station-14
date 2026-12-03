// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat stage 2: wind-up on every melee item, the swing landing where the attacker aims at release,
/// the parry flash, the exemption, and momentum (speed towards the target and mass).
/// </summary>
[TestFixture]
public sealed class CombatStage2Test
{
    private const string Mob = "MobHuman";

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public SharedTransformSystem Xform = default!;
        public SharedPhysicsSystem Physics = default!;
        public TestMapData Map = default!;
    }

    private static async Task<Ctx> Setup()
    {
        var pair = await PoolManager.GetServerClient();
        var ctx = new Ctx
        {
            Pair = pair,
            EntMan = pair.Server.EntMan,
            Timing = pair.Server.Timing,
            Melee = pair.Server.System<SharedMeleeWeaponSystem>(),
            Windup = pair.Server.System<CombatWindupSystem>(),
            Block = pair.Server.System<CombatBlockSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
            Physics = pair.Server.System<SharedPhysicsSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();

        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -6; x <= 6; x++)
            {
                for (var y = -6; y <= 6; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset, string proto = Mob)
    {
        var uid = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        // The test map is a vacuum: low pressure deals Blunt damage.
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static FixedPoint2 Dmg(Ctx ctx, EntityUid uid, string type = "Blunt")
    {
        var dict = ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict;
        return dict.TryGetValue(type, out var v) ? v : FixedPoint2.Zero;
    }

    private static int Ticks(Ctx ctx, double seconds)
    {
        return (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);
    }

    private static void ScaleDensity(Ctx ctx, EntityUid uid, float factor)
    {
        var fixtures = ctx.EntMan.GetComponent<FixturesComponent>(uid);
        foreach (var (id, fixture) in fixtures.Fixtures)
        {
            ctx.Physics.SetDensity(uid, id, fixture, fixture.Density * factor, manager: fixtures);
        }
    }

    private static float Mass(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<PhysicsComponent>(uid).Mass;

    private static EntityUid GiveItem(Ctx ctx, EntityUid mob, string proto)
    {
        var hands = ctx.Pair.Server.System<SharedHandsSystem>();
        var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
        combat.SetInCombatMode(mob, false);
        var item = ctx.EntMan.SpawnEntity(proto, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        Assert.That(hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, $"pickup {proto}");
        combat.SetInCombatMode(mob, true);
        return item;
    }

    private static bool Swing(Ctx ctx, EntityUid user, EntityUid weapon, EntityUid target)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(weapon);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, weapon, melee, target);
    }

    private static TimeSpan PendingDuration(Ctx ctx, EntityUid weapon)
    {
        var w = ctx.EntMan.GetComponent<MeleeWindupComponent>(weapon);
        return w.WindupEnd - w.WindupStart;
    }

    [Test]
    public async Task AllMeleeItemsGetWindup()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            foreach (var proto in new[] { "Crowbar", "Machete", "FireAxe", "Spear", "Wrench" })
            {
                var item = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords);
                CombatTestTiming.LegacyAll(ctx.EntMan);
                Assert.That(ctx.EntMan.TryGetComponent<MeleeWindupComponent>(item, out var windup), Is.True, $"{proto} has no wind-up");
                Assert.That(windup!.LightWindup, Is.GreaterThan(TimeSpan.Zero), proto);
                Assert.That(windup.HeavyWindup, Is.GreaterThan(TimeSpan.Zero), proto);
            }

            var human = SpawnMob(ctx, new Vector2(2.5f, 2.5f));
            Assert.That(ctx.EntMan.GetComponent<MeleeWindupComponent>(human).LightWindup.TotalSeconds, Is.EqualTo(0.3).Within(0.001), "fist wind-up");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task WeaponWindupDelaysDamage()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default, crowbar = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            crowbar = GiveItem(ctx, attacker, "Crowbar");
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, attacker, crowbar, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.True, "crowbar swing is not wound up");
            Assert.That(Dmg(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "crowbar hit at once");
        });
        var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(crowbar).LightWindup.TotalSeconds;
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, windup) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Dmg(ctx, defender), Is.GreaterThan(FixedPoint2.Zero), "crowbar never landed"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SwingLandsWhereAimedAtRelease()
    {
        var ctx = await Setup();
        EntityUid attacker = default, east = default, north = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            east = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            north = SpawnMob(ctx, new Vector2(0.5f, 1.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        // Started at the east one, then the aim swings north mid wind-up.
        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, attacker, attacker, east), Is.True));
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            ctx.Windup.SetWindupAim(attacker, windup, ctx.EntMan.GetComponent<TransformComponent>(north).Coordinates, north);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, north), Is.GreaterThan(FixedPoint2.Zero), "swing did not follow the aim");
            Assert.That(Dmg(ctx, east), Is.EqualTo(FixedPoint2.Zero), "swing still hit where it started");
        });

        // Aim moved to empty floor: a whiff, nobody is hit.
        var eastBefore = FixedPoint2.Zero;
        var northBefore = FixedPoint2.Zero;
        await ctx.Pair.Server.WaitPost(() =>
        {
            eastBefore = Dmg(ctx, east);
            northBefore = Dmg(ctx, north);
            Assert.That(Swing(ctx, attacker, attacker, east), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            ctx.Windup.SetWindupAim(attacker, windup, ctx.Map.GridCoords.Offset(new Vector2(-0.5f, 0.5f)), null);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, east), Is.LessThanOrEqualTo(eastBefore), "aimed at the floor but hit the east mob");
            Assert.That(Dmg(ctx, north), Is.LessThanOrEqualTo(northBefore), "aimed at the floor but hit the north mob");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExemptMobHasNoWindup()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.EntMan.AddComponent<MeleeWindupExemptComponent>(attacker);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, attacker, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            Assert.That(Dmg(ctx, defender), Is.GreaterThan(FixedPoint2.Zero), "exempt mob's punch was delayed");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryFlashLastsOneSecond()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, attacker, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) - 3);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(6);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "no parry happened");
            Assert.That(ctx.Block.IsParryFlashing(defender), Is.True, "no gold shield after the parry");
            ctx.Block.StopBlock(defender);
            Assert.That(ctx.Block.IsParryFlashing(defender), Is.True, "gold shield must outlast the block itself");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.05));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Block.IsParryFlashing(defender), Is.False, "gold shield stayed longer than 1 s"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpeedBonusFormula()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            var target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            var east = new Vector2(1f, 0f);
            float Bonus(float speed)
            {
                ctx.Physics.SetLinearVelocity(attacker, east * speed);
                return ctx.Windup.GetMomentumSpeedBonus(attacker, target);
            }

            Assert.That(Bonus(0f), Is.EqualTo(0f).Within(0.001f));
            Assert.That(Bonus(2.5f), Is.EqualTo(0f).Within(0.001f), "walk speed gives nothing");
            Assert.That(Bonus(3.5f), Is.EqualTo(0.075f).Within(0.001f), "half way to sprint");
            Assert.That(Bonus(4.5f), Is.EqualTo(0.15f).Within(0.001f), "sprint");
            Assert.That(Bonus(8f), Is.EqualTo(0.15f).Within(0.001f), "capped");
            Assert.That(Bonus(-3f), Is.EqualTo(-0.10f).Within(0.001f), "moving away");

            // Sideways speed doesn't count.
            ctx.Physics.SetLinearVelocity(attacker, new Vector2(0f, 4.5f));
            Assert.That(ctx.Windup.GetMomentumSpeedBonus(attacker, target), Is.EqualTo(0f).Within(0.001f), "sideways movement counted");

            Assert.That(Mass(ctx, attacker), Is.EqualTo(71.2f).Within(1f), "human baseline mass changed");
            Assert.That(ctx.Windup.GetMomentumMassBonus(attacker), Is.EqualTo(0f).Within(0.01f));
            Assert.That(ctx.Windup.GetWindupMassMultiplier(attacker), Is.EqualTo(1f).Within(0.01f));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SprintTowardsTargetHitsHarder()
    {
        var ctx = await Setup();
        EntityUid runner = default, runTarget = default, stander = default, standTarget = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            runner = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            runTarget = SpawnMob(ctx, new Vector2(1.8f, 0.5f));
            stander = SpawnMob(ctx, new Vector2(0.5f, 3.5f));
            standTarget = SpawnMob(ctx, new Vector2(1.8f, 3.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, runner, runner, runTarget), Is.True);
            Assert.That(Swing(ctx, stander, stander, standTarget), Is.True);
        });

        // Charge in over the last ticks of the wind-up.
        var total = Ticks(ctx, 0.3);
        await ctx.Pair.Server.WaitRunTicks(total - 3);
        for (var i = 0; i < 6; i++)
        {
            await ctx.Pair.Server.WaitPost(() => ctx.Physics.SetLinearVelocity(runner, new Vector2(5.5f, 0f)));
            await ctx.Pair.Server.WaitRunTicks(1);
        }
        await ctx.Pair.Server.WaitPost(() => ctx.Physics.SetLinearVelocity(runner, Vector2.Zero));
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var run = Dmg(ctx, runTarget).Float();
            var stand = Dmg(ctx, standTarget).Float();
            Assert.That(stand, Is.GreaterThan(0f), "standing punch missed");
            Assert.That(run, Is.GreaterThan(stand * 1.05f), $"sprinting punch {run} not stronger than standing {stand}");
            Assert.That(run, Is.LessThanOrEqualTo(stand * 1.151f), "speed bonus above +15%");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeavierHitsHarderSlashGetsHalf()
    {
        var ctx = await Setup();
        EntityUid heavy = default, normal = default, tHeavy = default, tNormal = default;
        EntityUid macheteHeavy = default, macheteNormal = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            heavy = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            tHeavy = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            normal = SpawnMob(ctx, new Vector2(0.5f, 3.5f));
            tNormal = SpawnMob(ctx, new Vector2(1.5f, 3.5f));
            ScaleDensity(ctx, heavy, 2f); // ~142 kg: mass bonus (2 - 1) * 0.5 = +50%, capped at +20%
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Mass(ctx, heavy), Is.EqualTo(Mass(ctx, normal) * 2f).Within(1f));
            Assert.That(ctx.Windup.GetMomentumMassBonus(heavy), Is.EqualTo(0.20f).Within(0.001f));
            Assert.That(ctx.Windup.GetWindupMassMultiplier(heavy), Is.EqualTo(1.15f).Within(0.001f), "heavy wind-up multiplier");
        });

        // Fists: Blunt gets the full +20%.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, heavy, heavy, tHeavy), Is.True);
            Assert.That(Swing(ctx, normal, normal, tNormal), Is.True);
            Assert.That(PendingDuration(ctx, heavy).TotalSeconds, Is.EqualTo(0.3 * 1.15).Within(0.02), "heavy body winds up slower");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var h = Dmg(ctx, tHeavy).Float();
            var n = Dmg(ctx, tNormal).Float();
            Assert.That(n, Is.GreaterThan(0f));
            Assert.That(h, Is.EqualTo(n * 1.2f).Within(0.05f), "heavy Blunt bonus");
        });

        // Machete (Slash): half of the bonus, +10%.
        await ctx.Pair.Server.WaitPost(() =>
        {
            macheteHeavy = GiveItem(ctx, heavy, "Machete");
            macheteNormal = GiveItem(ctx, normal, "Machete");
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, heavy, macheteHeavy, tHeavy), Is.True);
            Assert.That(Swing(ctx, normal, macheteNormal, tNormal), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.35 * 1.15) + 4);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var h = Dmg(ctx, tHeavy, "Slash").Float();
            var n = Dmg(ctx, tNormal, "Slash").Float();
            Assert.That(n, Is.GreaterThan(0f), "machete missed");
            Assert.That(h, Is.EqualTo(n * 1.1f).Within(0.05f), "Slash should get half of the mass bonus");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LighterWindsUpFaster()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var human = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            var light = SpawnMob(ctx, new Vector2(0.5f, 2.5f));
            ScaleDensity(ctx, light, 0.5f);
            Assert.That(ctx.Windup.GetWindupMassMultiplier(light), Is.EqualTo(0.85f).Within(0.001f), "light body multiplier");
            Assert.That(ctx.Windup.GetMomentumMassBonus(light), Is.EqualTo(-0.15f).Within(0.001f), "light body damage malus");

            // Real species, for the report.
            var x = 2.5f;
            foreach (var species in new[] { "MobGingerbread", "MobHuman", "MobVox", "MobDiona", "MobDwarf", "MobMoth", "MobReptilian", "MobArachnid", "MobSlimePerson" })
            {
                var mob = SpawnMob(ctx, new Vector2(x, 4.5f), species);
                x += 1f;
                TestContext.Out.WriteLine($"{species}: mass {Mass(ctx, mob):0.0} kg, wind-up x{ctx.Windup.GetWindupMassMultiplier(mob):0.00}, mass bonus {ctx.Windup.GetMomentumMassBonus(mob):+0.0%;-0.0%;0%}");
            }

            var ginger = SpawnMob(ctx, new Vector2(-2.5f, -2.5f), "MobGingerbread");
            Assert.That(ctx.Windup.GetWindupMassMultiplier(ginger), Is.LessThan(ctx.Windup.GetWindupMassMultiplier(human)), "gingerbread does not wind up faster than a human");
        });

        // And it really shortens the swing.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var light = SpawnMob(ctx, new Vector2(-2.5f, 0.5f));
            var target = SpawnMob(ctx, new Vector2(-1.5f, 0.5f));
            ScaleDensity(ctx, light, 0.5f);
            Assert.That(Swing(ctx, light, light, target), Is.True);
            Assert.That(PendingDuration(ctx, light).TotalSeconds, Is.EqualTo(0.3 * 0.85).Within(0.02));
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
