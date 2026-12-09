// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat.Components;
using Content.Shared._Grit.Combat;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A punch and a shove start from a click anywhere, like the kick and the heavy attack: they go towards the click
/// and land on whoever is in reach in that direction.
/// </summary>
public sealed class CombatClickAnywhereTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task FarClickPunchesAndShovesInReach()
    {
        EntityUid target = default;
        await Server.WaitPost(() =>
        {
            for (var x = -6; x <= 6; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
                }
            }

            target = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(1f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
        });
        await RunTicks(10);

        // The client lets a wound-up punch through whatever the click distance.
        await Client.WaitAssertion(() =>
        {
            var ev = new CombatLightAttackClickEvent(CPlayer, CPlayer);
            CEntMan.EventBus.RaiseEvent(EventSource.Local, ref ev);
            Assert.That(ev.Unlimited, Is.True, "a far click is still range-limited");
        });

        // Click 5 tiles away, on nobody, in the target's direction.
        var far = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(5f, 0f)));
        var player = SEntMan.GetNetEntity(SPlayer);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new LightAttackEvent(null, player, far)));
        await RunTicks(3);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.Light), "a far click did not start a punch"));
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.GreaterThan(0f), "the far-click punch missed the mob in reach"));

        await RunSeconds(1.5f);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new DisarmAttackEvent(null, far)));
        await RunTicks(3);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.Shove), "a far click did not start a shove"));
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            var stamina = SEntMan.TryGetComponent<StaminaComponent>(target, out var s) ? s.StaminaDamage : 0f;
            Assert.That(stamina, Is.GreaterThan(0f), "the far-click shove missed the mob in reach");
        });
    }
}
