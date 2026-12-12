// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Goobstation.Shared.SetSelector;
using Content.Shared.Storage.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Security;

/// <summary>
/// The Head of Security gets the DT-2 "Justice" sheath, the DT-12 "Lawbringer", the "Skinner" exoskeleton,
/// the storm hammer, the Dominator and the bone counting manual only through the security weapon case (two of the six).
/// </summary>
[TestFixture]
public sealed class SecurityWeaponCaseTest
{
    private const string Case = "GritSecurityWeaponCase";
    private const string Sheath = "ClothingBeltSheathHeadOfSecurityFilled";
    private const string Justice = "Justice";
    private const string Lawbringer = "WeaponEnergyGunLawbringer";
    private const string Skinner = "GritExoskeletonSkinner";
    private const string StormHammer = "GritWeaponStormHammer";
    private const string Dominator = "GritWeaponShotgunDominator";
    private const string DominatorShell = "GritShellShotgun6Gauge";
    private const string BoneManual = "GritBoneCountingManual";

    [Test]
    public async Task CaseOffersJusticeLawbringerSkinnerStormHammerDominatorAndBoneManual()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<EntityPrototype>(Case, out var proto), Is.True);
            Assert.That(proto!.TryGetComponent<SetSelectorComponent>(out var selector, server.EntMan.ComponentFactory), Is.True);

            Assert.That(selector!.MaxSelectedSets, Is.EqualTo(2));
            Assert.That(selector.PossibleSets, Has.Count.EqualTo(6), "six sets, pick two");

            var content = selector.PossibleSets
                .SelectMany(s => protoMan.Index(s).Content)
                .Select(c => c.Id)
                .ToList();

            Assert.That(content, Is.EquivalentTo(new[] { Sheath, Lawbringer, Skinner, StormHammer, Dominator, BoneManual,
                DominatorShell, DominatorShell, DominatorShell, DominatorShell, DominatorShell, DominatorShell }));
            Assert.That(protoMan.HasIndex<EntityPrototype>("GritBoxShotgun6Gauge"), Is.False, "no box for 6 gauge");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeadOfSecurityLockersHoldCaseNotSheath()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        await pair.RunTicksSync(5);

        foreach (var lockerId in new[] { "LockerHeadOfSecurityFilled", "LockerHeadOfSecurityFilledHardsuit" })
        {
            List<string> contents = new();
            await server.WaitAssertion(() =>
            {
                var locker = entMan.SpawnEntity(lockerId, map.GridCoords);
                var storage = entMan.GetComponent<EntityStorageComponent>(locker);
                contents = storage.Contents.ContainedEntities
                    .Select(e => entMan.GetComponent<MetaDataComponent>(e).EntityPrototype?.ID ?? string.Empty)
                    .ToList();
                entMan.DeleteEntity(locker);
            });

            Assert.Multiple(() =>
            {
                Assert.That(contents, Has.Member(Case), lockerId);
                Assert.That(contents, Has.No.Member(Sheath), lockerId);
                Assert.That(contents, Has.No.Member(Justice), lockerId);
                Assert.That(contents, Has.No.Member(Lawbringer), lockerId);
            });
        }

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ApprovingBothSetsGivesSheathWithJusticeAndLawbringer()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        await pair.RunTicksSync(5);

        EntityUid box = default;
        await server.WaitPost(() =>
        {
            var actor = entMan.SpawnEntity("MobHuman", map.GridCoords);
            box = entMan.SpawnEntity(Case, map.GridCoords);

            var first = new SetSelectorChangeSetMessage(0) { Actor = actor };
            var second = new SetSelectorChangeSetMessage(1) { Actor = actor };
            var approve = new SetSelectorApproveMessage { Actor = actor };
            entMan.EventBus.RaiseLocalEvent(box, first);
            entMan.EventBus.RaiseLocalEvent(box, second);
            entMan.EventBus.RaiseLocalEvent(box, approve);
        });
        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.EntityExists(box), Is.False, "the case is consumed");

            var sheaths = new List<EntityUid>();
            var lawbringers = new List<EntityUid>();
            var query = entMan.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out var uid, out var meta))
            {
                switch (meta.EntityPrototype?.ID)
                {
                    case Sheath:
                        sheaths.Add(uid);
                        break;
                    case Lawbringer:
                        lawbringers.Add(uid);
                        break;
                }
            }

            Assert.That(sheaths, Has.Count.EqualTo(1));
            Assert.That(lawbringers, Has.Count.EqualTo(1));

            var slot = entMan.System<SharedContainerSystem>().GetContainer(sheaths[0], "item");
            Assert.That(slot.ContainedEntities.Select(e => entMan.GetComponent<MetaDataComponent>(e).EntityPrototype?.ID),
                Is.EquivalentTo(new[] { Justice }));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ApprovingDominatorSetGivesGunAndSixShells()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        await pair.RunTicksSync(5);

        EntityUid box = default;
        await server.WaitPost(() =>
        {
            var actor = entMan.SpawnEntity("MobHuman", map.GridCoords);
            box = entMan.SpawnEntity(Case, map.GridCoords);

            // Index 4 is the Dominator set; a second set is required (maxSelectedSets is 2).
            var dominator = new SetSelectorChangeSetMessage(4) { Actor = actor };
            var justice = new SetSelectorChangeSetMessage(0) { Actor = actor };
            var approve = new SetSelectorApproveMessage { Actor = actor };
            entMan.EventBus.RaiseLocalEvent(box, dominator);
            entMan.EventBus.RaiseLocalEvent(box, justice);
            entMan.EventBus.RaiseLocalEvent(box, approve);
        });
        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.EntityExists(box), Is.False, "the case is consumed");

            var guns = new List<EntityUid>();
            var shells = new List<EntityUid>();
            var query = entMan.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out var uid, out var meta))
            {
                switch (meta.EntityPrototype?.ID)
                {
                    case Dominator:
                        guns.Add(uid);
                        break;
                    case DominatorShell:
                        shells.Add(uid);
                        break;
                }
            }

            Assert.That(guns, Has.Count.EqualTo(1));
            // Six loose shells from the case (the shells loaded in the gun are not spawned as entities until fired).
            Assert.That(shells, Has.Count.EqualTo(6), "the case must give six loose 6 gauge shells");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ApprovingBoneManualSetGivesTheManual()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        await pair.RunTicksSync(5);

        EntityUid box = default;
        await server.WaitPost(() =>
        {
            var actor = entMan.SpawnEntity("MobHuman", map.GridCoords);
            box = entMan.SpawnEntity(Case, map.GridCoords);

            // Index 5 is the bone counting manual set; a second set is required (maxSelectedSets is 2).
            var manual = new SetSelectorChangeSetMessage(5) { Actor = actor };
            var justice = new SetSelectorChangeSetMessage(0) { Actor = actor };
            var approve = new SetSelectorApproveMessage { Actor = actor };
            entMan.EventBus.RaiseLocalEvent(box, manual);
            entMan.EventBus.RaiseLocalEvent(box, justice);
            entMan.EventBus.RaiseLocalEvent(box, approve);
        });
        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.EntityExists(box), Is.False, "the case is consumed");

            var manuals = 0;
            var query = entMan.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out _, out var meta))
            {
                if (meta.EntityPrototype?.ID == BoneManual)
                    manuals++;
            }

            Assert.That(manuals, Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }
}
