// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - shifts revealed in-hand item sprite layers by <see cref="Offset"/> (in tiles),
/// used by taller custom mob sprites so held items sit cleanly in the mob's hands.
/// <see cref="Outward"/> additionally moves each hand's item away from the body horizontally
/// in the south and north views (mirrored between them, since the hands swap sides on screen).
/// </summary>
[RegisterComponent]
public sealed partial class InhandOffsetComponent : Component
{
    [DataField]
    public Vector2 Offset;

    /// <summary>
    /// Horizontal distance (in tiles) each hand's item is pushed outward in the south/north views.
    /// </summary>
    [DataField]
    public float Outward;

    /// <summary>
    /// Horizontal shift (in tiles) for the side (east/west) views. Positive moves the item toward screen right.
    /// </summary>
    [DataField]
    public float SideOffset;
}
