// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Prototypes;
using Robust.Shared.ContentPack;

namespace Content.Grit.Shared.Entry;

public sealed partial class EntryPoint : GameShared
{
    private readonly EntityPatchManager _patches = new();

    public override void PreInit()
    {
        Dependencies.InjectDependencies(this);
        Dependencies.InjectDependencies(_patches);
    }

    public override void PostInit()
    {
        base.PostInit();

        // Prototypes are loaded by now (both on the server and on the client).
        _patches.Initialize();
    }
}
