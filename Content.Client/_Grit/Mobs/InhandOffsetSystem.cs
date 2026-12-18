// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Shared._Grit.Mobs;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;

namespace Content.Client._Grit.Mobs;

/// <summary>
/// Corvinella - client side of <see cref="InhandOffsetComponent"/>: offsets revealed in-hand item layers.
/// The horizontal part depends on the direction the mob is seen from, so it is recomputed when that changes.
/// </summary>
public sealed class InhandOffsetSystem : EntitySystem
{
    [Dependency] private readonly SpriteSystem _sprite = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly IEyeManager _eye = default!;

    /// <summary>Layers we shifted, with the offset they had before we touched them.</summary>
    private readonly Dictionary<(EntityUid User, string Key), Vector2> _baseOffsets = new();
    private readonly Dictionary<EntityUid, Direction> _lastDir = new();
    private readonly HashSet<EntityUid> _users = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HeldVisualsUpdatedEvent>(OnHeldVisualsUpdated);
    }

    private void OnHeldVisualsUpdated(HeldVisualsUpdatedEvent args)
    {
        var user = args.User;
        if (!TryComp<InhandOffsetComponent>(user, out var offsetComp))
            return;

        if (!TryComp<SpriteComponent>(user, out var sprite))
            return;

        // Drop bookkeeping for layers that were removed.
        foreach (var entry in _baseOffsets.Keys.Where(k => k.User == user).ToList())
        {
            if (!_sprite.LayerMapTryGet((user, sprite), entry.Key, out _, false))
                _baseOffsets.Remove(entry);
        }

        if (args.RevealedLayers.Count == 0 && !_baseOffsets.Keys.Any(k => k.User == user))
        {
            _users.Remove(user);
            _lastDir.Remove(user);
            return;
        }

        _users.Add(user);
        var dir = GetViewDir(user);
        _lastDir[user] = dir;

        foreach (var key in args.RevealedLayers)
        {
            if (!_sprite.LayerMapTryGet((user, sprite), key, out var index, false))
                continue;

            if (!_sprite.TryGetLayer((user, sprite), index, out var layer, false))
                continue;

            // HandsSystem removes the old layers and adds fresh ones before raising this event,
            // so the layer's current offset is always its unmodified base offset. Re-recording it
            // avoids reusing a stale base when a swapped item reuses the same layer key.
            var baseOffset = layer.Offset;
            _baseOffsets[(user, key)] = baseOffset;

            _sprite.LayerSetOffset((user, sprite), index, baseOffset + GetOffset(user, offsetComp, key, dir));
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        if (_users.Count == 0)
            return;

        foreach (var user in _users.ToList())
        {
            if (Deleted(user) || !TryComp<InhandOffsetComponent>(user, out var offsetComp) ||
                !TryComp<SpriteComponent>(user, out var sprite))
            {
                Forget(user);
                continue;
            }

            var dir = GetViewDir(user);
            if (_lastDir.TryGetValue(user, out var last) && last == dir)
                continue;

            _lastDir[user] = dir;
            foreach (var (entry, baseOffset) in _baseOffsets)
            {
                if (entry.User != user)
                    continue;

                if (!_sprite.LayerMapTryGet((user, sprite), entry.Key, out var index, false))
                    continue;

                _sprite.LayerSetOffset((user, sprite), index, baseOffset + GetOffset(user, offsetComp, entry.Key, dir));
            }
        }
    }

    private void Forget(EntityUid user)
    {
        _users.Remove(user);
        _lastDir.Remove(user);
        foreach (var entry in _baseOffsets.Keys.Where(k => k.User == user).ToList())
            _baseOffsets.Remove(entry);
    }

    private Direction GetViewDir(EntityUid user)
    {
        return (_transform.GetWorldRotation(user) + _eye.CurrentEye.Rotation).GetCardinalDir();
    }

    private Vector2 GetOffset(EntityUid user, InhandOffsetComponent comp, string key, Direction dir)
    {
        var offset = comp.Offset;
        if (comp.Outward == 0f && comp.SideOffset == 0f)
            return offset;

        var hand = GetHandLocation(user, key);
        if (hand == null)
            return offset;

        switch (dir)
        {
            case Direction.South:
                // South: the mob's left hand is on the viewer's right.
                offset.X += hand == HandLocation.Left ? comp.Outward : hand == HandLocation.Right ? -comp.Outward : 0f;
                break;
            case Direction.North:
                // North: mirrored.
                offset.X += hand == HandLocation.Left ? -comp.Outward : hand == HandLocation.Right ? comp.Outward : 0f;
                break;
            default:
                offset.X += comp.SideOffset;
                break;
        }

        return offset;
    }

    private HandLocation? GetHandLocation(EntityUid user, string key)
    {
        if (!TryComp<HandsComponent>(user, out var hands))
            return null;

        foreach (var (location, layers) in hands.RevealedLayers)
        {
            if (layers.Contains(key))
                return location;
        }

        return null;
    }
}
