// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Server.Atmos.Components;
using Content.Shared._DV.CosmicCult.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Body.Components;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

/// <summary>
/// Relocating a dislocation (the "first aid" of the special traumas, commit D of LOC-32): 16 s by hand on yourself,
/// 10 s by hand with help, 9 s with the bone setter on yourself, 5 s with the bone setter and help. The bone setter
/// always works and does not hurt, by hand it is 40% and every attempt hurts (a failure keeps the dislocation).
/// </summary>
[TestFixture]
[TestOf(typeof(SpecialTraumaSystem))]
public sealed class DislocationRelocationTest
{
    private const string Surgery = "SurgeryResetDislocation";
    private const string Step = "SurgeryStepResetDislocation";

    private static EntityUid SpawnBody(IEntityManager entMan, Robust.Shared.Map.MapCoordinates coords)
    {
        var body = entMan.Spawn("MobHuman", coords);
        // The test map is space: no air, no pressure, cold.
        entMan.EnsureComponent<PressureImmunityComponent>(body);
        entMan.EnsureComponent<BreathingImmunityComponent>(body);
        entMan.EnsureComponent<TemperatureImmunityComponent>(body);
        return body;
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

    private static float Pain(IEntityManager entMan, EntityUid body)
    {
        return entMan.TryGetComponent<PainComponent>(body, out var pain) ? pain.TimedPain.Sum(p => p.Amount.Float()) : 0f;
    }

    private static TimeSpan DoAfterDelay(IEntityManager entMan, EntityUid user)
    {
        return entMan.GetComponent<DoAfterComponent>(user).DoAfters.OrderBy(d => d.Key).Last().Value.Args.Delay; // the latest one (the finished ones stay for a moment)
    }

    /// <summary>
    /// Starts the relocation; the user takes a bone setter in the active hand if <paramref name="setter"/>.
    /// </summary>
    private static void Start(IEntityManager entMan, EntityUid patient, EntityUid user, EntityUid part, bool setter)
    {
        if (setter)
        {
            var hands = entMan.System<SharedHandsSystem>();
            var item = entMan.Spawn("Bonesetter", entMan.System<Robust.Shared.GameObjects.SharedTransformSystem>().GetMapCoordinates(user));
            Assert.That(hands.TryPickupAnyHand(user, item));
            Assert.That(hands.GetActiveItem(user), Is.EqualTo(item));
        }

        var surgery = entMan.System<SharedSurgerySystem>();
        Assert.That(surgery.TryDoSurgeryStep(patient, part, user, Surgery, Step, out var error), $"{error}");
    }

    [Test]
    public void Numbers()
    {
        var comp = new RelocationStepComponent();
        Assert.Multiple(() =>
        {
            Assert.That(comp.GetDuration(setter: false, self: true), Is.EqualTo(16f));
            Assert.That(comp.GetDuration(setter: false, self: false), Is.EqualTo(10f));
            Assert.That(comp.GetDuration(setter: true, self: true), Is.EqualTo(9f));
            Assert.That(comp.GetDuration(setter: true, self: false), Is.EqualTo(5f));
            Assert.That(comp.HandChance, Is.EqualTo(0.4f));
        });
    }

    [Test]
    public async Task LocaleExists()
    {
        await using var pair = await PoolManager.GetServerClient();
        var loc = pair.Server.ResolveDependency<ILocalizationManager>();
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(loc.TryGetString("trauma-relocate-failed-self", out _));
            Assert.That(loc.TryGetString("trauma-relocate-failed-user", out _, ("target", "x")));
            Assert.That(loc.TryGetString("trauma-relocate-failed-target", out _, ("user", "x")));
        });

