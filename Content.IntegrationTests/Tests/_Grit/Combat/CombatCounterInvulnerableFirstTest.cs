// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Server.Atmos.Components;
using Content.Server.Damage.Systems;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A wide swing with an armed «Контратака» whose first processed target is invulnerable (takes no damage): that target
/// doesn't use the counter up, the next vulnerable target of the swing gets the counter bonus, and only one target does.
/// The wide swing processes the targets of the event from last to first, so with the list { a, b, c } the order is c, b, a.
/// </summary>
[TestFixture]
public sealed class CombatCounterInvulnerableFirstTest
{
    [Test]
    public async Task InvulnerableFirstTargetDoesNotEatCounter()
    {
        var pair = await PoolManager.GetServerClient();
        var entMan = pair.Server.EntMan;
        var map = await pair.CreateTestMap();
        var melee = pair.Server.System<SharedMeleeWeaponSystem>();
        var block = pair.Server.System<CombatBlockSystem>();
        var godmode = pair.Server.System<GodmodeSystem>();
        var xform = pair.Server.System<SharedTransformSystem>();

        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 8; y++)
                {
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);

        EntityUid attacker = default, a = default, b = default, c = default;

        EntityUid Spawn(Vector2 offset)
        {
            var uid = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(offset));
            CombatTestTiming.LegacyAll(entMan);
            pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
            entMan.RemoveComponent<BarotraumaComponent>(uid);
            return uid;
        }

        // Returns damage of a, b, c.
        async Task<(float A, float B, float C)> Swing(bool counter, bool cInvulnerable)
        {
            await pair.Server.WaitPost(() =>
            {
                if (attacker != default)
                {
                    foreach (var uid in new[] { attacker, a, b, c })
                        entMan.DeleteEntity(uid);
                }

                attacker = Spawn(new Vector2(0.5f, 0.5f));
                a = Spawn(new Vector2(1.4f, 0.2f));
                b = Spawn(new Vector2(1.5f, 0.5f));
                c = Spawn(new Vector2(1.4f, 0.8f));
                xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
            });
            await pair.Server.WaitRunTicks(5);

            await pair.Server.WaitPost(() =>
            {
                if (cInvulnerable)
                    godmode.EnableGodmode(c);

                if (counter)
                    block.ArmCounter(attacker, 0.5f);

                var weapon = entMan.GetComponent<MeleeWeaponComponent>(attacker);
                weapon.NextAttack = TimeSpan.Zero;
                entMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
                var coords = entMan.GetComponent<TransformComponent>(b).Coordinates;
                Assert.That(melee.AttemptHeavyAttack(attacker, attacker, weapon, new List<EntityUid> { a, b, c }, coords), Is.True);
            });
            await pair.Server.WaitRunTicks(60);

            float Total(EntityUid uid) => entMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();
            var result = (0f, 0f, 0f);
            await pair.Server.WaitPost(() => result = (Total(a), Total(b), Total(c)));
            return result;
        }

        var plain = await Swing(false, false);
        var armed = await Swing(true, true);

        TestContext.Out.WriteLine($"plain {plain.A} {plain.B} {plain.C}; armed, c invulnerable {armed.A} {armed.B} {armed.C}");

        Assert.Multiple(() =>
        {
            Assert.That(plain.C, Is.GreaterThan(0f), "plain swing did not hit c (the first processed target)");
            Assert.That(armed.C, Is.EqualTo(0f), "the invulnerable first target took damage");
        });

        // The targets processed after c: each one the plain swing hit must get exactly the counter bonus once.
        var later = 0;
        var boosted = 0;
        foreach (var (p, q) in new[] { (plain.B, armed.B), (plain.A, armed.A) })
        {
            if (p <= 0f)
                continue;
            later++;
            if (q > p * 1.2f)
            {
                boosted++;
                Assert.That(q, Is.EqualTo(p * 1.5f).Within(p * 0.1f), "counter bonus is not +50%");
            }
            else
            {
                Assert.That(q, Is.EqualTo(p).Within(p * 0.1f + 0.05f), "a later target got the counter bonus too");
            }
        }

        Assert.That(later, Is.GreaterThanOrEqualTo(1), "no vulnerable target after the invulnerable one was hit");
        Assert.That(boosted, Is.EqualTo(1),
            "the invulnerable first target ate the counter: no later vulnerable target got the counter bonus");

        await pair.CleanReturnAsync();
    }
}
