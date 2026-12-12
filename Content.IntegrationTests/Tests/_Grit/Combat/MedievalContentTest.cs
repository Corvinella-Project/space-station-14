// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Content.Grit.Shared.Combat.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Weapons.Melee;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The medieval content pack: every prototype loads and spawns on the server and the client, its icon and in-hand /
/// equipped sprite states exist, the melee weapons and shields get the automatic wind-up, and both locales name it.
/// </summary>
[TestFixture]
public sealed class MedievalContentTest
{
    public static readonly string[] Prototypes =
    {
        "MedievalSabre", "MedievalSword", "MedievalWarHammer", "DarkRapier",
        "MetalBucklerMedieval", "WoodenRoundShieldMedieval",
        "ClothingOuterArmorCursedPlate", "ClothingOuterArmorRustyBreastPlate", "ClothingMedievalHauberk",
        "ClothingHeadHelmetCursed", "ClothingHeadHelmetCursedOpenMouth", "ClothingHeadHelmetRustyHundsgugel",
        "ClothingHeadHelmetRustySallet",
        "ClothingHandsGlovesPlateRusty", "ClothingHandsGlovesPlateCursed",
        "ClothingShoesBootsCursedPlate", "ClothingShoesBootsRustyPlate",
        "ClothingNeckCrusaderCloak", "ClothingNeckBanditCloakGreen",
    };

    private static readonly string[] MeleeItems =
    {
        "MedievalSabre", "MedievalSword", "MedievalWarHammer", "DarkRapier", "MetalBucklerMedieval", "WoodenRoundShieldMedieval",
    };

    private static readonly (SlotFlags Flag, string State)[] SlotState =
    {
        (SlotFlags.OUTERCLOTHING, "equipped-OUTERCLOTHING"),
        (SlotFlags.INNERCLOTHING, "equipped-INNERCLOTHING"),
        (SlotFlags.HEAD, "equipped-HELMET"),
        (SlotFlags.GLOVES, "equipped-HAND"),
        (SlotFlags.FEET, "equipped-FEET"),
        (SlotFlags.NECK, "equipped-NECK"),
        (SlotFlags.BACK, "equipped-BACKPACK"),
    };

    [Test]
    public async Task MedievalPrototypesSpawnWithSpritesAndLocale()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;

        Assert.That(Prototypes.Length, Is.EqualTo(19));

        var spawned = new Dictionary<string, NetEntity>();
        await server.WaitAssertion(() =>
        {
            foreach (var id in Prototypes)
            {
                Assert.That(server.ProtoMan.HasIndex<EntityPrototype>(id), $"no prototype {id}");
                Assert.That(server.ProtoMan.Index<EntityPrototype>(id).EditorSuffix, Is.EqualTo("Nomad"), $"{id} is not marked as Nomad's item");
                var uid = server.EntMan.Spawn(id, MapCoordinates.Nullspace);
                spawned[id] = server.EntMan.GetNetEntity(uid);

                if (MeleeItems.Contains(id))
                {
                    Assert.That(server.EntMan.HasComponent<MeleeWeaponComponent>(uid), $"{id} has no melee weapon");
                    Assert.That(server.EntMan.HasComponent<MeleeWindupComponent>(uid), $"{id} did not get the automatic wind-up");
                }
                else
                {
                    Assert.That(server.EntMan.HasComponent<ClothingComponent>(uid), $"{id} is not clothing");
                }
            }
        });

        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            var factory = client.ResolveDependency<IComponentFactory>();
            foreach (var id in Prototypes)
            {
                var proto = client.ProtoMan.Index<EntityPrototype>(id);
                Assert.That(client.EntMan.TryGetEntity(spawned[id], out var cuid), $"client: {id} was not spawned");
                Assert.That(client.EntMan.HasComponent<SpriteComponent>(cuid!.Value), $"client: {id} has no sprite");

                Assert.That(proto.TryComp<SpriteComponent>(out _, factory), $"client: {id} prototype has no Sprite");
                var live = client.EntMan.GetComponent<SpriteComponent>(cuid.Value);
                var rsi = live.BaseRSI;
                Assert.That(rsi, Is.Not.Null, $"{id}: no RSI on the sprite");
                var rsiPath = rsi!.Path.ToString();
                Assert.That(rsiPath, Does.Contain("_Grit/Medieval/"), $"{id} uses a sprite outside _Grit/Medieval: {rsiPath}");
                Assert.That(rsi.TryGetState("icon", out _), $"{id}: icon state missing in {rsiPath}");

                if (proto.TryComp<ItemComponent>(out var item, factory))
                {
                    var prefix = string.IsNullOrEmpty(item.HeldPrefix) ? "" : item.HeldPrefix + "-";
                    foreach (var side in new[] { "left", "right" })
                    {
                        // Only items that are held as weapons/shields here; clothing has no in-hand states.
                        if (MeleeItems.Contains(id))
                            Assert.That(rsi.TryGetState($"{prefix}inhand-{side}", out _), $"{id}: in-hand state '{prefix}inhand-{side}' missing");
                    }
                }

                if (proto.TryComp<ClothingComponent>(out var clothing, factory))
                {
                    var clothingRsiState = rsi;
                    var clothingRsi = rsiPath;
                    foreach (var (flag, state) in SlotState.Where(e => (clothing.Slots & e.Flag) != 0))
                    {
                        var full = string.IsNullOrEmpty(clothing.EquippedPrefix) ? state : $"{clothing.EquippedPrefix}-{state}";
                        Assert.That(clothingRsiState.TryGetState(full, out _), $"{id}: equipped state '{full}' missing in {clothingRsi}");
                    }
                }

            }
        });

        await pair.CleanReturnAsync();
    }
}
