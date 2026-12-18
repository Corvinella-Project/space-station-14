// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Server._Grit.Pain;
using Content.Server.Humanoid.Systems;
using Content.Server.Jobs;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Roles;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Pain;

[TestFixture]
[TestOf(typeof(PainkillerImplantSystem))]
public sealed class PainkillerImplantTest
{
    private const string Chip = "PainkillerImplant";
    private const string SyndicateChip = "PainkillerImplantSyndicate";

    private static EntityUid GetPart(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var bodySys = entMan.System<SharedBodySystem>();
        foreach (var (id, part) in bodySys.GetBodyChildren(body))
        {
            if (bodySys.GetTargetBodyPart(part) == target)
                return id;
        }

        Assert.Fail($"No {target} part");
        return EntityUid.Invalid;
    }

    private static PainComponent SetRaw(IEntityManager entMan, EntityUid body, FixedPoint2 armPain, FixedPoint2 organPain = default)
    {
        var comp = entMan.EnsureComponent<PainComponent>(body);
        comp.RawPain.Clear();
        comp.Relief.Clear();
        comp.Suppression = 0;
        comp.OtherPain = 0;
        comp.OrganPain = organPain;
        comp.RawPain[GetPart(entMan, body, TargetBodyPart.LeftArm)] = armPain;
        entMan.System<BodyPainSystem>().Recalculate((body, comp));
        return comp;
    }

    [Test]
    public async Task ChipsReducePainGain()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var implants = entMan.System<SharedSubdermalImplantSystem>();
            var human = entMan.Spawn("MobHuman", map.MapCoords);

