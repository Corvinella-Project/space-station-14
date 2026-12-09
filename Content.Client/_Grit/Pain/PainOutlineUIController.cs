// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client._Shitmed.UserInterface.Systems.PartStatus.Widgets;
using Content.Shared._Grit.Pain;
using Robust.Client.Player;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Player;

namespace Content.Client._Grit.Pain;

/// <summary>
/// Corvinella - colors the body status doll outlines by the local player's limb pain.
/// Hidden for creatures without the limb pain and for painless (Analgesia) characters.
/// </summary>
public sealed class PainOutlineUIController : UIController
{
    [Dependency] private readonly IPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<LocalPainUpdatedEvent>(_ => Refresh());
        SubscribeLocalEvent<LocalPlayerAttachedEvent>(_ => Refresh());
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(_ => Refresh());
    }

    public void Refresh()
    {
        if (UIManager.GetActiveUIWidgetOrNull<PartStatusControl>() is { } control)
            Refresh(control);
    }

    public void Refresh(PartStatusControl control)
    {
        if (_player.LocalEntity is not { } local ||
            !EntityManager.TryGetComponent<PainComponent>(local, out var pain) ||
            pain.Ignored)
        {
            control.SetPainOutlines(null);
            return;
        }

        control.SetPainOutlines(pain.Levels);
    }
}
