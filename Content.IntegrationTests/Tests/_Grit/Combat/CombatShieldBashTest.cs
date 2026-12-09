// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// «Удар щитом»: the kick key with a shield in hand. Twice the kick cooldown and knockback, extra «Стойкость» damage
/// by shield size (joke shields none), and as a counter it knocks the victim down and out of its hands.
/// </summary>
[TestFixture]
public sealed class CombatShieldBashTest
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public CombatStructureSystem Structure = default!;
        public SharedHandsSystem Hands = default!;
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
            Windup = pair.Server.System<CombatWindupSystem>(),
            Block = pair.Server.System<CombatBlockSystem>(),
            Structure = pair.Server.System<CombatStructureSystem>(),
            Hands = pair.Server.System<SharedHandsSystem>(),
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

            // Knockdowns need gravity.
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

    private static EntityUid Give(Ctx ctx, EntityUid mob, string proto)
    {
        var item = ctx.EntMan.SpawnEntity(proto, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        Assert.That(ctx.Hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, $"could not pick up {proto}");
        return item;
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static Vector2 Pos(Ctx ctx, EntityUid uid) => ctx.Xform.GetWorldPosition(uid);

    private static bool Kick(Ctx ctx, EntityUid user, EntityUid target)
    {
        return ctx.Windup.TryStartKick(user, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);
    }

    private static float Spent(Ctx ctx, EntityUid uid) => ctx.Structure.GetMax(uid) - ctx.Structure.GetStructure(uid);

    [Test]
    public async Task BashReplacesKickWithShieldAndDoublesCooldown()
    {
        var ctx = await Setup();
        EntityUid basher = default, kicker = default, target = default, target2 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            basher = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            kicker = SpawnMob(ctx, new Vector2(0.5f, 4.5f));
            target2 = SpawnMob(ctx, new Vector2(1.5f, 4.5f));
            Give(ctx, basher, "RiotShield");
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            var now = ctx.Timing.CurTime;
            Assert.That(Kick(ctx, basher, target), Is.True, "could not bash");
            Assert.That(Kick(ctx, kicker, target2), Is.True, "could not kick");

            var bash = ctx.EntMan.GetComponent<CombatKickComponent>(basher);
            var kick = ctx.EntMan.GetComponent<CombatKickComponent>(kicker);
            Assert.That(bash.PendingShieldBash, Is.True, "a shield in hand did not turn the kick into a bash");
            Assert.That(kick.PendingShieldBash, Is.False, "an empty-handed kick became a bash");
            Assert.That((bash.NextKick - now).TotalSeconds, Is.EqualTo(kick.Cooldown.TotalSeconds * 2).Within(0.01), "bash cooldown is not twice the kick's");
            Assert.That((kick.NextKick - now).TotalSeconds, Is.EqualTo(kick.Cooldown.TotalSeconds).Within(0.01));
        });

        // Ready again only after 2 x 1.5 s.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.0));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.CanKick(kicker), Is.True, "kick still on cooldown");
            Assert.That(ctx.Windup.CanKick(basher), Is.False, "bash came off cooldown like a kick");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.2));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Windup.CanKick(basher), Is.True, "bash never came off cooldown"));
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BashKnockbackIsDouble()
    {
        var ctx = await Setup();
        EntityUid basher = default, bashed = default, kicker = default, kicked = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            kicker = SpawnMob(ctx, new Vector2(-5.5f, -3.5f));
            kicked = SpawnMob(ctx, new Vector2(-4.5f, -3.5f));
            basher = SpawnMob(ctx, new Vector2(-5.5f, 2.5f));
            bashed = SpawnMob(ctx, new Vector2(-4.5f, 2.5f));
            Give(ctx, basher, "WoodenBuckler");
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        Vector2 k0 = default, b0 = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            k0 = Pos(ctx, kicked);
            b0 = Pos(ctx, bashed);
            Assert.That(Kick(ctx, kicker, kicked), Is.True);
            Assert.That(Kick(ctx, basher, bashed), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.55) + Ticks(ctx, 1.0));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var kick = (Pos(ctx, kicked) - k0).X;
            var bash = (Pos(ctx, bashed) - b0).X;
            TestContext.Out.WriteLine($"knockback: kick {kick:0.000}, bash {bash:0.000}");
            Assert.That(kick, Is.EqualTo(1f).Within(0.1f), "kick knockback");
            Assert.That(bash, Is.EqualTo(2f).Within(0.2f), "bash knockback is not twice the kick's");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task CounterBashKnocksDownAndDisarms()
    {
        var ctx = await Setup();
        EntityUid basher = default, victim = default, crowbar = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            basher = SpawnMob(ctx, new Vector2(-7.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(-6.5f, 0.5f));
            Give(ctx, basher, "RiotShield");
            crowbar = Give(ctx, victim, "Crowbar");
            ctx.Block.ArmCounter(basher, 0.5f);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var start = Vector2.Zero;
        await ctx.Pair.Server.WaitPost(() =>
        {
            start = Pos(ctx, victim);
            Assert.That(Kick(ctx, basher, victim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.55) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Pair.Server.System<StandingStateSystem>().IsDown(victim), Is.True, "counter bash did not knock down");
            Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(victim), Is.True);
            Assert.That(ctx.Hands.EnumerateHeld(victim).Contains(crowbar), Is.False, "counter bash did not knock the crowbar out of the hands");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.0));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var pushed = (Pos(ctx, victim) - start).X;
            TestContext.Out.WriteLine($"counter bash push {pushed:0.00}");
            Assert.That(pushed, Is.EqualTo(6f).Within(0.5f), "counter bash did not push twice the counter kick (3 tiles)");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BashStructureDamageByShield()
    {
        var shields = new (string Proto, float Damage)[]
        {
            ("WoodenBuckler", 15f),
            ("MirrorShield", 20f),
            ("RiotShield", 30f),
            ("CardShield", 0f),
            ("WebShield", 0f),
        };

        var ctx = await Setup();
        var pairs = new List<(EntityUid Basher, EntityUid Target, float Damage, string Proto)>();
        await ctx.Pair.Server.WaitPost(() =>
        {
            for (var i = 0; i < shields.Length; i++)
            {
                var y = -6.5f + i * 3f;
                var basher = SpawnMob(ctx, new Vector2(-6.5f, y));
                var target = SpawnMob(ctx, new Vector2(-5.5f, y));
                Give(ctx, basher, shields[i].Proto);
                pairs.Add((basher, target, shields[i].Damage, shields[i].Proto));
            }
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitPost(() =>
        {
            foreach (var (basher, target, _, proto) in pairs)
                Assert.That(Kick(ctx, basher, target), Is.True, proto);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.55) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            foreach (var (_, target, damage, proto) in pairs)
                Assert.That(Spent(ctx, target), Is.EqualTo(damage).Within(0.05f), $"«Стойкость» damage of a bash with {proto}");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task JokeShieldsHaveNoStructureBonus()
    {
        var ctx = await Setup();
        EntityUid card = default, web = default, riot = default;
        var baseMax = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            card = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            web = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            riot = SpawnMob(ctx, new Vector2(4.5f, 0.5f));
            baseMax = ctx.Structure.GetMax(card);
            Give(ctx, card, "CardShield");
            Give(ctx, web, "WebShield");
            Give(ctx, riot, "RiotShield");
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Structure.GetMax(card), Is.EqualTo(baseMax).Within(0.01f), "cardboard shield adds «Стойкость»");
            Assert.That(ctx.Structure.GetMax(web), Is.EqualTo(baseMax).Within(0.01f), "web shield adds «Стойкость»");
            Assert.That(ctx.Structure.GetMax(riot), Is.EqualTo(baseMax + 75f).Within(0.01f), "riot shield bonus");

            var factory = ctx.EntMan.ComponentFactory;
            foreach (var id in new[] { "CardShield", "WebShield" })
            {
                Assert.That(ctx.Pair.Server.ProtoMan.Index<Robust.Shared.Prototypes.EntityPrototype>(id).TryComp<CombatShieldComponent>(out var shield, factory), Is.True, id);
                Assert.That(shield!.Size, Is.EqualTo(CombatShieldSize.None), id);
                Assert.That(CombatShieldSystem.GetBonus(shield), Is.EqualTo(0f), id);
                Assert.That(CombatShieldSystem.GetBashStructureDamage(shield), Is.EqualTo(0f), id);
            }
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
