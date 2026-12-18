// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Content.Goobstation.Common.MartialArts;
using Content.Shared.Interaction.Events;
using Content.Shared.Alert;
using Content.Shared.FixedPoint;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat stage 3: «Стойкость» (the block's resource), the guard break (3 s stun + daze),
/// bare hands against weapons, and martial arts.
/// </summary>
[TestFixture]
public sealed class CombatStructureTest
{
    private const string Mob = "MobHuman";

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatBlockSystem Block = default!;
        public SharedTransformSystem Xform = default!;
        public SharedPhysicsSystem Physics = default!;
        public CombatStructureSystem Structure = default!;
        public TestMapData Map = default!;
    }

    private static async Task<Ctx> Setup()
    {
        var pair = await PoolManager.GetServerClient();
        var ctx = new Ctx
        {
            Pair = pair,
            EntMan = pair.Server.EntMan,
            Timing = pair.Server.Timing,
            Melee = pair.Server.System<SharedMeleeWeaponSystem>(),
            Block = pair.Server.System<CombatBlockSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
            Physics = pair.Server.System<SharedPhysicsSystem>(),
            Structure = pair.Server.System<CombatStructureSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();

        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -6; x <= 6; x++)
            {
                for (var y = -6; y <= 6; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset, string proto = Mob)
    {
        var uid = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        // The test map is a vacuum: low pressure deals Blunt damage.
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static FixedPoint2 Dmg(Ctx ctx, EntityUid uid, string type = "Blunt")
    {
        var dict = ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict;
        return dict.TryGetValue(type, out var v) ? v : FixedPoint2.Zero;
    }

    private static int Ticks(Ctx ctx, double seconds)
    {
        return (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);
    }

    private static void ScaleDensity(Ctx ctx, EntityUid uid, float factor)
    {
        var fixtures = ctx.EntMan.GetComponent<FixturesComponent>(uid);
        foreach (var (id, fixture) in fixtures.Fixtures)
        {
            ctx.Physics.SetDensity(uid, id, fixture, fixture.Density * factor, manager: fixtures);
        }
    }

    private static float Mass(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<PhysicsComponent>(uid).Mass;

    private static EntityUid GiveItem(Ctx ctx, EntityUid mob, string proto)
    {
        var hands = ctx.Pair.Server.System<SharedHandsSystem>();
        var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
        combat.SetInCombatMode(mob, false);
        var item = ctx.EntMan.SpawnEntity(proto, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        Assert.That(hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, $"pickup {proto}");
        combat.SetInCombatMode(mob, true);
        return item;
    }

    private static bool Swing(Ctx ctx, EntityUid user, EntityUid weapon, EntityUid target)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(weapon);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, weapon, melee, target);
    }

    private static TimeSpan PendingDuration(Ctx ctx, EntityUid weapon)
    {
        var w = ctx.EntMan.GetComponent<MeleeWindupComponent>(weapon);
        return w.WindupEnd - w.WindupStart;
    }

    /// <summary>Attacker at (0.5, y), defender at (1.5, y) facing it.</summary>
    private static (EntityUid Attacker, EntityUid Defender) SpawnFacing(Ctx ctx, float y = 0.5f)
    {
        var attacker = SpawnMob(ctx, new Vector2(0.5f, y));
        var defender = SpawnMob(ctx, new Vector2(1.5f, y));
        ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        ctx.Xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
        return (attacker, defender);
    }

    private static float AlertSeverity(Ctx ctx, EntityUid uid)
    {
        foreach (var alert in ctx.EntMan.GetComponent<AlertsComponent>(uid).Alerts.Values)
        {
            if (alert.Type == "CombatPoise")
                return alert.Severity ?? -1;
        }
        return -1;
    }

    [Test]
    public async Task MaxScalesWithMass()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var human = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            var diona = SpawnMob(ctx, new Vector2(2.5f, 0.5f), "MobDiona");
            var ginger = SpawnMob(ctx, new Vector2(-2.5f, 0.5f), "MobGingerbread");

            Assert.That(ctx.Structure.GetMax(human), Is.EqualTo(100f).Within(0.5f), $"human ({Mass(ctx, human)} kg)");
            var dionaExpected = Math.Clamp(100f * (1f + (Mass(ctx, diona) / 71.2f - 1f) * 1.25f), 50f, 200f);
            Assert.That(ctx.Structure.GetMax(diona), Is.EqualTo(dionaExpected).Within(0.01f), $"diona ({Mass(ctx, diona)} kg), clamp 50-200");
            Assert.That(dionaExpected, Is.GreaterThan(150f), "diona used to hit the old 150 cap; the new 200 cap must leave room");
            Assert.That(ctx.Structure.GetMax(ginger), Is.EqualTo(50f).Within(0.01f), $"gingerbread ({Mass(ctx, ginger)} kg) caps at -50 %");
            Assert.That(ctx.Structure.GetStructure(human), Is.EqualTo(ctx.Structure.GetMax(human)).Within(0.01f), "spawns full");

            // Formula: 100 x (1 + (m / 71.2 - 1) x 1.25): +20 % mass -> +25 %.
            var probe = SpawnMob(ctx, new Vector2(0.5f, 2.5f));
            ScaleDensity(ctx, probe, 71.2f * 1.2f / Mass(ctx, probe));
            Assert.That(ctx.Structure.GetMax(probe), Is.EqualTo(125f).Within(0.5f), "formula at 1.2 x baseline mass");

            // The upper clamp is 200 (was 150).
            ScaleDensity(ctx, probe, 71.2f * 4f / Mass(ctx, probe));
            Assert.That(ctx.Structure.GetMax(probe), Is.EqualTo(200f).Within(0.01f), "mass well above the formula caps at 200");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ArmedBlockDrainsFullHit()
    {
        var ctx = await Setup();
        EntityUid attA = default, def = default, attB = default, open = default, crowA = default, crowB = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (attA, def) = SpawnFacing(ctx);
            (attB, open) = SpawnFacing(ctx, 2.5f);
            crowA = GiveItem(ctx, attA, "Crowbar");
            crowB = GiveItem(ctx, attB, "Crowbar");
            GiveItem(ctx, def, "Crowbar");
            Assert.That(ctx.Block.TryStartBlock(def), Is.True);
        });
        // Past the parry window: a plain block (s4.5: crowbar 30 px -> 0.15 + 0.6 s window).
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.9));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, attA, crowA, def), Is.True);
            Assert.That(Swing(ctx, attB, crowB, open), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var full = Dmg(ctx, open).Float();
            var got = Dmg(ctx, def).Float();
            var reduction = ctx.EntMan.GetComponent<CombatBlockComponent>(def).WeaponReduction;
            Assert.That(full, Is.GreaterThan(0f));
            Assert.That(got, Is.EqualTo(full * (1f - reduction)).Within(0.3f), "armed block reduction");
            // The block spends structure on the whole hit, not only the share it absorbed.
            Assert.That(100f - ctx.Structure.GetStructure(def), Is.EqualTo(full).Within(0.3f), "structure drained != the full hit");
            // The crowbar's own stamina hit still lands (as on the open target); the block itself costs none.
            Assert.That(ctx.EntMan.GetComponent<StaminaComponent>(def).StaminaDamage,
                Is.LessThanOrEqualTo(ctx.EntMan.GetComponent<StaminaComponent>(open).StaminaDamage + 0.01f), "block cost stamina");
            Assert.That(AlertSeverity(ctx, def), Is.InRange(1, 9), "alert did not drop from full");
            Assert.That(AlertSeverity(ctx, open), Is.EqualTo(10), "full structure alert");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task RegeneratesAfterPause()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Assert.That(ctx.Structure.Drain(mob, 40f, null, out var broken), Is.EqualTo(40f).Within(0.01f));
            Assert.That(broken, Is.False);
        });
        var comp = ctx.EntMan.GetComponent<CombatStructureComponent>(mob);
        Assert.That(comp.RegenDelay, Is.EqualTo(TimeSpan.FromSeconds(5)));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 4.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Structure.GetStructure(mob), Is.EqualTo(60f).Within(0.01f), "regenerated during the pause"));

        // 5 s pause, then 5 per second (5 % of 100).
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Structure.GetStructure(mob), Is.EqualTo(70f).Within(0.6f), "regen rate"));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 6.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Structure.GetStructure(mob), Is.EqualTo(100f).Within(0.01f), "did not refill");
            Assert.That(AlertSeverity(ctx, mob), Is.EqualTo(10));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DrainGrowsWithBrute()
    {
        var ctx = await Setup();
        EntityUid att = default, def = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (att, def) = SpawnFacing(ctx);
            // The hit lands on a random part: its pain (a light shock, 50 at once) must not stun the blocker.
            ctx.EntMan.AddComponent<Content.Shared._Grit.Pain.PainImmuneComponent>(def); // Corvinella
            Assert.That(ctx.Structure.GetDrainMultiplier(def), Is.EqualTo(1f).Within(0.001f));

            // 60 Brute -> x1.2.
            var hurt = new DamageSpecifier();
            hurt.DamageDict["Blunt"] = FixedPoint2.New(60);
            ctx.Pair.Server.System<DamageableSystem>().TryChangeDamage(def, hurt, true);
            Assert.That(ctx.Structure.GetDrainMultiplier(def), Is.EqualTo(1.2f).Within(0.01f), "60 Brute is not x1.2");
            Assert.That(ctx.Block.TryStartBlock(def), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        var fist = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            fist = ctx.EntMan.GetComponent<MeleeWeaponComponent>(att).Damage.GetTotal().Float();
            Assert.That(Swing(ctx, att, att, def), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(100f - ctx.Structure.GetStructure(def), Is.EqualTo(fist * 1.2f).Within(0.1f), "drain not scaled by Brute");
            Assert.That(Dmg(ctx, def).Float(), Is.EqualTo(60f).Within(0.05f), "blocked fist still hurt");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZeroBreaksGuardStunsThreeSeconds()
    {
        var ctx = await Setup();
        EntityUid att = default, def = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (att, def) = SpawnFacing(ctx);
            // 2 left: the next 5 Blunt fist breaks the guard, the 3 it could not absorb go through.
            ctx.Structure.Drain(def, 98f, null, out _);
            Assert.That(ctx.Block.TryStartBlock(def), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, att, att, def), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3) + 1);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Structure.GetStructure(def), Is.EqualTo(0f).Within(0.01f), "structure not empty");
            Assert.That(Dmg(ctx, def).Float(), Is.EqualTo(3f).Within(0.05f), "overflow did not go through");
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(def), Is.True, "no stun at zero structure");
            Assert.That(ctx.EntMan.HasComponent<CombatDazedComponent>(def), Is.True, "no daze at zero structure");
            Assert.That(ctx.Block.IsBlocking(def), Is.False, "guard still up");
            Assert.That(AlertSeverity(ctx, def), Is.EqualTo(0), "empty alert");
            var daze = ctx.EntMan.GetComponent<CombatDazedComponent>(def);
            Assert.That((daze.EndTime - daze.StartTime).TotalSeconds, Is.EqualTo(3).Within(0.01));
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.6));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(def), Is.True, "stun shorter than 3 s");
            Assert.That(ctx.Structure.GetStructure(def), Is.EqualTo(0f).Within(0.01f), "regenerated while stunned");
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.6));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(def), Is.False, "stun longer than 3 s");
            Assert.That(ctx.EntMan.HasComponent<CombatDazedComponent>(def), Is.False, "daze longer than 3 s");
            Assert.That(ctx.Block.TryStartBlock(def), Is.False, "broken guard raised before recovering 25 %");
        });

        // After a break it refills twice as fast: 25 % in 2.5 s.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.7));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Structure.GetStructure(def), Is.GreaterThan(25f));
            Assert.That(ctx.Block.TryStartBlock(def), Is.True, "guard can't be raised after recovering");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>Crowbar against a defender that raises its guard just before the hit (inside the parry window).</summary>
    private static async Task<(EntityUid Attacker, EntityUid Defender, float Got, float Full)> WeaponIntoParryWindow(Ctx ctx, bool martialArt, bool armed)
    {
        EntityUid att = default, def = default, attB = default, open = default, crow = default, crowB = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (att, def) = SpawnFacing(ctx);
            (attB, open) = SpawnFacing(ctx, 2.5f);
            crow = GiveItem(ctx, att, "Crowbar");
            crowB = GiveItem(ctx, attB, "Crowbar");
            if (armed)
                GiveItem(ctx, def, "Crowbar");
            if (martialArt)
                Teach(ctx, def);
            Assert.That(Swing(ctx, att, crow, def), Is.True);
            Assert.That(Swing(ctx, attB, crowB, open), Is.True);
        });
        var windup = PendingDuration(ctx, crow).TotalSeconds;
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, windup - 0.08));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(def), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        var got = 0f;
        var full = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            got = Dmg(ctx, def).Float();
            full = Dmg(ctx, open).Float();
        });
        return (att, def, got, full);
    }

    [Test]
    public async Task BareHandsCantParryWeapon()
    {
        var ctx = await Setup();
        var (att, def, got, full) = await WeaponIntoParryWindow(ctx, martialArt: false, armed: false);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(def);
            Assert.That(block.BareHandsWeaponReduction, Is.EqualTo(0.2f));
            Assert.That(ctx.Block.IsStaggered(att), Is.False, "bare hands parried a crowbar");
            Assert.That(full, Is.GreaterThan(0f));
            Assert.That(got, Is.EqualTo(full * 0.8f).Within(0.3f), "bare hands should absorb 20 % of a weapon");
            Assert.That(100f - ctx.Structure.GetStructure(def), Is.EqualTo(full).Within(0.3f), "drain != the full hit");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task MartialArtParriesWeapon()
    {
        var ctx = await Setup();
        var (att, def, got, _) = await WeaponIntoParryWindow(ctx, martialArt: true, armed: false);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.HasMartialArt(def), Is.True);
            Assert.That(ctx.Block.IsStaggered(att), Is.True, "a martial artist could not parry a crowbar");
            Assert.That(got, Is.EqualTo(0f).Within(0.01f), "parried crowbar dealt damage");
            Assert.That(ctx.Structure.GetStructure(def), Is.EqualTo(100f).Within(0.01f), "a parry cost structure");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ArmedDefenderParriesWeapon()
    {
        var ctx = await Setup();
        var (att, _, got, _) = await WeaponIntoParryWindow(ctx, martialArt: false, armed: true);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(att), Is.True, "an armed defender could not parry");
            Assert.That(got, Is.EqualTo(0f).Within(0.01f));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockedMartialArtDoesNotCount()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            Assert.That(ctx.Block.HasMartialArt(mob), Is.False);
            Teach(ctx, mob);
            Assert.That(ctx.Block.HasMartialArt(mob), Is.True);
            ctx.EntMan.GetComponent<MartialArtsKnowledgeComponent>(mob).Blocked = true;
            Assert.That(ctx.Block.HasMartialArt(mob), Is.False, "a blocked art still counts");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>Seconds of regeneration since the break stun ended (negative while stunned).</summary>
    private static double SinceRegenStart(Ctx ctx, EntityUid uid)
    {
        return (ctx.Timing.CurTime - ctx.EntMan.GetComponent<CombatStructureComponent>(uid).RegenStart).TotalSeconds;
    }

    [Test]
    public async Task BrokenFastRegenStopsAtHalf()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        var comp = default(CombatStructureComponent)!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            comp = ctx.EntMan.GetComponent<CombatStructureComponent>(mob);
            Assert.That(comp.BrokenFastRegenThreshold, Is.EqualTo(0.5f));
            Assert.That(comp.BreakStun, Is.EqualTo(TimeSpan.FromSeconds(3)));
            ctx.Structure.Drain(mob, 1000f, null, out var broken);
            Assert.That(broken, Is.True, "drain to zero did not break");
        });

        // Past 50 % the server rebases RegenStart, so time is measured from the break's own regen start.
        var regenStart = TimeSpan.Zero;
        await ctx.Pair.Server.WaitPost(() => regenStart = comp.RegenStart);
        double SinceBreakRegen() => (ctx.Timing.CurTime - regenStart).TotalSeconds;

        async Task WaitSinceRegen(double seconds)
        {
            var left = seconds - SinceBreakRegen();
            if (left > 0)
                await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, left));
        }

        // 3 s: the stun ends, structure still 0.
        await WaitSinceRegen(-0.1);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Structure.GetFraction(mob), Is.EqualTo(0f).Within(0.001f), "regenerated during the stun"));

        // 3 + 2.5 s: 25 %, the guard can be raised again.
        await WaitSinceRegen(2.5);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(SinceBreakRegen(), Is.EqualTo(2.5).Within(0.05));
            Assert.That(ctx.Structure.GetFraction(mob), Is.EqualTo(0.25f).Within(0.01f), "fast regen to 25 %");
            Assert.That(ctx.Structure.CanRaiseGuard(mob), Is.True, "guard can't be raised at 25 %");
        });

        // 3 + 5 s: 50 %.
        await WaitSinceRegen(5.0);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(SinceBreakRegen(), Is.EqualTo(5.0).Within(0.05));
            Assert.That(ctx.Structure.GetFraction(mob), Is.EqualTo(0.5f).Within(0.01f), "fast regen to 50 %");
        });

        // Past 50 % the break is over.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(comp.Broken, Is.False, "Broken not cleared past 50 %"));

        // 3 + 10 s: 75 %, not 100 % (normal 5 %/s above 50 %).
        await WaitSinceRegen(10.0);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(SinceBreakRegen(), Is.EqualTo(10.0).Within(0.05));
            Assert.That(ctx.Structure.GetFraction(mob), Is.EqualTo(0.75f).Within(0.01f), "normal regen above 50 %");
        });

        // 3 + 15 s: 100 %.
        await WaitSinceRegen(15.0);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(SinceBreakRegen(), Is.EqualTo(15.0).Within(0.05));
            Assert.That(ctx.Structure.GetFraction(mob), Is.EqualTo(1f).Within(0.001f), "not full at 18 s");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task DrainAfterBrokenRecoveryRegeneratesNormally()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        var comp = default(CombatStructureComponent)!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            comp = ctx.EntMan.GetComponent<CombatStructureComponent>(mob);
            ctx.Structure.Drain(mob, 1000f, null, out var broken);
            Assert.That(broken, Is.True);
        });

        // Recover to about 60 %: 3 s stun + 5 s fast (to 50 %) + 2 s normal.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 10.0));
        var before = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            before = ctx.Structure.GetFraction(mob);
            Assert.That(before, Is.GreaterThan(0.5f).And.LessThan(0.75f), "not recovered past 50 %");
            ctx.Structure.Drain(mob, 10f, null, out var broken);
            Assert.That(broken, Is.False);
            Assert.That(comp.Broken, Is.False, "a hit after recovering past 50 % kept Broken");
        });

        var afterHit = 0f;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            afterHit = ctx.Structure.GetStructure(mob);
            Assert.That(afterHit, Is.EqualTo(before * 100f - 10f).Within(0.6f), "drain amount");
        });

        // 5 s pause.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 4.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Structure.GetStructure(mob), Is.EqualTo(afterHit).Within(0.01f), "regenerated during the pause"));

        // Then normal 5 %/s: 2 s -> +10.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var elapsed = SinceRegenStart(ctx, mob);
            Assert.That(elapsed, Is.EqualTo(2.0).Within(0.1));
            Assert.That(ctx.Structure.GetStructure(mob), Is.EqualTo(afterHit + 5f * (float) elapsed).Within(0.3f), "not normal regen after the hit");
            Assert.That(comp.Broken, Is.False);
        });
        await ctx.Pair.CleanReturnAsync();
    }

    private static readonly EntProtoId CqcManual = "CQCManual";

    /// <summary>Teaches a combo martial art (CQC) the way a player learns it: reading the manual.</summary>
    private static void Teach(Ctx ctx, EntityUid uid)
    {
        var book = ctx.EntMan.SpawnEntity(CqcManual, ctx.EntMan.GetComponent<TransformComponent>(uid).Coordinates);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        var ev = new UseInHandEvent(uid);
        ctx.EntMan.EventBus.RaiseLocalEvent(book, ev);
        Assert.That(ctx.EntMan.HasComponent<MartialArtsKnowledgeComponent>(uid), Is.True, "CQC not learned");
    }
}
