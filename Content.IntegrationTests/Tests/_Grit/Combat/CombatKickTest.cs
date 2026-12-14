// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Standing;
using Content.Shared.Throwing;
using Content.Shared._Trauma.Throwing;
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
            Assert.That(heavyPunch, Is.EqualTo(0.4f).Within(0.12f), "twice as heavy attacker should push twice as far (a throw settles to within about a tick of the asked distance)");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>
    /// Knockback is a smooth throw (the way a melee-throw weapon pushes): the victim does not jump in one tick, glides the
    /// whole distance, carries no predicted-throw state, is not hurt or spun by the throw and still stops at a wall.
    /// The fixed (countering) push is thrown faster than a normal one over the same distance.
    /// </summary>
    [Test]
    public async Task KnockbackIsASmoothThrowAndStopsAtWalls()
    {
        var ctx = await Setup();
        EntityUid user = default, target = default, user2 = default, target2 = default, wall = default, user3 = default, target3 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            user = SpawnMob(ctx, new Vector2(-6.5f, -4f));
            target = SpawnMob(ctx, new Vector2(-5.5f, -4f));
            user2 = SpawnMob(ctx, new Vector2(-6.5f, 4f));
            target2 = SpawnMob(ctx, new Vector2(-5.5f, 4f));
            wall = ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(-2.5f, 4f)));
            user3 = SpawnMob(ctx, new Vector2(-6.5f, 0f));
            target3 = SpawnMob(ctx, new Vector2(-5.5f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        Vector2 p0 = default, q0 = default, r0 = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            p0 = Pos(ctx, target);
            q0 = Pos(ctx, target2);
            r0 = Pos(ctx, target3);
            ctx.Windup.ApplyCombatKnockback(user, target, 3f, exact: true);
            ctx.Windup.ApplyCombatKnockback(user2, target2, 6f, exact: true);
            ctx.Windup.ApplyCombatKnockback(user3, target3, 3f); // the same distance, the normal (slower) speed

            Assert.That((Pos(ctx, target) - p0).Length(), Is.LessThan(0.01f), "the push must not teleport");
            Assert.That(ctx.EntMan.HasComponent<ThrownItemComponent>(target), Is.True, "the push is a throw");
            Assert.That(ctx.EntMan.HasComponent<PredictedThrownItemComponent>(target), Is.False, "a pushed mob is a predicted throw");
        });

        // It glides: in the first few ticks the victim is between the start and the end, and it never goes backwards.
        var path = new List<float>();
        var fast = -1;
        var slow = -1;
        for (var i = 0; i < 60; i++)
        {
            await ctx.Pair.Server.WaitRunTicks(1);
            await ctx.Pair.Server.WaitPost(() =>
            {
                path.Add((Pos(ctx, target) - p0).X);
                if (fast < 0 && (Pos(ctx, target) - p0).X > 2.9f)
                    fast = i;
                if (slow < 0 && (Pos(ctx, target3) - r0).X > 2.9f)
                    slow = i;
            });
        }

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            TestContext.Out.WriteLine("KNOCKPATH " + string.Join(" ", path.Take(20).Select(x => x.ToString("0.00"))));
            TestContext.Out.WriteLine($"KNOCKDONE exact {(Pos(ctx, target) - p0).X:0.000} normal {(Pos(ctx, target3) - r0).X:0.000} wall-side {Pos(ctx, target2).X:0.000} fastTick {fast} slowTick {slow}");
            Assert.That(path[0], Is.LessThan(2f), "the push moved the whole way in a single tick");
            Assert.That(path.Count(x => x > 0.05f && x < 2.95f), Is.GreaterThanOrEqualTo(2), "the push is not a glide");
            for (var i = 1; i < path.Count; i++)
                Assert.That(path[i], Is.GreaterThanOrEqualTo(path[i - 1] - 0.01f), "the pushed mob went backwards");

            Assert.That((Pos(ctx, target) - p0).X, Is.EqualTo(3f).Within(0.3f), "the fixed push should settle about 3 tiles away");
            Assert.That((Pos(ctx, target) - p0).Y, Is.EqualTo(0f).Within(0.05f));
            Assert.That((Pos(ctx, target3) - r0).X, Is.EqualTo(3f).Within(0.3f), "the normal push covers the same distance");
            Assert.That(fast, Is.GreaterThanOrEqualTo(0));
            Assert.That(slow, Is.GreaterThanOrEqualTo(fast), "the fixed push is not faster than the normal one");

            Assert.That((Pos(ctx, target2) - q0).X, Is.GreaterThan(0.5f), "pushed towards the wall");
            Assert.That(Pos(ctx, target2).X, Is.LessThan(Pos(ctx, wall).X - 0.8f), "stopped short of the wall");
            Assert.That(ctx.EntMan.HasComponent<ThrownItemComponent>(target), Is.False, "the throw did not end");
            Assert.That(Dmg(ctx, target), Is.EqualTo(FixedPoint2.Zero), "the push itself hurt");
            Assert.That(Math.Abs(ctx.EntMan.GetComponent<TransformComponent>(target).LocalRotation.Theta), Is.LessThan(0.01), "the push spun the mob");
        });

        // No slide after it settled.
        Vector2 p1 = default;
        await ctx.Pair.Server.WaitPost(() => p1 = Pos(ctx, target));
        await ctx.Pair.Server.WaitRunTicks(10);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That((Pos(ctx, target) - p1).Length(), Is.LessThan(0.02f), "the mob kept sliding after the push"));
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>
    /// The push throws a lying mob too, and a throw is not a toss of the mob's belongings: whatever it holds stays in
    /// its hands, the throw hurts nobody and the mob lands without a stun.
    /// </summary>
    [Test]
    public async Task KnockbackThrowsLyingTargetWithoutSideEffects()
    {
        var ctx = await Setup();
        EntityUid user = default, target = default, bystander = default, crowbar = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            user = SpawnMob(ctx, new Vector2(-6.5f, 0f));
            target = SpawnMob(ctx, new Vector2(-5.5f, 0f));
            bystander = SpawnMob(ctx, new Vector2(-3.5f, 0f));
            crowbar = ctx.EntMan.SpawnEntity("Crowbar", ctx.Map.GridCoords.Offset(new Vector2(-5.5f, 0f)));
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().TryPickupAnyHand(target, crowbar, checkActionBlocker: false), Is.True);
            Assert.That(ctx.Pair.Server.System<StandingStateSystem>().Down(target, playSound: false, force: true), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        Vector2 start = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            start = Pos(ctx, target);
            ctx.Windup.ApplyCombatKnockback(user, target, 2f);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That((Pos(ctx, target) - start).X, Is.GreaterThan(0.5f), "a lying target was not pushed");
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().IsHolding(target, crowbar), Is.True, "the push made the target drop its item");
            Assert.That(Dmg(ctx, target), Is.EqualTo(FixedPoint2.Zero), "the throw hurt the target");
            Assert.That(Dmg(ctx, bystander), Is.EqualTo(FixedPoint2.Zero), "the throw hurt a bystander");
            Assert.That(ctx.EntMan.HasComponent<ThrownItemComponent>(target), Is.False, "the throw did not end");
            Assert.That(ctx.EntMan.HasComponent<Content.Shared.Stunnable.StunnedComponent>(target), Is.False, "the throw stunned the target");
            Assert.That(ctx.EntMan.GetComponent<StandingStateComponent>(target).Standing, Is.False, "the push stood the lying target up");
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

    /// <summary>
    /// A kick with nothing under the cursor goes for the single nearest mob in a narrow cone towards the click:
    /// not the farther one in it and not the one out of it.
    /// </summary>
    [Test]
    public async Task KickWithoutTargetHitsNearestMobInCone()
    {
        var ctx = await Setup();
        EntityUid kicker = default, near = default, farther = default, outside = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            near = SpawnMob(ctx, new Vector2(1.4f, 0.8f));      // ~18 degrees off the aim, closest
            farther = SpawnMob(ctx, new Vector2(1.8f, 0.1f));   // ~-17 degrees off the aim, a bit farther
            outside = SpawnMob(ctx, new Vector2(0.4f, 1.8f));   // ~95 degrees off the aim, outside of the cone
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            // Aimed at the empty floor straight ahead, no entity under the cursor.
            var aim = ctx.EntMan.GetComponent<TransformComponent>(kicker).Coordinates.Offset(new Vector2(2f, 0f));
            Assert.That(ctx.Windup.TryStartKick(kicker, aim, null), Is.True, "could not kick");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, near), Is.GreaterThan(FixedPoint2.Zero), "the kick did not hit the mob in its cone that was not under the cursor");
            Assert.That(Dmg(ctx, farther), Is.EqualTo(FixedPoint2.Zero), "a kick hit two mobs");
            Assert.That(Dmg(ctx, outside), Is.EqualTo(FixedPoint2.Zero), "a kick hit a mob outside of its cone");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A kick misses whoever stands outside of the narrow cone, however close.</summary>
    [Test]
    public async Task KickWithoutTargetMissesOutsideTheCone()
    {
        var ctx = await Setup();
        EntityUid kicker = default, beside = default, behind = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            beside = SpawnMob(ctx, new Vector2(0.5f, 1.4f));
            behind = SpawnMob(ctx, new Vector2(-0.4f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            var aim = ctx.EntMan.GetComponent<TransformComponent>(kicker).Coordinates.Offset(new Vector2(2f, 0f));
            Assert.That(ctx.Windup.TryStartKick(kicker, aim, null), Is.True, "could not kick");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, beside), Is.EqualTo(FixedPoint2.Zero), "a kick hit a mob beside it, out of the cone");
            Assert.That(Dmg(ctx, behind), Is.EqualTo(FixedPoint2.Zero), "a kick hit a mob behind it");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>
    /// A «Тяжёлая атака» (a wound-up punch) with nothing under the cursor does not pick the mob standing next to
    /// the aim line, it whiffs. Aimed at the mob itself it still lands.
    /// </summary>
    [Test]
    public async Task WoundUpPunchWithoutTargetDoesNotPickSomeoneNearby()
    {
        var ctx = await Setup();
        EntityUid attacker = default, nearby = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            nearby = SpawnMob(ctx, new Vector2(1.3f, 0.7f)); // ~14 degrees off the aim and in reach: a kick would take it, a punch must not
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            var aim = ctx.EntMan.GetComponent<TransformComponent>(attacker).Coordinates.Offset(new Vector2(2f, 0f));
            Assert.That(ctx.Windup.TryStartPowerAttack(attacker, aim, null), Is.True, "could not start the attack");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Dmg(ctx, nearby), Is.EqualTo(FixedPoint2.Zero), "an attack with no target under the cursor picked a mob nearby"));

        // The same swing aimed at the mob itself lands.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.TryStartPowerAttack(attacker, ctx.EntMan.GetComponent<TransformComponent>(nearby).Coordinates, nearby), Is.True, "could not start the second attack");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Dmg(ctx, nearby), Is.GreaterThan(FixedPoint2.Zero), "an attack aimed at the mob missed"));
        await ctx.Pair.CleanReturnAsync();
    }
}
