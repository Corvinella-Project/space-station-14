// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.Grab;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.GrabIntent;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

/// <summary>
/// A cut throat from two «Тяжёлая атака» in a row with a knife, only inside the knife grab (<see cref="PowerKnifeNeckCutSystem"/>).
/// The hits are raised as <see cref="CombatMeleeLandedEvent"/> with
/// <see cref="CombatWindupSystem.ForcedPowerUser"/>, so the test does not depend on wind-up timing.
/// </summary>
[TestFixture]
[TestOf(typeof(PowerKnifeNeckCutSystem))]
public sealed class PowerKnifeNeckCutTest
{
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

    private sealed class Scene
    {
        public required EntityUid Attacker;
        public required EntityUid Victim;
        public required EntityUid Knife;
        public required EntityUid Head;
    }

    private static async Task<Scene> Setup(Pair.TestPair pair, bool grab = true)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var scene = new Scene
        {
            Attacker = default, Victim = default, Knife = default, Head = default,
        };

        await pair.Server.WaitPost(() =>
        {
            scene.Attacker = entMan.Spawn("MobHuman", map.MapCoords);
            scene.Victim = entMan.Spawn("MobHuman", map.MapCoords);
            scene.Knife = entMan.Spawn("CombatKnife", map.MapCoords);
            scene.Head = GetPart(entMan, scene.Victim, TargetBodyPart.Head);
            entMan.EnsureComponent<TargetingComponent>(scene.Attacker);
            if (grab)
            {
                // The knife grab: the attacker holds the knife and the victim in the suffocating stage.
                Assert.That(entMan.System<SharedHandsSystem>().TryPickupAnyHand(scene.Attacker, scene.Knife));
                Assert.That(entMan.System<PullingSystem>().TryStartPull(scene.Attacker, scene.Victim, force: true));
                var puller = entMan.GetComponent<PullerComponent>(scene.Attacker);
                var intent = entMan.GetComponent<GrabIntentComponent>(scene.Attacker);
                var pullable = entMan.GetComponent<PullableComponent>(scene.Victim);
                var grabbable = entMan.GetComponent<GrabbableComponent>(scene.Victim);
                Assert.That(entMan.System<GrabIntentSystem>().TrySetGrabStages((scene.Attacker, puller, intent), (scene.Victim, pullable, grabbable), GrabStage.Suffocate));
                Assert.That(entMan.HasComponent<LockedKnifeComponent>(scene.Knife), "the knife holds the throat");
            }

            entMan.System<SpecialTraumaSystem>().ForcedRoll = null;
            entMan.System<CombatWindupSystem>().ForcedPowerUser = null;
        });

        return scene;
    }

    private static void CleanupHooks(IEntityManager entMan)
    {
        entMan.System<SpecialTraumaSystem>().ForcedRoll = null;
        entMan.System<CombatWindupSystem>().ForcedPowerUser = null;
    }

    /// <summary>
    /// A landed «Тяжёлая атака». <paramref name="power"/> is the power-attack flag;
    /// without it the hit is an ordinary one and breaks the series.
    /// </summary>
    private static void Land(IEntityManager entMan, Scene scene, TargetBodyPart aim, bool power, EntityUid? weapon = null)
    {
        var windup = entMan.System<CombatWindupSystem>();
        windup.ForcedPowerUser = power ? scene.Attacker : null;
        entMan.GetComponent<TargetingComponent>(scene.Attacker).Target = aim;
        var ev = new CombatMeleeLandedEvent(scene.Attacker, scene.Victim, weapon ?? scene.Knife, false, 1f, true);
        entMan.EventBus.RaiseEvent(EventSource.Local, ref ev);
        windup.ForcedPowerUser = null;
    }

    [Test]
    public async Task TwoHeaviesInTheGrabChestThenHeadCutTheThroat()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0.39f;
                Land(entMan, scene, TargetBodyPart.Chest, power: true);
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), "the first heavy starts the series");
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "the first hit does not cut");

                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), "a roll below 40% cuts");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False, "the pair is used up");
                Assert.That(entMan.HasComponent<LockedKnifeComponent>(scene.Knife), Is.False, "a cut ends the grab");
                Assert.That(entMan.GetComponent<PullerComponent>(scene.Attacker).Pulling, Is.Null, "a cut ends the grab");
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FailedRollDoesNotCutAndUsesThePairUp()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0.4f; // not strictly below 0.4
                Land(entMan, scene, TargetBodyPart.Chest, power: true);
                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "a roll of 0.4 does not cut");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False, "the pair is used up anyway");

                // A third heavy only starts a new series, it does not cut on its own.
                traumas.ForcedRoll = 0f;
                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "a new series needs a second hit");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker));
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightHitBetweenTheHeaviesResetsTheSeries()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0f;
                Land(entMan, scene, TargetBodyPart.Chest, power: true);
                Land(entMan, scene, TargetBodyPart.Chest, power: false);
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False, "a light hit ends the series");

                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "the heavy after a light hit is a new first hit");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), "a new series starts");
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FistsDoNotCutTheThroat()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0f;
                Land(entMan, scene, TargetBodyPart.Head, power: true, weapon: scene.Attacker);
                Land(entMan, scene, TargetBodyPart.Head, power: true, weapon: scene.Attacker);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "fists have no Knife tag");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False);
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Proves that the non-ref <see cref="ComboAttackPerformedEvent"/> handler actually runs: a disarm between the two
    /// heavies ends the series.
    /// </summary>
    [Test]
    public async Task OutsideOfTheGrabHeavyHitsNeverCut()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair, grab: false);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0f;
                Land(entMan, scene, TargetBodyPart.Chest, power: true);
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False, "no series without the knife grab");
                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False, "no knife cut without the grab");
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False);
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DisarmBetweenTheHeaviesResetsTheSeries()
    {
        await using var pair = await PoolManager.GetServerClient();
        var scene = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var traumas = entMan.System<SpecialTraumaSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            try
            {
                traumas.ForcedRoll = 0f;
                Land(entMan, scene, TargetBodyPart.Chest, power: true);
                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker));

                entMan.EventBus.RaiseLocalEvent(scene.Attacker,
                    new ComboAttackPerformedEvent(scene.Attacker, scene.Victim, scene.Attacker, ComboAttackType.Disarm));

                Assert.That(entMan.HasComponent<PowerKnifeSeriesComponent>(scene.Attacker), Is.False,
                    "the ComboAttackPerformedEvent handler did not fire (a disarm should end the series)");

                Land(entMan, scene, TargetBodyPart.Head, power: true);
                Assert.That(traumas.HasTrauma(scene.Head, SpecialTrauma.NeckCut), Is.False);
            }
            finally
            {
                CleanupHooks(entMan);
            }
        });

        await pair.CleanReturnAsync();
    }
}
