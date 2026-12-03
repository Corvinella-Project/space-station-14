// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Inventory;
using Robust.Client.Input;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// F is shared by «Блок» and smart-equip-to-back. Pressed through the real client input manager:
/// in combat mode it blocks and does not equip; outside combat mode it equips and does not block.
/// </summary>
public sealed class CombatBlockKeyTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task PressF(bool down)
    {
        await Client.WaitPost(() =>
        {
            var args = new KeyEventArgs(Keyboard.Key.F, false, false, false, false, false, 0);
            if (down)
                InputManager.KeyDown(args);
            else
                InputManager.KeyUp(args);
        });
        await RunTicks(15);
    }

    private EntityUid? SuitStorage()
    {
        SEntMan.System<InventorySystem>().TryGetSlotEntity(SPlayer, "suitstorage", out var item);
        return item;
    }

    [Test]
    public async Task FBlocksOnlyInCombatMode()
    {
        var inventory = SEntMan.System<InventorySystem>();
        var block = SEntMan.System<CombatBlockSystem>();
        var combat = SEntMan.System<SharedCombatModeSystem>();
        EntityUid crowbar = default;

        await Server.WaitPost(() =>
        {
            var coords = SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates;
            var vest = SEntMan.SpawnEntity("ClothingOuterVestWeb", coords);
            crowbar = SEntMan.SpawnEntity("Crowbar", coords);
            Assert.That(inventory.TryEquip(SPlayer, vest, "outerClothing", silent: true, force: true), Is.True);
            Assert.That(inventory.TryEquip(SPlayer, crowbar, "suitstorage", silent: true, force: true), Is.True);
            combat.SetInCombatMode(SPlayer, true);
        });
        await RunTicks(10);

        // Combat mode: F = block, the crowbar stays in suit storage.
        await PressF(true);
        await Server.WaitAssertion(() =>
        {
            Assert.That(block.IsBlocking(SPlayer), Is.True, "F in combat mode did not block");
            Assert.That(SuitStorage(), Is.EqualTo(crowbar), "F in combat mode also ran smart-equip");
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.Null);
        });
        await PressF(false);
        await Server.WaitAssertion(() => Assert.That(block.IsBlocking(SPlayer), Is.False, "releasing F did not lower the guard"));

        // Out of combat mode: F = smart-equip as before, no block.
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, false));
        await RunTicks(10);
        await PressF(true);
        await RunTicks(60);
        await Server.WaitAssertion(() =>
        {
            Assert.That(block.IsBlocking(SPlayer), Is.False, "F outside combat mode blocked");
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(crowbar), "F outside combat mode no longer smart-equips");
            Assert.That(SuitStorage(), Is.Null);
        });
        await PressF(false);

        // Toggling combat mode off mid-block drops the guard.
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, true));
        await RunTicks(10);
        await Server.WaitPost(() => Assert.That(block.TryStartBlock(SPlayer), Is.True));
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, false));
        await RunTicks(3);
        await Server.WaitAssertion(() => Assert.That(block.IsBlocking(SPlayer), Is.False, "guard stayed up out of combat mode"));
    }

    private async Task ShiftClick()
    {
        await Client.WaitPost(() =>
        {
            InputManager.KeyDown(new KeyEventArgs(Keyboard.Key.Shift, false, false, false, true, false, 0));
            InputManager.KeyDown(new KeyEventArgs(Keyboard.Key.MouseLeft, false, false, false, true, false, 0));
        });
        await RunTicks(5);
        await Client.WaitPost(() =>
        {
            InputManager.KeyUp(new KeyEventArgs(Keyboard.Key.MouseLeft, false, false, false, true, false, 0));
            InputManager.KeyUp(new KeyEventArgs(Keyboard.Key.Shift, false, false, false, false, false, 0));
        });
        await RunTicks(5);
    }

    /// <summary>Shift+LMB kicks in combat mode only; outside it the click is left to examine.</summary>
    [Test]
    public async Task ShiftClickKicksOnlyInCombatMode()
    {
        var combat = SEntMan.System<SharedCombatModeSystem>();

        // Out of combat mode: no kick.
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, false));
        await RunTicks(10);
        await ShiftClick();
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<CombatKickComponent>(SPlayer).NextKick, Is.EqualTo(TimeSpan.Zero), "Shift+LMB kicked outside combat mode"));

        // Combat mode: Shift+LMB starts a kick.
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, true));
        await RunTicks(10);
        await ShiftClick();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<CombatKickComponent>(SPlayer).NextKick, Is.GreaterThan(TimeSpan.Zero), "Shift+LMB in combat mode did not kick");
        });
    }
}
