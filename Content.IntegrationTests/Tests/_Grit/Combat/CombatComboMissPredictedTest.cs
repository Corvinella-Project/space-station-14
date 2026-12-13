// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Shared.Interaction.Events;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The same series as <see cref="CombatComboMissTest"/> with a real predicting client: hit, a missed kick, hit.
/// The series the player sees on the cursor must match the server's, and the combo must complete.
/// </summary>
public sealed class CombatComboMissPredictedTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private static readonly EntProtoId CqcManual = "CQCManual";

    private string Series() => string.Join(",", SEntMan.GetComponent<CanPerformComboComponent>(SPlayer).LastAttacks);

    private string ClientSeries() => string.Join(",", CEntMan.GetComponent<CanPerformComboComponent>(CPlayer).LastAttacks);

    [Test]
    public async Task HitMissedKickHitKeepsTheSeriesOnTheClientToo()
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

            // A knockback is a throw now: without gravity (a vacuum test map) the hit target would drift away for ever.
            var gravity = SEntMan.EnsureComponent<GravityComponent>(MapData.Grid.Owner);
            Server.System<GravitySystem>().EnableGravity(MapData.Grid.Owner, gravity);

            target = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(1f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);

            var book = SEntMan.SpawnEntity(CqcManual, SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
            SEntMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(SPlayer));
            Assert.That(SEntMan.HasComponent<MartialArtsKnowledgeComponent>(SPlayer), Is.True, "CQC not learned");
        });
        await RunTicks(10);

        var targetNet = SEntMan.GetNetEntity(target);
        var player = SEntMan.GetNetEntity(SPlayer);
        var near = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        var empty = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(-3f, 0f)));

        // Hit.
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new LightAttackEvent(targetNet, player, near)));
        await RunSeconds(1.5f);
        TestContext.Out.WriteLine($"after hit: server [{Series()}] client [{ClientSeries()}]");
        await Server.WaitAssertion(() => Assert.That(Series(), Is.EqualTo("Harm"), "the first hit"));
        await Client.WaitAssertion(() => Assert.That(ClientSeries(), Is.EqualTo("Harm"), "client: the first hit"));

        // A missed kick (towards nobody).
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new CombatKickRequestEvent(empty, null)));
        await RunSeconds(2f);
        TestContext.Out.WriteLine($"after missed kick: server [{Series()}] client [{ClientSeries()}]");
        await Server.WaitAssertion(() => Assert.That(Series(), Is.EqualTo("Harm"), "the missed kick changed the series"));
        await Client.WaitAssertion(() => Assert.That(ClientSeries(), Is.EqualTo("Harm"), "client: the missed kick changed the series"));

        // The second hit finishes CQC «Kick».
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new LightAttackEvent(targetNet, player, near)));
        await RunSeconds(1.5f);
        TestContext.Out.WriteLine($"after second hit: server [{Series()}] client [{ClientSeries()}]");
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<CanPerformComboComponent>(SPlayer).BeingPerformed.Id, Is.EqualTo("CQCKick"), "the combo did not complete after a missed kick");
            Assert.That(Series(), Is.EqualTo(string.Empty));
        });
        await Client.WaitAssertion(() => Assert.That(ClientSeries(), Is.EqualTo(string.Empty), "client: stale series after the combo"));
    }
}
