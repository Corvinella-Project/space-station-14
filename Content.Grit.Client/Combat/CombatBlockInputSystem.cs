// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CombatMode;
using Content.Grit.Common.Input;
using Robust.Client.Player;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Grit.Client.Combat;

/// <summary>
/// «Блок» shares F with smart-equip-to-back and flip. The Block binding has a higher priority, so the input
/// manager offers F to it first. In combat mode this handler consumes the key (smart-equip/flip never fire)
/// and sends a predicted block request; outside combat mode it lets F through untouched.
/// </summary>
public sealed partial class CombatBlockInputSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;

    /// <summary>The current F press was taken as a block.</summary>
    private bool _held;

    public override void Initialize()
    {
        base.Initialize();

        CommandBinds.Builder
            .Bind(CombatKeyFunctions.CombatBlock, new BlockKeyHandler(this))
            .Register<CombatBlockInputSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<CombatBlockInputSystem>();
    }

    private bool HandleKey(BoundKeyState state)
    {
        if (state == BoundKeyState.Down)
        {
            if (_player.LocalEntity is not { } uid
                || !HasComp<CombatBlockComponent>(uid)
                || !_combatMode.IsInCombatMode(uid))
            {
                return false; // not ours: F does what it did before
            }

            _held = true;
            RaisePredictiveEvent(new CombatBlockRequestEvent(true));
            return true;
        }

        if (!_held)
            return false;

        _held = false;
        RaisePredictiveEvent(new CombatBlockRequestEvent(false));
        return true;
    }

    private sealed class BlockKeyHandler : InputCmdHandler
    {
        private readonly CombatBlockInputSystem _system;

        public BlockKeyHandler(CombatBlockInputSystem system)
        {
            _system = system;
        }

        // Also with prediction off: the request is a plain networked event then.
        public override bool FireOutsidePrediction => true;

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            return _system.HandleKey(message.State);
        }
    }
}
