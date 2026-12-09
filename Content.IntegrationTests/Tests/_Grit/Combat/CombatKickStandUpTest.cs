// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.CombatMode;
using Content.Shared.Gravity;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The kick from the floor springs a mob up only if the stun system would let it up: a soft crit, a pain crawl or a crit never stands
/// up by winding up a kick, and falls that are not a choice (forced knockdowns, someone else's knockdown) never arm the spring-up.
/// </summary>
[TestFixture]
public sealed class CombatKickStandUpTest
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public CombatWindupSystem Windup = default!;
        public SharedStunSystem Stun = default!;
        public StandingStateSystem Standing = default!;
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
            Windup = pair.Server.System<CombatWindupSystem>(),
            Stun = pair.Server.System<SharedStunSystem>(),
            Standing = pair.Server.System<StandingStateSystem>(),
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

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static bool Kick(Ctx ctx, EntityUid user, EntityUid target)
    {
        return ctx.Windup.TryStartKick(user, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);
    }

    /// <summary>The «лечь» key: a knockdown without auto-stand and without dropping.</summary>
    private static void LieDown(Ctx ctx, EntityUid uid)
    {
        Assert.That(ctx.Stun.TryKnockdown(uid, TimeSpan.FromSeconds(0.5), true, false, false), Is.True);
    }

    /// <summary>Control: lying down on purpose still springs the kicker up.</summary>
    [Test]
    public async Task VoluntaryLayDownStillSpringsUp()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            LieDown(ctx, kicker);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.CanSpringUp(kicker), Is.True);
            Assert.That(Kick(ctx, kicker, victim), Is.True);
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).PendingGroundKick, Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Standing.IsDown(kicker), Is.False, "the spring-up of a voluntary lay down is gone"));
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A pain crawl starting during the kick's wind-up: the kick lands, the kicker stays on the floor.</summary>
    [Test]
    public async Task PainCrawlDuringWindupDoesNotStandUp()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            LieDown(ctx, kicker);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Kick(ctx, kicker, victim), Is.True);
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).PendingGroundKick, Is.True);
            // The pain crawl: stand-up is vetoed, the mob is down for good.
            ctx.EntMan.AddComponent<PainCrawlComponent>(kicker);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Standing.IsDown(kicker), Is.True, "a kick wind-up stood up a mob in the pain crawl");
            Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(kicker), Is.True);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>The soft crit's own forced fall (autoStand false, drop false, force) is not a choice: no spring-up, and no kick at all.</summary>
    [Test]
    public async Task SoftCritMobCannotKickOrSpringUp()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            ctx.EntMan.AddComponent<SoftCritStateComponent>(kicker);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Standing.IsDown(kicker), Is.True, "the soft crit did not put the mob down");
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).LayDownTime, Is.EqualTo(TimeSpan.Zero), "the forced fall of the soft crit armed the spring-up");
            Assert.That(ctx.Windup.CanSpringUp(kicker), Is.False);
            Assert.That(Kick(ctx, kicker, victim), Is.False, "a soft crit mob started a kick");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Standing.IsDown(kicker), Is.True));
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>The same forced fall in a pain crawl (the component is there before the knockdown, like in PainStatesSystem).</summary>
    [Test]
    public async Task ForcedKnockdownDoesNotArmSpringUp()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            ctx.EntMan.AddComponent<PainCrawlComponent>(kicker);
            Assert.That(ctx.Stun.TryKnockdown(kicker, TimeSpan.FromSeconds(0.5), refresh: true, autoStand: false, drop: false, force: true), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).LayDownTime, Is.EqualTo(TimeSpan.Zero), "a forced fall armed the spring-up");
            Assert.That(Kick(ctx, kicker, victim), Is.True, "a mob in the pain crawl may kick from the floor");
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).PendingGroundKick, Is.False);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Standing.IsDown(kicker), Is.True, "the kick stood up a mob in the pain crawl"));
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A crit mob can't start a kick; a mob that goes into crit during the wind-up neither lands it nor stands up.</summary>
    [Test]
    public async Task CritMobCannotStandUpThroughWindup()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            LieDown(ctx, kicker);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Kick(ctx, kicker, victim), Is.True);
            ctx.Pair.Server.System<MobStateSystem>().ChangeMobState(kicker, MobState.Critical);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Standing.IsDown(kicker), Is.True, "a mob in crit stood up through its kick");
            Assert.That(ctx.Windup.CanSpringUp(kicker), Is.False);
            Assert.That(Kick(ctx, kicker, victim), Is.False, "a mob in crit started a kick");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>Lying down, then knocked down by someone (auto-stand): the kick doesn't get you up out of that.</summary>
    [Test]
    public async Task KnockedDownByAnotherMobDoesNotSpringUp()
    {
        var ctx = await Setup();
        EntityUid kicker = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.3f, 0.5f));
            LieDown(ctx, kicker);
            Assert.That(ctx.Stun.TryKnockdown(kicker, TimeSpan.FromSeconds(3), refresh: true, autoStand: true, drop: true), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.CanSpringUp(kicker), Is.False, "a knockdown by someone else counts as a lay down");
            Assert.That(Kick(ctx, kicker, victim), Is.True);
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(kicker).PendingGroundKick, Is.False);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 3);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Standing.IsDown(kicker), Is.True, "the kick stood up a knocked down mob"));
        await ctx.Pair.CleanReturnAsync();
    }
}
