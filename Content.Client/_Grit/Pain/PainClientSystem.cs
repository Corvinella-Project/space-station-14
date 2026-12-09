// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Client.Graphics;

namespace Content.Client._Grit.Pain;

/// <summary>
/// Corvinella - registers the client side pain overlays.
/// </summary>
public sealed class PainClientSystem : EntitySystem
{
    [Dependency] private readonly IOverlayManager _overlays = default!;

    private ConcussionOverlay _concussion = default!;
    private PainDarkeningOverlay _darkening = default!;

    public override void Initialize()
    {
        base.Initialize();
        _concussion = new ConcussionOverlay();
        _overlays.AddOverlay(_concussion);
        _darkening = new PainDarkeningOverlay();
        _overlays.AddOverlay(_darkening);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay(_concussion);
        _overlays.RemoveOverlay(_darkening);
    }
}
