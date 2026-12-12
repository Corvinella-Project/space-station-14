// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.CombatMode;
using Content.Shared.Gravity;
using Content.Shared.Interaction.Events;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The bone-counting manual through the real attack path: wound-up punches and «Тяжёлая атака» (the power attack key),
/// not raised combo events. The heavy step of its combos is the power attack (recorded as Heavy).
/// </summary>
[TestFixture]
public sealed class BoneCountingRealAttackTest
{
    [Test]
    public async Task RibCrusherRegistersWithRealPunchesAndHeavyAttack()
    {
        var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var timing = server.Timing;
        var melee = server.System<SharedMeleeWeaponSystem>();
        var windup = server.System<CombatWindupSystem>();
        var xform = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();
        await server.WaitPost(() =>
        {
            var mapSys = server.System<SharedMapSystem>();
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            server.System<GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);

        EntityUid attacker = default, victim = default;
        await server.WaitPost(() =>
        {
            attacker = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            victim = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            CombatTestTiming.LegacyAll(entMan);
            foreach (var mob in new[] { attacker, victim })
            {
                server.System<SharedCombatModeSystem>().SetInCombatMode(mob, true);
                entMan.RemoveComponent<BarotraumaComponent>(mob);
            }

            entMan.EnsureComponent<TargetingComponent>(attacker).Target = TargetBodyPart.Chest;
            var book = entMan.SpawnEntity("GritBoneCountingManual", map.GridCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(attacker));
        });
        await server.WaitRunTicks(5);

        int Ticks(double seconds) => (int) Math.Ceiling(seconds / timing.TickPeriod.TotalSeconds);

        void Place()
        {
            xform.SetCoordinates(victim, map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            server.System<SharedPhysicsSystem>().SetLinearVelocity(victim, Vector2.Zero);
            xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
        }

        for (var i = 0; i < 2; i++)
        {
            await server.WaitPost(() =>
            {
                Place();
                Assert.That(melee.TryGetWeapon(attacker, out var weaponUid, out var weapon), Is.True);
                weapon!.NextAttack = TimeSpan.Zero;
                entMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
                Assert.That(melee.AttemptLightAttack(attacker, weaponUid, weapon, victim), Is.True, "punch");
            });
            await server.WaitRunTicks(Ticks(0.6));
        }

        await server.WaitAssertion(() =>
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(attacker).LastAttacks,
                Is.EqualTo(new List<ComboAttackType> { ComboAttackType.Harm, ComboAttackType.Harm }), "two real punches recorded"));

        await server.WaitPost(() =>
        {
            Place();
            Assert.That(melee.TryGetWeapon(attacker, out _, out var weapon), Is.True);
            weapon!.NextAttack = TimeSpan.Zero;
            entMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            Assert.That(windup.TryStartPowerAttack(attacker, entMan.GetComponent<TransformComponent>(victim).Coordinates, victim), Is.True,
                "heavy attack");
        });
        await server.WaitRunTicks(Ticks(1.5));

        await server.WaitAssertion(() =>
        {
            // The rib crusher fired: the breath block is on and the combo history started over.
            Assert.That(entMan.TryGetComponent<KravMagaBlockedBreathingComponent>(victim, out var blocked), "rib crusher blocked breathing");
            Assert.That(blocked!.BlockedTime, Is.GreaterThan(timing.CurTime));
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(attacker).LastAttacks, Has.No.Member(ComboAttackType.Heavy));
        });

        await pair.CleanReturnAsync();
    }
}
