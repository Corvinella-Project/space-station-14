// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Systems;
using Content.Grit.Shared.MartialArts.KravMaga;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.Weapons;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>The reworked Krav Maga of the warden: the synchronizer, the counters, the passives, the combos and the abilities.</summary>
[TestFixture]
[TestOf(typeof(KravMagaSystem))]
public sealed class KravMagaTest
{
    private const string Gloves = "ClothingHandsGlovesKravMaga";
    private const string Synchronizer = "GritKravMagaSynchronizerImplant";

    private static async Task<(TestPair Pair, TestMapData Map)> Setup()
    {
        var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -8; x <= 16; x++)
            {
                for (var y = -8; y <= 8; y++)
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
            }

            var gravity = pair.Server.EntMan.EnsureComponent<Content.Shared.Gravity.GravityComponent>(map.Grid);
            pair.Server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);
        return (pair, map);
    }

    private static EntityUid Mob(TestPair pair, TestMapData map, Vector2 offset)
    {
        var entMan = pair.Server.EntMan;
        var uid = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(entMan);
        pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        entMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static async Task<EntityUid> KravFighter(TestPair pair, TestMapData map, bool implant = true)
    {
        var server = pair.Server;
        EntityUid uid = default;
        await server.WaitPost(() =>
        {
            uid = Mob(pair, map, Vector2.Zero);
            server.System<InventorySystem>().SpawnItemInSlot(uid, "gloves", Gloves, silent: true, force: true);
            if (implant)
                server.System<SharedSubdermalImplantSystem>().AddImplant(uid, Synchronizer);
        });
        await pair.RunTicksSync(5);
        return uid;
    }

    private static FixedPoint2 PartBlunt(TestPair pair, EntityUid body, BodyPartType type, BodyPartSymmetry? symmetry = null)
    {
        var entMan = pair.Server.EntMan;
        var total = FixedPoint2.Zero;
        foreach (var (part, _) in entMan.System<SharedBodySystem>().GetBodyChildrenOfType(body, type, symmetry: symmetry))
            total += entMan.GetComponent<DamageableComponent>(part).Damage.DamageDict.GetValueOrDefault("Blunt");
        return total;
    }

    [Test]
    public async Task SynchronizerIsRequired()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;

        var plain = await KravFighter(pair, map, implant: false);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<KravMagaComponent>(plain), "the gloves still grant the old component");
            Assert.That(entMan.HasComponent<KravMagaActiveComponent>(plain), Is.False, "no synchronizer, no Krav Maga");
            Assert.That(server.System<CombatBlockSystem>().HasMartialArt(plain), Is.False);
        });

        await server.WaitPost(() => server.System<SharedSubdermalImplantSystem>().AddImplant(plain, Synchronizer));
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.TryGetComponent<KravMagaActiveComponent>(plain, out var krav));
            Assert.That(server.System<CombatBlockSystem>().HasMartialArt(plain), "blocks and parries weapons like other arts");
            Assert.That(entMan.HasComponent<SteadyOneHandedGunsComponent>(plain));
            var combos = entMan.GetComponent<CanPerformComboComponent>(plain).AllowedCombos.Select(c => c.ID).ToList();
            Assert.That(combos, Does.Contain("GritKravMagaPressureZone").And.Contain("GritKravMagaKneeKick").And.Contain("GritKravMagaPainSeries"));
            Assert.That(krav!.Actions, Has.Count.EqualTo(6));
            Assert.That(krav.GunSet, Is.False);

            server.System<InventorySystem>().TryUnequip(plain, "gloves", force: true);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<KravMagaActiveComponent>(plain), Is.False, "gloves off, art off");
            Assert.That(entMan.HasComponent<SteadyOneHandedGunsComponent>(plain), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WardenGetsTheSynchronizerAndCentcommPainkillers()
    {
        var (pair, _) = await Setup();
        var protos = pair.Server.ProtoMan;
        await pair.Server.WaitAssertion(() =>
        {
            var warden = protos.Index<Content.Shared.Roles.JobPrototype>("Warden");
            Assert.That(warden.Special.OfType<Content.Server.Jobs.AddImplantSpecial>().SelectMany(s => s.Implants).Select(i => i.Id),
                Does.Contain(Synchronizer));
            var ds = protos.Index<Content.Shared.Roles.JobPrototype>("DeathSquad");
            Assert.That(ds.Special.OfType<Content.Server.Jobs.AddImplantSpecial>().SelectMany(s => s.Implants).Select(i => i.Id),
                Does.Contain("PainkillerImplantCentcomm"));
            var ert = protos.Index<Content.Shared.Roles.JobPrototype>("ERTLeader");
            Assert.That(ert.Special.OfType<Content.Server.Jobs.AddImplantSpecial>().SelectMany(s => s.Implants).Select(i => i.Id),
                Does.Contain("PainkillerImplant"));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CounterMasteryStacksAndResets()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var user = await KravFighter(pair, map);
        EntityUid victim = default;
        await server.WaitPost(() => victim = Mob(pair, map, new Vector2(1, 0)));

        void Counter()
        {
            var ev = new CombatCounterLandedEvent(user, victim, CombatCounterKind.Shove);
            entMan.EventBus.RaiseLocalEvent(user, ref ev);
        }

        await server.WaitAssertion(() =>
        {
            Counter();
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Assert.That(krav.LastMasteryPain, Is.EqualTo(10f).Within(0.01f));
            Counter();
            Assert.That(krav.LastMasteryPain, Is.EqualTo(15f).Within(0.01f));
        });

        await pair.RunTicksSync((int) (10 / timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
        {
            Counter();
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Assert.That(krav.LastMasteryPain, Is.EqualTo(22.5f).Within(0.01f), "a counter inside 15 s keeps the chain");
            Assert.That(krav.MasteryStacks, Is.EqualTo(3));
            Assert.That(krav.MasteryExpires - timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(15)).Within(TimeSpan.FromSeconds(0.1)), "the timer is refreshed");
        });

        await pair.RunTicksSync((int) (16 / timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Assert.That(krav.MasteryStacks, Is.EqualTo(0), "15 s without a counter resets the chain");
            Counter();
            Assert.That(krav.LastMasteryPain, Is.EqualTo(10f).Within(0.01f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OwnCounters()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var user = await KravFighter(pair, map);
        var victims = new EntityUid[4];
        await server.WaitPost(() =>
        {
            for (var i = 0; i < victims.Length; i++)
                victims[i] = Mob(pair, map, new Vector2(2 + i * 3, 3));
        });

        await server.WaitAssertion(() =>
        {
            foreach (var kind in new[] { CombatCounterKind.Light, CombatCounterKind.Heavy, CombatCounterKind.Kick })
            {
                var o = new CombatCounterOverrideEvent(user, victims[0], kind);
                entMan.EventBus.RaiseLocalEvent(user, ref o);
                Assert.That(o.Handled, $"{kind} counter is Krav Maga's own");
            }
            var shove = new CombatCounterOverrideEvent(user, victims[0], CombatCounterKind.Shove);
            entMan.EventBus.RaiseLocalEvent(user, ref shove);
            Assert.That(shove.Handled, Is.False, "the shove counter keeps its base knockdown and stun");

            // Kick: down, +5 to each leg.
            var kick = new CombatCounterLandedEvent(user, victims[0], CombatCounterKind.Kick);
            entMan.EventBus.RaiseLocalEvent(user, ref kick);
            // Shove: one more second of stun.
            var sh = new CombatCounterLandedEvent(user, victims[1], CombatCounterKind.Shove);
            entMan.EventBus.RaiseLocalEvent(user, ref sh);
            // Heavy: slowed.
            var heavy = new CombatCounterLandedEvent(user, victims[2], CombatCounterKind.Heavy);
            entMan.EventBus.RaiseLocalEvent(user, ref heavy);
            // Light at the hand that holds something: the item is taken.
            server.System<SharedHandsSystem>().TryPickupAnyHand(victims[3], entMan.SpawnEntity("Crowbar", entMan.GetComponent<TransformComponent>(victims[3]).Coordinates));
            var held = server.System<SharedHandsSystem>().EnumerateHeld(victims[3]).First();
            var left = server.System<CombatWindupSystem>().GetHeldOnSide(victims[3], true) == held;
            entMan.EnsureComponent<TargetingComponent>(user).Target = left ? TargetBodyPart.LeftHand : TargetBodyPart.RightHand;
            var light = new CombatCounterLandedEvent(user, victims[3], CombatCounterKind.Light);
            entMan.EventBus.RaiseLocalEvent(user, ref light);
            Assert.That(server.System<SharedHandsSystem>().IsHolding(user, held), "the light counter takes the item");
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<StandingStateSystem>().IsDown(victims[0]) || entMan.HasComponent<KnockedDownComponent>(victims[0]), "kick counter knocks down");
            Assert.That(PartBlunt(pair, victims[0], BodyPartType.Leg, BodyPartSymmetry.Left), Is.GreaterThanOrEqualTo(FixedPoint2.New(5)));
            Assert.That(PartBlunt(pair, victims[0], BodyPartType.Leg, BodyPartSymmetry.Right), Is.GreaterThanOrEqualTo(FixedPoint2.New(5)));
            Assert.That(server.System<StatusEffectsSystem>().TryGetTime(victims[1], SharedStunSystem.StunId, out var stun));
            Assert.That(stun.EndEffectTime!.Value - server.Timing.CurTime, Is.GreaterThan(TimeSpan.FromSeconds(1.5)), "base second + Krav Maga second");
            Assert.That(server.System<StatusEffectsSystem>().HasStatusEffect(victims[2], "GritKravMagaCounterSlowEffect"));
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Regression: the +20 general pain of «Серия боли» (and the counter pain) used to fade over a flat 60 s, so five
    /// series (+100) dropped about 2 pain per second. Now all of it fades in one pool at the slow rate of the pain left after
    /// healing (12 s per point), so the pain just stays.
    /// </summary>
    [Test]
    public async Task PainSeriesPainDoesNotDropFast()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var user = await KravFighter(pair, map);
        EntityUid victim = default;
        await server.WaitPost(() => victim = Mob(pair, map, new Vector2(1, 0)));

        float General() => entMan.GetComponent<PainComponent>(victim).GeneralPain.Float();

        var start = 0f;
        await server.WaitAssertion(() =>
        {
            entMan.EnsureComponent<TargetingComponent>(user).Target = TargetBodyPart.Chest;
            for (var i = 0; i < 5; i++)
            {
                foreach (var type in new[] { ComboAttackType.Grab, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Harm })
                    entMan.EventBus.RaiseLocalEvent(user, new ComboAttackPerformedEvent(user, victim, user, type));
            }

            start = General();
            Assert.That(start, Is.GreaterThanOrEqualTo(100f), "five series add 5 x 20 general pain");
        });

        var maxDrop = 0f;
        var last = start;
        for (var second = 0; second < 40; second++)
        {
            await pair.RunSeconds(1);
            await server.WaitAssertion(() =>
            {
                var now = General();
                maxDrop = Math.Max(maxDrop, last - now);
                last = now;
            });
        }

        Assert.That(maxDrop, Is.LessThan(0.2f), "the pain drops slowly, not by about 2 per second");
        Assert.That(last, Is.GreaterThan(start - 8f), "40 s later nearly all of the pain is still there");

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PainSeriesRampsAndResets()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var user = await KravFighter(pair, map);
        EntityUid victim = default;
        await server.WaitPost(() => victim = Mob(pair, map, new Vector2(1, 0)));

        void Series()
        {
            foreach (var type in new[] { ComboAttackType.Grab, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Harm })
                entMan.EventBus.RaiseLocalEvent(user, new ComboAttackPerformedEvent(user, victim, user, type));
        }

        await server.WaitAssertion(() =>
        {
            entMan.EnsureComponent<TargetingComponent>(user).Target = TargetBodyPart.Chest;
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(20f).Within(0.01f));
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(25f).Within(0.01f));
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(30f).Within(0.01f));
        });

        // 10 s later: still inside the window, and the timer is restarted by the new series.
        await pair.RunTicksSync((int) (10 / timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(35f).Within(0.01f));
            Assert.That(krav.SeriesExpires - timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(15)).Within(TimeSpan.FromSeconds(0.1)));
        });

        // 10 s again: 20 s since the first one, but only 10 s since the last one.
        await pair.RunTicksSync((int) (10 / timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(40f).Within(0.01f), "no cap, every series inside 15 s adds 5");
        });

        await pair.RunTicksSync((int) (16 / timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Series();
            Assert.That(krav.LastSeriesPain, Is.EqualTo(20f).Within(0.01f), "15 s without a series: back to the base pain");
            Assert.That(new KravMagaPainSeriesPerformedEvent().PainGrowth, Is.EqualTo(5f));
            Assert.That(new KravMagaPainSeriesPerformedEvent().PainGrowthWindow, Is.EqualTo(TimeSpan.FromSeconds(15)));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PainSeriesDamageWeakenedByAttackerPain()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var user = await KravFighter(pair, map);
        EntityUid healthy = default;
        EntityUid hurt = default;
        await server.WaitPost(() =>
        {
            healthy = Mob(pair, map, new Vector2(1, 0));
            hurt = Mob(pair, map, new Vector2(2, 0));
        });

        FixedPoint2 SeriesBlunt(EntityUid victim)
        {
            var before = PartBlunt(pair, victim, BodyPartType.Chest);
            foreach (var type in new[] { ComboAttackType.Grab, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Harm })
                entMan.EventBus.RaiseLocalEvent(user, new ComboAttackPerformedEvent(user, victim, user, type));
            return PartBlunt(pair, victim, BodyPartType.Chest) - before;
        }

        await server.WaitAssertion(() =>
        {
            entMan.EnsureComponent<TargetingComponent>(user).Target = TargetBodyPart.Chest;
            var normal = SeriesBlunt(healthy);
            Assert.That(normal, Is.GreaterThan(FixedPoint2.Zero));

            // The attacker in the pain state 2 (-30%).
            entMan.System<BodyPainSystem>().SetOrganPain(user, 170);
            var states = entMan.System<Content.Server._Grit.Pain.PainStatesSystem>();
            states.Evaluate((user, entMan.GetComponent<PainComponent>(user)));
            Assert.That(states.GetState(user), Is.EqualTo(2));
            var weakened = SeriesBlunt(hurt);
            Assert.That(weakened.Float(), Is.EqualTo(normal.Float() * 0.7f).Within(0.1f), "the combo damage is 30% lower");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CombosAndAbilities()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var user = await KravFighter(pair, map);
        EntityUid victim = default;
        await server.WaitPost(() => victim = Mob(pair, map, new Vector2(1, 0)));

        void Attack(ComboAttackType type)
        {
            var ev = new ComboAttackPerformedEvent(user, victim, user, type);
            entMan.EventBus.RaiseLocalEvent(user, ev);
        }

        await server.WaitAssertion(() =>
        {
            var status = server.System<StatusEffectsSystem>();
            Attack(ComboAttackType.Harm);
            Attack(ComboAttackType.Disarm);
            Attack(ComboAttackType.Disarm);
            Assert.That(entMan.GetComponent<StaminaComponent>(victim).StaminaDamage, Is.GreaterThanOrEqualTo(40f), "«Зона давления»");

            Attack(ComboAttackType.Grab);
            Attack(ComboAttackType.Kick);
            Assert.That(status.TryGetTime(victim, "GritKravMagaKneeSlowEffect", out var first));
            Attack(ComboAttackType.Grab);
            Attack(ComboAttackType.Kick);
            Assert.That(status.TryGetTime(victim, "GritKravMagaKneeSlowEffect", out var second));
            Assert.That(second.EndEffectTime!.Value - first.EndEffectTime!.Value, Is.EqualTo(TimeSpan.FromSeconds(2)).Within(TimeSpan.FromSeconds(0.1)), "«Пинок в колено» stacks its time");

            entMan.EnsureComponent<TargetingComponent>(user).Target = TargetBodyPart.Chest;
            var before = PartBlunt(pair, victim, BodyPartType.Chest);
            Attack(ComboAttackType.Grab); // break any half-made chain
            Attack(ComboAttackType.Harm);
            Attack(ComboAttackType.Grab);
            Attack(ComboAttackType.Harm);
            Assert.That(PartBlunt(pair, victim, BodyPartType.Chest) - before, Is.GreaterThanOrEqualTo(FixedPoint2.New(5)), "«Серия боли»: +5 blunt");
            Assert.That(new KravMagaPainSeriesPerformedEvent().Blunt, Is.EqualTo(5f));

            // Only the last picked ability works.
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            var throat = new KravMagaAbilityActionEvent { Ability = KravMagaAbility.ThroatStrike };
            entMan.EventBus.RaiseLocalEvent(user, throat);
            var eyes = new KravMagaAbilityActionEvent { Ability = KravMagaAbility.EyePoke };
            entMan.EventBus.RaiseLocalEvent(user, eyes);
            Assert.That(krav.Armed, Is.EqualTo(KravMagaAbility.EyePoke));
            Attack(ComboAttackType.HarmLight);
            Assert.That(krav.Armed, Is.EqualTo(KravMagaAbility.None));
            Assert.That(entMan.GetComponent<KravMagaEyePokedComponent>(victim).Stacks, Is.EqualTo(1));
            Assert.That(entMan.HasComponent<KravMagaSilencedComponent>(victim), Is.False);

            entMan.EventBus.RaiseLocalEvent(user, new KravMagaAbilityActionEvent { Ability = KravMagaAbility.ThroatStrike });
            Attack(ComboAttackType.HarmLight);
            Assert.That(entMan.HasComponent<KravMagaSilencedComponent>(victim));
            Assert.That(entMan.HasComponent<Content.Goobstation.Common.MartialArts.KravMagaBlockedBreathingComponent>(victim));
        });

        await pair.RunTicksSync((int) (41 / server.Timing.TickPeriod.TotalSeconds));
        await server.WaitAssertion(() =>
            Assert.That(entMan.HasComponent<KravMagaEyePokedComponent>(victim), Is.False, "eye poke stacks fade after 40 s"));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GunSetDeflectionAndReload()
    {
        var (pair, map) = await Setup();
        var server = pair.Server;
        var entMan = server.EntMan;
        var user = await KravFighter(pair, map);
        EntityUid pistol = default;
        await server.WaitPost(() =>
        {
            pistol = entMan.SpawnEntity("WeaponPistolViper", entMan.GetComponent<TransformComponent>(user).Coordinates);
            server.System<SharedHandsSystem>().TryPickupAnyHand(user, pistol);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Assert.That(krav.GunSet, "a gun in the hands swaps the ability set");
            var actions = server.System<Content.Shared.Actions.SharedActionsSystem>().GetActions(user).Select(a => entMan.GetComponent<MetaDataComponent>(a.Owner).EntityPrototype?.ID).ToList();
            Assert.That(actions, Does.Contain("ActionGritKravMagaAimedShot").And.Not.Contain("ActionGritKravMagaThroatStrike"));
            server.System<SharedHandsSystem>().TryDrop(user, pistol, checkActionBlocker: false);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            var krav = entMan.GetComponent<KravMagaActiveComponent>(user);
            Assert.That(krav.GunSet, Is.False, "no gun, the unarmed set is back");
            var actions = server.System<Content.Shared.Actions.SharedActionsSystem>().GetActions(user).Select(a => entMan.GetComponent<MetaDataComponent>(a.Owner).EntityPrototype?.ID).ToList();
            Assert.That(actions, Does.Contain("ActionGritKravMagaThroatStrike").And.Not.Contain("ActionGritKravMagaAimedShot"));
        });

        await pair.CleanReturnAsync();
    }
}
