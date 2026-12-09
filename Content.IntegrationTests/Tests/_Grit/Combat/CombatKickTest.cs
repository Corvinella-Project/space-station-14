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
using Content.Shared.Standing;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>Combat stage 2: «Пинок» and the knockback of landed hits.</summary>
[TestFixture]
public sealed class CombatKickTest
{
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
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 8; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static FixedPoint2 Dmg(Ctx ctx, EntityUid uid, string type = "Blunt")
    {
        var dict = ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict;
        return dict.TryGetValue(type, out var v) ? v : FixedPoint2.Zero;
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static Vector2 Pos(Ctx ctx, EntityUid uid) => ctx.Xform.GetWorldPosition(uid);

    private static bool Kick(Ctx ctx, EntityUid user, EntityUid target)
    {
        return ctx.Windup.TryStartKick(user, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);
    }

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(user);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, user, melee, target);
    }

    private static void ScaleDensity(Ctx ctx, EntityUid uid, float factor)
    {
        var fixtures = ctx.EntMan.GetComponent<FixturesComponent>(uid);
        foreach (var (id, fixture) in fixtures.Fixtures)
        {
            ctx.Physics.SetDensity(uid, id, fixture, fixture.Density * factor, manager: fixtures);
        }
    }

    [Test]
    public async Task KickDealsUnarmedTotalAsBlunt()
    {
        var ctx = await Setup();
        EntityUid kicker = default, target = default;
        var baseTotal = FixedPoint2.Zero;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            baseTotal = ctx.EntMan.GetComponent<MeleeWeaponComponent>(kicker).Damage.GetTotal();

            // Whatever is in the hands, a kick is a kick.
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
            combat.SetInCombatMode(kicker, false);
            var machete = ctx.EntMan.SpawnEntity("Machete", ctx.EntMan.GetComponent<TransformComponent>(kicker).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            Assert.That(hands.TryPickupAnyHand(kicker, machete, checkActionBlocker: false), Is.True);
            combat.SetInCombatMode(kicker, true);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var kick = ctx.EntMan.GetComponent<CombatKickComponent>(kicker);
        Assert.That(kick.Windup.TotalSeconds, Is.EqualTo(0.45).Within(0.001));
        Assert.That(kick.Cooldown.TotalSeconds, Is.EqualTo(1.5).Within(0.001));

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Kick(ctx, kicker, target), Is.True, "could not kick");
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(kicker);
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Kick));
            Assert.That((windup.WindupEnd - windup.WindupStart).TotalSeconds, Is.EqualTo(0.45).Within(0.01), "human kick wind-up");
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Dmg(ctx, target), Is.EqualTo(FixedPoint2.Zero), "kick landed before its wind-up"));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, target).Float(), Is.EqualTo(baseTotal.Float()).Within(0.05f), "kick is not the unarmed total as Blunt");
            Assert.That(Dmg(ctx, target, "Slash"), Is.EqualTo(FixedPoint2.Zero), "kick used the held weapon");

            // Cooldown: no second kick right away.
            Assert.That(ctx.Windup.CanKick(kicker), Is.False, "no kick cooldown");
        });

        // Still on cooldown after the attack interval, ready after 1.5 s.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Windup.CanKick(kicker), Is.False, "kick cooldown shorter than 1.5 s"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Windup.CanKick(kicker), Is.True, "kick never came off cooldown"));

        // Not while blocking.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(kicker), Is.True);
            Assert.That(ctx.Windup.CanKick(kicker), Is.False, "kicked while blocking");
            ctx.Block.StopBlock(kicker);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task KickHitsProneHarder()
    {
        var ctx = await Setup();
        EntityUid kicker = default, target = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            target = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        var baseTotal = ctx.EntMan.GetComponent<MeleeWeaponComponent>(kicker).Damage.GetTotal().Float();

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Pair.Server.System<StandingStateSystem>().Down(target, playSound: false, force: true), Is.True, "could not knock the target down");
            Assert.That(Kick(ctx, kicker, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Dmg(ctx, target).Float(), Is.EqualTo(baseTotal * 1.5f).Within(0.05f), "no +50% against a target on the floor"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task KnockbackDistances()
    {
        var ctx = await Setup();
        EntityUid puncher = default, punched = default, kicker = default, kicked = default, heavy = default, heavyPunched = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            puncher = SpawnMob(ctx, new Vector2(-5.5f, -4.5f));
            punched = SpawnMob(ctx, new Vector2(-4.5f, -4.5f));
            kicker = SpawnMob(ctx, new Vector2(-5.5f, -1.5f));
            kicked = SpawnMob(ctx, new Vector2(-4.5f, -1.5f));
            heavy = SpawnMob(ctx, new Vector2(-5.5f, 1.5f));
            heavyPunched = SpawnMob(ctx, new Vector2(-4.5f, 1.5f));
            ScaleDensity(ctx, heavy, 2f);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        Vector2 p0 = default, k0 = default, h0 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            p0 = Pos(ctx, punched);
            k0 = Pos(ctx, kicked);
            h0 = Pos(ctx, heavyPunched);
            Assert.That(Punch(ctx, puncher, punched), Is.True);
            Assert.That(Kick(ctx, kicker, kicked), Is.True);
            Assert.That(Punch(ctx, heavy, heavyPunched), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.55 * 1.15) + Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var punch = (Pos(ctx, punched) - p0).X;
            var kick = (Pos(ctx, kicked) - k0).X;
            var heavyPunch = (Pos(ctx, heavyPunched) - h0).X;
            TestContext.Out.WriteLine($"knockback: punch {punch:0.000}, kick {kick:0.000}, heavy punch {heavyPunch:0.000}");
            Assert.That(Dmg(ctx, punched), Is.GreaterThan(FixedPoint2.Zero), "punch missed");
            Assert.That(punch, Is.EqualTo(0.2f).Within(0.05f), "punch knockback at equal mass");
            Assert.That(kick, Is.EqualTo(1f).Within(0.1f), "kick knockback at equal mass");
            Assert.That(heavyPunch, Is.EqualTo(0.4f).Within(0.06f), "twice as heavy attacker should push twice as far");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>
    /// Knockback moves the victim the whole distance in the same tick (no multi-tick slide that a predicted victim
    /// saw as steps) and still stops short of a wall.
    /// </summary>
    [Test]
    public async Task KnockbackIsInstantAndStopsAtWalls()
    {
        var ctx = await Setup();
        EntityUid user = default, target = default, user2 = default, target2 = default, wall = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            user = SpawnMob(ctx, new Vector2(-6.5f, -4f));
            target = SpawnMob(ctx, new Vector2(-5.5f, -4f));
            user2 = SpawnMob(ctx, new Vector2(-6.5f, 4f));
            target2 = SpawnMob(ctx, new Vector2(-5.5f, 4f));
            wall = ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(-2.5f, 4f)));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        Vector2 p0 = default, q0 = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            p0 = Pos(ctx, target);
            q0 = Pos(ctx, target2);
            ctx.Windup.ApplyCombatKnockback(user, target, 3f, exact: true);
            ctx.Windup.ApplyCombatKnockback(user2, target2, 6f, exact: true);

            Assert.That((Pos(ctx, target) - p0).X, Is.EqualTo(3f).Within(0.01f), "the whole knockback in the same tick");
            Assert.That((Pos(ctx, target) - p0).Y, Is.EqualTo(0f).Within(0.01f));
            Assert.That((Pos(ctx, target2) - q0).X, Is.GreaterThan(0.5f), "pushed towards the wall");
            Assert.That(Pos(ctx, target2).X, Is.LessThan(Pos(ctx, wall).X - 0.8f), "stopped short of the wall");
        });

        Vector2 p1 = default, q1 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            p1 = Pos(ctx, target);
            q1 = Pos(ctx, target2);
        });
        await ctx.Pair.Server.WaitRunTicks(10);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That((Pos(ctx, target) - p1).Length(), Is.LessThan(0.02f), "no slide after the knockback");
            Assert.That((Pos(ctx, target2) - q1).Length(), Is.LessThan(0.02f), "no slide after the knockback");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParriedKickHasNoKnockback()
    {
        var ctx = await Setup();
        EntityUid kicker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var start = Vector2.Zero;
        await ctx.Pair.Server.WaitPost(() =>
        {
            start = Pos(ctx, defender);
            Assert.That(Kick(ctx, kicker, defender), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) - 3);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(kicker), Is.True, "kick was not parried");
            Assert.That(Dmg(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "parried kick dealt damage");
            Assert.That((Pos(ctx, defender) - start).Length(), Is.LessThan(0.02f), "parried kick pushed the defender");
            Assert.That(ctx.Windup.CanKick(kicker), Is.False, "staggered mob can kick");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockedKickDrainsStructure()
    {
        var ctx = await Setup();
        EntityUid kicker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
        });
        // Past the parry window: a plain bare-handed block of an unarmed kick stops it fully and spends structure.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        var total = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            total = ctx.Windup.GetKickDamage(kicker, defender).GetTotal().Float();
            Assert.That(Kick(ctx, kicker, defender), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var structure = ctx.Pair.Server.System<CombatStructureSystem>();
            Assert.That(Dmg(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "blocked kick dealt damage");
            Assert.That(total, Is.GreaterThan(0f));
            Assert.That(structure.GetMax(defender) - structure.GetStructure(defender), Is.EqualTo(total).Within(0.05f), "kick drain != absorbed");
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
