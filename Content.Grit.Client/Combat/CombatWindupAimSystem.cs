// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.Gameplay;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Grit.Client.Combat;

/// <summary>
/// While the local player winds up a swing, keeps telling the server (and the local prediction)
/// where the cursor is, so the swing lands where the player is looking when the wind-up ends.
/// </summary>
public sealed partial class CombatWindupAimSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MapSystem _map = default!;

    /// <summary>Cursor moves smaller than this (tiles) are not worth a message.</summary>
    private const float MinAimDelta = 0.08f;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted || _player.LocalEntity is not { } user)
            return;

        if (!_windup.TryGetPendingWindup(user, out var weaponUid, out var windup))
            return;

        var mousePos = _eye.PixelToMap(_input.MouseScreenPosition);
        if (mousePos.MapId == MapId.Nullspace || mousePos.MapId != _transform.GetMapId(user))
            return;

        EntityCoordinates coordinates = _map.TryFindGridAt(mousePos, out var gridUid, out _)
            ? _transform.ToCoordinates(gridUid, mousePos)
            : _transform.ToCoordinates(_map.GetMap(mousePos.MapId), mousePos);

        EntityUid? target = null;
        if (windup.PendingKind is MeleeWindupKind.Light or MeleeWindupKind.Kick or MeleeWindupKind.Power or MeleeWindupKind.Shove && _state.CurrentState is GameplayStateBase screen)
            target = screen.GetDamageableClickedEntity(mousePos);

        if (target == windup.PendingTarget)
        {
            var old = _transform.ToMapCoordinates(windup.PendingCoordinates);
            if (old.MapId == mousePos.MapId && (old.Position - mousePos.Position).Length() < MinAimDelta)
                return;
        }

        RaisePredictiveEvent(new MeleeWindupAimEvent(GetNetEntity(weaponUid), GetNetCoordinates(coordinates), GetNetEntity(target)));
    }
}
