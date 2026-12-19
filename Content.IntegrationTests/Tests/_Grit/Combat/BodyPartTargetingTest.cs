// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Grit.Shared.Combat.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Inventory;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Corvinella - patch #21: a body that lost its <see cref="TargetingComponent"/> (the mind left it) is still hit in the
/// part the attacker aims at, so the blueshield vest (chest and groin) no longer soaks hits aimed at the head or arms.
/// When nobody aims (no explicit part and the attacker has no TargetingComponent) hits still go to the chest.
/// </summary>
[TestFixture]
public sealed class BodyPartTargetingTest
{
    private const string Vest = "ClothingBlueshieldArmourVest";

    private static Dictionary<TargetBodyPart, float> PartDamage(IEntityManager entMan, EntityUid body)
    {
        var bodySys = entMan.System<SharedBodySystem>();
        var result = new Dictionary<TargetBodyPart, float>();
        foreach (var (id, part) in bodySys.GetBodyChildren(body))
        {
            if (entMan.TryGetComponent(id, out DamageableComponent? damageable))
                result[bodySys.GetTargetBodyPart(part)] = damageable.TotalDamage.Float();
        }

        return result;
    }

    private static List<TargetBodyPart> Changed(Dictionary<TargetBodyPart, float> before, Dictionary<TargetBodyPart, float> after) =>
        after.Where(p => p.Value > before.GetValueOrDefault(p.Key) + 0.0001f).Select(p => p.Key).ToList();

    private static float Sum(Dictionary<TargetBodyPart, float> parts) => parts.Values.Sum();

    [Test]
    public async Task AimedPunchesHitTheAimedPartOfABodyWithoutTargeting()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var melee = server.System<SharedMeleeWeaponSystem>();
        var inventory = entMan.System<InventorySystem>();
        var xform = server.System<SharedTransformSystem>();

        EntityUid attacker = default, victim = default, plain = default;

