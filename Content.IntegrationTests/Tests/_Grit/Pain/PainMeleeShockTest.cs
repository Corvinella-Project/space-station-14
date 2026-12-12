// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.IntegrationTests.Pair;
using Content.Server._Grit.Pain;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared.Damage;
using Content.Shared.Jittering;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// The melee damage penalty of the pain states, the constant light shaking of the states 1 and 2 and the «лёгкий шок»
/// (50 general pain at once knocks the body down and stuns it for 7 s).
/// </summary>
[TestFixture]
[TestOf(typeof(PainStatesSystem))]
public sealed class PainMeleeShockTest
{
    private static byte SetPain(IEntityManager entMan, EntityUid body, FixedPoint2 pain)
    {
        entMan.System<BodyPainSystem>().SetOrganPain(body, pain);
        var comp = entMan.GetComponent<PainComponent>(body);
        Assert.That(comp.GeneralPain, Is.EqualTo(pain));
        var states = entMan.System<PainStatesSystem>();
        states.Evaluate((body, comp));
        return states.GetState(body);
    }

    /// <summary>
    /// A human without barotrauma: the test map is a vacuum and its damage would add pain by itself.
    /// </summary>
    private static EntityUid SpawnHuman(IEntityManager entMan, TestMapData map)
    {
        var human = entMan.SpawnEntity("MobHuman", map.GridCoords);
        entMan.RemoveComponent<BarotraumaComponent>(human);
        return human;
    }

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

