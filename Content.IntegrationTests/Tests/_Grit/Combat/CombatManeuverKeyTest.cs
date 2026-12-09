// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Weapons.Melee;
using Robust.Client.Input;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Shift+Space («Уворот») and Shift+RMB («Тяжёлая атака») through the real client input manager:
/// they act only in combat mode; outside it the keys keep their old meaning.
/// </summary>
public sealed class CombatManeuverKeyTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task Press(Keyboard.Key key, bool down, bool shift = true)
    {
        await Client.WaitPost(() =>
        {
            var args = new KeyEventArgs(key, false, false, false, shift, false, 0);
            if (down)
                InputManager.KeyDown(args);
            else
                InputManager.KeyUp(args);
        });
        await RunTicks(2);
    }

    private async Task Combo(Keyboard.Key key)
    {
        await Press(Keyboard.Key.Shift, true);
        await Press(key, true);
        await Press(key, false);
        await Press(Keyboard.Key.Shift, false, false);
    }

    [Test]
    public async Task ManeuverKeysOnlyInCombatMode()
    {
        var combat = SEntMan.System<SharedCombatModeSystem>();
        var melee = SEntMan.System<SharedMeleeWeaponSystem>();
        var timing = Server.Timing;

        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, true));
        await RunTicks(10);

        await Combo(Keyboard.Key.Space);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<CombatDodgeComponent>(SPlayer).DodgeStart, Is.GreaterThan(TimeSpan.Zero), "Shift+Space in combat mode did not dodge"));

        await Press(Keyboard.Key.Shift, true);
        await Press(Keyboard.Key.MouseRight, true);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.Power), "Shift+RMB in combat mode is not a heavy attack"));
        await Press(Keyboard.Key.MouseRight, false);
        await Press(Keyboard.Key.Shift, false, false);
        await RunSeconds(2f);

        // Outside combat mode: nothing of ours.
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, false));
        await RunTicks(10);
        var before = TimeSpan.Zero;
        await Server.WaitPost(() => before = SEntMan.GetComponent<CombatDodgeComponent>(SPlayer).DodgeStart);
        // (Shift+RMB is not pressed here: outside combat mode it falls through to the old right click, which opens
        // the context menu - that needs a real screen and errors in a headless client.)
        await Combo(Keyboard.Key.Space);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<CombatDodgeComponent>(SPlayer).DodgeStart, Is.EqualTo(before), "Shift+Space outside combat mode dodged"));
    }
}
