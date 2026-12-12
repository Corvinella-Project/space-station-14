// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Common.CCVar;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Pair;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The older combat tests count ticks for the first wind-up times: fists 0.3 / 0.45 s, instant shoves and no network
/// allowance. They test the mechanics, not the times; <see cref="CombatLatencyFeintTest"/> checks the real times.
/// </summary>
public static class CombatTestTiming
{
    /// <summary>No network allowance on wind-ups for this pair (reverted when the pair is returned).</summary>
    /// <remarks>Also turns gravity on for every grid: a knockback is a throw now, and without gravity (a vacuum test map) it drifts for ever.</remarks>
    public static async Task NoAllowance(TestPair pair)
    {
        await pair.Server.WaitPost(() =>
        {
            pair.Server.CfgMan.SetCVar(CombatCVars.CombatWindupLatencyAllowance, 0f);
            Gravity(pair);
        });
        await pair.RunTicksSync(2);
    }

    /// <summary>Gravity on every grid of the server, so thrown bodies land and slide like on a station.</summary>
    public static void Gravity(TestPair pair)
    {
        var entMan = pair.Server.EntMan;
        var gravity = pair.Server.System<GravitySystem>();
        var query = entMan.AllEntityQueryEnumerator<MapGridComponent>();
        while (query.MoveNext(out var grid, out _))
        {
            var comp = entMan.EnsureComponent<GravityComponent>(grid);
            gravity.EnableGravity(grid, comp);
        }
    }

    /// <summary>
    /// The first wind-up times on everything spawned so far: fists 0.3 / 0.45 s, items 0.35 / 0.5 s, shoves instant.
    /// </summary>
    public static void LegacyAll(IEntityManager entMan)
    {
        var query = entMan.AllEntityQueryEnumerator<MeleeWindupComponent>();
        while (query.MoveNext(out var uid, out var windup))
        {
            var mob = entMan.HasComponent<MobStateComponent>(uid);
            windup.LightWindup = TimeSpan.FromSeconds(mob ? 0.3 : 0.35);
            windup.HeavyWindup = TimeSpan.FromSeconds(mob ? 0.45 : 0.5);
            windup.ShoveWindup = TimeSpan.Zero;
            entMan.Dirty(uid, windup);
        }
    }

    /// <summary>The first wind-up times on this mob's fists: 0.3 / 0.45 s, the shove instant.</summary>
    public static void LegacyFists(IEntityManager entMan, EntityUid mob)
    {
        if (!entMan.TryGetComponent<MeleeWindupComponent>(mob, out var windup))
            return;

        windup.LightWindup = TimeSpan.FromSeconds(0.3);
        windup.HeavyWindup = TimeSpan.FromSeconds(0.45);
        windup.ShoveWindup = TimeSpan.Zero;
        entMan.Dirty(mob, windup);
    }
}
