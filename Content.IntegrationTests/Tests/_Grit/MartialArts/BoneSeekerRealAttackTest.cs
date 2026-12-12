// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Gravity;
using Content.Shared.Interaction.Events;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// The bone-counting manual through the real attack path (wound-up punches and «Тяжёлая атака»): the bone seeker
/// (harm, heavy, harm, heavy) must add its bonus damage for the broken bones, and a light harm must never stand in for
/// a heavy step (nor a heavy for a harm step).
/// </summary>
[TestFixture]
public sealed class BoneSeekerRealAttackTest
{
    private sealed class World
    {
        public TestPair Pair = default!;
        public TestMapData Map = default!;
        public EntityUid Attacker;
    }

    private static async Task<World> SetupWorld(TestPair pair)
    {
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitPost(() =>
        {
            var mapSys = server.System<SharedMapSystem>();
            for (var x = -6; x <= 6; x++)
            for (var y = -6; y <= 6; y++)
                mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            server.System<GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);

        var world = new World { Pair = pair, Map = map };
        await server.WaitPost(() =>
        {
            world.Attacker = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            CombatTestTiming.LegacyAll(entMan);
            server.System<SharedCombatModeSystem>().SetInCombatMode(world.Attacker, true);
            entMan.RemoveComponent<BarotraumaComponent>(world.Attacker);
            // No suffocation: the damage the attacker takes would feed his «Размен» and change the numbers.
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(world.Attacker);
            entMan.EnsureComponent<TargetingComponent>(world.Attacker).Target = TargetBodyPart.Chest;
            var book = entMan.SpawnEntity("GritBoneCountingManual", map.GridCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(world.Attacker));
        });
        await server.WaitRunTicks(5);
        return world;
    }

    private static async Task<EntityUid> SpawnVictim(World world)
    {
        var server = world.Pair.Server;
        var entMan = server.EntMan;
        EntityUid victim = default;
        await server.WaitPost(() =>
        {
            victim = entMan.SpawnEntity("MobHuman", world.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            CombatTestTiming.LegacyAll(entMan);
            server.System<SharedCombatModeSystem>().SetInCombatMode(victim, true);
            entMan.RemoveComponent<BarotraumaComponent>(victim);
        });
        await server.WaitRunTicks(3);
        return victim;
    }

    private static int Ticks(World world, double seconds) =>
        (int) Math.Ceiling(seconds / world.Pair.Server.Timing.TickPeriod.TotalSeconds);

    private static void Place(World world, EntityUid victim)
    {
        var server = world.Pair.Server;
        var xform = server.System<SharedTransformSystem>();
        xform.SetCoordinates(victim, world.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
        server.System<SharedPhysicsSystem>().SetLinearVelocity(victim, Vector2.Zero);
        xform.SetLocalRotation(world.Attacker, new Vector2(1f, 0f).ToWorldAngle());
    }

    /// <summary>A real wound-up punch (a harm).</summary>
    private static async Task Punch(World world, EntityUid victim)
    {
        var server = world.Pair.Server;
        var entMan = server.EntMan;
        var melee = server.System<SharedMeleeWeaponSystem>();
        await server.WaitPost(() =>
        {
            Place(world, victim);
            Assert.That(melee.TryGetWeapon(world.Attacker, out var weaponUid, out var weapon), Is.True);
            weapon!.NextAttack = TimeSpan.Zero;
            entMan.RemoveComponent<CombatAttackCooldownComponent>(world.Attacker);
            Assert.That(melee.AttemptLightAttack(world.Attacker, weaponUid, weapon, victim), Is.True, "punch");
        });
        await server.WaitRunTicks(Ticks(world, 0.6));
    }

    /// <summary>A real «Тяжёлая атака» (the power attack key): its own wind-up and a 2 s cooldown the test waits out.</summary>
    private static async Task HeavyAttack(World world, EntityUid victim)
    {
        var server = world.Pair.Server;
        var entMan = server.EntMan;
        var melee = server.System<SharedMeleeWeaponSystem>();
        var windup = server.System<CombatWindupSystem>();
        await server.WaitPost(() =>
        {
            Place(world, victim);
            Assert.That(melee.TryGetWeapon(world.Attacker, out _, out var weapon), Is.True);
            weapon!.NextAttack = TimeSpan.Zero;
            entMan.RemoveComponent<CombatAttackCooldownComponent>(world.Attacker);
            Assert.That(windup.TryStartPowerAttack(world.Attacker, entMan.GetComponent<TransformComponent>(victim).Coordinates, victim), Is.True,
                "heavy attack");
        });
        await server.WaitRunTicks(Ticks(world, 1.5));
    }

    private static List<ComboAttackType> History(World world) =>
        new(world.Pair.Server.EntMan.GetComponent<CanPerformComboComponent>(world.Attacker).LastAttacks);

    /// <summary>Wait the heavy cooldown out the way a player does, without letting the history lapse.</summary>
    private static Task WaitHeavyCooldown(World world) => world.Pair.Server.WaitRunTicks(Ticks(world, 1.2));

    [Test]
    public async Task LightPunchesNeverFillAHeavyStep()
    {
        await using var pair = await PoolManager.GetServerClient();
        var world = await SetupWorld(pair);
        var victim = await SpawnVictim(world);
        var entMan = pair.Server.EntMan;

        // Harm, harm, harm: the rib crusher wants a heavy attack last, so no breath block.
        await Punch(world, victim);
        await Punch(world, victim);
        await Punch(world, victim);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<KravMagaBlockedBreathingComponent>(victim), Is.False,
                "three light punches were counted as the rib crusher");
            Assert.That(History(world), Is.EqualTo(new List<ComboAttackType> { ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Harm }));
        });

        // Harm, harm, harm, harm: the bone seeker wants heavy attacks on steps two and four.
        await Punch(world, victim);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(History(world), Is.EqualTo(new List<ComboAttackType>
                { ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Harm }),
                "four light punches must stay four harms and fire nothing");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeavyAttacksNeverFillAHarmStep()
    {
        await using var pair = await PoolManager.GetServerClient();
        var world = await SetupWorld(pair);
        var victim = await SpawnVictim(world);
        var entMan = pair.Server.EntMan;

        // Heavy, heavy, heavy: the rib crusher is harm, harm, heavy - the two heavies must not stand in for the harms.
        await HeavyAttack(world, victim);
        await WaitHeavyCooldown(world);
        await HeavyAttack(world, victim);
        await WaitHeavyCooldown(world);
        await HeavyAttack(world, victim);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<KravMagaBlockedBreathingComponent>(victim), Is.False,
                "heavy attacks were counted as harms of the rib crusher");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>Runs harm, heavy, harm, heavy for real and returns the Blunt the last heavy added to <paramref name="part"/> and the stamina it took.</summary>
    private static async Task<(float Blunt, float Stamina, bool Fired)> RunSeeker(World world, EntityUid victim, TargetBodyPart part)
    {
        var server = world.Pair.Server;
        var entMan = server.EntMan;
        await server.WaitPost(() => entMan.GetComponent<TargetingComponent>(world.Attacker).Target = part);

        await Punch(world, victim);
        await HeavyAttack(world, victim);
        await WaitHeavyCooldown(world);
        await Punch(world, victim);

        var before = 0f;
        var stamBefore = 0f;
        await server.WaitPost(() =>
        {
            Assert.That(History(world), Is.EqualTo(new List<ComboAttackType>
                { ComboAttackType.Harm, ComboAttackType.Heavy, ComboAttackType.Harm }), "the first three real attacks of the seeker");
            before = BoneCountingManualTest.PartBlunt(entMan, victim, part);
            stamBefore = entMan.GetComponent<StaminaComponent>(victim).StaminaDamage;
        });
        await HeavyAttack(world, victim);

        var after = 0f;
        var stamAfter = 0f;
        var fired = false;
        await server.WaitPost(() =>
        {
            after = BoneCountingManualTest.PartBlunt(entMan, victim, part);
            stamAfter = entMan.GetComponent<StaminaComponent>(victim).StaminaDamage;
            fired = History(world).Count == 0;
        });
        return (after - before, stamAfter - stamBefore, fired);
    }

    [Test]
    public async Task BoneSeekerAddsDamageForEveryBrokenBoneWithRealAttacks()
    {
        await using var pair = await PoolManager.GetServerClient();
        var world = await SetupWorld(pair);
        var entMan = pair.Server.EntMan;

        async Task<(float Blunt, float Stamina, bool Fired)> Run(params TargetBodyPart[] breakParts)
        {
            var victim = await SpawnVictim(world);
            await pair.Server.WaitPost(() =>
            {
                foreach (var part in breakParts)
                    BoneCountingManualTest.BreakPart(entMan, victim, part);
            });
            var result = await RunSeeker(world, victim, TargetBodyPart.Chest);
            await pair.Server.WaitPost(() => entMan.DeleteEntity(victim));
            await pair.Server.WaitRunTicks(Ticks(world, 3)); // let the heavy cooldown and the history pass
            TestContext.Out.WriteLine($"SEEKDATA {breakParts.Length} broken ({string.Join(",", breakParts)}): blunt {result.Blunt:0.00} stamina {result.Stamina:0.00}");
            return result;
        }

        var whole = await Run();
        var elsewhere = await Run(TargetBodyPart.LeftArm, TargetBodyPart.RightLeg); // the aimed chest is whole
        var withChest = await Run(TargetBodyPart.Chest, TargetBodyPart.LeftArm, TargetBodyPart.RightLeg);

        Assert.Multiple(() =>
        {
            Assert.That(whole.Fired && elsewhere.Fired && withChest.Fired, Is.True,
                "the bone seeker did not fire with real attacks");
            // The same real hit, with 0, 2 and 3 broken bones (3 stages each): +5 Blunt and +10 stamina per stage.
            Assert.That(elsewhere.Blunt - whole.Blunt, Is.EqualTo(30f).Within(0.5f), "2 broken bones elsewhere: 6 stages, +5 Blunt each");
            Assert.That(elsewhere.Stamina - whole.Stamina, Is.EqualTo(60f).Within(1f), "+10 stamina per stage");
            Assert.That(withChest.Blunt - whole.Blunt, Is.EqualTo(45f).Within(0.5f), "3 broken bones: 9 stages, +5 Blunt each");
            // +90 stamina would pass the 100 stamina limit of the body, so it just goes up more than with 6 stages.
            Assert.That(withChest.Stamina - whole.Stamina, Is.GreaterThan(elsewhere.Stamina - whole.Stamina + 5f), "+10 stamina per stage");
        });

        await pair.CleanReturnAsync();
    }
}
