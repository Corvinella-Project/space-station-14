// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>Combat stage 4: «Уворот», «Контратака», «Партер», kick zones, high kick, «Тяжёлая атака».</summary>
[TestFixture]
public sealed class CombatStage4Test
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public CombatDodgeSystem Dodge = default!;
        public SharedTransformSystem Xform = default!;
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
            Dodge = pair.Server.System<CombatDodgeSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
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

            // Knockdowns need gravity (weightless mobs can't be knocked down).
            var gravity = pair.Server.EntMan.EnsureComponent<GravityComponent>(ctx.Map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(ctx.Map.Grid, gravity);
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

    private static float Total(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();
    }

    private static float Unarmed(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.GetComponent<MeleeWeaponComponent>(uid).Damage.GetTotal().Float();
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static Vector2 Pos(Ctx ctx, EntityUid uid) => ctx.Xform.GetWorldPosition(uid);

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(user);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, user, melee, target);
    }

    private static bool Kick(Ctx ctx, EntityUid user, EntityUid target)
    {
        return ctx.Windup.TryStartKick(user, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);
    }

    private static void Aim(Ctx ctx, EntityUid user, TargetBodyPart part)
    {
        var targeting = ctx.EntMan.EnsureComponent<TargetingComponent>(user);
        targeting.Target = part;
    }

    private static void Face(Ctx ctx, EntityUid uid, Vector2 dir)
    {
        ctx.Xform.SetLocalRotation(uid, dir.ToWorldAngle());
    }

    private static bool Stunned(Ctx ctx, EntityUid uid) => ctx.EntMan.HasComponent<StunnedComponent>(uid);

    private static bool Down(Ctx ctx, EntityUid uid) => ctx.Pair.Server.System<StandingStateSystem>().IsDown(uid);

    [Test]
    public async Task DodgeNegatesMeleeWithoutCounter()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var dodge = ctx.EntMan.GetComponent<CombatDodgeComponent>(defender);
        Assert.That(dodge.Duration.TotalSeconds, Is.EqualTo(0.3).Within(0.001));
        Assert.That(dodge.StaminaCost, Is.EqualTo(8f));

        // The punch lands while the dodge is up.
        await ctx.Pair.Server.WaitPost(() => Assert.That(Punch(ctx, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) - 4);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Dodge.TryDodge(defender), Is.True, "could not dodge"));
        await ctx.Pair.Server.WaitRunTicks(8);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Total(ctx, defender), Is.EqualTo(0f), "dodged punch dealt damage");
            Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(defender).StaminaDamage, Is.EqualTo(8f).Within(0.5f), "dodge did not cost 8 stamina");
            Assert.That(ctx.Windup.HasCounter(defender), Is.False, "a dodge armed a counter");
        });

        // Once the 0.3 s are over, hits land again.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Dodge.TryDodge(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 1);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Punch(ctx, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Total(ctx, defender), Is.GreaterThan(0f), "dodge lasted longer than 0.3 s"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryCounterAndMissUsesItUp()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Face(ctx, defender, new Vector2(-1f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() => Assert.That(Punch(ctx, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) - 3);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(6);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "not parried");
            Assert.That(ctx.Windup.HasCounter(defender), Is.True, "parry did not arm a counter");
            ctx.Block.StopBlock(defender);
            Assert.That(Punch(ctx, defender, attacker), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Total(ctx, attacker), Is.EqualTo(Unarmed(ctx, defender) * 1.5f).Within(0.06f), "parry counter is not +50%"));

        // A whiff uses the counter up too.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));
        await ctx.Pair.Server.WaitPost(() =>
        {
            ctx.Block.ArmCounter(defender, 0.5f);
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(defender);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(defender);
            var empty = ctx.Map.GridCoords.Offset(new Vector2(1.5f, 4.5f));
            ctx.Melee.AttemptLightAttackMiss(defender, defender, melee, empty);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Windup.HasCounter(defender), Is.False, "missed attack kept the counter"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoParryOrDodgeLyingDown()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Face(ctx, defender, new Vector2(-1f, 0f));
            Assert.That(ctx.Pair.Server.System<StandingStateSystem>().Down(defender, playSound: false, force: true), Is.True);
            Assert.That(ctx.Dodge.CanDodge(defender), Is.False, "dodged lying down");
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Punch(ctx, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) - 3);
        await ctx.Pair.Server.WaitPost(() => ctx.Block.TryStartBlock(defender));
        await ctx.Pair.Server.WaitRunTicks(6);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(attacker), Is.False, "parried lying down");
            Assert.That(ctx.Windup.HasCounter(defender), Is.False, "counter armed lying down");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task CounterKickPushesAndStuns()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default, kicker2 = default, victim2 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(-6.5f, -3.5f));
            victim = SpawnMob(ctx, new Vector2(-5.5f, -3.5f));
            kicker2 = SpawnMob(ctx, new Vector2(-6.5f, 2.5f));
            victim2 = SpawnMob(ctx, new Vector2(-5.5f, 2.5f));
            Aim(ctx, kicker, TargetBodyPart.Chest);
            Aim(ctx, kicker2, TargetBodyPart.RightLeg);
            ctx.Block.ArmCounter(kicker, 0.5f);
            ctx.Block.ArmCounter(kicker2, 0.5f);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        var start = Vector2.Zero;
        await ctx.Pair.Server.WaitPost(() =>
        {
            start = Pos(ctx, victim);
            Assert.That(Kick(ctx, kicker, victim), Is.True);
            Assert.That(Kick(ctx, kicker2, victim2), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Stunned(ctx, victim), Is.True, "counter kick did not stun");
            // No sweep: a counter kick aimed at the legs stuns like any other and does not knock down.
            Assert.That(Stunned(ctx, victim2), Is.True, "counter kick to the legs did not stun");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var pushed = (Pos(ctx, victim) - start).X;
            TestContext.Out.WriteLine($"counter kick push {pushed:0.00}");
            Assert.That(pushed, Is.EqualTo(3f).Within(0.3f), "counter kick did not push 3 tiles");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task KickFromTheFloor()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            Aim(ctx, kicker, TargetBodyPart.Head);
            // The «лечь» key: knockdown without auto-stand and without dropping.
            Assert.That(ctx.Pair.Server.System<SharedStunSystem>().TryKnockdown(kicker, TimeSpan.FromSeconds(0.5), true, false, false), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Down(ctx, kicker), Is.True);
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).LayDownTime, Is.GreaterThan(TimeSpan.Zero), "lying down not tracked");
            Assert.That(Kick(ctx, kicker, victim), Is.True, "can't kick from the floor");
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).PendingGroundKick, Is.True, "not a kick from the floor");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Down(ctx, kicker), Is.False, "kicker did not spring up");
            Assert.That(Total(ctx, victim), Is.GreaterThan(0f), "kick from the floor missed");
            // Aimed at the head, but from the floor it goes to the legs: no high kick bonus.
            Assert.That(Total(ctx, victim), Is.EqualTo(Unarmed(ctx, kicker)).Within(0.06f), "kick from the floor was a high kick");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task PowerAttack()
    {
        var ctx = await Setup();
        EntityUid attacker = default, target = default, swordsman = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            swordsman = SpawnMob(ctx, new Vector2(0.5f, 4.5f));

            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
            combat.SetInCombatMode(swordsman, false);
            var machete = ctx.EntMan.SpawnEntity("Machete", ctx.EntMan.GetComponent<TransformComponent>(swordsman).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            Assert.That(hands.TryPickupAnyHand(swordsman, machete, checkActionBlocker: false), Is.True);
            combat.SetInCombatMode(swordsman, true);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // Fists: 0.6 s, longer than the kick (0.45) and the punch (0.3).
            var fists = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            Assert.That(ctx.Windup.GetPowerWindup(attacker, attacker, fists).TotalSeconds, Is.EqualTo(0.6).Within(0.01));

            // A weapon: max(0.6, 1.5 x its light wind-up).
            Assert.That(ctx.Melee.TryGetWeapon(swordsman, out var weapon, out _), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(weapon);
            Assert.That(ctx.Windup.GetPowerWindup(swordsman, weapon, windup).TotalSeconds,
                Is.EqualTo(Math.Max(0.6, windup.LightWindup.TotalSeconds * 1.5)).Within(0.01));
            windup.LightWindup = TimeSpan.FromSeconds(0.6);
            Assert.That(ctx.Windup.GetPowerWindup(swordsman, weapon, windup).TotalSeconds, Is.EqualTo(0.9).Within(0.01), "slow weapon heavy wind-up");
        });

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.TryStartPowerAttack(attacker, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target), Is.True);
            Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(attacker).StaminaDamage, Is.EqualTo(6f).Within(0.5f), "heavy attack did not cost 6 stamina");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Total(ctx, target), Is.EqualTo(0f), "heavy attack landed before 0.6 s"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.15) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Total(ctx, target), Is.EqualTo(Unarmed(ctx, attacker) * 1.5f).Within(0.06f), "heavy attack is not +50%"));

        // Parried: the attacker is stunned.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.1));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Face(ctx, target, new Vector2(-1f, 0f));
            Assert.That(ctx.Windup.TryStartPowerAttack(attacker, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6) - 3);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(target), Is.True));
        await ctx.Pair.Server.WaitRunTicks(8);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Stunned(ctx, attacker), Is.True, "parried heavy attack did not stun"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task PowerAttackCooldown()
    {
        var ctx = await Setup();
        EntityUid attacker = default, target = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
        Assert.That(windup.PowerCooldown.TotalSeconds, Is.EqualTo(2).Within(0.001));

        bool Start() => ctx.Windup.TryStartPowerAttack(attacker, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);

        TimeSpan landed = default;
        await ctx.Pair.Server.WaitPost(() => Assert.That(Start(), Is.True));
        // Not while it winds up.
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() => Assert.That(Start(), Is.False, "second heavy attack during the wind-up"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Total(ctx, target), Is.GreaterThan(0f));
            landed = ctx.EntMan.GetComponent<CombatPowerCooldownComponent>(attacker).NextPowerAttack - TimeSpan.FromSeconds(2);
            Assert.That(Start(), Is.False, "heavy attack right after the last one");
        });

        // 2 s from the moment it landed.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.8));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Timing.CurTime - landed, Is.LessThan(TimeSpan.FromSeconds(2)));
            Assert.That(Start(), Is.False, "cooldown shorter than 2 s");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        await ctx.Pair.Server.WaitPost(() => Assert.That(Start(), Is.True, "no heavy attack after the cooldown"));

        // An interrupted heavy attack also starts the cooldown.
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            ctx.Windup.CancelWindup(attacker);
            Assert.That(ctx.Windup.GetNextPowerAttack(attacker) - ctx.Timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(2)).Within(TimeSpan.FromMilliseconds(50)));
        });
        await ctx.Pair.CleanReturnAsync();
    }

}
