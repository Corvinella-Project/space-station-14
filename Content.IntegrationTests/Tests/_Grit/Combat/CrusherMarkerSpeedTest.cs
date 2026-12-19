// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Weapons.Marker;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;

#nullable enable

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The crusher kinetic marker fires BulletCharge at the proto-kinetic accelerator's projectile speed,
/// and the bolt still marks the victim.
/// </summary>
public sealed class CrusherMarkerSpeedTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task MarkerBoltFliesAtPkaSpeed()
    {
        EntityUid weapon = default, target = default;
        await Server.WaitPost(() =>
        {
            var pcoords = SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates;
            SEntMan.EnsureComponent<BiomeComponent>(SEntMan.GetComponent<TransformComponent>(SPlayer).MapUid!.Value);
            weapon = SEntMan.SpawnEntity("WeaponCrusherGlaive", pcoords);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, weapon, checkActionBlocker: false), Is.True, "pickup");
            var up = SEntMan.SpawnEntity("CrusherUpgradeMainMarker", pcoords);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(weapon, "upgrade_slot_main", up, null), Is.True, "insert");
            Assert.That(SEntMan.System<SharedWieldableSystem>().TryWield(weapon, SEntMan.GetComponent<WieldableComponent>(weapon), SPlayer), Is.True, "wield");
            target = SEntMan.SpawnEntity("MobHuman", pcoords.Offset(new System.Numerics.Vector2(2f, 0f)));
        });
        await RunTicks(5);
        await Server.WaitPost(() => SCombatMode.SetInCombatMode(SPlayer, true));
        await RunSeconds(2.5f);

        var gunSpeed = 0f;
        var pkaSpeed = 0f;
        await Server.WaitPost(() =>
        {
            var gun = SEntMan.GetComponent<GunComponent>(weapon);
            gunSpeed = gun.ProjectileSpeedModified;
            var pka = SEntMan.SpawnEntity("WeaponProtoKineticAccelerator", SEntMan.GetComponent<TransformComponent>(SPlayer).Coordinates);
            pkaSpeed = SEntMan.GetComponent<GunComponent>(pka).ProjectileSpeedModified;
            SEntMan.DeleteEntity(pka);
            var tc = SEntMan.GetComponent<TransformComponent>(target).Coordinates;
            Assert.That(SEntMan.System<SharedGunSystem>().AttemptShoot(SPlayer, (weapon, gun), tc, target), Is.True, "marker shot failed");
        });
        await RunTicks(1);

        var boltSpeed = -1f;
        await Server.WaitPost(() =>
        {
            var q = SEntMan.EntityQueryEnumerator<MetaDataComponent, PhysicsComponent>();
            while (q.MoveNext(out _, out var meta, out var phys))
            {
                if (meta.EntityPrototype?.ID == "BulletCharge")
                    boltSpeed = phys.LinearVelocity.Length();
            }
        });
        await RunSeconds(1f);
        var marked = false;
        await Server.WaitPost(() => marked = SEntMan.HasComponent<DamageMarkerComponent>(target));

        TestContext.Out.WriteLine($"marker gun speed {gunSpeed}, PKA gun speed {pkaSpeed}, bolt velocity {boltSpeed}, marked {marked}");
        Assert.That(gunSpeed, Is.EqualTo(pkaSpeed).Within(0.01f), "marker projectile speed differs from the PKA");
        Assert.That(boltSpeed, Is.GreaterThan(0f), "no BulletCharge in flight");
        Assert.That(boltSpeed, Is.EqualTo(pkaSpeed).Within(1f), "the bolt does not fly at the PKA speed");
        Assert.That(marked, Is.True, "the marker bolt did not mark the target");
    }
}
