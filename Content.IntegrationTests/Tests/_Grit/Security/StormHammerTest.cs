// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Shared.SetSelector;
using Content.Grit.Shared.Combat.Components;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Server.Atmos.Components;
using Content.Server.Gravity;
using Content.Shared.Gravity;
using Content.Shared._Grit.StormHammer;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Security;

/// <summary>
/// The storm hammer («штормовой молот»): 15 Blunt in one hand; wielded 25 Blunt and 50 Structural; weapon class Sword.
/// Charge 0..100 % over 10 minutes; a full bar is enough for one charged hit (discharge switched on, context menu verb), which empties it.
/// A charged hit: +200 Structural,
/// 30 Shock to each of the torso and every limb part, 10 Shock to each of the head and the groin (100 Shock in total to a non-humanoid),
/// every victim knocked down and thrown 3 tiles.
/// It is one of the four options in the HoS weapon case (pick two).
/// </summary>
[TestFixture]
public sealed class StormHammerTest
{
    private const string Hammer = "GritWeaponStormHammer";
    private const string Block = "GritStormHammerTestBlock";

    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: GritStormHammerTestBlock
  parent: BaseStructure
  components:
  - type: Damageable
    damageContainer: StructuralInorganic
";

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public StormHammerSystem Storm = default!;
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
            Storm = pair.Server.System<StormHammerSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
        };
        ctx.Map = await pair.CreateTestMap();

        await pair.Server.WaitPost(() =>
        {
            var mapSys = pair.Server.System<SharedMapSystem>();
            for (var x = -10; x <= 10; x++)
            {
                for (var y = -10; y <= 10; y++)
                {
                    mapSys.SetTile(ctx.Map.Grid.Owner, ctx.Map.Grid.Comp, new Vector2i(x, y), ctx.Map.Tile.Tile);
                }
            }

            // Knockdowns need gravity.
            var gravity = pair.Server.EntMan.EnsureComponent<GravityComponent>(ctx.Map.Grid);
            pair.Server.System<GravitySystem>().EnableGravity(ctx.Map.Grid, gravity);
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 pos)
    {
        var uid = ctx.EntMan.SpawnEntity("MobHuman", ctx.Map.GridCoords.Offset(pos));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        // The test map is a vacuum: low pressure deals Blunt damage.
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        ctx.Xform.SetLocalRotation(uid, new Vector2(1f, 0f).ToWorldAngle());
        return uid;
    }

    private static EntityUid GiveHammer(Ctx ctx, EntityUid mob, bool charged)
    {
        var hands = ctx.Pair.Server.System<SharedHandsSystem>();
        var combat = ctx.Pair.Server.System<SharedCombatModeSystem>();
        combat.SetInCombatMode(mob, false);
        var item = ctx.EntMan.SpawnEntity(Hammer, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        CombatTestTiming.LegacyAll(ctx.EntMan);
        // Grabbing it in active mode with bare hands would shock the hand and throw it out: pick it up switched off.
        var storm = (item, ctx.EntMan.GetComponent<StormHammerComponent>(item));
        ctx.Storm.SetEnabled(storm, false);
        Assert.That(hands.TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, "pickup");
        ctx.Storm.SetEnabled(storm, true);
        combat.SetInCombatMode(mob, true);
        if (!charged)
            ctx.Storm.Discharge((item, ctx.EntMan.GetComponent<StormHammerComponent>(item)));
        return item;
    }

    private static void PrepareSwing(Ctx ctx, EntityUid user, EntityUid weapon)
    {
        ctx.EntMan.GetComponent<MeleeWeaponComponent>(weapon).NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
    }

    private static bool Swing(Ctx ctx, EntityUid user, EntityUid weapon, EntityUid target)
    {
        PrepareSwing(ctx, user, weapon);
        return ctx.Melee.AttemptLightAttack(user, weapon, ctx.EntMan.GetComponent<MeleeWeaponComponent>(weapon), target);
    }

    private static float Dmg(Ctx ctx, EntityUid uid, string type)
    {
        return ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.DamageDict.TryGetValue(type, out var v) ? v.Float() : 0f;
    }

    private static int Ticks(Ctx ctx, double seconds)
    {
        return (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);
    }

    private static string Examine(Ctx ctx, EntityUid item, EntityUid examiner)
    {
        return ctx.Pair.Server.System<ExamineSystemShared>().GetExamineText(item, examiner).ToString();
    }

    private static Dictionary<TargetBodyPart, float> ShockPerPart(Ctx ctx, EntityUid mob)
    {
        var body = ctx.Pair.Server.System<SharedBodySystem>();
        var result = new Dictionary<TargetBodyPart, float>();
        foreach (var (partUid, part) in body.GetBodyChildren(mob))
        {
            var target = body.GetTargetBodyPart(part.PartType, part.Symmetry);
            var shock = ctx.EntMan.TryGetComponent<DamageableComponent>(partUid, out var dmg)
                        && dmg.Damage.DamageDict.TryGetValue("Shock", out var v)
                ? v.Float()
                : 0f;
            result[target] = result.GetValueOrDefault(target) + shock;
        }
        return result;
    }

    private static float HandShock(Ctx ctx, EntityUid mob, out float elsewhere)
    {
        var perPart = ShockPerPart(ctx, mob);
        var hands = perPart.GetValueOrDefault(TargetBodyPart.LeftHand) + perPart.GetValueOrDefault(TargetBodyPart.RightHand);
        elsewhere = perPart.Where(p => p.Key is not (TargetBodyPart.LeftHand or TargetBodyPart.RightHand)).Sum(p => p.Value);
        return hands;
    }

    [Test]
    public async Task ActivePickupWithBareHandsShocksTheHandAndDrops()
    {
        var ctx = await Setup();
        EntityUid mob = default;
        EntityUid item = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            mob = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            item = ctx.EntMan.SpawnEntity(Hammer, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
            Assert.That(ctx.Storm.IsActive((item, ctx.EntMan.GetComponent<StormHammerComponent>(item))), Is.True, "fresh hammer is not active");
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().TryPickupAnyHand(mob, item, checkActionBlocker: false), Is.True, "pickup");
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Pair.Server.System<SharedHandsSystem>().IsHolding(mob, item), Is.False, "the active hammer stayed in the bare hand");
            var hand = HandShock(ctx, mob, out var elsewhere);
            Assert.That(hand, Is.EqualTo(10f).Within(0.5f), "the grabbing hand did not take 10 Shock");
            Assert.That(elsewhere, Is.EqualTo(0f).Within(0.01f), "the shock went past the hand");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task InsulatedGlovesOrPassiveModeKeepTheHammer()
    {
        var ctx = await Setup();
        EntityUid gloved = default, bare = default, insulatedHammer = default, passiveHammer = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            gloved = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            bare = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            var gloves = ctx.EntMan.SpawnEntity("ClothingHandsGlovesColorYellow", ctx.EntMan.GetComponent<TransformComponent>(gloved).Coordinates);
            Assert.That(ctx.Pair.Server.System<Content.Shared.Inventory.InventorySystem>().TryEquip(gloved, gloves, "gloves", true, true), Is.True, "gloves");

            insulatedHammer = ctx.EntMan.SpawnEntity(Hammer, ctx.EntMan.GetComponent<TransformComponent>(gloved).Coordinates);
            Assert.That(hands.TryPickupAnyHand(gloved, insulatedHammer, checkActionBlocker: false), Is.True, "pickup gloved");

            passiveHammer = ctx.EntMan.SpawnEntity(Hammer, ctx.EntMan.GetComponent<TransformComponent>(bare).Coordinates);
            ctx.Storm.SetEnabled((passiveHammer, ctx.EntMan.GetComponent<StormHammerComponent>(passiveHammer)), false);
            Assert.That(hands.TryPickupAnyHand(bare, passiveHammer, checkActionBlocker: false), Is.True, "pickup passive");
        });
        await ctx.Pair.Server.WaitRunTicks(5);
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var hands = ctx.Pair.Server.System<SharedHandsSystem>();
            Assert.That(hands.IsHolding(gloved, insulatedHammer), Is.True, "insulated gloves did not protect");
            Assert.That(hands.IsHolding(bare, passiveHammer), Is.True, "a switched off hammer still shocked");
            Assert.That(HandShock(ctx, gloved, out _), Is.EqualTo(0f).Within(0.01f));
            Assert.That(HandShock(ctx, bare, out _), Is.EqualTo(0f).Within(0.01f));
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task PrototypeExistsWithSwordClass()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<EntityPrototype>(Hammer, out var proto), Is.True, "prototype exists");
            Assert.That(proto!.TryGetComponent<CombatWeaponClassComponent>(out var cls, server.EntMan.ComponentFactory), Is.True);
            Assert.That(cls!.WeaponClass, Is.EqualTo(CombatWeaponClass.Sword));
            Assert.That(proto.TryGetComponent<StormHammerComponent>(out var storm, server.EntMan.ComponentFactory), Is.True);
            Assert.That(storm!.RechargeTime, Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(proto.Components.ContainsKey(server.EntMan.ComponentFactory.GetComponentName<WieldableComponent>()), Is.True);
            Assert.That(protoMan.HasIndex<EntityPrototype>("GritWeaponAssaultHammer"), Is.False, "old id is gone");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DamageOneHandedAndWielded()
    {
        var ctx = await Setup();
        var server = ctx.Pair.Server;
        var wield = server.System<SharedWieldableSystem>();

        await server.WaitAssertion(() =>
        {
            var user = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            var hammer = GiveHammer(ctx, user, charged: true);

            // The charge only adds damage on a landed hit, never to the weapon's listed damage.
            var one = ctx.Melee.GetDamage(hammer, user);
            Assert.Multiple(() =>
            {
                Assert.That(one.DamageDict.GetValueOrDefault("Blunt").Float(), Is.EqualTo(15f), "one-handed Blunt");
                Assert.That(one.DamageDict.GetValueOrDefault("Structural").Float(), Is.EqualTo(0f), "no Structural in one hand");
                Assert.That(one.DamageDict.GetValueOrDefault("Shock").Float(), Is.EqualTo(0f));
            });

            var comp = ctx.EntMan.GetComponent<WieldableComponent>(hammer);
            Assert.That(wield.TryWield(hammer, comp, user), Is.True, "wield");
            var two = ctx.Melee.GetDamage(hammer, user);
            Assert.Multiple(() =>
            {
                Assert.That(two.DamageDict.GetValueOrDefault("Blunt").Float(), Is.EqualTo(25f), "wielded Blunt");
                Assert.That(two.DamageDict.GetValueOrDefault("Structural").Float(), Is.EqualTo(50f), "wielded Structural");
            });

            Assert.That(wield.TryUnwield(hammer, comp, user), Is.True, "unwield");
            var back = ctx.Melee.GetDamage(hammer, user);
            Assert.That(back.DamageDict.GetValueOrDefault("Blunt").Float(), Is.EqualTo(15f));
            Assert.That(back.DamageDict.GetValueOrDefault("Structural").Float(), Is.EqualTo(0f));
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task StartsFullyChargedAndActive()
    {
        var ctx = await Setup();
        EntityUid user = default, hammer = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            user = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            hammer = GiveHammer(ctx, user, charged: true);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            var appearance = ctx.Pair.Server.System<SharedAppearanceSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(1f));
                Assert.That(ctx.Storm.IsActive(ent), Is.True);
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Active, out var active) && active, Is.True, "veins on");
                Assert.That(Examine(ctx, hammer, user), Does.Contain("100%"));
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChargedHitDischargesAndDealsExtraDamage()
    {
        var ctx = await Setup();
        EntityUid attacker = default, victim = default, charged = default;
        EntityUid plainAttacker = default, plainVictim = default, plain = default;
        Vector2 victimStart = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-4.5f, -4.5f));
            victim = SpawnMob(ctx, new Vector2(-3.5f, -4.5f));
            plainAttacker = SpawnMob(ctx, new Vector2(-4.5f, 4.5f));
            plainVictim = SpawnMob(ctx, new Vector2(-3.5f, 4.5f));
            charged = GiveHammer(ctx, attacker, charged: true);
            plain = GiveHammer(ctx, plainAttacker, charged: false);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            victimStart = ctx.Xform.GetWorldPosition(victim);
            Assert.That(Swing(ctx, attacker, charged, victim), Is.True);
            Assert.That(Swing(ctx, plainAttacker, plain, plainVictim), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, plainVictim, "Blunt"), Is.GreaterThan(0f), "plain hit missed");
            Assert.That(Dmg(ctx, victim, "Blunt"), Is.GreaterThan(0f), "charged hit missed");

            var parts = ShockPerPart(ctx, victim);
            TestContext.Out.WriteLine(string.Join(", ", parts.Select(p => $"{p.Key}={p.Value}")));
            Assert.Multiple(() =>
            {
                Assert.That(Dmg(ctx, plainVictim, "Shock"), Is.EqualTo(0f), "uncharged hit has no shock");
                Assert.That(Dmg(ctx, victim, "Shock"), Is.EqualTo(290f).Within(1f), "9 x 30 + 2 x 10 Shock");
                Assert.That(parts.GetValueOrDefault(TargetBodyPart.Head), Is.EqualTo(10f).Within(0.1f), "head 10");
                Assert.That(parts.GetValueOrDefault(TargetBodyPart.Groin), Is.EqualTo(10f).Within(0.1f), "groin 10");
                foreach (var p in new[]
                         {
                             TargetBodyPart.Chest, TargetBodyPart.LeftArm, TargetBodyPart.RightArm, TargetBodyPart.LeftHand,
                             TargetBodyPart.RightHand, TargetBodyPart.LeftLeg, TargetBodyPart.RightLeg, TargetBodyPart.LeftFoot,
                             TargetBodyPart.RightFoot,
                         })
                {
                    Assert.That(parts.GetValueOrDefault(p), Is.EqualTo(30f).Within(0.1f), $"{p} 30 Shock");
                }

                Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(victim), Is.True, "victim knocked down");
                Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(plainVictim), Is.False, "plain victim stays up");

                var ent = (charged, ctx.EntMan.GetComponent<StormHammerComponent>(charged));
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(0f).Within(0.01f), "the one charge is spent");
                Assert.That(ctx.Storm.GetReadyCharges(ent), Is.EqualTo(0));
                Assert.That(ctx.Storm.IsActive(ent), Is.False, "no hit is left");
                Assert.That(ctx.Storm.IsFull(ent), Is.False);
                Assert.That(Examine(ctx, charged, attacker), Does.Contain("0%"));
            });
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.5));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var moved = ctx.Xform.GetWorldPosition(victim) - victimStart;
            TestContext.Out.WriteLine($"victim moved {moved}");
            Assert.That(moved.X, Is.GreaterThan(2.5f), "thrown away from the attacker");
            Assert.That(moved.Length(), Is.LessThan(3.6f), "about 3 tiles");

            var appearance = ctx.Pair.Server.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<bool>(charged, StormHammerVisuals.Active, out var active) && active, Is.False, "no veins: the hit is spent");
            Assert.That(appearance.TryGetData<bool>(charged, StormHammerVisuals.Full, out var full) && full, Is.False, "no crackle with half a bar");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ContextMenuTogglesTheDischarge()
    {
        var ctx = await Setup();
        var server = ctx.Pair.Server;
        var verbs = server.System<Content.Shared.Verbs.SharedVerbSystem>();
        EntityUid attacker = default, victim = default, hammer = default;
        await server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-4.5f, -4.5f));
            victim = SpawnMob(ctx, new Vector2(-3.5f, -4.5f));
            hammer = GiveHammer(ctx, attacker, charged: true);
        });
        await server.WaitRunTicks(5);

        Content.Shared.Verbs.Verb ToggleVerb()
        {
            var all = verbs.GetLocalVerbs(hammer, attacker, typeof(Content.Shared.Verbs.AlternativeVerb));
            var found = all.Where(v => v.Text.Contains("бур") || v.Text.Contains("storm")).ToList();
            Assert.That(found, Has.Count.EqualTo(1), "one storm toggle verb: " + string.Join(", ", all.Select(v => v.Text)));
            return found[0];
        }

        await server.WaitPost(() =>
        {
            var verb = ToggleVerb();
            Assert.That(verb.Text, Does.Not.Contain("storm-hammer"), "raw locale key");
            verbs.ExecuteVerb(verb, attacker, hammer, forced: true);
        });
        await server.WaitRunTicks(Ticks(ctx, 1.5));

        await server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            var appearance = server.System<SharedAppearanceSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(ent.Item2.Enabled, Is.False, "switched off");
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(1f), "charge kept");
                Assert.That(ctx.Storm.IsActive(ent), Is.False, "not active while off");
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Active, out var active) && active, Is.False, "no veins / crackle");
                var text = Examine(ctx, hammer, attacker);
                Assert.That(text, Does.Contain("100%"));
                Assert.That(text, Does.Not.Contain("storm-hammer"), "raw locale key");
            });
            Assert.That(Swing(ctx, attacker, hammer, victim), Is.True);
        });
        await server.WaitRunTicks(Ticks(ctx, 0.8));

        await server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, victim, "Blunt"), Is.GreaterThan(0f), "hit landed");
            Assert.That(Dmg(ctx, victim, "Shock"), Is.EqualTo(0f), "no discharge while off");
            Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(victim), Is.False, "no knockdown while off");
            Assert.That(ctx.Storm.GetCharge((hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer))), Is.EqualTo(1f), "charge not spent");
            verbs.ExecuteVerb(ToggleVerb(), attacker, hammer, forced: true);
        });
        await server.WaitRunTicks(Ticks(ctx, 1.5));

        await server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            var appearance = server.System<SharedAppearanceSystem>();
            Assert.That(ent.Item2.Enabled, Is.True, "switched back on");
            Assert.That(ctx.Storm.IsActive(ent), Is.True, "active again at once");
            Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Active, out var active) && active, Is.True, "veins back");
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChargedHitAdds200Structural()
    {
        var ctx = await Setup();
        EntityUid attacker = default, block = default, hammer = default;
        EntityUid plainAttacker = default, plainBlock = default, plain = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-2.5f, -2.5f));
            block = ctx.EntMan.SpawnEntity(Block, ctx.Map.GridCoords.Offset(new Vector2(-1.5f, -2.5f)));
            plainAttacker = SpawnMob(ctx, new Vector2(-2.5f, 2.5f));
            plainBlock = ctx.EntMan.SpawnEntity(Block, ctx.Map.GridCoords.Offset(new Vector2(-1.5f, 2.5f)));
            hammer = GiveHammer(ctx, attacker, charged: true);
            plain = GiveHammer(ctx, plainAttacker, charged: false);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, attacker, hammer, block), Is.True);
            Assert.That(Swing(ctx, plainAttacker, plain, plainBlock), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(Dmg(ctx, plainBlock, "Blunt"), Is.GreaterThan(0f), "plain hit missed");
            Assert.Multiple(() =>
            {
                Assert.That(Dmg(ctx, plainBlock, "Structural"), Is.EqualTo(0f), "one-handed plain hit has no Structural");
                Assert.That(Dmg(ctx, block, "Structural"), Is.EqualTo(200f).Within(0.5f), "+200 Structural");
                Assert.That(Dmg(ctx, block, "Blunt"), Is.EqualTo(Dmg(ctx, plainBlock, "Blunt")).Within(0.01f), "normal damage kept");
                Assert.That(ctx.Storm.GetReadyCharges((hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer))), Is.EqualTo(0), "the one charge is spent");
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task WideSwingThrowsEveryVictim()
    {
        var ctx = await Setup();
        EntityUid attacker = default, a = default, b = default, hammer = default;
        Vector2 aStart = default, bStart = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-4.5f, 0.5f));
            a = SpawnMob(ctx, new Vector2(-3.5f, 0.2f));
            b = SpawnMob(ctx, new Vector2(-3.5f, 1.0f));
            hammer = GiveHammer(ctx, attacker, charged: true);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            aStart = ctx.Xform.GetWorldPosition(a);
            bStart = ctx.Xform.GetWorldPosition(b);
            PrepareSwing(ctx, attacker, hammer);
            var coords = ctx.EntMan.GetComponent<TransformComponent>(attacker).Coordinates.Offset(new Vector2(1f, 0.1f));
            Assert.That(ctx.Melee.AttemptHeavyAttack(attacker, hammer, ctx.EntMan.GetComponent<MeleeWeaponComponent>(hammer),
                new List<EntityUid> { a, b }, coords), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 2.5));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            foreach (var (victim, start) in new[] { (a, aStart), (b, bStart) })
            {
                var moved = ctx.Xform.GetWorldPosition(victim) - start;
                TestContext.Out.WriteLine($"{victim} moved {moved}, shock {Dmg(ctx, victim, "Shock")}");
                Assert.Multiple(() =>
                {
                    Assert.That(Dmg(ctx, victim, "Shock"), Is.EqualTo(290f).Within(1f), "every victim shocked");
                    Assert.That(moved.Length(), Is.GreaterThan(2.3f), "every victim thrown");
                    Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(victim), Is.True, "every victim knocked down");
                });
            }
            var swingEnt = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            Assert.That(ctx.Storm.GetCharge(swingEnt), Is.EqualTo(0f).Within(0.01f), "the one charge for the whole swing");
            Assert.That(ctx.Storm.GetReadyCharges(swingEnt), Is.EqualTo(0));
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task RechargesLinearlyInTenMinutes()
    {
        var ctx = await Setup();
        EntityUid user = default, hammer = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            user = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            hammer = GiveHammer(ctx, user, charged: false);
        });

        // Real game time: 5 minutes (a few seconds over: the veins follow once a second), then 5 more.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 305));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            var appearance = ctx.Pair.Server.System<SharedAppearanceSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(0.5f).Within(0.02f), "linear: half in 5 minutes");
                Assert.That(ctx.Storm.IsActive(ent), Is.False, "half a bar is not enough for a hit");
                Assert.That(ctx.Storm.IsFull(ent), Is.False);
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Active, out var active) && active, Is.False, "no veins at half");
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Full, out var full) && full, Is.False, "no crackle at half");
                var text = Examine(ctx, hammer, user);
                Assert.That(text, Does.Contain($"{ctx.Storm.GetChargePercent(ent)}%"));
                Assert.That(text, Does.Not.Contain("storm-hammer"), "raw locale key");
            });
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 297));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            var appearance = ctx.Pair.Server.System<SharedAppearanceSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(1f), "full after 10 minutes");
                Assert.That(ctx.Storm.IsActive(ent), Is.True, "active again");
                Assert.That(ctx.Storm.IsFull(ent), Is.True);
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Active, out var active) && active, Is.True, "veins back");
                Assert.That(appearance.TryGetData<bool>(hammer, StormHammerVisuals.Full, out var full) && full, Is.True, "crackle back");
                Assert.That(Examine(ctx, hammer, user), Does.Contain("100%"));
            });
        });

        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClientShowsVeinsOnlyWhenActive()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var sEnt = server.EntMan;
        EntityUid player = default, hammer = default;

        await server.WaitAssertion(() =>
        {
            player = sEnt.SpawnEntity("MobHuman", map.GridCoords);
            Content.IntegrationTests.Tests._Grit.SoftCrit.SoftCritTestHelpers.MakePlayer(pair, player);
            hammer = sEnt.SpawnEntity(Hammer, map.GridCoords);
            // An active hammer shocks bare hands and jumps out of them: pick it up switched off.
            var storm = (hammer, sEnt.GetComponent<StormHammerComponent>(hammer));
            server.System<StormHammerSystem>().SetEnabled(storm, false);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(player, hammer, checkActionBlocker: false), Is.True);
            server.System<StormHammerSystem>().SetEnabled(storm, true);
        });
        await pair.RunTicksSync(20);

        bool VeinsShown(out bool inhand, out bool crackleShown, out bool inhandCrackle)
        {
            var cEnt = client.EntMan;
            var sprites = cEnt.System<Robust.Client.GameObjects.SpriteSystem>();
            var cHammer = pair.ToClientUid(hammer);
            var cPlayer = pair.ToClientUid(player);
            var sprite = cEnt.GetComponent<Robust.Client.GameObjects.SpriteComponent>(cHammer);
            Assert.That(sprites.LayerMapTryGet((cHammer, sprite), "veins", out var veins, false), Is.True, "veins layer");
            Assert.That(sprites.LayerMapTryGet((cHammer, sprite), "crackle", out var crackle, false), Is.True, "crackle layer");
            var mobSprite = cEnt.GetComponent<Robust.Client.GameObjects.SpriteComponent>(cPlayer);
            inhand = sprites.LayerMapTryGet((cPlayer, mobSprite), "inhand-left-storm-veins", out _, false)
                     || sprites.LayerMapTryGet((cPlayer, mobSprite), "inhand-right-storm-veins", out _, false);
            inhandCrackle = sprites.LayerMapTryGet((cPlayer, mobSprite), "inhand-left-storm-crackle", out _, false)
                            || sprites.LayerMapTryGet((cPlayer, mobSprite), "inhand-right-storm-crackle", out _, false);
            crackleShown = sprite[crackle].Visible;
            return sprite[veins].Visible;
        }

        await client.WaitAssertion(() =>
        {
            Assert.That(VeinsShown(out var inhand, out var crackle, out var inhandCrackle), Is.True, "icon veins while charged");
            Assert.That(crackle, Is.True, "icon crackle on a full bar");
            Assert.That(inhand, Is.True, "in-hand veins while charged");
            Assert.That(inhandCrackle, Is.True, "in-hand crackle on a full bar");
        });

        // The one hit spent: the veins and the crackle go.
        await server.WaitPost(() => server.System<StormHammerSystem>().SpendCharge((hammer, sEnt.GetComponent<StormHammerComponent>(hammer))));
        await pair.RunTicksSync(20);

        await client.WaitAssertion(() =>
        {
            Assert.That(VeinsShown(out var inhand, out var crackle, out var inhandCrackle), Is.False, "no icon veins once the hit is spent");
            Assert.That(crackle, Is.False, "no icon crackle once the hit is spent");
            Assert.That(inhand, Is.False, "no in-hand veins once the hit is spent");
            Assert.That(inhandCrackle, Is.False, "no in-hand crackle once the hit is spent");
        });

        await server.WaitPost(() => server.System<StormHammerSystem>().Discharge((hammer, sEnt.GetComponent<StormHammerComponent>(hammer))));
        await pair.RunTicksSync(20);

        await client.WaitAssertion(() =>
        {
            Assert.That(VeinsShown(out var inhand, out var crackle, out var inhandCrackle), Is.False, "icon veins when empty");
            Assert.That(crackle, Is.False, "icon crackle when empty");
            Assert.That(inhand, Is.False, "in-hand veins when empty");
            Assert.That(inhandCrackle, Is.False, "in-hand crackle when empty");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task IsInWeaponCase()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<EntityPrototype>("GritSecurityWeaponCase", out var proto), Is.True);
            Assert.That(proto!.TryGetComponent<SetSelectorComponent>(out var selector, server.EntMan.ComponentFactory), Is.True);
            Assert.That(selector!.PossibleSets.Select(s => s.Id), Does.Contain("GritHosStormHammerSet"));
            var set = protoMan.Index<SelectableSetPrototype>("GritHosStormHammerSet");
            Assert.That(set.Content.Select(c => c.Id), Is.EquivalentTo(new[] { Hammer }));
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// A full charge is enough for one charged hit: the first empties it, the next hits are plain;
    /// then it recharges from empty (full bar after 10 minutes).
    /// </summary>
    [Test]
    public async Task FullChargeIsEnoughForOneHit()
    {
        var ctx = await Setup();
        EntityUid attacker = default, hammer = default;
        var victims = new EntityUid[3];
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-4.5f, -4.5f));
            victims[0] = SpawnMob(ctx, new Vector2(-3.5f, -4.5f));
            victims[1] = SpawnMob(ctx, new Vector2(-3.5f, -3.0f));
            victims[2] = SpawnMob(ctx, new Vector2(-3.5f, -1.5f));
            hammer = GiveHammer(ctx, attacker, charged: true);
            Assert.That(ctx.Storm.GetReadyCharges((hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer))), Is.EqualTo(1));
            Assert.That(ctx.Storm.IsFull((hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer))), Is.True);
            Assert.That(Examine(ctx, hammer, attacker), Does.Contain("100%"));
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        float[] expectedShock = { 290f, 0f, 0f };
        float[] expectedCharge = { 0f, 0f, 0f };
        for (var i = 0; i < 3; i++)
        {
            var victim = victims[i];
            await ctx.Pair.Server.WaitPost(() =>
            {
                // The attacker walks up to each victim, the cooldown is not what is tested here.
                ctx.Xform.SetWorldPosition(attacker, ctx.Xform.GetWorldPosition(victim) - new Vector2(1f, 0f));
                Assert.That(Swing(ctx, attacker, hammer, victim), Is.True, $"hit {i + 1} missed");
            });
            await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));

            var n = i;
            await ctx.Pair.Server.WaitAssertion(() =>
            {
                var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
                TestContext.Out.WriteLine($"hit {n + 1}: shock {Dmg(ctx, victim, "Shock")}, charge {ctx.Storm.GetCharge(ent)}");
                Assert.That(Dmg(ctx, victim, "Blunt"), Is.GreaterThan(0f), $"hit {n + 1} missed");
                Assert.That(Dmg(ctx, victim, "Shock"), Is.EqualTo(expectedShock[n]).Within(1f), $"hit {n + 1} shock");
                Assert.That(ctx.EntMan.HasComponent<KnockedDownComponent>(victim), Is.EqualTo(n < 1), $"hit {n + 1} knockdown");
                Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(expectedCharge[n]).Within(0.01f), $"charge after hit {n + 1}");
                Assert.That(ctx.Storm.IsActive(ent), Is.False, $"active after hit {n + 1}");
            });
        }

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            Assert.That(Examine(ctx, hammer, attacker), Does.Contain("0%"));
        });

        // Recharges as before: the hit comes back after 10 minutes. Half way it is still empty-handed.
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 301));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            Assert.That(ctx.Storm.GetReadyCharges(ent), Is.EqualTo(0), "no hit yet after 5 minutes");
            Assert.That(ctx.Storm.IsActive(ent), Is.False);
        });

        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 300));
        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            Assert.That(ctx.Storm.GetReadyCharges(ent), Is.EqualTo(1), "the hit is back after 10 minutes");
            Assert.That(ctx.Storm.IsFull(ent), Is.True);
        });

        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>A bar that sat full does not bank extra time: after a hit it is empty, however long it sat.</summary>
    [Test]
    public async Task SittingFullDoesNotBankExtraCharge()
    {
        var ctx = await Setup();
        EntityUid hammer = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var user = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            hammer = GiveHammer(ctx, user, charged: true);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 120));
        await ctx.Pair.Server.WaitPost(() =>
        {
            var ent = (hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer));
            ctx.Storm.SpendCharge(ent);
            Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(0f).Within(0.001f));
            ctx.Storm.SpendCharge(ent);
            Assert.That(ctx.Storm.GetCharge(ent), Is.EqualTo(0f).Within(0.001f));
        });

        await ctx.Pair.CleanReturnAsync();
    }

    /// <summary>
    /// A charged hit on something that is not a humanoid (an animal, a borg, a bot) deals 100 Shock in total instead of the
    /// 30 / 10 per limb split; a humanoid (a monkey is one) still takes the per-limb split.
    /// </summary>
    [TestCase("MobCarp")]
    [TestCase("MobCleanBot")]
    [TestCase("BorgChassisGeneric")]
    public async Task NonHumanoidTakesHundredShockInTotal(string victimProto)
    {
        var ctx = await Setup();
        EntityUid attacker = default, victim = default, hammer = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            attacker = SpawnMob(ctx, new Vector2(-4.5f, -4.5f));
            victim = ctx.EntMan.SpawnEntity(victimProto, ctx.Map.GridCoords.Offset(new Vector2(-3.5f, -4.5f)));
            hammer = GiveHammer(ctx, attacker, charged: true);
            Assert.That(ctx.EntMan.HasComponent<Content.Shared.Humanoid.HumanoidAppearanceComponent>(victim), Is.False,
                $"{victimProto} is a humanoid, pick another one");
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() => Assert.That(Swing(ctx, attacker, hammer, victim), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.8));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            TestContext.Out.WriteLine($"NONHUMANOID {victimProto}: Shock {Dmg(ctx, victim, "Shock")} Blunt {Dmg(ctx, victim, "Blunt")}");
            Assert.That(Dmg(ctx, victim, "Blunt") + Dmg(ctx, victim, "Structural"), Is.GreaterThan(0f), "the hit missed");
            Assert.That(Dmg(ctx, victim, "Shock"), Is.EqualTo(100f).Within(1f), "100 Shock in total for a non-humanoid");
            Assert.That(ctx.Storm.GetReadyCharges((hammer, ctx.EntMan.GetComponent<StormHammerComponent>(hammer))), Is.EqualTo(0), "the one charge is spent");
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
