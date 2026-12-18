// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - the glowing eye layer(s) of this mob are only lit while a player is inside it (like a borg's lights):
/// with no player, and while it is not alive, the eyes are off. The server keeps <see cref="PlayerEyesVisuals.HasPlayer"/>
/// in the appearance data, the client hides the layers.
/// </summary>
[RegisterComponent]
public sealed partial class PlayerEyesComponent : Component
{
    /// <summary>
    /// Sprite layer map keys of the eye/glow layers to switch off.
    /// </summary>
    [DataField]
    public List<string> Layers = new() { "enum.DamageStateVisualLayers.BaseUnshaded" };
}

[Serializable, NetSerializable]
public enum PlayerEyesVisuals : byte
{
    HasPlayer,
}
