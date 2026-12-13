// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.StormHammer;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.CombatMode;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Security;

/// <summary>
/// The blood marks (brute damage overlay) on a hit limb show up on the client. The woundable's integrity could arrive
/// in a game state before its new wound, and the overlay was then drawn from the old wounds (none) and never redrawn.
/// </summary>
[TestFixture]
public sealed class LimbWoundVisualsTest
{
    [Test]
    [TestCase("GritWeaponStormHammer", false, false, "LLeg_Brute_20")] // 15 Blunt x1.5 severity = 22.5
    [TestCase("GritWeaponStormHammer", true, false, "LLeg_Brute_20")]
    [TestCase("GritWeaponStormHammer", false, true, "LLeg_Brute_30")] // 25 Blunt -> 37.5
    [TestCase("Sledgehammer", false, true, "LLeg_Brute_30")] // 20 Blunt -> 30
    [TestCase("ToolboxMechanical", false, false, "LLeg_Brute_10")]
    public async Task HitLimbShowsBruteOverlayOnClient(string weaponProto, bool charged, bool wield, string expectedState)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        await CombatTestTiming.NoAllowance(pair);

        EntityUid attacker = default, victim = default, weapon = default;
        await server.WaitPost(() =>
        {
            attacker = em.SpawnEntity("MobHuman", map.GridCoords);
            Content.IntegrationTests.Tests._Grit.SoftCrit.SoftCritTestHelpers.MakePlayer(pair, attacker);
            victim = em.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1f, 0f)));
            foreach (var mob in new[] { attacker, victim })
            {
                em.RemoveComponent<BarotraumaComponent>(mob);
            }

            server.System<SharedTransformSystem>().SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
            weapon = em.SpawnEntity(weaponProto, map.GridCoords);
            CombatTestTiming.LegacyAll(em);
            // Corvinella - an active storm hammer shocks bare hands and jumps out of them: pick it up switched off.
            var stormHammer = em.TryGetComponent<StormHammerComponent>(weapon, out var pickupStorm);
            if (stormHammer)
                server.System<StormHammerSystem>().SetEnabled((weapon, pickupStorm!), false);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(attacker, weapon, checkActionBlocker: false), Is.True);
            if (stormHammer)
                server.System<StormHammerSystem>().SetEnabled((weapon, pickupStorm!), true);
            if (wield)
                Assert.That(server.System<SharedWieldableSystem>().TryWield(weapon, em.GetComponent<WieldableComponent>(weapon), attacker), Is.True);
            if (!charged && em.TryGetComponent<StormHammerComponent>(weapon, out var storm))
                server.System<StormHammerSystem>().Discharge((weapon, storm));
            server.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);
            em.EnsureComponent<TargetingComponent>(attacker).Target = TargetBodyPart.LeftLeg;
        });
        await pair.RunTicksSync(10);

        await server.WaitPost(() =>
        {
            em.GetComponent<MeleeWeaponComponent>(weapon).NextAttack = TimeSpan.Zero;
            em.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            Assert.That(server.System<SharedMeleeWeaponSystem>().AttemptLightAttack(attacker, weapon,
                em.GetComponent<MeleeWeaponComponent>(weapon), victim), Is.True);
        });
        await pair.RunTicksSync(60);

        await client.WaitAssertion(() =>
        {
            var cEnt = client.EntMan;
            var sprites = cEnt.System<SpriteSystem>();
            var cVictim = pair.ToClientUid(victim);
            var sprite = cEnt.GetComponent<SpriteComponent>(cVictim);
            Assert.That(sprites.LayerMapTryGet((cVictim, sprite), "LLegBrute", out var layer, false), Is.True, "left leg brute layer");
            Assert.Multiple(() =>
            {
                Assert.That(sprite[layer].Visible, Is.True, "blood marks on the hit leg");
                Assert.That(sprite[layer].RsiState.Name, Is.EqualTo(expectedState));
            });
        });

        await pair.CleanReturnAsync();
    }
}
