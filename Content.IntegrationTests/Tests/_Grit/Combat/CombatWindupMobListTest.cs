// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Grit.Shared.Combat.Components;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Prototypes;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// Every non-abstract entity prototype with <see cref="MobStateComponent"/> + <see cref="MeleeWeaponComponent"/>,
/// split into mobs that get the wind-up and small (pickupable, <see cref="ItemComponent"/>) mobs that do not.
/// Writes /workspace/combat-fixes/windup-mob-list.tsv when that folder exists (the markdown list is built from it).
/// </summary>
[TestFixture]
public sealed class CombatWindupMobListTest
{
    private const string OutDir = "/workspace/combat-fixes";

    [Test]
    public async Task ListMobsWithMeleeByWindup()
    {
        await using var pair = await PoolManager.GetServerClient();
        var protoMan = pair.Server.ProtoMan;
        var factory = pair.Server.ResolveDependency<IComponentFactory>();

        var withWindup = new List<string>();
        var small = new List<string>();
        var odd = new List<string>();

        foreach (var proto in protoMan.EnumeratePrototypes<EntityPrototype>().OrderBy(p => p.ID, StringComparer.Ordinal))
        {
            if (proto.Abstract)
                continue;
            if (!proto.TryComp<MobStateComponent>(out _, factory) || !proto.TryComp<MeleeWeaponComponent>(out _, factory))
                continue;

            var isItem = proto.TryComp<ItemComponent>(out _, factory);
            var hasWindupProto = proto.Components.ContainsKey(factory.GetComponentName<MeleeWindupComponent>());
            var exempt = proto.Components.ContainsKey(factory.GetComponentName<MeleeWindupExemptComponent>());
            var parents = string.Join(",", proto.Parents ?? Array.Empty<string>());
            var cats = string.Join(",", proto.Categories.Select(c => c.ID));
            var setName = (proto.SetName ?? "").Replace('\t', ' ');
            var line = $"{proto.ID}\t{(isItem ? "item" : "-")}\t{(hasWindupProto ? "proto-windup" : "-")}\t{(exempt ? "exempt" : "-")}\t{parents}\t{cats}\t{(proto.HideSpawnMenu ? "hide" : "-")}\t{setName}";

            if (isItem)
            {
                small.Add(line);
                if (hasWindupProto)
                    odd.Add(line);
            }
            else
            {
                withWindup.Add(line);
            }
        }

        TestContext.Out.WriteLine($"with wind-up: {withWindup.Count}, small/pickupable: {small.Count}, pickupable with wind-up in prototype: {odd.Count}");

        if (Directory.Exists(OutDir))
        {
            var lines = new List<string> { "# group\tid\titem\tproto-windup\texempt\tparents\tcategories\thideSpawnMenu\tsetName" };
            lines.AddRange(withWindup.Select(l => "windup\t" + l));
            lines.AddRange(small.Select(l => "small\t" + l));
            File.WriteAllLines(Path.Combine(OutDir, "windup-mob-list.tsv"), lines);
        }

        // The DT-2 "Justice" is a weapon that is also a mob, and carries MeleeWindup on purpose.
        odd.RemoveAll(l => l.StartsWith("Justice\t", StringComparison.Ordinal));
        Assert.That(odd, Is.Empty, "a pickupable mob has MeleeWindup in its prototype");
        Assert.That(withWindup, Is.Not.Empty);
        await pair.CleanReturnAsync();
    }
}
