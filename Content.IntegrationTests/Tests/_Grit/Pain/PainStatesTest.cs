// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.Sprinting;
using Content.IntegrationTests.Pair;
using Content.Server._Grit.Pain;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Jittering;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Pain;

[TestFixture]
[TestOf(typeof(PainStatesSystem))]
public sealed class PainStatesTest
{
    /// <summary>
    /// Sets the general pain through the organ pain (no painkillers, no gain multiplier) and evaluates the state.
    /// </summary>
    private static byte SetPain(IEntityManager entMan, EntityUid body, FixedPoint2 pain)
    {
        entMan.System<BodyPainSystem>().SetOrganPain(body, pain);
        var comp = entMan.GetComponent<PainComponent>(body);
        Assert.That(comp.GeneralPain, Is.EqualTo(pain));
        var states = entMan.System<PainStatesSystem>();
        states.Evaluate((body, comp));
        return states.GetState(body);
    }

    private static void Hit(IEntityManager entMan, IPrototypeManager protoMan, EntityUid body, TargetBodyPart part, FixedPoint2 amount)
    {
        entMan.System<DamageableSystem>().TryChangeDamage(body,
            new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), amount), true, targetPart: part, canMiss: false);
    }

    /// <summary>
    /// Test map with a floor and gravity: weightless mobs can't be knocked down.
    /// </summary>
    private static async Task<TestMapData> CreateFloorMap(TestPair pair)
    {
        var map = await pair.CreateTestMap();
        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            {
                for (var y = -3; y <= 3; y++)
                {
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var gravity = pair.Server.EntMan.EnsureComponent<GravityComponent>(map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        return map;
    }

    [Test]
    public void StateHysteresis()
    {
        byte state = 0;
        var steps = new (int Pain, byte Expected)[]
        {
            (79, 0), (80, 1), (159, 1), (160, 2), (219, 2), (220, 3),
            (211, 3), (209, 2), (151, 2), (149, 1), (71, 1), (69, 0), (300, 3), (0, 0),
        };

        foreach (var (pain, expected) in steps)
        {
            state = PainStateSystem.StateOf(state, pain);
            Assert.That(state, Is.EqualTo(expected), $"pain {pain}");
        }
    }

    [Test]
    public async Task StateTransitionsByLevel()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.SpawnEntity("MobHuman", map.GridCoords);

            Assert.That(SetPain(entMan, human, 50), Is.EqualTo(0));
            Assert.That(entMan.HasComponent<PainStateComponent>(human), Is.False);

            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<SprintDisabledComponent>(human), Is.False);
                Assert.That(entMan.HasComponent<PainCrawlComponent>(human), Is.False);
            });

            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
            Assert.That(entMan.HasComponent<SprintDisabledComponent>(human));

            Assert.That(SetPain(entMan, human, 230), Is.EqualTo(3));
            Assert.That(entMan.HasComponent<PainCrawlComponent>(human));

            // Hysteresis: just below the threshold keeps the state.
            Assert.That(SetPain(entMan, human, 215), Is.EqualTo(3));
            Assert.That(SetPain(entMan, human, 200), Is.EqualTo(2));
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<PainCrawlComponent>(human), Is.False);
                Assert.That(entMan.HasComponent<SprintDisabledComponent>(human));
            });

            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
            Assert.That(entMan.HasComponent<SprintDisabledComponent>(human), Is.False);

            Assert.That(SetPain(entMan, human, 0), Is.EqualTo(0));
            Assert.That(entMan.HasComponent<PainStateComponent>(human), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SprintFallRolledOncePerStart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var states = entMan.System<PainStatesSystem>();
        var standing = entMan.System<StandingStateSystem>();
        EntityUid human = default;

        try
        {
            await server.WaitAssertion(() =>
            {
                human = entMan.SpawnEntity("MobHuman", map.GridCoords);
                Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));

                // Lucky start: no fall, and no further rolls while the sprint lasts.
                states.ForcedRoll = 1f;
                entMan.EventBus.RaiseLocalEvent(human, new SprintStartEvent());
                states.ForcedRoll = 0f;
            });

            await server.WaitRunTicks(10);
            await server.WaitAssertion(() =>
            {
                Assert.That(standing.IsDown(human), Is.False);

                // An unlucky new start falls.
                entMan.EventBus.RaiseLocalEvent(human, new SprintStartEvent());
            });

            await server.WaitRunTicks(3);
            await server.WaitAssertion(() => Assert.That(standing.IsDown(human)));
        }
        finally
        {
            states.ForcedRoll = null;
        }

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoSprintFrom160()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));

            var attempt = new SprintAttemptEvent();
            entMan.EventBus.RaiseLocalEvent(human, ref attempt);
            Assert.That(attempt.Cancelled);

            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
            attempt = new SprintAttemptEvent();
            entMan.EventBus.RaiseLocalEvent(human, ref attempt);
            Assert.That(attempt.Cancelled, Is.False);

            // A sprint block of another source is kept.
            entMan.AddComponent<SprintDisabledComponent>(human);
            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
            Assert.That(entMan.HasComponent<SprintDisabledComponent>(human));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EpisodesAndDisorientation()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var states = entMan.System<PainStatesSystem>();
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
            var state = entMan.GetComponent<PainStateComponent>(human);
            Assert.That(state.NextEpisode, Is.EqualTo(timing.CurTime + TimeSpan.FromSeconds(60)));

            // State 1: concussion with darkening, no disorientation.
            states.StartEpisode((human, state));
            var concussion = entMan.GetComponent<PainConcussionComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(concussion.EndTime, Is.EqualTo(timing.CurTime + TimeSpan.FromSeconds(10)));
                Assert.That(concussion.Darkness, Is.GreaterThan(0f));
                Assert.That(entMan.HasComponent<PainDisorientedComponent>(human), Is.False);
            });

            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
            Assert.That(state.NextEpisode, Is.LessThanOrEqualTo(timing.CurTime + TimeSpan.FromSeconds(30)));
            // Due now: the update runs it.
            state.NextEpisode = timing.CurTime;
        });

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.TryGetComponent<PainDisorientedComponent>(human, out var disoriented));
            var now = timing.CurTime;
            Assert.That(disoriented!.EndTime, Is.GreaterThan(now));

            // Up becomes (about) down, swayed by at most the sway angle.
            var moved = PainStateSystem.Disorient(disoriented, new Vector2(0, 1), now);
            Assert.That(moved.Y, Is.LessThan(-0.9f));
            Assert.That(Math.Abs(MathF.Atan2(moved.X, -moved.Y)), Is.LessThanOrEqualTo(disoriented.Sway + 0.001f));
            // Right becomes left.
            Assert.That(PainStateSystem.Disorient(disoriented, new Vector2(1, 0), now).X, Is.LessThan(-0.9f));
            // After the end the input is untouched.
            Assert.That(PainStateSystem.Disorient(disoriented, new Vector2(0, 1), disoriented.EndTime), Is.EqualTo(new Vector2(0, 1)));

            var state = entMan.GetComponent<PainStateComponent>(human);
            Assert.That(state.NextEpisode, Is.EqualTo(now + TimeSpan.FromSeconds(30)).Within(TimeSpan.FromSeconds(0.2)));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DropAndFallOnHits()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var states = entMan.System<PainStatesSystem>();
        var standing = entMan.System<StandingStateSystem>();
        var hands = entMan.System<SharedHandsSystem>();
        var protoMan = server.ProtoMan;
        EntityUid human = default;
        EntityUid item = default;

        try
        {
            // Misses: a strong hit changes nothing.
            await server.WaitAssertion(() =>
            {
                human = entMan.SpawnEntity("MobHuman", map.GridCoords);
                item = entMan.SpawnEntity("Crowbar", map.GridCoords);
                Assert.That(hands.TryPickupAnyHand(human, item));
                Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
                states.ForcedRoll = 0.99f;
                Hit(entMan, protoMan, human, TargetBodyPart.Chest, 15);
            });
            await server.WaitRunTicks(3);
            await server.WaitAssertion(() =>
            {
                Assert.That(hands.IsHolding(human, item));
                Assert.That(standing.IsDown(human), Is.False);

                // Forced hits, but the hit is too weak.
                states.ForcedRoll = 0f;
                Hit(entMan, protoMan, human, TargetBodyPart.Chest, 5);
            });
            await server.WaitRunTicks(3);
            await server.WaitAssertion(() =>
            {
                Assert.That(hands.IsHolding(human, item));
                Assert.That(standing.IsDown(human), Is.False);

                // 0.27: misses the 25% drop / fall of a body hit, hits the 30% leg knockdown.
                states.ForcedRoll = 0.27f;
                Hit(entMan, protoMan, human, TargetBodyPart.Chest, 12);
            });
            await server.WaitRunTicks(3);
            await server.WaitAssertion(() =>
            {
                Assert.That(hands.IsHolding(human, item));
                Assert.That(standing.IsDown(human), Is.False);
                Hit(entMan, protoMan, human, TargetBodyPart.LeftLeg, 12);
            });
            await server.WaitRunTicks(3);
            await server.WaitAssertion(() =>
            {
                Assert.That(standing.IsDown(human));
                Assert.That(hands.IsHolding(human, item));
            });

            // Melee hit on someone drops everything.
            await server.WaitAssertion(() =>
            {
                var other = entMan.SpawnEntity("MobHuman", map.GridCoords);
                states.ForcedRoll = 0f;
                var ev = new MeleeHitEvent(new List<EntityUid> { other }, human, human, new DamageSpecifier(), null,
                    map.GridCoords);
                entMan.EventBus.RaiseLocalEvent(human, ev, true);
            });
            await server.WaitRunTicks(3);
            await server.WaitAssertion(() => Assert.That(hands.IsHolding(human, item), Is.False));
        }
        finally
        {
            states.ForcedRoll = null;
        }

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrawlShakeAt220()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var standing = entMan.System<StandingStateSystem>();
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(SetPain(entMan, human, 240), Is.EqualTo(3));
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(standing.IsDown(human));
                Assert.That(entMan.HasComponent<JitteringComponent>(human));
            });

            var attempt = new StandAttemptEvent();
            entMan.EventBus.RaiseLocalEvent(human, attempt);
            Assert.That(attempt.Cancelled);

            var standUp = new Content.Shared.Stunnable.StandUpAttemptEvent(true);
            entMan.EventBus.RaiseLocalEvent(human, ref standUp);
            Assert.That(standUp.Cancelled);

            Assert.That(entMan.GetComponent<Content.Shared.Stunnable.KnockedDownComponent>(human).AutoStand, Is.False);

            // Below the state: the crawl is over and the body may stand up again.
            Assert.That(SetPain(entMan, human, 150), Is.EqualTo(2));
            Assert.That(entMan.HasComponent<PainCrawlComponent>(human), Is.False);
            standUp = new Content.Shared.Stunnable.StandUpAttemptEvent(true);
            entMan.EventBus.RaiseLocalEvent(human, ref standUp);
            Assert.That(standUp.Cancelled, Is.False);
            if (entMan.TryGetComponent<Content.Shared.Stunnable.KnockedDownComponent>(human, out var knocked))
                Assert.That(knocked.AutoStand);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NothingWhenDeadOrIgnored()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var mobState = entMan.System<MobStateSystem>();

            var human = entMan.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(SetPain(entMan, human, 240), Is.EqualTo(3));
            mobState.ChangeMobState(human, MobState.Dead);
            Assert.That(SetPain(entMan, human, 250), Is.EqualTo(0));
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<PainStateComponent>(human), Is.False);
                Assert.That(entMan.HasComponent<PainCrawlComponent>(human), Is.False);
                Assert.That(entMan.HasComponent<SprintDisabledComponent>(human), Is.False);
            });

            // Pain immune: the pain itself is ignored.
            var immune = entMan.SpawnEntity("MobHuman", map.GridCoords);
            entMan.AddComponent<PainImmuneComponent>(immune);
            entMan.System<BodyPainSystem>().SetOrganPain(immune, 250);
            if (entMan.TryGetComponent<PainComponent>(immune, out var pain))
            {
                var states = entMan.System<PainStatesSystem>();
                states.Evaluate((immune, pain));
                Assert.That(states.GetState(immune), Is.EqualTo(0));
            }
        });

        await pair.CleanReturnAsync();
    }
}