        await pair.CleanReturnAsync();
    }

    // setter, self, seconds
    [TestCase(false, true, 16)]
    [TestCase(false, false, 10)]
    [TestCase(true, true, 9)]
    [TestCase(true, false, 5)]
    public async Task Timings(bool setter, bool self, int seconds)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid patient = default, user = default, arm = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            patient = SpawnBody(entMan, map.MapCoords);
            user = self ? patient : SpawnBody(entMan, map.MapCoords);
            arm = GetPart(entMan, patient, TargetBodyPart.LeftArm);
            Assert.That(sys.TryAddTrauma(arm, SpecialTrauma.Dislocation));

            sys.ForcedRoll = 0f; // by hand it works too
            Start(entMan, patient, user, arm, setter);
            Assert.That(DoAfterDelay(entMan, user), Is.EqualTo(TimeSpan.FromSeconds(seconds)));
        });

        try
        {
            await server.WaitRunTicks(seconds * 30 - 15); // half a second before the end
            await server.WaitAssertion(() =>
                Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(arm, SpecialTrauma.Dislocation), "still dislocated"));

            await server.WaitRunTicks(45);
            await server.WaitAssertion(() =>
                Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(arm, SpecialTrauma.Dislocation), Is.False, "relocated"));
        }
        finally
        {
            await server.WaitPost(() => entMan.System<SpecialTraumaSystem>().ForcedRoll = null);
        }

        await pair.CleanReturnAsync();
    }

    // self
    [TestCase(false)]
    [TestCase(true)]
    public async Task SetterNeverHurtsAndAlwaysWorks(bool self)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        EntityUid patient = default, user = default, arm = default, head = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            patient = SpawnBody(entMan, map.MapCoords);
            user = self ? patient : SpawnBody(entMan, map.MapCoords);
            arm = GetPart(entMan, patient, TargetBodyPart.LeftArm);
            head = GetPart(entMan, patient, TargetBodyPart.Head);
            Assert.That(sys.TryAddTrauma(arm, SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(head, SpecialTrauma.Dislocation));

            sys.ForcedRoll = 0.99f; // by hand this would fail
            Start(entMan, patient, user, arm, setter: true);
        });

        try
        {
            await server.WaitRunTicks(self ? 9 * 30 + 15 : 5 * 30 + 15);
            await server.WaitAssertion(() =>
            {
                var sys = entMan.System<SpecialTraumaSystem>();
                Assert.That(sys.HasTrauma(arm, SpecialTrauma.Dislocation), Is.False, "the joint is back in the first attempt");
                Assert.That(Pain(entMan, patient), Is.EqualTo(0f), "the setter does not hurt");
                Assert.That(self || Pain(entMan, user) == 0f);

                // The jaw too: the setter is in the active hand still.
                var surgery = entMan.System<SharedSurgerySystem>();
                Assert.That(surgery.TryDoSurgeryStep(patient, head, user, "SurgeryResetJaw", "SurgeryStepResetJaw", out var error), $"{error}");
                Assert.That(DoAfterDelay(entMan, user), Is.EqualTo(TimeSpan.FromSeconds(self ? 9 : 5)));
            });

            await server.WaitRunTicks(self ? 9 * 30 + 15 : 5 * 30 + 15);
            await server.WaitAssertion(() =>
            {
                Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(head, SpecialTrauma.Dislocation), Is.False);
                Assert.That(Pain(entMan, patient), Is.EqualTo(0f));
            });
        }
        finally
        {
            await server.WaitPost(() => entMan.System<SpecialTraumaSystem>().ForcedRoll = null);
        }

        await pair.CleanReturnAsync();
    }

    // self
    [TestCase(false)]
    [TestCase(true)]
    public async Task HandFailureKeepsTheDislocationAndHurts(bool self)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;

        var seconds = self ? 16 : 10;
        var one = self ? 30f : 15f;
        EntityUid patient = default, user = default, arm = default;
        await server.WaitAssertion(() =>
        {
            var sys = entMan.System<SpecialTraumaSystem>();
            patient = SpawnBody(entMan, map.MapCoords);
            user = self ? patient : SpawnBody(entMan, map.MapCoords);
            arm = GetPart(entMan, patient, TargetBodyPart.LeftArm);
            Assert.That(sys.TryAddTrauma(arm, SpecialTrauma.Dislocation));
            Assert.That(sys.TryAddTrauma(GetPart(entMan, patient, TargetBodyPart.Head), SpecialTrauma.Dislocation));
        });

        try
        {
            // Two failures: 40% is "roll below 0.4", 0.4 is already a miss.
            foreach (var (roll, attempt) in new[] { (0.99f, 1), (0.4f, 2) })
            {
                await server.WaitPost(() => entMan.System<SpecialTraumaSystem>().ForcedRoll = roll);
                await server.WaitAssertion(() => Start(entMan, patient, user, arm, setter: false));
                await server.WaitRunTicks(seconds * 30 + 15);
                await server.WaitAssertion(() =>
                {
                    Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(arm, SpecialTrauma.Dislocation), "a failure keeps the dislocation");
                    Assert.That(entMan.HasComponent<SpecialTraumaBodyComponent>(patient));
                    Assert.That(Pain(entMan, patient), Is.EqualTo(one * attempt), "a failed attempt hurts too");
                });
            }

            // The third one works (the roll 0.39 is below 0.4) and hurts like the failed ones.
            await server.WaitPost(() => entMan.System<SpecialTraumaSystem>().ForcedRoll = 0.39f);
            await server.WaitAssertion(() => Start(entMan, patient, user, arm, setter: false));
            await server.WaitRunTicks(seconds * 30 + 15);
            await server.WaitAssertion(() =>
            {
                Assert.That(entMan.System<SpecialTraumaSystem>().HasTrauma(arm, SpecialTrauma.Dislocation), Is.False);
                Assert.That(Pain(entMan, patient), Is.EqualTo(one * 3));
            });
        }
        finally
        {
            await server.WaitPost(() => entMan.System<SpecialTraumaSystem>().ForcedRoll = null);
        }

        await pair.CleanReturnAsync();
    }
}
