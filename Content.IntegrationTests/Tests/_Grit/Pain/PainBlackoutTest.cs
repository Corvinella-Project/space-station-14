// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Server._Grit.Pain;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared.Actions.Components;
using Content.Shared.Bed.Sleep;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusEffectNew;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// Corvinella pain blackouts: a general pain reflex may knock the body out (Agony 20 % / 10 s, PainShock 40 % / 20 s,
/// PainShockAndAgony 70 % / 50 s). Forced sleep for that time; the «Проснуться» action is on cooldown until it ends
/// and wakes the body when pressed after that.
/// </summary>
[TestFixture]
[TestOf(typeof(PainEffectsSystem))]
public sealed class PainBlackoutTest
{
    [Test]
    public async Task DefaultChancesAndDurations()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            var pain = entMan.EnsureComponent<PainComponent>(human);
            Assert.Multiple(() =>
            {
                Assert.That(pain.Blackouts[PainThresholdTypes.Agony].Chance, Is.EqualTo(0.20f));
                Assert.That(pain.Blackouts[PainThresholdTypes.Agony].Duration, Is.EqualTo(TimeSpan.FromSeconds(10)));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShock].Chance, Is.EqualTo(0.40f));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShock].Duration, Is.EqualTo(TimeSpan.FromSeconds(20)));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShockAndAgony].Chance, Is.EqualTo(0.70f));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShockAndAgony].Duration, Is.EqualTo(TimeSpan.FromSeconds(50)));
                Assert.That(pain.Blackouts.ContainsKey(PainThresholdTypes.PainFlinch), Is.False, "a flinch must not knock out");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlackoutSleepsUntilTheWakeActionIsPressed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var effects = entMan.System<PainEffectsSystem>();
        var sleeping = entMan.System<SleepingSystem>();
        var status = entMan.System<StatusEffectsSystem>();

        EntityUid human = default;
        TimeSpan start = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            // The test map is a vacuum: its damage would wake the body as soon as the forced part ends.
            entMan.RemoveComponent<BarotraumaComponent>(human);
            var pain = entMan.EnsureComponent<PainComponent>(human);
            start = timing.CurTime;
            Assert.That(effects.TryBlackout((human, pain), PainThresholdTypes.Agony, force: true), Is.True, "blackout");
            Assert.That(entMan.HasComponent<SleepingComponent>(human), Is.True, "not asleep");
            Assert.That(status.HasEffectComp<ForcedSleepingStatusEffectComponent>(human), Is.True, "not forced");

            var wake = entMan.GetComponent<SleepingComponent>(human).WakeAction;
            Assert.That(wake, Is.Not.Null, "no wake action");
            var cooldown = entMan.GetComponent<ActionComponent>(wake!.Value).Cooldown;
            Assert.That(cooldown, Is.Not.Null, "wake action has no cooldown");
            Assert.That((cooldown!.Value.End - start).TotalSeconds, Is.EqualTo(10).Within(0.1), "wake cooldown is not the blackout time");

            // A second roll while knocked out does nothing.
            Assert.That(effects.TryBlackout((human, pain), PainThresholdTypes.PainShockAndAgony, force: true), Is.False);
            // Pressing «Проснуться» during the forced part fails.
            Assert.That(sleeping.TryWakeWithCooldown(human), Is.False, "woke during the forced sleep");
        });

        await server.WaitRunTicks((int) Math.Ceiling(11 / timing.TickPeriod.TotalSeconds));

        await server.WaitAssertion(() =>
        {
            Assert.That(status.HasEffectComp<ForcedSleepingStatusEffectComponent>(human), Is.False, "forced sleep did not end");
            Assert.That(entMan.HasComponent<SleepingComponent>(human), Is.True, "woke up by itself");
            Assert.That(sleeping.TryWakeWithCooldown(human), Is.True, "could not wake after the blackout");
            Assert.That(entMan.HasComponent<SleepingComponent>(human), Is.False);
            Assert.That(entMan.GetComponent<PainComponent>(human).BlackoutCount, Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }
    #region Blackout bonus of a big single pain increase

    [Test]
    public void BonusFormula()
    {
        var steps = new (float Spike, float Bonus)[]
        {
            (0f, 0f), (19f, 0f), (19.9f, 0f), (20f, 0.05f), (29f, 0.05f), (29.9f, 0.05f), (30f, 0.10f), (39f, 0.10f),
            (40f, 0.15f), (49f, 0.15f), (50f, 0.20f), (100f, 0.45f),
        };

        foreach (var (spike, bonus) in steps)
        {
            Assert.That(PainStateSystem.BlackoutBonus(FixedPoint2.New(spike)), Is.EqualTo(bonus).Within(0.0001f), $"spike {spike}");
        }

        var levels = new (float Pain, PainThresholdTypes Level)[]
        {
            (0f, PainThresholdTypes.None), (50f, PainThresholdTypes.None), (79f, PainThresholdTypes.None),
            (80f, PainThresholdTypes.Agony), (159f, PainThresholdTypes.Agony), (160f, PainThresholdTypes.PainShock),
            (219f, PainThresholdTypes.PainShock), (220f, PainThresholdTypes.PainShockAndAgony),
            (300f, PainThresholdTypes.PainShockAndAgony),
        };

        foreach (var (pain, level) in levels)
        {
            Assert.That(PainEffectsSystem.BlackoutLevelOf(FixedPoint2.New(pain)), Is.EqualTo(level), $"pain {pain}");
        }
    }

    /// <summary>
    /// Spawns a body with the given constant general pain, adds a fading pain of <paramref name="spike"/> in one go and
    /// reports if the body blacked out for the forced roll value.
    /// </summary>
    private static async Task<(bool BlackedOut, int Rolls)> SpikeRoll(float basePain, float spike, float forcedRoll, MobState? state = null)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var effects = entMan.System<PainEffectsSystem>();
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            // The test map is a vacuum.
            entMan.RemoveComponent<BarotraumaComponent>(human);
            if (basePain > 0)
                entMan.System<BodyPainSystem>().SetOrganPain(human, basePain);
            if (state != null)
                entMan.System<MobStateSystem>().ChangeMobState(human, state.Value);
            effects.ForcedRoll = forcedRoll;
            entMan.System<BodyPainSystem>().AddSlowFadingPain(human, spike, 12f);
        });

        try
        {
            await pair.RunSeconds(1.5f);
            var rolls = 0;
            var blackedOut = false;
            await server.WaitAssertion(() =>
            {
                var pain = entMan.GetComponent<PainComponent>(human);
                rolls = pain.BlackoutRolls;
                blackedOut = pain.BlackoutCount > 0 && entMan.HasComponent<SleepingComponent>(human);
            });
            return (blackedOut, rolls);
        }
        finally
        {
            effects.ForcedRoll = null;
            await pair.CleanReturnAsync();
        }
    }

    [Test]
    public async Task SpikeBelow20RollsNothing()
    {
        var (blackedOut, rolls) = await SpikeRoll(100, 19, 0f);
        Assert.That(rolls, Is.EqualTo(0), "19 is no extra roll");
        Assert.That(blackedOut, Is.False);
    }

    [Test]
    public async Task SpikeBelow80PainRollsNothing()
    {
        // 40 + 30 = 70 general pain: no blackout level yet.
        var (blackedOut, rolls) = await SpikeRoll(40, 30, 0f);
        Assert.That(rolls, Is.EqualTo(0));
        Assert.That(blackedOut, Is.False);
    }

    [Test]
    public async Task SpikeBonusOnTheCurrentLevel()
    {
        // Agony (130 pain, base 20 %): +5 % at 20, +10 % at 30.
        var rollsAndResults = new (float Base, float Spike, float Roll, bool Expected)[]
        {
            (100, 20, 0.24f, true),
            (100, 20, 0.26f, false),
            (100, 30, 0.29f, true),
            (100, 30, 0.31f, false),
            // PainShock (170 pain, base 40 %) +10 %.
            (140, 30, 0.49f, true),
            (140, 30, 0.51f, false),
            // PainShockAndAgony (270 pain, base 70 %) +10 %.
            (240, 30, 0.79f, true),
            (240, 30, 0.81f, false),
        };

        foreach (var (basePain, spike, roll, expected) in rollsAndResults)
        {
            var (blackedOut, rolls) = await SpikeRoll(basePain, spike, roll);
            Assert.That(rolls, Is.EqualTo(1), $"{basePain} + {spike}, roll {roll}: exactly one roll");
            Assert.That(blackedOut, Is.EqualTo(expected), $"{basePain} + {spike}, roll {roll}");
        }
    }

    [Test]
    public async Task SpikeBlackoutNotForDead()
    {
        var (blackedOut, rolls) = await SpikeRoll(100, 40, 0f, MobState.Dead);
        Assert.That(rolls, Is.EqualTo(0));
        Assert.That(blackedOut, Is.False);
    }

    [Test]
    public async Task TotalChanceIsCappedAt100Percent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var effects = entMan.System<PainEffectsSystem>();

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.RemoveComponent<BarotraumaComponent>(human);
            var pain = entMan.EnsureComponent<PainComponent>(human);
            effects.ForcedRoll = 0.9999f;
            try
            {
                Assert.That(effects.TryBlackout((human, pain), PainThresholdTypes.PainShockAndAgony), Is.False, "70 % does not pass 0.9999");
                Assert.That(effects.TryBlackout((human, pain), PainThresholdTypes.PainShockAndAgony, bonus: 0.35f), Is.True,
                    "70 % + 35 % is capped at 100 %");
            }
            finally
            {
                effects.ForcedRoll = null;
            }
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// The pain increase that also fires a reflex: the reflex roll takes the bonus and the increase is rolled only once.
    /// </summary>
    [Test]
    public async Task ReflexRollTakesTheBonusAndRollsOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var effects = entMan.System<PainEffectsSystem>();
        EntityUid human = default;

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.RemoveComponent<BarotraumaComponent>(human);
            entMan.System<BodyPainSystem>().SetOrganPain(human, 100);
            effects.ForcedRoll = 0.25f; // above the base 20 %, below 20 % + 10 %
            entMan.System<BodyPainSystem>().AddSlowFadingPain(human, 30, 12f);
            Assert.That(entMan.GetComponent<PainComponent>(human).SpikeBonus, Is.EqualTo(0.10f).Within(0.0001f));

            Assert.That(entMan.System<ConsciousnessSystem>().TryGetNerveSystem(human, out var nerve));
            var ev = new PainThresholdEffected(nerve!.Value, PainThresholdTypes.Agony, 85);
            entMan.EventBus.RaiseLocalEvent(human, ref ev);

            var pain = entMan.GetComponent<PainComponent>(human);
            Assert.That(pain.SpikeBonus, Is.EqualTo(0f), "the reflex took the bonus");
            Assert.That(pain.BlackoutRolls, Is.EqualTo(1));
            Assert.That(pain.BlackoutCount, Is.EqualTo(1), "the bonus is added to the crossing roll");
        });

        try
        {
            await pair.RunSeconds(1.5f);
            await server.WaitAssertion(() =>
                Assert.That(entMan.GetComponent<PainComponent>(human).BlackoutRolls, Is.EqualTo(1), "no second roll for the same increase"));
        }
        finally
        {
            effects.ForcedRoll = null;
        }

        await pair.CleanReturnAsync();
    }

    #endregion
    #region Coma at the maximal pain

    [Test]
    public async Task ComaAtMaximalPain()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var states = entMan.System<PainStatesSystem>();
        var painSys = entMan.System<BodyPainSystem>();
        var sleeping = entMan.System<SleepingSystem>();
        var status = entMan.System<StatusEffectsSystem>();
        EntityUid human = default;
        EntityUid immune = default;
        EntityUid dead = default;

        void SetPain(EntityUid body, float pain)
        {
            painSys.SetOrganPain(body, pain);
            var comp = entMan.GetComponent<PainComponent>(body);
            states.Evaluate((body, comp));
        }

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            immune = entMan.Spawn("MobHuman", map.MapCoords);
            dead = entMan.Spawn("MobHuman", map.MapCoords);
            foreach (var body in new[] { human, immune, dead })
                entMan.RemoveComponent<BarotraumaComponent>(body);
            entMan.AddComponent<PainImmuneComponent>(immune);
            entMan.System<MobStateSystem>().ChangeMobState(dead, MobState.Dead);

            SetPain(human, 299);
            Assert.That(entMan.GetComponent<PainComponent>(human).GeneralPain, Is.EqualTo((FixedPoint2) 299));
            Assert.That(entMan.HasComponent<SleepingComponent>(human), Is.False, "299 is no coma");
            Assert.That(entMan.GetComponent<PainComponent>(human).ComaCount, Is.EqualTo(0));

            SetPain(human, 300);
            Assert.That(entMan.GetComponent<PainComponent>(human).GeneralPain, Is.EqualTo((FixedPoint2) 300));
            Assert.That(entMan.HasComponent<SleepingComponent>(human), "300 puts the body into a coma");
            Assert.That(status.HasEffectComp<ForcedSleepingStatusEffectComponent>(human));
            Assert.That(status.TryGetTime(human, SleepingSystem.StatusEffectForcedSleeping, out var time));
            Assert.That((time.EndEffectTime!.Value - timing.CurTime).TotalSeconds, Is.EqualTo(300).Within(1));
            Assert.That(sleeping.TryWakeWithCooldown(human), Is.False, "can't wake up in a coma");

            // Once: still at 300, or dipping and coming back during the coma, changes nothing.
            states.Evaluate((human, entMan.GetComponent<PainComponent>(human)));
            SetPain(human, 290);
            SetPain(human, 300);
            Assert.That(entMan.GetComponent<PainComponent>(human).ComaCount, Is.EqualTo(1));

            SetPain(immune, 300);
            SetPain(dead, 300);
            Assert.That(entMan.HasComponent<SleepingComponent>(immune), Is.False, "pain immune");
            Assert.That(entMan.HasComponent<SleepingComponent>(dead), Is.False, "dead");
        });

        // The coma is over (the time is simulated): the pain at 300 stays latched, but reaching it again starts a new coma.
        await server.WaitAssertion(() =>
        {
            var pain = entMan.GetComponent<PainComponent>(human);
            pain.ComaEnd = TimeSpan.Zero;
            status.TryRemoveStatusEffect(human, SleepingSystem.StatusEffectForcedSleeping);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            var pain = entMan.GetComponent<PainComponent>(human);
            Assert.That(status.HasEffectComp<ForcedSleepingStatusEffectComponent>(human), Is.False, "the coma is over");
            states.Evaluate((human, pain));
            Assert.That(pain.ComaCount, Is.EqualTo(1), "still at 300: no new coma without reaching it again");

            SetPain(human, 250);
            SetPain(human, 300);
            Assert.That(pain.ComaCount, Is.EqualTo(2), "reached again: a new coma");
            Assert.That(entMan.HasComponent<SleepingComponent>(human));
        });

        await pair.CleanReturnAsync();
    }

    #endregion
}
