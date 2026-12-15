// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.Grab;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Common.Weapons.Ranged;
using Content.Shared.FixedPoint;
using Content.Goobstation.Shared._Grit.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Goobstation.Shared.Sprinting;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Grit.Shared.MartialArts.BoardingCombat;
using Content.IntegrationTests.Pair;
using Content.Server.Gravity;
using Content.Shared._Grit.Combat;
using Content.Shared._Trauma.Throwing;
using Content.Shared.Gravity;
using Content.Shared.Input;
using Robust.Client.GameObjects;
using Robust.Client.Input;
using Robust.Shared.Input;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Power.Components;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// «Основы абордажного боя» (the captain): the book, the weapon combo steps, the passives and the four combos.
/// </summary>
[TestFixture]
public sealed class BoardingCombatTest
{
    private sealed class Scene
    {
        public required TestPair Pair;
        public EntityUid Captain;
        public EntityUid Victim;
        public EntityUid Sabre;
        public EntityUid Pistol;
        public MapCoordinates Coords;
    }

    private static async Task<Scene> Setup(TestPair pair, bool weapons = true, float victimOffset = 0.8f)
    {
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var scene = new Scene { Pair = pair, Coords = map.MapCoords };
        await pair.Server.WaitPost(() =>
        {
            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(map.Grid, gravity);

            scene.Captain = entMan.Spawn("MobHuman", map.MapCoords);
            scene.Victim = entMan.Spawn("MobHuman", map.MapCoords.Offset(new Vector2(victimOffset, 0)));
            foreach (var body in new[] { scene.Captain, scene.Victim })
            {
                entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(body);
                entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(body);
            }

            entMan.EnsureComponent<TargetingComponent>(scene.Captain).Target = TargetBodyPart.Chest;

            var book = entMan.Spawn("GritBoardingCombatManual", map.MapCoords);
            entMan.EventBus.RaiseLocalEvent(book, new UseInHandEvent(scene.Captain));

            if (weapons)
            {
                var hands = entMan.System<SharedHandsSystem>();
                scene.Sabre = entMan.Spawn("CaptainSabre", map.MapCoords);
                scene.Pistol = entMan.Spawn("WeaponAntiqueLaser", map.MapCoords);
                Assert.That(hands.TryPickupAnyHand(scene.Captain, scene.Sabre, checkActionBlocker: false, animate: false));
                Assert.That(hands.TryPickupAnyHand(scene.Captain, scene.Pistol, checkActionBlocker: false, animate: false));
            }
        });
        await pair.RunTicksSync(5);
        return scene;
    }

    private static void Step(IEntityManager entMan, Scene s, EntityUid weapon, ComboAttackType type, EntityUid? target = null)
    {
        entMan.EventBus.RaiseLocalEvent(s.Captain, new ComboAttackPerformedEvent(s.Captain, target ?? s.Victim, weapon, type));
    }

    private static void SabreHeavy(IEntityManager entMan, Scene s)
    {
        var windup = entMan.System<CombatWindupSystem>();
        windup.ForcedPowerUser = s.Captain;
        try
        {
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
        }
        finally
        {
            windup.ForcedPowerUser = null;
        }
    }

    private static FixedPoint2 Blood(IEntityManager entMan, EntityUid body)
    {
        var bloodstream = entMan.GetComponent<BloodstreamComponent>(body);
        var solutions = entMan.System<SharedSolutionContainerSystem>();
        Assert.That(solutions.ResolveSolution(body, bloodstream.BloodSolutionName, ref bloodstream.BloodSolution, out var solution));
        return solution!.Volume;
    }

    private static float PartDamage(IEntityManager entMan, EntityUid body, TargetBodyPart target, string type)
    {
        var part = BoneCountingManualTest.GetPart(entMan, body, target);
        return entMan.GetComponent<DamageableComponent>(part).Damage.DamageDict.TryGetValue(type, out var v) ? v.Float() : 0f;
    }

    private static float Total(IEntityManager entMan, EntityUid body, string type)
    {
        return entMan.GetComponent<DamageableComponent>(body).Damage.DamageDict.TryGetValue(type, out var v) ? v.Float() : 0f;
    }

