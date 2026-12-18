// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// «Уворот»: the dodge cooldown scales with the body mass like the «Стойкость» maximum:
/// Cooldown x clamp(1 + (m / 71.2 - 1) x 1.25, 0.5, 1.5) -> 0.5 s (&lt;= 42.72 kg) .. 1 s (71.2 kg) .. 1.5 s (&gt;= 99.68 kg).
/// </summary>
[TestFixture]
public sealed class CombatDodgeMassCooldownTest
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public CombatDodgeSystem Dodge = default!;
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
            Dodge = pair.Server.System<CombatDodgeSystem>(),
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

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset, string proto = "MobHuman")
    {
        var uid = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        // The test map is a vacuum: low pressure deals Blunt damage.
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static float Mass(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<PhysicsComponent>(uid).Mass;

    private static void SetMass(Ctx ctx, EntityUid uid, float mass)
    {
        var factor = mass / Mass(ctx, uid);
        var fixtures = ctx.EntMan.GetComponent<FixturesComponent>(uid);
        foreach (var (id, fixture) in fixtures.Fixtures)
        {
            ctx.Physics.SetDensity(uid, id, fixture, fixture.Density * factor, manager: fixtures);
        }
    }

    /// <summary>Dodges once and returns the cooldown that was armed after the 0.3 s window.</summary>
    private static double ArmedCooldown(Ctx ctx, EntityUid uid)
    {
        var dodge = ctx.EntMan.GetComponent<CombatDodgeComponent>(uid);
        Assert.That(ctx.Dodge.TryDodge(uid), Is.True, "dodge refused");
        return (dodge.NextDodge - dodge.ActiveUntil).TotalSeconds;
    }

    [TestCase(20f, 0.5)]
    [TestCase(42.72f, 0.5)]
    [TestCase(71.2f, 1.0)]
    [TestCase(85.44f, 1.25)]
    [TestCase(99.68f, 1.5)]
    [TestCase(200f, 1.5)]
    public async Task DodgeCooldownScalesWithMass(float mass, double expected)
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            SetMass(ctx, mob, mass);
            Assert.That(Mass(ctx, mob), Is.EqualTo(mass).Within(0.01f), "mass not set");

            Assert.That(ctx.Dodge.GetCooldown(mob).TotalSeconds, Is.EqualTo(expected).Within(0.001), $"GetCooldown at {mass} kg");
            Assert.That(ArmedCooldown(ctx, mob), Is.EqualTo(expected).Within(0.001), $"armed cooldown at {mass} kg");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DodgeCooldownWithoutMassIsBase()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // A static body reports Mass 0.
            var zero = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            ctx.Physics.SetBodyType(zero, BodyType.Static);
            Assert.That(Mass(ctx, zero), Is.EqualTo(0f), "static body should report zero mass");
            Assert.That(ctx.Dodge.GetCooldown(zero).TotalSeconds, Is.EqualTo(1.0).Within(0.001), "zero mass");

            // No physics at all.
            var none = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            ctx.EntMan.RemoveComponent<PhysicsComponent>(none);
            Assert.That(ctx.EntMan.HasComponent<PhysicsComponent>(none), Is.False, "physics not removed");
            Assert.That(ctx.Dodge.GetCooldown(none).TotalSeconds, Is.EqualTo(1.0).Within(0.001), "missing physics");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SuccessfulDodgeStillResetsMassScaledCooldown()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        await ctx.Pair.Server.WaitPost(() => mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            SetMass(ctx, mob, 200f);
            Assert.That(ArmedCooldown(ctx, mob), Is.EqualTo(1.5).Within(0.001), "heavy cooldown");

            var dodge = ctx.EntMan.GetComponent<CombatDodgeComponent>(mob);
            var ev = new CombatMeleeDefenseEvent(mob, default, new Content.Shared.Damage.DamageSpecifier());
            ctx.EntMan.EventBus.RaiseLocalEvent(mob, ref ev);
            Assert.That(ev.Dodged, Is.True, "hit inside the dodge window was not dodged");
            Assert.That(dodge.NextDodge, Is.EqualTo(dodge.ActiveUntil), "a successful dodge did not reset the cooldown");
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
