// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Actions;
using Robust.Shared.Audio;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - instant action that plays <see cref="Sound"/> at the performer and shows an emote popup over it.
/// </summary>
public sealed partial class SoundEmoteActionEvent : InstantActionEvent
{
    [DataField(required: true)]
    public SoundSpecifier Sound = default!;

    /// <summary>
    /// Locale id of the popup shown over the performer (e.g. "Мяу!"). Nothing is shown if unset.
    /// </summary>
    [DataField]
    public LocId? Popup;
}