    [Test]
    public async Task BookTeachesArtAndWeaponSteps()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<MartialArtsKnowledgeComponent>(s.Captain).MartialArtsForm, Is.EqualTo(MartialArtsForms.GritBoardingCombat));
            Assert.That(entMan.HasComponent<GritBoardingCombatComponent>(s.Captain));
            var combo = entMan.GetComponent<CanPerformComboComponent>(s.Captain);
            Assert.That(combo.LastAttacksLimit, Is.GreaterThanOrEqualTo(5));

            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Assert.That(combo.LastAttacks.Last(), Is.EqualTo(ComboAttackType.Sword));
            Step(entMan, s, s.Sabre, ComboAttackType.HarmLight);
            Assert.That(combo.LastAttacks.Last(), Is.EqualTo(ComboAttackType.SwordWide));
            combo.LastAttacks.Clear();
            SabreHeavy(entMan, s);
            Assert.That(combo.LastAttacks.Last(), Is.EqualTo(ComboAttackType.SwordHeavy));
            Step(entMan, s, s.Pistol, ComboAttackType.HarmLight);
            Assert.That(combo.LastAttacks.Last(), Is.EqualTo(ComboAttackType.PistolWide));

            // Another weapon still clears the series.
            var knife = entMan.Spawn("CombatKnife", s.Coords);
            Step(entMan, s, knife, ComboAttackType.Harm);
            Assert.That(combo.LastAttacks, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BloodHarvestOnSabreCounter()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<SharedHandsSystem>().SetActiveHand(s.Captain, HandOf(entMan, s.Captain, s.Sabre)) || entMan.System<SharedHandsSystem>().GetActiveItem(s.Captain) == s.Sabre);
            var before = Blood(entMan, s.Victim);
            var ev = new CombatCounterLandedEvent(s.Captain, s.Victim, CombatCounterKind.Light);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref ev);
            Assert.That((before - Blood(entMan, s.Victim)).Float(), Is.EqualTo(30f).Within(0.5f), "30u spilled");

            // A kick counter is not a sabre counter.
            before = Blood(entMan, s.Victim);
            var kick = new CombatCounterLandedEvent(s.Captain, s.Victim, CombatCounterKind.Kick);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref kick);
            Assert.That(Blood(entMan, s.Victim), Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }

    private static string HandOf(IEntityManager entMan, EntityUid body, EntityUid item)
    {
        var hands = entMan.System<SharedHandsSystem>();
        foreach (var hand in hands.EnumerateHands(body))
        {
            if (hands.TryGetHeldItem(body, hand, out var held) && held == item)
                return hand;
        }

        Assert.Fail("not held");
        return string.Empty;
    }

    [Test]
    public async Task FootworkDashCooldownAndStamina()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, weapons: false, victimOffset: 5f);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        Vector2 start = default;
        await pair.Server.WaitPost(() =>
        {
            // The test map is a single tile: lay a floor so the dash ends on the ground, not weightless off the grid.
            var mapSys = entMan.System<SharedMapSystem>();
            var capXform = entMan.GetComponent<TransformComponent>(s.Captain);
            var grid = capXform.GridUid!.Value;
            var gridComp = entMan.GetComponent<MapGridComponent>(grid);
            var tile = mapSys.GetTileRef(grid, gridComp, capXform.Coordinates).Tile;
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                mapSys.SetTile(grid, gridComp, new Vector2i(x, y), tile);
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var xform = entMan.System<SharedTransformSystem>();
            start = xform.GetWorldPosition(s.Captain);
            var key = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref key);
            Assert.That(key.Handled, "the sprint key is taken by the dash");
            Assert.That(entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage, Is.EqualTo(10f).Within(0.01f));
            Assert.That(entMan.GetComponent<SprinterComponent>(s.Captain).IsSprinting, Is.False);

            var again = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref again);
            Assert.That(entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage, Is.EqualTo(10f).Within(0.01f), "cooldown");
        });
        await pair.RunSeconds(1.1f);
        await pair.Server.WaitAssertion(() =>
        {
            var moved = (entMan.System<SharedTransformSystem>().GetWorldPosition(s.Captain) - start).Length();
            Assert.That(moved, Is.GreaterThan(0.5f), "dashed backwards about a tile");
            Assert.That(moved, Is.LessThan(1.6f));

            var stamina = entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage;
            var key = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref key);
            Assert.That(entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage, Is.GreaterThan(stamina + 9f), "dash again after the cooldown");

            // Someone without the art just sprints.
            var plain = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Victim, ref plain);
            Assert.That(plain.Handled, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// «Игра ног» is a visible lunge, not a teleport: the move is spread over several ticks, ends within a fraction of a second,
    /// and the flight is a predicted throw so the client starts it at once.
    /// </summary>
    [Test]
    public async Task FootworkDashIsAVisibleLungeNotATeleport()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, weapons: false, victimOffset: 5f);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        await pair.Server.WaitPost(() => LayFloor(entMan, s.Captain));
        await pair.RunTicksSync(5);

        var start = Vector2.Zero;
        var trail = new List<float>();
        await pair.Server.WaitAssertion(() =>
        {
            var xform = entMan.System<SharedTransformSystem>();
            start = xform.GetWorldPosition(s.Captain);
            var key = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref key);
            Assert.That(key.Handled);
            Assert.That(entMan.HasComponent<PredictedThrownItemComponent>(s.Captain), "the lunge is a predicted throw");
        });

        // One reading per tick for a second.
        var ticks = (int) timing.TickRate;
        for (var i = 0; i < ticks; i++)
        {
            await pair.RunTicksSync(1);
            await pair.Server.WaitPost(() => trail.Add((entMan.System<SharedTransformSystem>().GetWorldPosition(s.Captain) - start).Length()));
        }

        var total = trail[^1];
        var tickLen = 1f / timing.TickRate;
        // First tick at which he has covered nine tenths of the way.
        var arrived = trail.FindIndex(d => d >= total * 0.9f) + 1;
        var firstTick = trail[0] / total;
        TestContext.Out.WriteLine($"footwork dash: tick rate {timing.TickRate}, total {total:F2} tiles, 90% by tick {arrived} ({arrived * tickLen:F2}s), first tick {firstTick:P0}");

        Assert.That(total, Is.GreaterThan(0.9f), "a real lunge");
        Assert.That(firstTick, Is.LessThan(0.5f), "not there on the first tick");
        Assert.That(arrived * tickLen, Is.InRange(0.15f, 0.35f), "lands in about a quarter of a second");
        await pair.Server.WaitAssertion(() => Assert.That(entMan.HasComponent<PredictedThrownItemComponent>(s.Captain), Is.False, "the flight is over"));
        await pair.CleanReturnAsync();
    }

    /// <summary>A wall in the way stops the lunge: it does not pass through.</summary>
    [Test]
    public async Task FootworkDashStopsAtAWall()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, weapons: false, victimOffset: 5f);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitPost(() => LayFloor(entMan, s.Captain));
        await pair.RunTicksSync(5);

        var start = Vector2.Zero;
        var back = Vector2.Zero;
        await pair.Server.WaitAssertion(() =>
        {
            var xform = entMan.System<SharedTransformSystem>();
            start = xform.GetWorldPosition(s.Captain);
            // Standing still he lunges straight back from where he faces.
            back = Vector2.Normalize(-xform.GetWorldRotation(s.Captain).ToWorldVec());
            entMan.Spawn("WallSolid", new MapCoordinates(start + back, s.Coords.MapId));
            var key = new SprintKeyPressedEvent(true);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref key);
            Assert.That(key.Handled);
        });
        await pair.RunSeconds(1f);
        await pair.Server.WaitAssertion(() =>
        {
            var moved = Vector2.Dot(entMan.System<SharedTransformSystem>().GetWorldPosition(s.Captain) - start, back);
            // The wall's face is a tile away and he is about a third of a tile wide; unhindered he would go one and a half.
            Assert.That(moved, Is.LessThan(0.8f), "stopped at the wall, not through it");
            Assert.That(moved, Is.GreaterThan(-0.1f));
        });
        await pair.CleanReturnAsync();
    }

    /// <summary>The player's own client starts the lunge at once, without waiting for the server.</summary>
    [Test]
    public async Task FootworkDashIsPredictedOnTheClient()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var s = await Setup(pair, weapons: false, victimOffset: 5f);
        var sEnt = pair.Server.EntMan;
        var cEnt = pair.Client.EntMan;
        await pair.Server.WaitPost(() =>
        {
            LayFloor(sEnt, s.Captain);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Player, s.Captain);
        });
        await pair.RunTicksSync(30);

        var captain = EntityUid.Invalid;
        var start = Vector2.Zero;
        // A real key press on the client: it is predicted there and sent to the server like any other input.
        await pair.Client.WaitPost(() =>
        {
            captain = cEnt.GetEntity(sEnt.GetNetEntity(s.Captain));
            Assert.That(cEnt.EntityExists(captain), "the client sees the captain");
            start = cEnt.System<SharedTransformSystem>().GetWorldPosition(captain);
            var timing = pair.Client.Resolve<IGameTiming>();
            var id = pair.Client.Resolve<IInputManager>().NetworkBindMap.KeyFunctionID(ContentKeyFunctions.Sprint);
            var press = new ClientFullInputCmdMessage(timing.CurTick, timing.TickFraction, id,
                EntityCoordinates.Invalid, default, BoundKeyState.Down, EntityUid.Invalid);
            cEnt.System<InputSystem>().HandleInputCommand(pair.Client.Session, ContentKeyFunctions.Sprint, press);
            Assert.That(cEnt.HasComponent<PredictedThrownItemComponent>(captain), "the client starts the throw itself");
        });

        var clientTrail = new List<float>();
        var serverTrail = new List<float>();
        for (var i = 0; i < 12; i++)
        {
            await pair.RunTicksSync(1);
            await pair.Client.WaitPost(() => clientTrail.Add((cEnt.System<SharedTransformSystem>().GetWorldPosition(captain) - start).Length()));
            await pair.Server.WaitPost(() => serverTrail.Add((sEnt.System<SharedTransformSystem>().GetWorldPosition(s.Captain) - start).Length()));
        }
        TestContext.Out.WriteLine("client: " + string.Join(" ", clientTrail.Select(d => d.ToString("F2"))));
        TestContext.Out.WriteLine("server: " + string.Join(" ", serverTrail.Select(d => d.ToString("F2"))));

        Assert.That(clientTrail[1], Is.GreaterThan(0.2f), "on his way within a couple of ticks");
        for (var i = 1; i < clientTrail.Count; i++)
            Assert.That(clientTrail[i], Is.GreaterThanOrEqualTo(clientTrail[i - 1] - 0.02f), $"no jerk back at tick {i}");
        Assert.That(clientTrail[^1], Is.EqualTo(serverTrail[^1]).Within(0.1f), "ends where the server says");
        await pair.CleanReturnAsync();
    }

    private static void LayFloor(IEntityManager entMan, EntityUid uid)
    {
        // The test map is a single tile: lay a floor so the dash ends on the ground, not weightless off the grid.
        var mapSys = entMan.System<SharedMapSystem>();
        var xform = entMan.GetComponent<TransformComponent>(uid);
        var grid = xform.GridUid!.Value;
        var gridComp = entMan.GetComponent<MapGridComponent>(grid);
        var tile = mapSys.GetTileRef(grid, gridComp, xform.Coordinates).Tile;
        for (var x = -4; x <= 4; x++)
        for (var y = -4; y <= 4; y++)
            mapSys.SetTile(grid, gridComp, new Vector2i(x, y), tile);
    }

    /// <summary>The captain's series waits eight seconds for the next hit (others five): it survives seven, is gone after eight.</summary>
    [Test]
    public async Task ComboSeriesSurvivesSevenSecondsAndResetsAfterEight()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;

        await pair.Server.WaitAssertion(() => Step(entMan, s, s.Sabre, ComboAttackType.Harm));
        await pair.RunSeconds(7f);
        await pair.Server.WaitAssertion(() =>
        {
            var combo = entMan.GetComponent<CanPerformComboComponent>(s.Captain);
            Assert.That(combo.LastAttacks, Is.EqualTo(new[] { ComboAttackType.Sword }), "still there after seven seconds");
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Assert.That(combo.LastAttacks, Has.Count.EqualTo(2), "the next hit continues the series");
        });

        // The window starts over with every hit: seven seconds later it still stands, after eight with no hit it is gone.
        await pair.RunSeconds(7f);
        await pair.Server.WaitAssertion(() =>
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(s.Captain).LastAttacks, Has.Count.EqualTo(2)));
        await pair.RunSeconds(1.5f);
        await pair.Server.WaitAssertion(() =>
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(s.Captain).LastAttacks, Is.Empty, "reset after eight seconds"));

        // Someone with another art keeps the usual five.
        await pair.Server.WaitAssertion(() =>
        {
            var plain = new ComboResetDelayEvent(s.Victim);
            entMan.EventBus.RaiseLocalEvent(s.Victim, ref plain);
            Assert.That(plain.Delay, Is.Null, "the usual wait stays");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoSpreadGrabWithFullHandsNoSwapDelay()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        await pair.Server.WaitAssertion(() =>
        {
            var recoil = new GetRecoilModifiersEvent { Gun = s.Pistol, User = s.Captain };
            entMan.EventBus.RaiseLocalEvent(s.Captain, recoil);
            Assert.That(recoil.Modifier, Is.EqualTo(0f), "no spread");
            var other = new GetRecoilModifiersEvent { Gun = s.Pistol, User = s.Victim };
            entMan.EventBus.RaiseLocalEvent(s.Victim, other);
            Assert.That(other.Modifier, Is.EqualTo(1f));

            var hands = entMan.System<SharedHandsSystem>();
            Assert.That(hands.TryGetEmptyHand(s.Captain, out _), Is.False, "both hands full");
            Assert.That(entMan.System<PullingSystem>().CanPull(s.Captain, s.Victim), "grab with the sabre and pistol in hands");
            Assert.That(entMan.System<PullingSystem>().TryStartPull(s.Captain, s.Victim), "grabbed");

            // Swap: no swap delay for the item, the shared cooldown of the other hand is gone.
            var cooldown = entMan.EnsureComponent<CombatAttackCooldownComponent>(s.Captain);
            cooldown.NextAttack = timing.CurTime + TimeSpan.FromSeconds(5);
            var sabreMelee = entMan.GetComponent<MeleeWeaponComponent>(s.Sabre);
            sabreMelee.NextAttack = TimeSpan.Zero;
            var inactive = hands.GetActiveItem(s.Captain) == s.Sabre ? s.Pistol : s.Sabre;
            hands.SetActiveHand(s.Captain, HandOf(entMan, s.Captain, inactive));
            if (inactive == s.Pistol)
                hands.SetActiveHand(s.Captain, HandOf(entMan, s.Captain, s.Sabre));
            Assert.That(cooldown.NextAttack, Is.LessThanOrEqualTo(timing.CurTime), "shared cooldown cleared");
            Assert.That(sabreMelee.NextAttack, Is.LessThanOrEqualTo(timing.CurTime), "no swap delay on the sabre");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DisarmBlocksPickupAndShotKnocksDown()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        EntityUid crowbar = default;
        await pair.Server.WaitAssertion(() =>
        {
            var hands = entMan.System<SharedHandsSystem>();
            crowbar = entMan.Spawn("Crowbar", s.Coords);
            Assert.That(hands.TryPickupAnyHand(s.Victim, crowbar, checkActionBlocker: false, animate: false));

            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Step(entMan, s, s.Sabre, ComboAttackType.HarmLight);
            SabreHeavy(entMan, s);

            Assert.That(hands.IsHolding(s.Victim, crowbar), Is.False, "knocked out of the hands");
            Assert.That(entMan.HasComponent<GritBoardingDisarmedComponent>(s.Victim));
            var attempt = new PickupAttemptEvent(s.Victim, crowbar, false);
            entMan.EventBus.RaiseLocalEvent(s.Victim, attempt);
            Assert.That(attempt.Cancelled, "can't pick up");

            var boarder = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            Assert.That(boarder.DisarmFollowupTarget, Is.EqualTo(s.Victim), "follow-up armed");
            entMan.System<BoardingCombatSystem>().OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Assert.That(boarder.DisarmFollowupTarget, Is.Null, "follow-up used");
            Assert.That(entMan.HasComponent<KnockedDownComponent>(s.Victim)
                        || entMan.System<Content.Shared.Standing.StandingStateSystem>().IsDown(s.Victim)
                        || entMan.HasComponent<StunnedComponent>(s.Victim), "the follow-up shot knocks down");
        });
        await pair.RunSeconds(2.2f);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<GritBoardingDisarmedComponent>(s.Victim), Is.False, "pickup block ends");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AssaultPushStaminaStunAndPistolBuff()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, victimOffset: 2f);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        float plain = 0;
        await pair.Server.WaitAssertion(() =>
        {
            var gun = entMan.System<SharedGunSystem>();
            var gunComp = entMan.GetComponent<GunComponent>(s.Pistol);
            var before = Total(entMan, s.Victim, "Heat");
            gun.AttemptShoot(s.Captain, (s.Pistol, gunComp), entMan.GetComponent<TransformComponent>(s.Victim).Coordinates, s.Victim);
            plain = Total(entMan, s.Victim, "Heat") - before;
            Assert.That(plain, Is.GreaterThan(1f), "an ordinary shot hits");
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(s.Captain).LastAttacks.Last(), Is.EqualTo(ComboAttackType.Pistol), "a hit is a combo step");
            entMan.GetComponent<CanPerformComboComponent>(s.Captain).LastAttacks.Clear();

            var staminaBefore = entMan.GetComponent<StaminaComponent>(s.Victim).StaminaDamage;
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Step(entMan, s, s.Pistol, ComboAttackType.HarmLight);
            Step(entMan, s, s.Captain, ComboAttackType.Kick);
            Assert.That(entMan.GetComponent<StaminaComponent>(s.Victim).StaminaDamage - staminaBefore, Is.GreaterThanOrEqualTo(30f - 0.01f), "30 stamina");
            Assert.That(entMan.HasComponent<StunnedComponent>(s.Victim), "stunned");
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).AssaultBuffUntil, Is.GreaterThan(timing.CurTime));
        });
        await pair.RunSeconds(0.6f);
        await pair.Server.WaitAssertion(() =>
        {
            var gun = entMan.System<SharedGunSystem>();
            var gunComp = entMan.GetComponent<GunComponent>(s.Pistol);
            gunComp.NextFire = TimeSpan.Zero;
            var before = Total(entMan, s.Victim, "Heat");
            gun.AttemptShoot(s.Captain, (s.Pistol, gunComp), entMan.GetComponent<TransformComponent>(s.Victim).Coordinates, s.Victim);
            var buffed = Total(entMan, s.Victim, "Heat") - before;
            Assert.That(buffed, Is.EqualTo(plain * 1.5f).Within(plain * 0.15f), "+50 % damage");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DismemberSeversAtSixtyAndSpillsBlood()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var targeting = entMan.GetComponent<TargetingComponent>(s.Captain);
            var damageable = entMan.System<DamageableSystem>();

            // A fresh arm: +20 Slash, stays on.
            targeting.Target = TargetBodyPart.RightArm;
            var slashBefore = PartDamage(entMan, s.Victim, TargetBodyPart.RightArm, "Slash");
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            SabreHeavy(entMan, s);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Assert.That(PartDamage(entMan, s.Victim, TargetBodyPart.RightArm, "Slash") - slashBefore, Is.GreaterThanOrEqualTo(19.9f), "+20 Slash");

            // An arm with 60+ damage is cut off.
            targeting.Target = TargetBodyPart.LeftArm;
            var hit = new DamageSpecifier(pair.Server.ProtoMan.Index<Content.Shared.Damage.Prototypes.DamageTypePrototype>("Blunt"), 62);
            damageable.TryChangeDamage(s.Victim, hit, targetPart: TargetBodyPart.LeftArm, canMiss: false);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            SabreHeavy(entMan, s);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var body = entMan.System<Content.Shared.Body.Systems.SharedBodySystem>();
            Assert.That(body.GetBodyChildren(s.Victim).Any(p => body.GetTargetBodyPart(p.Component) == TargetBodyPart.LeftArm), Is.False, "left arm severed");

            // The chest: 40u of blood on the floor.
            entMan.GetComponent<TargetingComponent>(s.Captain).Target = TargetBodyPart.Chest;
            var before = Blood(entMan, s.Victim);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            SabreHeavy(entMan, s);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Assert.That((before - Blood(entMan, s.Victim)).Float(), Is.GreaterThanOrEqualTo(39.5f), "40u spilled");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GutBurstVersusExecution()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, victimOffset: 1f);
        var entMan = pair.Server.EntMan;
        EntityUid other = default;
        float charge = 0;
        await pair.Server.WaitAssertion(() =>
        {
            other = entMan.Spawn("MobHuman", s.Coords.Offset(new Vector2(0, 3)));
            charge = entMan.System<Content.Shared.Power.EntitySystems.SharedBatterySystem>().GetCharge((s.Pistol, null));
            var boarding = entMan.System<BoardingCombatSystem>();

            // The grab step took someone else: the burst.
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Kick);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Grab, other);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            var comp = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            Assert.That(comp.BurstShotsLeft, Is.EqualTo(2), "the first burst shot fires at once, two to go");
        });
        await pair.RunSeconds(1f);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).BurstShotsLeft, Is.EqualTo(0), "three shots within a second");
            Assert.That(entMan.System<Content.Shared.Power.EntitySystems.SharedBatterySystem>().GetCharge((s.Pistol, null)), Is.GreaterThanOrEqualTo(charge), "no charge spent");

            // The grab step took the victim, the last shot hit it: the execution instead.
            var boarding = entMan.System<BoardingCombatSystem>();
            Assert.That(entMan.System<PullingSystem>().TryStartPull(s.Captain, s.Victim), "grabbed");
            var headBefore = PartDamage(entMan, s.Victim, TargetBodyPart.Head, "Heat");
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Kick);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Grab);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).BurstShotsLeft, Is.EqualTo(0), "no burst");
            Assert.That(PartDamage(entMan, s.Victim, TargetBodyPart.Head, "Heat") - headBefore, Is.GreaterThanOrEqualTo(30f), "the execution shot hits the head");
            Assert.That(entMan.HasComponent<StunnedComponent>(s.Victim), "stunned");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExecutionOnCritPiercesArmor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, victimOffset: 1f);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            entMan.System<Content.Shared.Inventory.InventorySystem>().SpawnItemInSlot(s.Victim, "head", "ClothingHeadHelmetBasic", force: true);
            entMan.System<MobStateSystem>().ChangeMobState(s.Victim, MobState.Critical);
            var headBefore = PartDamage(entMan, s.Victim, TargetBodyPart.Head, "Heat");
            var comp = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            entMan.System<BoardingCombatSystem>().Execute((s.Captain, comp), s.Victim, s.Pistol, new GritBoardingGutPerformedEvent());
            Assert.That(PartDamage(entMan, s.Victim, TargetBodyPart.Head, "Heat") - headBefore, Is.GreaterThanOrEqualTo(99f), "100 through the helmet");
        });
        await pair.CleanReturnAsync();
    }

    // Corvinella - captain-art-bugfix-1

    [Test]
    public async Task SwapResetOnlyForSabreAndPistol()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, weapons: false);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        await pair.Server.WaitAssertion(() =>
        {
            var hands = entMan.System<SharedHandsSystem>();
            var first = entMan.Spawn("Crowbar", s.Coords);
            var second = entMan.Spawn("Crowbar", s.Coords);
            Assert.That(hands.TryPickupAnyHand(s.Captain, first, checkActionBlocker: false, animate: false));
            Assert.That(hands.TryPickupAnyHand(s.Captain, second, checkActionBlocker: false, animate: false));

            var cooldown = entMan.EnsureComponent<CombatAttackCooldownComponent>(s.Captain);
            var held = timing.CurTime + TimeSpan.FromSeconds(5);
            cooldown.NextAttack = held;
            var inactive = hands.GetActiveItem(s.Captain) == first ? second : first;
            var melee = entMan.GetComponent<MeleeWeaponComponent>(inactive);
            melee.NextAttack = TimeSpan.Zero;
            Assert.That(hands.SetActiveHand(s.Captain, HandOf(entMan, s.Captain, inactive)));

            Assert.That(cooldown.NextAttack, Is.EqualTo(held), "a crowbar in the new hand doesn't clear the shared cooldown");
            Assert.That(melee.NextAttack, Is.GreaterThan(timing.CurTime), "a crowbar keeps the swap delay");

            var sabre = entMan.Spawn("CaptainSabre", s.Coords);
            var onSabre = new HandSwapDelayAttemptEvent(s.Captain, sabre);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref onSabre);
            Assert.That(onSabre.Cancelled, "the sabre has no swap delay");
            var onCrowbar = new HandSwapDelayAttemptEvent(s.Captain, first);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref onCrowbar);
            Assert.That(onCrowbar.Cancelled, Is.False, "a crowbar has");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BurstStopsWhenShooterIsStunned()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, victimOffset: 1f);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var other = entMan.Spawn("MobHuman", s.Coords.Offset(new Vector2(0, 3)));
            var boarding = entMan.System<BoardingCombatSystem>();
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Kick);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Step(entMan, s, s.Captain, ComboAttackType.Grab, other);
            boarding.OnPistolHit(s.Captain, s.Pistol, s.Victim);
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).BurstShotsLeft, Is.EqualTo(2));

            entMan.System<CombatWindupSystem>().CombatStunKeepHands(s.Captain, TimeSpan.FromSeconds(3));
        });
        await pair.RunSeconds(0.5f);
        await pair.Server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            Assert.That(entMan.System<SharedHandsSystem>().IsHolding(s.Captain, s.Pistol), "still holds the gun");
            Assert.That(comp.BurstShotsLeft, Is.EqualTo(0), "a stunned shooter's burst stops");
            Assert.That(comp.BurstGun, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WideSwingOverSeveralVictimsIsOneStep()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var other = entMan.Spawn("MobHuman", s.Coords.Offset(new Vector2(0.8f, 0.8f)));
            var combo = entMan.GetComponent<CanPerformComboComponent>(s.Captain);

            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Step(entMan, s, s.Sabre, ComboAttackType.HarmLight);
            Step(entMan, s, s.Sabre, ComboAttackType.HarmLight, other);
            Assert.That(combo.LastAttacks, Is.EqualTo(new[] { ComboAttackType.Sword, ComboAttackType.SwordWide }), "one wide swing, one step");
            Assert.That(combo.CurrentTarget, Is.EqualTo(s.Victim), "the first victim of the swing stays the target");

            SabreHeavy(entMan, s);
            Assert.That(entMan.HasComponent<GritBoardingDisarmedComponent>(s.Victim), "the disarm still lands");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeadVictimGetsNoCombo()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            entMan.System<MobStateSystem>().ChangeMobState(s.Victim, MobState.Dead);
            Step(entMan, s, s.Sabre, ComboAttackType.Harm);
            Step(entMan, s, s.Sabre, ComboAttackType.HarmLight);
            SabreHeavy(entMan, s);
            Assert.That(entMan.HasComponent<GritBoardingDisarmedComponent>(s.Victim), Is.False, "no disarm on a corpse");
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).DisarmFollowupTarget, Is.Null);
            Assert.That(entMan.GetComponent<CanPerformComboComponent>(s.Captain).LastAttacks, Is.Empty, "the series is spent");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GrabOfAnObjectIsNotTheGrabStep()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var crate = entMan.Spawn("CrateGenericSteel", s.Coords.Offset(new Vector2(0, 1)));
            Step(entMan, s, s.Captain, ComboAttackType.Grab);
            Step(entMan, s, s.Captain, ComboAttackType.Grab, crate);
            Assert.That(entMan.GetComponent<GritBoardingCombatComponent>(s.Captain).GrabStepTarget, Is.EqualTo(s.Victim));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SprintKeyEndsAnOldSprintAndNoDashInLocker()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, weapons: false, victimOffset: 5f);
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            // Learned the art while sprinting: releasing the key still ends the sprint.
            var sprinter = entMan.GetComponent<SprinterComponent>(s.Captain);
            sprinter.IsSprinting = true;
            var up = new SprintKeyPressedEvent(false);
            entMan.EventBus.RaiseLocalEvent(s.Captain, ref up);
            Assert.That(up.Handled);
            Assert.That(sprinter.IsSprinting, Is.False, "no endless sprint");

            // In a locker: no dash, no stamina spent.
            var crate = entMan.Spawn("CrateGenericSteel", s.Coords);
            Assert.That(entMan.System<Content.Shared.Storage.EntitySystems.SharedEntityStorageSystem>().Insert(s.Captain, crate));
            var before = entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage;
            var boarder = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            Assert.That(entMan.System<BoardingCombatSystem>().TryDash((s.Captain, boarder)), Is.False, "no dash from a crate");
            Assert.That(entMan.GetComponent<StaminaComponent>(s.Captain).StaminaDamage, Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AssaultBuffIsNotSpentOnAWall()
    {
        await using var pair = await PoolManager.GetServerClient();
        var s = await Setup(pair, victimOffset: 3f);
        var entMan = pair.Server.EntMan;
        var timing = pair.Server.Resolve<IGameTiming>();
        EntityUid wall = default;
        await pair.Server.WaitPost(() =>
        {
            wall = entMan.Spawn("WallSolid", s.Coords.Offset(new Vector2(1.5f, 0)));
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var boarder = entMan.GetComponent<GritBoardingCombatComponent>(s.Captain);
            boarder.AssaultBuffUntil = timing.CurTime + TimeSpan.FromSeconds(3);
            var wallBefore = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;

            var gun = entMan.System<SharedGunSystem>();
            var gunComp = entMan.GetComponent<GunComponent>(s.Pistol);
            gunComp.NextFire = TimeSpan.Zero;
            gun.AttemptShoot(s.Captain, (s.Pistol, gunComp), entMan.GetComponent<TransformComponent>(wall).Coordinates, wall);

            Assert.That(entMan.GetComponent<DamageableComponent>(wall).TotalDamage, Is.GreaterThan(wallBefore), "the shot hit the wall");
            Assert.That(boarder.AssaultBuffUntil, Is.GreaterThan(timing.CurTime), "the buff waits for a hit on someone");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EveryCaptainLockerHasOneBook()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var containers = entMan.System<Robust.Shared.Containers.SharedContainerSystem>();
            foreach (var proto in new[] { "LockerCaptainFilledNoLaser", "LockerCaptainFilled", "LockerCaptainFilledHardsuit" })
            {
                var locker = entMan.Spawn(proto, map.MapCoords);
                var books = containers.GetContainer(locker, "entity_storage").ContainedEntities
                    .Count(e => entMan.GetComponent<MetaDataComponent>(e).EntityPrototype?.ID == "GritBoardingCombatManual");
                Assert.That(books, Is.EqualTo(1), proto);
            }
        });
        await pair.CleanReturnAsync();
    }
}
