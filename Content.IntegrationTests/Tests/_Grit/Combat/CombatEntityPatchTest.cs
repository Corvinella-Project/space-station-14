// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The combat components reach upstream entities through entityPatch prototypes, inherited by children,
/// on the server and on the client alike.
/// </summary>
[TestFixture]
public sealed class CombatEntityPatchTest
{
    [Test]
    public async Task PatchesReachPrototypesAndChildren()
    {
        await using var pair = await PoolManager.GetServerClient();
        var factory = pair.Server.ResolveDependency<IComponentFactory>();

        foreach (var proto in new[] { pair.Server.ProtoMan, pair.Client.ProtoMan })
        {
            // A child of a listed parent (BaseKnife).
            var knife = proto.Index<EntityPrototype>("KitchenKnife");
            Assert.That(knife.TryGetComponent<CombatWeaponClassComponent>(out var knifeClass, factory), Is.True, "KitchenKnife inherits no class from BaseKnife");
            Assert.That(knifeClass!.WeaponClass, Is.EqualTo(CombatWeaponClass.Knife));

            // Listed directly.
            var fireAxe = proto.Index<EntityPrototype>("FireAxe");
            Assert.That(fireAxe.TryGetComponent<CombatWeaponClassComponent>(out var axeClass, factory), Is.True);
            Assert.That(axeClass!.WeaponClass, Is.EqualTo(CombatWeaponClass.TwoHanded));

            Assert.That(proto.Index<EntityPrototype>("EnergySword").Components.ContainsKey(factory.GetComponentName<CombatEnergyBladeComponent>()), Is.True);
            Assert.That(proto.Index<EntityPrototype>("EnergySwordBlue").Components.ContainsKey(factory.GetComponentName<CombatEnergyBladeComponent>()), Is.True, "children of an energy blade are not energy blades");

            var riot = proto.Index<EntityPrototype>("RiotShield");
            Assert.That(riot.TryGetComponent<CombatShieldComponent>(out var shield, factory), Is.True);
            Assert.That(shield!.Size, Is.EqualTo(CombatShieldSize.Rectangular));

            var human = proto.Index<EntityPrototype>("MobHuman");
            Assert.That(human.Components.ContainsKey(factory.GetComponentName<CombatBlockComponent>()), Is.True, "species mobs have no «Блок»");
            Assert.That(human.Components.ContainsKey(factory.GetComponentName<MeleeWindupComponent>()), Is.True);
        }

        await pair.Server.WaitAssertion(() =>
        {
            var entMan = pair.Server.EntMan;
            var mob = entMan.SpawnEntity("MobHuman", MapCoordinates.Nullspace);
            Assert.That(entMan.HasComponent<CombatStructureComponent>(mob), Is.True);
            var knife = entMan.SpawnEntity("KitchenKnife", MapCoordinates.Nullspace);
            Assert.That(entMan.GetComponent<CombatWeaponClassComponent>(knife).WeaponClass, Is.EqualTo(CombatWeaponClass.Knife));
            entMan.DeleteEntity(mob);
            entMan.DeleteEntity(knife);
        });

        await pair.CleanReturnAsync();
    }
}
