// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Common.CCVar;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.Gravity;
using Content.Server.NPC.Systems;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Gravity;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Humanoid melee NPCs know about the wind-up: they no longer dodge away mid-swing,
/// so their swings land on a target that stands still.
/// </summary>
[TestFixture]
public sealed class CombatNpcWindupTest
{
    [Test]
    public async Task HumanoidNpcLandsWoundUpSwings()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var melee = server.System<SharedMeleeWeaponSystem>();
        var xform = server.System<SharedTransformSystem>();

        EntityUid npc = default, target = default;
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

            server.CfgMan.SetCVar(GoobCVars.DisablePathfinding, false);
            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            server.System<GravitySystem>().EnableGravity(map.Grid, gravity);

            npc = entMan.SpawnEntity("MobSalvager", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            target = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(3.5f, 0.5f)));
            foreach (var mob in new[] { npc, target })
            {
                // Vacuum test map: no pressure or suffocation damage muddying the count.
                entMan.RemoveComponent<BarotraumaComponent>(mob);
                entMan.RemoveComponent<RespiratorComponent>(mob);
            }
        });
        await server.WaitRunTicks(5);
        await server.WaitPost(() => server.System<NPCSystem>().WakeNPC(npc));

        var swings = 0;
        var hits = 0;
        var juked = 0;
        var lastStart = TimeSpan.Zero;
        var pendingEnd = TimeSpan.Zero;
        var damageAtStart = FixedPoint2.Zero;
        var resolving = false;
        var released = false;

        var ticks = (int) (15 * server.Timing.TickRate);
        for (var i = 0; i < ticks; i += 2)
        {
            await server.WaitRunTicks(2);
            await server.WaitPost(() =>
            {
                var now = server.Timing.CurTime;
                var damage = entMan.GetComponent<DamageableComponent>(target).TotalDamage;

                if (server.System<CombatWindupSystem>().TryGetPendingWindup(npc, out var weaponUid, out var windup) && windup.WindupStart != lastStart)
                {
                    lastStart = windup.WindupStart;
                    pendingEnd = windup.WindupEnd;
                    damageAtStart = damage;
                    resolving = true;
                    swings++;
                }

                if (!resolving || now < pendingEnd)
                    return;

                // At release: is the target still in reach?
                if (!released)
                {
                    released = true;
                    var distance = (xform.GetWorldPosition(npc) - xform.GetWorldPosition(target)).Length();
                    if (distance > 1.6f)
                        juked++;
                }

                if (now < pendingEnd + TimeSpan.FromSeconds(0.1))
                    return;

                resolving = false;
                released = false;
                if (damage > damageAtStart)
                    hits++;
            });
        }

        TestContext.Out.WriteLine($"NPC swings {swings}, hits {hits}, out of reach at release {juked}");
        Assert.Multiple(() =>
        {
            Assert.That(swings, Is.GreaterThanOrEqualTo(4), "NPC barely attacked");
            Assert.That(hits, Is.GreaterThanOrEqualTo((int) Math.Ceiling(swings * 0.7)), "NPC keeps whiffing its wound-up swings");
            Assert.That(juked, Is.LessThanOrEqualTo(swings / 4), "NPC backs off mid wind-up");
        });

        await pair.CleanReturnAsync();
    }
}
