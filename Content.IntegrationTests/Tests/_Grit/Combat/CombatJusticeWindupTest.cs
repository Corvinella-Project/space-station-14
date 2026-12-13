// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Components;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The DT-2 "Justice" is an item that is also a mob (MobState for its ghost role), so the automatic item wind-up
/// skips it. Its prototype carries MeleeWindup explicitly: a swing with it is wound up, not instant.
/// </summary>
public sealed class CombatJusticeWindupTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private float Damage(EntityUid uid) => SEntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

    [Test]
    public async Task JusticeWindsUpItsSwing()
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

            target = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(0.6f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            Transform.SetLocalRotation(SPlayer, new Vector2(1f, 0f).ToWorldAngle());
        });
        await RunTicks(5);

        var sword = await PlaceInHands("Justice");
        // Picking Justice up starts its attack cooldown; wait it out.
        await RunSeconds(1.5f);
        var sSword = ToServer(sword);

        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedHandsSystem>().GetActiveItem(SPlayer), Is.EqualTo(sSword), "Justice is not held");
            Assert.That(SEntMan.HasComponent<MobStateComponent>(sSword), "Justice is not a mob any more (test setup)");
            Assert.That(SEntMan.HasComponent<MeleeWeaponComponent>(sSword), "Justice has no melee weapon (test setup)");
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(sSword), "Justice has no wind-up");
            var windup = SEntMan.GetComponent<MeleeWindupComponent>(sSword);
            var defaults = new MeleeWindupComponent();
            Assert.That(windup.LightWindup, Is.EqualTo(defaults.LightWindup), "light wind-up differs from a normal weapon");
            Assert.That(windup.HeavyWindup, Is.EqualTo(defaults.HeavyWindup), "heavy wind-up differs from a normal weapon");
            Assert.That(Damage(target), Is.EqualTo(0f));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<MeleeWindupComponent>(ToClient(sword)), "the client sees no wind-up on Justice");
        });

        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(
            new LightAttackEvent(SEntMan.GetNetEntity(target), sword, coords)));
        await RunTicks(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(sSword).PendingKind, Is.EqualTo(MeleeWindupKind.Light),
                "a swing with Justice did not start a wind-up");
            Assert.That(Damage(target), Is.EqualTo(0f), "Justice hit at once, without a wind-up");
        });

        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(sSword).PendingKind, Is.EqualTo(MeleeWindupKind.None));
            Assert.That(Damage(target), Is.GreaterThan(0f), "the wound-up swing with Justice did not land");
        });
    }
}
