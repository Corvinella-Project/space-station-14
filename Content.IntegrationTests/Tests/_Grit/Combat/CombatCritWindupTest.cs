// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A critical / dead mob does not wind up a swing: none starts (every client path), and one that was started while alive
/// is cleared the moment the mob goes critical (no fist icon over a mob lying in crit, no hit).
/// Seen live on a player-controlled <c>MobMouse</c>; such item-mobs no longer get a wind-up at all
/// (see <see cref="CombatItemMobWindupTest"/>), so the tests run on a human, a species mob that winds up its punches.
/// </summary>
public sealed class CombatCritWindupTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task<EntityUid> Prepare()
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
        await RunTicks(10);
        return target;
    }

    private MeleeWindupComponent Windup() => SEntMan.GetComponent<MeleeWindupComponent>(SPlayer);

    private float Damage(EntityUid uid) => SEntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

    private async Task SetState(MobState state)
    {
        await Server.WaitPost(() => Server.System<MobStateSystem>().ChangeMobState(SPlayer, state));
        await RunTicks(3);
    }

    private async Task Send(AttackEvent attack)
    {
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(attack));
        await RunTicks(3);
    }

    private async Task SendKick(EntityUid target)
    {
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new CombatKickRequestEvent(coords, SEntMan.GetNetEntity(target))));
        await RunTicks(3);
    }

    private async Task SendPower(EntityUid target)
    {
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new CombatPowerAttackRequestEvent(coords, SEntMan.GetNetEntity(target))));
        await RunTicks(3);
    }

    private (NetEntity Player, NetEntity Target, NetCoordinates Coords) Net(EntityUid target)
    {
        return (SEntMan.GetNetEntity(SPlayer), SEntMan.GetNetEntity(target),
            SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates));
    }

    /// <summary>The human really has the wind-up, and a live one punches through it (the control for the tests below).</summary>
    [Test]
    public async Task AliveHumanWindsUpAndPunches()
    {
        var target = await Prepare();
        var (player, tgt, coords) = Net(target);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MeleeWeaponComponent>(SPlayer), "the human has no melee weapon of its own");
            Assert.That(SEntMan.HasComponent<MeleeWindupComponent>(SPlayer), "the human has no wind-up");
        });

        await Send(new LightAttackEvent(tgt, player, coords));
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.Light)));
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None));
            Assert.That(Damage(target), Is.GreaterThan(0f), "an alive human did not punch");
        });
    }

    /// <summary>No attack request of a client starts a wind-up on a mob in crit or dead, and nothing lands.</summary>
    [Test]
    public async Task IncapacitatedHumanStartsNoWindup([Values(MobState.Critical, MobState.Dead)] MobState state)
    {
        var target = await Prepare();
        var (player, tgt, coords) = Net(target);
        await SetState(state);

        await Send(new LightAttackEvent(tgt, player, coords));
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"a mob in {state} started a light wind-up"));

        await Send(new HeavyAttackEvent(player, new List<NetEntity> { tgt }, coords));
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"a mob in {state} started a heavy wind-up"));

        await Send(new DisarmAttackEvent(tgt, coords));
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"a mob in {state} started a shove wind-up"));

        await SendKick(target);
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"a mob in {state} started a kick"));

        await SendPower(target);
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"a mob in {state} started a power attack"));

        await RunSeconds(1.5f);
        await Server.WaitAssertion(() => Assert.That(Damage(target), Is.EqualTo(0f), $"a mob in {state} dealt damage"));
    }

    /// <summary>A wind-up under way when the mob goes critical (or dies) is cleared at once: no icon, no hit.</summary>
    [Test]
    public async Task WindupInProgressIsClearedWhenMobGoesIncapacitated(
        [Values(MobState.Critical, MobState.Dead)] MobState state,
        [Values(MeleeWindupKind.Light, MeleeWindupKind.Heavy, MeleeWindupKind.Shove, MeleeWindupKind.Power)] MeleeWindupKind kind)
    {
        var target = await Prepare();
        var (player, tgt, coords) = Net(target);

        switch (kind)
        {
            case MeleeWindupKind.Light:
                await Send(new LightAttackEvent(tgt, player, coords));
                break;
            case MeleeWindupKind.Heavy:
                await Send(new HeavyAttackEvent(player, new List<NetEntity> { tgt }, coords));
                break;
            case MeleeWindupKind.Shove:
                await Send(new DisarmAttackEvent(tgt, coords));
                break;
            case MeleeWindupKind.Power:
                await SendPower(target);
                break;
        }

        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(kind), "the wind-up did not start while alive"));

        await SetState(state);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.None), $"the {kind} wind-up stayed over a mob in {state}");
            Assert.That(Windup().PendingUser, Is.Null);
        });
        await Client.WaitAssertion(() =>
            Assert.That(CEntMan.GetComponent<MeleeWindupComponent>(CPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.None), "the client still sees the wind-up icon"));

        await RunSeconds(1.5f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Damage(target), Is.EqualTo(0f), $"a mob in {state} landed its {kind} wind-up");
            Assert.That(SEntMan.GetComponent<MobStateComponent>(SPlayer).CurrentState, Is.EqualTo(state));
        });
    }

    /// <summary>Revived, the mob winds up again (the clearing doesn't break it).</summary>
    [Test]
    public async Task RevivedHumanWindsUpAgain()
    {
        var target = await Prepare();
        var (player, tgt, coords) = Net(target);

        await Send(new LightAttackEvent(tgt, player, coords));
        await SetState(MobState.Critical);
        await RunSeconds(1.5f);
        await SetState(MobState.Alive);
        await RunSeconds(1.5f);

        await Send(new LightAttackEvent(tgt, player, coords));
        await Server.WaitAssertion(() => Assert.That(Windup().PendingKind, Is.EqualTo(MeleeWindupKind.Light), "a revived human can't wind up"));
        await RunSeconds(1f);
        await Server.WaitAssertion(() => Assert.That(Damage(target), Is.GreaterThan(0f)));
    }

}

