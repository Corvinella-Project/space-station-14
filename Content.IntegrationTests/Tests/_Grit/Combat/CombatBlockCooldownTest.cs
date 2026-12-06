// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.CombatMode;
using Content.Shared.Gravity;
using Content.Shared.Weapons.Melee;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A block can't be raised again for 1 s after it ends, or for 0.25 s after a parry.
/// Shared code, so the client's prediction and the server agree.
/// </summary>
[TestFixture]
public sealed class CombatBlockCooldownTest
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

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, user, ctx.EntMan.GetComponent<MeleeWeaponComponent>(user), target);
    }

    /// <summary>Re-raising a plain block is refused for 1 s after it ends, and allowed after that.</summary>
    [Test]
    public async Task ReraiseRefusedForOneSecondAfterBlockEnds()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        await ctx.Pair.Server.WaitPost(() => mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(mob);
            Assert.That(block.BlockCooldown.TotalSeconds, Is.EqualTo(1).Within(0.001));
            Assert.That(block.ParryBlockCooldown.TotalSeconds, Is.EqualTo(0.25).Within(0.001));
            Assert.That(ctx.Block.TryStartBlock(mob), Is.True);
            ctx.Block.StopBlock(mob);
            Assert.That((block.NextBlock - ctx.Timing.CurTime).TotalSeconds, Is.EqualTo(1).Within(0.001));
            Assert.That(ctx.Block.TryStartBlock(mob), Is.False, "re-raised the guard inside 1 s after a block ended");
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.9));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Block.TryStartBlock(mob), Is.False, "the 1 s block cooldown ended early"));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Block.TryStartBlock(mob), Is.True, "could not raise the guard after 1 s"));

        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>After a parry the guard may come back after 0.25 s, not at once, and then has a parry window again.</summary>
    [Test]
    public async Task ReraiseRefusedForQuarterSecondAfterParryThenAllowed()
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

        double duration = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Punch(ctx, attacker, defender), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            duration = (windup.WindupEnd - windup.WindupStart).TotalSeconds;
        });
        // Raise the guard a few ticks before the punch lands, inside the 0.2 s parry window.
        await ctx.Pair.Server.WaitRunTicks(Math.Max(1, Ticks(ctx, duration) - 3));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(3 + 3);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "the punch was not parried");
            ctx.Block.StopBlock(defender);
            Assert.That((block.NextBlock - ctx.Timing.CurTime).TotalSeconds, Is.EqualTo(0.25).Within(0.001), "the parry block cooldown is not 0.25 s");
            Assert.That(ctx.Block.TryStartBlock(defender), Is.False, "raised the guard inside the 0.25 s after a parry");
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Block.TryStartBlock(defender), Is.False, "the 0.25 s parry cooldown ended early"));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.1));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True, "could not raise the guard after 0.25 s");
            Assert.That(block.ParryWindowEnd, Is.GreaterThan(ctx.Timing.CurTime), "no parry window after the parry cooldown");
        });

        await ctx.Pair.CleanReturnAsync();
    }
}

/// <summary>The same 1 s cooldown through the real client «Блок» key (predicted).</summary>
public sealed class CombatBlockCooldownKeyTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task PressF(bool down, int ticks = 5)
    {
        await Client.WaitPost(() =>
        {
            var args = new KeyEventArgs(Keyboard.Key.F, false, false, false, false, false, 0);
            if (down)
                InputManager.KeyDown(args);
            else
                InputManager.KeyUp(args);
        });
        await RunTicks(ticks);
    }

    [Test]
    public async Task ClientFKeyRespectsOneSecondCooldown()
    {
        var block = SEntMan.System<CombatBlockSystem>();
        var combat = SEntMan.System<SharedCombatModeSystem>();

        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, true));
        await RunTicks(10);

        await PressF(true);
        await Server.WaitAssertion(() => Assert.That(block.IsBlocking(SPlayer), Is.True, "F did not raise the guard"));
        await PressF(false, ticks: 3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(block.IsBlocking(SPlayer), Is.False, "releasing F did not lower the guard");
            var remaining = (SEntMan.GetComponent<CombatBlockComponent>(SPlayer).NextBlock - STiming.CurTime).TotalSeconds;
            Assert.That(remaining, Is.GreaterThan(0.7), "the 1 s cooldown after a block is already gone");
            Assert.That(block.TryStartBlock(SPlayer), Is.False, "the server accepted a re-raise inside 1 s");
        });

        // The predicted client request is also refused. Release afterwards: a held key does not re-fire when the cooldown ends.
        await PressF(true, ticks: 5);
        await Server.WaitAssertion(() => Assert.That(block.IsBlocking(SPlayer), Is.False, "F re-raised the guard inside 1 s"));
        await PressF(false, ticks: 3);

        await RunSeconds(1.0f);
        await PressF(true);
        await Server.WaitAssertion(() => Assert.That(block.IsBlocking(SPlayer), Is.True, "F did not raise the guard after the cooldown"));
        await PressF(false);
    }
}
