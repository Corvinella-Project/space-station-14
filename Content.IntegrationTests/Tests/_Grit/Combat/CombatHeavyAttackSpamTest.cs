// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Robust.Shared.Maths;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Weapons.Melee;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

#nullable enable

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Spam-clicking «Тяжёлая атака» (Shift+RMB) through the real client input manager must land a single hit.
/// </summary>
public sealed class CombatHeavyAttackSpamTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task Key(Keyboard.Key key, bool down, bool shift)
    {
        await Client.WaitPost(() =>
        {
            var args = new KeyEventArgs(key, false, false, false, shift, false, 0);
            if (down)
                InputManager.KeyDown(args);
            else
                InputManager.KeyUp(args);
        });
    }

    private float Blunt(EntityUid uid)
    {
        // Brute only: the vacuum-free test map still may tick tiny other damage.
        return SEntMan.GetComponent<DamageableComponent>(uid).DamagePerGroup.TryGetValue("Brute", out var v) ? v.Float() : 0f;
    }

    [Test]
    public async Task SpammedHeavyAttackHitsOnce()
    {
        await Spam(null);
    }

    /// <summary>A fast weapon (attack interval 0.5 s, shorter than its 0.6 s heavy wind-up).</summary>
    [Test]
    public async Task SpammedHeavyAttackWithFastWeaponHitsOnce()
    {
        await Spam("ThrowingKnife");
    }

    private async Task Spam(string? weaponProto)
    {
        EntityUid target = default;
        await Server.WaitPost(() =>
        {
            target = SEntMan.SpawnEntity("MobHuman", SEntMan.GetCoordinates(TargetCoords));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            if (weaponProto != null)
            {
                var weapon = SEntMan.SpawnEntity(weaponProto, SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
                Assert.That(HandSys.TryPickupAnyHand(SPlayer, weapon, checkActionBlocker: false), Is.True);
            }

            SCombatMode.SetInCombatMode(SPlayer, true);
            Transform.SetLocalRotation(SPlayer, new System.Numerics.Vector2(1f, 0f).ToWorldAngle());
        });
        await RunTicks(10);

        var hits = new List<(int Click, float Total)>();
        var last = 0f;
        var starts = 0;
        // ~2.4 s of frantic clicking (the first heavy attack lands at 0.6 s, the next may start only 2 s later), with sloppy key order (Shift released before / after the button).
        for (var i = 0; i < 24; i++)
        {
            var sloppy = i % 3 == 1;
            await Key(Keyboard.Key.Shift, true, true);
            await Key(Keyboard.Key.MouseRight, true, true);
            await RunTicks(1);
            if (sloppy)
            {
                await Key(Keyboard.Key.Shift, false, false);
                await Key(Keyboard.Key.MouseRight, false, false);
            }
            else
            {
                await Key(Keyboard.Key.MouseRight, false, true);
                await Key(Keyboard.Key.Shift, false, false);
            }
            await RunTicks(2);

            await Server.WaitPost(() =>
            {
                var total = Blunt(target);
                if (total > last + 0.01f)
                    hits.Add((i, total - last));
                last = total;
                if (SEntMan.System<CombatWindupSystem>().TryGetPendingWindup(SPlayer, out _, out var pending) && pending.PendingKind == MeleeWindupKind.Power)
                    starts++;
            });
        }

        await RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
        {
            var total = Blunt(target);
            if (total > last + 0.01f)
                hits.Add((99, total - last));

            TestContext.Out.WriteLine($"hits: {string.Join(", ", hits.Select(h => $"click {h.Click}: {h.Total:0.0}"))}; pending samples {starts}");
            Assert.That(hits, Has.Count.EqualTo(1), "spammed heavy attack landed more than once within its cooldown");
        });
    }
}