/// <summary>
/// Same for the soft crit of a species mob: a wind-up started while alive is dropped as soon as the mob falls into soft crit,
/// and a mob in soft crit starts none. The player is a human for this.
/// </summary>
public sealed class CombatSoftCritWindupTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task SoftCritDropsTheWindupAndBlocksNewOnes()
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

            target = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(1f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(target);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            // The soft crit is only for bodies with a player (a mind with a user).
            SoftCrit.SoftCritTestHelpers.MakePlayer(Pair, SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            Transform.SetLocalRotation(SPlayer, new Vector2(1f, 0f).ToWorldAngle());
        });
        await RunTicks(10);

        var player = SEntMan.GetNetEntity(SPlayer);
        var tgt = SEntMan.GetNetEntity(target);
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(target).Coordinates);

        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new LightAttackEvent(tgt, player, coords)));
        await RunTicks(3);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.Light), "the human did not start a wind-up"));

        // Into the soft crit band (100..150 for a human with a player).
        await Server.WaitPost(() =>
        {
            var protoMan = Server.ResolveDependency<Robust.Shared.Prototypes.IPrototypeManager>();
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), 110);
            Server.System<DamageableSystem>().TryChangeDamage(SPlayer, damage, true);
            Server.System<SoftCritSystem>().Evaluate((SPlayer, SEntMan.GetComponent<SoftCritComponent>(SPlayer)));
        });
        await RunTicks(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<SoftCritStateComponent>(SPlayer), "the human is not in soft crit");
            Assert.That(SEntMan.GetComponent<MobStateComponent>(SPlayer).CurrentState, Is.EqualTo(MobState.Alive), "the human went into the full crit");
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.None), "the wind-up stayed over a mob in soft crit");
        });

        await RunSeconds(2f);
        await Server.WaitPost(() => SCombatMode.SetInCombatMode(SPlayer, true));
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage(new LightAttackEvent(tgt, player, coords)));
        await RunTicks(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<MeleeWindupComponent>(SPlayer).PendingKind, Is.EqualTo(MeleeWindupKind.None), "a mob in soft crit started a wind-up");
            Assert.That(SEntMan.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.EqualTo(0f), "a mob in soft crit landed a hit");
        });
    }
}
