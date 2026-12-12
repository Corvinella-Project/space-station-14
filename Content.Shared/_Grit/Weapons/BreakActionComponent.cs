// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Grit.Weapons;

/// <summary>
/// Corvinella - a break-action gun (the Dominator). The barrels are broken open and closed again with an alternative verb
/// (alt-click, or the context menu). While the barrels are closed, using the gun in hand (Z) wields it as usual; while they
/// are open, Z closes them. Shells go in only while the gun is broken open, it can't fire while open, and a live
/// shell never falls out when it is opened. Works together with <c>BallisticAmmoProviderComponent</c>.
/// Nothing is said to the player: no popups, no examine text, only sounds.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class BreakActionComponent : Component
{
    /// <summary>True while the barrels are broken open.</summary>
    [DataField, AutoNetworkedField]
    public bool Open;

    [DataField]
    public SoundSpecifier? OpenSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Bolt/rifle_bolt_open.ogg");

    /// <summary>Played once when the shells are taken out with «Достать патроны».</summary>
    [DataField]
    public SoundSpecifier? UnloadSound = new SoundPathSpecifier("/Audio/Weapons/Guns/MagIn/shotgun_insert.ogg");

    [DataField]
    public SoundSpecifier? CloseSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Bolt/rifle_bolt_closed.ogg");
}

[Serializable, NetSerializable]
public enum BreakActionVisuals : byte
{
    Open,
}
