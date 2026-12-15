// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Movement;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Standing;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Movement;

/// <summary>
/// Corvinella - the leg penalties multiply the current speed (2.5 -> 1.25 -> 0.625), the crawl speed is the dynamic
/// one with a floor of 0.6 for the walk and the sprint, a body without legs and arms doesn't move.
/// </summary>
[TestFixture]
[TestOf(typeof(LegSpeedRules))]
public sealed class LegSpeedCrawlTest
{
    private const float Tolerance = 0.02f;

    private static EntityUid SpawnHuman(IEntityManager entMan, TestMapData map)
    {
        var human = entMan.SpawnEntity("MobHuman", map.GridCoords);
        entMan.RemoveComponent<BarotraumaComponent>(human); // the test map is a vacuum: its damage would add pain
        return human;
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

    private static void BreakBone(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        var part = GetPart(entMan, body, target);
        EntityUid bone = default;
        foreach (var comp in entMan.EntityQuery<BoneComponent>(true))
        {
            if (comp.BoneWoundable == part)
                bone = comp.Owner;
        }

        Assert.That(bone, Is.Not.EqualTo(default(EntityUid)), "the part has a bone");
        var special = entMan.System<SpecialTraumaSystem>();
        var previous = special.ForcedRoll;
        special.ForcedRoll = 1f; // no special traumas from the break
        try
        {
            entMan.System<TraumaSystem>().SetBoneIntegrity(bone, 5);
        }
        finally
        {
            special.ForcedRoll = previous;
        }
    }

    private static void Detach(IEntityManager entMan, EntityUid body, TargetBodyPart target)
    {
        Assert.That(entMan.System<SharedBodySystem>().TryDetachPart(GetPart(entMan, body, target)), $"{target} detached");
    }

    [Test]
    public void CrawlNumbers()
    {
        Assert.That(LegSpeedRules.MinCrawlSpeed, Is.EqualTo(0.6f));
        Assert.That(LegSpeedRules.LegFactor(0f, 2), Is.EqualTo(0.5f));
        Assert.That(LegSpeedRules.LegFactor(1f, 2), Is.EqualTo(1f));
        Assert.That(LegSpeedRules.LegFactor(0f, 2) * LegSpeedRules.LegFactor(0f, 2), Is.EqualTo(0.25f));
    }

    [Test]
    public async Task BrokenLegsMultiplyTheSpeed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var human = SpawnHuman(entMan, map);
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var standing = entMan.System<StandingStateSystem>();
            var walk = move.CurrentWalkSpeed;
            var sprint = move.CurrentSprintSpeed;
            Assert.That(walk, Is.EqualTo(2.5f).Within(Tolerance));

            BreakBone(entMan, human, TargetBodyPart.LeftLeg);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(walk * 0.5f).Within(Tolerance), "one broken leg: -50%");
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(sprint * 0.5f).Within(Tolerance));

            BreakBone(entMan, human, TargetBodyPart.RightLeg);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(walk * 0.25f).Within(Tolerance), "the second one: -50% of what is left, not 0");
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0.625f).Within(Tolerance));
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(sprint * 0.25f).Within(Tolerance));
            Assert.That(standing.IsDown(human), Is.False, "it still walks");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrawlIsDynamicWithTheFloor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var human = SpawnHuman(entMan, map);
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var standing = entMan.System<StandingStateSystem>();

            // Healthy legs: lying without a knockdown, the dynamic speed is unchanged (above the floor).
            Assert.That(standing.Down(human));
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(4.5f).Within(Tolerance));
            Assert.That(standing.Stand(human));

            BreakBone(entMan, human, TargetBodyPart.LeftLeg);
            BreakBone(entMan, human, TargetBodyPart.RightLeg);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0.625f).Within(Tolerance));

            // Pain state 3 ("crawl only"): the body is down and cannot stand, the dynamic crawl stays at or above the floor.
            entMan.EnsureComponent<PainCrawlComponent>(human);
            Assert.That(standing.Down(human));
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0.625f).Within(Tolerance), "dynamic crawl of two broken legs");
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(1.125f).Within(Tolerance));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoLegsStillCrawlsNoArmsNoLegsDoesNot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var human = SpawnHuman(entMan, map);
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var standing = entMan.System<StandingStateSystem>();
            var walk = move.CurrentWalkSpeed;

            // No arms, legs are fine: nothing changes.
            Detach(entMan, human, TargetBodyPart.LeftArm);
            Detach(entMan, human, TargetBodyPart.RightArm);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(walk).Within(Tolerance), "arms don't matter for walking");
            Assert.That(standing.IsDown(human), Is.False);

            // No legs, arms are fine (here: none yet, so put the arms back by using a second body).
        });

        await server.WaitAssertion(() =>
        {
            var crawler = SpawnHuman(entMan, map);
            var move = entMan.GetComponent<MovementSpeedModifierComponent>(crawler);
            var standing = entMan.System<StandingStateSystem>();

            Detach(entMan, crawler, TargetBodyPart.LeftLeg);
            Detach(entMan, crawler, TargetBodyPart.RightLeg);
            Assert.That(standing.IsDown(crawler), "no legs: it lies");
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0.625f).Within(Tolerance), "no legs: crawls at the dynamic speed, above the floor");
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(1.125f).Within(Tolerance));

            // No legs and no arms: no movement at all.
            Detach(entMan, crawler, TargetBodyPart.LeftArm);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0.625f).Within(Tolerance), "one arm is enough");
            Detach(entMan, crawler, TargetBodyPart.RightArm);
            Assert.That(move.CurrentWalkSpeed, Is.EqualTo(0f).Within(1e-4f), "no legs and no arms: no movement");
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(0f).Within(1e-4f));
        });

        await pair.CleanReturnAsync();
    }
}
