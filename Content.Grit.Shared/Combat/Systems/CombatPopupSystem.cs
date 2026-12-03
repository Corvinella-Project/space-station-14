// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Popups;
using Robust.Shared.Network;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// Combat outcome popups: «Парирование!», «Уворот!», «Блок», «Контратака!», guard broken...
/// </summary>
/// <remarks>
/// They are decided in predicted code. The attacker's client re-runs a tick on every prediction replay until the server
/// state catches up, so a popup shown there came out once per replay (about ten times, each echoed to the chat),
/// on top of the server's own one. The defender's guard and dodge also reach the attacker's client late, so its guess
/// of the outcome may be wrong. They are therefore shown by the server only: every viewer gets exactly one, and it is
/// what the server decided.
/// </remarks>
public sealed partial class CombatPopupSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    /// <summary>To everyone who sees <paramref name="uid"/>.</summary>
    public void Popup(string message, EntityUid uid, PopupType type = PopupType.Small)
    {
        if (_net.IsServer)
            _popup.PopupEntity(message, uid, type);
    }

    /// <summary>Only to <paramref name="recipient"/>.</summary>
    public void Popup(string message, EntityUid uid, EntityUid recipient, PopupType type = PopupType.Small)
    {
        if (_net.IsServer)
            _popup.PopupEntity(message, uid, recipient, type);
    }
}
