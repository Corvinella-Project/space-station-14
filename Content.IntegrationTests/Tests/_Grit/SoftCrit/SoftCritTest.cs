// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Server._Grit.SoftCrit;
using Content.Server.Hands.Systems;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.ActionBlocker;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.SoftCrit;

[TestFixture]
[TestOf(typeof(SoftCritSystem))]
public sealed class SoftCritTest
{
    private static FixedPoint2 ProtoThreshold(IPrototypeManager protoMan, IComponentFactory factory, string id, MobState state)
    {
        var proto = protoMan.Index<EntityPrototype>(id);
        Assert.That(proto.TryGetComponent<MobThresholdsComponent>(out var thresholds, factory), id);
        foreach (var (value, mobState) in thresholds!.Thresholds)
        {
            if (mobState == state)
                return value;
        }

        Assert.Fail($"{id} has no {state} threshold");
        return FixedPoint2.Zero;
    }

    [Test]
    public async Task Thresholds()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();
        var factory = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            var thresholds = entMan.System<MobThresholdSystem>();
            var softCrit = entMan.System<SoftCritSystem>();

            var human = entMan.Spawn("MobHuman", map.MapCoords);
            Assert.Multiple(() =>
            {
                Assert.That(thresholds.TryGetThresholdForState(human, MobState.Critical, out var crit));
                Assert.That(crit, Is.EqualTo((FixedPoint2) 150));
                Assert.That(thresholds.TryGetThresholdForState(human, MobState.Dead, out var dead));
                Assert.That(dead, Is.EqualTo((FixedPoint2) 200));
                Assert.That(softCrit.GetSoftCritThreshold(human), Is.EqualTo((FixedPoint2) 100));
            });

            foreach (var id in new[] { "MobMonkey", "MobKobold" })
            {
                var mob = entMan.Spawn(id, map.MapCoords);
                var oldCrit = ProtoThreshold(protoMan, factory, id, MobState.Critical);
                var dead = ProtoThreshold(protoMan, factory, id, MobState.Dead);
                Assert.That(thresholds.TryGetThresholdForState(mob, MobState.Critical, out var crit), id);
                Assert.That(crit, Is.EqualTo(FixedPoint2.Min(oldCrit * 1.5f, dead - 1)), id);
                Assert.That(softCrit.GetSoftCritThreshold(mob), Is.EqualTo(crit!.Value / 1.5f), id);
            }