            var comp = SetRaw(entMan, human, 40, 20);
            Assert.Multiple(() =>
            {
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 40));
                Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 40)); // 40 * 0.5 + 20
            });

            // NT chip: -50%.
            var chip = implants.AddImplant(human, Chip);
            Assert.That(chip, Is.Not.Null);
            Assert.That(entMan.GetComponent<PainResistanceComponent>(human).Multiplier, Is.EqualTo(0.5f));
            Assert.Multiple(() =>
            {
                // Implanting recalculates at once.
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 20));
                Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 20));
            });

            // Painkillers are not scaled: 40 * 0.5 - 15 = 5.
            comp.Suppression = 15;
            entMan.System<BodyPainSystem>().Recalculate((human, comp));
            Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 5));

            // Syndicate chip: -75%, the strongest chip wins and they do not stack.
            var syndi = implants.AddImplant(human, SyndicateChip);
            Assert.That(syndi, Is.Not.Null);
            comp = SetRaw(entMan, human, 40, 20);
            Assert.Multiple(() =>
            {
                Assert.That(entMan.GetComponent<PainResistanceComponent>(human).Multiplier, Is.EqualTo(0.25f));
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 10));
                Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 10)); // 10 * 0.5 + 5
            });

            // Removing the stronger chip falls back to the weaker one.
            implants.ForceRemove(human, syndi!.Value);
            comp = SetRaw(entMan, human, 40);
            Assert.Multiple(() =>
            {
                Assert.That(entMan.GetComponent<PainResistanceComponent>(human).Multiplier, Is.EqualTo(0.5f));
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 20));
            });

            // No chip - full pain again.
            implants.ForceRemove(human, chip!.Value);
            Assert.That(entMan.HasComponent<PainResistanceComponent>(human), Is.False);
            Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 40));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SyndicateChipAloneQuartersPain()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var human = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.System<SharedSubdermalImplantSystem>().AddImplant(human, SyndicateChip);
            var comp = SetRaw(entMan, human, 80);
            Assert.Multiple(() =>
            {
                Assert.That(comp.LimbPain[TargetBodyPart.LeftArm], Is.EqualTo((FixedPoint2) 20));
                Assert.That(comp.GeneralPain, Is.EqualTo((FixedPoint2) 10));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NukeOperativesGetSyndicateChip()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        EntityUid nukie = default, lone = default, human = default;

        await server.WaitPost(() =>
        {
            nukie = entMan.Spawn("MobHumanNukeOp", map.MapCoords);
            lone = entMan.Spawn("MobHumanLoneNuclearOperative", map.MapCoords);
            human = entMan.Spawn("MobHuman", map.MapCoords);
        });

        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            var painkiller = entMan.System<PainkillerImplantSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(painkiller.HasImplant(nukie, SyndicateChip), Is.True);
                Assert.That(painkiller.HasImplant(lone, SyndicateChip), Is.True);
                Assert.That(painkiller.HasImplant(human, SyndicateChip), Is.False);
                Assert.That(entMan.GetComponent<PainResistanceComponent>(nukie).Multiplier, Is.EqualTo(0.25f));
                // Exactly one chip.
                Assert.That(entMan.GetComponent<ImplantedComponent>(nukie).ImplantContainer.ContainedEntities
                    .Count(e => entMan.GetComponent<MetaDataComponent>(e).EntityPrototype?.ID == SyndicateChip), Is.EqualTo(1));
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SecurityAndBlueshieldJobsHaveChip()
    {
        await using var pair = await PoolManager.GetServerClient();
        var protoMan = pair.Server.ProtoMan;

        await pair.Server.WaitAssertion(() =>
        {
            var jobs = protoMan.Index<DepartmentPrototype>("Security").Roles
                .Select(r => r.Id)
                .Append("BlueshieldOfficer")
                .ToList();

            Assert.That(jobs, Has.Count.GreaterThanOrEqualTo(10));
            Assert.Multiple(() =>
            {
                foreach (var id in jobs)
                {
                    var job = protoMan.Index<JobPrototype>(id);
                    var has = job.Special.OfType<AddImplantSpecial>()
                        .Any(s => s.Implants.Contains(new EntProtoId(Chip)));
                    Assert.That(has, Is.True, $"{id} has no painkiller chip");
                }
            });

            Assert.That(protoMan.Index<EntityPrototype>("PainkillerImplanter"), Is.Not.Null);
            Assert.That(protoMan.Index<EntityPrototype>("PainkillerImplanterSyndicate"), Is.Not.Null);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CburnGetsPainkillerChip()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ProtoMan;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid agent = default, cadet = default, ert = default;

        await server.WaitAssertion(() =>
        {
            // Job role (admin/ghost spawn through station spawning).
            var job = protoMan.Index<JobPrototype>("CBURN");
            Assert.That(job.Special.OfType<AddImplantSpecial>()
                .Any(s => s.Implants.Contains(new EntProtoId(Chip))), Is.True, "CBURN job has no painkiller chip");
        });

        await server.WaitPost(() =>
        {
            // Ghost role spawners.
            var random = server.System<RandomHumanoidSystem>();
            agent = random.SpawnRandomHumanoid("CBURNAgent", map.GridCoords, string.Empty);
            cadet = random.SpawnRandomHumanoid("CBURNAgentNoReq", map.GridCoords, string.Empty);
            ert = random.SpawnRandomHumanoid("ERTLeader", map.GridCoords, string.Empty);
        });

        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            var painkiller = entMan.System<PainkillerImplantSystem>();
            Assert.Multiple(() =>
            {
                foreach (var (uid, name) in new[] { (agent, "CBURNAgent"), (cadet, "CBURNAgentNoReq"), (ert, "ERTLeader") })
                {
                    Assert.That(painkiller.HasImplant(uid, Chip), Is.True, $"{name} has no painkiller chip");
                    Assert.That(entMan.GetComponent<PainResistanceComponent>(uid).Multiplier, Is.EqualTo(0.5f), name);
                    Assert.That(entMan.GetComponent<ImplantedComponent>(uid).ImplantContainer.ContainedEntities
                        .Count(e => entMan.GetComponent<MetaDataComponent>(e).EntityPrototype?.ID == Chip), Is.EqualTo(1), name);
                }

                // The cadet keeps its parent's implants.
                Assert.That(painkiller.HasImplant(cadet, "MindShieldImplant"), Is.True, "cadet lost MindShield");
                Assert.That(painkiller.HasImplant(cadet, "DeathRattleImplantCentcomm"), Is.True, "cadet lost DeathRattle");
            });
        });

        await pair.CleanReturnAsync();
    }
}
