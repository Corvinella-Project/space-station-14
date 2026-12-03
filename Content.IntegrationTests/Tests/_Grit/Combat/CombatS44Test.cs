// SPDX-License-Identifier: AGPL-3.0-or-later


using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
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
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat s4.4: shoves are wound up, aim-assisted and share the attack cooldown; a shove at an arm / a hand knocks out
/// what that hand holds (30 % + arm damage); self-hits with punches and «Тяжёлая атака»; the assist never picks yourself.
/// </summary>
[TestFixture]
public sealed class CombatS44Test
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
        public SharedHandsSystem Hands = default!;
        public TestMapData Map = default!;
    }

    private static async Task<Ctx> Setup(bool connected = false)
    {
        var pair = connected
            ? await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true })
            : await PoolManager.GetServerClient();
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
            Hands = pair.Server.System<SharedHandsSystem>(),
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

    private static float Stamina(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<StaminaComponent>(uid).StaminaDamage;

    private static void Aim(Ctx ctx, EntityUid user, TargetBodyPart part) => ctx.EntMan.EnsureComponent<TargetingComponent>(user).Target = part;

    private static Dictionary<TargetBodyPart, float> PartDamage(Ctx ctx, EntityUid uid)
    {
        var result = new Dictionary<TargetBodyPart, float>();
        foreach (var (id, _) in ctx.Body.GetBodyChildren(uid))
            result[ctx.Body.GetTargetBodyPart(id)] = (ctx.EntMan.HasComponent<DamageableComponent>(id) ? ctx.EntMan.GetComponent<DamageableComponent>(id).TotalDamage.Float() : 0f);
        return result;
    }

    /// <summary>Clears every attack gate of <paramref name="user"/>.</summary>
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

    /// <summary>Only the per-weapon intervals: whatever still refuses is the shared cooldown.</summary>
    private static void ClearWeaponInterval(Ctx ctx, EntityUid user)
    {
        if (ctx.Melee.TryGetWeapon(user, out _, out var weapon))
            weapon.NextAttack = TimeSpan.Zero;
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        if (ctx.EntMan.TryGetComponent<CombatKickComponent>(user, out var kick))
            kick.NextKick = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatPowerCooldownComponent>(user);
    }

    private static bool Shove(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        return ctx.Melee.AttemptDisarmAttack(user, weaponUid, melee!, target);
    }

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        return ctx.Melee.AttemptLightAttack(user, weaponUid, melee!, target);
    }

    private static string HandOn(Ctx ctx, EntityUid uid, HandLocation location) =>
        ctx.EntMan.GetComponent<HandsComponent>(uid).Hands.First(h => h.Value.Location == location).Key;

    private static double WindupSeconds(Ctx ctx, EntityUid user) =>
        ctx.EntMan.GetComponent<MeleeWindupComponent>(user).LightWindup.TotalSeconds * 1.5 + 0.1;

    [Test]
    public async Task ShoveSharesTheAttackCooldown()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(Shove(ctx, attacker, target), Is.True);
            // Same tick: nothing else starts.
            Assert.That(Punch(ctx, attacker, target), Is.False);
            Assert.That(ctx.Windup.TryStartKick(attacker, Coords(ctx, target), target), Is.False);
            Assert.That(ctx.Windup.TryStartPowerAttack(attacker, Coords(ctx, target), target), Is.False);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, WindupSeconds(ctx, attacker)));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, target, new Vector2(1.5f, 0.5f));
            ClearWeaponInterval(ctx, attacker);
            Assert.That(ctx.Timing.CurTime, Is.LessThan(ctx.Windup.GetSharedAttackReady(attacker)));
            Assert.That(Punch(ctx, attacker, target), Is.False, "punch right after a shove");
            Assert.That(ctx.Windup.CanKick(attacker, target), Is.False, "kick right after a shove");
            Assert.That(ctx.Windup.CanPowerAttack(attacker, out _, out _, out _), Is.False, "heavy right after a shove");
        });
        // And the other way round: a punch blocks the shove.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(Punch(ctx, attacker, target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, WindupSeconds(ctx, attacker)));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, target, new Vector2(1.5f, 0.5f));
            ClearWeaponInterval(ctx, attacker);
            Assert.That(Shove(ctx, attacker, target), Is.False, "shove right after a punch");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SelfHitLandsInTheSelectedZone(bool power)
    {
        var ctx = await Setup();
        var (attacker, bystander) = await SpawnPair(ctx);
        Dictionary<TargetBodyPart, float> before = default!;
        await ctx.Pair.Server.WaitPost(() => before = PartDamage(ctx, attacker));

        // Normal damage rules apply, so a limb hit can stray (Shitmed accuracy): up to 4 swings to land one in the zone.
        var leg = 0f;
        for (var i = 0; i < 4 && leg <= 0f; i++)
        {
            await ctx.Pair.Server.WaitPost(() =>
            {
                Aim(ctx, attacker, TargetBodyPart.LeftLeg);
                Ready(ctx, attacker);
                var started = power
                    ? ctx.Windup.TryStartPowerAttack(attacker, Coords(ctx, attacker), attacker)
                    : Punch(ctx, attacker, attacker);
                Assert.That(started, Is.True, "self-hit refused");
            });
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.2));
            await ctx.Pair.Server.WaitPost(() =>
                leg = PartDamage(ctx, attacker).GetValueOrDefault(TargetBodyPart.LeftLeg) - before.GetValueOrDefault(TargetBodyPart.LeftLeg));
        }

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            TestContext.Out.WriteLine($"self-hit (power {power}): left leg +{leg}, total {Total(ctx, attacker)}");
            Assert.That(Total(ctx, attacker), Is.GreaterThan(0f), "the self-hit did no damage");
            Assert.That(leg, Is.GreaterThan(0f), "no self-hit landed in the selected zone");
            Assert.That(Total(ctx, bystander), Is.EqualTo(0f).Within(0.01f), "a self-hit was retargeted onto someone else");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task WeaponSelfHit()
    {
        var ctx = await Setup();
        var (attacker, _) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            var crowbar = ctx.EntMan.SpawnEntity("Crowbar", Coords(ctx, attacker));
            Assert.That(ctx.Hands.TryPickupAnyHand(attacker, crowbar, checkActionBlocker: false), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Aim(ctx, attacker, TargetBodyPart.Chest);
            Ready(ctx, attacker);
            Assert.That(Punch(ctx, attacker, attacker), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.2));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Total(ctx, attacker), Is.GreaterThan(0f), "a crowbar self-hit did nothing"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoSelfKickOrShove()
    {
        var ctx = await Setup();
        var (attacker, _) = await SpawnPair(ctx);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Windup.CanKick(attacker, attacker), Is.False);
            Assert.That(ctx.Windup.TryStartKick(attacker, Coords(ctx, attacker), attacker), Is.False, "kicked yourself");
            Assert.That(Shove(ctx, attacker, attacker), Is.False, "shoved yourself");
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
        });
        await ctx.Pair.CleanReturnAsync();
    }

}
