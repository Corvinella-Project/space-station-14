// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Common.CCVar;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Shared._Trauma.Throwing;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The network allowance of wind-ups, the wind-up times, the shove wind-up, feints, and the parry / dodge windows
/// with their cooldown resets.
/// </summary>
[TestFixture]
public sealed class CombatLatencyFeintTest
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
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static float Total(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

    private static float Stamina(Ctx ctx, EntityUid uid) =>
        ctx.EntMan.TryGetComponent<StaminaComponent>(uid, out var stamina) ? stamina.StaminaDamage : 0f;

    private static void Ready(Ctx ctx, EntityUid user)
    {
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
    }

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        Ready(ctx, user);
        return ctx.Melee.AttemptLightAttack(user, user, ctx.EntMan.GetComponent<MeleeWeaponComponent>(user), target);
    }

    private static double Mass(Ctx ctx, EntityUid user) => ctx.Windup.GetWindupMassMultiplier(user);

    [Test]
    public async Task WindupTimesAndNetworkAllowance()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var allowance = ctx.Pair.Server.CfgMan.GetCVar(CombatCVars.CombatWindupLatencyAllowance);
        Assert.That(allowance, Is.EqualTo(0.15f).Within(0.001f));
        // The client gets the same value, so the attacker's own prediction ends where the server does.
        Assert.That(ctx.Pair.Client.CfgMan.GetCVar(CombatCVars.CombatWindupLatencyAllowance), Is.EqualTo(allowance).Within(0.001f));

        var fists = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
        Assert.That(fists.LightWindup.TotalSeconds, Is.EqualTo(0.40).Within(0.001), "fist light wind-up");
        Assert.That(fists.HeavyWindup.TotalSeconds, Is.EqualTo(0.55).Within(0.001), "fist heavy wind-up");
        Assert.That(fists.ShoveWindup.TotalSeconds, Is.EqualTo(0.30).Within(0.001), "shove wind-up");
        var item = new MeleeWindupComponent();
        Assert.That(item.LightWindup.TotalSeconds, Is.EqualTo(0.45).Within(0.001), "weapon light wind-up");
        Assert.That(item.HeavyWindup.TotalSeconds, Is.EqualTo(0.60).Within(0.001), "weapon heavy wind-up");

        double duration = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Punch(ctx, attacker, defender), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            duration = (windup.WindupEnd - windup.WindupStart).TotalSeconds;
            Assert.That(duration, Is.EqualTo(0.40 * Mass(ctx, attacker) + allowance).Within(0.002), "wind-up + allowance");
        });

        // Not a tick before the end (wind-up + allowance)...
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, duration) - 2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Total(ctx, defender), Is.EqualTo(0f), "the punch landed before the allowance ran out");
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.True);
        });
        // ...and right after it.
        await ctx.Pair.Server.WaitRunTicks(4);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Total(ctx, defender), Is.GreaterThan(0f), "the punch never landed"));

        // The allowance is a cvar.
        await ctx.Pair.Server.WaitPost(() =>
            ctx.Pair.Server.CfgMan.SetCVar(CombatCVars.CombatWindupLatencyAllowance, 0f));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Punch(ctx, attacker, defender), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            Assert.That((windup.WindupEnd - windup.WindupStart).TotalSeconds, Is.EqualTo(0.40 * Mass(ctx, attacker)).Within(0.002));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShoveIsWoundUp()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        double duration = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Melee.AttemptDisarmAttack(attacker, attacker, ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker), defender), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Shove));
            duration = (windup.WindupEnd - windup.WindupStart).TotalSeconds;
            var allowance = ctx.Pair.Server.CfgMan.GetCVar(CombatCVars.CombatWindupLatencyAllowance);
            Assert.That(duration, Is.EqualTo(0.30 * Mass(ctx, attacker) + allowance).Within(0.002));
            Assert.That(Stamina(ctx, defender), Is.EqualTo(0f), "the shove landed at once");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, duration) - 2);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Stamina(ctx, defender), Is.EqualTo(0f), "the shove landed early"));
        await ctx.Pair.Server.WaitRunTicks(4);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            Assert.That(Stamina(ctx, defender), Is.GreaterThan(0f), "the wound-up shove did nothing");
            Assert.That(ctx.EntMan.GetComponent<TransformComponent>(defender).LocalPosition.X, Is.GreaterThan(1.55f), "the shove did not push");
            // A shoved mob is pushed by the server alone, nobody's client predicts its body.
            Assert.That(ctx.EntMan.HasComponent<PredictedThrownItemComponent>(defender), Is.False, "a shoved mob is a predicted throw");
        });

        // A shove is a feint too: raising the guard cancels it.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Melee.AttemptDisarmAttack(attacker, attacker, ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker), defender), Is.True);
            Assert.That(ctx.Block.TryStartBlock(attacker), Is.True);
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False, "the guard did not cancel the shove");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task FeintResetsTheAttackCooldown()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        // Guard feint.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Punch(ctx, attacker, defender), Is.True);
            Assert.That(ctx.Block.TryStartBlock(attacker), Is.True);
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False, "the guard did not cancel the punch");
            var now = ctx.Timing.CurTime;
            Assert.That(ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker).NextAttack, Is.LessThanOrEqualTo(now), "weapon interval kept after a feint");
            Assert.That(ctx.Windup.GetSharedAttackReady(attacker), Is.LessThanOrEqualTo(now), "shared cooldown kept after a feint");
            ctx.Block.StopBlock(attacker);
            // At once, without clearing any cooldown by hand.
            Assert.That(ctx.Melee.AttemptLightAttack(attacker, attacker, ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker), defender), Is.True,
                "could not attack right after a feint");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));

        // Dodge feint, and a kick feint resets the kick cooldown.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            ctx.EntMan.GetComponent<CombatKickComponent>(attacker).NextKick = TimeSpan.Zero;
            Assert.That(ctx.Windup.TryStartKick(attacker, ctx.EntMan.GetComponent<TransformComponent>(defender).Coordinates, defender), Is.True);
            Assert.That(ctx.Dodge.TryDodge(attacker), Is.True);
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False, "the dodge did not cancel the kick");
            var now = ctx.Timing.CurTime;
            Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(attacker).NextKick, Is.LessThanOrEqualTo(now), "kick cooldown kept after a feint");
            Assert.That(ctx.Windup.CanKick(attacker, defender), Is.True, "could not kick right after a feint");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryAndDodgeWindowsAndResets()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.Pair.Server.System<SharedTransformSystem>().SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
        var dodge = ctx.EntMan.GetComponent<CombatDodgeComponent>(defender);
        Assert.That(block.ParryWindow.TotalSeconds, Is.EqualTo(0.20).Within(0.001), "parry window");
        Assert.That(dodge.Duration.TotalSeconds, Is.EqualTo(0.30).Within(0.001), "dodge window");

        // A parry 5 ticks (~0.17 s) before the hit: only fits the new 0.2 s window.
        double duration = 0;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Punch(ctx, attacker, defender), Is.True);
            var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker);
            duration = (windup.WindupEnd - windup.WindupStart).TotalSeconds;
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, duration) - 5);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(5 + 3);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "not parried 0.17 s before the hit");
            var now = ctx.Timing.CurTime;
            Assert.That(block.NextParryReady, Is.LessThanOrEqualTo(now), "the parry cooldown was not reset");
            ctx.Block.StopBlock(defender);
            Assert.That(block.NextBlock, Is.LessThanOrEqualTo(now), "the block cooldown was not reset after a parry");
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True, "could not raise the guard right after a parry");
            Assert.That(block.ParryWindowEnd, Is.GreaterThan(now), "no parry window right after a parry");
            ctx.Block.StopBlock(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));

        // A plain block without a parry still has its cooldown.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            ctx.Block.StopBlock(defender);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.False, "the block cooldown is gone without a parry");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));

        // A dodge: no counter bonus, and its cooldown resets.
        await ctx.Pair.Server.WaitPost(() => Assert.That(Punch(ctx, attacker, defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, duration) - Ticks(ctx, 0.25));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Dodge.TryDodge(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.25) + 2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Total(ctx, defender), Is.EqualTo(0f), "not dodged 0.25 s into the dodge");
            Assert.That(dodge.LastDodged, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(ctx.Windup.HasCounter(defender), Is.False, "a dodge armed a counter");
            Assert.That(dodge.NextDodge, Is.LessThanOrEqualTo(dodge.ActiveUntil), "the dodge cooldown was not reset");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Dodge.CanDodge(defender), Is.True, "could not dodge again right after a dodge"));
        await ctx.Pair.CleanReturnAsync();
    }
}
