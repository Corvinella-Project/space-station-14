// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Grit.Common.Input;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Content.Shared.Weapons.Melee;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat system foundation: block, parry, stagger, wind-up, keybind.
/// </summary>
[TestFixture]
public sealed class CombatFoundationTest
{
    private const string Mob = "MobHuman";

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public SharedTransformSystem Xform = default!;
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
            Windup = pair.Server.System<CombatWindupSystem>(),
            Block = pair.Server.System<CombatBlockSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();

        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -4; x <= 4; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    /// <summary>Spawns attacker at (0,0) and defender at (1,0). Defender faces the attacker unless <paramref name="facingAway"/>.</summary>
    private static async Task<(EntityUid Attacker, EntityUid Defender)> SpawnPair(Ctx ctx, bool facingAway = false, float y = 0f)
    {
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = ctx.EntMan.SpawnEntity(Mob, ctx.Map.GridCoords.Offset(new Vector2(0.5f, 0.5f + y)));
            CombatTestTiming.LegacyAll(ctx.EntMan);
            defender = ctx.EntMan.SpawnEntity(Mob, ctx.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f + y)));
            CombatTestTiming.LegacyAll(ctx.EntMan);
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);
            // Blocking works only in combat mode.
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(defender, true);

            // The test map is a vacuum: low pressure deals Blunt damage, which would muddy the punch numbers.
            ctx.EntMan.RemoveComponent<BarotraumaComponent>(attacker);
            ctx.EntMan.RemoveComponent<BarotraumaComponent>(defender);

            // Attacker is to the west (-X) of the defender.
            var face = facingAway ? new Vector2(1f, 0f) : new Vector2(-1f, 0f);
            ctx.Xform.SetWorldRotation(defender, face.ToWorldAngle());
            ctx.Xform.SetWorldRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        return (attacker, defender);
    }

    /// <summary>Blunt only: the test map has no air, so mobs also take asphyxiation damage.</summary>
    private static FixedPoint2 Damage(Ctx ctx, EntityUid uid)
    {
        var dict = ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict;
        return dict.TryGetValue("Blunt", out var blunt) ? blunt : FixedPoint2.Zero;
    }

    private static float Stamina(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.GetComponent<StaminaComponent>(uid).StaminaDamage;
    }

    private static float Structure(Ctx ctx, EntityUid uid)
    {
        return ctx.Pair.Server.System<CombatStructureSystem>().GetStructure(uid);
    }

    private static int Ticks(Ctx ctx, double seconds)
    {
        return (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);
    }

    /// <summary>Punches with fists. Returns whether the attack was accepted.</summary>
    private static async Task<bool> Punch(Ctx ctx, EntityUid attacker, EntityUid defender)
    {
        var ok = false;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            ok = ctx.Melee.AttemptLightAttack(attacker, attacker, melee, defender);
        });
        return ok;
    }

    private static TimeSpan Windup(Ctx ctx, EntityUid attacker)
    {
        return ctx.EntMan.GetComponent<MeleeWindupComponent>(attacker).LightWindup;
    }

    [Test]
    public async Task KeybindExists()
    {
        await using var pair = await PoolManager.GetServerClient();
        var input = pair.Client.ResolveDependency<IInputManager>();

        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(input.TryGetKeyBinding(CombatKeyFunctions.CombatBlock, out var block), Is.True, "«Блок» has no default binding");
            Assert.That(block!.BaseKey, Is.EqualTo(Keyboard.Key.F));
            Assert.That(block.Mod1, Is.EqualTo(Keyboard.Key.Unknown));
            Assert.That(block.BindingType, Is.EqualTo(KeyBindingType.State), "block is held");

            // F is shared with flip (their original key); Block must be offered F first
            // so that in combat mode it consumes the key.
            foreach (var function in new[] { ContentKeyFunctions.FlipObject })
            {
                Assert.That(input.TryGetKeyBinding(function, out var other), Is.True);
                Assert.That(other!.BaseKey, Is.EqualTo(Keyboard.Key.F), $"{function} moved off F");
                Assert.That(other.Mod1, Is.EqualTo(Keyboard.Key.Unknown));
                Assert.That(block.Priority, Is.GreaterThan(other.Priority), $"Block is not offered F before {function}");
            }

            // «Пинок»: Shift+LMB, offered before examine (which keeps Shift+LMB outside combat mode).
            Assert.That(input.TryGetKeyBinding(CombatKeyFunctions.CombatKick, out var kick), Is.True, "«Пинок» has no default binding");
            Assert.That(kick!.BaseKey, Is.EqualTo(Keyboard.Key.MouseLeft));
            Assert.That(kick.Mod1, Is.EqualTo(Keyboard.Key.Shift));
            Assert.That(input.TryGetKeyBinding(ContentKeyFunctions.ExamineEntity, out var examine), Is.True);
            Assert.That(examine!.BaseKey, Is.EqualTo(Keyboard.Key.MouseLeft), "examine moved off Shift+LMB");
            Assert.That(examine.Mod1, Is.EqualTo(Keyboard.Key.Shift));
            Assert.That(kick.Priority, Is.GreaterThan(examine.Priority), "Kick is not offered Shift+LMB before examine");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WindupDelaysDamage()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var windup = Windup(ctx, attacker);
        Assert.That(windup.TotalSeconds, Is.InRange(0.3, 0.4), "fist wind-up default");

        Assert.That(await Punch(ctx, attacker, defender), Is.True);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.True);
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "damage landed at wind-up start");
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, windup.TotalSeconds) - 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "damage landed before the wind-up ended"));

        await ctx.Pair.Server.WaitRunTicks(6);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            Assert.That(Damage(ctx, defender), Is.GreaterThan(FixedPoint2.Zero), "punch never landed");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task WindupMissesIfTargetLeaves()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        Assert.That(await Punch(ctx, attacker, defender), Is.True);

        await ctx.Pair.Server.WaitPost(() =>
            ctx.Xform.SetCoordinates(defender, ctx.Map.GridCoords.Offset(new Vector2(4f, 4f))));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, Windup(ctx, attacker).TotalSeconds) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "hit resolved against where the target was"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockStopsFrontAndBehind()
    {
        var ctx = await Setup();
        var (attackerA, front) = await SpawnPair(ctx);
        var (attackerB, behind) = await SpawnPair(ctx, facingAway: true, y: 2f);

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(front), Is.True);
            Assert.That(ctx.Block.TryStartBlock(behind), Is.True);
            Assert.That(ctx.Block.IsInFrontArc(front, attackerA, 120f), Is.True);
            Assert.That(ctx.Block.IsInFrontArc(behind, attackerB, 120f), Is.False);
        });

        // Let the parry window pass: a plain block.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        var staminaBefore = Stamina(ctx, front);
        var structureBefore = Structure(ctx, front);

        Assert.That(await Punch(ctx, attackerA, front), Is.True);
        Assert.That(await Punch(ctx, attackerB, behind), Is.True);
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, Windup(ctx, attackerA).TotalSeconds) + 3);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Damage(ctx, front), Is.EqualTo(FixedPoint2.Zero), "fist from the front got through a block");
            // Stage 3: the block spends «Стойкость», not stamina: the 5 Blunt fist it absorbed.
            Assert.That(Stamina(ctx, front), Is.EqualTo(staminaBefore).Within(0.01f), "blocking still costs stamina");
            Assert.That(structureBefore - Structure(ctx, front), Is.EqualTo(5f).Within(0.05f), "block drained the wrong structure");
            Assert.That(ctx.EntMan.HasComponent<CombatStaggeredComponent>(attackerA), Is.False, "a late block parried");
            Assert.That(Damage(ctx, behind), Is.EqualTo(FixedPoint2.Zero), "block missed a hit from behind");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockReducesWeaponDamage()
    {
        var ctx = await Setup();
        var (attackerA, blocked) = await SpawnPair(ctx);
        var (attackerB, open) = await SpawnPair(ctx, y: 2f);

        EntityUid crowbarA = default, crowbarB = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
            combat.SetInCombatMode(attackerA, false);
            combat.SetInCombatMode(attackerB, false);
            crowbarA = ctx.EntMan.SpawnEntity("Crowbar", ctx.EntMan.GetComponent<TransformComponent>(attackerA).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            crowbarB = ctx.EntMan.SpawnEntity("Crowbar", ctx.EntMan.GetComponent<TransformComponent>(attackerB).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            Assert.That(hands.TryPickupAnyHand(attackerA, crowbarA, checkActionBlocker: false), Is.True, "pickup A");
            Assert.That(hands.TryPickupAnyHand(attackerB, crowbarB, checkActionBlocker: false), Is.True, "pickup B");
            combat.SetInCombatMode(attackerA, true);
            combat.SetInCombatMode(attackerB, true);
            // Stage 3: an armed defender blocks a weapon normally (bare hands would absorb only 20 %).
            combat.SetInCombatMode(blocked, false);
            var shield = ctx.EntMan.SpawnEntity("Crowbar", ctx.EntMan.GetComponent<TransformComponent>(blocked).Coordinates);
            CombatTestTiming.LegacyAll(ctx.EntMan);
            Assert.That(hands.TryPickupAnyHand(blocked, shield, checkActionBlocker: false), Is.True, "pickup defender");
            combat.SetInCombatMode(blocked, true);
            ctx.Block.TryStartBlock(blocked);
        });
        // Past the parry window.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.9));

        await ctx.Pair.Server.WaitPost(() =>
        {
            ctx.EntMan.GetComponent<MeleeWeaponComponent>(crowbarA).NextAttack = TimeSpan.Zero;
            ctx.EntMan.GetComponent<MeleeWeaponComponent>(crowbarB).NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attackerA);
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attackerB);
            Assert.That(ctx.Melee.AttemptLightAttack(attackerA, crowbarA, ctx.EntMan.GetComponent<MeleeWeaponComponent>(crowbarA), blocked), Is.True);
            Assert.That(ctx.Melee.AttemptLightAttack(attackerB, crowbarB, ctx.EntMan.GetComponent<MeleeWeaponComponent>(crowbarB), open), Is.True);
        });
        // Stage 2: weapons are wound up too.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, ctx.EntMan.GetComponent<MeleeWindupComponent>(crowbarA).LightWindup.TotalSeconds) + 3);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var reduction = ctx.EntMan.GetComponent<CombatBlockComponent>(blocked).WeaponReduction;
            var full = Damage(ctx, open).Float();
            var got = Damage(ctx, blocked).Float();
            Assert.That(full, Is.GreaterThan(0f));
            Assert.That(got, Is.GreaterThan(0f), "weapon was fully negated");
            Assert.That(got, Is.EqualTo(full * (1f - reduction)).Within(0.6f), "weapon block reduction");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryWindowAndStagger()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
        Assert.That(block.ParryWindow, Is.EqualTo(TimeSpan.FromSeconds(0.2)));

        var windup = Windup(ctx, attacker);
        Assert.That(await Punch(ctx, attacker, defender), Is.True);

        // Raise the guard ~0.08 s before the punch lands: inside the 0.2 s window.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, windup.TotalSeconds - 0.08));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.12));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "parried hit dealt damage");
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "parry did not stagger the attacker");
            Assert.That(Stamina(ctx, attacker), Is.GreaterThan(0f), "parry dealt no stamina damage to the attacker");
            Assert.That(Stamina(ctx, defender), Is.EqualTo(0f).Within(0.01f), "a parry should cost the defender nothing");
            Assert.That(Structure(ctx, defender), Is.EqualTo(100f).Within(0.01f), "a parry should cost no structure");

            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(attacker);
            Assert.That(move.CurrentSprintSpeed, Is.LessThan(move.BaseSprintSpeed), "staggered attacker is not slowed");
        });

        // Staggered: can't attack.
        Assert.That(await Punch(ctx, attacker, defender), Is.False, "staggered attacker could attack");

        // Stagger wears off.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, block.ParryStagger.TotalSeconds + 0.1));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Block.IsStaggered(attacker), Is.False));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryWindowExpires()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var windup = Windup(ctx, attacker);

        Assert.That(await Punch(ctx, attacker, defender), Is.True);
        // Guard up 0.25 s before landing: outside 0.2 s -> plain block, no stagger.
        await ctx.Pair.Server.WaitRunTicks(Math.Max(1, Ticks(ctx, windup.TotalSeconds - 0.25)));
        await ctx.Pair.Server.WaitPost(() => ctx.Block.TryStartBlock(defender));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.35));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(attacker), Is.False, "parry outside the window");
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "fist got through a block");
            Assert.That(Stamina(ctx, defender), Is.EqualTo(0f).Within(0.01f), "plain block should not cost stamina");
            Assert.That(Structure(ctx, defender), Is.LessThan(100f), "plain block should cost structure");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParrySpamHasCooldown()
    {
        var ctx = await Setup();
        var (_, defender) = await SpawnPair(ctx);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            Assert.That(block.ParryWindowEnd, Is.GreaterThan(ctx.Timing.CurTime), "first block has no parry window");
            ctx.Block.StopBlock(defender);
            // s4.2: a block can't be raised again for 1 s after it ends, so no parry spam either.
            Assert.That(ctx.Block.TryStartBlock(defender), Is.False, "re-raised the block during its cooldown");
            Assert.That(block.Blocking, Is.False);
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.9));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(ctx.Block.TryStartBlock(defender), Is.False, "block cooldown shorter than 1 s"));

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True, "block still refused after 1 s");
            Assert.That(block.ParryWindowEnd, Is.GreaterThan(ctx.Timing.CurTime), "no parry window after the cooldown");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockPreventsAttackingAndSlows()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);

        await ctx.Pair.Server.WaitPost(() => ctx.Block.TryStartBlock(attacker));
        await ctx.Pair.Server.WaitRunTicks(2);

        Assert.That(await Punch(ctx, attacker, defender), Is.False, "attacked while blocking");
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Windup.IsWindingUp(attacker), Is.False);
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(attacker);
            Assert.That(move.CurrentSprintSpeed, Is.LessThan(move.BaseSprintSpeed), "blocking does not slow");
        });

        // Raising the guard mid wind-up is a feint: the strike is cancelled.
        await ctx.Pair.Server.WaitPost(() => ctx.Block.StopBlock(attacker));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.1)); // the block cooldown
        Assert.That(await Punch(ctx, attacker, defender), Is.True);
        await ctx.Pair.Server.WaitPost(() => ctx.Block.TryStartBlock(attacker));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, Windup(ctx, attacker).TotalSeconds) + 3);
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Damage(ctx, defender), Is.EqualTo(FixedPoint2.Zero), "feinted strike still landed"));

        await ctx.Pair.CleanReturnAsync();
    }
}
