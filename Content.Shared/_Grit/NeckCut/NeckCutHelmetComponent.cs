// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.NeckCut;

/// <summary>
/// Corvinella - marks a head-slot item as a helmet for the throat cut (<c>NeckCutGrabSystem.IsHelmet</c>).
/// Put it in YAML on the helmet base prototypes: combat / riot / SWAT helmets, hardsuit and EVA helmets, modsuit
/// helmets, envirosuit helmets, templar helmets, hard hats, the changeling chitinous helmet and the scaf helmet.
/// Descendants inherit the component even when they redefine their own <c>Tag</c> list (a child's tag list replaces
/// the parent's instead of adding to it, so a tag would be lost there). Armored caps, berets, fedoras, ushankas,
/// soft caps and hoods don't have it.
/// </summary>
[RegisterComponent]
public sealed partial class NeckCutHelmetComponent : Component;
