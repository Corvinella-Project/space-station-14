// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server._Grit.Pain;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared.Actions.Components;
using Content.Shared.Bed.Sleep;
using Content.Shared.StatusEffectNew;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// Corvinella pain blackouts: a general pain reflex may knock the body out (Agony 15 % / 10 s, PainShock 30 % / 20 s,
/// PainShockAndAgony 60 % / 50 s). Forced sleep for that time; the «Проснуться» action is on cooldown until it ends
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
                Assert.That(pain.Blackouts[PainThresholdTypes.Agony].Chance, Is.EqualTo(0.15f));
                Assert.That(pain.Blackouts[PainThresholdTypes.Agony].Duration, Is.EqualTo(TimeSpan.FromSeconds(10)));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShock].Chance, Is.EqualTo(0.30f));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShock].Duration, Is.EqualTo(TimeSpan.FromSeconds(20)));
                Assert.That(pain.Blackouts[PainThresholdTypes.PainShockAndAgony].Chance, Is.EqualTo(0.60f));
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
}
