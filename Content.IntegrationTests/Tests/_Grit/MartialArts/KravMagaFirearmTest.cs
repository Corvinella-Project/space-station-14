// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.Weapons.Multishot;
using Content.Grit.Shared.MartialArts.KravMaga;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Weapons;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Implants;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The Krav Maga firearm side, through the real shoot, action and hitscan paths:
/// aimed shot, disarm by bullet, efficient reload, one-handed dual fire and spread, and the «Отведение» of bullets and lasers.
/// </summary>
public sealed class KravMagaFirearmTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private const string Gloves = "ClothingHandsGlovesKravMaga";
    private const string Synchronizer = "GritKravMagaSynchronizerImplant";

    private SharedHandsSystem SHands => SEntMan.System<SharedHandsSystem>();
    private SharedActionsSystem SActions => SEntMan.System<SharedActionsSystem>();
    private ItemSlotsSystem SSlots => SEntMan.System<ItemSlotsSystem>();
    private InventorySystem SInventory => SEntMan.System<InventorySystem>();

    #region Helpers

    private async Task Floor()
    {
        await Server.WaitPost(() =>
        {
            for (var x = -4; x <= 14; x++)
            {
                for (var y = -4; y <= 4; y++)
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
            }
        });
        await RunTicks(2);
    }

    private async Task MakeKrav(EntityUid mob, bool implant = true)
    {
        await Server.WaitPost(() =>
        {
            SInventory.SpawnItemInSlot(mob, "gloves", Gloves, silent: true, force: true);
            if (implant)
                SEntMan.System<SharedSubdermalImplantSystem>().AddImplant(mob, Synchronizer);
        });
        await RunTicks(5);
    }

    private EntityCoordinates At(Vector2 offset) => SEntMan.GetCoordinates(PlayerCoords).Offset(offset);

    private async Task<EntityUid> SpawnMob(Vector2 offset)
    {
        EntityUid uid = default;
        await Server.WaitPost(() =>
        {
            uid = SEntMan.SpawnEntity("MobHuman", At(offset));
            SEntMan.RemoveComponent<BarotraumaComponent>(uid);
        });
        await RunTicks(3);
        return uid;
    }

    private async Task<EntityUid> Hold(EntityUid mob, string proto)
    {
        EntityUid gun = default;
        await Server.WaitPost(() =>
        {
            gun = SEntMan.SpawnEntity(proto, SEntMan.GetComponent<TransformComponent>(mob).Coordinates);
            Assert.That(SHands.TryPickupAnyHand(mob, gun, checkActionBlocker: false), $"{proto} did not fit in a hand");
            // Magazine guns spawn with the bolt open: rack them like a player would.
            if (SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(gun, out var chamber))
                SGun.SetBoltClosed(gun, chamber, true);
        });
        await RunTicks(2);
        return gun;
    }

    private async Task ZeroSpread(EntityUid gun)
    {
        await Server.WaitPost(() =>
        {
            var comp = SEntMan.GetComponent<GunComponent>(gun);
            comp.MinAngle = Angle.Zero;
            comp.MaxAngle = Angle.Zero;
            comp.AngleIncrease = Angle.Zero;
            SGun.RefreshModifiers(gun);
        });
    }

    private EntityUid KravAction(EntityUid user, string id)
    {
        var krav = SEntMan.GetComponent<KravMagaActiveComponent>(user);
        return krav.Actions[id];
    }

    private async Task Perform(EntityUid user, EntityUid action)
    {
        await Server.WaitPost(() => SActions.PerformAction(user, (action, SEntMan.GetComponent<ActionComponent>(action))));
        await RunTicks(6);
    }

    private float Damage(EntityUid mob) => (float) SEntMan.GetComponent<DamageableComponent>(mob).TotalDamage;

    private bool Carries(EntityUid owner, EntityUid item)
    {
        var x = item;
        for (var i = 0; i < 12; i++)
        {
            if (x == owner)
                return true;
            var parent = SEntMan.GetComponent<TransformComponent>(x).ParentUid;
            if (!parent.IsValid() || parent == x)
                return false;
            x = parent;
        }

        return false;
    }

    /// <summary>Combat mode and picking a gun up both put a short delay on its next shot: wait it out.</summary>
    private async Task ReadyToShoot(EntityUid user, EntityUid gun)
    {
        await Server.WaitPost(() => SEntMan.System<Content.Shared.CombatMode.SharedCombatModeSystem>().SetInCombatMode(user, true));
        for (var i = 0; i < 120 && SEntMan.GetComponent<GunComponent>(gun).NextFire > STiming.CurTime; i++)
            await RunTicks(1);
        await RunTicks(1);
    }

    private async Task Shoot(EntityUid user, EntityUid gun, EntityUid target, bool assert = true)
    {
        await ReadyToShoot(user, gun);
        await Server.WaitAssertion(() =>
        {
            var ok = SGun.AttemptShoot(user, (gun, SEntMan.GetComponent<GunComponent>(gun)),
                SEntMan.GetComponent<TransformComponent>(target).Coordinates, target);
            if (assert)
            {
                var g = SEntMan.GetComponent<GunComponent>(gun);
                var shotEv = new ShotAttemptedEvent { User = user, Used = (gun, g) };
                SEntMan.EventBus.RaiseLocalEvent(gun, ref shotEv);
                var userEv = new ShotAttemptedEvent { User = user, Used = (gun, g) };
                SEntMan.EventBus.RaiseLocalEvent(user, ref userEv);
                Assert.That(ok, $"the gun did not fire: nextFire={g.NextFire} now={STiming.CurTime} rate={g.FireRateModified} " +
                                $"canAttack={SEntMan.System<Content.Shared.ActionBlocker.ActionBlockerSystem>().CanAttack(user)} " +
                                $"chamber={SGun.GetChamberEntity(gun)} bolt={(SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(gun, out var cm) ? cm.BoltClosed : null)} gunCancel={shotEv.Cancelled} userCancel={userEv.Cancelled} ammo={SGun.GetAmmoCount(gun)} coords={g.ShootCoordinates}");
            }
        });
        await RunTicks(2);
    }

    #endregion


    /// <summary>Rounds that can still be fired: a revolver keeps its spent cartridges in the cylinder.</summary>
    private int Rounds(EntityUid gun)
    {
        return SEntMan.TryGetComponent<RevolverAmmoProviderComponent>(gun, out var revolver)
            ? revolver.Chambers.Count(c => c == true)
            : SGun.GetAmmoCount(gun);
    }

    private async Task<EntityUid> Stash(EntityUid user, string slot, string proto)
    {
        EntityUid item = default;
        await Server.WaitPost(() =>
        {
            Assert.That(SInventory.SpawnItemInSlot(user, slot, proto, silent: true, force: true), $"{proto} did not fit {slot}");
            Assert.That(SInventory.TryGetSlotEntity(user, slot, out var e));
            item = e!.Value;
        });
        return item;
    }

    /// <summary>Puts loose items into the user's backpack (a nested source for the reload).</summary>
    private async Task<List<EntityUid>> Pack(EntityUid user, string proto, int count)
    {
        var items = new List<EntityUid>();
        await Server.WaitPost(() =>
        {
            if (!SInventory.TryGetSlotEntity(user, "back", out var pack))
            {
                SInventory.SpawnItemInSlot(user, "back", "ClothingBackpack", silent: true, force: true);
                SInventory.TryGetSlotEntity(user, "back", out pack);
            }

            var container = SEntMan.GetComponent<StorageComponent>(pack!.Value).Container;
            for (var i = 0; i < count; i++)
            {
                var item = SEntMan.SpawnEntity(proto, SEntMan.GetComponent<TransformComponent>(user).Coordinates);
                Assert.That(SEntMan.System<SharedContainerSystem>().Insert(item, container), $"{proto} did not go in the backpack");
                items.Add(item);
            }
        });
        return items;
    }

    #region Aimed shot

    [Test]
    public async Task AimedShotZoomsShootsCancelsAndCoolsDown()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var pistol = await Hold(SPlayer, "WeaponPistolViper");
        await RunSeconds(2f);
        var victim = await SpawnMob(new Vector2(4, 0));
        var action = KravAction(SPlayer, "ActionGritKravMagaAimedShot");
        var scale0 = SEntMan.GetComponent<Robust.Shared.GameObjects.EyeComponent>(SPlayer).PvsScale;

        await Perform(SPlayer, action);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), "aiming starts");
            Assert.That(SEntMan.GetComponent<ActionComponent>(action).Toggled, "the action shows as toggled");
            Assert.That(SEntMan.GetComponent<Robust.Shared.GameObjects.EyeComponent>(SPlayer).PvsScale, Is.GreaterThan(scale0), "the view is wider");
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<KravMagaAimingComponent>(CPlayer), "the aiming state reaches the client");
            Assert.That(CEntMan.GetComponent<KravMagaAimingComponent>(CPlayer).MaxOffset, Is.GreaterThan(3f));
        });

        // Shooting works in the mode.
        var ammo = SGun.GetAmmoCount(pistol);
        await Shoot(SPlayer, pistol, victim);
        Assert.That(SGun.GetAmmoCount(pistol), Is.EqualTo(ammo - 1), "a shot fired while aiming");
        Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), "a shot does not end the aim");

        // Pressing again cancels and starts the cooldown.
        await Perform(SPlayer, action);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), Is.False, "pressed again, the aim is cancelled");
            var comp = SEntMan.GetComponent<ActionComponent>(action);
            Assert.That(comp.Toggled, Is.False);
            Assert.That(comp.Cooldown, Is.Not.Null, "the cooldown starts when the aim ends");
            Assert.That((comp.Cooldown!.Value.End - STiming.CurTime).TotalSeconds, Is.InRange(18.5, 20.5));
        });
        await Client.WaitAssertion(() => Assert.That(CEntMan.HasComponent<KravMagaAimingComponent>(CPlayer), Is.False));

        // Left alone, the aim lasts 10 s.
        await RunSeconds(21f);
        await Perform(SPlayer, action);
        await RunSeconds(9f);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), "still aiming at 9 s"));
        await RunSeconds(2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), Is.False, "the aim ends after 10 s");
            Assert.That(SEntMan.GetComponent<ActionComponent>(action).Cooldown, Is.Not.Null, "and the cooldown starts then");
            Assert.That(SEntMan.GetComponent<ActionComponent>(action).Toggled, Is.False);
        });

        // Putting the gun away also ends it.
        await RunSeconds(21f);
        await Perform(SPlayer, action);
        await Server.WaitPost(() => SHands.TryDrop(SPlayer, pistol, checkActionBlocker: false));
        await RunTicks(3);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<KravMagaAimingComponent>(SPlayer), Is.False, "no gun, no aim"));
    }

    #endregion

    #region Disarm

    [Test]
    public async Task DisarmByBulletStripsTheFirstTargetOnce()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var pistol = await Hold(SPlayer, "WeaponPistolViper");
        await ZeroSpread(pistol);
        await RunSeconds(2f);
        var victim = await SpawnMob(new Vector2(3, 0));
        EntityUid crowbar = default, wrench = default;
        await Server.WaitPost(() =>
        {
            crowbar = SEntMan.SpawnEntity("Crowbar", At(new Vector2(3, 0)));
            wrench = SEntMan.SpawnEntity("Wrench", At(new Vector2(3, 0)));
            SHands.TryPickupAnyHand(victim, crowbar, checkActionBlocker: false);
            SHands.TryPickupAnyHand(victim, wrench, checkActionBlocker: false);
        });
        await RunTicks(2);
        Assert.That(SHands.EnumerateHeld(victim).Count(), Is.EqualTo(2));

        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaDisarm"));
        Assert.That(SEntMan.GetComponent<KravMagaActiveComponent>(SPlayer).Armed, Is.EqualTo(KravMagaAbility.Disarm));

        await Shoot(SPlayer, pistol, victim);
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Damage(victim), Is.GreaterThan(0f), "the bullet hit");
            Assert.That(SHands.EnumerateHeld(victim).Count(), Is.EqualTo(0), "the first one damaged drops everything");
            Assert.That(SEntMan.GetComponent<KravMagaActiveComponent>(SPlayer).Armed, Is.EqualTo(KravMagaAbility.None), "the ability is spent");
        });

        // Spent: the next bullet does not strip again.
        await Server.WaitPost(() =>
        {
            SHands.TryPickupAnyHand(victim, crowbar, checkActionBlocker: false);
        });
        await RunSeconds(1f);
        await Shoot(SPlayer, pistol, victim);
        await RunSeconds(1f);
        await Server.WaitAssertion(() => Assert.That(SHands.IsHolding(victim, crowbar), "a spent disarm does nothing"));
    }

    #endregion


    #region Reload

    private async Task EmptyMagazineGun(EntityUid gun)
    {
        await Server.WaitPost(() =>
        {
            if (SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(gun, out var chamber))
                SGun.SetBoltClosed(gun, chamber, false); // opening the bolt throws the chambered round out
            if (SSlots.TryEject(gun, SharedGunSystem.MagazineSlot, null, out var old))
                SEntMan.DeleteEntity(old.Value);
            var empty = SEntMan.SpawnEntity("MagazinePistolEmpty", SEntMan.GetComponent<TransformComponent>(gun).Coordinates);
            Assert.That(SSlots.TryInsert(gun, SharedGunSystem.MagazineSlot, empty, null));
            if (SSlots.TryEject(gun, "gun_chamber", null, out var round))
                SEntMan.DeleteEntity(round.Value);
        });
        await RunTicks(2);
    }

    private EntityUid? MagazineOf(EntityUid gun)
    {
        return SSlots.TryGetSlot(gun, SharedGunSystem.MagazineSlot, out var slot) ? slot.Item : null;
    }

    [Test]
    public async Task EfficientReloadMagazineGun()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var pistol = await Hold(SPlayer, "WeaponPistolViper");
        await EmptyMagazineGun(pistol);
        var oldEmpty = MagazineOf(pistol)!.Value;
        var full = await Stash(SPlayer, "pocket1", "MagazinePistol");
        Assert.That(SGun.GetAmmoCount(pistol), Is.EqualTo(0), "the gun starts empty");

        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(MagazineOf(pistol), Is.EqualTo(full), "the full magazine is in the gun");
            Assert.That(SGun.GetAmmoCount(pistol), Is.GreaterThanOrEqualTo(10), "and the gun is ready to fire");
            Assert.That(SEntMan.EntityExists(oldEmpty) && Carries(SPlayer, oldEmpty), "the empty magazine is kept");
        });
    }

    [Test]
    public async Task EfficientReloadBallisticGunFromABackpack()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var gun = await Hold(SPlayer, "WeaponPistolEchis");
        string? proto = null;
        await Server.WaitPost(() =>
        {
            var comp = SEntMan.GetComponent<BallisticAmmoProviderComponent>(gun);
            proto = comp.Proto;
            var take = new TakeAmmoEvent(100, new List<(EntityUid? Entity, Content.Shared.Weapons.Ranged.IShootable Shootable)>(), SEntMan.GetComponent<TransformComponent>(gun).Coordinates, SPlayer);
            SEntMan.EventBus.RaiseLocalEvent(gun, take);
            foreach (var (e, _) in take.Ammo)
            {
                if (e != null)
                    SEntMan.DeleteEntity(e.Value);
            }
        });
        Assert.That(proto, Is.Not.Null);
        Assert.That(SGun.GetAmmoCount(gun), Is.EqualTo(0));
        var rounds = await Pack(SPlayer, proto!, 4);

        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SGun.GetAmmoCount(gun), Is.EqualTo(4), "the loose rounds from the backpack are loaded");
            Assert.That(rounds.All(r => SEntMan.EntityExists(r)), "no round is lost");
        });
    }

    [Test]
    public async Task EfficientReloadRevolverReplacesSpentRounds()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var revolver = await Hold(SPlayer, "WeaponRevolverPython");
        await ZeroSpread(revolver);
        await RunSeconds(2f);
        var target = await SpawnMob(new Vector2(4, 0));
        var capacity = SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver).Capacity;
        var proto = SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver).FillPrototype.ToString()!;

        // Two spent, the rest still loaded.
        await Shoot(SPlayer, revolver, target);
        await RunSeconds(1.5f);
        await Shoot(SPlayer, revolver, target);
        await RunSeconds(1f);
        {
            var rv = SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver);
            Assert.That(Rounds(revolver), Is.EqualTo(capacity - 2),
                $"chambers=[{string.Join(",", rv.Chambers)}] current={rv.CurrentIndex} nextFire={SEntMan.GetComponent<GunComponent>(revolver).NextFire} now={STiming.CurTime}");
        }

        var spare = await Pack(SPlayer, proto, 2);
        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Rounds(revolver), Is.EqualTo(capacity), "spent rounds are replaced, the cylinder is full");
            var comp = SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver);
            Assert.That(comp.Chambers.All(c => c != false), "no spent chamber is left");
        });

        // Empty cylinder and a speed loader.
        await Server.WaitPost(() => SEntMan.System<SharedGunSystem>().EmptyRevolver((revolver, SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver))));
        await RunTicks(2);
        Assert.That(Rounds(revolver), Is.EqualTo(0));
        var loaders = await Pack(SPlayer, "SpeedLoaderMagnum", 1);
        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() => Assert.That(Rounds(revolver), Is.GreaterThan(0), "a speed loader refills an empty cylinder"));
    }

    /// <summary>«Тычок в глаза»: stacks pile up the blur but share one timer that every new poke resets to 40 s.</summary>
    [Test]
    public async Task EyePokeStacksShareOneTimerThatEveryPokeResets()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var victim = await SpawnMob(new Vector2(2, 0));
        var krav = SEntMan.System<KravMagaSystem>();
        KravMagaPrototype proto = default!;
        await Server.WaitPost(() =>
        {
            proto = krav.Settings(SEntMan.GetComponent<KravMagaActiveComponent>(SPlayer));
            krav.ApplyEyePoke(victim, proto);
        });
        Assert.That(proto.EyeStackTime, Is.EqualTo(TimeSpan.FromSeconds(40)));

        await RunSeconds(25f);
        await Server.WaitPost(() => krav.ApplyEyePoke(victim, proto));
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<KravMagaEyePokedComponent>(victim).Stacks, Is.EqualTo(2)));

        // 25 s after the second poke is 50 s after the first: the first stack would be gone if it had its own timer.
        await RunSeconds(25f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<KravMagaEyePokedComponent>(victim).Stacks, Is.EqualTo(2), "the first poke's stack lives on with the second"));

        // A third poke renews everything again.
        await Server.WaitPost(() => krav.ApplyEyePoke(victim, proto));
        await RunSeconds(30f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<KravMagaEyePokedComponent>(victim).Stacks, Is.EqualTo(3), "30 s after the last poke nothing has faded"));

        // 40 s after the last poke all stacks fade together.
        await RunSeconds(12f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.HasComponent<KravMagaEyePokedComponent>(victim), Is.False, "all stacks fade together 40 s after the last poke"));
    }

    #region Two guns, reloaded through the real client action

    private async Task ClientReload()
    {
        var action = ToClient(KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new RequestPerformActionEvent(CEntMan.GetNetEntity(action))));
        await RunTicks(10);
    }

    private async Task Unload(EntityUid gun)
    {
        if (SEntMan.HasComponent<RevolverAmmoProviderComponent>(gun))
        {
            await Server.WaitPost(() => SGun.EmptyRevolver((gun, SEntMan.GetComponent<RevolverAmmoProviderComponent>(gun))));
            await RunTicks(2);
        }
        else if (SSlots.TryGetSlot(gun, SharedGunSystem.MagazineSlot, out _))
            await EmptyMagazineGun(gun);
        else
        {
            await Server.WaitPost(() =>
            {
                var take = new TakeAmmoEvent(100, new List<(EntityUid? Entity, Content.Shared.Weapons.Ranged.IShootable Shootable)>(), SEntMan.GetComponent<TransformComponent>(gun).Coordinates, SPlayer);
                SEntMan.EventBus.RaiseLocalEvent(gun, take);
                foreach (var (e, _) in take.Ammo)
                {
                    if (e != null)
                        SEntMan.DeleteEntity(e.Value);
                }
            });
            await RunTicks(2);
        }
    }

    private async Task<List<EntityUid>> PackInto(EntityUid user, string slot, string container, string proto, int count)
    {
        var items = new List<EntityUid>();
        await Server.WaitPost(() =>
        {
            if (!SInventory.TryGetSlotEntity(user, slot, out var holder))
            {
                SInventory.SpawnItemInSlot(user, slot, container, silent: true, force: true);
                SInventory.TryGetSlotEntity(user, slot, out holder);
            }

            var storage = SEntMan.GetComponent<StorageComponent>(holder!.Value).Container;
            for (var i = 0; i < count; i++)
            {
                var item = SEntMan.SpawnEntity(proto, SEntMan.GetComponent<TransformComponent>(user).Coordinates);
                Assert.That(SEntMan.System<SharedContainerSystem>().Insert(item, storage), $"{proto} did not go in {container}");
                items.Add(item);
            }
        });
        return items;
    }

    /// <summary>Two guns, one in each hand, reloaded in one press of the action sent by the client.</summary>
    [TestCase("WeaponRevolverPython", "WeaponRevolverPython", "back", "back")]
    [TestCase("WeaponPistolViper", "WeaponPistolViper", "pocket1", "belt")]
    [TestCase("WeaponPistolViper", "WeaponPistolViper", "belt", "back")]
    [TestCase("WeaponPistolViper", "WeaponPistolViper", "pocket1", "pocket2")]
    [TestCase("WeaponPistolViper", "WeaponRevolverPython", "belt", "back")]
    [TestCase("WeaponPistolEchis", "WeaponPistolEchis", "back", "back")]
    [TestCase("WeaponRevolverPython", "WeaponPistolEchis", "belt", "back")]
    public async Task ClientEfficientReloadFillsBothGuns(string firstProto, string secondProto, string firstFrom, string secondFrom)
    {
        await Floor();
        await MakeKrav(SPlayer);
        var first = await Hold(SPlayer, firstProto);
        var second = await Hold(SPlayer, secondProto);
        await Unload(first);
        await Unload(second);
        Assert.That(Rounds(first), Is.EqualTo(0));
        Assert.That(Rounds(second), Is.EqualTo(0));

        // Where the ammunition for each gun comes from: a pocket, the belt or the backpack.
        async Task Supply(EntityUid gun, string proto, string from)
        {
            var container = from == "belt" ? "ClothingBeltMilitaryWebbing" : "ClothingBackpack";
            if (SEntMan.TryGetComponent<RevolverAmmoProviderComponent>(gun, out var revolver))
                await PackInto(SPlayer, from == "back" || from == "belt" ? from : "back", container, revolver.FillPrototype.ToString()!, revolver.Capacity);
            else if (SSlots.TryGetSlot(gun, SharedGunSystem.MagazineSlot, out _))
            {
                if (from.StartsWith("pocket"))
                    await Stash(SPlayer, from, "MagazinePistol");
                else
                    await PackInto(SPlayer, from, container, "MagazinePistol", 1);
            }
            else
                await PackInto(SPlayer, from, container, SEntMan.GetComponent<BallisticAmmoProviderComponent>(gun).Proto!, 8);
        }

        await Supply(first, firstProto, firstFrom);
        await Supply(second, secondProto, secondFrom);

        await ClientReload();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Rounds(first), Is.GreaterThanOrEqualTo(5), $"the first gun ({firstProto}) is reloaded");
            Assert.That(Rounds(second), Is.GreaterThanOrEqualTo(5), $"the second gun ({secondProto}) is reloaded too");
        });
    }

    [Test]
    public async Task ClientEfficientReloadUsesAMagazineHeldInTheOtherHand()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var gun = await Hold(SPlayer, "WeaponPistolViper");
        await EmptyMagazineGun(gun);
        var spare = await Hold(SPlayer, "MagazinePistol");
        await ClientReload();
        await Server.WaitAssertion(() =>
        {
            Assert.That(MagazineOf(gun), Is.EqualTo(spare), "the magazine from the other hand is loaded");
            Assert.That(SGun.GetAmmoCount(gun), Is.GreaterThanOrEqualTo(10));
        });
    }

    #endregion

    [Test]
    public async Task EfficientReloadTwoGunsEachGetsItsOwnMagazine()
    {
        await Floor();
        await MakeKrav(SPlayer);
        var left = await Hold(SPlayer, "WeaponPistolViper");
        var right = await Hold(SPlayer, "WeaponPistolViper");
        await EmptyMagazineGun(left);
        await EmptyMagazineGun(right);
        var emptyA = MagazineOf(left)!.Value;
        var emptyB = MagazineOf(right)!.Value;
        var fullA = await Stash(SPlayer, "pocket1", "MagazinePistol");
        var fullB = await Stash(SPlayer, "pocket2", "MagazinePistol");

        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SGun.GetAmmoCount(left), Is.GreaterThanOrEqualTo(10), "the first gun is loaded");
            Assert.That(SGun.GetAmmoCount(right), Is.GreaterThanOrEqualTo(10), "the second gun is loaded too");
            Assert.That(MagazineOf(left), Is.Not.EqualTo(MagazineOf(right)), "two guns, two different magazines");
            Assert.That(new[] { fullA, fullB }, Is.EquivalentTo(new[] { MagazineOf(left)!.Value, MagazineOf(right)!.Value }));
            Assert.That(Carries(SPlayer, emptyA) && Carries(SPlayer, emptyB), "both empty magazines are kept");
        });

        // Different kinds at once: a pistol and a revolver.
        await Server.WaitPost(() => SHands.TryDrop(SPlayer, right, checkActionBlocker: false));
        var revolver = await Hold(SPlayer, "WeaponRevolverPython");
        await EmptyMagazineGun(left);
        await Server.WaitPost(() => SEntMan.System<SharedGunSystem>().EmptyRevolver((revolver, SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver))));
        await Pack(SPlayer, "MagazinePistol", 1);
        await Pack(SPlayer, SEntMan.GetComponent<RevolverAmmoProviderComponent>(revolver).FillPrototype.ToString()!, 6);
        await Perform(SPlayer, KravAction(SPlayer, "ActionGritKravMagaReload"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SGun.GetAmmoCount(left), Is.GreaterThanOrEqualTo(10), "the pistol is reloaded");
            Assert.That(SGun.GetAmmoCount(revolver), Is.EqualTo(6), "and the revolver in the other hand");
        });
    }

    #endregion

    #region One-handed fire and spread

    private async Task RequestShoot(EntityUid gun, EntityUid target)
    {
        await SetCombatMode(true);
        await RunSeconds(1f); // combat mode puts a short delay on the guns
        var coords = FromServer(SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        var netGun = FromServer(gun);
        var netTarget = FromServer(target);
        await Client.WaitPost(() =>
        {
            CEntMan.RaisePredictiveEvent(new RequestShootEvent
            {
                Gun = netGun,
                Coordinates = coords,
                Target = netTarget,
                Continuous = false,
            });
        });
        await RunTicks(5);
    }

    [TestCase("WeaponPistolViper", "WeaponPistolViper")]
    [TestCase("WeaponPistolViper", "WeaponRevolverPython")]
    [TestCase("WeaponPistolViper", "WeaponPistolEchis")]
    public async Task OneGunInEachHandBothFire(string first, string second)
    {
        await Floor();
        await MakeKrav(SPlayer);
        var a = await Hold(SPlayer, first);
        var b = await Hold(SPlayer, second);
        await RunSeconds(2.5f);
        var victim = await SpawnMob(new Vector2(5, 0));
        var ammoA = SGun.GetAmmoCount(a);
        var ammoB = SGun.GetAmmoCount(b);
        var nextB = SEntMan.GetComponent<GunComponent>(b).NextFire;

        await RequestShoot(a, victim);
        await RunSeconds(0.5f);
        Assert.That(SGun.GetAmmoCount(a), Is.EqualTo(ammoA - 1), "the requested gun fired");
        var gb = SEntMan.GetComponent<GunComponent>(b);
        // A fired gun pushes its next shot out; a self-refilling gun may already have its round back.
        Assert.That(gb.NextFire, Is.GreaterThan(nextB),
            $"the gun in the other hand fired with it: nextFire={gb.NextFire} now={STiming.CurTime} multishot={SEntMan.HasComponent<MultishotComponent>(b)} wield={SEntMan.HasComponent<GunRequiresWieldComponent>(b)}");
    }

    [Test]
    public async Task PistolsKeepSingleHandSpreadWhenDualWielded()
    {
        await Floor();
        var a = await Hold(SPlayer, "WeaponPistolViper");
        var single = SEntMan.GetComponent<GunComponent>(a).MaxAngleModified;
        var b = await Hold(SPlayer, "WeaponPistolViper");
        var dual = SEntMan.GetComponent<GunComponent>(a).MaxAngleModified;
        Assert.That(dual.Degrees, Is.GreaterThan(single.Degrees), "ordinary dual wield makes the spread worse");

        await MakeKrav(SPlayer);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<GunComponent>(a).MaxAngleModified.Degrees, Is.EqualTo(single.Degrees).Within(0.01), "Krav Maga: the usual one-pistol spread");
            Assert.That(SEntMan.GetComponent<GunComponent>(b).MaxAngleModified.Degrees, Is.EqualTo(single.Degrees).Within(0.01));
            Assert.That(SEntMan.GetComponent<GunComponent>(a).MinAngleModified.Degrees, Is.EqualTo(SEntMan.GetComponent<GunComponent>(a).MinAngle.Degrees).Within(0.01));
            Assert.That(SEntMan.GetComponent<MultishotComponent>(a).MultishotAffected, "the dual wield state itself stays");
        });

        // The miss chance of dual wielding is gone too.
        await Server.WaitAssertion(() =>
        {
            var bullet = SEntMan.SpawnEntity("BulletPistol", At(Vector2.Zero));
            var ev = new AmmoShotEvent { FiredProjectiles = new List<EntityUid> { bullet } };
            SEntMan.EventBus.RaiseLocalEvent(a, ev);
            Assert.That(SEntMan.HasComponent<Content.Goobstation.Shared.Weapons.MissChance.MissChanceComponent>(bullet), Is.False, "no dual wield miss chance");
        });

        // Gloves off: the penalty is back.
        await Server.WaitPost(() => SInventory.TryUnequip(SPlayer, "gloves", force: true));
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<GunComponent>(a).MaxAngleModified.Degrees, Is.EqualTo(dual.Degrees).Within(0.01), "without Krav Maga the dual wield spread returns");
            var bullet = SEntMan.SpawnEntity("BulletPistol", At(Vector2.Zero));
            SEntMan.EventBus.RaiseLocalEvent(a, new AmmoShotEvent { FiredProjectiles = new List<EntityUid> { bullet } });
            Assert.That(SEntMan.HasComponent<Content.Goobstation.Shared.Weapons.MissChance.MissChanceComponent>(bullet), "the miss chance is back");
        });
    }

    [Test]
    public async Task SubMachineGunsHeldInOneHandGetTheWieldBonus()
    {
        await Floor();
        var smg = await Hold(SPlayer, "WeaponSubMachineGunDrozd");
        var plain = SEntMan.GetComponent<GunComponent>(smg);
        var plainMin = plain.MinAngleModified;
        var plainMax = plain.MaxAngleModified;
        var bonus = SEntMan.GetComponent<GunWieldBonusComponent>(smg);

        await MakeKrav(SPlayer);
        await Server.WaitAssertion(() =>
        {
            var gun = SEntMan.GetComponent<GunComponent>(smg);
            Assert.That(SEntMan.GetComponent<WieldableComponent>(smg).Wielded, Is.False, "it is still held in one hand");
            Assert.That(gun.MaxAngleModified.Degrees, Is.EqualTo((plainMax + bonus.MaxAngle).Degrees).Within(0.01), "as accurate as in two hands: max");
            Assert.That(gun.MinAngleModified.Degrees, Is.EqualTo((plainMin + bonus.MinAngle).Degrees).Within(0.01), "as accurate as in two hands: min");
        });

        // Two of them, one in each hand: each is accurate and carries no dual wield penalty.
        var second = await Hold(SPlayer, "WeaponSubMachineGunDrozd");
        await Server.WaitAssertion(() =>
        {
            foreach (var gunUid in new[] { smg, second })
            {
                var gun = SEntMan.GetComponent<GunComponent>(gunUid);
                Assert.That(gun.MaxAngleModified.Degrees, Is.EqualTo((plainMax + bonus.MaxAngle).Degrees).Within(0.01), "two SMGs: still the wielded accuracy");
            }
        });

        // Gloves off: the plain spread (dual wield penalty included) is back.
        await Server.WaitPost(() => SHands.TryDrop(SPlayer, second, checkActionBlocker: false));
        await Server.WaitPost(() => SInventory.TryUnequip(SPlayer, "gloves", force: true));
        await RunTicks(5);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<GunComponent>(smg).MaxAngleModified.Degrees, Is.EqualTo(plainMax.Degrees).Within(0.01), "no Krav Maga, no bonus"));
    }

    [Test]
    public async Task GunsThatNeedTwoHandsAreNotMadeOneHanded()
    {
        await Floor();
        var rifle = await Hold(SPlayer, "WeaponLeverChester");
        var before = SEntMan.GetComponent<GunComponent>(rifle).MaxAngleModified;
        await MakeKrav(SPlayer);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<GunComponent>(rifle).MaxAngleModified.Degrees, Is.EqualTo(before.Degrees).Within(0.01), "a gun that requires wielding gets no one-hand bonus"));
    }

    /// <summary>
    /// A gun in a two-handed grip is not a one-handed gun: the passive must not strip its dual wield penalties.
    /// Needs a third hand, because wielding normally takes the other one.
    /// </summary>
    [Test]
    public async Task WieldedGunsAreNotCountedAsOneHanded()
    {
        await Floor();
        await Server.WaitPost(() => SHands.AddHand(SPlayer, "third", HandLocation.Middle));
        await RunTicks(2);

        var smg = await Hold(SPlayer, "WeaponSubMachineGunDrozd");
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.System<SharedWieldableSystem>().TryWield(smg, SEntMan.GetComponent<WieldableComponent>(smg), SPlayer), "the SMG goes into a two-handed grip"));
        await RunTicks(2);
        var pistol = await Hold(SPlayer, "WeaponPistolViper");
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<WieldableComponent>(smg).Wielded, "still wielded with a pistol in the third hand"));

        var wieldedMax = SEntMan.GetComponent<GunComponent>(smg).MaxAngleModified;
        var pistolMax = SEntMan.GetComponent<GunComponent>(pistol).MaxAngleModified;
        Assert.That(SEntMan.GetComponent<MultishotComponent>(smg).MultishotAffected, "two multishot guns: the dual wield state is on");

        await MakeKrav(SPlayer);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<GunComponent>(smg).MaxAngleModified.Degrees, Is.EqualTo(wieldedMax.Degrees).Within(0.01),
                "the wielded SMG gets nothing from the one-handed passive, the dual wield penalty stays");
            Assert.That(SEntMan.GetComponent<GunComponent>(pistol).MaxAngleModified.Degrees, Is.LessThan(pistolMax.Degrees),
                "the pistol in a single hand does get it");
        });
    }

    #endregion

    #region Deflection

    private static void RaiseShove(IEntityManager entMan, EntityUid user, EntityUid target)
    {
        // Corvinella - «Отведение» is applied when the shove really lands.
        var shove = new CombatShoveLandedEvent(user, target, user);
        entMan.EventBus.RaiseEvent(EventSource.Local, ref shove);
    }

    [Test]
    public async Task HitscanPassesThroughTheDeflectingUser()
    {
        await Floor();
        var krav = await SpawnMob(new Vector2(2.5f, 0));
        await MakeKrav(krav);
        var victim = await SpawnMob(new Vector2(5, 0));
        var laser = await Hold(SPlayer, "WeaponLaserGun");
        await RunSeconds(2.5f);

        // Control: no shove, the laser stops on the first body.
        var kravBefore = Damage(krav);
        await Shoot(SPlayer, laser, victim);
        await RunSeconds(0.5f);
        Assert.That(Damage(krav), Is.GreaterThan(kravBefore), "without a shove the laser hits the user in front");
        Assert.That(Damage(victim), Is.EqualTo(0f));

        // After the shove: through the user, on to the victim.
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<KravMagaActiveComponent>(krav), "the shover is a Krav Maga fighter"));
        await Server.WaitPost(() => RaiseShove(SEntMan, krav, SPlayer));
        await RunTicks(6);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<KravMagaDeflectedComponent>(SPlayer).Deflectors, Has.Count.EqualTo(1)));
        await Client.WaitAssertion(() =>
        {
            // The predicting client sees the same: the ray would go through.
            var cKrav = ToClient(krav);
            Assert.That(CEntMan.GetComponent<KravMagaDeflectedComponent>(CPlayer).Deflectors, Has.Count.EqualTo(1), "the deflection reaches the client");
            var pass = new HitscanPassThroughEvent(CPlayer, cKrav);
            CEntMan.EventBus.RaiseLocalEvent(CPlayer, ref pass);
            Assert.That(pass.Ignored, "the predicted ray ignores the user");
            var other = new HitscanPassThroughEvent(CPlayer, CPlayer);
            CEntMan.EventBus.RaiseLocalEvent(CPlayer, ref other);
            Assert.That(other.Ignored, Is.False, "and nobody else");
        });

        await RunSeconds(0.6f);
        kravBefore = Damage(krav);
        var victimBefore = Damage(victim);
        await Shoot(SPlayer, laser, victim);
        await RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Damage(krav), Is.EqualTo(kravBefore), "the laser went through the user");
            Assert.That(Damage(victim), Is.GreaterThan(victimBefore), "and hit what is behind");
        });

        // After the 1.5 s window it stops again.
        await RunSeconds(3f);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<KravMagaDeflectedComponent>(SPlayer), Is.False, "the deflection wears off"));
        await Client.WaitAssertion(() =>
        {
            var pass = new HitscanPassThroughEvent(CPlayer, ToClient(krav));
            CEntMan.EventBus.RaiseLocalEvent(CPlayer, ref pass);
            Assert.That(pass.Ignored, Is.False);
        });
        kravBefore = Damage(krav);
        await Shoot(SPlayer, laser, victim);
        await RunSeconds(0.5f);
        Assert.That(Damage(krav), Is.GreaterThan(kravBefore), "the laser hits the user again");
    }

    [Test]
    public async Task BulletsPassThroughTheDeflectingUser()
    {
        await Floor();
        var krav = await SpawnMob(new Vector2(2.5f, 0));
        await MakeKrav(krav);
        var victim = await SpawnMob(new Vector2(5, 0));
        var pistol = await Hold(SPlayer, "WeaponPistolViper");
        await ZeroSpread(pistol);
        await RunSeconds(2.5f);

        var kravBefore = Damage(krav);
        await Shoot(SPlayer, pistol, victim);
        await RunSeconds(1f);
        Assert.That(Damage(krav), Is.GreaterThan(kravBefore + 3f), "without a shove the bullet hits the user in front");

        await Server.WaitPost(() => RaiseShove(SEntMan, krav, SPlayer));
        await RunTicks(2);
        kravBefore = Damage(krav);
        var victimBefore = Damage(victim);
        await Shoot(SPlayer, pistol, victim);
        await RunSeconds(1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Damage(krav), Is.EqualTo(kravBefore).Within(1f), "the bullet went through the user");
            Assert.That(Damage(victim), Is.GreaterThan(victimBefore), "and hit what is behind");
        });
    }

    #endregion
}
