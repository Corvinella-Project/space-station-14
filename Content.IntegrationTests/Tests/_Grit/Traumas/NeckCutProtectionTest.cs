// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Shared._Grit.NeckCut;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Traumas;

/// <summary>
/// Corvinella - patch #7: only helmets that cover the head protect the neck from a throat cut (not armored caps, berets,
/// ushankas or the combat hardsuit helmets without head coverage), and material stacks with the <c>Knife</c> tag
/// (the sharkminnow tooth) are not knives.
/// </summary>
[TestFixture]
[TestOf(typeof(NeckCutGrabSystem))]
public sealed class NeckCutProtectionTest
{
    [Test]
    public async Task OnlyHelmetsCoveringTheHeadProtectTheNeck()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var neckCut = entMan.System<NeckCutGrabSystem>();
        var inventory = entMan.System<InventorySystem>();

        await pair.Server.WaitAssertion(() =>
        {
            var victim = entMan.Spawn("MobHuman", map.MapCoords);
            Assert.That(inventory.TryGetSlotEntity(victim, "head", out var worn), Is.False, "the test human starts bareheaded");
            Assert.That(neckCut.IsNeckProtected(victim), Is.False, "bare head");

            void Check(string proto, bool expected)
            {
                var hat = entMan.Spawn(proto, map.MapCoords);
                Assert.That(inventory.TryEquip(victim, hat, "head", force: true, silent: true), $"equip {proto}");
                Assert.That(neckCut.IsNeckProtected(victim), Is.EqualTo(expected), proto);
                Assert.That(inventory.TryUnequip(victim, "head", force: true, silent: true), $"unequip {proto}");
                entMan.DeleteEntity(hat);
            }

            // Helmets that cover the head with at least 20% Slash protection.
            Check("ClothingHeadHelmetRiot", true);
            Check("ClothingHeadHelmetSwat", true);
            Check("ClothingHeadHelmetHardsuitSecurity", true);
            Check("ClothingHeadHelmetScaf", true);

            // Combat hardsuit helmets: armored, but their coverage has no Head.
            Check("ClothingHeadHelmetHardsuitCombatStandard", false);
            Check("ClothingHeadHelmetHardsuitCombatRiot", false);

            // Armored hats are not helmets.
            Check("ClothingHeadCaptainHat", false);
            Check("ClothingHeadHatUshankaSecurity", false);
            Check("ClothingHeadHatBeretNavyCaptain", false);
            Check("ClothingHeadCapCentcomBlack", false);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SharkminnowToothIsNotAKnife()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entMan = pair.Server.EntMan;
        var neckCut = entMan.System<NeckCutGrabSystem>();

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(neckCut.IsKnife(entMan.Spawn("CombatKnife", map.MapCoords)), "a combat knife is a knife");
            Assert.That(neckCut.IsKnife(entMan.Spawn("MaterialToothSharkminnow", map.MapCoords)), Is.False, "sharkminnow tooth is a material stack");
            Assert.That(neckCut.IsKnife(entMan.Spawn("MaterialToothSharkminnow1", map.MapCoords)), Is.False, "single sharkminnow tooth is a material stack");
        });

        await pair.CleanReturnAsync();
    }
}
