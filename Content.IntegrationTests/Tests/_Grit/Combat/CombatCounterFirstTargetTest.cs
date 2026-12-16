// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Grit.Shared.Combat;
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
/// A wide swing with an armed «Контратака»: only the first target of the swing that takes damage gets the counter
/// bonus; the other targets take the same damage as without the counter.
/// </summary>
[TestFixture]
public sealed class CombatCounterFirstTargetTest
{
    [Test]
    public async Task WideSwingCounterHitsOnlyFirstDamagedTarget()
    {
        var pair = await PoolManager.GetServerClient();
        var entMan = pair.Server.EntMan;
        var map = await pair.CreateTestMap();
        var melee = pair.Server.System<SharedMeleeWeaponSystem>();
        var block = pair.Server.System<CombatBlockSystem>();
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

        async Task<(float A, float B, float C)> Swing(bool counter)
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

        var plain = await Swing(false);
        var armed = await Swing(true);

        TestContext.Out.WriteLine($"plain {plain.A} {plain.B} {plain.C}; armed {armed.A} {armed.B} {armed.C}");

        Assert.Multiple(() =>
        {
            Assert.That(new[] { plain.A, plain.B, plain.C }.Count(d => d > 0f), Is.GreaterThanOrEqualTo(2), "plain swing hit fewer than two targets");
        });

        var boosted = 0;
        foreach (var (p, q) in new[] { (plain.A, armed.A), (plain.B, armed.B), (plain.C, armed.C) })
        {
            if (p <= 0f)
                continue;

            if (q > p * 1.2f)
            {
                boosted++;
                Assert.That(q, Is.EqualTo(p * 1.5f).Within(p * 0.1f), "counter bonus is not +50%");
            }
            else
            {
                Assert.That(q, Is.EqualTo(p).Within(p * 0.1f + 0.05f), "a later target got the counter bonus");
            }
        }

        Assert.That(boosted, Is.EqualTo(1), "exactly one target of the wide swing gets the counter bonus");
        await pair.CleanReturnAsync();
    }
}
