// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Client.Input;
using Robust.Client.Input;
using Robust.Shared.ContentPack;

namespace Content.Grit.Client.Entry;

public sealed partial class EntryPoint : GameClient
{
    [Dependency] private IInputManager _input = default!;

    public override void PreInit()
    {
        base.PreInit();

        IoCManager.InjectDependencies(this);
    }

    public override void PostInit()
    {
        base.PostInit();

        InputContexts.SetupContexts(_input.Contexts);
    }
}
