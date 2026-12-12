// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.SetSelector;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._Grit.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Server.Atmos.Components;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Exoskeleton;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Clothing.Components;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Grit.Security;

/// <summary>
/// The «Шкуродёр» exoskeleton frame: effects only while worn on the neck.
/// </summary>
[TestFixture]
public sealed class ExoskeletonSkinnerTest
{
    private const string Mob = "MobHuman";
    private const string Skinner = "GritExoskeletonSkinner";

    private sealed class Ctx
    {
        public TestPair Pair = default!;
        public IEntityManager EntMan = default!;
        public IGameTiming Timing = default!;
        public SharedMeleeWeaponSystem Melee = default!;
        public CombatWindupSystem Windup = default!;
        public CombatBlockSystem Block = default!;
        public CombatStructureSystem Structure = default!;
        public SharedTransformSystem Xform = default!;
        public InventorySystem Inventory = default!;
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
            Structure = pair.Server.System<CombatStructureSystem>(),
            Xform = pair.Server.System<SharedTransformSystem>(),
            Inventory = pair.Server.System<InventorySystem>(),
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
        });
        await CombatTestTiming.NoAllowance(pair);
        return ctx;
    }

    private static EntityUid SpawnMob(Ctx ctx, Vector2 offset)
    {
        var uid = ctx.EntMan.SpawnEntity(Mob, ctx.Map.GridCoords.Offset(offset));
        CombatTestTiming.LegacyAll(ctx.EntMan);
        ctx.Pair.Server.System<SharedCombatModeSystem>().SetInCombatMode(uid, true);
        // The test map is a vacuum: low pressure deals Blunt damage.
        ctx.EntMan.RemoveComponent<BarotraumaComponent>(uid);
        return uid;
    }

    private static EntityUid Wear(Ctx ctx, EntityUid mob)
    {
        var frame = ctx.EntMan.SpawnEntity(Skinner, ctx.EntMan.GetComponent<TransformComponent>(mob).Coordinates);
        Assert.That(ctx.Inventory.TryEquip(mob, frame, "neck", silent: true, force: true), Is.True, "could not wear the skinner");
        return frame;
    }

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

    private static float Total(Ctx ctx, EntityUid uid)
    {
        return ctx.EntMan.GetComponent<DamageableComponent>(uid).Damage.GetTotal().Float();
    }

    private static int Ticks(Ctx ctx, double seconds)
    {
        return (int) Math.Ceiling(seconds / ctx.Timing.TickPeriod.TotalSeconds);
    }

    private static bool Swing(Ctx ctx, EntityUid user, EntityUid weapon, EntityUid target)
    {
        var melee = ctx.EntMan.GetComponent<MeleeWeaponComponent>(weapon);
        melee.NextAttack = TimeSpan.Zero;
        ctx.EntMan.RemoveComponent<CombatAttackCooldownComponent>(user);
        return ctx.Melee.AttemptLightAttack(user, weapon, melee, target);
    }

    private static (EntityUid Attacker, EntityUid Defender) SpawnFacing(Ctx ctx, float y)
    {
        var attacker = SpawnMob(ctx, new Vector2(0.5f, y));
        var defender = SpawnMob(ctx, new Vector2(1.5f, y));
        ctx.Xform.SetLocalRotation(defender, new Vector2(-1f, 0f).ToWorldAngle());
        ctx.Xform.SetLocalRotation(attacker, new Vector2(1f, 0f).ToWorldAngle());
        return (attacker, defender);
    }

    [Test]
    public async Task OnlyWornOnNeckGivesSpeedStructureAndFootsteps()
    {
        var ctx = await Setup();
        EntityUid plain = default, wearer = default, holder = default, frame = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            plain = SpawnMob(ctx, new Vector2(-3.5f, 0.5f));
            wearer = SpawnMob(ctx, new Vector2(0.5f, 0.5f));
            holder = SpawnMob(ctx, new Vector2(3.5f, 0.5f));
            frame = Wear(ctx, wearer);
            GiveItem(ctx, holder, Skinner);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var plainWalk = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(plain).CurrentWalkSpeed;
            var plainSprint = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(plain).CurrentSprintSpeed;
            var move = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(wearer);
            var clothing = ctx.EntMan.GetComponent<ClothingComponent>(frame);
            Assert.That(clothing.EquipDelay, Is.EqualTo(TimeSpan.FromSeconds(15)), "equip delay");
            Assert.That(clothing.UnequipDelay, Is.EqualTo(TimeSpan.FromSeconds(15)), "unequip delay");

            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<ExoskeletonWearerComponent>(wearer), Is.True);
                Assert.That(ctx.EntMan.HasComponent<ExoskeletonWearerComponent>(holder), Is.False, "works from the hand");
                Assert.That(move.CurrentWalkSpeed, Is.EqualTo(plainWalk * 0.60f).Within(0.01f), "walk -40 %");
                Assert.That(move.CurrentSprintSpeed, Is.EqualTo(plainSprint * 0.60f).Within(0.01f), "sprint -40 %");
                Assert.That(ctx.Structure.GetMax(wearer), Is.EqualTo(ctx.Structure.GetMax(plain) + 100f).Within(0.01f), "+100 structure");
                Assert.That(ctx.Structure.GetMax(holder), Is.EqualTo(ctx.Structure.GetMax(plain)).Within(0.01f));
                Assert.That(ctx.EntMan.TryGetComponent<FootstepModifierComponent>(wearer, out var steps), Is.True, "no exoskeleton footsteps");
                Assert.That(steps?.FootstepSoundCollection, Is.TypeOf<Robust.Shared.Audio.SoundCollectionSpecifier>());
                Assert.That(((Robust.Shared.Audio.SoundCollectionSpecifier) steps!.FootstepSoundCollection!).Collection,
                    Is.EqualTo("GritFootstepExoskeleton"));
            });

            Assert.That(ctx.Inventory.TryUnequip(wearer, "neck", silent: true, force: true), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var plainWalk = ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(plain).CurrentWalkSpeed;
            Assert.Multiple(() =>
            {
                Assert.That(ctx.EntMan.HasComponent<ExoskeletonWearerComponent>(wearer), Is.False);
                Assert.That(ctx.EntMan.HasComponent<FootstepModifierComponent>(wearer), Is.False, "footsteps stayed");
                Assert.That(ctx.EntMan.GetComponent<MovementSpeedModifierComponent>(wearer).CurrentWalkSpeed, Is.EqualTo(plainWalk).Within(0.01f));
                Assert.That(ctx.Structure.GetMax(wearer), Is.EqualTo(ctx.Structure.GetMax(plain)).Within(0.01f));
            });
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task MeleeDamageMultipliers()
    {
        var ctx = await Setup();
        EntityUid exoPuncher = default, puncher = default, exoPunched = default, punched = default;
        EntityUid exoHitter = default, hitter = default, exoHit = default, hit = default, exoBar = default, bar = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (exoPuncher, exoPunched) = SpawnFacing(ctx, -4.5f);
            (puncher, punched) = SpawnFacing(ctx, -1.5f);
            (exoHitter, exoHit) = SpawnFacing(ctx, 1.5f);
            (hitter, hit) = SpawnFacing(ctx, 4.5f);
            Wear(ctx, exoPuncher);
            Wear(ctx, exoHitter);
            exoBar = GiveItem(ctx, exoHitter, "Crowbar");
            bar = GiveItem(ctx, hitter, "Crowbar");
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(Swing(ctx, exoPuncher, exoPuncher, exoPunched), Is.True);
            Assert.That(Swing(ctx, puncher, puncher, punched), Is.True);
            Assert.That(Swing(ctx, exoHitter, exoBar, exoHit), Is.True);
            Assert.That(Swing(ctx, hitter, bar, hit), Is.True);
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 1.0));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var basePunch = Total(ctx, punched);
            var baseBar = Total(ctx, hit);
            TestContext.Out.WriteLine($"punch {basePunch} -> {Total(ctx, exoPunched)}, crowbar {baseBar} -> {Total(ctx, exoHit)}");
            Assert.That(basePunch, Is.GreaterThan(0f), "punch missed");
            Assert.That(baseBar, Is.GreaterThan(0f), "crowbar missed");
            Assert.That(Total(ctx, exoPunched), Is.EqualTo(basePunch * 2.5f).Within(basePunch * 0.03f + 0.05f), "unarmed x2.5");
            Assert.That(Total(ctx, exoHit), Is.EqualTo(baseBar * 1.5f).Within(baseBar * 0.03f + 0.05f), "weapon x1.5");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task KickDamageAndShoveForce()
    {
        var ctx = await Setup();
        EntityUid exoKicker = default, kicker = default, exoKicked = default, kicked = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (exoKicker, exoKicked) = SpawnFacing(ctx, -2.5f);
            (kicker, kicked) = SpawnFacing(ctx, 2.5f);
            Wear(ctx, exoKicker);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            Assert.That(ctx.Windup.TryStartKick(exoKicker, ctx.EntMan.GetComponent<TransformComponent>(exoKicked).Coordinates, exoKicked), Is.True);
            Assert.That(ctx.Windup.TryStartKick(kicker, ctx.EntMan.GetComponent<TransformComponent>(kicked).Coordinates, kicked), Is.True);

            var exoShove = new CombatShoveCheckEvent(exoKicker, exoKicked, exoKicker, 0f);
            ctx.EntMan.EventBus.RaiseEvent(EventSource.Local, ref exoShove);
            var shove = new CombatShoveCheckEvent(kicker, kicked, kicker, 0f);
            ctx.EntMan.EventBus.RaiseEvent(EventSource.Local, ref shove);
            Assert.That(exoShove.ForceMultiplier, Is.EqualTo(1.5f).Within(0.001f), "shove force x1.5");
            Assert.That(shove.ForceMultiplier, Is.EqualTo(1f).Within(0.001f));

            var exo = ctx.EntMan.System<ExoskeletonSystem>();
            Assert.That(exo.GetKnockbackMultiplier(exoKicker), Is.EqualTo(1.5f), "kick knockback x1.5");
            Assert.That(exo.GetKnockbackMultiplier(kicker), Is.EqualTo(1f));
        });
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.45) + 5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var baseKick = Total(ctx, kicked);
            Assert.That(baseKick, Is.GreaterThan(0f), "kick missed");
            Assert.That(Total(ctx, exoKicked), Is.EqualTo(baseKick * 2.5f).Within(baseKick * 0.03f + 0.05f), "kick x2.5");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoDodgeButBareHandsGuardWeapons()
    {
        var ctx = await Setup();
        EntityUid att = default, def = default, plainAtt = default, plainDef = default, crow = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            (att, def) = SpawnFacing(ctx, 0.5f);
            (plainAtt, plainDef) = SpawnFacing(ctx, 3.5f);
            Wear(ctx, def);
            crow = GiveItem(ctx, att, "Crowbar");
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitPost(() =>
        {
            var dodge = ctx.EntMan.System<CombatDodgeSystem>();
            Assert.That(dodge.CanDodge(def), Is.False, "dodged in an exoskeleton");
            Assert.That(dodge.TryDodge(def), Is.False);
            Assert.That(dodge.CanDodge(plainDef), Is.True, "a plain human can't dodge (test setup)");

            Assert.That(ctx.Block.IsBareHanded(def), Is.True);
            Assert.That(ctx.Block.IsOutmatched(def, att, crow), Is.False, "bare hands in the frame still outmatched");
            Assert.That(ctx.Block.IsOutmatched(plainDef, att, crow), Is.True);

            Assert.That(Swing(ctx, att, crow, def), Is.True);
        });
        var windup = ctx.EntMan.GetComponent<MeleeWindupComponent>(crow);
        var duration = (windup.WindupEnd - windup.WindupStart).TotalSeconds;
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, duration - 0.08));
        await ctx.Pair.Server.WaitPost(() => Assert.That(ctx.Block.TryStartBlock(def), Is.True));
        await ctx.Pair.Server.WaitRunTicks(Ticks(ctx, 0.2));

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.Block.IsStaggered(att), Is.True, "bare hands in the frame could not parry a crowbar");
            Assert.That(Total(ctx, def), Is.EqualTo(0f).Within(0.01f), "parried crowbar dealt damage");
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task ArmorSkipsHeadAndBonesAreBraced()
    {
        var ctx = await Setup();
        EntityUid wearer = default, plain = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            wearer = SpawnMob(ctx, new Vector2(-2.5f, 0.5f));
            plain = SpawnMob(ctx, new Vector2(2.5f, 0.5f));
            Wear(ctx, wearer);
        });
        await ctx.Pair.Server.WaitRunTicks(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            var damageable = ctx.EntMan.System<DamageableSystem>();
            var protoMan = ctx.Pair.Server.ResolveDependency<IPrototypeManager>();
            var blunt = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Blunt"), FixedPoint2.New(10));

            damageable.TryChangeDamage(wearer, blunt, targetPart: TargetBodyPart.Chest, canMiss: false);
            damageable.TryChangeDamage(plain, blunt, targetPart: TargetBodyPart.Chest, canMiss: false);
            var chestWorn = Total(ctx, wearer);
            var chestPlain = Total(ctx, plain);
            damageable.TryChangeDamage(wearer, blunt, targetPart: TargetBodyPart.Head, canMiss: false);
            damageable.TryChangeDamage(plain, blunt, targetPart: TargetBodyPart.Head, canMiss: false);
            var headWorn = Total(ctx, wearer) - chestWorn;
            var headPlain = Total(ctx, plain) - chestPlain;
            TestContext.Out.WriteLine($"chest {chestPlain} -> {chestWorn}, head {headPlain} -> {headWorn}");
            Assert.Multiple(() =>
            {
                Assert.That(chestPlain, Is.GreaterThan(0f));
                Assert.That(chestWorn, Is.EqualTo(chestPlain * 0.9f).Within(0.05f), "-10 % on the chest");
                Assert.That(headWorn, Is.EqualTo(headPlain).Within(0.05f), "the head is covered");
            });

            // Fractures: bone damage traumas are refused on braced parts, not on the head.
            var body = ctx.EntMan.System<SharedBodySystem>();
            EntityUid Part(EntityUid mob, TargetBodyPart target) =>
                body.GetBodyChildren(mob).First(p => body.GetTargetBodyPart(p.Component) == target).Id;

            bool Cancelled(EntityUid part)
            {
                var ev = new BeforeTraumaInducedEvent(FixedPoint2.New(10), part, TraumaSystem.BoneDamage);
                ctx.EntMan.EventBus.RaiseLocalEvent(part, ref ev);
                return ev.Cancelled;
            }

            Assert.Multiple(() =>
            {
                Assert.That(Cancelled(Part(wearer, TargetBodyPart.Chest)), Is.True, "chest fracture");
                Assert.That(Cancelled(Part(wearer, TargetBodyPart.LeftLeg)), Is.True, "leg fracture");
                Assert.That(Cancelled(Part(wearer, TargetBodyPart.Head)), Is.False, "the head is not braced");
                Assert.That(Cancelled(Part(plain, TargetBodyPart.Chest)), Is.False);
            });

            // Dislocations: no roll on braced limbs.
            var traumas = ctx.EntMan.System<SpecialTraumaSystem>();
            try
            {
                traumas.ForcedRoll = 0f;
                var wornArm = Part(wearer, TargetBodyPart.LeftArm);
                var plainArm = Part(plain, TargetBodyPart.LeftArm);
                traumas.OnBoneDamaged((wornArm, ctx.EntMan.GetComponent<BodyPartComponent>(wornArm)), BoneSeverity.Damaged, BoneSeverity.Cracked);
                traumas.OnBoneDamaged((plainArm, ctx.EntMan.GetComponent<BodyPartComponent>(plainArm)), BoneSeverity.Damaged, BoneSeverity.Cracked);
                Assert.That(traumas.HasTrauma(wornArm, SpecialTrauma.Dislocation), Is.False, "dislocated in the frame");
                Assert.That(traumas.HasTrauma(plainArm, SpecialTrauma.Dislocation), Is.True, "no dislocation without the frame (test setup)");
            }
            finally
            {
                traumas.ForcedRoll = null;
            }
        });
        await ctx.Pair.CleanReturnAsync();
    }

    [Test]
    public async Task CaseGivesLawbringerAndSkinner()
    {
        var ctx = await Setup();
        EntityUid box = default;
        await ctx.Pair.Server.WaitPost(() =>
        {
            var actor = ctx.EntMan.SpawnEntity(Mob, ctx.Map.GridCoords);
            box = ctx.EntMan.SpawnEntity("GritSecurityWeaponCase", ctx.Map.GridCoords);
            ctx.EntMan.EventBus.RaiseLocalEvent(box, new SetSelectorChangeSetMessage(1) { Actor = actor });
            ctx.EntMan.EventBus.RaiseLocalEvent(box, new SetSelectorChangeSetMessage(2) { Actor = actor });
            ctx.EntMan.EventBus.RaiseLocalEvent(box, new SetSelectorApproveMessage { Actor = actor });
        });
        await ctx.Pair.RunTicksSync(5);

        await ctx.Pair.Server.WaitAssertion(() =>
        {
            Assert.That(ctx.EntMan.EntityExists(box), Is.False, "the case is consumed");
            var ids = new List<string>();
            var query = ctx.EntMan.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out _, out var meta))
            {
                if (meta.EntityPrototype?.ID is { } id)
                    ids.Add(id);
            }

            Assert.That(ids.Count(i => i == Skinner), Is.EqualTo(1));
            Assert.That(ids.Count(i => i == "WeaponEnergyGunLawbringer"), Is.EqualTo(1));
            Assert.That(ids, Has.No.Member("ClothingBeltSheathHeadOfSecurityFilled"));
        });
        await ctx.Pair.CleanReturnAsync();
    }
}
