// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared._Grit.Mobs;
using Content.Shared.Hands;
using Robust.Client.GameObjects;

namespace Content.Client._Grit.Mobs;

/// <summary>
/// Corvinella - client side of <see cref="InhandOffsetComponent"/>: offsets newly revealed in-hand item layers.
/// </summary>
public sealed class InhandOffsetSystem : EntitySystem
{
    [Dependency] private readonly SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HeldVisualsUpdatedEvent>(OnHeldVisualsUpdated);
    }

    private void OnHeldVisualsUpdated(HeldVisualsUpdatedEvent args)
    {
        if (!TryComp<InhandOffsetComponent>(args.User, out var offsetComp) || offsetComp.Offset == Vector2.Zero)
            return;

        if (!TryComp<SpriteComponent>(args.User, out var sprite))
            return;

        foreach (var key in args.RevealedLayers)
        {
            if (!_sprite.LayerMapTryGet((args.User, sprite), key, out var index, false))
                continue;

            if (!_sprite.TryGetLayer((args.User, sprite), index, out var layer, false))
                continue;

            _sprite.LayerSetOffset((args.User, sprite), index, layer.Offset + offsetComp.Offset);
        }
    }
}
