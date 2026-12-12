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
/// «Уворот» (Shift+Space) and «Тяжёлая атака» (Shift+RMB). Both bindings allow sub-combos: in combat mode the handler
/// consumes the press, otherwise it returns false and Space / RMB (and Shift-walk) work exactly as before.
/// </summary>
public sealed partial class CombatManeuverInputSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MapSystem _map = default!;

    private bool _dodgeHeld;
    private bool _powerHeld;

    public override void Initialize()
    {
        base.Initialize();

        CommandBinds.Builder
            .Bind(CombatKeyFunctions.CombatDodge, new KeyHandler(HandleDodge))
            .Bind(CombatKeyFunctions.CombatPowerAttack, new KeyHandler(HandlePower))
            .Register<CombatManeuverInputSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<CombatManeuverInputSystem>();
    }

    private bool InCombat(out EntityUid uid)
    {
        uid = default;
        if (_player.LocalEntity is not { } local || !_combatMode.IsInCombatMode(local))
            return false;

        uid = local;
        return true;
    }

    private bool HandleDodge(BoundKeyState state)
    {
        if (state != BoundKeyState.Down)
        {
            var was = _dodgeHeld;
            _dodgeHeld = false;
            if (was)
                RaisePredictiveEvent(new CombatDodgeReleaseEvent());
            return was;
        }

        if (!InCombat(out var uid) || !HasComp<CombatDodgeComponent>(uid))
            return false;

        _dodgeHeld = true;
        RaisePredictiveEvent(new CombatDodgeRequestEvent());
        return true;
    }

    private bool HandlePower(BoundKeyState state)
    {
        if (state != BoundKeyState.Down)
        {
            var was = _powerHeld;
            _powerHeld = false;
            return was;
        }

        if (!InCombat(out var uid))
            return false;

        _powerHeld = true;

        var mousePos = _eye.PixelToMap(_input.MouseScreenPosition);
        EntityCoordinates coordinates;
        if (mousePos.MapId == MapId.Nullspace || mousePos.MapId != _transform.GetMapId(uid))
        {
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

        RaisePredictiveEvent(new CombatPowerAttackRequestEvent(GetNetCoordinates(coordinates), GetNetEntity(target)));
        return true;
    }

    private sealed class KeyHandler : InputCmdHandler
    {
        private readonly Func<BoundKeyState, bool> _handle;

        public KeyHandler(Func<BoundKeyState, bool> handle)
        {
            _handle = handle;
        }

        public override bool FireOutsidePrediction => true;

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            return _handle(message.State);
        }
    }
}
