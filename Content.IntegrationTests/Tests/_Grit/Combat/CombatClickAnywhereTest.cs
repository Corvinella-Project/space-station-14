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
/// A punch and a shove start from a click anywhere, like the kick and the heavy attack: they go towards the click.
/// A shove (like a kick) lands on the nearest single mob in a narrow cone in that direction; a punch picks nobody.
/// </summary>
public sealed class CombatClickAnywhereTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task FarClickPunchWhiffsAndShoveHitsInReach()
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
        // A punch hits only what was aimed at: a click on nobody whiffs, whoever stands in that direction.
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.EqualTo(0f), "the far-click punch picked a mob nobody aimed at"));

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

    /// <summary>A shove with nothing under the cursor takes the single nearest mob in the narrow cone, not the one behind it, not one aside.</summary>
    [Test]
    public async Task ShoveWithoutTargetPicksOneMobInTheNarrowCone()
    {
        EntityUid near = default, farther = default, aside = default;
        await Server.WaitPost(() =>
        {
            for (var x = -6; x <= 6; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
                }
            }

            var coords = SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates;
            near = SEntMan.SpawnEntity("MobHuman", coords.Offset(new Vector2(0.9f, 0.25f)));     // ~15 degrees off the aim, closest
            farther = SEntMan.SpawnEntity("MobHuman", coords.Offset(new Vector2(1.3f, -0.35f))); // ~-15 degrees, a bit farther
            aside = SEntMan.SpawnEntity("MobHuman", coords.Offset(new Vector2(0f, 1.1f)));       // 90 degrees off: outside of the cone
            foreach (var mob in new[] { near, farther, aside, SPlayer })
                SEntMan.RemoveComponent<BarotraumaComponent>(mob);
            SCombatMode.SetInCombatMode(SPlayer, true);
        });
        await RunTicks(10);

        var aim = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(2f, 0f)));
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new DisarmAttackEvent(null, aim)));
        await RunTicks(3);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.Shove), "the shove did not start"));
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            float StaminaOf(EntityUid uid) => SEntMan.TryGetComponent<StaminaComponent>(uid, out var s) ? s.StaminaDamage : 0f;
            Assert.That(StaminaOf(near), Is.GreaterThan(0f), "the shove did not pick the mob in its cone");
            Assert.That(StaminaOf(farther), Is.EqualTo(0f), "a shove hit two mobs");
            Assert.That(StaminaOf(aside), Is.EqualTo(0f), "a shove hit a mob outside of its cone");
        });
    }
}
