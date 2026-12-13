// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Shitmed.Targeting.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// What a client sends to the combat module is checked on the server: the kick / «Тяжёлая атака» / wind-up aim events
/// (target, coordinates, weapon, rate) and the aimed body part. Nothing is said to the player.
/// </summary>
public sealed class CombatClientInputValidationTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task<(EntityUid Near, EntityUid Far)> Prepare()
    {
        EntityUid near = default;
        EntityUid far = default;
        await Server.WaitPost(() =>
        {
            for (var x = -10; x <= 10; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
                }
            }

            var coords = SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates;
            near = SEntMan.SpawnEntity("MobHuman", coords.Offset(new Vector2(1f, 0f)));
            far = SEntMan.SpawnEntity("MobHuman", coords.Offset(new Vector2(7f, 0f)));
            SEntMan.RemoveComponent<BarotraumaComponent>(near);
            SEntMan.RemoveComponent<BarotraumaComponent>(far);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            Transform.SetLocalRotation(SPlayer, new Vector2(1f, 0f).ToWorldAngle());
        });
        await RunTicks(10);
        return (near, far);
    }

    private NetCoordinates Coords(EntityUid uid)
    {
        return SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(uid).Coordinates);
    }

    private async Task Send(object msg)
    {
        await Client.WaitPost(() => CEntMan.EntityNetManager!.SendSystemNetworkMessage((EntityEventArgs) msg));
        await RunTicks(3);
    }

    private MeleeWindupComponent PlayerWindup() => SEntMan.GetComponent<MeleeWindupComponent>(SPlayer);

    /// <summary>A kick aimed at someone far out of reach starts anyway (towards the aim) but without that target.</summary>
    [Test]
    public async Task KickTargetOutOfRangeIsRejected()
    {
        var (_, far) = await Prepare();

        await Send(new CombatKickRequestEvent(Coords(far), SEntMan.GetNetEntity(far)));
        await Server.WaitAssertion(() =>
        {
            var windup = PlayerWindup();
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Kick), "the kick toward a far point did not start");
            Assert.That(windup.PendingTarget, Is.Null, "a target 7 tiles away was accepted by a 1.5-tile kick");
        });

        // The same request at someone in reach keeps the target.
        // (the first kick may have hit and thrown `near` away (it was in the kick's arc): a fresh one)
        await RunSeconds(4f);
        EntityUid fresh = default;
        await Server.WaitPost(() => fresh = SEntMan.SpawnEntity("MobHuman", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates.Offset(new Vector2(1f, 0f))));
        await RunTicks(5);
        await Send(new CombatKickRequestEvent(Coords(fresh), SEntMan.GetNetEntity(fresh)));
        await Server.WaitAssertion(() =>
        {
            var windup = PlayerWindup();
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Kick));
            Assert.That(windup.PendingTarget, Is.EqualTo(fresh), "a target in reach was dropped");
        });
    }

    /// <summary>The same for the «Тяжёлая атака», and a deleted / unknown target entity is simply ignored.</summary>
    [Test]
    public async Task PowerAttackTargetOutOfRangeAndDeletedIsRejected()
    {
        var (_, far) = await Prepare();

        await Send(new CombatPowerAttackRequestEvent(Coords(far), SEntMan.GetNetEntity(far)));
        await Server.WaitAssertion(() =>
        {
            var windup = PlayerWindup();
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Power));
            Assert.That(windup.PendingTarget, Is.Null, "a power attack accepted a target out of reach");
        });

        await RunSeconds(5f);
        var ghost = new NetEntity(987654);
        await Send(new CombatPowerAttackRequestEvent(Coords(SPlayer), ghost));
        await Server.WaitAssertion(() =>
        {
            Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.Power), "an unknown target entity broke the request");
            Assert.That(PlayerWindup().PendingTarget, Is.Null);
        });
    }

    /// <summary>NaN / infinite coordinates drop the request, huge ones are pulled back to the weapon's reach plus a margin.</summary>
    [Test]
    public async Task GarbageCoordinatesAreRejectedOrClamped()
    {
        await Prepare();
        var playerNet = SEntMan.GetNetEntity(SPlayer);

        await Send(new CombatPowerAttackRequestEvent(new NetCoordinates(playerNet, new Vector2(float.NaN, 0f)), null));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.None), "NaN coordinates started an attack"));

        await RunSeconds(0.2f);
        await Send(new CombatKickRequestEvent(new NetCoordinates(playerNet, new Vector2(float.PositiveInfinity, 3f)), null));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.None), "infinite coordinates started a kick"));

        await RunSeconds(0.2f);
        await Send(new CombatPowerAttackRequestEvent(new NetCoordinates(playerNet, new Vector2(1e20f, 0f)), null));
        await Server.WaitAssertion(() =>
        {
            var windup = PlayerWindup();
            Assert.That(windup.PendingKind, Is.EqualTo(MeleeWindupKind.Power), "a far (but finite) aim point dropped the whole request");
            var aim = Transform.ToMapCoordinates(windup.PendingCoordinates).Position;
            var user = Transform.GetWorldPosition(SPlayer);
            Assert.That((aim - user).Length(), Is.LessThanOrEqualTo(1.5f + CombatWindupSystem.AimExtraDistance + 0.01f), "the aim point was not clamped");
            var expected = Transform.GetWorldRotation(SPlayer).RotateVec(Vector2.UnitX);
            Assert.That(Vector2.Dot(Vector2.Normalize(aim - user), expected), Is.GreaterThan(0.99f), "the clamp changed the aim direction");
        });
    }

    /// <summary>The aim events only steer the sender's own running wind-up, with its own weapon, and are sanitized.</summary>
    [Test]
    public async Task WindupAimEventIsValidated()
    {
        var (near, far) = await Prepare();
        EntityUid foreignWeapon = default;
        await Server.WaitPost(() => foreignWeapon = SEntMan.SpawnEntity("Crowbar", SEntMan.GetComponent<TransformComponent>(near).Coordinates));

        // No wind-up running: nothing to re-aim.
        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(SPlayer), Coords(near), SEntMan.GetNetEntity(near)));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.None)));

        await Send(new CombatKickRequestEvent(Coords(near), null));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.Kick)));

        // A weapon the sender does not hold, another mob's wind-up: ignored.
        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(foreignWeapon), Coords(near), SEntMan.GetNetEntity(near)));
        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(near), Coords(near), SEntMan.GetNetEntity(near)));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingTarget, Is.Null, "an aim event for a weapon the sender does not hold was applied"));

        // Garbage coordinates keep the previous aim; a target out of reach is dropped.
        var before = default(EntityCoordinates);
        await Server.WaitPost(() => before = PlayerWindup().PendingCoordinates);
        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(SPlayer), new NetCoordinates(SEntMan.GetNetEntity(SPlayer), new Vector2(float.NaN, float.NaN)), SEntMan.GetNetEntity(near)));
        await Server.WaitAssertion(() =>
        {
            Assert.That(PlayerWindup().PendingCoordinates, Is.EqualTo(before), "NaN coordinates re-aimed the wind-up");
            Assert.That(PlayerWindup().PendingTarget, Is.Null);
        });

        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(SPlayer), Coords(far), SEntMan.GetNetEntity(far)));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingTarget, Is.Null, "an out-of-reach target was accepted by a re-aim"));

        // A sane re-aim at someone in reach goes through.
        await Send(new MeleeWindupAimEvent(SEntMan.GetNetEntity(SPlayer), Coords(near), SEntMan.GetNetEntity(near)));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingTarget, Is.EqualTo(near), "a valid re-aim was rejected"));
    }

    /// <summary>Requests come at most once per RequestMinInterval per user (a rejected one counts too).</summary>
    [Test]
    public async Task RequestsAreRateLimited()
    {
        var (near, _) = await Prepare();
        var net = SEntMan.GetNetEntity(near);
        var playerNet = SEntMan.GetNetEntity(SPlayer);

        // Garbage first, then a good kick in the same breath: the second one is inside the interval and dropped.
        await Client.WaitPost(() =>
        {
            CEntMan.EntityNetManager!.SendSystemNetworkMessage(new CombatKickRequestEvent(new NetCoordinates(playerNet, new Vector2(float.NaN, 0f)), null));
            CEntMan.EntityNetManager!.SendSystemNetworkMessage(new CombatKickRequestEvent(Coords(near), net));
        });
        await RunTicks(3);
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.None), "a request inside the rate-limit interval was accepted"));

        // Later it goes through.
        await RunSeconds(0.3f);
        await Send(new CombatKickRequestEvent(Coords(near), net));
        await Server.WaitAssertion(() => Assert.That(PlayerWindup().PendingKind, Is.EqualTo(MeleeWindupKind.Kick), "the request after the interval was refused"));
    }

    /// <summary>The aimed body part is one real part and only of the sender's own doll.</summary>
    [Test]
    public async Task InvalidBodyPartIsSanitized()
    {
        var (near, _) = await Prepare();
        var playerNet = SEntMan.GetNetEntity(SPlayer);

        await Send(new TargetChangeEvent(playerNet, TargetBodyPart.LeftArm));
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TargetingComponent>(SPlayer).Target, Is.EqualTo(TargetBodyPart.LeftArm), "a valid part was refused"));

        // Not a part at all, a mask of parts, zero: the old part stays.
        foreach (var bad in new[] { (TargetBodyPart) 0, (TargetBodyPart) 0x7777, TargetBodyPart.All, TargetBodyPart.Legs, (TargetBodyPart) ushort.MaxValue })
        {
            await Send(new TargetChangeEvent(playerNet, bad));
            await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TargetingComponent>(SPlayer).Target, Is.EqualTo(TargetBodyPart.LeftArm), $"{(ushort) bad:X} was accepted as a body part"));
        }

        // Somebody else's doll can't be changed.
        await Send(new TargetChangeEvent(SEntMan.GetNetEntity(near), TargetBodyPart.Head));
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TargetingComponent>(near).Target, Is.EqualTo(TargetBodyPart.Chest), "a client changed another mob's target part"));
    }
}
