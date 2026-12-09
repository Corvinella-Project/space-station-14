// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Shared.Interaction.Events;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Alert;
using Content.Shared.Bed.Sleep;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Gravity;
using Content.Shared.Inventory;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat s4.2: block / dodge cooldowns, a guard stops shoves, hits on a guard don't feed combos,
/// .
/// </summary>
[TestFixture]
public sealed class CombatS42Test
{
    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public CombatDodgeSystem Dodge = default!;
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
            Dodge = pair.Server.System<CombatDodgeSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();
        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -8; x <= 8; x++)
            {
                for (var y = -8; y <= 12; y++)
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

    private static float Total(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

    private static float Stamina(Ctx ctx, EntityUid uid) => ctx.EntMan.GetComponent<StaminaComponent>(uid).StaminaDamage;

    private static int Ticks(Ctx ctx, double seconds) => (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);

    private static void Aim(Ctx ctx, EntityUid user, TargetBodyPart part)
    {
        ctx.EntMan.EnsureComponent<TargetingComponent>(user).Target = part;
    }

    private static void Face(Ctx ctx, EntityUid uid, Vector2 dir) => ctx.Xform.SetLocalRotation(uid, dir.ToWorldAngle());

    /// <summary>Puts the target back next to the attacker and stops it (hits and shoves push it away).</summary>
    private static void Place(Ctx ctx, EntityUid target, Vector2 offset)
    {
        ctx.Xform.SetCoordinates(target, ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedPhysicsSystem>().SetLinearVelocity(target, Vector2.Zero);
    }

    private static bool Punch(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        melee!.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, weaponUid, melee, target);
    }

    private static bool Power(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out _, out var melee), Is.True);
        melee!.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Windup.TryStartPowerAttack(user, ctx.EntMan.GetComponent<TransformComponent>(target).Coordinates, target);
    }

    private static List<ComboAttackType> Combo(Ctx ctx, EntityUid uid) =>
        ctx.EntMan.TryGetComponent<CanPerformComboComponent>(uid, out var c) ? c.LastAttacks : new List<ComboAttackType>();

    #region Cooldowns

    [Test]
    public async Task DodgeCooldownIsOneSecondAfterTheWindow()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        await ctx.Pair.Server.WaitPost(() => mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(5);

        TimeSpan start = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Dodge.TryDodge(mob), Is.True);
            start = ctx.Timing.CurTime;
            var dodge = ctx.EntMan.GetComponent<CombatDodgeComponent>(mob);
            Assert.That(dodge.Cooldown.TotalSeconds, Is.EqualTo(1).Within(0.001));
            Assert.That((dodge.NextDodge - start).TotalSeconds, Is.EqualTo(1.3).Within(0.001), "not 1 s from the end of the 0.3 s window");
            Assert.That(ctx.Dodge.TryDodge(mob), Is.False, "dodge spam");
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.2));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Dodge.TryDodge(mob), Is.False, "dodge back before 1.3 s"));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.15));
        await ctx.Pair.Server.WaitAssertion(() => Assert.That(ctx.Dodge.TryDodge(mob), Is.True, "dodge not back after 1.3 s"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockCooldownAfterGuardBreak()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        await ctx.Pair.Server.WaitPost(() => mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f)));
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var block = ctx.EntMan.GetComponent<CombatBlockComponent>(mob);
            Assert.That(block.BlockCooldown.TotalSeconds, Is.EqualTo(1).Within(0.001));
            Assert.That(ctx.Block.TryStartBlock(mob), Is.True);
            ctx.Block.StopBlock(mob);
            Assert.That((block.NextBlock - ctx.Timing.CurTime).TotalSeconds, Is.EqualTo(1).Within(0.001), "cooldown is not counted from the release");
            Assert.That(ctx.Block.TryStartBlock(mob), Is.False);
        });

        // Dropped by leaving combat mode: the cooldown starts too.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.05));
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(mob), Is.True);
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(mob, false);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(mob, true);
            Assert.That(ctx.Block.IsBlocking(mob), Is.False);
            Assert.That(ctx.Block.TryStartBlock(mob), Is.False, "no cooldown after a dropped block");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

    #region Guard vs shoves / combos

    [Test]
    public async Task GuardStopsShove()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Face(ctx, defender, new Vector2(-1f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        float structureBefore = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            structureBefore = ctx.Pair.Server.System<CombatStructureSystem>().GetStructure(defender);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3)); // past the parry window: a plain held guard
        await ctx.Pair.Server.WaitPost(() =>
        {
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            Assert.That(ctx.Melee.AttemptDisarmAttack(attacker, attacker, melee, defender), Is.True, "shove refused");
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.7));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Stamina(ctx, defender), Is.EqualTo(0f).Within(0.01f), "shove stamina went through the guard");
            Assert.That(ctx.Pair.Server.System<CombatStructureSystem>().GetStructure(defender), Is.LessThan(structureBefore), "shove block cost no «Стойкость»");
            Assert.That(Combo(ctx, attacker), Is.Empty, "blocked shove advanced a combo");
            Assert.That(ctx.Block.IsBlocking(defender), Is.True);
            ctx.Block.StopBlock(defender);
        });

        // Without the guard the shove hurts stamina.
        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, defender, new Vector2(1.5f, 0.5f));
            var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(attacker);
            melee.NextAttack = TimeSpan.Zero;
            ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
            Assert.That(ctx.Melee.AttemptDisarmAttack(attacker, attacker, melee, defender), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.7));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Stamina(ctx, defender), Is.GreaterThan(1f), "unblocked shove did no stamina damage"));

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HitsOnGuardDontFeedCombos()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            Teach(ctx, attacker);
            Face(ctx, defender, new Vector2(-1f, 0f));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(defender), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.3));
        for (var i = 0; i < 2; i++)
        {
            await ctx.Pair.Server.WaitPost(() =>
            {
                Place(ctx, defender, new Vector2(1.5f, 0.5f));
                Assert.That(Punch(ctx, attacker, defender), Is.True);
            });
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        }

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Combo(ctx, attacker), Is.Empty, "a blocked hit advanced the combo");
            ctx.Block.StopBlock(defender);
        });

        await ctx.Pair.Server.WaitPost(() =>
        {
            Place(ctx, defender, new Vector2(1.5f, 0.5f));
            Assert.That(Punch(ctx, attacker, defender), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.5));
        await ctx.Pair.Server.WaitAssertion(() =>
            Assert.That(Combo(ctx, attacker), Is.EqualTo(new List<ComboAttackType> { ComboAttackType.Harm }), "a clean hit did not advance the combo"));

        await ctx.Pair.CleanReturnAsync();
    }

    #endregion

}
