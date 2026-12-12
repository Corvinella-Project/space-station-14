// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.CombatMode;
using Content.Shared.Gravity;
using Content.Shared.Interaction.Events;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A whiff (a missed punch / swing / shove / kick, a wound-up swing the target stepped out of) neither adds to
/// nor clears the martial arts combo series, and the series still completes after it.
/// </summary>
[TestFixture]
public sealed class CombatComboMissTest
{
    private static readonly EntProtoId CqcManual = "CQCManual";
    private static readonly List<ComboAttackType> OneHarm = new() { ComboAttackType.Harm };

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public SharedTransformSystem Xform = default!;
        public TestMapData Map = default!;
        public EntityUid Attacker;
        public EntityUid Target;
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

        await pair.Server.WaitPost(() =>
        {
            ctx.Attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            ctx.Target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));

            // Learn CQC the way a player does: read the manual.
            var book = ctx.EntMan.SpawnEntity(CqcManual, ctx.EntMan.GetComponent<TransformComponent>(ctx.Attacker).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            ctx.EntMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(ctx.Attacker));
            Assert.That(ctx.EntMan.HasComponent<MartialArtsKnowledgeComponent>(ctx.Attacker), Is.True, "CQC not learned");
        });
        await pair.Server.WaitRunTicks(5);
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

    private static CanPerformComboComponent Combo(Ctx ctx) => ctx.EntMan.GetComponent<CanPerformComboComponent>(ctx.Attacker);

    private static EntityCoordinates Empty(Ctx ctx) => ctx.Map.GridCoords.Offset(new Vector2(-4.5f, 0.5f));

    private static void Place(Ctx ctx, Vector2 offset)
    {
        ctx.Xform.SetCoordinates(ctx.Target, ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(ctx.Target, Vector2.Zero);
    }

    private static MeleeWeaponComponent Ready(Ctx ctx)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(ctx.Attacker);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(ctx.Attacker);
        return melee;
    }

    private static async Task Hit(Ctx ctx)
    {
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, new Vector2(1.5f, 0.5f));
            Assert.That(ctx.Melee.AttemptLightAttack(ctx.Attacker, ctx.Attacker, Ready(ctx), ctx.Target), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
    }

    private static async Task Whiff(Ctx ctx, string kind)
    {
        switch (kind)
        {
            case "kick":
                await ctx.Pair.Server.WaitPost(() =>
                {
                    Place(ctx, new Vector2(1.5f, 0.5f));
                    ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(ctx.Attacker);
                    Ready(ctx);
                    ctx.EntMan.GetComponent<CombatKickComponent>(ctx.Attacker).NextKick = TimeSpan.Zero;
                    Assert.That(ctx.Windup.TryStartKick(ctx.Attacker, Empty(ctx), null), Is.True, "kick refused");
                });
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));
                break;
            case "light":
                await ctx.Pair.Server.WaitPost(() => ctx.Melee.AttemptLightAttackMiss(ctx.Attacker, ctx.Attacker, Ready(ctx), Empty(ctx)));
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
                break;
            case "heavy":
                await ctx.Pair.Server.WaitPost(() =>
                    Assert.That(ctx.Melee.AttemptHeavyAttack(ctx.Attacker, ctx.Attacker, Ready(ctx), new List<EntityUid>(), Empty(ctx)), Is.True));
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));
                break;
            case "shove":
                // Out of reach: the shove finds nobody.
                await ctx.Pair.Server.WaitPost(() =>
                {
                    Place(ctx, new Vector2(5.5f, 0.5f));
                    ctx.Melee.AttemptDisarmAttack(ctx.Attacker, ctx.Attacker, Ready(ctx), ctx.Target);
                });
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
                break;
            case "power":
                await ctx.Pair.Server.WaitPost(() =>
                {
                    Ready(ctx);
                    Assert.That(ctx.Windup.TryStartPowerAttack(ctx.Attacker, Empty(ctx), null), Is.True, "power attack refused");
                });
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
                break;
            case "self":
                // A swing that lands on your own body (the cursor over yourself).
                await ctx.Pair.Server.WaitPost(() =>
                    ctx.Melee.AttemptLightAttack(ctx.Attacker, ctx.Attacker, Ready(ctx), ctx.Attacker));
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
                break;
            case "windup":
                // A punch wound up on a target that has stepped out of reach by the time it lands.
                await ctx.Pair.Server.WaitPost(() =>
                {
                    Place(ctx, new Vector2(1.5f, 0.5f));
                    Assert.That(ctx.Melee.AttemptLightAttack(ctx.Attacker, ctx.Attacker, Ready(ctx), ctx.Target), Is.True);
                });
                await ctx.Pair.Server.WaitRunTicks(2);
                await ctx.Pair.Server.WaitPost(() => Place(ctx, new Vector2(6.5f, 6.5f)));
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    [Test]
    [TestCase("kick")]
    [TestCase("light")]
    [TestCase("heavy")]
    [TestCase("shove")]
    [TestCase("windup")]
    [TestCase("power")]
    [TestCase("self")]
    public async Task WhiffKeepsTheSeries(string kind)
    {
        var ctx = await Setup();

        await Hit(ctx);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Combo(ctx).LastAttacks, Is.EqualTo(OneHarm), "the first hit"));

        await Whiff(ctx, kind);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Combo(ctx).LastAttacks, Is.EqualTo(OneHarm), $"a missed {kind} changed the series");
            Assert.That(Combo(ctx).CurrentTarget, Is.EqualTo(ctx.Target), $"a missed {kind} changed the combo target");
        });

        // The next hit finishes CQC «Kick» (Harm, Harm).
        await Hit(ctx);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Combo(ctx).BeingPerformed.Id, Is.EqualTo("CQCKick"), $"the combo did not complete after a missed {kind}");
            Assert.That(Combo(ctx).LastAttacks, Is.Empty, "a finished combo keeps the series");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SeveralWhiffsInARowKeepTheSeries()
    {
        var ctx = await Setup();

        await Hit(ctx);
        foreach (var kind in new[] { "kick", "light", "heavy", "shove", "windup", "kick" })
        {
            await Whiff(ctx, kind);
        }

        await ctx.Pair.Server.WaitAssertion(() => Assert.That(Combo(ctx).LastAttacks, Is.EqualTo(OneHarm)));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelfComboStillWorks()
    {
        // Capoeira «KickUp» is two shoves on yourself: the self-hit rule must not eat it.
        var ctx = await Setup();
        EntityUid capo = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            capo = SpawnMob(ctx, new Vector2(-2.5f, -2.5f));
            var book = ctx.EntMan.SpawnEntity("CapoeiraManual", ctx.EntMan.GetComponent<TransformComponent>(capo).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            ctx.EntMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(capo));
            Assert.That(ctx.EntMan.GetComponent<MartialArtsKnowledgeComponent>(capo).MartialArtsForm, Is.EqualTo(MartialArtsForms.Capoeira));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        for (var i = 0; i < 2; i++)
        {
            await ctx.Pair.Server.WaitPost(() =>
            {
                var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(capo);
                melee.NextAttack = TimeSpan.Zero;
                ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(capo);
                ctx.Melee.AttemptDisarmAttack(capo, capo, melee, capo);
            });
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));
        }

        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(capo).BeingPerformed.Id, Is.EqualTo("KickUp"), "two self shoves did not make «KickUp»"));
        await ctx.Pair.CleanReturnAsync();
    }
}
