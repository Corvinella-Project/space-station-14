// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Client.Input;
using Robust.Shared.GameObjects;

#nullable enable

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A crusher with a main upgrade fires on RMB (Gun.UseKey == false), so plain RMB no longer starts its wide attack.
/// Plain RMB itself can't be driven here (the headless client's mouse is off the map), so this checks the premise
/// (which crusher has an RMB gun) and that Shift+RMB («Тяжёлая атака») still works on an upgraded crusher.
/// </summary>
public sealed class CrusherRmbFireTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private EntityUid _weapon;

    private async Task Key(Keyboard.Key key, bool down, bool shift = false)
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

    private async Task Equip(bool upgrade)
    {
        await Server.WaitPost(() =>
        {
            var coords = SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates;
            _weapon = SEntMan.SpawnEntity("WeaponCrusher", coords);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, _weapon, checkActionBlocker: false), Is.True, "pickup");

            if (upgrade)
            {
                var up = SEntMan.SpawnEntity("CrusherUpgradeMainMarker", coords);
                Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(_weapon, "upgrade_slot_main", up, null), Is.True, "upgrade insert");
            }

            Assert.That(SEntMan.System<SharedWieldableSystem>().TryWield(_weapon, SEntMan.GetComponent<WieldableComponent>(_weapon), SPlayer), Is.True, "wield");
        });
        await RunTicks(10);
        // Pickup / wield put the weapon on a short cooldown; combat mode after it, then let it run out.
        await Server.WaitPost(() => SCombatMode.SetInCombatMode(SPlayer, true));
        await RunSeconds(2.5f);
    }

    [Test]
    public async Task PlainCrusherHasNoGun()
    {
        await Equip(false);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.HasComponent<GunComponent>(_weapon), Is.False, "a crusher without an upgrade has a gun"));
    }

    [Test]
    public async Task UpgradedCrusherHasRmbGun()
    {
        await Equip(true);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.TryGetComponent<GunComponent>(_weapon, out var gun), Is.True, "the upgrade adds no gun");
            Assert.That(gun!.UseKey, Is.False, "the upgraded crusher does not fire on RMB");
        });
    }

    [Test]
    public async Task UpgradedCrusherPowerAttackOnShiftRmb()
    {
        await Equip(true);
        await Key(Keyboard.Key.Shift, true, true);
        await Key(Keyboard.Key.MouseRight, true, true);
        await RunTicks(3);

        var kind = MeleeWindupKind.None;
        await Server.WaitPost(() =>
        {
            if (SEntMan.System<CombatWindupSystem>().TryGetPendingWindup(SPlayer, out _, out var pending))
                kind = pending.PendingKind;
        });
        await Key(Keyboard.Key.MouseRight, false, true);
        await Key(Keyboard.Key.Shift, false);

        Assert.That(kind, Is.EqualTo(MeleeWindupKind.Power), "Shift+RMB on an upgraded crusher is not the power attack");
    }
}
