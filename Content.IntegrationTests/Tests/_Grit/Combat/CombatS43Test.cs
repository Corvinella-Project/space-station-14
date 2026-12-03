// SPDX-License-Identifier: AGPL-3.0-or-later


using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat s4.3: a 360° block, one shared cooldown for punch / kick / «Тяжёлая атака», damage leaking through a block
/// goes to one arm (split with its hand), no arms - no block, no legs - no kick.
/// </summary>
[TestFixture]
public sealed class CombatS43Test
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
        public SharedBodySystem Body = default!;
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
            Body = pair.Server.System<SharedBodySystem>(),
        };
        ctx.Map = await pair.CreateTestMap();
        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 12; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }

            var gravity = pair.Server.EntMan.EnsureComponent<GravityComponent>(ctx.Map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(ctx.Map.Grid, gravity);
        });
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static async Task<(EntityUid attacker, EntityUid target)> SpawnPair(Ctx ctx, float y = 0.5f)
    {
        EntityUid attacker = default, target = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, y));
            target = SpawnMob(ctx, new Vector2(1.5f, y));
            Face(ctx, attacker, new Vector2(1f, 0f));
            Face(ctx, target, new Vector2(-1f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        return (attacker, target);
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static void Face(Ctx ctx, EntityUid uid, Vector2 dir) => ctx.Xform.SetLocalRotation(uid, dir.ToWorldAngle());

    private static void Place(Ctx ctx, EntityUid target, Vector2 offset)
    {
        ctx.Xform.SetCoordinates(target, ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(target, Vector2.Zero);
    }

    private static EntityCoordinates Coords(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<TransformComponent>(uid).Coordinates;

    private static float Total(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

    /// <summary>Damage on each attached body part of <paramref name="uid"/>.</summary>
    private static Dictionary<TargetBodyPart, float> PartDamage(Ctx ctx, EntityUid uid)
    {
        var result = new Dictionary<TargetBodyPart, float>();
        foreach (var (id, _) in ctx.Body.GetBodyChildren(uid))
        {
            var key = ctx.Body.GetTargetBodyPart(id);
            result[key] = (ctx.EntMan.HasComponent<DamageableComponent>(id) ? ctx.EntMan.GetComponent<DamageableComponent>(id).TotalDamage.Float() : 0f);
        }
        return result;
    }

    /// <summary>Clears every attack gate of <paramref name="user"/> (its fists' interval and the shared cooldown).</summary>
    private static void Ready(Ctx ctx, EntityUid user)
    {
        if (ctx.Melee.TryGetWeapon(user, out _, out var weapon))
            weapon.NextAttack = TimeSpan.Zero;
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        ctx.EntMan.RemoveComponent<CombatPowerCooldownComponent>(user);
        if (ctx.EntMan.TryGetComponent<CombatKickComponent>(user, out var kick))
            kick.NextKick = TimeSpan.Zero;
    }

    private static bool LightAttack(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        return ctx.Melee.AttemptLightAttack(user, weaponUid, melee!, target);
    }

    private static bool Kick(Ctx ctx, EntityUid user, EntityUid target) =>
        ctx.Windup.TryStartKick(user, Coords(ctx, target), target);

    private static bool Heavy(Ctx ctx, EntityUid user, EntityUid target) =>
        ctx.Windup.TryStartPowerAttack(user, Coords(ctx, target), target);

    /// <summary>Only the per-weapon interval gets cleared: whatever still refuses is the shared cooldown.</summary>
    private static void ClearWeaponInterval(Ctx ctx, EntityUid user)
    {
        if (ctx.Melee.TryGetWeapon(user, out _, out var weapon))
            weapon.NextAttack = TimeSpan.Zero;
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        if (ctx.EntMan.TryGetComponent<CombatKickComponent>(user, out var kick))
            kick.NextKick = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatPowerCooldownComponent>(user);
    }

    private static TimeSpan WindupLeft(Ctx ctx, EntityUid user)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out _), Is.True);
        var end = TimeSpan.Zero;
        foreach (var uid in new[] { user, weaponUid })
        {
            if (ctx.EntMan.TryGetComponent<MeleeWindupComponent>(uid, out var w) && w.WindupEnd > end)
                end = w.WindupEnd;
        }
        var left = end - ctx.Timing.CurTime;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    [Test]
    public async Task BlockStopsHitFromBehind()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Face(ctx, target, new Vector2(1f, 0f)); // back to the attacker
            Assert.That(ctx.EntMan.GetComponent<CombatBlockComponent>(target).ArcDegrees, Is.EqualTo(360f));
            Assert.That(ctx.Block.IsInFrontArc(target, attacker, 360f), Is.True);
            Assert.That(ctx.Block.TryStartBlock(target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3)); // past the parry window
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(LightAttack(ctx, attacker, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Total(ctx, target), Is.EqualTo(0f).Within(0.01f), "a fist from behind got through the block");
            Assert.That(ctx.Block.IsBlocking(target), Is.True);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SharedCooldownFollowsPunchRate()
    {
        var ctx = await Setup();
        var (plain, plainTarget) = await SpawnPair(ctx, 0.5f);
        var (art, artTarget) = await SpawnPair(ctx, 6.5f);
        await ctx.Pair.Server.WaitPost(() => ctx.EntMan.GetComponent<MeleeWeaponComponent>(art).AttackRate *= 1.2f);
        await ctx.Pair.Server.WaitRunTicks(5);

        float plainInterval = 0, artInterval = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            plainInterval = 1f / ctx.Melee.GetAttackRate(plain, plain);
            artInterval = 1f / ctx.Melee.GetAttackRate(art, art);
            Ready(ctx, plain);
            Ready(ctx, art);
            var now = ctx.Timing.CurTime;
            Assert.That(LightAttack(ctx, plain, plainTarget), Is.True);
            Assert.That(LightAttack(ctx, art, artTarget), Is.True);
            Assert.That((ctx.Windup.GetSharedAttackReady(plain) - now).TotalSeconds, Is.EqualTo(plainInterval).Within(0.02));
            Assert.That((ctx.Windup.GetSharedAttackReady(art) - now).TotalSeconds, Is.EqualTo(artInterval).Within(0.02));
        });
        TestContext.Out.WriteLine($"fist interval {plainInterval:0.000} s, with the art {artInterval:0.000} s");
        Assert.That(plainInterval, Is.EqualTo(1f).Within(0.05f), "fists aren't ~1 s");
        Assert.That(artInterval, Is.EqualTo(plainInterval / 1.2f).Within(0.02f), "a 20 % faster rate isn't respected");

        // After the punch landed, with the fists' own interval cleared, the kick and the heavy attack still wait.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitPost(() =>
        {
            ClearWeaponInterval(ctx, plain);
            ClearWeaponInterval(ctx, art);
            Assert.That(ctx.Windup.CanKick(plain, plainTarget), Is.False, "kick right after a punch");
            Assert.That(ctx.Windup.CanPowerAttack(plain, out _, out _, out _), Is.False, "heavy right after a punch");
            Assert.That(LightAttack(ctx, plain, plainTarget), Is.False, "a second punch inside the interval");
            Assert.That(ctx.Windup.CanKick(art, artTarget), Is.False);
        });

        // The art's shorter interval runs out first.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, artInterval - 0.5) + 2);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.CanKick(art, artTarget), Is.True, "the art's interval didn't run out");
            if (plainInterval - artInterval > 0.05f)
                Assert.That(ctx.Windup.CanKick(plain, plainTarget), Is.False, "the plain interval ran out too early");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, plainInterval - artInterval) + 2);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.CanKick(plain, plainTarget), Is.True, "kick still refused after the interval");
            Assert.That(ctx.Windup.CanPowerAttack(plain, out _, out _, out _), Is.True, "heavy still refused after the interval");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task KickBlocksPunchAndHeavy()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        float interval = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            interval = 1f / ctx.Melee.GetAttackRate(attacker, attacker);
            Ready(ctx, attacker);
            Assert.That(Kick(ctx, attacker, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, target, new Vector2(1.5f, 0.5f));
            ClearWeaponInterval(ctx, attacker);
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            Assert.That(LightAttack(ctx, attacker, target), Is.False, "punch right after a kick");
            Assert.That(Heavy(ctx, attacker, target), Is.False, "heavy right after a kick");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, interval - 0.6) + 3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, target, new Vector2(1.5f, 0.5f));
            ClearWeaponInterval(ctx, attacker);
            Assert.That(LightAttack(ctx, attacker, target), Is.True, "punch refused after the interval");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task WeaponSwingBlocksKick()
    {
        // Before s4.3 a kick only checked the fists, so a crowbar swing and a kick could overlap.
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        EntityUid crowbar = default;
        float interval = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            crowbar = ctx.EntMan.SpawnEntity("Crowbar", Coords(ctx, attacker));
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().TryPickupAnyHand(attacker, crowbar, checkActionBlocker: false), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            interval = 1f / ctx.Melee.GetAttackRate(crowbar, attacker);
            var now = ctx.Timing.CurTime;
            Assert.That(LightAttack(ctx, attacker, target), Is.True);
            var ready = ctx.Windup.GetSharedAttackReady(attacker) - now;
            Assert.That(ready.TotalSeconds, Is.GreaterThanOrEqualTo(interval - 0.02));
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, await WindupLeftSeconds(ctx, attacker)) + 2);
        await ctx.Pair.Server.WaitPost(() =>
        {
            ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker).NextAttack = TimeSpan.Zero;
            Assert.That(ctx.Timing.CurTime, Is.LessThan(ctx.Windup.GetSharedAttackReady(attacker)), "the crowbar's interval is shorter than its wind-up");
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.False, "kick during a crowbar's interval");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    private static async Task<double> WindupLeftSeconds(Ctx ctx, EntityUid user)
    {
        double left = 0;
        await ctx.Pair.Server.WaitPost(() => left = WindupLeft(ctx, user).TotalSeconds);
        return left;
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task SimultaneousInputStartsOnlyOne(int order)
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        var started = new List<string>();
        var moves = new (string Name, Func<bool> Do)[]
        {
            ("light", () => LightAttack(ctx, attacker, target)),
            ("kick", () => Kick(ctx, attacker, target)),
            ("heavy", () => Heavy(ctx, attacker, target)),
        };
        var sequence = moves.Skip(order).Concat(moves.Take(order)).ToArray();

        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            foreach (var (name, act) in sequence)
            {
                if (act())
                    started.Add(name);
            }
        });
        Assert.That(started, Has.Count.EqualTo(1), $"started in one tick: {string.Join(", ", started)}");
        Assert.That(started[0], Is.EqualTo(sequence[0].Name));

        // Spam every tick for the next 0.8 s, after the wind-up too (only the weapon intervals get cleared): nothing else starts.
        var extra = new List<string>();
        for (var i = 0; i < Ticks(ctx, 0.8); i++)
        {
            await ctx.Pair.Server.WaitRunTicks(1);
            await ctx.Pair.Server.WaitPost(() =>
            {
                Place(ctx, target, new Vector2(1.5f, 0.5f));
                if (!ctx.Windup.IsWindingUp(attacker))
                    ClearWeaponInterval(ctx, attacker);
                if (ctx.Timing.CurTime >= ctx.Windup.GetSharedAttackReady(attacker))
                    return;
                foreach (var (name, act) in moves)
                {
                    if (act())
                        extra.Add(name);
                }
            });
        }
        Assert.That(extra, Is.Empty, $"started during the shared cooldown: {string.Join(", ", extra)}");
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeavyKeepsItsOwnCooldown()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(Heavy(ctx, attacker, target), Is.True);
        });
        var end = TimeSpan.Zero;
        for (var i = 0; i < Ticks(ctx, 3) && end == TimeSpan.Zero; i++)
        {
            await ctx.Pair.Server.WaitRunTicks(1);
            await ctx.Pair.Server.WaitPost(() =>
            {
                if (!ctx.Windup.IsWindingUp(attacker))
                    end = ctx.Timing.CurTime;
            });
        }
        Assert.That(end, Is.Not.EqualTo(TimeSpan.Zero), "the heavy attack never ended");

        float interval = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            interval = 1f / ctx.Melee.GetAttackRate(attacker, attacker);
            Assert.That(ctx.Windup.GetNextPowerAttack(attacker) - end, Is.EqualTo(TimeSpan.FromSeconds(2)).Within(TimeSpan.FromSeconds(0.1)));
            Assert.That((ctx.Windup.GetSharedAttackReady(attacker) - end).TotalSeconds, Is.EqualTo(interval).Within(0.1));
            ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker).NextAttack = TimeSpan.Zero;
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.False, "kick right after a heavy attack");
        });
        // After the shared interval: a kick is fine, the heavy attack still waits for its 2 s.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, interval) + 3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, target, new Vector2(1.5f, 0.5f));
            ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker).NextAttack = TimeSpan.Zero;
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.True, "kick refused after the shared interval");
            Assert.That(ctx.Windup.CanPowerAttack(attacker, out _, out _, out _), Is.False, "heavy ignored its 2 s cooldown");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.0 - interval) + 3);
        await ctx.Pair.Server.WaitPost(() =>
            Assert.That(ctx.Windup.CanPowerAttack(attacker, out _, out _, out _), Is.True, "heavy refused after 2 s"));
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A crowbar hits a bare-handed block (it absorbs only part of a weapon): what leaks goes to one arm and its hand.</summary>
    private static async Task<(Dictionary<TargetBodyPart, float> before, Dictionary<TargetBodyPart, float> after)> CrowbarIntoBlock(
        Ctx ctx, EntityUid attacker, EntityUid target)
    {
        EntityUid crowbar = default;
        Dictionary<TargetBodyPart, float> before = default!, after = default!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            crowbar = ctx.EntMan.SpawnEntity("Crowbar", Coords(ctx, attacker));
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().TryPickupAnyHand(attacker, crowbar, checkActionBlocker: false), Is.True);
            ctx.EntMan.EnsureComponent<TargetingComponent>(attacker).Target = TargetBodyPart.Head;
            Assert.That(ctx.Block.TryStartBlock(target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        await ctx.Pair.Server.WaitPost(() =>
        {
            before = PartDamage(ctx, target);
            Ready(ctx, attacker);
            Assert.That(LightAttack(ctx, attacker, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));
        await ctx.Pair.Server.WaitPost(() => after = PartDamage(ctx, target));
        return (before, after);
    }

    private static float Delta(Dictionary<TargetBodyPart, float> before, Dictionary<TargetBodyPart, float> after, TargetBodyPart part) =>
        after.GetValueOrDefault(part) - before.GetValueOrDefault(part);

    [Test]
    public async Task LeakGoesToOneArmSplitWithHand()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        var (before, after) = await CrowbarIntoBlock(ctx, attacker, target);

        var left = Delta(before, after, TargetBodyPart.LeftArm) + Delta(before, after, TargetBodyPart.LeftHand);
        var right = Delta(before, after, TargetBodyPart.RightArm) + Delta(before, after, TargetBodyPart.RightHand);
        TestContext.Out.WriteLine($"leak: left {left:0.00}, right {right:0.00}");
        Assert.That(left + right, Is.GreaterThan(0f), "nothing leaked through the bare-handed block");
        Assert.That(left == 0f || right == 0f, Is.True, $"the leak hit both arms: {left} / {right}");
        var (arm, hand) = left > 0f
            ? (TargetBodyPart.LeftArm, TargetBodyPart.LeftHand)
            : (TargetBodyPart.RightArm, TargetBodyPart.RightHand);
        Assert.That(Delta(before, after, arm), Is.EqualTo(Delta(before, after, hand)).Within(0.05f), "not split 50/50 between arm and hand");
        foreach (var part in after.Keys.Where(p => p != arm && p != hand))
            Assert.That(Delta(before, after, part), Is.EqualTo(0f).Within(0.01f), $"leak reached {part}");
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LeakWithoutHandGoesIntoArm()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            // Only the left arm is left, and it has no hand.
            Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, target, TargetBodyPart.RightArm), Is.True);
            Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, target, TargetBodyPart.LeftHand), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        var (before, after) = await CrowbarIntoBlock(ctx, attacker, target);
        var arm = Delta(before, after, TargetBodyPart.LeftArm);
        Assert.That(arm, Is.GreaterThan(0f), "the handless arm took nothing");
        foreach (var part in after.Keys.Where(p => p != TargetBodyPart.LeftArm))
            Assert.That(Delta(before, after, part), Is.EqualTo(0f).Within(0.01f), $"leak reached {part}");
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoArmsNoBlock()
    {
        var ctx = await Setup();
        var (_, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(target), Is.True);
            Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, target, TargetBodyPart.LeftArm), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.HasArms(target), Is.True);
            Assert.That(ctx.Block.IsBlocking(target), Is.True, "one arm is enough to keep a block");
            Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, target, TargetBodyPart.RightArm), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.HasArms(target), Is.False);
            Assert.That(ctx.Block.IsBlocking(target), Is.False, "the block stayed up without arms");
            Assert.That(ctx.Block.TryStartBlock(target), Is.False, "blocked without arms");
            Assert.That(ctx.Windup.GetBlockLeakPart(target), Is.Null);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoLegsNoKick()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() => Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, attacker, TargetBodyPart.LeftLeg), Is.True));
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Windup.HasLegs(attacker), Is.True);
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.True, "one leg should be enough to kick");
            Assert.That(CombatTestBody.Amputate(ctx.EntMan, ctx.Body, attacker, TargetBodyPart.RightLeg), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Windup.HasLegs(attacker), Is.False);
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.False, "kicked without legs");
            Assert.That(Kick(ctx, attacker, target), Is.False);
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