            var gravity = pair.Server.EntMan.EnsureComponent<Content.Shared.Gravity.GravityComponent>(map.Grid);
            pair.Server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        return map;
    }

    [Test]
    public void MeleeMultiplierNumbers()
    {
        Assert.That(PainStateSystem.MeleeDamageMultiplier, Is.EqualTo(new[] { 1f, 0.9f, 0.7f, 0.5f }));
        Assert.That(PainStateSystem.LightShockThreshold, Is.EqualTo((FixedPoint2) 50));
        Assert.That(PainStateSystem.LightShockTime, Is.EqualTo(TimeSpan.FromSeconds(7)));
    }

    [Test]
    public async Task MeleeDamageWeakenedByState()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var painStates = entMan.System<PainStateSystem>();

        await server.WaitAssertion(() =>
        {
            var human = SpawnHuman(entMan, map);
            var other = SpawnHuman(entMan, map);

            // (pain, state, multiplier)
            var steps = new (int Pain, byte State, float Multiplier)[]
            {
                (0, 0, 1f), (90, 1, 0.9f), (170, 2, 0.7f), (240, 3, 0.5f), (150, 2, 0.7f), (60, 0, 1f),
            };

            foreach (var (pain, state, multiplier) in steps)
            {
                if (pain > 0)
                    Assert.That(SetPain(entMan, human, pain), Is.EqualTo(state), $"pain {pain}");
                else if (entMan.HasComponent<PainComponent>(human))
                    SetPain(entMan, human, 0);

                if (state == 0 && pain > 0)
                    SetPain(entMan, human, 60); // below every threshold

                Assert.That(painStates.GetMeleeDamageMultiplier(human), Is.EqualTo(multiplier).Within(0.0001f), $"pain {pain}");

                // The real hit event of a punch and of a weapon: base and bonus damage both weakened.
                foreach (var weapon in new[] { human, other })
                {
                    var damage = new DamageSpecifier();
                    damage.DamageDict["Blunt"] = 10;
                    var ev = new MeleeHitEvent(new List<EntityUid> { other }, human, weapon, damage, null, map.GridCoords);
                    ev.BonusDamage.DamageDict["Heat"] = 4;
                    entMan.EventBus.RaiseLocalEvent(weapon, ev, true);
                    var result = DamageSpecifier.ApplyModifierSets(damage + ev.BonusDamage, ev.ModifiersList);
                    Assert.That(result.DamageDict["Blunt"].Float(), Is.EqualTo(10f * multiplier).Within(0.05f), $"punch {pain}");
                    Assert.That(result.DamageDict["Heat"].Float(), Is.EqualTo(4f * multiplier).Within(0.05f), $"bonus {pain}");
                }

                // The direct damage of a martial arts combo.
                var combo = new DamageSpecifier();
                combo.DamageDict["Blunt"] = 20;
                Assert.That(painStates.ApplyMeleePenalty(human, combo).DamageDict["Blunt"].Float(),
                    Is.EqualTo(20f * multiplier).Within(0.05f));
            }

            // Somebody else's pain changes nothing for the hit of a healthy body.
            Assert.That(painStates.GetMeleeDamageMultiplier(other), Is.EqualTo(1f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ConstantLightShakeFromState1()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map);
            Assert.That(entMan.HasComponent<JitteringComponent>(human), Is.False);
            Assert.That(SetPain(entMan, human, 90), Is.EqualTo(1));
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            var jitter = entMan.GetComponent<JitteringComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(jitter.Amplitude, Is.EqualTo(PainStatesSystem.LightJitterAmplitude));
                Assert.That(jitter.Frequency, Is.EqualTo(PainStatesSystem.LightJitterFrequency));
                Assert.That(PainStatesSystem.LightJitterAmplitude, Is.LessThan(PainStatesSystem.JitterAmplitude));
            });
            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
        });

        // Kept up through the state 2 (longer than the shaking lasts without a refresh).
        await pair.RunSeconds(4);
        await server.WaitAssertion(() =>
        {
            var jitter = entMan.GetComponent<JitteringComponent>(human);
            Assert.That(jitter.Amplitude, Is.EqualTo(PainStatesSystem.LightJitterAmplitude));
            Assert.That(SetPain(entMan, human, 240), Is.EqualTo(3));
        });

        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            var jitter = entMan.GetComponent<JitteringComponent>(human);
            Assert.That(jitter.Amplitude, Is.EqualTo(PainStatesSystem.JitterAmplitude), "the state 3 keeps its strong shaking");
            Assert.That(SetPain(entMan, human, 170), Is.EqualTo(2));
        });

        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            var jitter = entMan.GetComponent<JitteringComponent>(human);
            Assert.That(jitter.Amplitude, Is.EqualTo(PainStatesSystem.LightJitterAmplitude), "back to the light shaking");
            Assert.That(SetPain(entMan, human, 60), Is.EqualTo(0));
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
            Assert.That(entMan.HasComponent<JitteringComponent>(human), Is.False, "the shaking ends with the state"));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightShockFrom50AtOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var standing = entMan.System<StandingStateSystem>();
        var status = entMan.System<StatusEffectsSystem>();
        var painSys = entMan.System<BodyPainSystem>();
        EntityUid weak = default;
        EntityUid twice = default;
        EntityUid strong = default;
        EntityUid dead = default;
        EntityUid immune = default;

        await server.WaitAssertion(() =>
        {
            weak = SpawnHuman(entMan, map);
            twice = SpawnHuman(entMan, map);
            strong = SpawnHuman(entMan, map);
            dead = SpawnHuman(entMan, map);
            immune = SpawnHuman(entMan, map);
            entMan.AddComponent<PainImmuneComponent>(immune);
            entMan.System<MobStateSystem>().ChangeMobState(dead, MobState.Dead);

            painSys.AddSlowFadingPain(weak, 49, 12f);
            painSys.AddSlowFadingPain(twice, 30, 12f);
            painSys.AddSlowFadingPain(twice, 30, 12f);
            painSys.AddSlowFadingPain(strong, 50, 12f);
            painSys.AddSlowFadingPain(dead, 80, 12f);
            painSys.AddSlowFadingPain(immune, 80, 12f);
            // The same through the plain fading pain of the traumas.
            Assert.That(entMan.GetComponent<PainComponent>(strong).GeneralPain.Float(), Is.GreaterThanOrEqualTo(50f));
        });

        // Applied on the next tick, not from inside the pain handling.
        await server.WaitAssertion(() => Assert.That(standing.IsDown(strong), Is.False, "not instantly inside the handler"));
        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(standing.IsDown(strong), "50 at once knocks down");
                Assert.That(entMan.HasComponent<StunnedComponent>(strong), "and stuns");
                Assert.That(standing.IsDown(weak), Is.False, "49 is not enough");
                Assert.That(entMan.HasComponent<StunnedComponent>(weak), Is.False);
                Assert.That(standing.IsDown(twice), Is.False, "two 30s are two separate light increases");
                Assert.That(entMan.HasComponent<StunnedComponent>(twice), Is.False);
                Assert.That(entMan.HasComponent<StunnedComponent>(dead), Is.False, "the dead feel nothing");
                Assert.That(standing.IsDown(immune), Is.False, "pain immune");
                Assert.That(entMan.HasComponent<StunnedComponent>(immune), Is.False);
            });

            Assert.That(status.TryGetTime(strong, SharedStunSystem.StunId, out var stun));
            Assert.That(stun.EndEffectTime!.Value - timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(7)).Within(TimeSpan.FromSeconds(0.5)));
        });

        // Seven seconds later the body can get up again.
        await pair.RunSeconds(8);
        await server.WaitAssertion(() =>
            Assert.That(entMan.HasComponent<StunnedComponent>(strong), Is.False, "the stun lasted 7 s"));

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// The constant pain of the organs and traumas is set as a level, it is not a blow.
    /// </summary>
    [Test]
    public async Task LevelPainIsNoShock()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await CreateFloorMap(pair);
        var entMan = server.EntMan;
        var standing = entMan.System<StandingStateSystem>();
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = SpawnHuman(entMan, map);
            Assert.That(SetPain(entMan, human, 100), Is.EqualTo(1));
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(standing.IsDown(human), Is.False);
            Assert.That(entMan.HasComponent<StunnedComponent>(human), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}
