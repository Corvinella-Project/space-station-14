// SPDX-License-Identifier: AGPL-3.0-or-later


using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Combat s4.5: weapon length from the sprite (block efficiency against a longer weapon, a longer parry window), the
/// counter after a base-window parry (disarm on a hit at the weapon hand, hard grab, knockdown shove without dropping),
/// melee always hits the aimed part.
/// </summary>
[TestFixture]
public sealed class CombatS45Test
{
    private static readonly string[] CommonWeapons =
    {
        "CombatKnife", "KitchenKnife", "SurvivalKnife", "ThrowingKnife", "ButchCleaver", "Screwdriver", "Wrench", "Crowbar",
        "Stunbaton", "Truncheon", "Machete", "Cutlass", "CaptainSabre", "Katana", "Claymore", "EnergySword",
        "BaseBallBat", "FireAxe", "Spear", "Pickaxe", "Shovel",
    };

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public SharedTransformSystem Xform = default!;
        public SharedBodySystem Body = default!;
        public SharedHandsSystem Hands = default!;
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
            Body = pair.Server.System<SharedBodySystem>(),
            Hands = pair.Server.System<SharedHandsSystem>(),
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
        ctx.EntMan.EnsureComponent<MeleeWindupExemptComponent>(uid); // attacks resolve at once
        return uid;
    }

    /// <summary>Attacker at x 0.5 facing +x, defender at x 1.5 facing it.</summary>
    private static async Task<(EntityUid attacker, EntityUid defender)> SpawnPair(Ctx ctx)
    {
        EntityUid attacker = default, defender = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            ctx.Xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
            ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        return (attacker, defender);
    }

    private static EntityUid Give(Ctx ctx, EntityUid mob, string proto)
    {
        var item = ctx.EntMan.SpawnEntity(proto, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        Assert.That(ctx.Hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, $"could not pick up {proto}");
        return item;
    }

    private static void Ready(Ctx ctx, EntityUid user)
    {
        if (ctx.Melee.TryGetWeapon(user, out _, out var weapon))
            weapon.NextAttack = TimeSpan.Zero;
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(user).NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        ctx.EntMan.RemoveComponent<CombatPowerCooldownComponent>(user);
        ctx.EntMan.RemoveComponent<CombatStaggeredComponent>(user);
    }

    private static bool Hit(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        return ctx.Melee.AttemptLightAttack(user, weaponUid, melee!, target);
    }

    private static bool Shove(Ctx ctx, EntityUid user, EntityUid target)
    {
        Assert.That(ctx.Melee.TryGetWeapon(user, out var weaponUid, out var melee), Is.True);
        return ctx.Melee.AttemptDisarmAttack(user, weaponUid, melee!, target);
    }

    private static void Aim(Ctx ctx, EntityUid user, TargetBodyPart part) => ctx.EntMan.EnsureComponent<TargetingComponent>(user).Target = part;

    /// <summary>
    /// The defender (holding <paramref name="defenderWeapon"/>) raises its guard and the attacker (holding
    /// <paramref name="attackerWeapon"/>) swings into it after <paramref name="delayTicks"/>. Returns the attacker's weapon.
    /// </summary>
    private static async Task<EntityUid> Parry(Ctx ctx, EntityUid attacker, EntityUid defender, string attackerWeapon, string defenderWeapon, int delayTicks = 0)
    {
        EntityUid weapon = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            weapon = Give(ctx, attacker, attackerWeapon);
            Give(ctx, defender, defenderWeapon);
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
        });
        if (delayTicks > 0)
            await ctx.Pair.Server.WaitRunTicks(delayTicks);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Hit(ctx, attacker, defender), Is.True);
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "not parried");
            Assert.That(ctx.Windup.HasCounter(defender), Is.True, "the parry armed no counter");
            ctx.Block.StopBlock(defender);
            Ready(ctx, defender);
        });
        return weapon;
    }

    private static bool AttackerSide(Ctx ctx, EntityUid attacker, EntityUid weapon)
    {
        if (ctx.Windup.GetHeldOnSide(attacker, true) == weapon)
            return true;
        Assert.That(ctx.Windup.GetHeldOnSide(attacker, false), Is.EqualTo(weapon));
        return false;
    }

    [Test]
    public async Task CounterAtWeaponHandDisarms()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var katana = await Parry(ctx, attacker, defender, "Katana", "CombatKnife");
        await ctx.Pair.Server.WaitPost(() =>
        {
            var counter = ctx.EntMan.GetComponent<CombatCounterComponent>(defender);
            Assert.That(counter.DisarmTarget, Is.EqualTo(attacker));
            Assert.That(counter.DisarmWeapon, Is.EqualTo(katana));

            // First a counter at the OTHER hand: hits, nothing falls, the counter is used up.
            var left = AttackerSide(ctx, attacker, katana);
            Aim(ctx, defender, left ? TargetBodyPart.RightHand : TargetBodyPart.LeftHand);
            Assert.That(Hit(ctx, defender, attacker), Is.True);
            Assert.That(ctx.Windup.GetHeldOnSide(attacker, left), Is.EqualTo(katana), "a counter at the empty hand disarmed");
            Assert.That(ctx.Windup.HasCounter(defender), Is.False);
        });
        // A new parry after the parry / block cooldowns; this time the counter goes for the arm holding the katana.
        await ctx.Pair.Server.WaitRunTicks((int) Math.Ceiling(1.6 / ctx.Timing.TickPeriod.TotalSeconds));
        await ctx.Pair.Server.WaitPost(() =>
        {
            ctx.Xform.SetCoordinates(attacker, ctx.Map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            ctx.Xform.SetCoordinates(defender, ctx.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
            Ready(ctx, attacker);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            Assert.That(Hit(ctx, attacker, defender), Is.True);
            Assert.That(ctx.Block.IsStaggered(attacker), Is.True, "second swing not parried");
            ctx.Block.StopBlock(defender);
            Ready(ctx, defender);

            var left = AttackerSide(ctx, attacker, katana);
            Aim(ctx, defender, left ? TargetBodyPart.LeftArm : TargetBodyPart.RightArm);
            Assert.That(Hit(ctx, defender, attacker), Is.True);
            Assert.That(ctx.Hands.IsHolding(attacker, katana), Is.False, "the counter at the weapon arm did not disarm");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task CounterShoveKnocksDownWithoutDropping()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var katana = await Parry(ctx, attacker, defender, "Katana", "CombatKnife");
        await ctx.Pair.Server.WaitPost(() =>
        {
            Aim(ctx, defender, AttackerSide(ctx, attacker, katana) ? TargetBodyPart.LeftHand : TargetBodyPart.RightHand); // even at the weapon hand
            Assert.That(Shove(ctx, defender, attacker), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(3);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Pair.Server.System<StandingStateSystem>().IsDown(attacker), Is.True, "the counter shove did not knock down");
            Assert.That(ctx.EntMan.HasComponent<StunnedComponent>(attacker), Is.True, "the counter shove did not stun");
            Assert.That(ctx.Hands.IsHolding(attacker, katana), Is.True, "the counter shove dropped the weapon");
            Assert.That(ctx.Windup.HasCounter(defender), Is.False, "the counter shove kept the counter");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task MeleeAlwaysHitsTheAimedPart()
    {
        var ctx = await Setup();
        var (attacker, target) = await SpawnPair(ctx);
        foreach (var part in new[] { TargetBodyPart.LeftLeg, TargetBodyPart.Head, TargetBodyPart.RightHand })
        {
            await ctx.Pair.Server.WaitPost(() =>
            {
                ctx.EntMan.DeleteEntity(target);
                target = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
                Aim(ctx, attacker, part);
            });
            await ctx.Pair.Server.WaitRunTicks(2);
            for (var i = 0; i < 10; i++)
            {
                await ctx.Pair.Server.WaitPost(() =>
                {
                    Ready(ctx, attacker);
                    ctx.Xform.SetCoordinates(target, ctx.Map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
                    Assert.That(Hit(ctx, attacker, target), Is.True);
                });
                await ctx.Pair.Server.WaitRunTicks(3);
            }

            await ctx.Pair.Server.WaitAssertion(() =>
            {
                foreach (var (id, _) in ctx.Body.GetBodyChildren(target))
                {
                    var hitPart = ctx.Body.GetTargetBodyPart(id);
                    var dealt = (ctx.EntMan.HasComponent<DamageableComponent>(id) ? ctx.EntMan.GetComponent<DamageableComponent>(id).TotalDamage.Float() : 0f);
                    if (hitPart == part)
                        Assert.That(dealt, Is.GreaterThan(0f), $"aimed at {part}, it took nothing");
                    else
                        Assert.That(dealt, Is.EqualTo(0f).Within(0.001f), $"aimed at {part}, {hitPart} took {dealt}");
                }
            });
        }
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>The energy / light blades of the fork (children inherit the marker).</summary>
    private static readonly string[] EnergyBlades =
    {
        "BananiumSword", "CyborgEnergySword", "CyborgEnergySwordDouble", "EnergyCutlass", "EnergyDagger", "EnergyDaggerLoud",
        "EnergyDaggerLoudBlue", "EnergyKatana", "EnergySword", "EnergySwordBlue", "EnergySwordDouble", "EnergySwordDoubleRed",
        "PhoronDagger", "PhoronSabre", "RealBananiumSword",
    };

    [Test]
    public async Task EnergyBladesAreMarked()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var protoMan = ctx.Pair.Server.ProtoMan;
            var factory = ctx.EntMan.ComponentFactory;
            foreach (var id in EnergyBlades)
                Assert.That(protoMan.Index<EntityPrototype>(id).TryComp<CombatEnergyBladeComponent>(out _, factory), Is.True, id);

            // Toggled, but not an energy blade: batons, the toy sword, the energy pickaxe, lighters, welders.
            foreach (var id in new[] { "Stunbaton", "ToySword", "NFEnergyPickaxe", "Lighter", "Welder", "TelescopicBaton", "Katana" })
                Assert.That(protoMan.Index<EntityPrototype>(id).TryComp<CombatEnergyBladeComponent>(out _, factory), Is.False, id);

            var list = protoMan.EnumeratePrototypes<EntityPrototype>()
                .Where(p => !p.Abstract && p.TryComp<CombatEnergyBladeComponent>(out _, factory))
                .Select(p => p.ID).OrderBy(x => x).ToList();
            Assert.That(list, Is.EquivalentTo(EnergyBlades), "the energy blade list changed: update the report");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    private static readonly ProtoId<DamageTypePrototype> SlashType = "Slash";

    private static float Defend(Ctx ctx, EntityUid attacker, EntityUid defender, EntityUid weapon, out bool blocked, out bool parried)
    {
        var damage = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index(SlashType), 10);
        var ev = new CombatMeleeDefenseEvent(attacker, weapon, damage);
        ctx.EntMan.EventBus.RaiseLocalEvent(defender, ref ev);
        blocked = ev.Blocked;
        parried = ev.Parried;
        return ev.DamageMultiplier;
    }

    private static EntityUid Blade(Ctx ctx, string proto, bool on, EntityUid? holder = null)
    {
        var blade = holder is { } h ? Give(ctx, h, proto) : ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        if (on)
            Assert.That(ctx.Pair.Server.System<ItemToggleSystem>().TryActivate(blade, predicted: false), Is.True, $"{proto} won't switch on");
        return blade;
    }

    /// <summary>An active energy blade goes through a parry and a block made with anything else; a switched-off one doesn't.</summary>
    [Test]
    public async Task EnergyBladePiercesNonEnergyGuard([Values("CombatKnife", "Katana", "EnergySword")] string guard)
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        // An "EnergySword" guard is switched OFF: not an energy guard.
        var tick = ctx.Timing.TickPeriod.TotalSeconds;
        EntityUid on = default, off = default;
        CombatBlockComponent block = default!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Give(ctx, defender, guard);
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
            block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            on = Blade(ctx, "EnergySword", true);
            off = Blade(ctx, "EnergySword", false);
            Assert.That(ctx.Block.IsActiveEnergyBlade(on), Is.True);
            Assert.That(ctx.Block.IsActiveEnergyBlade(off), Is.False);

            Assert.That(ctx.Block.GetWeaponClass(on), Is.EqualTo(CombatWeaponClass.Sword), "a switched-on energy sword");
            Assert.That(ctx.Block.GetWeaponClass(off), Is.Null, "a switched-off energy sword has no class");

            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            if (guard == "EnergySword")
                Assert.That((block.ParryWindowEnd - block.BlockStart).TotalSeconds, Is.EqualTo(0.2).Within(1e-6), "the base window");
            Assert.That(Defend(ctx, attacker, defender, on, out var blocked, out var parried), Is.EqualTo(1f), "parry window: full damage");
            Assert.That(blocked || parried, Is.False, "an active energy blade was parried / blocked");
            Assert.That(ctx.Block.IsStaggered(attacker), Is.False);

            Assert.That(Defend(ctx, attacker, defender, off, out _, out parried), Is.EqualTo(0f));
            Assert.That(parried, Is.True, "a switched-off energy sword is parried as usual");
        });
        await ctx.Pair.Server.WaitRunTicks((int) Math.Ceiling(1.0 / tick)); // past every parry window: a plain block
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsBlocking(defender), Is.True);
            Assert.That(Defend(ctx, attacker, defender, on, out var blocked, out var parried), Is.EqualTo(1f), "block: full damage");
            Assert.That(blocked || parried, Is.False);

            var mult = Defend(ctx, attacker, defender, off, out blocked, out _);
            Assert.That(blocked, Is.True);
            Assert.That(mult, Is.LessThan(1f), "a switched-off energy sword is blocked as usual");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>Energy against energy: parries and blocks work, class rules included (s4.6).</summary>
    [Test]
    public async Task EnergyAgainstEnergyBlocksNormally()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        CombatBlockComponent block = default!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Blade(ctx, "EnergySword", true, defender); // sword
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
            block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        EntityUid same = default, dbl = default, dagger = default;
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            same = Blade(ctx, "EnergyCutlass", true);
            dbl = Blade(ctx, "EnergySwordDouble", true);
            dagger = Blade(ctx, "EnergyDaggerLoud", true);
            Assert.That(ctx.Block.GetWeaponClass(same), Is.EqualTo(CombatWeaponClass.Sword));
            Assert.That(ctx.Block.GetWeaponClass(dbl), Is.EqualTo(CombatWeaponClass.TwoHanded));
            Assert.That(ctx.Block.GetWeaponClass(dagger), Is.EqualTo(CombatWeaponClass.Knife));

            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            Assert.That((block.ParryWindowEnd - block.BlockStart).TotalSeconds, Is.EqualTo(0.2).Within(1e-6), "no class bonus to the window");
            Assert.That(Defend(ctx, attacker, defender, same, out _, out var parried), Is.EqualTo(0f));
            Assert.That(parried, Is.True, "energy parries energy");
        });
        await ctx.Pair.Server.WaitRunTicks((int) Math.Ceiling(0.5 / ctx.Timing.TickPeriod.TotalSeconds));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var reduction = block.WeaponReduction;
            Assert.That(Defend(ctx, attacker, defender, same, out var blocked, out _), Is.EqualTo(1f - reduction).Within(0.001f));
            Assert.That(blocked, Is.True, "energy blocks energy");
            Assert.That(Defend(ctx, attacker, defender, dbl, out _, out _), Is.EqualTo(1f - reduction * 0.8f).Within(0.001f), "two-handed over sword: 20 %");
            Assert.That(Defend(ctx, attacker, defender, dagger, out _, out _), Is.EqualTo(1f - reduction).Within(0.001f), "a knife below: none");

            // The guard switched off: the next energy hit goes through.
            var guard = ctx.Melee.TryGetWeapon(defender, out var g, out _) ? g : default;
            Assert.That(ctx.Pair.Server.System<ItemToggleSystem>().TryDeactivate(guard, predicted: false), Is.True);
            Assert.That(Defend(ctx, attacker, defender, same, out blocked, out _), Is.EqualTo(1f));
            Assert.That(blocked, Is.False, "a switched-off energy guard still stopped an energy blade");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A real swing: an active energy sword against a knife guard deals the same damage as against no guard.</summary>
    [Test]
    public async Task EnergySwingThroughKnifeGuard()
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        var damageable = ctx.Pair.Server.System<DamageableSystem>();
        await ctx.Pair.Server.WaitPost(() =>
        {
            Blade(ctx, "EnergySword", true, attacker);
            Give(ctx, defender, "CombatKnife");
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        float guarded = 0f;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Ready(ctx, attacker);
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            Assert.That(Hit(ctx, attacker, defender), Is.True);
            Assert.That(ctx.Block.IsStaggered(attacker), Is.False, "the energy sword was parried");
            guarded = ctx.EntMan.GetComponent<DamageableComponent>(defender).TotalDamage.Float();
            ctx.Block.StopBlock(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(guarded, Is.GreaterThan(0f), "no damage through the guard");
            Ready(ctx, attacker);
            Assert.That(Hit(ctx, attacker, defender), Is.True);
            var open = ctx.EntMan.GetComponent<DamageableComponent>(defender).TotalDamage.Float() - guarded;
            Assert.That(guarded, Is.EqualTo(open).Within(open * 0.05f), "the knife guard reduced an energy hit");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    // --- s4.6: weapon classes ---

    [Test]
    public void ClassBypassMath()
    {
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Club, CombatWeaponClass.Knife, 0.2f), Is.EqualTo(0.2f).Within(1e-6));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Sword, CombatWeaponClass.Knife, 0.2f), Is.EqualTo(0.4f).Within(1e-6));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Spear, CombatWeaponClass.Knife, 0.2f), Is.EqualTo(0.8f).Within(1e-6));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Sword, CombatWeaponClass.Sword, 0.2f), Is.EqualTo(0f));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Knife, CombatWeaponClass.Spear, 0.2f), Is.EqualTo(0f));
        Assert.That(CombatBlockSystem.ClassBypass(null, CombatWeaponClass.Knife, 0.2f), Is.EqualTo(0f));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Spear, null, 0.2f), Is.EqualTo(0f));
        Assert.That(CombatBlockSystem.ClassBypass(CombatWeaponClass.Spear, CombatWeaponClass.Knife, 0.3f), Is.EqualTo(1f), "clamped");
    }

    /// <summary>A real block: the bypass share goes through, the rest is blocked; unclassed on either side changes nothing.</summary>
    [Test]
    public async Task ClassBypassOnBlock([Values("CombatKnife", "ToolboxMechanical")] string guard)
    {
        var ctx = await Setup();
        var (attacker, defender) = await SpawnPair(ctx);
        CombatBlockComponent block = default!;
        await ctx.Pair.Server.WaitPost(() =>
        {
            Give(ctx, defender, guard);
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
            block = ctx.EntMan.GetComponent<CombatBlockComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            Assert.That((block.ParryWindowEnd - block.BlockStart).TotalSeconds, Is.EqualTo(0.2).Within(1e-6), "base window for every guard");
        });
        await ctx.Pair.Server.WaitRunTicks((int) Math.Ceiling(0.5 / ctx.Timing.TickPeriod.TotalSeconds));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var r = block.WeaponReduction;
            var classed = guard == "CombatKnife";
            foreach (var (proto, steps) in new[] { ("CombatKnife", 0), ("Crowbar", 1), ("Katana", 2), ("FireAxe", 3), ("Spear", 4), ("ToolboxMechanical", 0) })
            {
                var weapon = ctx.EntMan.SpawnEntity(proto, ctx.Map.GridCoords);
                CombatTestTiming.LegacyAll(ctx.EntMan);
                var bypass = classed ? steps * 0.2f : 0f;
                Assert.That(Defend(ctx, attacker, defender, weapon, out var blocked, out _), Is.EqualTo(1f - r * (1f - bypass)).Within(0.001f),
                    $"{proto} against a {guard} guard");
                Assert.That(blocked, Is.True);
            }
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ParryWindowIsBaseForEveryClass()
    {
        var ctx = await Setup();
        var mobs = new List<EntityUid>();
        await ctx.Pair.Server.WaitPost(() =>
        {
            var x = -6f;
            foreach (var proto in new[] { "CombatKnife", "Crowbar", "Katana", "FireAxe", "Spear", "ToolboxMechanical" })
            {
                var mob = SpawnMob(ctx, new Vector2(x, 0.5f));
                Give(ctx, mob, proto);
                mobs.Add(mob);
                x += 2f;
            }
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            foreach (var mob in mobs)
            {
                Assert.That(ctx.Block.TryStartBlock(mob), Is.True);
                var block = ctx.EntMan.GetComponent<CombatBlockComponent>(mob);
                Assert.That((block.ParryWindowEnd - block.BlockStart).TotalSeconds, Is.EqualTo(0.2).Within(1e-6));
            }
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>Spot checks of the YAML classes (variants inherit them); unclassed tools stay unclassed.</summary>
    [Test]
    public async Task WeaponClassAssignments()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var protoMan = ctx.Pair.Server.ProtoMan;
            var factory = ctx.EntMan.ComponentFactory;
            CombatWeaponClass? Class(string id) =>
                protoMan.Index<EntityPrototype>(id).TryComp<CombatWeaponClassComponent>(out var c, factory) ? c.WeaponClass : null;

            var expected = new Dictionary<string, CombatWeaponClass?>
            {
                ["CombatKnife"] = CombatWeaponClass.Knife, ["KitchenKnife"] = CombatWeaponClass.Knife, ["SurvivalKnife"] = CombatWeaponClass.Knife,
                ["Shiv"] = CombatWeaponClass.Knife, ["EnergyDagger"] = CombatWeaponClass.Knife,
                ["Crowbar"] = CombatWeaponClass.Club, ["CrowbarRed"] = CombatWeaponClass.Club, ["Wrench"] = CombatWeaponClass.Club,
                ["Stunbaton"] = CombatWeaponClass.Club, ["Truncheon"] = CombatWeaponClass.Club, ["BaseBallBat"] = CombatWeaponClass.Club,
                ["Katana"] = CombatWeaponClass.Sword, ["CaptainSabre"] = CombatWeaponClass.Sword, ["Cutlass"] = CombatWeaponClass.Sword,
                ["EnergySword"] = CombatWeaponClass.Sword, ["EnergyKatana"] = CombatWeaponClass.Sword, ["Machete"] = CombatWeaponClass.Sword,
                ["Claymore"] = CombatWeaponClass.TwoHanded, ["FireAxe"] = CombatWeaponClass.TwoHanded, ["Sledgehammer"] = CombatWeaponClass.TwoHanded,
                ["EnergySwordDouble"] = CombatWeaponClass.TwoHanded,
                ["Spear"] = CombatWeaponClass.Spear, ["SpearReinforced"] = CombatWeaponClass.Spear, ["WeaponCrusherHalberd"] = CombatWeaponClass.Spear,
                ["ToolboxMechanical"] = null, ["GasPipeStraight"] = null, ["OxygenTank"] = null, ["Screwdriver"] = null,
            };
            foreach (var (id, cls) in expected)
                Assert.That(Class(id), Is.EqualTo(cls), id);

            if (Environment.GetEnvironmentVariable("COMBAT_CLASS_REPORT") is { Length: > 0 } path)
            {
                var sb = new StringBuilder();
                foreach (var p in protoMan.EnumeratePrototypes<EntityPrototype>().Where(p => !p.Abstract).OrderBy(p => p.ID))
                {
                    if (p.TryComp<CombatWeaponClassComponent>(out var c, factory))
                        sb.AppendLine($"{c.WeaponClass}\t{p.ID}\t{p.Name}");
                }
                File.WriteAllText(path, sb.ToString());
            }
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
