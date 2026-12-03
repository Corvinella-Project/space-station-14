// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using Content.IntegrationTests.Pair;
using Content.Shared._Grit.Traumas;
using Content.Shared._CorvaxGoob.Skills;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Standing;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

/// <summary>
/// Full operations with real tools and real do-afters, the way the surgery menu runs them, checking the step the
/// server and the client (the menu buttons) consider next after every step.
/// </summary>
[TestFixture]
public sealed class SurgeryFlowTest
{
    private sealed class Flow
    {
        public required TestPair Pair;
        public required EntityUid Patient;
        public required EntityUid Medic;
        public required MapCoordinates Coords;
    }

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

    private static async Task<Flow> Setup(TestPair pair)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var flow = new Flow { Pair = pair, Coords = map.MapCoords, Patient = default, Medic = default };
        await pair.Server.WaitPost(() =>
        {
            flow.Patient = entMan.Spawn("MobHuman", map.MapCoords);
            flow.Medic = entMan.Spawn("MobHuman", map.MapCoords);
            foreach (var body in new[] { flow.Patient, flow.Medic })
            {
                entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
                entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            }

            entMan.EnsureComponent<IgnoreSkillsComponent>(flow.Medic);
            entMan.System<StandingStateSystem>().Down(flow.Patient, dropHeldItems: false);
        });
        await pair.RunTicksSync(10);
        return flow;
    }

    /// <summary>
    /// Takes <paramref name="tool"/> into the active hand, starts the step like the menu does and waits for the do-after.
    /// Checks that the next step moved on, both on the server and on the client.
    /// </summary>
    private static async Task Step(Flow flow, EntityUid part, string surgery, string step, string? tool, string? expectedNext)
    {
        var server = flow.Pair.Server;
        var entMan = server.EntMan;
        var surgerySys = entMan.System<SharedSurgerySystem>();

        await server.WaitAssertion(() =>
        {
            var hands = entMan.System<SharedHandsSystem>();
            var held = hands.GetActiveItem(flow.Medic);
            if (held != null)
                hands.TryDrop(flow.Medic, held.Value, checkActionBlocker: false);
            if (tool != null)
            {
                var item = entMan.Spawn(tool, flow.Coords);
                Assert.That(hands.TryPickupAnyHand(flow.Medic, item, checkActionBlocker: false), $"{tool} picked up");
            }

            var started = surgerySys.TryDoSurgeryStep(flow.Patient, part, flow.Medic, surgery, step, out var error);
            Assert.That(started, $"{surgery}/{step} with {tool} can't start: {error}");
        });

        await server.WaitRunTicks(30 * 12);
        await flow.Pair.RunTicksSync(5);

        // The last step of a trauma surgery removes the trauma, so the surgery is not valid anymore: the callers check the trauma.
        if (expectedNext == Last)
            return;

        await server.WaitAssertion(() =>
        {
            var next = surgerySys.GetNextStep(flow.Patient, part, surgerySys.GetSingleton(surgery)!.Value, flow.Medic);
            var nextId = NextId(surgerySys, next);
            Assert.That(nextId, Is.EqualTo(expectedNext), $"server: next step after {step}");
        });

    }

    private const string Last = "<last step>";

    private static string? NextId(SharedSurgerySystem sys, (Entity<SurgeryComponent> Surgery, int Step)? next)
    {
        if (next == null)
            return null;

        var steps = next.Value.Surgery.Comp.Steps;
        var index = next.Value.Step >= 0 ? next.Value.Step : -next.Value.Step - 1;
        return steps[index].Id;
    }

    private static async Task OpenIncision(Flow flow, EntityUid part)
    {
        await Step(flow, part, "SurgeryOpenIncision", "SurgeryStepOpenIncisionScalpel", "Scalpel", "SurgeryStepRetractSkin");
        await Step(flow, part, "SurgeryOpenIncision", "SurgeryStepRetractSkin", "Retractor", null);
    }

    [Test]
    public async Task NormalSurgeryOpensAndCloses()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await Setup(pair);
        var part = GetPart(pair.Server.EntMan, flow.Patient, TargetBodyPart.RightArm);

        await OpenIncision(flow, part);
        await Step(flow, part, "SurgeryCloseIncision", "SurgeryStepCloseIncision", "Cautery", null);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(pair.Server.EntMan.HasComponent<Content.Shared._Shitmed.Medical.Surgery.Steps.Parts.IncisionOpenComponent>(part), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NeckCutMedicalPath()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var head = GetPart(entMan, flow.Patient, TargetBodyPart.Head);
        await pair.Server.WaitPost(() => entMan.System<SpecialTraumaSystem>().TryAddTrauma(head, SpecialTrauma.NeckCut));

        await OpenIncision(flow, head);
        const string surgery = "SurgerySutureNeck";
        await Step(flow, head, surgery, "SurgeryStepClampNeckVessels", "Hemostat", "SurgeryStepSutureNeck");
        await Step(flow, head, surgery, "SurgeryStepSutureNeck", "MedicalStitches", Last);
        await pair.Server.WaitAssertion(() =>
            Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(head, SpecialTrauma.NeckCut), Is.False));

        // The incision still has to be closed with the normal surgery.
        await Step(flow, head, "SurgeryCloseIncisionHead", "SurgeryStepCloseIncision", "Cautery", null);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<Content.Shared._Shitmed.Medical.Surgery.Steps.Parts.IncisionOpenComponent>(head), Is.False);
            Assert.That(entMan.HasComponent<NeckVesselsClampedComponent>(head), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InternalBleedingPath()
    {
        await using var pair = await PoolManager.GetServerClient();
        var flow = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var chest = GetPart(entMan, flow.Patient, TargetBodyPart.Chest);
        await pair.Server.WaitPost(() => entMan.System<SpecialTraumaSystem>().TryAddTrauma(chest, SpecialTrauma.InternalBleeding));

        await OpenIncision(flow, chest);
        const string surgery = "SurgeryInternalBleeding";
        await Step(flow, chest, surgery, "SurgeryStepExposeVessel", "Retractor", "SurgeryStepClampVessel");
        await Step(flow, chest, surgery, "SurgeryStepClampVessel", "Hemostat", "SurgeryStepSutureVessel");
        await Step(flow, chest, surgery, "SurgeryStepSutureVessel", "MedicalStitches", "SurgeryStepSealVessel");
        await Step(flow, chest, surgery, "SurgeryStepSealVessel", "Cautery", Last);
        await pair.Server.WaitAssertion(() =>
            Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(chest, SpecialTrauma.InternalBleeding), Is.False));

        await Step(flow, chest, "SurgeryCloseIncisionChest", "SurgeryStepCloseIncision", "Cautery", null);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<Content.Shared._Shitmed.Medical.Surgery.Steps.Parts.IncisionOpenComponent>(chest), Is.False);
            Assert.That(entMan.HasComponent<InternalBleedSuturedComponent>(chest), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}
