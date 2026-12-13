// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Pair;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Nutrition.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

/// <summary>
/// Gloves are edible only for moths (they carry the Edible component), so using the gloves on oneself
/// must not pop up "you can't digest the Krav Maga gloves".
/// </summary>
[TestFixture]
public sealed class KravMagaGlovesPopupTest
{
    [Test]
    public async Task GlovesDoNotShowTheCantDigestPopup()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        EntityUid human = default, gloves = default;
        await pair.Server.WaitPost(() =>
        {
            human = pair.Server.EntMan.SpawnEntity("MobHuman", map.GridCoords);
            gloves = pair.Server.EntMan.SpawnEntity("ClothingHandsGlovesKravMaga", map.GridCoords);
        });
        await pair.RunTicksSync(5);

        await pair.Server.WaitAssertion(() =>
        {
            var entMan = pair.Server.EntMan;
            var body = entMan.System<SharedBodySystem>();
            var ingestion = entMan.System<IngestionSystem>();
            Assert.That(body.TryGetBodyOrganEntityComps<Content.Shared.Body.Components.StomachComponent>((human, entMan.GetComponent<BodyComponent>(human)), out var stomachs));

            Assert.That(ingestion.IsDigestibleBy(gloves, stomachs, out var popup), Is.False, "a human cannot digest gloves");
            Assert.That(popup, Is.False, "and is not told about it");
        });

        await pair.CleanReturnAsync();
    }
}
