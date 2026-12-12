// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.IO;
using Content.Client.Guidebook;
using Content.Client.Guidebook.Richtext;
using Content.Shared.Guidebook;
using Robust.Shared.ContentPack;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.MartialArts;

public sealed partial class BoneCountingManualTest
{
    /// <summary>
    /// The bone-counting manual has a guidebook page under Martial Arts. It lists the three combos
    /// by their input sequence only.
    /// </summary>
    [Test]
    public async Task GuidebookPageListsCombosWithoutEffects()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        await client.WaitIdleAsync();

        var protoMan = client.ResolveDependency<IPrototypeManager>();
        var resMan = client.ResolveDependency<IResourceManager>();
        var parser = client.ResolveDependency<DocumentParsingManager>();
        var loc = client.ResolveDependency<ILocalizationManager>();

        await client.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<GuideEntryPrototype>("MartialArts", out var parent));
            Assert.That(parent!.Children, Does.Contain(new ProtoId<GuideEntryPrototype>("GritBoneCounting")));

            Assert.That(protoMan.TryIndex<GuideEntryPrototype>("GritBoneCounting", out var entry));
            Assert.That(entry!.Name, Is.EqualTo("guide-entry-grit-bone-counting"));
            Assert.That(loc.TryGetString("guide-entry-grit-bone-counting", out var title));
            Assert.That(title, Is.EqualTo("Инструкция по пересчёту костей").Or.EqualTo("Bone Counting Manual"));

            using var reader = resMan.ContentFileReadText(entry.Text);
            var text = reader.ReadToEnd();

            Assert.That(parser.TryAddMarkup(new Document(), text), "Failed to parse the bone-counting guidebook page");

            Assert.That(text, Does.Contain("Дробление рёбер"));
            Assert.That(text, Does.Contain("Перелом сустава"));
            Assert.That(text, Does.Contain("Искатель костей"));

            Assert.That(EmbedsOf("Дробление рёбер"), Is.EqualTo(new[] { "GuidebookHarm", "GuidebookHarm", "GuidebookHarmLight" }));
            Assert.That(EmbedsOf("Перелом сустава"), Is.EqualTo(new[] { "GuidebookHarmLight", "GuidebookGrab", "GuidebookHarm" }));
            Assert.That(EmbedsOf("Искатель костей"), Is.EqualTo(new[] { "GuidebookHarm", "GuidebookHarmLight", "GuidebookHarm", "GuidebookHarmLight" }));

            string[] EmbedsOf(string heading)
            {
                var start = text.IndexOf(heading, StringComparison.Ordinal);
                Assert.That(start, Is.GreaterThanOrEqualTo(0), $"missing heading {heading}");
                var next = text.IndexOf("### ", start + heading.Length, StringComparison.Ordinal);
                var slice = next < 0 ? text[start..] : text[start..next];
                var ids = new List<string>();
                const string marker = "GuideEntityEmbed Entity=\"";
                var at = 0;
                while (true)
                {
                    var i = slice.IndexOf(marker, at, StringComparison.Ordinal);
                    if (i < 0)
                        break;
                    var from = i + marker.Length;
                    var to = slice.IndexOf('"', from);
                    ids.Add(slice[from..to]);
                    at = to + 1;
                }

                return ids.ToArray();
            }
        });

        await pair.CleanReturnAsync();
    }
}