        await server.WaitPost(() =>
        {
            attacker = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            victim = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1.3f, 0.5f)));
            plain = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 3.5f)));
            CombatTestTiming.LegacyAll(entMan);
            // The test map is a vacuum: low pressure would damage every body part.
            foreach (var mob in new[] { attacker, victim, plain })
                entMan.RemoveComponent<Content.Server.Atmos.Components.BarotraumaComponent>(mob);
            server.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);

            // The victim wears the blueshield vest and lost its mind (ghosted): TargetingComponent is gone.
            var vest = entMan.SpawnEntity(Vest, map.MapCoords);
            Assert.That(inventory.TryEquip(victim, vest, "outerClothing", force: true, silent: true), Is.True, "equip vest");
            Assert.That(entMan.HasComponent<TargetingComponent>(victim), Is.True, "a fresh human has Targeting");
            entMan.RemoveComponent<TargetingComponent>(victim);
            Assert.That(entMan.HasComponent<TargetingComponent>(plain), Is.True);
            entMan.RemoveComponent<TargetingComponent>(plain);
        });
        await CombatTestTiming.NoAllowance(pair);
        await server.WaitRunTicks(5);

        async Task<(List<TargetBodyPart> Hit, float Damage)> DoPunch(bool onPlain, TargetBodyPart? aim)
        {
            Dictionary<TargetBodyPart, float> before = null!;
            var attackerTargeting = aim != null;
            // A fresh pair for every punch: earlier hits leave the target wounded / the attacker in a combo state.
            await server.WaitPost(() =>
            {
                foreach (var old in new[] { attacker, victim, plain })
                    entMan.DeleteEntity(old);
                attacker = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
                victim = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1.3f, 0.5f)));
                plain = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 3.5f)));
                CombatTestTiming.LegacyAll(entMan);
                server.System<SharedCombatModeSystem>().SetInCombatMode(attacker, true);
                foreach (var mob in new[] { attacker, victim, plain })
                    entMan.RemoveComponent<Content.Server.Atmos.Components.BarotraumaComponent>(mob);
                var vest = entMan.SpawnEntity(Vest, map.MapCoords);
                Assert.That(inventory.TryEquip(victim, vest, "outerClothing", force: true, silent: true), Is.True, "equip vest");
                entMan.RemoveComponent<TargetingComponent>(victim);
                entMan.RemoveComponent<TargetingComponent>(plain);
            });
            await server.WaitRunTicks(3);
            var target = onPlain ? plain : victim;
            await server.WaitPost(() =>
            {
                var row = target == plain ? 3.5f : 0.5f;
                xform.SetCoordinates(attacker, map.GridCoords.Offset(new Vector2(0.5f, row)));
                xform.SetCoordinates(target, map.GridCoords.Offset(new Vector2(1.3f, row)));
                if (aim is { } part)
                    entMan.EnsureComponent<TargetingComponent>(attacker).Target = part;
                else
                    entMan.RemoveComponent<TargetingComponent>(attacker);

                before = PartDamage(entMan, target);
                Assert.That(melee.TryGetWeapon(attacker, out var weaponUid, out var weapon), Is.True);
                weapon!.NextAttack = TimeSpan.Zero;
                entMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
                Assert.That(melee.AttemptLightAttack(attacker, weaponUid, weapon, target), Is.True, "punch started");
            });
            await server.WaitRunTicks((int) Math.Ceiling(0.6 / server.Timing.TickPeriod.TotalSeconds));

            var hit = new List<TargetBodyPart>();
            var damage = 0f;
            await server.WaitAssertion(() =>
            {
                var after = PartDamage(entMan, target);
                hit = Changed(before, after);
                damage = Sum(after) - Sum(before);
                TestContext.Out.WriteLine($"aim {aim?.ToString() ?? "none"}, attacker targeting {attackerTargeting}, target {entMan.ToPrettyString(target)}: hit [{string.Join(", ", hit)}], damage {damage}");
            });
            return (hit, damage);
        }

        // Reference: same punches on a body without Targeting and without the vest.
        var plainHead = await DoPunch(true, TargetBodyPart.Head);
        var plainArm = await DoPunch(true, TargetBodyPart.LeftArm);
        var plainChest = await DoPunch(true, TargetBodyPart.Chest);
        var plainNoAim = await DoPunch(true, null);

        var head = await DoPunch(false, TargetBodyPart.Head);
        var arm = await DoPunch(false, TargetBodyPart.LeftArm);
        var chest = await DoPunch(false, TargetBodyPart.Chest);
        var noAim = await DoPunch(false, null);

        Assert.Multiple(() =>
        {
            Assert.That(plainHead.Hit, Is.EqualTo(new[] { TargetBodyPart.Head }), "reference head punch");
            Assert.That(plainArm.Hit, Is.EqualTo(new[] { TargetBodyPart.LeftArm }), "reference left arm punch");
            Assert.That(plainChest.Hit, Is.EqualTo(new[] { TargetBodyPart.Chest }), "reference chest punch");
            Assert.That(plainNoAim.Hit, Is.EqualTo(new[] { TargetBodyPart.Chest }), "reference punch without attacker Targeting");
            Assert.That(plainChest.Damage, Is.GreaterThan(0f), "a bare-hand punch does damage");

            Assert.That(head.Hit, Is.EqualTo(new[] { TargetBodyPart.Head }), "aimed at the head");
            Assert.That(head.Damage, Is.EqualTo(plainHead.Damage).Within(0.01f), "the vest does not protect the head");

            Assert.That(arm.Hit, Is.EqualTo(new[] { TargetBodyPart.LeftArm }), "aimed at the left arm");
            Assert.That(arm.Damage, Is.EqualTo(plainArm.Damage).Within(0.01f), "the vest does not protect the arms");

            Assert.That(chest.Damage, Is.LessThan(plainChest.Damage - 0.01f), "the vest absorbs a chest hit");
            Assert.That(chest.Hit.Except(new[] { TargetBodyPart.Chest }), Is.Empty, "chest punch lands on the chest");

            // Fully absorbed: no part gains damage, so nothing landed outside the chest either.
            Assert.That(noAim.Damage, Is.LessThan(plainNoAim.Damage - 0.01f), "attacker without Targeting: the vest absorbs the hit");
            Assert.That(noAim.Hit, Is.Empty, "attacker without Targeting: nothing landed outside the chest");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DamageHelpersFollowTheAttackerAimWithoutVictimTargeting()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = entMan.System<SharedBodySystem>();

        EntityUid attacker = default, victim = default;
        await server.WaitAssertion(() =>
        {
            attacker = entMan.Spawn("MobHuman", map.MapCoords);
            victim = entMan.Spawn("MobHuman", map.MapCoords);
            entMan.RemoveComponent<TargetingComponent>(victim);
            var targeting = entMan.EnsureComponent<TargetingComponent>(attacker);

            foreach (var aim in new[] { TargetBodyPart.Head, TargetBodyPart.LeftArm, TargetBodyPart.Chest, TargetBodyPart.RightLeg })
            {
                targeting.Target = aim;
                Assert.That(body.GetTargetBodyPart(victim, attacker), Is.EqualTo(aim), $"aimed {aim}");
            }

            // Explicit part wins.
            Assert.That(body.GetTargetBodyPart(victim, attacker, TargetBodyPart.Groin), Is.EqualTo(TargetBodyPart.Groin));

            // Nobody aims: the chest.
            entMan.RemoveComponent<TargetingComponent>(attacker);
            Assert.That(body.GetTargetBodyPart(victim, attacker), Is.EqualTo(TargetBodyPart.Chest), "no attacker targeting");
            Assert.That(body.GetTargetBodyPart(victim, null), Is.EqualTo(TargetBodyPart.Chest), "no attacker");
            Assert.That(body.GetRandomBodyPart(victim, attacker), Is.EqualTo(TargetBodyPart.Chest), "scatter, no attacker targeting");
        });

        // Scatter: a victim without Targeting still scatters around the aimed part instead of always the chest.
        // The scatter random is predicted from the tick, so each try is on its own tick.
        var seen = new HashSet<TargetBodyPart>();
        for (var i = 0; i < 60; i++)
        {
            await server.WaitAssertion(() =>
            {
                var damageable = entMan.System<DamageableSystem>();
                entMan.EnsureComponent<TargetingComponent>(attacker).Target = TargetBodyPart.LeftArm;
                var blunt = new DamageSpecifier(server.ProtoMan.Index<DamageTypePrototype>("Blunt"), FixedPoint2.New(0.01));
                var before = PartDamage(entMan, victim);
                damageable.TryChangeDamage(victim, blunt, origin: attacker, canMiss: true);
                foreach (var part in Changed(before, PartDamage(entMan, victim)))
                    seen.Add(part);
            });
            await server.WaitRunTicks(1);
        }

        Assert.That(seen, Does.Contain(TargetBodyPart.LeftArm), $"scatter hits seen: {string.Join(", ", seen)}");
        Assert.That(seen.Except(new[] { TargetBodyPart.LeftArm, TargetBodyPart.Chest }), Is.Empty, $"scatter hits seen: {string.Join(", ", seen)}");

        await pair.CleanReturnAsync();
    }
}
