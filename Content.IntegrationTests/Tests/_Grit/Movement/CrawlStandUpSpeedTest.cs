// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Movement;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Grit.Traumas;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Movement;

/// <summary>
/// Corvinella - the crawl speed is the dynamic one with a floor of 0.6; standing up (from a knockdown or from lying)
/// gives the normal standing speed back at once.
/// </summary>
[TestFixture]
public sealed class CrawlStandUpSpeedTest
{
    private const float Tolerance = 0.02f;

    private static EntityUid SpawnHuman(IEntityManager entMan, TestMapData map)
    {
        var human = entMan.SpawnEntity("MobHuman", map.GridCoords);
        entMan.RemoveComponent<BarotraumaComponent>(human);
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

        var special = entMan.System<SpecialTraumaSystem>();
        var previous = special.ForcedRoll;
        special.ForcedRoll = 1f;
        try
        {
            entMan.System<TraumaSystem>().SetBoneIntegrity(bone, 5);
        }
        finally
        {
            special.ForcedRoll = previous;
        }
    }

    private static void Knock(IEntityManager entMan, EntityUid human, bool autoStand)
    {
        var kd = entMan.EnsureComponent<KnockedDownComponent>(human);
        var stun = entMan.System<SharedStunSystem>();
        stun.SetAutoStand((human, kd), autoStand);
        stun.SetKnockdownTime((human, kd), autoStand ? System.TimeSpan.FromSeconds(1) : System.TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task StandUpGivesTheNormalSpeedBack()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        EntityUid human = default;
        EntityUid control = default;
        float walk0 = 0, sprint0 = 0;

        await server.WaitPost(() =>
        {
            human = SpawnHuman(entMan, map);
            control = SpawnHuman(entMan, map);
            var m = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            walk0 = m.CurrentWalkSpeed;
            sprint0 = m.CurrentSprintSpeed;
        });

        // Manual lie-down and stand.
        await server.WaitPost(() =>
        {
            var standing = entMan.System<StandingStateSystem>();
            Assert.That(standing.Down(human));
            Assert.That(standing.Stand(human));
            var m = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            Assert.That(m.CurrentWalkSpeed, Is.EqualTo(walk0).Within(Tolerance), "stand from lying: walk");
            Assert.That(m.CurrentSprintSpeed, Is.EqualTo(sprint0).Within(Tolerance), "stand from lying: sprint");
        });

        // Knockdown, force stand up: checked right away, before any later refresh.
        await server.WaitPost(() => Knock(entMan, human, false));
        await pair.RunSeconds(1.5f);
        await server.WaitPost(() =>
        {
            Assert.That(entMan.HasComponent<KnockedDownComponent>(human));
            Assert.That(entMan.GetComponent<MovementSpeedModifierComponent>(human).CurrentWalkSpeed, Is.LessThan(walk0 - Tolerance), "knocked down: crawls slower");
            entMan.System<SharedStunSystem>().ForceStandUp(human);
            var m = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            Assert.That(entMan.System<StandingStateSystem>().IsDown(human), Is.False);
            Assert.That(entMan.HasComponent<KnockedDownComponent>(human), Is.False);
            Assert.That(m.CurrentWalkSpeed, Is.EqualTo(walk0).Within(Tolerance), "force stand: walk");
            Assert.That(m.CurrentSprintSpeed, Is.EqualTo(sprint0).Within(Tolerance), "force stand: sprint");
        });

        // Knockdown with auto stand.
        await server.WaitPost(() => Knock(entMan, human, true));
        await pair.RunSeconds(0.3f);
        for (var i = 0; i < 60; i++)
        {
            var done = false;
            await server.WaitPost(() => done = !entMan.HasComponent<KnockedDownComponent>(human));
            if (done)
                break;
            await pair.RunSeconds(0.1f);
        }
        await server.WaitPost(() =>
        {
            var m = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            Assert.That(entMan.HasComponent<KnockedDownComponent>(human), Is.False, "stood up");
            Assert.That(entMan.System<StandingStateSystem>().IsDown(human), Is.False);
            var c = entMan.GetComponent<MovementSpeedModifierComponent>(control);
            Assert.That(m.CurrentWalkSpeed, Is.EqualTo(c.CurrentWalkSpeed).Within(Tolerance), "auto stand: walk");
            Assert.That(m.CurrentSprintSpeed, Is.EqualTo(c.CurrentSprintSpeed).Within(Tolerance), "auto stand: sprint");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrawlWithHeavySlowdownsKeepsTheFloor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitPost(() =>
        {
            var human = SpawnHuman(entMan, map);
            var m = entMan.GetComponent<MovementSpeedModifierComponent>(human);
            var standing = entMan.System<StandingStateSystem>();

            BreakBone(entMan, human, TargetBodyPart.LeftLeg);
            BreakBone(entMan, human, TargetBodyPart.RightLeg);

            Knock(entMan, human, false);
            Assert.That(standing.IsDown(human));
            Assert.That(m.CurrentWalkSpeed, Is.GreaterThanOrEqualTo(LegSpeedRules.MinCrawlSpeed - 1e-3f), "crawl floor walk");
            Assert.That(m.CurrentSprintSpeed, Is.GreaterThanOrEqualTo(LegSpeedRules.MinCrawlSpeed - 1e-3f), "crawl floor sprint");

            entMan.RemoveComponent<KnockedDownComponent>(human);

            // Pain crawl (state 3) on broken legs.
            entMan.EnsureComponent<PainCrawlComponent>(human);
            standing.Down(human);
            Assert.That(m.CurrentWalkSpeed, Is.GreaterThanOrEqualTo(LegSpeedRules.MinCrawlSpeed - 1e-3f));
            Assert.That(m.CurrentSprintSpeed, Is.GreaterThanOrEqualTo(LegSpeedRules.MinCrawlSpeed - 1e-3f));
        });

        await pair.CleanReturnAsync();
    }
}
