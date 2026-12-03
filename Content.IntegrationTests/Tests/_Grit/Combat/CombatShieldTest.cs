// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Grit.Common.CCVar;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Pair;
using Content.Server.Atmos.Components;
using Content.Shared.Blocking;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Shields under the «Блок»: «Стойкость» bonus by shape, armed guard, the item's own protection without stacking,
/// and energy shields against energy blades.
/// </summary>
[TestFixture]
public sealed class CombatShieldTest
{
    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    /// <summary>The approved classification: buckler +30, round +50, rectangular / tower / great +75.</summary>
    private static readonly Dictionary<string, (CombatShieldSize Size, bool Energy)> Expected = new()
    {
        ["WoodenBuckler"] = (CombatShieldSize.Buckler, false),
        ["ClockworkShield"] = (CombatShieldSize.Round, false),
        ["MirrorShield"] = (CombatShieldSize.Round, false),
        ["EnergyShield"] = (CombatShieldSize.Round, true),
        ["CardShield"] = (CombatShieldSize.None, false),
        ["WebShield"] = (CombatShieldSize.None, false),
        ["RiotShield"] = (CombatShieldSize.Rectangular, false),
        ["RiotLaserShield"] = (CombatShieldSize.Rectangular, false),
        ["RiotBulletShield"] = (CombatShieldSize.Rectangular, false),
        ["TelescopicShield"] = (CombatShieldSize.Rectangular, false),
        ["MakeshiftShield"] = (CombatShieldSize.Rectangular, false),
        ["ChangelingShield"] = (CombatShieldSize.Rectangular, false),
        ["BlueShieldShield"] = (CombatShieldSize.Rectangular, true),
        ["BlueShieldShieldEvil"] = (CombatShieldSize.Rectangular, true),
        ["Bulwark"] = (CombatShieldSize.Rectangular, false),
    };

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public CombatBlockSystem Block = default!;
        public CombatShieldSystem Shield = default!;
        public CombatStructureSystem Structure = default!;
        public SharedHandsSystem Hands = default!;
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
            Block = pair.Server.System<CombatBlockSystem>(),
            Shield = pair.Server.System<CombatShieldSystem>(),
            Structure = pair.Server.System<CombatStructureSystem>(),
            Hands = pair.Server.System<SharedHandsSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(offset));
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static EntityUid Give(Ctx ctx, EntityUid mob, string proto)
    {
        var item = ctx.EntMan.SpawnEntity(proto, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        Assert.That(ctx.Hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, $"could not pick up {proto}");
        return item;
    }

    private static float Defend(Ctx ctx, EntityUid attacker, EntityUid defender, EntityUid weapon, float amount, out bool blocked)
    {
        var damage = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index(Blunt), amount);
        var ev = new CombatMeleeDefenseEvent(attacker, weapon, damage);
        ctx.EntMan.EventBus.RaiseLocalEvent(defender, ref ev);
        blocked = ev.Blocked;
        return ev.DamageMultiplier;
    }

    [Test]
    public async Task ShieldsAreClassified()
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var protoMan = ctx.Pair.Server.ProtoMan;
            var factory = ctx.EntMan.ComponentFactory;
            Assert.Multiple(() =>
            {
                foreach (var (id, (size, energy)) in Expected)
                {
                    Assert.That(protoMan.Index<EntityPrototype>(id).TryComp<CombatShieldComponent>(out var shield, factory), Is.True, id);
                    Assert.That(shield!.Size, Is.EqualTo(size), id);
                    Assert.That(shield.Energy, Is.EqualTo(energy), id);
                }

                // Every real shield (an item with its own blocking) is classified.
                foreach (var proto in protoMan.EnumeratePrototypes<EntityPrototype>())
                {
                    if (proto.Abstract || ctx.Pair.IsTestPrototype(proto) || !proto.TryComp<BlockingComponent>(out _, factory))
                        continue;

                    Assert.That(proto.TryComp<CombatShieldComponent>(out _, factory), Is.True, $"{proto.ID} blocks but has no CombatShield");
                }
            });

            float Bonus(string id) =>
                CombatShieldSystem.GetBonus(protoMan.Index<EntityPrototype>(id).TryComp<CombatShieldComponent>(out var s, factory) ? s : throw new KeyNotFoundException(id));
            Assert.That(Bonus("WoodenBuckler"), Is.EqualTo(30f));
            Assert.That(Bonus("MirrorShield"), Is.EqualTo(50f));
            Assert.That(Bonus("RiotShield"), Is.EqualTo(75f));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeldShieldAddsStructureAndArms([Values("WoodenBuckler", "MirrorShield", "RiotShield")] string proto)
    {
        var ctx = await Setup();
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            var baseMax = ctx.Structure.GetMax(mob);
            Assert.That(baseMax, Is.EqualTo(ctx.Structure.GetBaseMax(mob)).Within(0.01f));
            Assert.That(ctx.Block.IsBareHanded(mob), Is.True);

            var shield = Give(ctx, mob, proto);
            var bonus = CombatShieldSystem.GetBonus(ctx.EntMan.GetComponent<CombatShieldComponent>(shield));
            Assert.That(ctx.Structure.GetMax(mob), Is.EqualTo(baseMax + bonus).Within(0.01f), "the held shield adds no «Стойкость»");
            Assert.That(ctx.Block.IsBareHanded(mob), Is.False, "a held shield is not an armed guard");

            ctx.Hands.TryDrop(mob, shield, checkActionBlocker: false);
            Assert.That(ctx.Structure.GetMax(mob), Is.EqualTo(baseMax).Within(0.01f), "the bonus stayed after dropping the shield");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>The «Блок» with a shield uses the shield's own raised-block stats (at least the armed share) and never stacks with them.</summary>
    [Test]
    public async Task ShieldGuardUsesItemStatsOnce()
    {
        var ctx = await Setup();
        EntityUid attacker = default, defender = default, crowbar = default, shield = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            defender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            crowbar = Give(ctx, attacker, "Crowbar");
            shield = Give(ctx, defender, "RiotShield");
            ctx.EntMan.RemoveComponent<CombatStructureComponent>(defender);
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.TryStartBlock(defender), Is.True);
            var blocking = ctx.EntMan.GetComponent<BlockingComponent>(shield);
            var damage = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index(Blunt), 20);
            var expected = Math.Max(0.6f, CombatShieldSystem.GetShieldReduction(blocking, damage, 20f));
            Assert.That(ctx.Shield.GetGuardReduction(defender, 0.6f, damage, out var used), Is.EqualTo(expected).Within(0.001f));
            Assert.That(used, Is.EqualTo(shield));
        });
        // Past the parry window: a held guard.
        await ctx.Pair.Server.WaitRunTicks(20);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var blocking = ctx.EntMan.GetComponent<BlockingComponent>(shield);
            var damage = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index(Blunt), 20);
            var reduction = Math.Max(0.6f, CombatShieldSystem.GetShieldReduction(blocking, damage, 20f));
            var mult = Defend(ctx, attacker, defender, crowbar, 20f, out var blocked);
            Assert.That(blocked, Is.True);
            Assert.That(mult, Is.EqualTo(1f - reduction).Within(0.01f), "the «Блок» did not use the shield's stats");

            // While the «Блок» resolves the hit, the shield's own blocking is skipped (no second reduction).
            ctx.Shield.BeginGuardedHit(defender);
            var attempt = new Content.Shared._Grit.Combat.CombatShieldBlockAttemptEvent(defender);
            ctx.EntMan.EventBus.RaiseLocalEvent(shield, ref attempt);
            ctx.Shield.EndGuardedHit();
            Assert.That(attempt.Cancelled, Is.True, "the shield's own block would stack on the «Блок»");

            var outside = new Content.Shared._Grit.Combat.CombatShieldBlockAttemptEvent(defender);
            ctx.EntMan.EventBus.RaiseLocalEvent(shield, ref outside);
            Assert.That(outside.Cancelled, Is.False, "the shield stopped blocking outside the «Блок» (projectiles)");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>An active energy shield blocks and parries active energy blades; a plain shield does not.</summary>
    [Test]
    public async Task EnergyShieldStopsEnergyBlades()
    {
        var ctx = await Setup();
        EntityUid attacker = default, energyDefender = default, riotDefender = default, sword = default, eshield = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var toggle = ctx.Pair.Server.System<ItemToggleSystem>();
            attacker = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            energyDefender = SpawnMob(ctx, new Vector2(1.5f, 0.5f));
            riotDefender = SpawnMob(ctx, new Vector2(-0.5f, 0.5f));
            sword = Give(ctx, attacker, "EnergySword");
            Assert.That(toggle.TryActivate(sword, predicted: false), Is.True);
            eshield = Give(ctx, energyDefender, "EnergyShield");
            Give(ctx, riotDefender, "RiotShield");
        });
        await ctx.Pair.Server.WaitRunTicks(2);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var toggle = ctx.Pair.Server.System<ItemToggleSystem>();
            Assert.That(ctx.Block.PiercesGuard(energyDefender, attacker, sword), Is.True, "a switched-off energy shield stopped an energy blade");
            Assert.That(toggle.TryActivate(eshield, predicted: false), Is.True);
            Assert.That(ctx.Shield.HoldsActiveEnergyShield(energyDefender), Is.True);
            Assert.That(ctx.Block.PiercesGuard(energyDefender, attacker, sword), Is.False, "an active energy shield did not stop an energy blade");
            Assert.That(ctx.Block.PiercesGuard(riotDefender, attacker, sword), Is.True, "a riot shield stopped an energy blade");

            // A real parry with the energy shield.
            Assert.That(ctx.Block.TryStartBlock(energyDefender), Is.True);
            var damage = new DamageSpecifier(ctx.Pair.Server.ProtoMan.Index(Blunt), 10);
            var ev = new CombatMeleeDefenseEvent(attacker, sword, damage);
            ctx.EntMan.EventBus.RaiseLocalEvent(energyDefender, ref ev);
            Assert.That(ev.Parried, Is.True, "the energy shield could not parry an energy blade");
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
