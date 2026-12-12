// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Grit.Shared.MartialArts.DragonRage;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Shared.Damage.Events;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.SoftCrit;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Throwing;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Gravity;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Projectiles;
using Content.Shared.Rejuvenate;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Reflect;
using Content.Shared.Actions.Components;
using Content.Goobstation.Shared.GrabIntent;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Standing;
using Content.Goobstation.Shared.Sprinting;
using Content.Goobstation.Shared.MartialArts;
using Content.Shared.Movement.Systems;
using Content.Shared.Damage.Prototypes;
using Robust.Shared.Physics.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Client.GameObjects;
using Content.Shared.Movement.Pulling.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Content.Shared.Maps;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Tag;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Spawners;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>«Драконий раж», stage 1: the command, the body, the stats, the held dodge and the combos.</summary>
[TestFixture]
[TestOf(typeof(DragonRageSystem))]
public sealed class DragonRageTest
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatDodgeSystem Dodge = default!;
        public CombatStructureSystem Structure = default!;
        public DragonRageSystem Rage = default!;
        public SharedTransformSystem Xform = default!;
        public TestMapData Map = default!;
    }

    private static async Task<Ctx> Setup(bool connected = false)
    {
        var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = connected });
        var ctx = new Ctx
        {
            Pair = pair,
            EntMan = pair.Server.EntMan,
            Timing = pair.Server.Timing,
            Melee = pair.Server.System<SharedMeleeWeaponSystem>(),
            Windup = pair.Server.System<CombatWindupSystem>(),
            Dodge = pair.Server.System<CombatDodgeSystem>(),
            Structure = pair.Server.System<CombatStructureSystem>(),
            Rage = pair.Server.System<DragonRageSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();
        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 8; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }

            var gravity = pair.Server.EntMan.EnsureComponent<GravityComponent>(ctx.Map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(ctx.Map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static FixedPoint2 Dmg(Ctx ctx, EntityUid uid, string type)
    {
        return ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict.GetValueOrDefault(type);
    }

    private static FixedPoint2 PartDmg(Ctx ctx, EntityUid body, BodyPartType type, BodyPartSymmetry? symmetry, string damageType)
    {
        var bodySys = ctx.EntMan.System<SharedBodySystem>();
        var total = FixedPoint2.Zero;
        foreach (var (part, _) in bodySys.GetBodyChildrenOfType(body, type, symmetry: symmetry))
        {
            total += ctx.EntMan.GetComponent<DamageableComponent>(part).Damage.DamageDict.GetValueOrDefault(damageType);
        }

        return total;
    }

    private static Dictionary<BodyPartType, FixedPoint2> Caps(Ctx ctx, EntityUid body)
    {
        var caps = new Dictionary<BodyPartType, FixedPoint2>();
        foreach (var (part, comp) in ctx.EntMan.System<SharedBodySystem>().GetBodyChildren(body))
        {
            if (ctx.EntMan.TryGetComponent<WoundableComponent>(part, out var woundable))
                caps[comp.PartType] = woundable.IntegrityCap;
        }

        return caps;
    }

    private static void Grant(Ctx ctx, EntityUid uid)
    {
        ctx.Pair.Server.ConsoleHost.ExecuteCommand($"addcombat dragonrage {ctx.EntMan.GetNetEntity(uid)}");
        Assert.That(ctx.EntMan.HasComponent<DragonRageComponent>(uid), Is.True, "addcombat dragonrage did not grant the art");
    }

    private static void Combo(Ctx ctx, EntityUid user, EntityUid target, params ComboAttackType[] attacks)
    {
        foreach (var attack in attacks)
        {
            ctx.EntMan.EventBus.RaiseLocalEvent(user, new ComboAttackPerformedEvent(user, target, user, attack));
        }
    }

    private static int ActionCount(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.TryGetComponent<ActionsComponent>(uid, out var actions) ? actions.Actions.Count : 0;
    }

    /// <summary>The grab stage cooldown as GrabIntentSystem applies it (times the attack rate multiplier).</summary>
    private static TimeSpan EffectiveGrabCooldown(Ctx ctx, EntityUid uid)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(uid);
        var ev = new GetMeleeAttackRateEvent(uid, melee.AttackRate, 1, uid);
        ctx.EntMan.EventBus.RaiseLocalEvent(uid, ref ev);
        return ctx.EntMan.GetComponent<GrabIntentComponent>(uid).StageChangeCooldown * ev.Multipliers;
    }

    private static FixedPoint2 BloodNormal(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.GetComponent<BloodstreamComponent>(uid).BloodReferenceSolution.Volume;
    }

    private static Solution BloodSolution(Ctx ctx, EntityUid uid)
    {
        var blood = ctx.EntMan.GetComponent<BloodstreamComponent>(uid);
        Assert.That(ctx.EntMan.System<SharedSolutionContainerSystem>().ResolveSolution(uid, blood.BloodSolutionName, ref blood.BloodSolution, out var solution));
        return solution!;
    }

    private static FixedPoint2 BloodLevel(Ctx ctx, EntityUid uid) => BloodSolution(ctx, uid).Volume;

    private static FixedPoint2 BloodCapacity(Ctx ctx, EntityUid uid) => BloodSolution(ctx, uid).MaxVolume;

    private static void Place(Ctx ctx, EntityUid uid, Vector2 offset)
    {
        ctx.Xform.SetCoordinates(uid, ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(uid, Vector2.Zero);
    }

    #region Command, body, stats

    [Test]
    public async Task AddCombatAppliesEverythingAndRmCombatRevertsIt()
    {
        var ctx = await Setup();
        EntityUid boss = default;
        await ctx.Pair.Server.WaitPost(() => boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(5);

        var thresholdsSys = ctx.EntMan.System<MobThresholdSystem>();
        Dictionary<FixedPoint2, MobState> thresholds0 = default!;
        Dictionary<BodyPartType, FixedPoint2> caps0 = default!;
        float stamina0 = 0, structure0 = 0, sprint0 = 0, walk0 = 0, rate0 = 0, windup0 = 0, kickWindup0 = 0;
        FixedPoint2 fist0 = default, kickDamage0 = default;
        TimeSpan kickCooldown0 = default, grab0 = default, power0 = default, powerWindup0 = default;
        FixedPoint2 blood0 = default;
        var actions0 = 0;

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            thresholds0 = new Dictionary<FixedPoint2, MobState>(ctx.EntMan.GetComponent<MobThresholdsComponent>(boss).Thresholds);
            caps0 = Caps(ctx, boss);
            stamina0 = ctx.EntMan.GetComponent<StaminaComponent>(boss).CritThreshold;
            structure0 = ctx.Structure.GetMax(boss);
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss);
            sprint0 = move.CurrentSprintSpeed;
            walk0 = move.CurrentWalkSpeed;
            rate0 = ctx.Melee.GetAttackRate(boss, boss);
            windup0 = ctx.Windup.GetWindupModifier(boss, boss, MeleeWindupKind.Light);
            kickWindup0 = ctx.Windup.GetWindupModifier(boss, boss, MeleeWindupKind.Kick);
            fist0 = ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss).Damage.GetTotal();
            kickDamage0 = ctx.Windup.GetKickDamage(boss, null).GetTotal();
            kickCooldown0 = ctx.EntMan.GetComponent<CombatKickComponent>(boss).Cooldown;
            grab0 = EffectiveGrabCooldown(ctx, boss);
            var windupComp = ctx.EntMan.GetComponent<MeleeWindupComponent>(boss);
            power0 = windupComp.PowerCooldown;
            powerWindup0 = ctx.Windup.GetPowerWindup(boss, boss, windupComp);
            blood0 = BloodNormal(ctx, boss);
            actions0 = ActionCount(ctx, boss);
            Assert.That(thresholds0.ContainsValue(MobState.Critical), "a human should have a crit threshold");

            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var knowledge = ctx.EntMan.GetComponent<MartialArtsKnowledgeComponent>(boss);
            var combo = ctx.EntMan.GetComponent<CanPerformComboComponent>(boss);
            var caps = Caps(ctx, boss);
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss);
            var thresholds = ctx.EntMan.GetComponent<MobThresholdsComponent>(boss).Thresholds;
            Assert.Multiple(() =>
            {
                Assert.That(knowledge.MartialArtsForm, Is.EqualTo(MartialArtsForms.DragonRage));
                Assert.That(combo.AllowedCombos.Select(c => c.ID), Is.EquivalentTo(new[] { "DragonRageRage", "DragonRageFlow", "DragonRageHeadcutter", "DragonRageGrasp" }));
                Assert.That(combo.LastAttacksLimit, Is.EqualTo(8), "combo history x2");
                Assert.That(combo.ResetDelay, Is.EqualTo(TimeSpan.FromSeconds(10)), "combo reset x2");

                Assert.That(thresholds.ContainsValue(MobState.Critical), Is.False, "no crit");
                Assert.That(thresholdsSys.TryGetThresholdForState(boss, MobState.Dead, out var dead) && dead == 400, "death at 400");
                Assert.That(ctx.EntMan.System<SoftCritSystem>().GetSoftCritThreshold(boss), Is.Null, "no soft crit");
                Assert.That(ctx.EntMan.HasComponent<PainImmuneComponent>(boss), "pain can't knock him down");

                foreach (var type in new[] { BodyPartType.Arm, BodyPartType.Hand, BodyPartType.Leg, BodyPartType.Foot })
                    Assert.That(caps[type], Is.EqualTo(FixedPoint2.Max(caps0[type], 300)), $"{type} cap");
                Assert.That(caps[BodyPartType.Groin], Is.EqualTo(FixedPoint2.Max(caps0[BodyPartType.Groin], 400)), "groin cap");
                Assert.That(caps[BodyPartType.Chest], Is.EqualTo(FixedPoint2.Max(caps0[BodyPartType.Chest], 400)), "chest cap");
                Assert.That(caps[BodyPartType.Head], Is.EqualTo(FixedPoint2.Max(caps0[BodyPartType.Head], 400)), "head cap");

                Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(boss).CritThreshold, Is.EqualTo(200f).Within(0.01f), "stamina 200");
                Assert.That(ctx.Structure.GetMax(boss), Is.EqualTo(300f).Within(0.01f), "structure 300");

                Assert.That(move.CurrentSprintSpeed, Is.EqualTo(sprint0).Within(0.01f), "the ordinary run is unchanged (the Goob sprint is faster)");
                Assert.That(ctx.EntMan.HasComponent<IgnoreSlowOnDamageComponent>(boss), "no slowdown from damage");
                Assert.That(ActionCount(ctx, boss) - actions0, Is.EqualTo(7), "the seven skills");
                Assert.That(EffectiveGrabCooldown(ctx, boss), Is.EqualTo(grab0 * 0.5).Within(TimeSpan.FromMilliseconds(5)), "grab cooldown halved");
                Assert.That(move.CurrentWalkSpeed, Is.EqualTo(walk0).Within(0.01f), "walk unchanged");
                Assert.That(ctx.Melee.GetAttackRate(boss, boss), Is.EqualTo(rate0 * 2f).Within(0.001f), "unarmed cooldown -50 %");
                Assert.That(ctx.Windup.GetWindupModifier(boss, boss, MeleeWindupKind.Light), Is.EqualTo(windup0 / 1.5f).Within(0.001f), "unarmed wind-up +50 % speed");
                Assert.That(ctx.Windup.GetWindupModifier(boss, boss, MeleeWindupKind.Kick), Is.EqualTo(kickWindup0 / 1.5f).Within(0.001f), "kick wind-up +50 % speed");
                Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(boss).Cooldown, Is.EqualTo(TimeSpan.FromSeconds(0.5)), "kick cooldown: halved, but never longer than the 0.5 s punch interval");
                var windupComp = ctx.EntMan.GetComponent<MeleeWindupComponent>(boss);
                Assert.That(windupComp.PowerCooldown, Is.EqualTo(power0 * 0.5), "unarmed heavy cooldown -50 %");
                Assert.That(ctx.Windup.GetPowerWindup(boss, boss, windupComp).TotalSeconds, Is.EqualTo(powerWindup0.TotalSeconds / 1.5).Within(0.005), "heavy wind-up +50 % speed");

                Assert.That(blood0, Is.EqualTo(FixedPoint2.New(300)), "a human has 300 blood");
                Assert.That(BloodNormal(ctx, boss), Is.EqualTo(FixedPoint2.New(600)), "his normal blood is 600");
                Assert.That(BloodLevel(ctx, boss).Float(), Is.EqualTo(600f).Within(1f), "topped up to 600");
                Assert.That(BloodCapacity(ctx, boss).Float(), Is.EqualTo(1200f).Within(1f), "room for twice that");

                Assert.That(ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss).Damage.GetTotal().Float(), Is.EqualTo(fist0.Float() * 0.6f).Within(0.02f), "unarmed damage -40 %");
                Assert.That(ctx.Windup.GetKickDamage(boss, null).GetTotal().Float(), Is.EqualTo(kickDamage0.Float() * 0.6f).Within(0.02f), "kick damage -40 %");
            });

            ctx.Pair.Server.ConsoleHost.ExecuteCommand($"rmcombat {ctx.EntMan.GetNetEntity(boss)}");
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss);
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageComponent>(boss), Is.False);
                Assert.That(ctx.EntMan.HasComponent<MartialArtsKnowledgeComponent>(boss), Is.False);
                Assert.That(ctx.EntMan.GetComponent<MobThresholdsComponent>(boss).Thresholds, Is.EquivalentTo(thresholds0), "thresholds back");
                Assert.That(Caps(ctx, boss), Is.EquivalentTo(caps0), "part caps back");
                Assert.That(ctx.EntMan.HasComponent<PainImmuneComponent>(boss), Is.False, "pain back");
                Assert.That(ctx.EntMan.HasComponent<IgnoreSlowOnDamageComponent>(boss), Is.False, "damage slowdown back");
                Assert.That(ActionCount(ctx, boss), Is.EqualTo(actions0), "skills gone");
                Assert.That(EffectiveGrabCooldown(ctx, boss), Is.EqualTo(grab0).Within(TimeSpan.FromMilliseconds(5)), "grab cooldown back");
                Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(boss).CritThreshold, Is.EqualTo(stamina0).Within(0.01f));
                Assert.That(ctx.Structure.GetMax(boss), Is.EqualTo(structure0).Within(0.01f));
                Assert.That(move.CurrentSprintSpeed, Is.EqualTo(sprint0).Within(0.01f));
                Assert.That(ctx.Melee.GetAttackRate(boss, boss), Is.EqualTo(rate0).Within(0.001f));
                Assert.That(ctx.Windup.GetWindupModifier(boss, boss, MeleeWindupKind.Light), Is.EqualTo(windup0).Within(0.001f));
                Assert.That(ctx.EntMan.GetComponent<CombatKickComponent>(boss).Cooldown, Is.EqualTo(kickCooldown0));
                Assert.That(ctx.EntMan.GetComponent<MeleeWindupComponent>(boss).PowerCooldown, Is.EqualTo(power0), "heavy cooldown back");
                Assert.That(BloodNormal(ctx, boss), Is.EqualTo(blood0), "blood back to 300");
                Assert.That(BloodLevel(ctx, boss).Float(), Is.EqualTo(300f).Within(1f), "the same level in per cent");
                Assert.That(BloodCapacity(ctx, boss).Float(), Is.EqualTo(600f).Within(1f));
                Assert.That(ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss).Damage.GetTotal(), Is.EqualTo(fist0));
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoCritOnlyDeathAt400()
    {
        var ctx = await Setup();
        EntityUid boss = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        var damageable = ctx.EntMan.System<DamageableSystem>();
        var mobState = ctx.EntMan.System<MobStateSystem>();
        var thresholds = ctx.EntMan.System<MobThresholdSystem>();

        // Far past a human's crit (150) and death (200), split so neither part comes off and nothing gibs.
        await ctx.Pair.Server.WaitPost(() =>
        {
            var blunt = new DamageSpecifier();
            blunt.DamageDict.Add("Blunt", 190);
            damageable.TryChangeDamage(boss, blunt, ignoreResistances: true, targetPart: TargetBodyPart.Head, canMiss: false);
            damageable.TryChangeDamage(boss, blunt, ignoreResistances: true, targetPart: TargetBodyPart.Chest, canMiss: false);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var vital = thresholds.CheckVitalDamage(boss, ctx.EntMan.GetComponent<DamageableComponent>(boss));
            Assert.Multiple(() =>
            {
                Assert.That(vital.Float(), Is.EqualTo(380f).Within(1f));
                Assert.That(mobState.IsAlive(boss), Is.True, $"at {vital} he should still stand (state {ctx.EntMan.GetComponent<MobStateComponent>(boss).CurrentState})");
                Assert.That(ctx.EntMan.HasComponent<SoftCritStateComponent>(boss), Is.False, "no soft crit");
            });

            var more = new DamageSpecifier();
            more.DamageDict.Add("Blunt", 25);
            damageable.TryChangeDamage(boss, more, ignoreResistances: true, targetPart: TargetBodyPart.Head, canMiss: false);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(mobState.IsDead(boss), Is.True, "dead past 400"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task StaminaDamageFromOthersIsHalved()
    {
        var ctx = await Setup();
        EntityUid boss = default, other = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            other = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        var stamina = ctx.EntMan.System<SharedStaminaSystem>();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var comp = ctx.EntMan.GetComponent<StaminaComponent>(boss);
            stamina.TakeStaminaDamage(boss, 40f, source: other, visual: false);
            Assert.That(comp.StaminaDamage, Is.EqualTo(20f).Within(0.5f), "a hit for 40 stamina takes 20");

            var before = comp.StaminaDamage;
            stamina.TakeStaminaDamage(boss, 8f, visual: false);
            Assert.That(comp.StaminaDamage - before, Is.EqualTo(8f).Within(0.5f), "own costs are not halved");

            var probe = new BeforeStaminaDamageEvent(1f);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref probe);
            Assert.That(probe.Value, Is.EqualTo(0.5f).Within(0.001f), "melee / projectile probe is halved");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

    #region Held dodge

    [Test]
    public async Task HeldDodgeNegatesShotsAndBlinksToAFreeTile()
    {
        var ctx = await Setup();
        EntityUid boss = default, bullet = default;
        var walls = new List<EntityUid>();
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
            // Walls on every side but the north-east diagonal; its two neighbours are walls too, so it can't be used.
            // The only way out is south (0, -1).
            foreach (var (x, y) in new[] { (-1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1), (1, 0), (1, -1) })
                walls.Add(ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(x + 0.5f, y + 0.5f))));
            bullet = ctx.EntMan.SpawnEntity("BulletPistol", ctx.Map.GridCoords.Offset(new Vector2(4.5f, 4.5f)));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        // Not held: the shot lands.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev);
            Assert.That(ev.Cancelled, Is.False, "without a dodge the shot hits");

            Assert.That(ctx.Dodge.TryDodge(boss), Is.True);
        });

        // Long after the melee window, still held.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));
        Vector2 start = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Dodge.IsDodging(boss), Is.False, "the melee window is over");
            Assert.That(ctx.Dodge.IsDodgeHeld(boss), Is.True);
            start = ctx.Xform.GetWorldPosition(boss);

            var ev = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev);
            Assert.That(ev.Cancelled, Is.True, "a held dodge negates the shot");
            var moved = ctx.Xform.GetWorldPosition(boss) - start;
            Assert.That(moved.X, Is.EqualTo(0f).Within(0.05f), $"blinked to {moved}, only south is free");
            Assert.That(moved.Y, Is.EqualTo(-1f).Within(0.05f), $"blinked to {moved}, only south is free");
        });

        // A hitscan: "reflected" straight on, and another blink (back north or onwards).
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var before = ctx.Xform.GetWorldPosition(boss);
            var ev = new HitScanReflectAttemptEvent(null, bullet, ReflectType.Energy, new Vector2(0f, -1f), false, null);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev);
            Assert.Multiple(() =>
            {
                Assert.That(ev.Reflected, Is.True, "a held dodge lets the beam pass");
                Assert.That(ev.Direction, Is.EqualTo(new Vector2(0f, -1f)), "the beam goes on unchanged");
                Assert.That((ctx.Xform.GetWorldPosition(boss) - before).Length(), Is.GreaterThan(0.9f), "blinked again");
            });

            ctx.Dodge.ReleaseDodge(boss);
            var ev2 = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev2);
            Assert.That(ev2.Cancelled, Is.False, "released: the shot hits again");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeldDodgeStillLetsMeleeThroughAfterTheWindow()
    {
        var ctx = await Setup();
        EntityUid boss = default, attacker = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            attacker = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Dodge.TryDodge(boss), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));

        FixedPoint2 before = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Dodge.IsDodgeHeld(boss), Is.True);
            before = ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage;
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            Assert.That(ctx.Melee.AttemptLightAttack(attacker, attacker, melee, boss), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage, Is.GreaterThan(before), "melee lands while the dodge is only held"));

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

    #region Counter, combos

    [Test]
    public async Task CounterAttackStunsTheTarget()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitPost(() =>
        {
            var counter = ctx.EntMan.EnsureComponent<CombatCounterComponent>(boss);
            counter.Bonus = 0.5f;
            counter.Expires = ctx.Timing.CurTime + TimeSpan.FromSeconds(3);
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(boss);
            Assert.That(ctx.Melee.AttemptLightAttack(boss, boss, melee, victim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(victim), Is.True, "a counter punch stuns for 1 s"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task RageComboHitsArmsAndChest()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm);
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Has.Count.EqualTo(4));
            Combo(ctx, boss, victim, ComboAttackType.Harm);
            Assert.Multiple(() =>
            {
                Assert.That(PartDmg(ctx, victim, BodyPartType.Arm, BodyPartSymmetry.Left, "Blunt").Float(), Is.EqualTo(20f).Within(0.5f));
                Assert.That(PartDmg(ctx, victim, BodyPartType.Arm, BodyPartSymmetry.Right, "Blunt").Float(), Is.EqualTo(20f).Within(0.5f));
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Blunt").Float(), Is.EqualTo(20f).Within(0.5f));
                Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Is.Empty, "the history starts over");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ComboDamageAndHisFistsIgnoreArmor()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, control = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            control = SpawnMob(ctx, new Vector2(-1.5f, 0.5f));
            var inventory = ctx.EntMan.System<InventorySystem>();
            foreach (var mob in new[] { victim, control })
            {
                var vest = ctx.EntMan.SpawnEntity("ClothingOuterArmorBasic", ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
                Assert.That(inventory.TryEquip(mob, vest, "outerClothing", silent: true, force: true), "vest on");
            }
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // The vest works: 10 blunt to an armoured chest is cut to 5.5.
            var blunt = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index<DamageTypePrototype>("Blunt"), 10);
            ctx.EntMan.System<DamageableSystem>().TryChangeDamage(control, blunt, targetPart: TargetBodyPart.Chest, canMiss: false);
            Assert.That(PartDmg(ctx, control, BodyPartType.Chest, null, "Blunt").Float(), Is.LessThan(7f), "the vest stops some");

            // «Драконий раж»: its 10 to the chest go straight through the vest.
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Harm);
            Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Blunt").Float(), Is.EqualTo(20f).Within(0.5f), "the combo ignores armour");

            // His fists: the melee damage is made armour-piercing; someone else's isn't.
            var fist = ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss).Damage;
            var ev = new CombatMeleeDamageEvent(boss, victim, boss, new DamageSpecifier(fist), false, 1f);
            ctx.EntMan.EventBus.RaiseEvent(EventSource.Local, ref ev);
            var other = new CombatMeleeDamageEvent(control, victim, control, new DamageSpecifier(fist), false, 1f);
            ctx.EntMan.EventBus.RaiseEvent(EventSource.Local, ref other);
            Assert.Multiple(() =>
            {
                Assert.That(ev.Damage.ArmorPenetration, Is.EqualTo(1f), "full armour penetration");
                Assert.That(ev.Damage.GetTotal(), Is.EqualTo(fist.GetTotal()), "same damage");
                Assert.That(other.Damage.ArmorPenetration, Is.EqualTo(0f), "an ordinary fist doesn't pierce");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChaoticFlowHitsGroinAndPushesFourTiles()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var start = ctx.Xform.GetWorldPosition(victim);
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Disarm, ComboAttackType.Kick);
            Assert.Multiple(() =>
            {
                Assert.That(PartDmg(ctx, victim, BodyPartType.Groin, null, "Blunt").Float(), Is.EqualTo(30f).Within(0.5f), "30 blunt to the groin");
                Assert.That(ctx.Xform.GetWorldPosition(victim).X - start.X, Is.LessThan(0.5f), "not a teleport: the flight takes time");
                Assert.That(ctx.Rage.IsFlying(victim), "flying");
            });
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var x = ctx.Xform.GetWorldPosition(victim).X - 1.5f;
            Assert.That(x, Is.InRange(0.5f, 3.9f), "half-way through the flight");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Xform.GetWorldPosition(victim).X - 1.5f, Is.EqualTo(4f).Within(0.3f), "pushed 4 tiles");
            Assert.That(ctx.Rage.IsFlying(victim), Is.False, "landed");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeadcutterKicksGoToTheHeadAndTheFinisherLaunches()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        Assert.Multiple(() =>
        {
            Assert.That(DragonRageSystem.IsHeadcutterInProgress(new List<ComboAttackType> { ComboAttackType.Kick, ComboAttackType.Kick }), Is.False);
            Assert.That(DragonRageSystem.IsHeadcutterInProgress(new List<ComboAttackType> { ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm }), Is.True);
            Assert.That(DragonRageSystem.IsHeadcutterInProgress(new List<ComboAttackType> { ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick }), Is.True);
            Assert.That(DragonRageSystem.IsHeadcutterInProgress(new List<ComboAttackType> { ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Kick }), Is.False);
            Assert.That(DragonRageSystem.IsHeadcutterInProgress(new List<ComboAttackType> { ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Harm }), Is.False);
        });

        // A real kick after kick, kick, harm goes into the head (and is recorded as a kick).
        await ctx.Pair.Server.WaitPost(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm);
            Assert.That(ctx.Windup.TryStartKick(boss, ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates, victim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Blunt"), Is.GreaterThan(FixedPoint2.Zero), "the 4th kick goes into the head");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Blunt"), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks.Last(), Is.EqualTo(ComboAttackType.Kick));
        });

        // The finisher.
        Vector2 start = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Place(ctx, victim, new Vector2(1.5f, 0.5f));
            start = ctx.Xform.GetWorldPosition(victim);
            var slash0 = PartDmg(ctx, victim, BodyPartType.Head, null, "Slash");
            Combo(ctx, boss, victim, ComboAttackType.Kick, ComboAttackType.Kick);
            Assert.Multiple(() =>
            {
                Assert.That((PartDmg(ctx, victim, BodyPartType.Head, null, "Slash") - slash0).Float(), Is.EqualTo(40f).Within(0.5f), "40 slash to the head");
                Assert.That(ctx.EntMan.HasComponent<DragonRageSpinComponent>(victim), Is.True, "spins");
                Assert.That(ctx.Rage.IsFlying(victim), "a visible flight, not a teleport");
                Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim), "falls");
            });
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Xform.GetWorldPosition(victim).X - start.X, Is.GreaterThan(2f), "launched about 3 tiles");
            Assert.That(ctx.EntMan.HasComponent<DragonRageSpinComponent>(victim), Is.False, "stops spinning");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ComboHistoryResetsAfterTenSeconds()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
            Combo(ctx, boss, victim, ComboAttackType.Harm);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 7));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Has.Count.EqualTo(1), "still there after 7 s"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 4));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Is.Empty, "gone after 10 s"));

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

    #region Stage 2: sprint, damage slowdown, held dodge, heavy, parry

    [Test]
    public async Task TheGoobSprintIsFasterNotTheRun()
    {
        var ctx = await Setup();
        EntityUid boss = default;
        await ctx.Pair.Server.WaitPost(() => boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(2);

        float run0 = 0, sprint0 = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss);
            run0 = move.CurrentSprintSpeed;
            SetSprinting(ctx, boss, true);
            sprint0 = move.CurrentSprintSpeed;
            SetSprinting(ctx, boss, false);
            Assert.That(sprint0, Is.GreaterThan(run0), "the Goob sprint is faster than the run");

            Grant(ctx, boss);
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(run0).Within(0.01f), "the run is unchanged");
            SetSprinting(ctx, boss, true);
            Assert.That(move.CurrentSprintSpeed, Is.EqualTo(sprint0 * 1.5f).Within(0.01f), "the Goob sprint +50 %");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    private static void SetSprinting(Ctx ctx, EntityUid uid, bool sprinting)
    {
        ctx.EntMan.GetComponent<SprinterComponent>(uid).IsSprinting = sprinting;
        ctx.EntMan.System<MovementSpeedModifierSystem>().RefreshMovementSpeedModifiers(uid);
    }

    [Test]
    public async Task DamageDoesNotSlowHimAndRmCombatPutsItBack()
    {
        var ctx = await Setup();
        EntityUid boss = default, other = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            other = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float walk0 = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            walk0 = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss).CurrentWalkSpeed;
            Grant(ctx, boss);
            var damageSys = ctx.EntMan.System<DamageableSystem>();
            var blunt = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index<DamageTypePrototype>("Asphyxiation"), 90);
            damageSys.TryChangeDamage(boss, blunt, true);
            damageSys.TryChangeDamage(other, blunt, true);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var bossMove = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss);
            var otherMove = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(other);
            Assert.Multiple(() =>
            {
                Assert.That(otherMove.CurrentWalkSpeed, Is.LessThan(walk0 - 0.01f), "an ordinary body is slowed by 90 damage");
                Assert.That(bossMove.CurrentWalkSpeed, Is.EqualTo(walk0).Within(0.01f), "he is not");
            });

            ctx.Pair.Server.ConsoleHost.ExecuteCommand($"rmcombat {ctx.EntMan.GetNetEntity(boss)}");
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss).CurrentWalkSpeed, Is.LessThan(walk0 - 0.01f),
                "without the art damage slows him again"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeldDodgeBlinksAtOnceEvenOnCooldownOrIntoStaminaCrit()
    {
        var ctx = await Setup();
        EntityUid boss = default, bullet = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
            bullet = ctx.EntMan.SpawnEntity("BulletPistol", ctx.Map.GridCoords.Offset(new Vector2(6.5f, 6.5f)));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // He looks north: so does his silhouette.
            ctx.Xform.SetWorldRotation(boss, Angle.Zero);
            // Right at the start of the dodge (inside the melee window) a shot already blinks him away.
            Assert.That(ctx.Dodge.TryDodge(boss), Is.True);
            var stamina = ctx.EntMan.GetComponent<StaminaComponent>(boss);
            var stamina0 = stamina.StaminaDamage;
            var start = ctx.Xform.GetWorldPosition(boss);
            var ev = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev);
            Assert.Multiple(() =>
            {
                Assert.That(ev.Cancelled, "blinked at once");
                Assert.That((ctx.Xform.GetWorldPosition(boss) - start).Length(), Is.GreaterThan(0.9f));
                Assert.That(stamina.StaminaDamage - stamina0, Is.EqualTo(4f).Within(0.01f), "4 stamina per shot");
            });

            var silhouettes = ctx.EntMan.EntityQuery<DragonRageSilhouetteComponent>().Where(x => x.Source == boss).ToList();
            Assert.That(silhouettes, Is.Not.Empty, "his electric silhouette stays where he stood");
            foreach (var silhouette in silhouettes)
            {
                Assert.That(ctx.Xform.GetWorldRotation(silhouette.Owner).Theta, Is.EqualTo(Angle.Zero.Theta).Within(0.01),
                    "the silhouette faces where he faced");
            }

            // Released, then pressed again while the dodge is on cooldown: the hold still counts.
            ctx.Dodge.ReleaseDodge(boss);
            Assert.That(ctx.Dodge.TryDodge(boss), Is.False, "the dodge is on cooldown");
            ctx.Dodge.Hold(boss);
            var ev2 = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev2);
            Assert.That(ev2.Cancelled, "held on cooldown: still blinks");

            // Out of stamina: he still blinks, pays the 4 and falls into stamina crit.
            var staminaSys = ctx.EntMan.System<SharedStaminaSystem>();
            stamina = ctx.EntMan.GetComponent<StaminaComponent>(boss);
            staminaSys.TakeStaminaDamage(boss, stamina.CritThreshold - stamina.StaminaDamage - 2f, visual: false, immediate: true);
            Assert.That(stamina.Critical, Is.False);
            var before = ctx.Xform.GetWorldPosition(boss);
            var ev3 = new ProjectileReflectAttemptEvent(bullet, ctx.EntMan.GetComponent<ProjectileComponent>(bullet), false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev3);
            Assert.Multiple(() =>
            {
                Assert.That(ev3.Cancelled, "blinks even without the stamina");
                Assert.That((ctx.Xform.GetWorldPosition(boss) - before).Length(), Is.GreaterThan(0.9f), "moved");
                Assert.That(stamina.Critical, "and falls into stamina crit");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeavyAttackIsRecordedAsHeavyAndCountsAsHarm()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitPost(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm);
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(boss);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(boss);
            Assert.That(ctx.Windup.TryStartPowerAttack(boss, ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates, victim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                // The heavy finished «Драконий раж» (harm, harm, disarm, harm, HEAVY): the history started over.
                Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Is.Empty);
                Assert.That(PartDmg(ctx, victim, BodyPartType.Arm, BodyPartSymmetry.Left, "Blunt").Float(), Is.EqualTo(20f).Within(0.5f));
                // Its cooldown (1 s instead of 2, counted from the end) is already over 1.5 s after it started.
                Assert.That(ctx.Windup.GetNextPowerAttack(boss), Is.GreaterThan(TimeSpan.Zero), "the heavy cooldown ran");
                Assert.That(ctx.Windup.GetNextPowerAttack(boss), Is.LessThanOrEqualTo(ctx.Timing.CurTime + TimeSpan.FromSeconds(0.3)), "1 s heavy cooldown");
            });

            Combo(ctx, boss, victim, ComboAttackType.Kick);
            var record = new ComboRecordAttackEvent(boss, victim, ComboAttackType.Harm);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref record, true);
            Assert.That(record.Type, Is.EqualTo(ComboAttackType.Harm), "an ordinary punch stays a harm");
            Assert.That(ComboStepComparer.Matches(ComboAttackType.Heavy, ComboAttackType.Harm));
            Assert.That(ComboStepComparer.Matches(ComboAttackType.Harm, ComboAttackType.Heavy), Is.False);
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task MartialArtParriesAWeaponButNotAnEnergyBlade()
    {
        var ctx = await Setup();
        EntityUid boss = default, attacker = default, knife = default, dagger = default;
        var block = ctx.Pair.Server.System<CombatBlockSystem>();
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            attacker = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
            knife = ctx.EntMan.SpawnEntity("CombatKnife", ctx.Map.GridCoords);
            dagger = ctx.EntMan.SpawnEntity("EnergyDagger", ctx.Map.GridCoords);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(block.IsOutmatched(boss, attacker, knife), Is.False, "bare hands with an art parry a knife");
                Assert.That(block.IsBareHanded(boss));
            });
            ctx.EntMan.System<Content.Shared.Item.ItemToggle.ItemToggleSystem>().TryActivate(dagger, predicted: false);
            Assert.That(block.PiercesGuard(boss, attacker, dagger), "an active energy blade still cuts through");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

    #region Stage 2: skills

    [Test]
    public async Task LightningDashGoesFiveTilesAndShocksEveryoneWithinTwoTiles()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, guard = default, side = default, far = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(-4.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(-2.5f, 0.5f));
            guard = SpawnMob(ctx, new Vector2(-1.5f, 0.6f));
            side = SpawnMob(ctx, new Vector2(-3.5f, 2.3f));
            far = SpawnMob(ctx, new Vector2(-3.5f, -3.2f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        FixedPoint2 guardArms0 = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // The guard faces him (west) with the block up.
            ctx.Xform.SetWorldRotation(guard, (ctx.Xform.GetWorldPosition(boss) - ctx.Xform.GetWorldPosition(guard)).ToWorldAngle());
            var blockSys = ctx.Pair.Server.System<CombatBlockSystem>();
            Assert.That(blockSys.TryStartBlock(guard), Is.True);
            guardArms0 = PartDmg(ctx, guard, BodyPartType.Arm, null, "Shock");

            var ev = new DragonRageDashActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(7.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "dashed");
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.Xform.GetWorldPosition(boss).X, Is.EqualTo(0.5f).Within(0.3f), "5 tiles");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(20f).Within(0.5f), "20 shock to the chest");
                Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(victim), "stunned");
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockedComponent>(victim), "crackling");
                Assert.That(ctx.EntMan.HasComponent<Content.Shared.Jittering.JitteringComponent>(victim), "shaking");
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockedComponent>(side), "1.8 tiles beside the path: hit too");
                Assert.That(PartDmg(ctx, side, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(20f).Within(0.5f), "the same shock");
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockedComponent>(far), Is.False, "3.7 tiles away: missed");

                Assert.That(ctx.EntMan.GetComponent<CombatBlockComponent>(guard).Blocking, Is.False, "the guard is knocked down");
                Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(guard), "a short stun");
                Assert.That((PartDmg(ctx, guard, BodyPartType.Arm, null, "Shock") - guardArms0).Float(), Is.EqualTo(20f).Within(0.5f), "10 shock to each arm");
                Assert.That(PartDmg(ctx, guard, BodyPartType.Chest, null, "Shock"), Is.EqualTo(FixedPoint2.Zero), "the chest is spared");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task OverloadHidesHimShocksEveryPartAndFlingsEveryoneOut()
    {
        var ctx = await Setup();
        EntityUid boss = default, a = default, b = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            a = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            b = SpawnMob(ctx, new Vector2(0.5f, -1.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageOverloadActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            Assert.That(ctx.EntMan.HasComponent<DragonRageOverloadComponent>(boss));
            Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(boss).CanCollide, Is.False, "intangible");

            var before = ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage;
            var hit = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index<DamageTypePrototype>("Blunt"), 20);
            ctx.EntMan.System<DamageableSystem>().TryChangeDamage(boss, hit);
            Assert.That(ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage, Is.EqualTo(before), "can't be hurt");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.2));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var victim in new[] { a, b })
                {
                    foreach (var (part, _) in ctx.EntMan.System<SharedBodySystem>().GetBodyChildren(victim))
                    {
                        Assert.That(ctx.EntMan.GetComponent<DamageableComponent>(part).Damage.DamageDict.GetValueOrDefault("Shock").Float(),
                            Is.GreaterThanOrEqualTo(3.9f), "every part shocked (4 per tick)");
                    }
                    Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim), "fallen");
                }
            });
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 3.6));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageOverloadComponent>(boss), Is.False, "over after 4 s");
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(boss).CanCollide, "back");
                Assert.That((ctx.Xform.GetWorldPosition(boss) - new Vector2(0.5f, 0.5f)).Length(), Is.LessThan(0.1f), "reappears at the centre");
                foreach (var victim in new[] { a, b })
                {
                    Assert.That((ctx.Xform.GetWorldPosition(victim) - new Vector2(0.5f, 0.5f)).Length(), Is.GreaterThan(2.9f), "flung outward");
                    Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(16f).Within(0.5f), "4 per second for 4 s");
                }
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightningSpeedNearlyStopsEverythingElse()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(5.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float walk0 = 0, bossWalk0 = 0, rate0 = 0, windup0 = 0, doAfter0 = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            walk0 = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(victim).CurrentWalkSpeed;
            bossWalk0 = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss).CurrentWalkSpeed;
            rate0 = ctx.Melee.GetAttackRate(victim, victim);
            windup0 = ctx.Windup.GetWindupModifier(victim, victim, MeleeWindupKind.Light);
            var doAfter0Ev = new Content.Shared._Shitmed.DoAfter.GetDoAfterDelayMultiplierEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(victim, doAfter0Ev);
            doAfter0 = doAfter0Ev.Multiplier;
            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        EntityUid bullet = default, thrown = default;
        TimeSpan? land0 = null;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(victim).CurrentWalkSpeed, Is.EqualTo(walk0 * 0.04f).Within(0.01f), "moves 25x slower");
                Assert.That(ctx.Melee.GetAttackRate(victim, victim), Is.EqualTo(rate0 * 0.04f).Within(0.001f), "attacks 25x slower");
                Assert.That(ctx.Windup.GetWindupModifier(victim, victim, MeleeWindupKind.Light), Is.EqualTo(windup0 * 25f).Within(0.01f), "winds up 25x slower");
                var doAfter = new Content.Shared._Shitmed.DoAfter.GetDoAfterDelayMultiplierEvent();
                ctx.EntMan.EventBus.RaiseLocalEvent(victim, doAfter);
                Assert.That(doAfter.Multiplier, Is.EqualTo(doAfter0 * 25f).Within(0.01f), "do-afters 25x slower");
                Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(boss).CurrentWalkSpeed, Is.EqualTo(bossWalk0).Within(0.01f), "he is not slowed");
            });

            bullet = ctx.EntMan.SpawnEntity("BulletPistol", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 3.5f)));
            ctx.EntMan.GetComponent<ProjectileComponent>(bullet).Shooter = victim;
            ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(bullet, new Vector2(10f, 0f));

            // Someone thrown in the field (e.g. out of a hard grab): his flight is slowed too.
            thrown = SpawnMob(ctx, new Vector2(-3.5f, 0.5f));
            ctx.EntMan.System<ThrowingSystem>().TryThrow(thrown, new Vector2(-4f, 0f), 8f, victim, 0f, doSpin: false);
            Assert.That(ctx.EntMan.TryGetComponent<ThrownItemComponent>(thrown, out var flying), "thrown");
            land0 = flying!.LandTime;
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(bullet), "the shot is slowed");
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(bullet).LinearVelocity.Length(), Is.EqualTo(0.4f).Within(0.1f), "to a 25th");

                Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(thrown), "the thrown one is slowed");
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(thrown).LinearVelocity.Length(), Is.LessThan(1f), "he barely flies");
                Assert.That(ctx.EntMan.TryGetComponent<ThrownItemComponent>(thrown, out var flying) && flying.LandTime > land0 + TimeSpan.FromSeconds(1),
                    "and lands much later");
            });
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 10.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageLightningSpeedComponent>(boss), Is.False, "over after 10 s");
                Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(victim), Is.False);
                Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(victim).CurrentWalkSpeed, Is.EqualTo(walk0).Within(0.01f), "speed back");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ARealKickSeriesKeepsUpWithPunchTempo()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, plain = default, plainVictim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            plain = SpawnMob(ctx, new Vector2(0.5f, -3.5f));
            plainVictim = SpawnMob(ctx, new Vector2(1.5f, -3.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        // Kick, kick, harm, kick, kick, kick: the real TryStartKick path, one kick every 0.52 s (a punch tempo).
        var attackTime = TimeSpan.FromSeconds(0.52);
        for (var i = 0; i < 6; i++)
        {
            var step = i;
            await ctx.Pair.Server.WaitPost(() =>
            {
                ctx.Xform.SetCoordinates(victim, ctx.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
                ctx.EntMan.System<SharedPhysicsSystem>().SetLinearVelocity(victim, Vector2.Zero);
                if (step == 2)
                {
                    ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(boss);
                    Assert.That(ctx.Melee.TryGetWeapon(boss, out var weaponUid, out var melee), Is.True);
                    Assert.That(ctx.Melee.AttemptLightAttack(boss, weaponUid, melee!, victim), Is.True, "punch step");
                    return;
                }

                var coords = ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates;
                Assert.That(ctx.Windup.TryStartKick(boss, coords, victim), Is.True, $"kick step {step} could not start");
            });
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, attackTime.TotalSeconds));
        }

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // All six steps were recorded: the «Головоруб» finisher fired (and cleared the history).
            Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Slash").Float(), Is.EqualTo(40f).Within(0.5f),
                "no step was dropped on the way: kick, kick, harm, kick, kick, kick finished the combo");
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks, Is.Empty);
        });

        // Without the art a second kick 0.52 s after the first is still on cooldown (1.5 s): control.
        await ctx.Pair.Server.WaitPost(() =>
        {
            var coords = ctx.EntMan.GetComponent<TransformComponent>(plainVictim).Coordinates;
            Assert.That(ctx.Windup.TryStartKick(plain, coords, plainVictim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, attackTime.TotalSeconds));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var coords = ctx.EntMan.GetComponent<TransformComponent>(plainVictim).Coordinates;
            Assert.That(ctx.Windup.CanKick(plain, plainVictim), Is.False, "an ordinary mob: 1.5 s");
            Assert.That(ctx.Windup.CanKick(boss, victim), Is.True, "he can kick again already");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task AHitOnAnotherTargetDoesNotClearTheSeriesAndCounts()
    {
        var ctx = await Setup();
        EntityUid boss = default, a = default, b = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            a = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            b = SpawnMob(ctx, new Vector2(-1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, a, ComboAttackType.Harm, ComboAttackType.Kick);
            Combo(ctx, boss, b, ComboAttackType.Kick);
            Assert.That(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).LastAttacks,
                Is.EqualTo(new[] { ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick }), "the series goes on over another target");

            // The series started on one target finishes on another.
            Combo(ctx, boss, b, ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Kick);
            Assert.That(PartDmg(ctx, b, BodyPartType.Head, null, "Slash").Float(), Is.EqualTo(40f).Within(0.5f),
                "the headcutter finisher (kick, kick, harm, kick, kick, kick over two targets) landed");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task TheClientSeesTheSameComboLimitAndResetDelay()
    {
        var ctx = await Setup(connected: true);
        EntityUid boss = default;
        EntityUid? oldBody = null;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
            // The client has to see him (PVS): he is the player's body.
            var session = ctx.Pair.Server.PlayerMan.Sessions.Single();
            oldBody = session.AttachedEntity;
            ctx.Pair.Server.PlayerMan.SetAttachedEntity(session, boss);
        });
        await ctx.Pair.RunTicksSync(20);

        await ctx.Pair.Client.WaitAssertion(() =>
        {
            var clientBoss = ctx.Pair.Client.EntMan.GetEntity(ctx.EntMan.GetNetEntity(boss));
            var combo = ctx.Pair.Client.EntMan.GetComponent<CanPerformComboComponent>(clientBoss);
            Assert.That(combo.LastAttacksLimit, Is.EqualTo(8), "client: history of 8");
            Assert.That(combo.ResetDelay, Is.EqualTo(TimeSpan.FromSeconds(10)), "client: 10 s");
        });

        await ctx.Pair.Server.WaitPost(() => Combo(ctx, boss, boss, ComboAttackType.Kick));
        await ctx.Pair.RunTicksSync(10);
        await ctx.Pair.Client.WaitAssertion(() =>
        {
            var clientBoss = ctx.Pair.Client.EntMan.GetEntity(ctx.EntMan.GetNetEntity(boss));
            var combo = ctx.Pair.Client.EntMan.GetComponent<CanPerformComboComponent>(clientBoss);
            Assert.That(combo.ResetTime, Is.EqualTo(ctx.EntMan.GetComponent<CanPerformComboComponent>(boss).ResetTime), "the reset time is the server's");
        });

        await ctx.Pair.Server.WaitPost(() =>
        {
            var session = ctx.Pair.Server.PlayerMan.Sessions.Single();
            ctx.Pair.Server.PlayerMan.SetAttachedEntity(session, oldBody);
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task TheNewEffectPngsAreTransparentAtTheCorners()
    {
        var ctx = await Setup();
        var resources = ctx.Pair.Server.ResolveDependency<Robust.Shared.ContentPack.IResourceManager>();
        var rsis = new[]
        {
            "/Textures/_Grit/Effects/dragon_rage_arc.rsi",
            "/Textures/_Grit/Effects/dragon_rage_beam.rsi",
            "/Textures/_Grit/Effects/dragon_rage_burst.rsi",
            "/Textures/_Grit/Effects/dragon_rage_glow.rsi",
            "/Textures/_Grit/Effects/dragon_rage_sparks.rsi",
            "/Textures/_Grit/Effects/dragon_rage_wave.rsi",
            "/Textures/_Grit/Effects/dragon_rage_wall.rsi",
            "/Textures/_Grit/Effects/dragon_rage_stream.rsi",
            "/Textures/_Grit/Effects/dragon_rage_particles.rsi",
            "/Textures/_Grit/Effects/dragon_rage_chains.rsi",
            "/Textures/_Grit/Effects/dragon_rage_barrage.rsi",
            "/Textures/_Grit/Effects/dragon_rage_finisher.rsi",
            "/Textures/_Grit/Interface/Actions/dragon_rage.rsi",
            "/Textures/_Grit/Interface/Misc/dragon_rage_reaction_shield.rsi",
        };

        foreach (var rsi in rsis)
        {
            using var metaStream = resources.ContentFileRead(new Robust.Shared.Utility.ResPath(rsi + "/meta.json"));
            using var meta = System.Text.Json.JsonDocument.Parse(metaStream);
            var width = meta.RootElement.GetProperty("size").GetProperty("x").GetInt32();
            var height = meta.RootElement.GetProperty("size").GetProperty("y").GetInt32();

            foreach (var state in meta.RootElement.GetProperty("states").EnumerateArray())
            {
                var name = state.GetProperty("name").GetString()!;
                var frames = state.TryGetProperty("delays", out var delays) ? delays[0].GetArrayLength() : 1;
                using var png = resources.ContentFileRead(new Robust.Shared.Utility.ResPath($"{rsi}/{name}.png"));
                using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(png);
                var columns = image.Width / width;

                Assert.That(image.Width % width, Is.Zero, $"{rsi}/{name}: width");
                Assert.That(columns * (image.Height / height), Is.GreaterThanOrEqualTo(frames), $"{rsi}/{name}: all frames fit");

                for (var frame = 0; frame < frames; frame++)
                {
                    var x0 = frame % columns * width;
                    var y0 = frame / columns * height;
                    foreach (var (x, y) in new[] { (x0, y0), (x0 + width - 1, y0), (x0, y0 + height - 1), (x0 + width - 1, y0 + height - 1) })
                    {
                        Assert.That(image[x, y].A, Is.Zero, $"{rsi}/{name} frame {frame}: the corner ({x - x0},{y - y0}) must be fully transparent");
                    }
                }
            }
        }

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task TheSilhouetteShaderOutputsPremultipliedColor()
    {
        var ctx = await Setup();
        var resources = ctx.Pair.Server.ResolveDependency<Robust.Shared.ContentPack.IResourceManager>();
        using var stream = resources.ContentFileRead(new Robust.Shared.Utility.ResPath("/Textures/_Grit/Shaders/dragon_rage_silhouette.swsl"));
        using var reader = new System.IO.StreamReader(stream);
        var source = reader.ReadToEnd();

        // A post shader is composited with (One, OneMinusSrcAlpha): colour left at full strength under alpha 0
        // paints the whole sprite quad.
        Assert.That(source, Does.Contain("COLOR = vec4(col * outA, outA);"));
        Assert.That(source, Does.Not.Contain("COLOR = vec4(col, a * alpha);"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DragonsGraspHardGrabsStunsAndDamages()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float stam0 = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            stam0 = ctx.EntMan.GetComponent<StaminaComponent>(victim).StaminaDamage;
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.TryGetComponent<GrabIntentComponent>(boss, out var intent) && intent.GrabStage == Content.Goobstation.Common.Grab.GrabStage.Hard, "hard grab");
                Assert.That(ctx.EntMan.TryGetComponent<PullerComponent>(boss, out var puller) && puller.Pulling == victim, "pulling him");
                Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(victim), "1 s stun");
                Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(victim).StaminaDamage, Is.EqualTo(stam0 + 40f).Within(0.6f), "40 stamina");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Asphyxiation").Float(), Is.EqualTo(20f).Within(0.5f), "20 asphyxiation to the chest");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Asphyxiation").Float(), Is.EqualTo(0f).Within(0.05f), "head is not asphyxiated");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Groin, null, "Asphyxiation").Float(), Is.EqualTo(0f).Within(0.05f), "groin is not asphyxiated");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShiftTeleportsWithLineOfSightAndRefusesWallsOrRange()
    {
        var ctx = await Setup();
        EntityUid boss = default, wall = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var start = ctx.Xform.GetWorldPosition(boss);
            var ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(4.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "shifted 4 tiles");
            Assert.That(ctx.Xform.GetWorldPosition(boss).X, Is.EqualTo(4.5f).Within(0.35f), "landed on the clicked tile");
            Assert.That(ctx.Xform.GetWorldPosition(boss).Y, Is.EqualTo(start.Y).Within(0.35f));
        });

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Place(ctx, boss, new Vector2(0.5f, 0.5f));
            // Out of the 8-tile range.
            var ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(0.5f + 9.2f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, Is.False, "9 tiles is farther than 8");
            Assert.That(ctx.Xform.GetWorldPosition(boss).X, Is.EqualTo(0.5f).Within(0.35f), "still where he was");

            wall = ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)));
        });
        await ctx.Pair.Server.WaitRunTicks(1);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, Is.False, "not into a wall");

            // A tile behind the wall: no line of sight.
            ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(5.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, Is.False, "not through a wall");

            // An empty / space tile.
            var mapSys = ctx.Pair.Server.System<SharedMapSystem>();
            mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(2, 2), Tile.Empty);
            ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(2.5f, 2.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, Is.False, "not into space");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShockWaveHitsTheConeButNotBehindAWall()
    {
        var ctx = await Setup();
        EntityUid boss = default, front = default, side = default, behind = default, missed = default, wall = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            front = SpawnMob(ctx, new Vector2(5.5f, 0.5f));
            side = SpawnMob(ctx, new Vector2(4.5f, 2.2f));
            behind = SpawnMob(ctx, new Vector2(6.5f, 0.5f));
            missed = SpawnMob(ctx, new Vector2(0.5f, -5.5f));
            wall = ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(5.5f, 0.5f)));
            // The wall sits on the same tile as `behind` would need to go through from 0.5: put wall at 5.5 and behind at 7.5
            Place(ctx, behind, new Vector2(7.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float frontWalk0 = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            frontWalk0 = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(front).CurrentWalkSpeed;
            var ev = new DragonRageShockWaveActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "the wave went out");
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(PartDmg(ctx, front, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(10f).Within(0.5f), "10 shock to the chest");
                Assert.That(PartDmg(ctx, front, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(10f).Within(0.5f), "and the head");
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(front), "slowed");
                Assert.That(ctx.EntMan.GetComponent<DragonRageShockSlowComponent>(front).Factor, Is.EqualTo(0.5f).Within(0.001f), "50 % factor");
                Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(front).CurrentWalkSpeed,
                    Is.LessThanOrEqualTo(frontWalk0 * 0.5f + 0.02f), "at most half speed (damage slow may stack)");

                Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(side), "still in the 60° cone");
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(behind), Is.False, "the wall stopped it");
                Assert.That(PartDmg(ctx, behind, BodyPartType.Chest, null, "Shock"), Is.EqualTo(FixedPoint2.Zero));
                Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(missed), Is.False, "behind him, missed");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ElectricShieldIsFourTilesSkipsWallsAndThrowsOnTouch()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageElectricShieldActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "the wall went up");
            var segments = ctx.EntMan.EntityQuery<DragonRageElectricWallSegmentComponent>().ToList();
            Assert.That(segments, Has.Count.EqualTo(4), "4 tiles wide");
            var walls = ctx.EntMan.EntityQuery<DragonRageElectricWallComponent>().ToList();
            Assert.That(walls, Has.Count.EqualTo(1));
            Assert.That(walls[0].Hp, Is.EqualTo(150f).Within(0.1f), "150 HP");
        });

        // Touch: walk him into a segment (or stand on it) and let physics collide.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var segment = ctx.EntMan.EntityQuery<DragonRageElectricWallSegmentComponent>().First().Owner;
            var pos = ctx.Xform.GetWorldPosition(segment);
            Place(ctx, victim, pos + new Vector2(0.4f, 0f));
            ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(victim, new Vector2(-4f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(8);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var wall = ctx.EntMan.EntityQuery<DragonRageElectricWallComponent>().Single();
            Assert.Multiple(() =>
            {
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(10f).Within(0.5f), "10 shock on touch");
                Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim) || ctx.EntMan.HasComponent<DragonRageFlightComponent>(victim), "thrown / down");
                Assert.That(wall.Hp, Is.EqualTo(140f).Within(0.1f), "10 HP per touch");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ElectricShieldSkipsImpassableTilesAndRefusesIfNoneAreFree()
    {
        var ctx = await Setup();
        EntityUid boss = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
            // Two of the four wall tiles (1.25 in front, 4 wide, facing east) already have a solid wall.
            ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(1.5f, -1.5f)));
            ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(1.5f, -0.5f)));
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageElectricShieldActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "the free tiles still go up");
            var segments = ctx.EntMan.EntityQuery<DragonRageElectricWallSegmentComponent>().ToList();
            Assert.That(segments.Count, Is.LessThan(4), "skipped the blocked tiles");
            Assert.That(segments.Count, Is.GreaterThan(0));
            var lookup = ctx.Pair.Server.System<EntityLookupSystem>();
            foreach (var seg in segments)
            {
                var pos = ctx.Xform.GetWorldPosition(seg.Owner);
                foreach (var other in lookup.GetEntitiesIntersecting(seg.Owner))
                {
                    if (other == seg.Owner)
                        continue;
                    Assert.That(ctx.EntMan.GetComponent<MetaDataComponent>(other).EntityPrototype?.ID, Is.Not.EqualTo("WallSolid"),
                        "no segment on a wall tile");
                }
            }
        });

        // Cover the remaining tiles and try again: nothing to place, the skill is not spent.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            foreach (var seg in ctx.EntMan.EntityQuery<DragonRageElectricWallSegmentComponent>().ToList())
                ctx.EntMan.DeleteEntity(seg.Owner);
            foreach (var wall in ctx.EntMan.EntityQuery<DragonRageElectricWallComponent>().ToList())
                ctx.EntMan.DeleteEntity(wall.Owner);

            ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(1.5f, 1.5f)));
            ctx.EntMan.SpawnEntity("WallSolid", ctx.Map.GridCoords.Offset(new Vector2(1.5f, 2.5f)));
            var ev = new DragonRageElectricShieldActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, Is.False, "no free tile: the wall is not placed");
            Assert.That(ctx.EntMan.EntityQuery<DragonRageElectricWallSegmentComponent>().ToList(), Is.Empty);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task InstantReactionCountersMeleeOnceAndEveryShot()
    {
        var ctx = await Setup();
        EntityUid boss = default, melee = default, shooter = default, gun = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            melee = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            shooter = SpawnMob(ctx, new Vector2(-2.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            gun = ctx.EntMan.SpawnEntity("Crowbar", ctx.Map.GridCoords.Offset(new Vector2(-2.5f, 0.5f)));
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().TryPickupAnyHand(shooter, gun, checkActionBlocker: false, animate: false), "picked up");
            var ev = new DragonRageInstantReactionActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            Assert.That(ctx.EntMan.HasComponent<DragonRageReactionComponent>(boss), "armed");
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        // A shot: lightning, 20 shock to every part, disarm, knockdown; the counter stays up.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var bullet = ctx.EntMan.SpawnEntity("BulletPistol", ctx.Map.GridCoords.Offset(new Vector2(-1.5f, 0.5f)));
            var proj = ctx.EntMan.GetComponent<ProjectileComponent>(bullet);
            proj.Shooter = shooter;
            var ev = new ProjectileReflectAttemptEvent(bullet, proj, false);
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ref ev);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(PartDmg(ctx, shooter, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(20f).Within(0.5f), "20 shock");
                Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(shooter), "knocked down");
                Assert.That(ctx.EntMan.TryGetComponent<HandsComponent>(shooter, out var hands) &&
                            !ctx.Pair.Server.System<SharedHandsSystem>().EnumerateHeld(shooter).Contains(gun), "the weapon is dropped");
                Assert.That(ctx.EntMan.TryGetComponent<DragonRageReactionComponent>(boss, out var reaction) && !reaction.Consumed, "shots don't spend it");
            });
        });

        // A melee hit: he vanishes, circles, then 50 shock to the head and an 8-tile launch. The counter is spent.
        var meleeX0 = 0f;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            meleeX0 = ctx.Xform.GetWorldPosition(melee).X;
            var dmg = new DamageSpecifier();
            dmg.DamageDict.Add("Blunt", 5);
            ctx.EntMan.System<DamageableSystem>().TryChangeDamage(boss, dmg, origin: melee, canMiss: false);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageReactionCinematicComponent>(boss), Is.False, "the cinematic ended");
                Assert.That(ctx.EntMan.HasComponent<DragonRageVanishedComponent>(boss), Is.False, "he's back");
                Assert.That(PartDmg(ctx, melee, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(50f).Within(0.5f), "50 shock to the head");
                Assert.That(ctx.Xform.GetWorldPosition(melee).X, Is.GreaterThan(meleeX0 + 4f), "launched away");
                Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(melee)
                    || ctx.EntMan.HasComponent<DragonRageFlightComponent>(melee)
                    || ctx.EntMan.HasComponent<KnockedDownComponent>(melee),
                    "knocked down or still in the flight");
                Assert.That(ctx.EntMan.HasComponent<DragonRageReactionComponent>(boss), Is.False, "the melee counter was spent");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightningSpeedSlowsComboLaunchesAndPhysicsImpulses()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, item = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.Server.WaitRunTicks(3);

        Vector2 victim0 = default, item0 = default;
        TimeSpan flightEnd0 = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            item = ctx.EntMan.SpawnEntity("Crowbar", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 3.5f)));
            ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(item, new Vector2(10f, 0f));
            item0 = ctx.Xform.GetWorldPosition(item);

            victim0 = ctx.Xform.GetWorldPosition(victim);
            ctx.Rage.Launch(victim, new Vector2(1f, 0f), 4f, TimeSpan.FromSeconds(0.4));
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageFlightComponent>(victim, out var flight), "combo flight");
            flightEnd0 = flight!.End;
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(item), "loose item is slowed");
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(item).LinearVelocity.Length(), Is.LessThan(1f), "an unscaled 10 is brought down to a crawl");
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(item).LinearVelocity.Length(), Is.GreaterThan(0.02f), "not frozen solid");

                Assert.That(ctx.EntMan.TryGetComponent<DragonRageFlightComponent>(victim, out var flight), "still flying: the 0.4 s flight was stretched");
                Assert.That(flight!.End, Is.GreaterThan(flightEnd0 + TimeSpan.FromSeconds(1)), "remaining time x25");
                var moved = (ctx.Xform.GetWorldPosition(victim) - victim0).Length();
                Assert.That(moved, Is.LessThan(1.2f), "he has barely left the spot");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task TheClientGetsASpriteAndPostShaderOnAfterimages()
    {
        var ctx = await Setup(connected: true);
        EntityUid boss = default, oldBody = default;
        EntityUid? oldAttached = null;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
            var session = ctx.Pair.Server.PlayerMan.Sessions.Single();
            oldAttached = session.AttachedEntity;
            ctx.Pair.Server.PlayerMan.SetAttachedEntity(session, boss);
        });
        await ctx.Pair.RunTicksSync(15);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            // Move him so an afterimage is left behind.
            Place(ctx, boss, new Vector2(2.5f, 0.5f));
        });
        await ctx.Pair.RunTicksSync(8);

        await ctx.Pair.Client.WaitAssertion(() =>
        {
            var seen = 0;
            var sprites = ctx.Pair.Client.System<SpriteSystem>();
            var query = ctx.Pair.Client.EntMan.EntityQueryEnumerator<DragonRageSilhouetteComponent>();
            while (query.MoveNext(out var uid, out _))
            {
                if (!ctx.Pair.Client.EntMan.HasComponent<SpriteComponent>(uid))
                    continue;
                if (sprites.GetPostShaders(uid).Count == 0)
                    continue;
                seen++;
            }
            Assert.That(seen, Is.GreaterThan(0), "the client copied his sprite and hung the electric post-shader");
        });

        await ctx.Pair.Server.WaitPost(() =>
        {
            var session = ctx.Pair.Server.PlayerMan.Sessions.Single();
            ctx.Pair.Server.PlayerMan.SetAttachedEntity(session, oldAttached);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task TheEffectShadersParseOnTheClient()
    {
        var ctx = await Setup();
        var protos = ctx.Pair.Client.ProtoMan;
        await ctx.Pair.Client.WaitAssertion(() =>
        {
            foreach (var id in new[] { "DragonRageAdditive", "DragonRageSilhouette", "DragonRageTimeStop", "DragonRageScreenCopy", "DragonRageFrozen" })
            {
                Assert.DoesNotThrow(() => protos.Index<Robust.Client.Graphics.ShaderPrototype>(id).InstanceUnique().Dispose(), id);
            }
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task RmCombatDuringOverloadBringsHimBack()
    {
        var ctx = await Setup();
        EntityUid boss = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, new DragonRageOverloadActionEvent());
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, new DragonRageLightningSpeedActionEvent());
            ctx.Pair.Server.ConsoleHost.ExecuteCommand($"rmcombat {ctx.EntMan.GetNetEntity(boss)}");
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageOverloadComponent>(boss), Is.False);
                Assert.That(ctx.EntMan.HasComponent<DragonRageLightningSpeedComponent>(boss), Is.False);
                Assert.That(ctx.EntMan.GetComponent<PhysicsComponent>(boss).CanCollide, "tangible again");
            });
        });


        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DashThenDragonsGraspSpinsFlipsAndSplashes()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, bystander = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageDashActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(victim), "dash stun");
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.DashGrasp
                        && prime.Targets.Contains(victim), "dash primes the хватка");
            // Off the dash line, so he only takes the landing splash.
            bystander = SpawnMob(ctx, new Vector2(2.5f, 2.0f));
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Place(ctx, boss, new Vector2(1.5f, 0.5f));
            Place(ctx, victim, new Vector2(2.5f, 0.5f));
            // Landing is ~4 tiles along +X from the slam, so the bystander stands there.
            Place(ctx, bystander, new Vector2(8.5f, 0.5f));
            // Stun is no longer required: drop it to prove the window is pure time.
            ctx.EntMan.RemoveComponent<StunnedComponent>(victim);
            ctx.Xform.SetWorldRotation(boss, Angle.Zero);
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageDashGraspCinematicComponent>(boss), "walk cinematic");
            ctx.EntMan.GetComponent<DragonRageDashGraspCinematicComponent>(boss).AimOverride = new Vector2(1f, 0f);
            Assert.That(ctx.EntMan.HasComponent<DragonRageVariationPrimeComponent>(boss), Is.False, "prime spent");
            Assert.That(ctx.EntMan.TryGetComponent<PullerComponent>(boss, out var puller) && puller.Pulling == victim, Is.False, "no grab: the walk replaces it");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.2));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageDashGraspCinematicComponent>(boss), Is.False, "cinematic ended");
                // Two chest hits (5+5) plus the 3.5 splash to every part of everyone in the 2-tile landing radius.
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(33.5f).Within(0.8f), "20 dash + 5+5 chest + 3.5 splash");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(13.5f).Within(0.8f), "10 head and 3.5 splash");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Arm, BodyPartSymmetry.Left, "Shock").Float(), Is.EqualTo(3.5f).Within(0.6f), "splash to every part");
                Assert.That(ctx.EntMan.GetComponent<DamageableComponent>(victim).Damage.DamageDict.GetValueOrDefault("Asphyxiation").Float(), Is.EqualTo(0f).Within(0.05f), "no ordinary grasp asphyx");
                Assert.That(PartDmg(ctx, bystander, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(3.5f).Within(0.6f), "splash hits bystanders at the landing");
                Assert.That(ctx.Xform.GetWorldPosition(boss).X, Is.GreaterThan(4.5f), "he jumped and landed where she was knocked");
                Assert.That((ctx.Xform.GetWorldPosition(bystander) - new Vector2(8.5f, 0.5f)).Length(), Is.GreaterThan(1.5f), "bystander thrown 4 tiles");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeadcutterThenShiftHardGrabsAndStuns()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Kick);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.HeadcutterShift
                        && prime.Target == victim, "headcutter primes the shift");
            var rage = ctx.EntMan.GetComponent<DragonRageComponent>(boss);
            Assert.That(rage.ShiftActionEntity is { } action
                        && ctx.EntMan.TryGetComponent<ActionComponent>(action, out var act)
                        && act.IconColor == Color.FromHex("#7fe8ff"), "shift icon glows for the user");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // The click point is ignored: the variation teleports onto the combo victim.
            var ev = new DragonRageShiftActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(0.5f, 3.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "shift auto-targets the victim");
            Assert.That((ctx.Xform.GetWorldPosition(boss) - ctx.Xform.GetWorldPosition(victim)).Length(), Is.LessThan(1.6f), "teleported onto him");
            Assert.That(ctx.EntMan.TryGetComponent<GrabIntentComponent>(boss, out var intent) && intent.GrabStage == Content.Goobstation.Common.Grab.GrabStage.Hard, "hard grab");
            Assert.That(ctx.EntMan.TryGetComponent<PullerComponent>(boss, out var puller) && puller.Pulling == victim, "pulling");
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(victim), "3 s stun");
            Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim), Is.False, "lifted off the floor");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(5f).Within(0.6f), "5 shock to every part");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(5f).Within(0.6f));
            Assert.That(PartDmg(ctx, victim, BodyPartType.Leg, BodyPartSymmetry.Left, "Shock").Float(), Is.EqualTo(5f).Within(0.6f));
            Assert.That(ctx.EntMan.HasComponent<DragonRageVariationPrimeComponent>(boss), Is.False, "prime spent");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChaoticFlowThenShockWavePullsAndChainsTheComboVictim()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, bystander = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            bystander = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Disarm, ComboAttackType.Kick);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.FlowWave, "flow primes the wave");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageShockWaveActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(6.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            Assert.That((ctx.Xform.GetWorldPosition(victim) - ctx.Xform.GetWorldPosition(boss)).Length(), Is.LessThan(1.6f), "pulled in front of him");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(10f).Within(0.6f), "10 shock, not the cone twice");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(10f).Within(0.6f));
            Assert.That(ctx.EntMan.HasComponent<DragonRageElectricChainsComponent>(victim), "chained to the floor");
            Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(victim), Is.False, "the combo victim is not slowed like the others");
            Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim)
                        || ctx.EntMan.HasComponent<KnockedDownComponent>(victim), "down and pinned");
            Assert.That(PartDmg(ctx, bystander, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(10f).Within(0.6f), "everyone else is hit as usual");
            Assert.That(ctx.EntMan.HasComponent<DragonRageShockSlowComponent>(bystander), "bystander slowed 50%");
            Assert.That(ctx.EntMan.HasComponent<DragonRageVariationPrimeComponent>(boss), Is.False);
        });
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            // Fully immobilized: they cannot stand while the chains hold.
            Assert.That(ctx.EntMan.System<StandingStateSystem>().Stand(victim), Is.False, "cannot stand");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DragonRageThenOverloadCatchesAndBarrages()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Harm);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.RageOverload, "rage primes overload");
            var ev = new DragonRageOverloadActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out prime)
                        && prime!.Locked, "locked until overload ends");
        });
        // Overload 4 s, then the 3 s barrage.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 7.8));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageOverloadComponent>(boss), Is.False, "overload ended");
                Assert.That(ctx.EntMan.HasComponent<DragonRageBarrageCinematicComponent>(boss), Is.False, "barrage ended");
                Assert.That(ctx.EntMan.HasComponent<DragonRageVariationPrimeComponent>(boss), Is.False);
                // Overload itself deals 4 shock / part / tick for 4 s (= 16). The barrage adds 4 more
                // to chest, arms and legs (20 total across those five parts), not the head.
                Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(16f).Within(0.8f), "head: overload only");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(20f).Within(0.8f), "chest: 16 + 4");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Arm, BodyPartSymmetry.Left, "Shock").Float(), Is.EqualTo(20f).Within(0.8f), "arm: 16 + 4");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Leg, BodyPartSymmetry.Right, "Shock").Float(), Is.EqualTo(20f).Within(0.8f), "leg: 16 + 4");
                Assert.That((ctx.Xform.GetWorldPosition(victim) - ctx.Xform.GetWorldPosition(boss)).Length(), Is.GreaterThan(3.0f), "thrown 5 tiles");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }


    [Test]
    public async Task AfterOneVariationAnotherCanBePrimedImmediately()
    {
        var ctx = await Setup();
        EntityUid boss = default, first = default, second = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            first = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            second = SpawnMob(ctx, new Vector2(1.5f, 2.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Combo(ctx, boss, first, ComboAttackType.Harm, ComboAttackType.Grab, ComboAttackType.Disarm, ComboAttackType.Kick);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.FlowWave, "flow primes the wave");
            var ev = new DragonRageShockWaveActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "wave used as the follow-up");
            Assert.That(ctx.EntMan.HasComponent<DragonRageVariationPrimeComponent>(boss), Is.False, "prime spent");
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        // Immediately: a different first move must still prime its own variation.
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Place(ctx, boss, new Vector2(0.5f, 2.5f));
            Combo(ctx, boss, second, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Harm, ComboAttackType.Kick, ComboAttackType.Kick, ComboAttackType.Kick);
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.HeadcutterShift
                        && prime.Target == second, "a second variation primes right after the first was used");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task InstantReactionZapsARealProjectileAndHitscanGun()
    {
        var ctx = await Setup();
        EntityUid boss = default, shooter = default, pistol = default, laser = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            shooter = SpawnMob(ctx, new Vector2(-3.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        async Task Arm()
        {
            await ctx.Pair.Server.WaitAssertion(() =>
            {
                if (ctx.EntMan.HasComponent<DragonRageReactionComponent>(boss))
                    ctx.EntMan.RemoveComponent<DragonRageReactionComponent>(boss);
                var ev = new DragonRageInstantReactionActionEvent();
                ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
                Assert.That(ev.Handled);
                Assert.That(ctx.EntMan.HasComponent<DragonRageReactionComponent>(boss), "armed");
            });
            await ctx.Pair.Server.WaitRunTicks(1);
        }

        async Task<(EntityUid Gun, bool Fired)> Fire(string proto, bool holdDodge)
        {
            EntityUid gun = default;
            var fired = false;
            await ctx.Pair.Server.WaitAssertion(() =>
            {
                // Drop anything already in his hands from a previous shot.
                var hands = ctx.Pair.Server.System<SharedHandsSystem>();
                foreach (var item in hands.EnumerateHeld(shooter).ToList())
                    hands.TryDrop(shooter, item, checkActionBlocker: false);

                // Earlier zaps knock him down and can push stamina into crit, which blocks CanAttack.
                ctx.EntMan.EventBus.RaiseLocalEvent(shooter, new RejuvenateEvent());
                ctx.EntMan.System<StandingStateSystem>().Stand(shooter, force: true);
                ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(shooter, true);
                gun = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords.Offset(new Vector2(-3.5f, 0.5f)));
                Assert.That(hands.TryPickupAnyHand(shooter, gun, checkActionBlocker: false, animate: false), $"picked up {proto}");
                ctx.Xform.SetWorldRotation(shooter, Angle.Zero);
                Place(ctx, shooter, new Vector2(-3.5f, 0.5f));
                Place(ctx, boss, new Vector2(0.5f, 0.5f));

                if (holdDodge)
                    Assert.That(ctx.Dodge.TryDodge(boss), Is.True);
            });
            // Guns put themselves on cooldown when picked up; also let the magazine/chamber finish init.
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));
            await ctx.Pair.Server.WaitAssertion(() =>
            {
                var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
                var gunComp = ctx.EntMan.GetComponent<GunComponent>(gun);
                gunSys.RefreshModifiers((gun, gunComp));
                gunComp.NextFire = TimeSpan.Zero;
                if (ctx.EntMan.TryGetComponent<MeleeWeaponComponent>(gun, out var melee))
                    melee.NextAttack = TimeSpan.Zero;
                // Chamber-magazine pistols spawn with the bolt open (default BoltClosed = false)
                // and will not fire until it is closed, even with a loaded magazine and chamber.
                if (ctx.EntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(gun, out var chamber)
                    && chamber.BoltClosed == false)
                    gunSys.SetBoltClosed(gun, chamber, true);
                Assert.That(gunSys.GetAmmoCount(gun), Is.GreaterThan(0), $"{proto} spawned with no ammo");
                var coords = ctx.EntMan.GetComponent<TransformComponent>(boss).Coordinates;
                fired = gunSys.AttemptShoot(shooter, (gun, gunComp), coords, boss);
            });
            return (gun, fired);
        }

        async Task AssertZap(EntityUid gun, string label, bool holdDodge)
        {
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, holdDodge ? 1.2 : 0.8));
            await ctx.Pair.Server.WaitAssertion(() =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(PartDmg(ctx, shooter, BodyPartType.Chest, null, "Shock").Float(), Is.GreaterThanOrEqualTo(19.5f), $"{label}: 20 shock");
                    Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(shooter)
                                || ctx.EntMan.HasComponent<KnockedDownComponent>(shooter),
                        $"{label}: knocked down");
                    Assert.That(ctx.EntMan.TryGetComponent<HandsComponent>(shooter, out _) &&
                                !ctx.Pair.Server.System<SharedHandsSystem>().EnumerateHeld(shooter).Contains(gun),
                        $"{label}: the weapon is dropped");
                    Assert.That(ctx.EntMan.TryGetComponent<DragonRageReactionComponent>(boss, out var reaction) && !reaction.Consumed,
                        $"{label}: shots don't spend the counter");
                    Assert.That(ctx.EntMan.HasComponent<DragonRageReactionCinematicComponent>(boss), Is.False,
                        $"{label}: a gunshot is not treated as melee");
                });
                // Heal the shooter between cases so the 20-shock assert stays sharp, and stand him up.
                ctx.EntMan.System<DamageableSystem>().TryChangeDamage(shooter,
                    ctx.EntMan.GetComponent<DamageableComponent>(shooter).Damage * -1, ignoreResistances: true, canMiss: false);
                ctx.EntMan.System<StandingStateSystem>().Stand(shooter, force: true);
                if (holdDodge)
                    ctx.Dodge.ReleaseDodge(boss);
            });
        }

        // Projectile, dodge released.
        await Arm();
        (pistol, var firedPistol) = await Fire("WeaponPistolMk58", holdDodge: false);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(firedPistol, Is.True, "pistol fired"));
        await AssertZap(pistol, "pistol, dodge off", holdDodge: false);

        // Projectile, dodge held: the zap still lands, and he may also blink.
        await Arm();
        float shockBefore = 0;
        await ctx.Pair.Server.WaitAssertion(() => shockBefore = PartDmg(ctx, shooter, BodyPartType.Chest, null, "Shock").Float());
        (pistol, firedPistol) = await Fire("WeaponPistolMk58", holdDodge: true);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(firedPistol, Is.True, "pistol fired with dodge held"));
        // The melee dodge window ends after ~0.5 s; the held dodge remains.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.7));
        await AssertZap(pistol, "pistol, dodge held", holdDodge: true);

        // Hitscan, both dodge states.
        await Arm();
        (laser, var firedLaser) = await Fire("WeaponLaserGun", holdDodge: false);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(firedLaser, Is.True, "laser fired"));
        await AssertZap(laser, "laser, dodge off", holdDodge: false);

        await Arm();
        (laser, firedLaser) = await Fire("WeaponLaserGun", holdDodge: true);
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(firedLaser, Is.True, "laser fired with dodge held"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.7));
        await AssertZap(laser, "laser, dodge held", holdDodge: true);

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task GraspFinisherSlamsEligibleVictimPriesFloorAndHeals()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default, bystander = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            bystander = SpawnMob(ctx, new Vector2(1.5f, 2.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mapSys = ctx.Pair.Server.System<SharedMapSystem>();
            var tiles = ctx.Pair.Server.ResolveDependency<ITileDefinitionManager>();
            var steel = (ContentTileDefinition) tiles["FloorSteel"];
            var plating = (ContentTileDefinition) tiles["Plating"];
            var center = mapSys.CoordinatesToTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp,
                ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates);
            // 3×3 of steel around the victim; one neighbour stays plating, one gets a wall.
            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, center + new Vector2i(dx, dy), new Tile(steel.TileId));
            }
            mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, center + new Vector2i(1, 1), new Tile(plating.TileId));
            var wallCoords = mapSys.GridTileToLocal(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, center + new Vector2i(-1, 1));
            ctx.EntMan.SpawnEntity("WallSolid", wallCoords);

            // Bring the victim to 15 HP of soft crit (or the crit threshold if soft crit is missing).
            var soft = ctx.EntMan.System<SoftCritSystem>();
            FixedPoint2 threshold;
            if (ctx.EntMan.TryGetComponent<SoftCritComponent>(victim, out var softComp)
                && soft.GetSoftCritThreshold((victim, softComp)) is { } s)
                threshold = s;
            else if (!ctx.EntMan.System<MobThresholdSystem>().TryGetThresholdForState(victim, MobState.Critical, out var crit))
                throw new AssertionException("the dummy has no crit threshold");
            else
                threshold = crit!.Value;

            var current = ctx.EntMan.GetComponent<DamageableComponent>(victim).TotalDamage;
            var want = threshold - 10; // inside the 15 HP window, not yet in crit
            var add = want - current;
            if (add > 0)
            {
                var dmg = new DamageSpecifier();
                dmg.DamageDict.Add("Blunt", add);
                ctx.EntMan.System<DamageableSystem>().TryChangeDamage(victim, dmg, ignoreResistances: true, canMiss: false);
            }

            // Wound the user so the 30 HP heal is observable.
            var hurt = new DamageSpecifier();
            hurt.DamageDict.Add("Blunt", 40);
            ctx.EntMan.System<DamageableSystem>().TryChangeDamage(boss, hurt, ignoreResistances: true, canMiss: false);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        var userDamageBefore = 0f;
        var bystander0 = Vector2.Zero;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            userDamageBefore = ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage.Float();
            bystander0 = ctx.Xform.GetWorldPosition(bystander);
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), "finisher cinematic");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.8));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mapSys = ctx.Pair.Server.System<SharedMapSystem>();
            var tiles = ctx.Pair.Server.ResolveDependency<ITileDefinitionManager>();
            var steel = (ContentTileDefinition) tiles["FloorSteel"];
            var plating = (ContentTileDefinition) tiles["Plating"];
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "finisher ended");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(100f).Within(1.0f), "100 shock every part");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(100f).Within(1.0f), "100 shock to the head");
                Assert.That(ctx.EntMan.System<StandingStateSystem>().IsDown(victim)
                            || ctx.EntMan.HasComponent<KnockedDownComponent>(victim), "slammed into the floor");
                var healed = userDamageBefore - ctx.EntMan.GetComponent<DamageableComponent>(boss).TotalDamage.Float();
                Assert.That(healed, Is.EqualTo(30f).Within(1.5f), "healed 30 HP");
                Assert.That((ctx.Xform.GetWorldPosition(bystander) - bystander0).Length(), Is.GreaterThan(2.5f), "everyone within 3 tiles is thrown 4");

                var victimTile = mapSys.CoordinatesToTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp,
                    ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates);
                // The impact 3×3 (Chebyshev radius 1) around the victim, minus the already-plating
                // neighbour and the walled tile, which we marked relative to that centre.
                var alreadyPlating = victimTile + new Vector2i(1, 1);
                var walled = victimTile + new Vector2i(-1, 1);
                var pried = 0;
                for (var dx = -1; dx <= 1; dx++)
                {
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var indices = victimTile + new Vector2i(dx, dy);
                        if (indices == alreadyPlating || indices == walled)
                            continue;
                        var tile = mapSys.GetTileRef(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, indices);
                        Assert.That(tile.Tile.TypeId, Is.EqualTo(plating.TileId), $"tile {indices} should have been pried to plating");
                        pried++;
                    }
                }
                Assert.That(pried, Is.GreaterThanOrEqualTo(6), "the impact 3×3 was pried to plating");

                var stillPlating = mapSys.GetTileRef(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, alreadyPlating);
                Assert.That(stillPlating.Tile.TypeId, Is.EqualTo(plating.TileId), "already-plating tile stays plating, not a hole");

                var underWall = mapSys.GetTileRef(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, walled);
                Assert.That(underWall.Tile.TypeId, Is.EqualTo(steel.TileId), "floor under a wall is not pried");

                var dropped = ctx.EntMan.EntityQuery<MetaDataComponent>()
                    .Count(m => m.EntityPrototype?.ID == "FloorTileItemSteel");
                Assert.That(dropped, Is.GreaterThanOrEqualTo(6), "pried floor tiles dropped as items");
            });

            // The same victim cannot be finished again for 60 s; a second grasp is the ordinary combo.
            var shockBefore = PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float();
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "per-victim cooldown");
            Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(shockBefore).Within(0.2f), "no second finisher shock");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task GraspFinisherIgnoresTheDead()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mobState = ctx.EntMan.System<MobStateSystem>();
            mobState.ChangeMobState(victim, MobState.Dead);
            Assert.That(mobState.IsDead(victim), "dead");
            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "not on a corpse");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task InstantReactionZapBoltIsNetworkedToTheClient()
    {
        var ctx = await Setup(connected: true);
        EntityUid boss = default, shooter = default, pistol = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            shooter = SpawnMob(ctx, new Vector2(-3.5f, 0.5f));
            Grant(ctx, boss);
            // PVS: the client must be attached to someone near the bolt.
            var session = ctx.Pair.Server.PlayerMan.Sessions.Single();
            ctx.Pair.Server.PlayerMan.SetAttachedEntity(session, boss);
        });
        await ctx.Pair.RunTicksSync(15);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ev = new DragonRageInstantReactionActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.RunTicksSync(1);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            ctx.EntMan.EventBus.RaiseLocalEvent(shooter, new RejuvenateEvent());
            ctx.EntMan.System<StandingStateSystem>().Stand(shooter, force: true);
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(shooter, true);
            pistol = ctx.EntMan.SpawnEntity("WeaponPistolMk58", ctx.Map.GridCoords.Offset(new Vector2(-3.5f, 0.5f)));
            Assert.That(hands.TryPickupAnyHand(shooter, pistol, checkActionBlocker: false, animate: false), "picked up");
            ctx.Xform.SetWorldRotation(shooter, Angle.Zero);
            Place(ctx, shooter, new Vector2(-3.5f, 0.5f));
            Place(ctx, boss, new Vector2(0.5f, 0.5f));
        });
        await ctx.Pair.RunTicksSync(Ticks(ctx, 0.4));

        var fired = false;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gunComp = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gunComp));
            gunComp.NextFire = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<MeleeWeaponComponent>(pistol, out var melee))
                melee.NextAttack = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(pistol, out var chamber)
                && chamber.BoltClosed == false)
                gunSys.SetBoltClosed(pistol, chamber, true);
            var coords = ctx.EntMan.GetComponent<TransformComponent>(boss).Coordinates;
            fired = gunSys.AttemptShoot(shooter, (pistol, gunComp), coords, boss);
        });
        Assert.That(fired, Is.True, "pistol fired");

        // A couple of ticks is enough for the entity to replicate; the bolt lives ~0.8 s.
        await ctx.Pair.RunTicksSync(8);

        EntityUid serverBolt = default;
        Vector2 from = default, to = default;
        float lifetime = 0;
        NetEntity netBolt = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var query = ctx.EntMan.EntityQueryEnumerator<DragonRageBoltComponent>();
            var found = 0;
            while (query.MoveNext(out var uid, out var comp))
            {
                found++;
                serverBolt = uid;
                from = comp.From;
                to = comp.To;
                lifetime = comp.Lifetime;
            }

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.GreaterThanOrEqualTo(1), "server spawned a networked bolt");
                Assert.That(lifetime, Is.GreaterThanOrEqualTo(0.5f), "the bolt lives long enough to be seen");
                var bossPos = ctx.Xform.GetWorldPosition(boss);
                var shooterPos = ctx.Xform.GetWorldPosition(shooter);
                Assert.That((from - bossPos).Length(), Is.LessThan(1.5f), "bolt starts at the user");
                Assert.That((to - shooterPos).Length(), Is.LessThan(1.5f), "bolt ends at the shooter");
                Assert.That((to - from).Length(), Is.GreaterThan(2f), "the bolt spans user to shooter");
            });
            netBolt = ctx.EntMan.GetNetEntity(serverBolt);
            Assert.That(netBolt.IsValid(), "bolt has a NetEntity");
            var xform = ctx.EntMan.GetComponent<TransformComponent>(serverBolt);
            Assert.That(xform.MapID, Is.EqualTo(ctx.EntMan.GetComponent<TransformComponent>(boss).MapID), "bolt is on the same map, not in nullspace");
        });

        await ctx.Pair.RunTicksSync(3);

        await ctx.Pair.Client.WaitAssertion(() =>
        {
            var client = ctx.Pair.Client.EntMan;
            var found = 0;
            DragonRageBoltComponent? bolt = null;
            var query = client.EntityQueryEnumerator<DragonRageBoltComponent>();
            while (query.MoveNext(out var uid, out var comp))
            {
                found++;
                bolt = comp;
            }

            var sparks = 0;
            var sparkQuery = client.EntityQueryEnumerator<TimedDespawnComponent>();
            while (sparkQuery.MoveNext(out var uid, out _))
            {
                var proto = client.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                if (proto is "DragonRageHitSpark" or "DragonRageArc" or "DragonRageHitParticle" or "DragonRageArcSmall" or "DragonRageBlinkSpark" or "DragonRageBolt")
                    sparks++;
            }

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.GreaterThanOrEqualTo(1), "client received a DragonRageBolt entity");
                Assert.That(bolt, Is.Not.Null, "bolt component is on the client");
                Assert.That(bolt!.Lifetime, Is.GreaterThanOrEqualTo(0.5f), "client has the lifetime");
                Assert.That((bolt.From - from).Length(), Is.LessThan(0.2f), "client has From");
                Assert.That((bolt.To - to).Length(), Is.LessThan(0.2f), "client has To");
                Assert.That(bolt.From, Is.Not.EqualTo(Vector2.Zero), "From was actually networked, not left at the default");
                Assert.That(sparks, Is.GreaterThanOrEqualTo(2), "impact flash and sparks were networked to the client");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task GraspFinisherShockPiercesHardsuitArmor()
    {
        var ctx = await Setup();
        EntityUid boss = default, victim = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            victim = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var inventory = ctx.EntMan.System<InventorySystem>();
            var suit = ctx.EntMan.SpawnEntity("ClothingOuterHardsuitEngineering",
                ctx.EntMan.GetComponent<TransformComponent>(victim).Coordinates);
            Assert.That(inventory.TryEquip(victim, suit, "outerClothing", silent: true, force: true), "engineering hardsuit on (Shock 0.5)");

            var soft = ctx.EntMan.System<SoftCritSystem>();
            FixedPoint2 threshold;
            if (ctx.EntMan.TryGetComponent<SoftCritComponent>(victim, out var softComp)
                && soft.GetSoftCritThreshold((victim, softComp)) is { } s)
                threshold = s;
            else if (!ctx.EntMan.System<MobThresholdSystem>().TryGetThresholdForState(victim, MobState.Critical, out var crit))
                throw new AssertionException("the dummy has no crit threshold");
            else
                threshold = crit!.Value;

            var current = ctx.EntMan.GetComponent<DamageableComponent>(victim).TotalDamage;
            var want = threshold - 10;
            var add = want - current;
            if (add > 0)
            {
                var dmg = new DamageSpecifier();
                dmg.DamageDict.Add("Blunt", add);
                ctx.EntMan.System<DamageableSystem>().TryChangeDamage(victim, dmg, ignoreResistances: true, canMiss: false);
            }

            Combo(ctx, boss, victim, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), "finisher cinematic");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.8));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "finisher ended");
                // Without piercing, the hardsuit's Shock 0.5 would cut this to ~50.
                Assert.That(PartDmg(ctx, victim, BodyPartType.Chest, null, "Shock").Float(), Is.EqualTo(100f).Within(1.0f), "100 shock through the hardsuit, chest");
                Assert.That(PartDmg(ctx, victim, BodyPartType.Head, null, "Shock").Float(), Is.EqualTo(100f).Within(1.0f), "100 shock through the hardsuit, head");
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightningSpeedSlowsGunFireRateTwentyFiveTimes()
    {
        var ctx = await Setup();
        EntityUid boss = default, gunner = default, pistol = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            gunner = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float baseRate = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(gunner, true);
            pistol = ctx.EntMan.SpawnEntity("WeaponPistolMk58", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)));
            Assert.That(hands.TryPickupAnyHand(gunner, pistol, checkActionBlocker: false, animate: false), "picked up");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));

        TimeSpan nextFireBefore = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            baseRate = gun.FireRateModified;
            Assert.That(baseRate, Is.GreaterThan(0.1f), "pistol has a fire rate");

            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        var fired = false;
        TimeSpan now = default, nextFire = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(gunner), "gunner is in the field");
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            Assert.That(gun.FireRateModified, Is.EqualTo(baseRate * 0.04f).Within(0.02f), "FireRateModified is 25x slower");

            gun.NextFire = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<MeleeWeaponComponent>(pistol, out var melee))
                melee.NextAttack = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(pistol, out var chamber)
                && chamber.BoltClosed == false)
                gunSys.SetBoltClosed(pistol, chamber, true);
            var coords = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f));
            now = ctx.Pair.Server.ResolveDependency<IGameTiming>().CurTime;
            fired = gunSys.AttemptShoot(gunner, (pistol, gun), coords);
            nextFire = gun.NextFire;
        });
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(fired, Is.True, "the slowed gun still fired once");
            var interval = (nextFire - now).TotalSeconds;
            var expected = 1.0 / (baseRate * 0.04);
            Assert.That(interval, Is.EqualTo(expected).Within(expected * 0.25), $"NextFire is ~25x slower (got {interval:0.00}s, expected {expected:0.00}s)");
        });
        await ctx.Pair.CleanReturnAsync();
    }


    [Test]
    public async Task LightningSpeedGunsFireAtNormalRateAfterTheFieldEnds()
    {
        var ctx = await Setup();
        EntityUid boss = default, gunner = default, pistol = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            gunner = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float baseRate = 0;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(gunner, true);
            pistol = ctx.EntMan.SpawnEntity("WeaponPistolMk58", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)));
            Assert.That(hands.TryPickupAnyHand(gunner, pistol, checkActionBlocker: false, animate: false), "picked up");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            baseRate = gun.FireRateModified;
            Assert.That(baseRate, Is.GreaterThan(0.1f), "pistol has a fire rate");

            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(gunner), "gunner is in the field");
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            ctx.Pair.Server.System<SharedGunSystem>().RefreshModifiers((pistol, gun));
            Assert.That(gun.FireRateModified, Is.EqualTo(baseRate * 0.04f).Within(0.02f), "slowed while the field is up");

            // End the field immediately instead of waiting the full 10 s.
            var speed = ctx.EntMan.GetComponent<DragonRageLightningSpeedComponent>(boss);
            speed.End = ctx.Pair.Server.ResolveDependency<IGameTiming>().CurTime;
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));

        var fired = false;
        TimeSpan now = default, nextFire = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageLightningSpeedComponent>(boss), Is.False, "field ended");
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(gunner), Is.False, "gunner is no longer slowed");
            Assert.That(ctx.EntMan.HasComponent<DragonRageClockScaleComponent>(pistol), Is.False, "clock scale was released");

            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            Assert.That(gun.FireRateModified, Is.EqualTo(baseRate).Within(0.05f), "FireRateModified is back to normal");
            Assert.That(gun.BurstFireRateModified, Is.EqualTo(gun.BurstFireRate).Within(0.2f).Or.EqualTo(baseRate).Within(baseRate), "burst rate is not left dilated");
            // BurstCooldownModified should not stay stretched 25×.
            Assert.That(gun.BurstCooldownModified, Is.LessThan(gun.BurstCooldown * 2f + 0.5f), "burst cooldown was restored");

            gun.NextFire = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<MeleeWeaponComponent>(pistol, out var melee))
                melee.NextAttack = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(pistol, out var chamber)
                && chamber.BoltClosed == false)
                gunSys.SetBoltClosed(pistol, chamber, true);
            var coords = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f));
            now = ctx.Pair.Server.ResolveDependency<IGameTiming>().CurTime;
            fired = gunSys.AttemptShoot(gunner, (pistol, gun), coords);
            nextFire = gun.NextFire;
        });
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(fired, Is.True, "the gun fires after the field ends");
            var interval = (nextFire - now).TotalSeconds;
            var expected = 1.0 / baseRate;
            Assert.That(interval, Is.EqualTo(expected).Within(expected * 0.25), $"NextFire is real-time (got {interval:0.00}s, expected {expected:0.00}s)");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task LightningSpeedGunLeavingTheFieldEarlyRestoresFireRate()
    {
        var ctx = await Setup();
        EntityUid boss = default, gunner = default, pistol = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            gunner = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        float baseRate = 0;
        TimeSpan nextFireInField = default, nowInField = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(gunner, true);
            pistol = ctx.EntMan.SpawnEntity("WeaponPistolMk58", ctx.Map.GridCoords.Offset(new Vector2(3.5f, 0.5f)));
            Assert.That(hands.TryPickupAnyHand(gunner, pistol, checkActionBlocker: false, animate: false), "picked up");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            baseRate = gun.FireRateModified;

            var ev = new DragonRageLightningSpeedActionEvent();
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(gunner), "gunner is in the field");
            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            gun.NextFire = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<MeleeWeaponComponent>(pistol, out var melee))
                melee.NextAttack = TimeSpan.Zero;
            if (ctx.EntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(pistol, out var chamber)
                && chamber.BoltClosed == false)
                gunSys.SetBoltClosed(pistol, chamber, true);
            nowInField = ctx.Pair.Server.ResolveDependency<IGameTiming>().CurTime;
            gunSys.AttemptShoot(gunner, (pistol, gun), ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)));
            nextFireInField = gun.NextFire;
            Assert.That((nextFireInField - nowInField).TotalSeconds, Is.GreaterThan(1.0 / baseRate * 5), "NextFire was stretched in the field");

            // The gun leaves the field early: drop it. The gunner stays inside, still slowed.
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            Assert.That(hands.TryDrop(gunner, pistol, checkActionBlocker: false), "dropped");
        });
        await ctx.Pair.Server.WaitRunTicks(1);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            ctx.Xform.SetWorldPosition(pistol, new Vector2(40.5f, 0.5f));
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.4));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageLightningSpeedComponent>(boss), "field is still up");
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(gunner), "gunner is still slowed");
            Assert.That(ctx.EntMan.HasComponent<DragonRageSlowedComponent>(pistol), Is.False, "the dropped gun left the field");
            Assert.That(ctx.EntMan.HasComponent<DragonRageClockScaleComponent>(pistol), Is.False, "the gun's clock scale was released");

            var gunSys = ctx.Pair.Server.System<SharedGunSystem>();
            var gun = ctx.EntMan.GetComponent<GunComponent>(pistol);
            gunSys.RefreshModifiers((pistol, gun));
            Assert.That(gun.FireRateModified, Is.EqualTo(baseRate).Within(0.05f), "a gun that left early fires at the normal rate");

            // Remaining NextFire was compressed back to real time (not left 25× long).
            var now = ctx.Pair.Server.ResolveDependency<IGameTiming>().CurTime;
            var remaining = (gun.NextFire - now).TotalSeconds;
            var expectedRemaining = Math.Max(0, (nextFireInField - nowInField).TotalSeconds * 0.04 - (now - nowInField).TotalSeconds);
            // After 0.4 s real time, a 25×-stretched interval would still have many seconds left if unrestored.
            Assert.That(remaining, Is.LessThan(1.0 / baseRate * 3 + 0.3), $"NextFire remaining is not still stretched (got {remaining:0.00}s)");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DashGraspStillWorksOnASecondVictimAfterAFinisher()
    {
        var ctx = await Setup();
        EntityUid boss = default, first = default, second = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            boss = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            first = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            second = SpawnMob(ctx, new Vector2(5.5f, 0.5f));
            Grant(ctx, boss);
        });
        await ctx.Pair.Server.WaitRunTicks(2);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var soft = ctx.EntMan.System<SoftCritSystem>();
            FixedPoint2 threshold;
            if (ctx.EntMan.TryGetComponent<SoftCritComponent>(first, out var softComp)
                && soft.GetSoftCritThreshold((first, softComp)) is { } s)
                threshold = s;
            else if (!ctx.EntMan.System<MobThresholdSystem>().TryGetThresholdForState(first, MobState.Critical, out var crit))
                throw new AssertionException("the dummy has no crit threshold");
            else
                threshold = crit!.Value;

            var current = ctx.EntMan.GetComponent<DamageableComponent>(first).TotalDamage;
            var want = threshold - 10;
            var add = want - current;
            if (add > 0)
            {
                var dmg = new DamageSpecifier();
                dmg.DamageDict.Add("Blunt", add);
                ctx.EntMan.System<DamageableSystem>().TryChangeDamage(first, dmg, ignoreResistances: true, canMiss: false);
            }

            Combo(ctx, boss, first, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), "finisher on the first victim");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.8));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "finisher leftover is gone");
            Place(ctx, boss, new Vector2(3.5f, 0.5f));
            Place(ctx, second, new Vector2(5.5f, 0.5f));
            var ev = new DragonRageDashActionEvent { Target = ctx.Map.GridCoords.Offset(new Vector2(8.5f, 0.5f)) };
            ctx.EntMan.EventBus.RaiseLocalEvent(boss, ev);
            Assert.That(ev.Handled, "dash after a finisher");
            Assert.That(ctx.EntMan.TryGetComponent<DragonRageVariationPrimeComponent>(boss, out var prime)
                        && prime.Kind == DragonRageVariationKind.DashGrasp
                        && prime.Targets.Contains(second), "dash primes V1 on the second victim");
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Place(ctx, boss, new Vector2(4.5f, 0.5f));
            Place(ctx, second, new Vector2(5.5f, 0.5f));
            ctx.EntMan.RemoveComponent<StunnedComponent>(second);
            ctx.Xform.SetWorldRotation(boss, Angle.Zero);
            Combo(ctx, boss, second, ComboAttackType.Harm, ComboAttackType.Disarm, ComboAttackType.Harm, ComboAttackType.Grab);
            Assert.That(ctx.EntMan.HasComponent<DragonRageDashGraspCinematicComponent>(boss), "V1 walk starts after a finisher");
            Assert.That(ctx.EntMan.HasComponent<DragonRageFinisherCinematicComponent>(boss), Is.False, "it is V1, not another finisher");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    #endregion
}
