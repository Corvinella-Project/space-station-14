// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared._Grit.GunPushback;

/// <summary>
/// Corvinella - firing this gun pushes the shooter back, opposite to the way they face, by about
/// <see cref="Distance"/> tiles. The push is a gentle throw (see <see cref="Speed"/>) that takes a few tenths of a second,
/// not an instant impulse, and it never knocks the shooter down.
/// </summary>
[RegisterComponent, NetworkedComponent]
[Access(typeof(GunPushbackSystem))]
public sealed partial class GunPushbackComponent : Component
{
    /// <summary>How far the shooter slides back, in tiles.</summary>
    [DataField]
    public float Distance = 1f;

    /// <summary>Peak speed of the push in tiles per second. Lower is smoother, the push lasts about Distance / Speed seconds.</summary>
    [DataField]
    public float Speed = 1.8f;
}
