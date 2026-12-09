// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.Gameplay;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Grit.Common.Input;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Grit.Client.Combat;

/// <summary>
/// «Пинок» is Shift+LMB, shared with examine (and text selection in UI). The Kick binding has a higher priority:
/// in combat mode this handler consumes the click and sends a predicted kick towards the cursor; outside combat
/// mode (or over UI) Shift+LMB keeps its usual behaviour. Shift+LMB never fires the plain LMB attack anyway:
/// the input manager drops sub-combos of a matched combo.
/// </summary>
public sealed partial class CombatKickInputSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MapSystem _map = default!;

    /// <summary>The current Shift+LMB press was taken as a kick.</summary>
    private bool _held;

    public override void Initialize()
    {
        base.Initialize();

        CommandBinds.Builder
            .Bind(CombatKeyFunctions.CombatKick, new KickKeyHandler(this))
            .Register<CombatKickInputSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<CombatKickInputSystem>();
    }

    private bool HandleKey(BoundKeyState state)
    {
        if (state != BoundKeyState.Down)
        {
            var was = _held;
            _held = false;
            return was;
        }

        if (_player.LocalEntity is not { } uid
            || !HasComp<CombatKickComponent>(uid)
            || !_combatMode.IsInCombatMode(uid))
        {
            return false; // not ours: Shift+LMB does what it did before (examine)
        }

        _held = true;

        var mousePos = _eye.PixelToMap(_input.MouseScreenPosition);
        EntityCoordinates coordinates;
        if (mousePos.MapId == MapId.Nullspace || mousePos.MapId != _transform.GetMapId(uid))
        {
            // No usable cursor: kick where we face.
            var xform = Transform(uid);
            coordinates = xform.Coordinates.Offset(xform.LocalRotation.ToWorldVec());
        }
        else
        {
            coordinates = _map.TryFindGridAt(mousePos, out var gridUid, out _)
                ? _transform.ToCoordinates(gridUid, mousePos)
                : _transform.ToCoordinates(_map.GetMap(mousePos.MapId), mousePos);
        }

        EntityUid? target = null;
        if (mousePos.MapId != MapId.Nullspace && _state.CurrentState is GameplayStateBase screen)
            target = screen.GetDamageableClickedEntity(mousePos);

        RaisePredictiveEvent(new CombatKickRequestEvent(GetNetCoordinates(coordinates), GetNetEntity(target)));
        return true;
    }

    private sealed class KickKeyHandler : InputCmdHandler
    {
        private readonly CombatKickInputSystem _system;

        public KickKeyHandler(CombatKickInputSystem system)
        {
            _system = system;
        }

        public override bool FireOutsidePrediction => true;

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            return _system.HandleKey(message.State);
        }
    }
}
