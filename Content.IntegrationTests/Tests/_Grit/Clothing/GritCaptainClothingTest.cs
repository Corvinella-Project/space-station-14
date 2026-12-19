// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Linq;
using Content.Shared.Armor;
using Content.Shared.Clothing.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Storage;
using Robust.Client.ResourceManagement;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Grit.Clothing;

/// <summary>
/// Grit captain clothing set: every item spawns, uses valid _Grit RSIs, keeps its parent's behaviour
/// (sheath holds the captain's sabre) and is referenced by no other prototype file (admin spawn menu only).
/// </summary>
[TestFixture]
public sealed class GritCaptainClothingTest
{
    private const string SetFile = "/Prototypes/_Grit/Clothing/captain_set.yml";

    private static readonly (string Id, string Rsi, string[] States)[] Items =
    {
        ("ClothingUniformJumpsuitCaptainGrit", "Uniforms/Jumpsuit/captain_dark.rsi", new[] { "icon", "equipped-INNERCLOTHING" }),
        ("ClothingOuterArmorCaptainCarapaceGrit", "OuterClothing/Armor/captain_carapace.rsi", new[] { "icon", "equipped-OUTERCLOTHING" }),
        ("ClothingBackpackSatchelCaptainGrit", "Back/Satchels/captain.rsi", new[] { "icon", "equipped-BACKPACK" }),
        ("ClothingShoesBootsJackSecGrit", "Shoes/Boots/jackboots_sec.rsi", new[] { "icon", "equipped-FEET" }),
        ("ClothingHeadHatBeretCaptainGrit", "Head/Hats/captain_beret.rsi", new[] { "icon", "equipped-HELMET" }),
        ("ClothingHandsGlovesCaptainGrit", "Hands/Gloves/captain_gloves.rsi", new[] { "icon", "equipped-HAND" }),
        ("ClothingNeckMantleGritTorn", "Neck/Mantle/torn_mantle.rsi", new[] { "icon", "equipped-NECK" }),
        ("ClothingBeltWhiteSheathGrit", "Belt/white_sheath.rsi", new[] { "sheath", "sheath-sabre", "equipped-BELT", "sheath-sabre-equipped-BELT" }),
        ("ClothingEyesSilverVisorGrit", "Eyes/Glasses/silver_visor.rsi", new[] { "icon", "equipped-EYES" }),
    };

    [Test]
    public async Task CaptainSetIsValidAndAdminOnly()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;

        await server.WaitAssertion(() =>
        {
            foreach (var (id, _, _) in Items)
            {
                Assert.That(protoMan.TryIndex<EntityPrototype>(id, out var proto), id);
                Assert.That(proto!.EditorSuffix, Is.EqualTo("GUardantivoid"), id);
                var uid = entMan.SpawnEntity(id, map.GridCoords);
                Assert.That(entMan.HasComponent<ClothingComponent>(uid), id);
            }

            Assert.That(entMan.HasComponent<StorageComponent>(entMan.SpawnEntity("ClothingBackpackSatchelCaptainGrit", map.GridCoords)));
            Assert.That(entMan.HasComponent<ArmorComponent>(entMan.SpawnEntity("ClothingOuterArmorCaptainCarapaceGrit", map.GridCoords)));

            var sheath = entMan.SpawnEntity("ClothingBeltWhiteSheathGrit", map.GridCoords);
            var sabre = entMan.SpawnEntity("CaptainSabre", map.GridCoords);
            var slots = entMan.System<ItemSlotsSystem>();
            var comp = entMan.GetComponent<ItemSlotsComponent>(sheath);
            var slot = comp.Slots.Values.First();
            Assert.That(slots.TryInsert(sheath, slot, sabre, null), "captain's sabre fits the grey sheath");
            Assert.That(slot.Item, Is.EqualTo(sabre));
        });

        // Admin spawn menu only: no other prototype file mentions these IDs.
        var res = server.ResolveDependency<IResourceManager>();
        foreach (var file in res.ContentFindFiles(new ResPath("/Prototypes")).Where(p => p.Extension == "yml"))
        {
            if (file == new ResPath(SetFile))
                continue;
            using var reader = new StreamReader(res.ContentFileRead(file));
            var text = reader.ReadToEnd();
            foreach (var (id, _, _) in Items)
                Assert.That(text.Contains(id), Is.False, $"{id} referenced in {file}");
        }

        await client.WaitAssertion(() =>
        {
            var cache = client.ResolveDependency<IResourceCache>();
            foreach (var (id, rsi, states) in Items)
            {
                var rsiRes = cache.GetResource<RSIResource>(new ResPath("/Textures/_Grit/Clothing/" + rsi));
                foreach (var state in states)
                    Assert.That(rsiRes.RSI.TryGetState(state, out _), $"{id}: {rsi} has {state}");
            }
        });

        await pair.CleanReturnAsync();
    }
}
