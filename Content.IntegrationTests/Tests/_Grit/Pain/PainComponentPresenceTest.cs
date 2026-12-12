// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Pair;
using Content.Shared._Grit.Pain;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Grit.Pain;

/// <summary>
/// A fresh human has the pain component (it is what VV shows and what the blackouts live on),
/// not only after the first time it gets hurt.
/// </summary>
[TestFixture]
[TestOf(typeof(PainComponent))]
public sealed class PainComponentPresenceTest
{
    [TestCase("MobHuman")]
    public async Task FreshHumanHasThePainComponent(string proto)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        EntityUid human = default;
        await pair.Server.WaitPost(() => human = pair.Server.EntMan.SpawnEntity(proto, map.GridCoords));
        await pair.RunTicksSync(70);

        await pair.Server.WaitAssertion(() =>
        {
            var pain = pair.Server.EntMan.GetComponentOrNull<PainComponent>(human);
            Assert.That(pain, Is.Not.Null, $"{proto} has no PainComponent after spawning");
            Assert.That(pain!.Blackouts, Is.Not.Empty, "the blackout table is there");
        });
        await pair.Client.WaitAssertion(() =>
        {
            var cHuman = pair.ToClientUid(human);
            Assert.That(pair.Client.EntMan.HasComponent<PainComponent>(cHuman), "the client sees it too");
        });

        await pair.CleanReturnAsync();
    }
}
