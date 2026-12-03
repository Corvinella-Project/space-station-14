// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Client.Popups;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A parried punch shows «Парирование!» once on the attacker's screen: the predicted resolution re-runs on every
/// prediction replay and must not pop it up (and echo it to the chat) again each time.
/// </summary>
public sealed class CombatPopupSpamTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private int Shown(string text)
    {
        return Client.System<PopupSystem>().WorldLabels.Where(l => l.Text.Contains(text)).Sum(l => l.Repeats);
    }

    [Test]
    public async Task ParryPopupShownOnce()
    {
        EntityUid defender = default;
        await Server.WaitPost(() =>
        {
            for (var x = -4; x <= 4; x++)
            {
                for (var y = -3; y <= 3; y++)
                {
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
                }
            }

            defender = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(1f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(defender);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            SCombatMode.SetInCombatMode(defender, true);
        });
        await RunTicks(10);

        var loc = Server.ResolveDependency<ILocalizationManager>();
        var parried = loc.GetString("combat-parry-popup");
        var offBalance = loc.GetString("combat-parried-attacker-popup");
        await Client.WaitAssertion(() => Assert.That(Shown(parried), Is.EqualTo(0)));

        // The client predicts the punch, like a real click.
        var target = SEntMan.GetNetEntity(defender);
        var player = SEntMan.GetNetEntity(SPlayer);
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(defender).Coordinates);
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new LightAttackEvent(target, player, coords)));
        await RunTicks(3);

        var end = TimeSpan.Zero;
        await Server.WaitAssertion(() =>
        {
            var windup = SEntMan.GetComponent<MeleeWindupComponent>(SPlayer);
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Light), "the punch did not start");
            end = windup.WindupEnd;
        });

        // The defender raises the guard just before the punch lands: a parry.
        var timing = Server.Timing;
        var ticks = (int) Math.Max(0, Math.Floor((end - timing.CurTime).TotalSeconds / timing.TickPeriod.TotalSeconds) - 3);
        await RunTicks(ticks);
        await Server.WaitAssertion(() => Assert.That(Server.System<CombatBlockSystem>().TryStartBlock(defender), Is.True));
        await RunSeconds(1f);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<CombatBlockComponent>(defender).LastParry, Is.GreaterThan(TimeSpan.Zero), "the punch was not parried");
            Assert.That(SEntMan.GetComponent<DamageableComponent>(defender).TotalDamage.Float(), Is.EqualTo(0f));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(Shown(parried), Is.EqualTo(1), "«Парирование!» shown more or less than once");
            Assert.That(Shown(offBalance), Is.EqualTo(1), "the attacker's own popup shown more or less than once");
        });
    }
}
