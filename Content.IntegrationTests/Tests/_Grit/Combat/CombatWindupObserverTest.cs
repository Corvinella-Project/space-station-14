// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Client.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.CombatMode;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Someone else's wind-up must be seen from its very start: the client gets it a round trip after the server
/// started it while its own clock runs ahead of the server, so it used to show up half-way through or nearly done.
/// </summary>
public sealed class CombatWindupObserverTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task ObserverSeesWindupFromItsStart()
    {
        var cTiming = Client.ResolveDependency<IGameTiming>();
        var visuals = CEntMan.System<CombatVisualsSystem>();
        EntityUid attacker = default;

        await Server.WaitPost(() =>
        {
            attacker = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new System.Numerics.Vector2(1f, 0f)));
            SEntMan.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);
            var windup = SEntMan.GetComponent<MeleeWindupComponent>(attacker);
            windup.LightWindup = TimeSpan.FromSeconds(0.4);
            SEntMan.Dirty(attacker, windup);
        });
        await RunTicks(10);

        var nAttacker = SEntMan.GetNetEntity(attacker);
        await Server.WaitPost(() =>
        {
            var melee = SEntMan.GetComponent<MeleeWeaponComponent>(attacker);
            melee.NextAttack = TimeSpan.Zero;
            Assert.That(SEntMan.System<SharedMeleeWeaponSystem>().AttemptLightAttack(attacker, attacker, melee, SPlayer), Is.True);
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(attacker).PendingKind, Is.EqualTo(MeleeWindupKind.Light));
        });

        // The first client tick that has it.
        float? firstShown = null;
        float naive = 0f;
        for (var i = 0; i < 30 && firstShown == null; i++)
        {
            await RunTicks(1);
            await Client.WaitPost(() =>
            {
                var cAttacker = CEntMan.GetEntity(nAttacker);
                if (!CEntMan.TryGetComponent<MeleeWindupComponent>(cAttacker, out var windup) || windup.PendingKind == MeleeWindupKind.None)
                    return;

                var now = cTiming.CurTime;
                firstShown = visuals.GetShownProgress(cAttacker, windup, now);
                naive = (float) ((now - windup.WindupStart).TotalSeconds / (windup.WindupEnd - windup.WindupStart).TotalSeconds);
            });
        }

        Assert.That(firstShown, Is.Not.Null, "the observer never got the wind-up");
        TestContext.Out.WriteLine($"observer: shown {firstShown:0.00}, server-time progress {naive:0.00} when first seen");
        Assert.That(firstShown, Is.LessThanOrEqualTo(0.1f), "the observer sees the wind-up from the middle");

        // It still fills up while the wind-up is pending, and the hit lands on the server as before.
        float last = 0f;
        for (var i = 0; i < 40; i++)
        {
            await RunTicks(1);
            var pending = false;
            await Client.WaitPost(() =>
            {
                var cAttacker = CEntMan.GetEntity(nAttacker);
                if (!CEntMan.TryGetComponent<MeleeWindupComponent>(cAttacker, out var windup) || windup.PendingKind == MeleeWindupKind.None)
                    return;

                pending = true;
                var shown = visuals.GetShownProgress(cAttacker, windup, cTiming.CurTime);
                Assert.That(shown, Is.GreaterThanOrEqualTo(last));
                last = shown;
            });

            if (!pending)
                break;
        }

        Assert.That(last, Is.GreaterThan(0.5f), "the shown wind-up never progressed");
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(attacker).PendingKind, Is.EqualTo(MeleeWindupKind.None), "the swing did not resolve on the server"));
    }
}
