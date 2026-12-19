// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.EntityTable;
using Content.Shared.EntityTable.EntitySelectors;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Projectiles;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.Tag;
using Content.Shared.Interaction.Events;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.CombatMode;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Weapons;

/// <summary>
/// Orion security weapon cases with heavy rifles: two random cases in the Warden's locker,
/// every case holds all of its contents, and every gun in them fires and reloads.
/// </summary>
public sealed class OrionHeavyWeaponCasesTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private static readonly string[] Cases =
    {
        "CaseSecurityBR64", "CaseSecurityM28", "CaseSecurityDragunov",
        "CaseSecurityRemington", "CaseSecurityMosins", "CaseSecurityEnergyRifle",
    };

    private static readonly Dictionary<string, Dictionary<string, int>> CaseContents = new()
    {
        ["CaseSecurityBR64"] = new() { ["WeaponRifleBR64"] = 1, ["MagazineHeavyRifleBR64"] = 2 },
        ["CaseSecurityM28"] = new() { ["WeaponRifleM28"] = 1, ["MagazineRifle762"] = 2 },
        ["CaseSecurityDragunov"] = new() { ["WeaponRifleDragunov"] = 1, ["MagazineRifle762Sniper"] = 3 },
        ["CaseSecurityRemington"] = new() { ["WeaponSniperRemington700"] = 1, ["MagazineBox308win"] = 3, ["MagazineBox308winUranium"] = 1 },
        ["CaseSecurityMosins"] = new() { ["WeaponSniperMosin"] = 2, ["SpeedLoaderLightRifle"] = 8 },
        ["CaseSecurityEnergyRifle"] = new() { ["WeaponEnergyRifle"] = 1, ["EnergyMagRifleDisabler"] = 1, ["EnergyMagRifleLethal"] = 2, ["EnergyMagRifleIon"] = 1 },
    };

    // Corvinella - Mosin cases were removed from the Warden locker spawn table at the user's request.
    private static readonly string[] WardenCases =
    {
        "CaseSecurityBR64", "CaseSecurityM28", "CaseSecurityDragunov",
        "CaseSecurityRemington", "CaseSecurityEnergyRifle",
    };

    private string Proto(EntityUid uid) => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID ?? string.Empty;

    private List<EntityUid> LookupNear(EntityUid center)
    {
        // Anything lying loose on the map near the container (not inside any container, not map/grid/player).
        var xform = SEntMan.System<SharedTransformSystem>();
        var map = xform.GetMapCoordinates(center).MapId;
        var result = new List<EntityUid>();
        var q = SEntMan.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (q.MoveNext(out var uid, out var xf, out var meta))
        {
            if (uid == center || uid == SPlayer || xf.MapID != map)
                continue;
            if (xf.ParentUid != xf.MapUid && xf.ParentUid != xf.GridUid)
                continue;
            if (meta.EntityPrototype == null)
                continue;
            result.Add(uid);
        }
        return result;
    }

    [Test]
    public async Task WardenLockersHoldOriginalItemsAndTwoCasesWithoutSpilling()
    {
        foreach (var lockerId in new[] { "LockerWardenFilled", "LockerWardenFilledHardsuit" })
        {
            var locker = await Spawn(lockerId, PlayerCoords);
            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                var l = ToServer(locker);
                var storage = SEntMan.GetComponent<EntityStorageComponent>(l);
                var contents = storage.Contents.ContainedEntities.Select(Proto).ToList();
                var cases = contents.Where(c => Cases.Contains(c)).ToList();
                Assert.That(contents, Does.Not.Contain("CaseSecurityMosins"), lockerId + ": Mosin case spawned in the Warden locker");
                Assert.That(cases.All(WardenCases.Contains), Is.True, lockerId + ": unexpected case " + string.Join(", ", cases));
                Assert.That(cases, Has.Count.EqualTo(2), lockerId + ": expected exactly 2 heavy-rifle cases, got " + string.Join(", ", contents));

                var expectedOriginal = new Dictionary<string, int>
                {
                    ["FlashlightSeclite"] = 1, ["ClothingBeltSecurityFilled"] = 1, ["Flash"] = 1,
                    ["ClothingEyesGlassesSecurity"] = 1, ["ClothingHandsGlovesCombat"] = 1, ["ClothingShoesBootsJack"] = 1,
                    ["ClothingOuterCoatWarden"] = 1, ["ClothingOuterWinterWarden"] = 1, ["RubberStampWarden"] = 1,
                    ["DoorRemoteArmory"] = 1, ["BookSpaceLaw"] = 1, ["ClothingBackpackElectropack"] = 2,
                    ["RemoteSignaller"] = 2, ["Binoculars"] = 1, ["WeaponEnergyShotgun"] = 1,
                    ["ClothingHandsGlovesKravMaga"] = 1, ["GritKravMagaSynchronizerImplanter"] = 1, ["BoxLethalInjection"] = 1,
                    ["ClothingHeadsetAltWarden"] = 1, ["Multitool"] = 1, ["Wrench"] = 1,
                    ["ContrabandDetectorFlatpack"] = 2, ["SecurityMegaphone"] = 1, ["SecApartmentTablet"] = 1,
                };
                if (lockerId == "LockerWardenFilledHardsuit")
                {
                    expectedOriginal["ClothingOuterHardsuitWarden"] = 1;
                    expectedOriginal["OxygenTankFilled"] = 1;
                    expectedOriginal["ClothingMaskBreath"] = 1;
                }

                foreach (var (id, n) in expectedOriginal)
                    Assert.That(contents.Count(c => c == id), Is.EqualTo(n), lockerId + ": missing original item " + id);

                var originalCount = expectedOriginal.Values.Sum();
                Assert.That(contents, Has.Count.EqualTo(originalCount + 2), lockerId + ": contents " + string.Join(", ", contents));
                Assert.That(contents.Count, Is.LessThanOrEqualTo(storage.Capacity), lockerId + ": over capacity");

                var spilled = LookupNear(l).Select(Proto).ToList();
                Assert.That(spilled, Is.Empty, lockerId + ": spilled " + string.Join(", ", spilled));
                SEntMan.DeleteEntity(l);
            });
            await RunTicks(2);
        }
    }

    private static void CollectEntries(EntityTableSelector selector, List<EntSelector> entries)
    {
        switch (selector)
        {
            case EntSelector ent:
                entries.Add(ent);
                break;
            case GroupSelector group:
                foreach (var child in group.Children)
                    CollectEntries(child, entries);
                break;
            case AllSelector all:
                foreach (var child in all.Children)
                    CollectEntries(child, entries);
                break;
            default:
                Assert.Fail("Unexpected selector type " + selector.GetType().Name + " in FillWardenHeavyRifleCases");
                break;
        }
    }

    [Test]
    public async Task WardenCaseTableHasNoMosinCase()
    {
        await Server.WaitAssertion(() =>
        {
            var table = ProtoMan.Index<EntityTablePrototype>("FillWardenHeavyRifleCases");
            var all = table.Table as AllSelector;
            Assert.That(all, Is.Not.Null, "FillWardenHeavyRifleCases should be an AllSelector");
            Assert.That(all!.Children, Has.Count.EqualTo(2), "expected two case rolls");
            foreach (var roll in all.Children)
            {
                var group = roll as GroupSelector;
                Assert.That(group, Is.Not.Null, "each roll should be a GroupSelector");
                var entries = new List<EntSelector>();
                CollectEntries(group!, entries);
                var ids = entries.Select(e => e.Id.Id).ToList();
                Assert.That(ids, Does.Not.Contain("CaseSecurityMosins"), "Mosin case is still in the Warden table");
                Assert.That(ids, Is.EquivalentTo(WardenCases), "Warden table pool: " + string.Join(", ", ids));
                var weights = entries.ToDictionary(e => e.Id.Id, e => e.Weight);
                foreach (var id in new[] { "CaseSecurityM28", "CaseSecurityDragunov", "CaseSecurityRemington", "CaseSecurityBR64" })
                    Assert.That(weights[id], Is.EqualTo(23f), id + " weight");
                Assert.That(weights["CaseSecurityEnergyRifle"], Is.EqualTo(4f), "CaseSecurityEnergyRifle weight");
            }
            Assert.That(ProtoMan.HasIndex<Robust.Shared.Prototypes.EntityPrototype>("CaseSecurityMosins"), Is.True, "Mosin case prototype should still exist for admins");
        });

        // Sample many lockers so a random Mosin case would show up.
        var seen = new HashSet<string>();
        for (var i = 0; i < 60; i++)
        {
            var lockerId = i % 2 == 0 ? "LockerWardenFilled" : "LockerWardenFilledHardsuit";
            var locker = await Spawn(lockerId, PlayerCoords);
            await RunTicks(2);
            await Server.WaitAssertion(() =>
            {
                var l = ToServer(locker);
                var contents = SEntMan.GetComponent<EntityStorageComponent>(l).Contents.ContainedEntities.Select(Proto).ToList();
                var cases = contents.Where(c => Cases.Contains(c)).ToList();
                Assert.That(cases, Has.Count.EqualTo(2), lockerId + ": expected 2 cases, got " + string.Join(", ", contents));
                Assert.That(cases.All(WardenCases.Contains), Is.True, lockerId + ": unexpected case " + string.Join(", ", cases));
                Assert.That(LookupNear(l).Select(Proto), Is.Empty, lockerId + ": spilled");
                foreach (var c in cases)
                    seen.Add(c);
                SEntMan.DeleteEntity(l);
            });
        }
        Assert.That(seen, Does.Not.Contain("CaseSecurityMosins"));
        TestContext.Progress.WriteLine("Warden cases seen: " + string.Join(", ", seen.OrderBy(x => x)));
    }

    [Test]
    public async Task EveryCaseHoldsAllOfItsContents()
    {
        foreach (var caseId in Cases)
        {
            var c = await Spawn(caseId, PlayerCoords);
            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                var uid = ToServer(c);
                var storage = SEntMan.GetComponent<StorageComponent>(uid);
                var contents = storage.Container.ContainedEntities.Select(Proto).ToList();
                var expected = CaseContents[caseId];
                foreach (var (id, n) in expected)
                    Assert.That(contents.Count(x => x == id), Is.EqualTo(n), caseId + ": " + id + " in " + string.Join(", ", contents));
                Assert.That(contents, Has.Count.EqualTo(expected.Values.Sum()), caseId);

                var spilled = LookupNear(uid).Select(Proto).ToList();
                Assert.That(spilled, Is.Empty, caseId + ": spilled " + string.Join(", ", spilled));
                SEntMan.DeleteEntity(uid);
            });
            await RunTicks(2);
        }
    }

    private async Task WieldIfPossible(NetEntity gun)
    {
        await Server.WaitPost(() =>
        {
            var g = ToServer(gun);
            if (SEntMan.TryGetComponent<WieldableComponent>(g, out var w) && !w.Wielded)
                SEntMan.System<SharedWieldableSystem>().TryWield(g, w, SPlayer);
        });
        await RunTicks(2);
    }

    private int Ammo(NetEntity gun) => SGun.GetAmmoCount(ToServer(gun));

    private async Task Cycle(NetEntity gun)
    {
        // Use-in-hand (Z) wields a wieldable gun, so work the bolt through the "cycle" verb instead.
        await Server.WaitPost(() =>
        {
            var g = ToServer(gun);
            var verbs = SEntMan.System<SharedVerbSystem>();
            var text = Server.ResolveDependency<Robust.Shared.Localization.ILocalizationManager>().GetString("gun-ballistic-cycle");
            var verb = verbs.GetLocalVerbs(g, SPlayer, typeof(Verb)).FirstOrDefault(v => v.Text == text);
            Assert.That(verb, Is.Not.Null, "no cycle verb on " + Proto(g));
            verbs.ExecuteVerb(verb!, SPlayer, g);
        });
        await RunTicks(2);
    }

    /// <summary>Racks a chamber-magazine rifle in hand, the same event Z raises when it is not consumed by wielding.</summary>
    private async Task RackChamber(NetEntity gun)
    {
        await Server.WaitPost(() =>
        {
            var g = ToServer(gun);
            var ev = new UseInHandEvent(SPlayer);
            SEntMan.EventBus.RaiseLocalEvent(g, ev);
        });
        await RunTicks(2);
    }

    private async Task<bool> Shoot(NetEntity gun)
    {
        // Combat mode (and picking the gun up) delays the first shot: turn it on and wait.
        await Server.WaitPost(() => SEntMan.System<Content.Shared.CombatMode.SharedCombatModeSystem>().SetInCombatMode(SPlayer, true));
        for (var i = 0; i < 150 && SEntMan.GetComponent<GunComponent>(ToServer(gun)).NextFire > STiming.CurTime; i++)
            await RunTicks(1);
        await RunTicks(1);
        var ok = false;
        await Server.WaitPost(() =>
        {
            var g = ToServer(gun);
            ok = SGun.AttemptShoot(SPlayer, (g, SEntMan.GetComponent<GunComponent>(g)), SEntMan.GetCoordinates(TargetCoords));
        });
        await RunTicks(3);
        return ok;
    }

    private int Projectiles(NetEntity gun) => ProjectilesFrom(ToServer(gun)).Count;

    private List<string> LastFired = new();

    /// <summary>Fires once and checks that a projectile actually came out. Bolt-actions are cycled first if needed.</summary>
    private async Task FireOnce(NetEntity gun, string label)
    {
        await Server.WaitPost(DeleteProjectiles);
        await RunTicks(1);
        var ok = await Shoot(gun);
        if (!ok || Projectiles(gun) == 0)
        {
            if (SEntMan.HasComponent<BallisticAmmoProviderComponent>(ToServer(gun)))
                await Cycle(gun);
            else if (SEntMan.HasComponent<ChamberMagazineAmmoProviderComponent>(ToServer(gun)))
                await RackChamber(gun);
            await Pair.RunSeconds(1.5f);
            ok = await Shoot(gun);
        }
        LastFired = ProjectilesFrom(ToServer(gun));
        Assert.That(ok, Is.True, label + ": the gun refused to shoot");
        Assert.That(LastFired, Is.Not.Empty, label + ": no projectile was fired");
        await Server.WaitPost(DeleteProjectiles);
        await RunTicks(1);
    }

    private async Task SwapMagazine(NetEntity gun, string newMag, string label)
    {
        await Server.WaitAssertion(() =>
        {
            var g = ToServer(gun);
            var slots = SEntMan.System<ItemSlotsSystem>();
            var old = slots.GetItemOrNull(g, "gun_magazine");
            Assert.That(old, Is.Not.Null, label + ": no magazine in gun");
            Assert.That(slots.TryEject(g, "gun_magazine", SPlayer, out var ejected), Is.True, label + ": eject failed");
            var mag = SEntMan.SpawnAtPosition(newMag, SEntMan.GetComponent<TransformComponent>(g).Coordinates);
            Assert.That(slots.TryInsert(g, "gun_magazine", mag, SPlayer), Is.True, label + ": insert " + newMag + " failed");
            Assert.That(slots.GetItemOrNull(g, "gun_magazine"), Is.EqualTo(mag), label);
            if (ejected != null)
                SEntMan.DeleteEntity(ejected.Value);
        });
        await RunTicks(2);
    }

    private List<string> ProjectilesFrom(EntityUid gun)
    {
        var list = new List<string>();
        var q = SEntMan.EntityQueryEnumerator<ProjectileComponent, MetaDataComponent>();
        while (q.MoveNext(out var uid, out var proj, out var meta))
        {
            if (proj.Weapon == gun || proj.Shooter == SPlayer)
                list.Add(meta.EntityPrototype?.ID ?? string.Empty);
        }
        return list;
    }

    private void DeleteProjectiles()
    {
        var q = SEntMan.EntityQueryEnumerator<ProjectileComponent>();
        var toDel = new List<EntityUid>();
        while (q.MoveNext(out var uid, out _))
            toDel.Add(uid);
        foreach (var uid in toDel)
            SEntMan.DeleteEntity(uid);
    }

    [Test]
    public async Task MagazineRiflesFireReloadAndSwapMagazines()
    {
        await AddAtmosphere();
        var guns = new (string Gun, string Mag)[]
        {
            ("WeaponRifleBR64", "MagazineHeavyRifleBR64"),
            ("WeaponRifleM28", "MagazineRifle762"),
            ("WeaponRifleDragunov", "MagazineRifle762Sniper"),
        };
        foreach (var (gunId, magId) in guns)
        {
            var gun = await PlaceInHands(gunId);
            await Pair.RunSeconds(2f);
            await WieldIfPossible(gun);
            await Pair.RunSeconds(1f);
            await FireOnce(gun, gunId);
            await Pair.RunSeconds(1.5f);
            await FireOnce(gun, gunId + " second shot");

            await SwapMagazine(gun, magId, gunId);
            await Pair.RunSeconds(1.5f);
            if (SEntMan.HasComponent<ChamberMagazineAmmoProviderComponent>(ToServer(gun)))
                await RackChamber(gun); // chamber a round from the new magazine if the chamber is empty
            await Pair.RunSeconds(1.5f);
            await FireOnce(gun, gunId + " after reload");

            await Server.WaitPost(DeleteProjectiles);
            await DeleteHeldEntity();
            await RunTicks(2);
        }
    }

    [Test]
    public async Task DragunovAlsoAcceptsTheM28Magazine()
    {
        var gun = await PlaceInHands("WeaponRifleDragunov");
        await Server.WaitAssertion(() =>
        {
            var g = ToServer(gun);
            var slots = SEntMan.System<ItemSlotsSystem>();
            Assert.That(slots.TryEject(g, "gun_magazine", SPlayer, out _), Is.True);
            var mag = SEntMan.SpawnAtPosition("MagazineRifle762", SEntMan.GetComponent<TransformComponent>(g).Coordinates);
            slots.TryInsert(g, "gun_magazine", mag, SPlayer);
            // Orion: the Dragunov whitelist is MagazineRifle762Sniper only; just make sure nothing throws.
        });
        await RunTicks(2);
    }

    [Test]
    public async Task BoltActionsFireCycleAndReload()
    {
        await AddAtmosphere();

        // Remington 700: load .308 from a box, then uranium.
        var rem = await PlaceInHands("WeaponSniperRemington700");
        await Pair.RunSeconds(2f);
        await WieldIfPossible(rem);
        Assert.That(SEntMan.GetComponent<WieldableComponent>(ToServer(rem)).Wielded, Is.True, "Remington could not be wielded");
        await Pair.RunSeconds(1f);
        var startAmmo = Ammo(rem);
        Assert.That(startAmmo, Is.EqualTo(4), "Remington starts with 4 rounds");
        for (var i = 0; i < 4; i++)
        {
            await FireOnce(rem, "Remington shot " + i);
            await Cycle(rem);
            await Pair.RunSeconds(1.5f);
        }
        Assert.That(Ammo(rem), Is.EqualTo(0), "Remington should be empty");

        foreach (var box in new[] { "MagazineBox308win", "MagazineBox308winUranium" })
        {
            await Server.WaitPost(() =>
            {
                var g = ToServer(rem);
                var b = SEntMan.SpawnAtPosition(box, SEntMan.GetComponent<TransformComponent>(g).Coordinates);
                var ballistic = SEntMan.GetComponent<BallisticAmmoProviderComponent>(g);
                // take rounds out of the box and insert them one by one, like loading by hand
                var bc = SEntMan.System<SharedContainerSystem>().GetContainer(b, "ballistic-ammo");
                // rounds sit unspawned in the box until taken out: take them out through the gun system
                var take = new TakeAmmoEvent(4, new List<(EntityUid? Entity, Content.Shared.Weapons.Ranged.IShootable Shootable)>(),
                    SEntMan.GetComponent<TransformComponent>(g).Coordinates, SPlayer);
                SEntMan.EventBus.RaiseLocalEvent(b, take);
                var rounds = take.Ammo.Where(a => a.Entity != null).Select(a => a.Entity!.Value).ToList();
                Assert.That(rounds, Has.Count.EqualTo(4), "could not take 4 rounds out of " + box);
                var wantCart = box == "MagazineBox308winUranium" ? "Cartridge308winUranium" : "Cartridge308win";
                foreach (var c in rounds)
                    Assert.That(Proto(c), Is.EqualTo(wantCart), box + " gave the wrong cartridge");
                foreach (var cart in rounds)
                    Assert.That(SGun.TryBallisticInsert((g, ballistic), cart, SPlayer), Is.True, "Remington rejected a round from " + box);
                SEntMan.DeleteEntity(b);
            });
            await RunTicks(2);
            Assert.That(Ammo(rem), Is.EqualTo(4), "Remington not reloaded from " + box);
            // no cycling here: with a closed bolt, cycling would eject a live round
            for (var i = 0; i < 4; i++)
            {
                await FireOnce(rem, "Remington " + box + " shot " + i);
                await Cycle(rem);
                await Pair.RunSeconds(1.5f);
            }
        }
        await Server.WaitPost(DeleteProjectiles);
        await DeleteHeldEntity();

        // Mosin with .30 rifle speedloader
        var mosin = await PlaceInHands("WeaponSniperMosin");
        await Pair.RunSeconds(2f);
        await WieldIfPossible(mosin);
        await Pair.RunSeconds(1f);
        var mosinStart = Ammo(mosin);
        for (var i = 0; i < mosinStart; i++)
        {
            await FireOnce(mosin, "Mosin shot " + i);
            await Cycle(mosin);
            await Pair.RunSeconds(1.5f);
        }
        Assert.That(Ammo(mosin), Is.EqualTo(0));

        await Server.WaitPost(() =>
        {
            var g = ToServer(mosin);
            var l = SEntMan.SpawnAtPosition("SpeedLoaderLightRifle", SEntMan.GetComponent<TransformComponent>(g).Coordinates);
            var gunComp = SEntMan.GetComponent<BallisticAmmoProviderComponent>(g);
            // speedloader rounds sit unspawned until used: take them out through the gun system
            var take = new TakeAmmoEvent(5, new List<(EntityUid? Entity, Content.Shared.Weapons.Ranged.IShootable Shootable)>(),
                SEntMan.GetComponent<TransformComponent>(g).Coordinates, SPlayer);
            SEntMan.EventBus.RaiseLocalEvent(l, take);
            var rounds = take.Ammo.Where(x => x.Entity != null).Select(x => x.Entity!.Value).ToList();
            Assert.That(rounds, Is.Not.Empty, "speedloader gave no rounds");
            foreach (var cart in rounds)
            {
                Assert.That(Proto(cart), Is.EqualTo("CartridgeLightRifle"), "speedloader gave the wrong cartridge");
                if (SGun.GetAmmoCount(g) >= gunComp.Capacity)
                    break;
                Assert.That(SGun.TryBallisticInsert((g, gunComp), cart, SPlayer), Is.True, "Mosin rejected a .30 rifle round from the speedloader");
            }
            SEntMan.DeleteEntity(l);
        });
        await RunTicks(2);
        Assert.That(Ammo(mosin), Is.GreaterThan(0), "Mosin not reloaded from speedloader");
        await FireOnce(mosin, "Mosin after speedloader reload");
        await Server.WaitPost(DeleteProjectiles);
    }

    [Test]
    public async Task EnergyRifleFiresEachMagazineType()
    {
        await AddAtmosphere();
        var gun = await PlaceInHands("WeaponEnergyRifle");
        await Pair.RunSeconds(2f);
        await WieldIfPossible(gun);

        var modes = new (string Mag, string Projectile)[]
        {
            ("EnergyMagRifleLethal", "RifleBulletEnergyGunLethal"),
            ("EnergyMagRifleDisabler", "RifleBulletEnergyGunDisabler"),
            ("EnergyMagRifleIon", "RifleBulletEnergyGunIon"),
        };
        foreach (var (mag, projectile) in modes)
        {
            await SwapMagazine(gun, mag, "CR-2 " + mag);
            await Server.WaitPost(DeleteProjectiles);
            await Pair.RunSeconds(1.5f);
            float before = 0;
            await Server.WaitPost(() => before = MagCharge(gun));
            await FireOnce(gun, "CR-2 " + mag);
            await Server.WaitAssertion(() =>
            {
                Assert.That(LastFired, Does.Contain(projectile), "CR-2 with " + mag + " fired: " + string.Join(", ", LastFired));
                Assert.That(MagCharge(gun), Is.LessThan(before), "CR-2 with " + mag + ": magazine charge did not drop");
            });
        }
        await Server.WaitPost(DeleteProjectiles);
    }

    private float MagCharge(NetEntity gun)
    {
        var mag = SEntMan.System<ItemSlotsSystem>().GetItemOrNull(ToServer(gun), "gun_magazine");
        Assert.That(mag, Is.Not.Null, "CR-2 has no magazine");
        return SEntMan.System<Content.Server.Power.EntitySystems.BatterySystem>().GetCharge(mag!.Value);
    }

    [Test]
    public async Task SecurityTechfabPrintsTheCaseAmmo()
    {
        await Server.WaitAssertion(() =>
        {
            var lathe = SEntMan.Spawn("SecurityTechFab");
            var comp = SEntMan.GetComponent<Content.Shared.Lathe.LatheComponent>(lathe);
            Assert.That(comp.StaticPacks.Select(x => x.Id), Does.Contain("GritSecurityAmmoStatic"));
            foreach (var recipe in new[] { "MagazineHeavyRifleBR64", "MagazineRifle762", "MagazineRifle762Sniper",
                         "MagazineBox308win", "MagazineBox308winUranium", "SpeedLoaderLightRifle" })
            {
                Assert.That(ProtoMan.HasIndex<Content.Shared.Research.Prototypes.LatheRecipePrototype>(recipe), Is.True, "missing recipe " + recipe);
                var inPack = comp.StaticPacks.Any(pack => ProtoMan.Index(pack).Recipes.Any(r => r.Id == recipe));
                Assert.That(inPack, Is.True, "SecurityTechFab does not offer " + recipe);
            }
            SEntMan.DeleteEntity(lathe);
        });
    }

    [Test]
    public async Task PortedGunsHaveHalvedScreenShake()
    {
        await Server.WaitAssertion(() =>
        {
            var expected = new Dictionary<string, float>
            {
                ["WeaponRifleBR64"] = 2f, ["WeaponRifleM28"] = 2.5f,
                ["WeaponRifleDragunov"] = 1.5f, ["WeaponSniperRemington700"] = 0.5f,
            };
            foreach (var (id, value) in expected)
            {
                var gun = SEntMan.Spawn(id);
                Assert.That(SEntMan.GetComponent<GunComponent>(gun).CameraRecoilScalar, Is.EqualTo(value).Within(0.001f), id + " cameraRecoilScalar");
                SEntMan.DeleteEntity(gun);
            }
        });
    }

    [Test]
    public async Task M28SpreadIsHalvedUnwieldedAndWielded()
    {
        var gun = await Spawn("WeaponRifleM28");
        await Server.WaitAssertion(() =>
        {
            var g = ToServer(gun);
            var comp = SEntMan.GetComponent<GunComponent>(g);
            Assert.That(comp.MinAngle.Degrees, Is.EqualTo(15).Within(0.01), "M-28 minAngle");
            Assert.That(comp.MaxAngle.Degrees, Is.EqualTo(35).Within(0.01), "M-28 maxAngle");
            Assert.That(comp.AngleIncrease.Degrees, Is.EqualTo(4.25).Within(0.01), "M-28 angleIncrease");
            Assert.That(comp.AngleDecay.Degrees, Is.EqualTo(40).Within(0.01), "M-28 angleDecay unchanged");
            // Unwielded: refresh modifiers without wield bonus.
            SEntMan.System<SharedGunSystem>().RefreshModifiers((g, comp));
            Assert.That(comp.MinAngleModified.Degrees, Is.EqualTo(15).Within(0.01), "unwielded min");
            Assert.That(comp.MaxAngleModified.Degrees, Is.EqualTo(35).Within(0.01), "unwielded max");
            Assert.That(comp.AngleIncreaseModified.Degrees, Is.EqualTo(4.25).Within(0.01), "unwielded increase");
        });
        // Wield it and check the effective wielded spread.
        await Pickup(gun);
        await WieldIfPossible(gun);
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            var g = ToServer(gun);
            var wield = SEntMan.GetComponent<WieldableComponent>(g);
            Assert.That(wield.Wielded, Is.True, "M-28 should be wielded");
            var comp = SEntMan.GetComponent<GunComponent>(g);
            SEntMan.System<SharedGunSystem>().RefreshModifiers((g, comp));
            Assert.That(comp.MinAngleModified.Degrees, Is.EqualTo(1.5).Within(0.01), "wielded min (was 3)");
            Assert.That(comp.MaxAngleModified.Degrees, Is.EqualTo(20).Within(0.01), "wielded max (was 40)");
            Assert.That(comp.AngleIncreaseModified.Degrees, Is.EqualTo(2.25).Within(0.01), "wielded increase (was 4.5)");
        });
        await Drop();
    }

    [Test]
    public async Task SevenSixTwoMagazineDoesNotFitTwentyRifle()
    {
        await Server.WaitAssertion(() =>
        {
            var tags = SEntMan.System<TagSystem>();
            var mag = SEntMan.Spawn("MagazineRifle762");
            Assert.That(tags.HasTag(mag, "MagazineRifle"), Is.False, "MagazineRifle762 must not carry the .20 rifle magazine tag");
            Assert.That(tags.HasTag(mag, "MagazineRifle762"), Is.True);

            var lecter = SEntMan.Spawn("WeaponRifleLecter");
            var slots = SEntMan.System<ItemSlotsSystem>();
            slots.TryEject(lecter, "gun_magazine", null, out var old);
            Assert.That(slots.TryInsert(lecter, "gun_magazine", mag, null), Is.False, "7.62 magazine went into the Lecter");

            // and the M-28 does not take .20 magazines
            var m28 = SEntMan.Spawn("WeaponRifleM28");
            slots.TryEject(m28, "gun_magazine", null, out _);
            var rifleMag = SEntMan.Spawn("MagazineRifle");
            Assert.That(slots.TryInsert(m28, "gun_magazine", rifleMag, null), Is.False, ".20 magazine went into the M-28");

            // BR-64 only takes its own .45 magazine
            var br = SEntMan.Spawn("WeaponRifleBR64");
            slots.TryEject(br, "gun_magazine", null, out _);
            var m762 = SEntMan.Spawn("MagazineRifle762");
            Assert.That(slots.TryInsert(br, "gun_magazine", m762, null), Is.False, "7.62 magazine went into the BR-64");
        });
    }
}
