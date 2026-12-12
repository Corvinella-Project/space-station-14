// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Item;
using Content.Shared.CombatMode;
using Content.Shared.Mobs.Components;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Mobs that are also items (mice, hamsters, cockroaches...) get no automatic wind-up from the melee-item rule:
/// a player-controlled one bites instantly, as in vanilla. Ordinary melee items and humanoid species keep their wind-up.
/// </summary>
public sealed class CombatItemMobWindupTest : InteractionTest
{
    protected override string PlayerPrototype => "MobMouse";

    private void TileArea()
    {
        for (var x = -6; x <= 6; x++)
        {
            for (var y = -4; y <= 4; y++)
            {
                MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
            }
        }
    }

    /// <summary>
    /// Item-mobs have no wind-up after spawn (server and client); melee items, humanoid species and bigger mobs
    /// (carps, space bears...) get one.
    /// </summary>
    [Test]
    public async Task ItemMobsGetNoAutomaticWindup()
    {
        await Server.WaitPost(TileArea);
        await RunTicks(5);

        await Server.WaitAssertion(() =>
        {
            foreach (var proto in new[] { "MobMouse", "MobHamster", "MobCockroach" })
            {
                var mob = SEntMan.SpawnAttachedTo(proto, SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
                Assert.That(SEntMan.HasComponent<ItemComponent>(mob), $"{proto} is not an item (test setup)");
                Assert.That(SEntMan.HasComponent<MeleeWeaponComponent>(mob), $"{proto} has no melee weapon (test setup)");
                Assert.That(SEntMan.HasComponent<MobStateComponent>(mob), $"{proto} has no mob state (test setup)");
                Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(mob), Is.False, $"{proto} got an automatic wind-up");
                SEntMan.DeleteEntity(mob);
            }

            var knife = SEntMan.SpawnAttachedTo("KitchenKnife", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(knife), "a melee item lost its automatic wind-up");
            SEntMan.DeleteEntity(knife);

            var human = SEntMan.SpawnAttachedTo("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(human), "a human lost the species wind-up");
            SEntMan.DeleteEntity(human);

            foreach (var proto in new[] { "MobCarp", "MobBearSpace" })
            {
                var mob = SEntMan.SpawnAttachedTo(proto, SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
                Assert.That(SEntMan.HasComponent<ItemComponent>(mob), Is.False, $"{proto} is an item (test setup)");
                Assert.That(SEntMan.HasComponent<MeleeWeaponComponent>(mob), $"{proto} has no melee weapon (test setup)");
                Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(mob), $"{proto} got no wind-up");
                SEntMan.DeleteEntity(mob);
            }
        });

        await RunTicks(5);
        foreach (var proto in new[] { "MobMouse", "KitchenKnife", "MobHuman" })
        {
            NetEntity net = default;
            await Server.WaitPost(() =>
                net = SEntMan.GetNetEntity(SEntMan.SpawnAttachedTo(proto, SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates)));
            await RunTicks(5);
            var expect = proto != "MobMouse";
            await Client.WaitAssertion(() =>
                Assert.That(CEntMan.HasComponent<MeleeWindupComponent>(CEntMan.GetEntity(net)), Is.EqualTo(expect),
                    $"client: wrong wind-up state on {proto}"));
        }
    }

    /// <summary>A player-controlled mouse bites at once: no wind-up is started and the hit lands within a few ticks.</summary>
    [Test]
    public async Task AliveMouseBitesInstantly()
    {
        EntityUid target = default;
        await Server.WaitPost(() =>
        {
            TileArea();
            target = SEntMan.SpawnAttachedTo("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(0.6f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            Transform.SetLocalRotation(SPlayer, new Vector2(1f, 0f).ToWorldAngle());
        });
        await RunTicks(10);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(SPlayer), Is.False, "the mouse has a wind-up");
        });

        var player = SEntMan.GetNetEntity(SPlayer);
        var tgt = SEntMan.GetNetEntity(target);
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new LightAttackEvent(tgt, player, coords)));
        await RunTicks(3);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(SPlayer), Is.False, "the mouse attack started a wind-up");
            Assert.That(SEntMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.GreaterThan(0f),
                "an alive mouse did not bite at once");
        });
    }
}

/// <summary>
/// A non-humanoid melee mob (carp, space bear) winds up the bite it starts the way the NPC melee code does
/// (<see cref="SharedMeleeWeaponSystem.AttemptLightAttack"/>), the bite does not land during the wind-up,
/// and it lands once the wind-up is over: the mob is not stuck mid-swing.
/// </summary>
[TestFixture]
public sealed class CombatMobNpcWindupTest
{
    [Test]
    public async Task NonHumanoidMobLandsWoundUpBite([Values("MobCarp", "MobBearSpace")] string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var melee = server.System<SharedMeleeWeaponSystem>();
        var windupSystem = server.System<CombatWindupSystem>();

        EntityUid mob = default, target = default;
        await server.WaitPost(() =>
        {
            var mapSys = server.System<SharedMapSystem>();
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 8; y++)
                {
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            mob = entMan.SpawnAttachedTo(proto, map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            target = entMan.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(1.1f, 0.5f)));
            foreach (var uid in new[] { mob, target })
            {
                entMan.RemoveComponent<BarotraumaComponent>(uid);
            }

            // The NPC melee code puts the mob into combat mode before it attacks.
            server.System<SharedCombatModeSystem>().SetInCombatMode(mob, true);
            // No AI of its own: the attack below is the one the NPC melee code would make.
            entMan.RemoveComponent<Content.Server.NPC.HTN.HTNComponent>(mob);
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<MeleeWindupComponent>(mob), $"{proto} has no wind-up");
            var weapon = entMan.GetComponent<MeleeWeaponComponent>(mob);
            Assert.That(melee.AttemptLightAttack(mob, mob, weapon, target), $"{proto} could not start an attack");
        });
        await server.WaitRunTicks(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(windupSystem.TryGetPendingWindup(mob, out _, out var windup), $"{proto} did not start a wind-up");
            Assert.That(windup!.PendingKind, Is.EqualTo(MeleeWindupKind.Light));
            Assert.That(entMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.EqualTo(0f),
                $"{proto} landed its bite before the wind-up ended");
        });

        await server.WaitRunTicks((int) (1.5f * server.Timing.TickRate));
        await server.WaitAssertion(() =>
        {
            Assert.That(windupSystem.TryGetPendingWindup(mob, out _, out _), Is.False, $"{proto} is stuck in its wind-up");
            Assert.That(entMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.GreaterThan(0f),
                $"{proto} did not land its bite after the wind-up");
        });

        await pair.CleanReturnAsync();
    }
}