            // Other creatures keep their old crit.
            var mouse = entMan.Spawn("MobMouse", map.MapCoords);
            Assert.That(entMan.HasComponent<SoftCritComponent>(mouse), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SoftCritStateAndBlockers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, human);
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), 110);
            entMan.System<DamageableSystem>().TryChangeDamage(human, damage, true);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            var mobState = entMan.System<MobStateSystem>();
            var blocker = entMan.System<ActionBlockerSystem>();
            var hands = entMan.System<HandsSystem>();
            var softCrit = entMan.System<SoftCritSystem>();
            softCrit.Evaluate((human, entMan.GetComponent<SoftCritComponent>(human)));

            Assert.That(mobState.IsAlive(human), "Soft crit is still alive");
            Assert.That(softCrit.IsSoftCrit(human), "Should be in soft crit at 110 damage");

            var medipen = entMan.Spawn("EmergencyMedipen", map.MapCoords);
            var crowbar = entMan.Spawn("Crowbar", map.MapCoords);
            var door = entMan.Spawn("Airlock", map.MapCoords);
            var other = entMan.Spawn("MobHuman", map.MapCoords);
            Assert.That(hands.TryPickupAnyHand(human, medipen, checkActionBlocker: false));

            Assert.Multiple(() =>
            {
                Assert.That(entMan.System<StandingStateSystem>().IsDown(human), "Soft crit crawls");
                Assert.That(blocker.CanAttack(human), Is.False, "No attacking");
                Assert.That(blocker.CanThrow(human, medipen), Is.False, "No throwing");
                Assert.That(blocker.CanUseHeldEntity(human, medipen), "Medipens can be used");
                Assert.That(blocker.CanUseHeldEntity(human, crowbar), Is.False, "Other items can't be used");
                Assert.That(blocker.CanInteract(human, door), "Doors can be opened");
                Assert.That(blocker.CanInteract(human, medipen), "Own inventory is usable");
                Assert.That(blocker.CanInteract(human, other), Is.False, "Other interactions are disabled");
                Assert.That(blocker.CanEmote(human), Is.False, "No emotes");
            });

            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), 50);
            entMan.System<DamageableSystem>().TryChangeDamage(human, damage, true);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human), "160 damage is crit");
            Assert.That(entMan.System<SoftCritSystem>().IsSoftCrit(human), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SlurredSpeech()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        await server.WaitAssertion(() =>
        {
            var speech = server.EntMan.System<SoftCritSpeechSystem>();
            Assert.That(speech.Slur("помогите мне", 0f), Is.EqualTo("помогите мне"));

            var slurred = speech.Slur("помогите мне", 1f);
            Assert.That(slurred, Does.StartWith("п"));
            Assert.That(slurred, Does.Contain(" "));
            foreach (var c in slurred[1..])
                Assert.That(c is '.' or ' ', $"Unexpected '{c}' in '{slurred}'");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoSoftCritAfterFullCritUntilHealed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        void Change(float amount)
        {
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), amount);
            entMan.System<DamageableSystem>().TryChangeDamage(human, damage, true);
        }

        bool SoftCrit() => entMan.System<SoftCritSystem>().IsSoftCrit(human);

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, human);
            entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(human);
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(human);
            Change(110);
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(SoftCrit(), "first time: soft crit at 110");
            Change(50); // 160: the full crit
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human));
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit);
            Assert.That(SoftCrit(), Is.False);
            Change(-30); // 130: below the raised crit (150), still above the soft crit (100)
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human), "130: stays in crit, does not stand up");
            Assert.That(entMan.System<StandingStateSystem>().IsDown(human), "still lying in the latched crit");
            Assert.That(SoftCrit(), Is.False, "not the soft crit: this is the full crit");
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit);
            Change(-20); // 110: still in the band
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human), "110: still in crit until below 100");
            Assert.That(SoftCrit(), Is.False);
            Change(-20); // 90: below the soft crit threshold
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsAlive(human), "below 100: back to alive");
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit, Is.False, "latch cleared");
            Assert.That(SoftCrit(), Is.False);
            Change(30); // 120: soft crit works again after a full recovery
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsAlive(human));
            Assert.That(SoftCrit(), "soft crit again after the full recovery");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Healing a dead body does not bring it back on its own. A defib-like revival into the soft-crit band
    /// leaves the mob in Critical until it is healed below the soft-crit threshold.
    /// </summary>
    [Test]
    public async Task StaysCriticalAfterReviveUntilHealed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid human = default;
        void Change(float amount)
        {
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), amount);
            entMan.System<DamageableSystem>().TryChangeDamage(human, damage, true);
        }

        await server.WaitAssertion(() =>
        {
            human = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, human);
            entMan.EnsureComponent<Content.Server.Atmos.Components.PressureImmunityComponent>(human);
            entMan.EnsureComponent<Content.Shared._Shitmed.Body.Components.BreathingImmunityComponent>(human);
            Change(210); // dead
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsDead(human), "210 damage is dead");
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit);
            Change(-80); // 130: still dead — healing alone does not revive
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsDead(human), "healing a corpse does not wake it");
            // Like a defibrillator: leave Dead for Critical without a full heal.
            entMan.System<MobStateSystem>().ChangeMobState(human, MobState.Critical);
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human), "defib leaves the mob in crit");
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit);
            Change(-10); // 120: still in the band — must not stand up
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsCritical(human), "after defib, 120 still crit");
            Assert.That(entMan.System<SoftCritSystem>().IsSoftCrit(human), Is.False);
            Change(-40); // 80: below the soft crit threshold
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<MobStateSystem>().IsAlive(human), "below 100 after a revive: alive");
            Assert.That(entMan.GetComponent<SoftCritComponent>(human).WentCrit, Is.False);
            Assert.That(entMan.System<SoftCritSystem>().IsSoftCrit(human), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoSoftCritWithoutAPlayer()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        EntityUid npc = default, player = default;
        await server.WaitAssertion(() =>
        {
            npc = entMan.Spawn("MobHuman", map.MapCoords);
            player = entMan.Spawn("MobHuman", map.MapCoords);
            SoftCritTestHelpers.MakePlayer(pair, player);
            var damage = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), 110);
            entMan.System<DamageableSystem>().TryChangeDamage(npc, damage, true);
            entMan.System<DamageableSystem>().TryChangeDamage(player, damage, true);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            var mobState = entMan.System<MobStateSystem>();
            var softCrit = entMan.System<SoftCritSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(softCrit.HasPlayer(npc), Is.False);
                Assert.That(softCrit.HasPlayer(player), Is.True);
                Assert.That(softCrit.IsSoftCrit(npc), Is.False, "an NPC has no soft crit");
                Assert.That(mobState.IsCritical(npc), "an NPC goes into the full crit where the soft crit would start");
                Assert.That(softCrit.IsSoftCrit(player), "a player still gets the soft crit");
                Assert.That(mobState.IsAlive(player));
            });

            // Healed below the soft crit threshold, the NPC is fine again.
            var heal = new DamageSpecifier(protoMan.Index<DamageTypePrototype>("Asphyxiation"), -60);
            entMan.System<DamageableSystem>().TryChangeDamage(npc, heal, true);
        });

        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
            Assert.That(entMan.System<MobStateSystem>().IsAlive(npc), "healed below 100: alive"));

        await pair.CleanReturnAsync();
    }
}
