// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - shifts revealed in-hand item sprite layers by <see cref="Offset"/> (in tiles),
/// used by taller custom mob sprites so held items sit cleanly in the mob's hands.
/// </summary>
[RegisterComponent]
public sealed partial class InhandOffsetComponent : Component
{
    [DataField]
    public Vector2 Offset;
}
