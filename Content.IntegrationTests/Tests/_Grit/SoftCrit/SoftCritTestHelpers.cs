// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Pair;
using Content.Shared.Mind;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.SoftCrit;

/// <summary>The soft crit is only for bodies with a player: put the test client's player into a mob.</summary>
public static class SoftCritTestHelpers
{
    /// <summary>Server thread. The test player takes over <paramref name="uid"/> (a mind with its user id).</summary>
    public static void MakePlayer(TestPair pair, EntityUid uid)
    {
        var minds = pair.Server.EntMan.System<SharedMindSystem>();
        var session = pair.Player!;
        var mind = minds.CreateMind(session.UserId, "soft crit test");
        minds.TransferTo(mind, uid);
    }
}
