// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.Mobs;
/// <summary>
/// Corvinella - marks a mob whose health bar is never drawn by HUD health bar overlays
/// (medical/diagnostic HUDs, AI, borg diagnostic vision), regardless of its damage container.
/// </summary>
[RegisterComponent]
public sealed partial class HideHealthBarComponent : Component
{
}
